//! American registrations and their transponder addresses, which are two ways to write one number.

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
    fn every_address_comes_back() {
        for number in FIRST..=LAST {
            let name = registration(number);
            assert!(name.is_some());
            assert_eq!(address(&name), Some(number), "{name:?}");
        }
    }
}
