//! Registrations. The American ones and their transponder addresses are two ways to write one number, and the others
//! are painted on with a dash that the FAA leaves out.

use crate::text::Registration;

const FIRST: u32 = 0xA0_0001;
const LAST: u32 = 0xAD_F7C7;
/// Letters after a number: none, one of 24, or two. I and O are not used.
const SUFFIXES: u32 = 1 + 24 * 25;
const LETTERS: &[u8; 24] = b"ABCDEFGHJKLMNPQRSTUVWXYZ";
/// How many registrations begin with a digit in each of the first four places.
const SPAN: [u32; 4] = [101_711, 10_111, 951, 35];

/// The registration that belongs to an address, if it is an American one.
pub fn registration(address: u32) -> Registration {
    if !(FIRST..=LAST).contains(&address) {
        return Registration::NONE;
    }
    let mut text = [0u8; 6];
    text[0] = b'N';
    let mut length = 1;
    let mut rest = address - FIRST;

    for (place, span) in SPAN.into_iter().enumerate() {
        // The first digit is never zero.
        text[length] = b'0' + (rest / span) as u8 + (place == 0) as u8;
        length += 1;
        rest %= span;
        let letters = if place < 3 { SUFFIXES } else { 25 };
        if rest < letters {
            if rest > 0 {
                let (first, second) = if place < 3 { ((rest - 1) / 25, (rest - 1) % 25) } else { (rest - 1, 0) };
                text[length] = LETTERS[first as usize];
                length += 1;
                if second > 0 {
                    text[length] = LETTERS[second as usize - 1];
                    length += 1;
                }
            }
            return Registration::new(&text[..length]);
        }
        rest -= letters;
    }
    text[length] = b'0' + rest as u8;
    Registration::new(&text[..length + 1])
}

/// The address that belongs to an American registration.
pub fn address(registration: &Registration) -> Option<u32> {
    let [b'N', rest @ ..] = registration.bytes() else { return None };
    let digits = rest.iter().take_while(|byte| byte.is_ascii_digit()).count();
    let (digits, letters) = rest.split_at(digits);
    if digits.is_empty() || digits[0] == b'0' || digits.len() + letters.len() > 5 || letters.len() > 2 {
        return None;
    }

    let mut offset = 0;
    for (place, digit) in digits.iter().enumerate() {
        let digit = (digit - b'0') as u32;
        offset += match SPAN.get(place) {
            Some(span) => (digit - (place == 0) as u32) * span,
            None => digit,
        };
        // Past the letters that could have followed the digit before.
        if place > 0 {
            offset += if place <= 3 { SUFFIXES } else { 25 };
        }
    }
    if let [first, more @ ..] = letters {
        let index = |letter: &u8| LETTERS.iter().position(|known| known == letter).map(|at| at as u32);
        offset += 1 + index(first)? * if digits.len() <= 3 { 25 } else { 1 };
        if let [second] = more {
            offset += 1 + index(second)?;
        }
    }
    Some(FIRST + offset)
}

/// Where a dash follows two characters. The short names are in between: `B-`, `C-F`, `C-G`, `C-I` and so on.
const PAIRS: &str = "3A 3B 3C 3D 3X 4K 4L 4O 4R 4X 5A 5B 5H 5N 5R 5T 5U 5V 5W 5X 5Y 6O 6V 6Y 7O 7P 7Q 7T 8P 8Q 8R 9A 9G 9H 9J 9K 9L 9M 9N \
9Q 9U 9V 9Y A2 A3 A5 A6 A7 A8 AP C2 C5 C6 C9 CC CN CP CS CU CX D2 D4 D6 E3 E5 E7 EC EI EJ EK EP ER ES ET EW EX EY EZ H4 HA HB HC HH HK HP \
HR HS HZ J2 J3 J5 J6 J7 J8 JU JY LN LV LX LY LZ OB OD OE OH OK OM OO OY P2 P4 PH PJ PK PP PR PS PT PU PZ RA RP S2 S5 S7 S9 SE SP SU SX T2 \
T3 T7 TC TF TG TI TJ TL TN TR TS TT TU TY TZ UP UR V2 V3 V4 V5 V6 V7 V8 VH VN VP VQ VT XA XB XC XT XU XY XZ YA YI YJ YK YL YN YR YS YU Z3 \
ZA ZK ZP ZS";

/// How many characters come before the dash that belongs into this registration. `None` if it has one, or needs none:
/// American, Japanese and Korean ones don't, and neither do military numbers.
pub fn dash(registration: &Registration) -> Option<usize> {
    let name = registration.bytes();
    if name.len() < 4 || name.contains(&b'-') {
        return None;
    }
    match name {
        [b'A', b'9', b'C', ..] | [b'A', b'4', b'O', ..] => Some(3),
        [b'B' | b'F' | b'G' | b'I' | b'M' | b'2', ..] => Some(1),
        [b'C', b'F' | b'G' | b'I', ..] => Some(1),
        [b'D', second, ..] if second.is_ascii_uppercase() => Some(1),
        _ => PAIRS.as_bytes().chunks(3).any(|pair| pair[..2] == name[..2]).then_some(2),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn knows_the_ends_and_the_middle() {
        for (name, number) in [("N1", 0xA00001), ("N1A", 0xA00002), ("N12345", 0xA061D9), ("N99999", 0xADF7C7)] {
            assert_eq!(registration(number).as_str(), name);
            assert_eq!(address(&Registration::new(name.as_bytes())), Some(number));
        }
        assert!(registration(0xA00000).is_none());
        assert!(registration(0xADF7C8).is_none());
        for bad in ["N", "N0", "N012", "NABC", "N1I", "N123456", "N1234AB", "C-FABC"] {
            assert_eq!(address(&Registration::new(bad.as_bytes())), None, "{bad}");
        }
    }

    #[test]
    fn puts_dashes_where_they_are_painted() {
        for painted in [
            "C-FEJY", "C-GABC", "CC-BGA", "CN-RGA", "CS-TUB", "D-AIXA", "D2-TEV", "F-GSPA", "G-VIIA", "I-ADJQ", "B-2077", "B-HNR",
            "M-ABCD", "2-ABCD", "XA-SSR", "EI-DEA", "PH-BHA", "9V-SKA", "A6-EDA", "A7-BAA", "A9C-FG", "4X-EDA", "VP-CXX", "ZK-NZE",
            "HB-JNA", "TC-JJA",
        ] {
            let plain = Registration::new(painted.as_bytes()).plain();
            assert_eq!(plain.as_str(), painted.replace('-', ""));
            assert_eq!(dash(&plain), painted.find('-'), "{painted}");
            assert_eq!(dash(&Registration::new(painted.as_bytes())), None);
        }
        // Painted on without one, or nothing that we know.
        for name in ["N3764D", "N1", "JA873A", "HL7611", "YV1234", "058152", "168003", "UK67001", "QQ123", "C1", ""] {
            assert_eq!(dash(&Registration::new(name.as_bytes())), None, "{name}");
        }
    }

    #[test]
    fn every_address_comes_back() {
        for number in FIRST..=LAST {
            let name = registration(number);
            assert!(name.is_some());
            assert_eq!(address(&name), Some(number), "{name:?}");
        }
    }
}
