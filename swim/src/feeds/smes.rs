//! STDDS, SMES: what moves at an airport with surface radar. Most reports say only what changed.

use crate::news::{Feed, Hear, Sight, UNKNOWN, key};
use crate::num::{address, fixed, time, whole};
use crate::text::{Callsign, Code};
use crate::xml::{Read, Reader, Tag};

/// Slower than this and it is not flying. Surface radar also sees what is about to land.
const ROLLING: i32 = 60;

pub fn movements(reader: &mut Reader<'_>, root: &Tag<'_>, hear: &mut impl Hear) -> Read<()> {
    let mut airport: &[u8] = b"";
    while let Some(part) = reader.child(root)? {
        match part.name {
            b"airport" => airport = reader.text(&part)?,
            b"positionReport" | b"adsbReport" | b"mlatReport" => {
                let mut report = Report { sight: Sight::new(Feed::Surface), aircraft: true };
                report.sight.partial = part.attribute(b"full") != Some(b"true");
                report.read(reader, &part, airport)?;
                if report.aircraft && report.sight.key != 0 {
                    let fix = &mut report.sight.fix;
                    fix.ground = fix.speed != UNKNOWN && fix.speed < ROLLING;
                    hear.sight(&report.sight);
                }
            }
            _ => reader.skip(&part)?,
        }
    }
    Ok(())
}

struct Report {
    sight: Sight,
    aircraft: bool,
}

impl Report {
    /// The three kinds of report nest the same fields differently, and no name means two things.
    fn read<'a>(&mut self, reader: &mut Reader<'a>, tag: &Tag<'a>, airport: &[u8]) -> Read<()> {
        while let Some(part) = reader.child(tag)? {
            let sight = &mut self.sight;
            match part.name {
                b"track" => sight.key = key(Feed::Surface, [airport, reader.text(&part)?]),
                b"time" => sight.fix.at = time(reader.text(&part)?).unwrap_or(0),
                b"latitude" | b"lat" => sight.fix.lat = degrees(reader.text(&part)?),
                b"longitude" | b"lon" => sight.fix.lon = degrees(reader.text(&part)?),
                b"altitude" => sight.fix.altitude = whole(reader.text(&part)?).unwrap_or(UNKNOWN),
                b"speed" => sight.fix.speed = whole(reader.text(&part)?).unwrap_or(UNKNOWN),
                b"heading" => {
                    let tenths = fixed::<1>(reader.text(&part)?);
                    sight.fix.track = tenths.and_then(|n| i32::try_from(n).ok()).map_or(UNKNOWN, |n| n.rem_euclid(3600));
                }
                b"aircraftId" | b"callsign" => sight.callsign = Callsign::new(reader.text(&part)?),
                b"acType" | b"aircraftType" => sight.kind = Code::new(reader.text(&part)?),
                b"acAddress" => sight.address = address(reader.text(&part)?).unwrap_or(0),
                // Either the code itself or an element around it.
                b"mode3ACode" => sight.squawk = super::squawk(reader.text_or(&part, b"code")?),
                b"tgtType" | b"tot" => self.aircraft = reader.text(&part)? == b"aircraft",
                b"report" | b"basicReport" | b"flightId" | b"flightInfo" | b"position" | b"movement" | b"enhancedData" | b"descriptor" => {
                    self.read(reader, &part, airport)?
                }
                _ => reader.skip(&part)?,
            }
        }
        Ok(())
    }
}

fn degrees(text: &[u8]) -> i32 {
    fixed::<5>(text).and_then(|n| i32::try_from(n).ok()).unwrap_or(UNKNOWN)
}
