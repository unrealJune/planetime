//! From the FAA's XML to [`news`](crate::news). One module for each kind of message.
//!
//! These follow the public descriptions of the formats and leave out what Planetime does not show.

mod fixm;
mod smes;
mod tais;
mod tfms;

use std::cell::Cell;

use crate::news::{Feed, Hear};
use crate::xml::{Bad, Read, Reader, Tag};

/// Reads one message. What came before a fault has been heard. `None` is a kind of message we have no use for.
pub fn read(message: &[u8], hear: &mut impl Hear) -> Read<Option<Feed>> {
    thread_local!(static MARKS: Cell<Vec<u32>> = const { Cell::new(Vec::new()) });
    let mut marks = MARKS.take();
    let result = walk(&mut Reader::new(message, &mut marks), hear);
    MARKS.set(marks);
    result
}

fn walk(reader: &mut Reader<'_>, hear: &mut impl Hear) -> Read<Option<Feed>> {
    let root = reader.child(&Tag::DOCUMENT)?.ok_or(Bad)?;
    let feed = match root.name {
        b"MessageCollection" => {
            fixm::collection(reader, &root, hear)?;
            Feed::EnRoute
        }
        b"TATrackAndFlightPlan" => {
            tais::tracks(reader, &root, hear)?;
            Feed::Terminal
        }
        b"asdexMsg" => {
            smes::movements(reader, &root, hear)?;
            Feed::Surface
        }
        b"tfmDataService" => {
            tfms::service(reader, &root, hear)?;
            Feed::Flow
        }
        _ => return Ok(None),
    };
    Ok(Some(feed))
}

/// Four octal digits, kept as they are spoken: "7700" is 7700.
#[inline]
fn squawk(raw: &[u8]) -> u16 {
    match raw {
        [a, b, c, d] if raw.iter().all(|digit| (b'0'..=b'7').contains(digit)) => {
            let digit = |&byte: &u8| (byte - b'0') as u16;
            digit(a) * 1000 + digit(b) * 100 + digit(c) * 10 + digit(d)
        }
        _ => crate::news::Sight::NO_SQUAWK,
    }
}
