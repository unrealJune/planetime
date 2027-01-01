//! What one message says, in the same words whichever feed it came from.

use crate::text::{Callsign, Code, Registration};

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Hash)]
#[repr(u8)]
pub enum Feed {
    /// En route centers: everything on a flight plan, every 12 seconds.
    #[default]
    EnRoute,
    /// Approach radar: everything near about 150 airports, every few seconds.
    Terminal,
    /// What moves on the ground at about 40 large airports.
    Surface,
    /// Traffic flow: plans, times and cancellations, and a coarse position each minute.
    Flow,
}

impl Feed {
    pub const ALL: [Feed; 4] = [Feed::EnRoute, Feed::Terminal, Feed::Surface, Feed::Flow];

    pub const fn name(self) -> &'static str {
        match self {
            Feed::EnRoute => "sfdps",
            Feed::Terminal => "tais",
            Feed::Surface => "smes",
            Feed::Flow => "tfms",
        }
    }
}

pub const UNKNOWN: i32 = i32::MIN;

/// One position. Angles are in hundred-thousandths of a degree, about a meter.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Fix {
    pub at: i64,
    pub lat: i32,
    pub lon: i32,
    /// Feet, or [`UNKNOWN`], as is each of the next three.
    pub altitude: i32,
    /// Knots.
    pub speed: i32,
    /// Tenths of a degree from true north.
    pub track: i32,
    /// Feet a minute.
    pub climb: i32,
    pub ground: bool,
}

impl Fix {
    pub const NOWHERE: Self =
        Self { at: 0, lat: UNKNOWN, lon: UNKNOWN, altitude: UNKNOWN, speed: UNKNOWN, track: UNKNOWN, climb: UNKNOWN, ground: false };

    #[inline]
    pub fn is_somewhere(&self) -> bool {
        // Radars say 0, 0 when they have nothing.
        self.at > 0 && self.lat.unsigned_abs() <= 9_000_000 && self.lon.unsigned_abs() <= 18_000_000 && (self.lat, self.lon) != (0, 0)
    }

    /// Speed and track from the two halves of a velocity in knots, east and north.
    #[inline]
    pub fn set_velocity(&mut self, east: i32, north: i32) {
        let (east, north) = (east as f64, north as f64);
        self.speed = east.hypot(north).round() as i32;
        if self.speed > 0 {
            self.track = ((east.atan2(north).to_degrees() * 10.0).round() as i32).rem_euclid(3600);
        }
    }
}

/// An aircraft somewhere, or something more about one that was seen before.
#[derive(Debug, Clone, Copy)]
pub struct Sight {
    pub feed: Feed,
    /// Too little to start a new aircraft with.
    pub partial: bool,
    pub squawk: u16,
    /// The 24-bit address, or 0.
    pub address: u32,
    /// Names the source's own record of it, or 0.
    pub key: u64,
    pub callsign: Callsign,
    pub registration: Registration,
    pub kind: Code,
    pub fix: Fix,
}

impl Sight {
    pub const NO_SQUAWK: u16 = u16::MAX;

    pub const fn new(feed: Feed) -> Self {
        Self {
            feed,
            partial: false,
            squawk: Self::NO_SQUAWK,
            address: 0,
            key: 0,
            callsign: Callsign::NONE,
            registration: Registration::NONE,
            kind: Code::NONE,
            fix: Fix::NOWHERE,
        }
    }
}

/// Milliseconds since 1970, or 0.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct Times {
    pub scheduled: i64,
    pub estimated: i64,
    pub actual: i64,
}

impl Times {
    /// What `newer` knows, and what only this knew.
    pub fn take(&mut self, newer: &Times) {
        for (old, new) in [(&mut self.scheduled, newer.scheduled), (&mut self.estimated, newer.estimated), (&mut self.actual, newer.actual)]
        {
            if new != 0 {
                *old = new;
            }
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Status {
    #[default]
    Unknown,
    Scheduled,
    EnRoute,
    Landed,
    Cancelled,
}

/// News of a flight's plan. `route` is a piece of the message it came in.
#[derive(Debug, Clone, Copy)]
pub struct Filing<'a> {
    pub feed: Feed,
    /// The source keeps this one from public view.
    pub restricted: bool,
    pub status: Status,
    pub key: u64,
    pub at: i64,
    pub callsign: Callsign,
    pub registration: Registration,
    /// The 24-bit address of the aircraft that will fly it, or 0.
    pub address: u32,
    pub kind: Code,
    pub origin: Code,
    pub destination: Code,
    pub departure: Times,
    pub arrival: Times,
    /// Feet, or [`UNKNOWN`].
    pub altitude: i32,
    pub route: &'a [u8],
}

impl Filing<'_> {
    pub const fn new(feed: Feed) -> Self {
        const NEVER: Times = Times { scheduled: 0, estimated: 0, actual: 0 };
        Self {
            feed,
            restricted: false,
            status: Status::Unknown,
            key: 0,
            at: 0,
            callsign: Callsign::NONE,
            registration: Registration::NONE,
            address: 0,
            kind: Code::NONE,
            origin: Code::NONE,
            destination: Code::NONE,
            departure: NEVER,
            arrival: NEVER,
            altitude: UNKNOWN,
            route: b"",
        }
    }
}

/// Takes what a message says, in order.
pub trait Hear {
    fn sight(&mut self, sight: &Sight);
    fn filing(&mut self, filing: &Filing<'_>);
}

/// A 64-bit name for a source's own identifier. Not zero.
#[inline]
pub fn key(feed: Feed, parts: [&[u8]; 2]) -> u64 {
    // FNV-1a by words: identifiers are short, and nobody gains by making two collide.
    let mut hash = 0xcbf2_9ce4_8422_2325u64 ^ feed as u64;
    for part in parts {
        for chunk in part.chunks(8) {
            let mut word = [0; 8];
            word[..chunk.len()].copy_from_slice(chunk);
            hash = (hash ^ u64::from_le_bytes(word)).wrapping_mul(0x9E37_79B9_7F4A_7C15);
            hash ^= hash >> 32;
        }
        hash = (hash ^ part.len() as u64).wrapping_mul(0x0000_0100_0000_01b3);
    }
    hash | 1
}
