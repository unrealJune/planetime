//! Reads the XML these feeds send, without copying any of it.
//!
//! It knows elements, attributes, text, comments and CDATA. It matches names without their prefix, takes end tags on
//! trust, and refuses a document type, so there are no entities to expand. Whatever the bytes are, it ends.

use memchr::memmem;

use crate::marks;

/// Not the XML we can read.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Bad;

pub type Read<T> = Result<T, Bad>;

#[derive(Debug, Clone, Copy)]
pub struct Tag<'a> {
    /// Without its prefix.
    pub name: &'a [u8],
    bytes: &'a [u8],
    /// The quotes around the values.
    quotes: &'a [u32],
    /// Where the attributes begin.
    from: u32,
    empty: bool,
}

impl<'a> Tag<'a> {
    /// The document itself, whose one child is the root element.
    pub const DOCUMENT: Tag<'static> = Tag { name: b"", bytes: b"", quotes: &[], from: 0, empty: false };

    /// Each attribute's whole name and its value as written.
    #[inline]
    pub fn attributes(&self) -> Attributes<'a> {
        Attributes { bytes: self.bytes, quotes: self.quotes, at: self.from as usize }
    }

    #[inline]
    pub fn attribute(&self, name: &[u8]) -> Option<&'a [u8]> {
        self.attributes().find(|(key, _)| *key == name).map(|(_, value)| value)
    }
}

pub struct Attributes<'a> {
    bytes: &'a [u8],
    quotes: &'a [u32],
    at: usize,
}

impl<'a> Iterator for Attributes<'a> {
    type Item = (&'a [u8], &'a [u8]);

    #[inline]
    fn next(&mut self) -> Option<Self::Item> {
        let (&open, rest) = self.quotes.split_first()?;
        let open = open as usize;
        let quote = self.bytes[open];
        // The other kind of quote may be part of the value.
        let other = rest.iter().position(|&at| self.bytes[at as usize] == quote)?;
        let close = rest[other] as usize;
        let name = self.bytes.get(self.at..open)?.trim_ascii_end().strip_suffix(b"=")?.trim_ascii();
        self.quotes = &rest[other + 1..];
        self.at = close + 1;
        Some((name, &self.bytes[open + 1..close]))
    }
}

pub struct Reader<'a> {
    bytes: &'a [u8],
    marks: &'a [u32],
    /// The next mark.
    next: usize,
    /// Where the text before it begins.
    at: usize,
}

enum Mark<'a> {
    Open(Tag<'a>),
    Close,
    /// What a CDATA section holds.
    Raw(&'a [u8]),
    End,
}

impl<'a> Reader<'a> {
    /// `marks` only lends its memory.
    pub fn new(bytes: &'a [u8], marks: &'a mut Vec<u32>) -> Self {
        marks::find(bytes, marks);
        Self { bytes, marks, next: 0, at: 0 }
    }

    /// The next child of `parent`, or `None` once `parent` has ended. A child has to be read to its own end, with
    /// this, [`text`](Self::text) or [`skip`](Self::skip), before the next one is asked for.
    #[inline]
    pub fn child(&mut self, parent: &Tag<'_>) -> Read<Option<Tag<'a>>> {
        if parent.empty {
            return Ok(None);
        }
        let document = parent.name.is_empty();
        loop {
            self.next_tag();
            match self.mark()? {
                Mark::Open(tag) => return Ok(Some(tag)),
                Mark::Close => return if document { Err(Bad) } else { Ok(None) },
                Mark::Raw(_) => {}
                Mark::End => return if document { Ok(None) } else { Err(Bad) },
            }
        }
    }

    #[inline]
    pub fn skip(&mut self, tag: &Tag<'_>) -> Read<()> {
        if tag.empty {
            return Ok(());
        }
        let mut depth = 1u32;
        loop {
            let start = self.next_tag();
            match self.bytes.get(start + 1) {
                Some(b'/') => {
                    self.end_tag()?;
                    depth -= 1;
                    if depth == 0 {
                        return Ok(());
                    }
                }
                Some(b'!' | b'?') => _ = self.declaration(start)?,
                Some(_) => {
                    let close = self.end_of_tag()?;
                    depth += (self.bytes[close - 1] != b'/') as u32;
                }
                None => return Err(Bad),
            }
        }
    }

    /// What `tag` says, as written and trimmed. Elements inside it are passed over.
    #[inline]
    pub fn text(&mut self, tag: &Tag<'_>) -> Read<&'a [u8]> {
        if tag.empty {
            return Ok(b"");
        }
        // Nearly always there is only text, and its end is the next mark.
        let from = self.at;
        let start = self.next_tag();
        if self.bytes.get(start + 1) == Some(&b'/') {
            self.end_tag()?;
            return Ok(self.bytes[from..start].trim_ascii());
        }
        self.at = from;
        self.text_or(tag, b"")
    }

    /// What `tag` says, or else what the `inner` element in it says.
    pub fn text_or(&mut self, tag: &Tag<'_>, inner: &[u8]) -> Read<&'a [u8]> {
        if tag.empty {
            return Ok(b"");
        }
        let mut found: &[u8] = b"";
        loop {
            let from = self.at;
            let start = self.next_tag();
            let mut piece = self.bytes[from..start].trim_ascii();
            match self.mark()? {
                Mark::Close => return Ok(if found.is_empty() { piece } else { found }),
                Mark::Open(child) if child.name == inner && !inner.is_empty() => piece = self.text(&child)?,
                Mark::Open(child) => self.skip(&child)?,
                Mark::Raw(raw) if piece.is_empty() => piece = raw,
                Mark::Raw(_) => {}
                Mark::End => return Err(Bad),
            }
            if found.is_empty() {
                found = piece;
            }
        }
    }

    /// The place of a mark, or the end.
    #[inline]
    fn mark_at(&self, index: usize) -> usize {
        self.marks.get(index).map_or(self.bytes.len(), |&at| at as usize)
    }

    /// To the next `<`, and where that is. Text may hold the other marks.
    #[inline]
    fn next_tag(&mut self) -> usize {
        loop {
            let at = self.mark_at(self.next);
            if at == self.bytes.len() || self.bytes[at] == b'<' {
                return at;
            }
            self.next += 1;
        }
    }

    /// Reads the markup that starts here. Comments and instructions are passed over as an empty CDATA section.
    #[inline]
    fn mark(&mut self) -> Read<Mark<'a>> {
        let start = self.mark_at(self.next);
        if start == self.bytes.len() {
            return Ok(Mark::End);
        }
        match self.bytes.get(start + 1) {
            Some(b'/') => {
                self.end_tag()?;
                Ok(Mark::Close)
            }
            Some(b'!' | b'?') => self.declaration(start).map(Mark::Raw),
            Some(_) => self.open(start).map(Mark::Open),
            None => Err(Bad),
        }
    }

    #[inline]
    fn end_tag(&mut self) -> Read<()> {
        let close = self.mark_at(self.next + 1);
        if self.bytes.get(close) != Some(&b'>') {
            return Err(Bad);
        }
        self.next += 2;
        self.at = close + 1;
        Ok(())
    }

    /// From its `<` past the end of a tag, and where that end is. A value may hold a `>`.
    #[inline]
    fn end_of_tag(&mut self) -> Read<usize> {
        let mut index = self.next + 1;
        loop {
            let &at = self.marks.get(index).ok_or(Bad)?;
            let mark = self.bytes[at as usize];
            index += 1;
            if mark == b'>' {
                self.next = index;
                self.at = at as usize + 1;
                return Ok(at as usize);
            }
            if mark == b'<' {
                return Err(Bad);
            }
            while self.bytes[*self.marks.get(index).ok_or(Bad)? as usize] != mark {
                index += 1;
            }
            index += 1;
        }
    }

    #[inline]
    fn open(&mut self, start: usize) -> Read<Tag<'a>> {
        let first = self.next + 1;
        let close = self.end_of_tag()?;
        let quotes = &self.marks[first..self.next - 1];
        let empty = self.bytes[close - 1] == b'/';
        let inside = &self.bytes[start + 1..close - empty as usize];

        let (from, end) = marks::name(&self.bytes[start + 1..], inside.len());
        Ok(Tag { name: &inside[from..end], bytes: self.bytes, quotes, from: (start + 1 + end) as u32, empty })
    }

    /// Past a comment, an instruction or a CDATA section, and what the last one holds.
    #[cold]
    fn declaration(&mut self, start: usize) -> Read<&'a [u8]> {
        let rest = &self.bytes[start..];
        let (from, until): (usize, &[u8]) = if rest.starts_with(b"<?") {
            (2, b"?>")
        } else if rest.starts_with(b"<!--") {
            (4, b"-->")
        } else if rest.starts_with(b"<![CDATA[") {
            (9, b"]]>")
        } else {
            return Err(Bad);
        };
        let length = memmem::find(&rest[from..], until).ok_or(Bad)?;
        self.at = start + from + length + until.len();
        while self.mark_at(self.next) < self.at {
            self.next += 1;
        }
        Ok(if from == 9 { rest[from..from + length].trim_ascii() } else { b"" })
    }
}

/// Free text with its entities resolved, as printable ASCII on one line. What is neither becomes a space.
pub fn plain(raw: &[u8], most: usize) -> Box<str> {
    let mut text = String::with_capacity(raw.len().min(most));
    let mut rest = raw;
    while let [first, after @ ..] = rest {
        if text.len() >= most {
            break;
        }
        rest = after;
        let shown = if *first == b'&' {
            let end = after.iter().take(8).position(|&b| b == b';');
            let name = end.map(|end| &after[..end]);
            let known = match name {
                Some(b"amp") => Some('&'),
                Some(b"lt") => Some('<'),
                Some(b"gt") => Some('>'),
                Some(b"quot") => Some('"'),
                Some(b"apos") => Some('\''),
                _ => None,
            };
            if let (Some(_), Some(end)) = (known, end) {
                rest = &after[end + 1..];
            }
            known.unwrap_or('&')
        } else if first.is_ascii_graphic() {
            *first as char
        } else {
            ' '
        };
        if shown != ' ' || !text.ends_with(' ') {
            text.push(shown);
        }
    }
    text.trim().into()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn names(xml: &str) -> Read<Vec<String>> {
        fn walk(reader: &mut Reader, parent: &Tag, out: &mut Vec<String>) -> Read<()> {
            while let Some(child) = reader.child(parent)? {
                out.push(String::from_utf8_lossy(child.name).into());
                walk(reader, &child, out)?;
            }
            Ok(())
        }
        let mut out = vec![];
        walk(&mut Reader::new(xml.as_bytes(), &mut vec![]), &Tag::DOCUMENT, &mut out)?;
        Ok(out)
    }

    #[test]
    fn walks_elements_whatever_their_prefix() {
        let xml = "<?xml version='1.0'?>\n<n:a xmlns:n=\"u\"><!-- <x> --><b at='1>2'/><n:c>t</n:c\n></n:a>\n";
        assert_eq!(names(xml).unwrap(), ["a", "b", "c"]);
    }

    #[test]
    fn reads_attributes_and_text() {
        let xml = b"<a one = \"1\"  two='t\"w'><b> 5 <!-- c --></b><c><![CDATA[ <7> ]]></c><d/><e>x<f>y</f></e></a>";
        let mut marks = vec![];
        let mut reader = Reader::new(xml, &mut marks);
        let root = reader.child(&Tag::DOCUMENT).unwrap().unwrap();
        assert_eq!(root.attribute(b"one"), Some(&b"1"[..]));
        assert_eq!(root.attribute(b"two"), Some(&b"t\"w"[..]));
        assert_eq!(root.attribute(b"three"), None);
        let mut texts = vec![];
        while let Some(child) = reader.child(&root).unwrap() {
            texts.push(reader.text(&child).unwrap());
        }
        assert_eq!(texts, [&b"5"[..], b"<7>", b"", b"x"]);
        assert!(reader.child(&Tag::DOCUMENT).unwrap().is_none());
    }

    #[test]
    fn skips_to_the_right_end() {
        let mut marks = vec![];
        let mut reader = Reader::new(b"<a><b><b>1</b><c/></b><d/></a>", &mut marks);
        let root = reader.child(&Tag::DOCUMENT).unwrap().unwrap();
        let b = reader.child(&root).unwrap().unwrap();
        reader.skip(&b).unwrap();
        assert_eq!(reader.child(&root).unwrap().unwrap().name, b"d");
    }

    #[test]
    fn refuses_what_is_cut_off_or_has_a_document_type() {
        for bad in ["<a>", "<a", "<a b=\"1", "<a><b></a", "</a>", "<", "<a><!-- ", "<!DOCTYPE a><a/>", "<a><![CDATA[x</a>"] {
            assert_eq!(names(bad), Err(Bad), "{bad}");
        }
    }

    #[test]
    fn makes_free_text_plain() {
        assert_eq!(&*plain(b" KTAA.\n\tA&amp;B..\xffKTBB&bogus; ", 100), "KTAA. A&B.. KTBB&bogus;");
        assert_eq!(plain(b"ABCDEFGH", 4).len(), 4);
    }
}
