//! Numbers and times as the FAA writes them, read without going through floating point.

/// A decimal as a whole number of `10^-PLACES`, rounded. `None` for anything that is not entirely a number.
#[inline]
pub fn fixed<const PLACES: u32>(raw: &[u8]) -> Option<i64> {
    let raw = raw.trim_ascii();
    let (negative, digits) = match raw {
        [b'-', rest @ ..] => (true, rest),
        [b'+', rest @ ..] => (false, rest),
        _ => (false, raw),
    };
    if digits.is_empty() || digits.len() > 24 {
        return None;
    }

    let mut value = 0i64;
    let mut index = 0;
    while index < digits.len() && digits[index] != b'.' {
        let digit = digits[index].wrapping_sub(b'0');
        if digit > 9 || index >= 12 {
            return None;
        }
        value = value * 10 + digit as i64;
        index += 1;
    }
    let whole = index;
    let fraction = digits.get(index + 1..).unwrap_or(&[]);
    if whole == 0 && fraction.is_empty() {
        return None;
    }

    let mut left = PLACES;
    let mut up = false;
    for (place, &byte) in fraction.iter().enumerate() {
        let digit = byte.wrapping_sub(b'0');
        if digit > 9 {
            return None;
        }
        if left > 0 {
            value = value * 10 + digit as i64;
            left -= 1;
        } else if place as u32 == PLACES {
            up = digit >= 5;
        }
    }
    value = value * 10i64.pow(left) + up as i64;
    Some(if negative { -value } else { value })
}

#[inline]
pub fn whole(raw: &[u8]) -> Option<i32> {
    fixed::<0>(raw).and_then(|n| i32::try_from(n).ok())
}

/// A 24-bit aircraft address. Zero, which transponders without one send, is none.
#[inline]
pub fn address(raw: &[u8]) -> Option<u32> {
    let raw = raw.trim_ascii();
    if raw.len() != 6 {
        return None;
    }
    let mut value = 0;
    for &byte in raw {
        value = value << 4 | (byte as char).to_digit(16)?;
    }
    (value != 0 && value != 0xFF_FFFF).then_some(value)
}

/// `2030-01-02T03:04:05.678Z`, with or without the fraction and the zone, as milliseconds since 1970.
#[inline]
pub fn time(raw: &[u8]) -> Option<i64> {
    let raw = raw.trim_ascii();
    let (head, tail) = raw.split_first_chunk::<19>()?;
    if head[4] != b'-' || head[7] != b'-' || head[10] != b'T' || head[13] != b':' || head[16] != b':' {
        return None;
    }
    // Every digit at once: what is not one leaves a bit above nine.
    let mut wrong = 0u8;
    let mut two = |at: usize| {
        let (a, b) = (head[at].wrapping_sub(b'0'), head[at + 1].wrapping_sub(b'0'));
        wrong |= (a > 9) as u8 | (b > 9) as u8;
        a as i64 * 10 + b as i64
    };
    let year = two(0) * 100 + two(2);
    let (month, day, hour, minute, second) = (two(5), two(8), two(11), two(14), two(17));
    if wrong != 0 || !(1..=12).contains(&month) || !(1..=31).contains(&day) || hour > 23 || minute > 59 || second > 60 {
        return None;
    }

    let mut tail = tail;
    let mut millis = 0;
    if let [b'.', rest @ ..] = tail {
        let digits = rest.iter().take_while(|b| b.is_ascii_digit()).count();
        if digits == 0 {
            return None;
        }
        for digit in rest[..digits].iter().copied().chain([b'0'; 3]).take(3) {
            millis = millis * 10 + (digit - b'0') as i64;
        }
        tail = &rest[digits..];
    }
    let offset = match tail {
        [] | [b'Z'] => 0,
        [sign @ (b'+' | b'-'), h1, h2, b':', m1, m2] if [h1, h2, m1, m2].iter().all(|b| b.is_ascii_digit()) => {
            let minutes = ((h1 - b'0') as i64 * 10 + (h2 - b'0') as i64) * 60 + (m1 - b'0') as i64 * 10 + (m2 - b'0') as i64;
            if *sign == b'+' { minutes } else { -minutes }
        }
        _ => return None,
    };

    // Days since 1970 in the proleptic Gregorian calendar, with years that begin in March.
    let shifted = year - (month <= 2) as i64;
    let era = shifted.div_euclid(400);
    let of_era = shifted - era * 400;
    let of_year = (153 * (month + if month > 2 { -3 } else { 9 }) + 2) / 5 + day - 1;
    let days = era * 146_097 + of_era * 365 + of_era / 4 - of_era / 100 + of_year - 719_468;
    Some((((days * 24 + hour) * 60 + minute - offset) * 60 + second) * 1000 + millis)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn decimals() {
        assert_eq!(fixed::<5>(b"-84.776389"), Some(-8_477_639));
        assert_eq!(fixed::<5>(b"32.6"), Some(3_260_000));
        assert_eq!(fixed::<5>(b"7"), Some(700_000));
        assert_eq!(fixed::<0>(b"412.5"), Some(413));
        assert_eq!(fixed::<0>(b"38000.0"), Some(38_000));
        assert_eq!(fixed::<0>(b"-190.0"), Some(-190));
        assert_eq!(fixed::<1>(b".25"), Some(3));
        for bad in ["", "-", ".", "1e5", "12a", "1.2.3", "NaN", "9999999999999", "1.x"] {
            assert_eq!(fixed::<5>(bad.as_bytes()), None, "{bad}");
        }
    }

    #[test]
    fn times() {
        assert_eq!(time(b"1970-01-01T00:00:00Z"), Some(0));
        assert_eq!(time(b"2030-01-02T03:04:05.678Z"), Some(1_893_553_445_678));
        assert_eq!(time(b"2024-02-29T23:59:59Z"), Some(1_709_251_199_000));
        assert_eq!(time(b"2030-01-02T03:04:05.1234567Z"), Some(1_893_553_445_123));
        assert_eq!(time(b"2030-01-02T03:04:05.5"), Some(1_893_553_445_500));
        assert_eq!(time(b"2030-01-02T05:04:05+02:00"), Some(1_893_553_445_000));
        for bad in [
            "",
            "2030-01-02",
            "2030-13-02T03:04:05Z",
            "2030-01-02 03:04:05Z",
            "2030-01-02T03:04:0xZ",
            "2030-01-02T03:04:05.Z",
            "2030-01-02T03:04:05Q",
        ] {
            assert_eq!(time(bad.as_bytes()), None, "{bad}");
        }
    }

    #[test]
    fn addresses() {
        assert_eq!(address(b"a1b2c3"), Some(0xA1B2C3));
        for bad in ["", "000000", "FFFFFF", "A1B2C", "A1B2C3D", "A1B2CG"] {
            assert_eq!(address(bad.as_bytes()), None, "{bad}");
        }
    }
}
