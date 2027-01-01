//! STDDS, TAIS: tracks of approach radar, one facility to a message.

use crate::news::{Feed, Filing, Hear, Sight, UNKNOWN, key};
use crate::num::{address, fixed, time, whole};
use crate::text::{Callsign, Code};
use crate::xml::{Read, Reader, Tag};

pub fn tracks(reader: &mut Reader<'_>, root: &Tag<'_>, hear: &mut impl Hear) -> Read<()> {
    let mut facility: &[u8] = b"";
    while let Some(part) = reader.child(root)? {
        match part.name {
            b"src" => facility = reader.text(&part)?,
            b"record" => record(reader, &part, facility, hear)?,
            _ => reader.skip(&part)?,
        }
    }
    Ok(())
}

fn record<'a>(reader: &mut Reader<'a>, tag: &Tag<'a>, facility: &[u8], hear: &mut impl Hear) -> Read<()> {
    let mut sight = Sight::new(Feed::Terminal);
    let mut filing = Filing::new(Feed::Terminal);
    let mut real = true;
    let (mut east, mut north) = (None, None);

    while let Some(part) = reader.child(tag)? {
        match part.name {
            b"track" => {
                while let Some(field) = reader.child(&part)? {
                    let text = reader.text(&field)?;
                    match field.name {
                        b"trackNum" if !text.is_empty() => sight.key = key(Feed::Terminal, [facility, text]),
                        b"mrtTime" => sight.fix.at = time(text).unwrap_or(0),
                        b"lat" => sight.fix.lat = degrees(text),
                        b"lon" => sight.fix.lon = degrees(text),
                        b"vx" => east = whole(text),
                        b"vy" => north = whole(text),
                        b"vVert" => sight.fix.climb = whole(text).unwrap_or(UNKNOWN),
                        b"reportedAltitude" => sight.fix.altitude = whole(text).unwrap_or(UNKNOWN),
                        b"reportedBeaconCode" => sight.squawk = super::squawk(text),
                        b"acAddress" => sight.address = address(text).unwrap_or(0),
                        // A frozen track is no longer heard, and a pseudo one never was.
                        b"frozen" | b"pseudo" => real &= text != b"1",
                        _ => {}
                    }
                }
            }
            b"flightPlan" => {
                while let Some(field) = reader.child(&part)? {
                    let text = reader.text(&field)?;
                    match field.name {
                        b"acid" => sight.callsign = Callsign::new(text),
                        b"acType" => sight.kind = Code::new(text),
                        _ => {}
                    }
                }
            }
            b"enhancedData" => {
                while let Some(field) = reader.child(&part)? {
                    let text = reader.text(&field)?;
                    match field.name {
                        b"departureAirport" => filing.origin = Code::new(text),
                        b"destinationAirport" => filing.destination = Code::new(text),
                        _ => {}
                    }
                }
            }
            _ => reader.skip(&part)?,
        }
    }

    if sight.key == 0 || !real {
        return Ok(());
    }
    if let (Some(east), Some(north)) = (east, north) {
        sight.fix.set_velocity(east, north);
    }
    hear.sight(&sight);
    if filing.origin.is_some() && filing.destination.is_some() {
        (filing.key, filing.callsign, filing.at) = (sight.key, sight.callsign, sight.fix.at);
        hear.filing(&filing);
    }
    Ok(())
}

fn degrees(text: &[u8]) -> i32 {
    fixed::<5>(text).and_then(|n| i32::try_from(n).ok()).unwrap_or(UNKNOWN)
}
