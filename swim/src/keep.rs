//! What is left of the sky over a restart: the flights in the air, with where they have been and their plans, in one
//! small file. Everything else comes again by itself within minutes, and so would be a waste to write down.
//!
//! Numbers are as long as they have to be, and each place is written as its distance from where the two before it lead.
//! That comes to five or six bytes a place, and general compression would not take off much more.

use std::fs::{self, File};
use std::hash::Hasher;
use std::io::{ErrorKind, Write};
use std::path::Path;

use crate::hash::Quick;
use crate::news::{Feed, Fix, Status, Times, UNKNOWN};
use crate::sky::{Aircraft, EARLY, GONE, LONGEST_ROUTE, MOST_AIRCRAFT, MOST_POINTS, Plan, Point, Sky};
use crate::text::Text;

/// What the file begins with. A new way to write it gets a new number, and older files are then not read.
const MARK: &[u8; 8] = b"swimsky1";
/// Several times what the busiest sky takes.
const MOST_BYTES: u64 = 32 << 20;

#[derive(Default)]
pub struct Kept {
    /// When it was kept.
    pub at: i64,
    pub flights: Vec<Flight>,
    /// All trails, one after the other.
    pub trails: Vec<Point>,
}

pub struct Flight {
    pub now: Aircraft,
    pub plan: Option<Plan>,
    /// How many points its trail has. At least one.
    pub points: usize,
}

/// Writes the file anew and returns its size. Whatever happens, there is the old one or the new one.
pub fn save(folder: &Path, kept: &Kept) -> std::io::Result<usize> {
    let (new, name) = (folder.join("sky.new"), folder.join("sky"));
    let bytes = kept.write();
    fs::create_dir_all(folder)?;
    let mut file = File::create(&new)?;
    file.write_all(&bytes)?;
    file.sync_all()?;
    fs::rename(new, name)?;
    Ok(bytes.len())
}

/// Brings back what was kept, and returns how many flights that are. An error says why it is of no use.
pub fn load(folder: &Path, sky: &mut Sky, now: i64) -> Result<usize, String> {
    let name = folder.join("sky");
    let bytes = match fs::metadata(&name).and_then(|file| if file.len() > MOST_BYTES { Ok(vec![]) } else { fs::read(&name) }) {
        Ok(bytes) => bytes,
        Err(error) if error.kind() == ErrorKind::NotFound => return Ok(0),
        Err(error) => return Err(error.to_string()),
    };
    sky.recall(Kept::read(&bytes, now)?, now);
    Ok(sky.aircraft())
}

fn checksum(bytes: &[u8]) -> u64 {
    let mut hash = Quick::default();
    hash.write(bytes);
    hash.write_u64(bytes.len() as u64);
    hash.finish()
}

/// Where the line through two points is at `at`.
fn ahead(before: Option<&Point>, last: &Point, at: i64) -> (i64, i64) {
    let (lat, lon) = (last.lat as i64, last.lon as i64);
    let Some(before) = before else { return (lat, lon) };
    let (passed, next) = ((last.at as i64 - before.at as i64).max(1), at - last.at as i64);
    (lat + (lat - before.lat as i64) * next / passed, lon + (lon - before.lon as i64) * next / passed)
}

impl Kept {
    pub fn write(&self) -> Vec<u8> {
        let mut to = Writer { bytes: Vec::with_capacity(64 + self.flights.len() * 160 + self.trails.len() * 7), at: self.at };
        to.bytes.extend_from_slice(MARK);
        to.bytes.extend_from_slice(&self.at.to_le_bytes());
        to.number(self.flights.len() as u64);
        let mut trails = &self.trails[..];
        for flight in &self.flights {
            let (trail, rest) = trails.split_at(flight.points);
            trails = rest;
            to.aircraft(&flight.now);
            to.trail(trail);
            to.number(flight.plan.is_some() as u64);
            if let Some(plan) = &flight.plan {
                to.plan(plan);
            }
        }
        let sum = checksum(&to.bytes);
        to.bytes.extend_from_slice(&sum.to_le_bytes());
        to.bytes
    }

    /// Takes nothing that the sky could not have held itself.
    pub fn read(bytes: &[u8], now: i64) -> Result<Self, &'static str> {
        const BROKEN: &str = "it is broken";
        let Some((MARK, rest)) = bytes.split_first_chunk() else { return Err("it is not one of this version's files") };
        let (body, sum) = rest.split_last_chunk().ok_or(BROKEN)?;
        if u64::from_le_bytes(*sum) != checksum(&bytes[..bytes.len() - sum.len()]) {
            return Err(BROKEN);
        }
        let (at, body) = body.split_first_chunk().ok_or(BROKEN)?;
        let at = i64::from_le_bytes(*at);
        if at <= now - GONE {
            return Err("it is too old");
        }
        if at > now + EARLY {
            return Err("it is from the future");
        }
        let mut from = Reader { bytes: body, at };
        from.kept().filter(|_| from.bytes.is_empty()).ok_or(BROKEN)
    }
}

/// Times are written as how long ago they were.
struct Writer {
    bytes: Vec<u8>,
    at: i64,
}

impl Writer {
    #[inline]
    fn number(&mut self, mut value: u64) {
        while value > 0x7F {
            self.bytes.push(value as u8 | 0x80);
            value >>= 7;
        }
        self.bytes.push(value as u8);
    }

    /// Small either way from zero.
    #[inline]
    fn signed(&mut self, value: i64) {
        self.number((value << 1 ^ value >> 63) as u64);
    }

    fn maybe(&mut self, value: Option<i64>) {
        match value {
            Some(value) => self.number((value << 1 ^ value >> 63) as u64 + 1),
            None => self.number(0),
        }
    }

    fn known(&mut self, value: i32) {
        self.maybe((value != UNKNOWN).then_some(value as i64));
    }

    fn time(&mut self, time: i64) {
        self.maybe((time != 0).then_some(self.at - time));
    }

    fn text(&mut self, text: &[u8]) {
        self.number(text.len() as u64);
        self.bytes.extend_from_slice(text);
    }

    fn aircraft(&mut self, Aircraft { address, squawk, feed, callsign, registration, kind, fix }: &Aircraft) {
        for name in [callsign.bytes(), registration.bytes(), kind.bytes()] {
            self.text(name);
        }
        self.number(*address as u64);
        self.number(*squawk as u64);
        self.number((*feed as u64) << 1 | fix.ground as u64);
        self.time(fix.at);
        self.signed(fix.lat as i64);
        self.signed(fix.lon as i64);
        for value in [fix.altitude, fix.speed, fix.track, fix.climb] {
            self.known(value);
        }
    }

    fn trail(&mut self, trail: &[Point]) {
        self.number(trail.len() as u64);
        let mut height = 0;
        for (index, point) in trail.iter().enumerate() {
            let (lat, lon) = match index.checked_sub(1).map(|last| &trail[last]) {
                Some(last) => {
                    self.number(point.at.saturating_sub(last.at) as u64);
                    ahead(index.checked_sub(2).map(|before| &trail[before]), last, point.at as i64)
                }
                None => {
                    self.signed(self.at / 1000 - point.at as i64);
                    (0, 0)
                }
            };
            self.signed(point.lat as i64 - lat);
            self.signed(point.lon as i64 - lon);
            self.maybe((point.altitude != UNKNOWN).then_some(point.altitude as i64 - height));
            if point.altitude != UNKNOWN {
                height = point.altitude as i64;
            }
        }
    }

    fn plan(&mut self, plan: &Plan) {
        self.bytes.extend_from_slice(&plan.key.to_le_bytes());
        self.time(plan.at);
        self.time(plan.flow_at);
        self.number(plan.status as u64);
        for name in [plan.registration.bytes(), plan.kind.bytes(), plan.origin.bytes(), plan.destination.bytes()] {
            self.text(name);
        }
        self.number(plan.address as u64);
        for times in [&plan.departure, &plan.arrival] {
            for time in [times.scheduled, times.estimated, times.actual] {
                self.time(time);
            }
        }
        self.known(plan.altitude);
        self.text(plan.route.as_deref().unwrap_or("").as_bytes());
    }
}

struct Reader<'a> {
    bytes: &'a [u8],
    at: i64,
}

impl<'a> Reader<'a> {
    #[inline]
    fn number(&mut self) -> Option<u64> {
        let mut value = 0;
        for place in (0..64).step_by(7) {
            let (&byte, rest) = self.bytes.split_first()?;
            self.bytes = rest;
            value |= ((byte & 0x7F) as u64) << place;
            if byte < 0x80 {
                return Some(value);
            }
        }
        None
    }

    #[inline]
    fn signed(&mut self) -> Option<i64> {
        self.number().map(|value| (value >> 1) as i64 ^ -((value & 1) as i64))
    }

    fn maybe(&mut self) -> Option<Option<i64>> {
        self.number().map(|value| value.checked_sub(1).map(|value| (value >> 1) as i64 ^ -((value & 1) as i64)))
    }

    fn known(&mut self) -> Option<i32> {
        self.maybe()?.map_or(Some(UNKNOWN), |value| value.try_into().ok())
    }

    fn time(&mut self) -> Option<i64> {
        // A year has four digits.
        self.maybe()?.map_or(Some(0), |ago| self.at.checked_sub(ago).filter(|time| time.unsigned_abs() < 1 << 50))
    }

    fn count(&mut self, most: usize) -> Option<usize> {
        self.number()?.try_into().ok().filter(|count| *count <= most)
    }

    fn text(&mut self, most: usize) -> Option<&'a [u8]> {
        let length = self.count(most)?;
        let (text, rest) = self.bytes.split_at_checked(length)?;
        self.bytes = rest;
        Some(text)
    }

    fn name<const N: usize>(&mut self) -> Option<Text<N>> {
        let raw = self.text(N)?;
        Some(Text::new(raw)).filter(|name| name.bytes() == raw)
    }

    /// 24 bits.
    fn address(&mut self) -> Option<u32> {
        self.count(0xFF_FFFF).map(|address| address as u32)
    }

    fn kept(&mut self) -> Option<Kept> {
        let count = self.count(MOST_AIRCRAFT)?;
        let mut kept = Kept { at: self.at, flights: Vec::with_capacity(count), trails: Vec::with_capacity(self.bytes.len() / 6) };
        for _ in 0..count {
            let now = self.aircraft()?;
            let points = self.trail(&mut kept.trails)?;
            let plan = if self.count(1)? == 1 { Some(self.plan()?) } else { None };
            kept.flights.push(Flight { now, plan, points });
        }
        Some(kept)
    }

    fn aircraft(&mut self) -> Option<Aircraft> {
        let (callsign, registration, kind) = (self.name()?, self.name()?, self.name()?);
        let (address, squawk) = (self.address()?, self.number()?.try_into().ok()?);
        let source = self.count(Feed::ALL.len() * 2 - 1)?;
        let fix = Fix {
            at: self.time()?,
            lat: self.signed()?.try_into().ok()?,
            lon: self.signed()?.try_into().ok()?,
            altitude: self.known()?,
            speed: self.known()?,
            track: self.known()?,
            climb: self.known()?,
            ground: source & 1 == 1,
        };
        let known = callsign.is_some() && fix.is_somewhere() && fix.at <= self.at + EARLY;
        known.then_some(Aircraft { address, squawk, feed: Feed::ALL[source >> 1], callsign, registration, kind, fix })
    }

    fn trail(&mut self, trails: &mut Vec<Point>) -> Option<usize> {
        let count = self.count(MOST_POINTS).filter(|count| *count > 0)?;
        let first = trails.len();
        let mut height = 0;
        for _ in 0..count {
            let (at, (lat, lon)) = match &trails[first..] {
                [] => ((self.at / 1000).checked_sub(self.signed()?)?, (0, 0)),
                [earlier @ .., last] => {
                    let at = (last.at as i64).checked_add_unsigned(self.number()?)?;
                    (at, if at <= u32::MAX as i64 { ahead(earlier.last(), last, at) } else { return None })
                }
            };
            let (lat, lon) = (lat.checked_add(self.signed()?)?, lon.checked_add(self.signed()?)?);
            let altitude = match self.maybe()? {
                Some(change) => {
                    height = change.checked_add(height).filter(|height| *height > UNKNOWN as i64)?;
                    height.try_into().ok()?
                }
                None => UNKNOWN,
            };
            if at > (self.at + EARLY) / 1000 || lat.abs() > 9_000_000 || lon.abs() > 18_000_000 {
                return None;
            }
            trails.push(Point { at: at.try_into().ok()?, lat: lat as i32, lon: lon as i32, altitude });
        }
        Some(count)
    }

    fn plan(&mut self) -> Option<Plan> {
        let (key, rest) = self.bytes.split_first_chunk()?;
        self.bytes = rest;
        let (at, flow_at) = (self.time()?, self.time()?);
        let status = [Status::Unknown, Status::Scheduled, Status::EnRoute, Status::Landed, Status::Cancelled][self.count(4)?];
        let (registration, kind, origin, destination) = (self.name()?, self.name()?, self.name()?, self.name()?);
        let address = self.address()?;
        let mut times = || Some(Times { scheduled: self.time()?, estimated: self.time()?, actual: self.time()? });
        let (departure, arrival) = (times()?, times()?);
        let altitude = self.known()?;
        let route = self.text(LONGEST_ROUTE)?;
        let route = std::str::from_utf8(route).ok().filter(|_| route.iter().all(|byte| (b' '..=b'~').contains(byte)))?;
        Some(Plan {
            key: u64::from_le_bytes(*key),
            at,
            flow_at,
            // The next message with a route replaces it, whether or not it is the same one.
            route_hash: 0,
            status,
            registration,
            address,
            kind,
            origin,
            destination,
            departure,
            arrival,
            altitude,
            route: (!route.is_empty()).then(|| route.into()),
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::fake::Fake;
    use crate::feeds;
    use crate::sky::Visible;

    const T: i64 = 1_893_553_445_678;

    fn some() -> Vec<u8> {
        let mut sky = Sky::new(Visible::AllBut(Default::default()));
        let fake = Fake::new(3, T - 3_600_000);
        for index in 0..3 {
            feeds::read(fake.filed(index, T).as_bytes(), &mut sky).unwrap();
        }
        for at in (T - 3_600_000..=T).step_by(90_000) {
            sky.now = at;
            feeds::read(fake.flow(0..3, at).as_bytes(), &mut sky).unwrap();
            feeds::read(fake.en_route(0..3, at).as_bytes(), &mut sky).unwrap();
        }
        let kept = sky.keep(T);
        assert!(kept.flights.len() == 3 && kept.trails.len() > 60 && kept.flights.iter().all(|flight| flight.plan.is_some()));
        kept.write()
    }

    #[test]
    fn reads_what_it_wrote() {
        let bytes = some();
        let kept = Kept::read(&bytes, T + 60_000).ok().unwrap();
        assert_eq!(kept.at, T);
        assert!(kept.write() == bytes);
    }

    #[test]
    fn numbers_come_back() {
        let mut to = Writer { bytes: vec![], at: T };
        let wide = [0, 1, -1, 63, -64, 64, 8_191, 1 << 40, i64::MAX / 2, i64::MIN / 2];
        for value in wide {
            to.signed(value);
            to.maybe(Some(value));
            to.maybe(None);
        }
        for value in [UNKNOWN, 0, -5, i32::MAX, i32::MIN + 1] {
            to.known(value);
        }
        for time in [0, T, T - 7, T + 9, -62_135_596_800_000] {
            to.time(time);
        }
        let mut from = Reader { bytes: &to.bytes, at: T };
        for value in wide {
            assert_eq!((from.signed(), from.maybe(), from.maybe()), (Some(value), Some(Some(value)), Some(None)));
        }
        for value in [UNKNOWN, 0, -5, i32::MAX, i32::MIN + 1] {
            assert_eq!(from.known(), Some(value));
        }
        for time in [0, T, T - 7, T + 9, -62_135_596_800_000] {
            assert_eq!(from.time(), Some(time));
        }
        assert_eq!(from.number(), None);
        assert_eq!(Reader { bytes: &[0xFF; 12], at: T }.number(), None, "it has to end somewhere");
    }

    #[test]
    fn takes_no_other_file() {
        let bytes = some();
        let why = |bytes: &[u8], now: i64| Kept::read(bytes, now).err();
        assert_eq!(why(&bytes, T + GONE - 1), None);
        assert_eq!(why(&bytes, T + GONE), Some("it is too old"));
        assert_eq!(why(&bytes, T - EARLY - 1), Some("it is from the future"));
        for length in 0..bytes.len() {
            assert!(why(&bytes[..length], T).is_some(), "cut off after {length}");
        }
        for place in 0..bytes.len() {
            let mut other = bytes.clone();
            other[place] ^= 1 << (place % 8);
            assert!(why(&other, T).is_some(), "another byte at {place}");
        }
        assert!(why(&[bytes.clone(), vec![0]].concat(), T).is_some());
        assert!(why(b"PNG and so on, which is no sky at all", T).is_some());
    }

    /// As if somebody had written it on purpose: the sum is right and the values are not.
    #[test]
    fn checks_every_value() {
        let bytes = some();
        let body = bytes.len() - 8;
        let (mut taken, mut refused) = (0, 0);
        for place in 16..body {
            for change in [0x01, 0x10, 0x7F, 0x80, 0xFF] {
                let mut other = bytes.clone();
                other[place] ^= change;
                let sum = checksum(&other[..body]);
                other[body..].copy_from_slice(&sum.to_le_bytes());
                let Ok(kept) = Kept::read(&other, T) else {
                    refused += 1;
                    continue;
                };
                taken += 1;
                assert_eq!(kept.flights.iter().map(|flight| flight.points).sum::<usize>(), kept.trails.len());
                for point in &kept.trails {
                    assert!(point.lat.abs() <= 9_000_000 && point.lon.abs() <= 18_000_000 && point.at as i64 * 1000 <= T + EARLY);
                }
                assert!(kept.flights.iter().all(|flight| flight.now.callsign.is_some() && flight.now.fix.is_somewhere()));
                let mut sky = Sky::new(Visible::AllBut(Default::default()));
                sky.recall(kept, T);
                assert!(sky.aircraft() <= 3);
            }
        }
        assert!(taken > 100 && refused > 100, "{taken} {refused}");
    }
}
