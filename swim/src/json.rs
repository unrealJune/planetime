//! Writes the answers. The aircraft have the shape of readsb, which everything that shows aircraft can read.

use crate::news::{Sight, Status, Times, UNKNOWN};
use crate::sky::{Aircraft, Plan, Point};
use crate::tail;
use crate::text::{Registration, Text};

/// JSON without a tree in between. Commas look after themselves.
#[derive(Default)]
pub struct Json(Vec<u8>);

const DIGITS: &[u8; 200] = b"0001020304050607080910111213141516171819202122232425262728293031323334353637383940414243444546474849\
5051525354555657585960616263646566676869707172737475767778798081828384858687888990919293949596979899";

impl Json {
    pub fn with_capacity(bytes: usize) -> Self {
        Self(Vec::with_capacity(bytes))
    }

    pub fn into_bytes(self) -> Vec<u8> {
        self.0
    }

    #[inline]
    fn comma(&mut self) {
        if !matches!(self.0.last(), None | Some(b'{' | b'[' | b':')) {
            self.0.push(b',');
        }
    }

    #[inline]
    pub fn open(&mut self, bracket: u8) {
        self.comma();
        self.0.push(bracket);
    }

    #[inline]
    pub fn close(&mut self, bracket: u8) {
        self.0.push(bracket);
    }

    /// `name` is ours and needs no escaping.
    #[inline]
    pub fn name(&mut self, name: &str) {
        self.comma();
        self.0.push(b'"');
        self.0.extend_from_slice(name.as_bytes());
        self.0.extend_from_slice(b"\":");
    }

    /// A whole number of `10^-places`.
    #[inline]
    pub fn number(&mut self, value: i64, places: usize) {
        self.comma();
        self.digits(value, places);
    }

    #[inline]
    fn digits(&mut self, value: i64, places: usize) {
        if value < 0 {
            self.0.push(b'-');
        }
        // Written from the end of the first 24 bytes. The rest is there so that as many can be copied from anywhere.
        let mut text = [b'0'; 48];
        let (mut rest, mut at) = (value.unsigned_abs(), 24);
        while rest >= 100 {
            let pair = (rest % 100) as usize * 2;
            rest /= 100;
            at -= 2;
            text[at..at + 2].copy_from_slice(&DIGITS[pair..pair + 2]);
        }
        let pair = rest as usize * 2;
        at -= 2;
        text[at..at + 2].copy_from_slice(&DIGITS[pair..pair + 2]);
        at += (rest < 10) as usize;
        // At least one digit in front of the point.
        let point = 24 - places;
        at = at.min(point - 1);
        self.most::<24>(&text, at, point - at);
        if places > 0 {
            self.0.push(b'.');
            self.most::<8>(&text, point, places);
        }
    }

    /// Adds `length` bytes of `from`. Copying always the same number, and then giving back the rest, is much quicker
    /// than copying a few.
    #[inline(always)]
    fn most<const N: usize>(&mut self, from: &[u8], at: usize, length: usize) {
        let end = self.0.len() + length;
        if let Some(block) = from[at..].first_chunk::<N>() {
            self.0.extend_from_slice(block);
            self.0.truncate(end);
        }
    }

    /// Printable ASCII, which is all that gets this far.
    pub fn text(&mut self, text: &str) {
        self.comma();
        self.0.push(b'"');
        for &byte in text.as_bytes() {
            if byte == b'"' || byte == b'\\' {
                self.0.push(b'\\');
            }
            self.0.push(byte);
        }
        self.0.push(b'"');
    }

    /// A text made of letters, digits and dashes. `name` comes with everything around it.
    #[inline]
    fn plain<const N: usize, const M: usize>(&mut self, name: &[u8; M], text: &Text<N>) {
        if text.is_some() {
            self.0.extend_from_slice(name);
            self.most::<N>(text.padded(), 0, text.len());
            self.0.push(b'"');
        }
    }

    /// As it is painted on.
    fn registration<const M: usize>(&mut self, name: &[u8; M], registration: &Registration) {
        let Some(place) = tail::dash(registration) else { return self.plain(name, registration) };
        let (before, after) = registration.bytes().split_at(place);
        for part in [&name[..], before, b"-", after, b"\""] {
            self.0.extend_from_slice(part);
        }
    }

    #[inline]
    fn known<const M: usize>(&mut self, name: &[u8; M], value: i32, places: usize) {
        if value != UNKNOWN {
            self.0.extend_from_slice(name);
            self.digits(value as i64, places);
        }
    }

    #[inline]
    pub fn aircraft(&mut self, aircraft: &Aircraft, now: i64) {
        // More than any of them needs, so that nothing below has to ask for room.
        self.0.reserve(320);
        self.comma();
        self.0.extend_from_slice(b"{\"hex\":\"");
        let mut number = aircraft.address;
        if number == 0 {
            // No address, so a number of our own that is the same each time, marked as readsb marks those.
            self.0.push(b'~');
            number = aircraft.callsign.bytes().iter().fold(0x811C_9DC5, |hash: u32, &byte| (hash ^ byte as u32).wrapping_mul(0x0100_0193));
            number = (number >> 24) ^ (number & 0xFF_FFFF);
        }
        let digits: [u8; 6] = std::array::from_fn(|place| b"0123456789abcdef"[(number >> (20 - place * 4) & 15) as usize]);
        self.0.extend_from_slice(&digits);
        self.0.push(b'"');

        let fix = &aircraft.fix;
        self.plain(b",\"flight\":\"", &aircraft.callsign);
        self.registration(b",\"r\":\"", &aircraft.registration);
        self.plain(b",\"t\":\"", &aircraft.kind);
        if fix.ground {
            self.0.extend_from_slice(b",\"alt_baro\":\"ground\"");
        } else {
            self.known(b",\"alt_baro\":", fix.altitude, 0);
            self.known(b",\"baro_rate\":", fix.climb, 0);
        }
        self.known(b",\"gs\":", fix.speed, 0);
        self.known(b",\"track\":", fix.track, 1);
        if aircraft.squawk != Sight::NO_SQUAWK {
            let (high, low) = (aircraft.squawk as usize / 100 * 2, aircraft.squawk as usize % 100 * 2);
            self.0.extend_from_slice(b",\"squawk\":\"");
            self.0.extend_from_slice(&[DIGITS[high], DIGITS[high + 1], DIGITS[low], DIGITS[low + 1], b'"']);
        }
        self.known(b",\"lat\":", fix.lat, 5);
        self.known(b",\"lon\":", fix.lon, 5);
        self.0.extend_from_slice(b",\"seen_pos\":");
        self.digits((now - fix.at).max(0) / 100, 1);
        self.0.push(b'}');
    }

    fn times(&mut self, name: &str, times: &Times) {
        self.name(name);
        self.open(b'{');
        for (name, at) in [("scheduled", times.scheduled), ("estimated", times.estimated), ("actual", times.actual)] {
            if at != 0 {
                self.name(name);
                self.number(at, 0);
            }
        }
        self.close(b'}');
    }

    pub fn plan(&mut self, plan: &Plan) {
        self.open(b'{');
        // First, because what follows begins with its own comma.
        self.name("updated");
        self.number(plan.at, 0);
        let status = match plan.status {
            Status::Unknown => "unknown",
            Status::Scheduled => "scheduled",
            Status::EnRoute => "en-route",
            Status::Landed => "landed",
            Status::Cancelled => "canceled",
        };
        self.name("status");
        self.text(status);
        self.plain(b",\"origin\":\"", &plan.origin);
        self.plain(b",\"destination\":\"", &plan.destination);
        self.registration(b",\"registration\":\"", &plan.registration);
        self.times("departure", &plan.departure);
        self.times("arrival", &plan.arrival);
        self.known(b",\"altitude\":", plan.altitude, 0);
        if let Some(route) = &plan.route {
            self.name("route");
            self.text(route);
        }
        self.close(b'}');
    }

    /// `[seconds, latitude, longitude, feet or null]` for each point.
    pub fn trail(&mut self, trail: &[Point]) {
        self.open(b'[');
        for point in trail {
            self.open(b'[');
            self.number(point.at as i64, 0);
            self.number(point.lat as i64, 5);
            self.number(point.lon as i64, 5);
            if point.altitude == UNKNOWN {
                self.0.extend_from_slice(b",null");
            } else {
                self.number(point.altitude as i64, 0);
            }
            self.close(b']');
        }
        self.close(b']');
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn writes_numbers() {
        for (value, places, text) in [
            (0, 0, "0"),
            (7, 0, "7"),
            (-12, 0, "-12"),
            (100, 0, "100"),
            (i64::MIN, 0, "-9223372036854775808"),
            (-8477639, 5, "-84.77639"),
            (5, 5, "0.00005"),
            (0, 1, "0.0"),
            (-50, 2, "-0.50"),
            (1234567, 1, "123456.7"),
        ] {
            let mut json = Json::default();
            json.number(value, places);
            assert_eq!(String::from_utf8(json.into_bytes()).unwrap(), text);
        }
    }

    #[test]
    fn escapes_text() {
        let mut json = Json::default();
        json.open(b'{');
        json.name("a");
        json.text("b\"c\\");
        json.name("d");
        json.open(b'[');
        json.number(1, 0);
        json.number(2, 0);
        json.close(b']');
        json.close(b'}');
        assert_eq!(json.into_bytes(), br#"{"a":"b\"c\\","d":[1,2]}"#);
    }
}
