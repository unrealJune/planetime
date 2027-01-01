//! SFDPS: en route flights, as FIXM 3.0 with the FAA's extension. A message holds one flight or some fifty.

use crate::news::{Feed, Filing, Fix, Hear, Sight, Status, Times, UNKNOWN, key};
use crate::num::{address, fixed, time, whole};
use crate::text::{Callsign, Code, Registration};
use crate::xml::{Read, Reader, Tag};

pub fn collection(reader: &mut Reader<'_>, root: &Tag<'_>, hear: &mut impl Hear) -> Read<()> {
    while let Some(message) = reader.child(root)? {
        while let Some(inner) = reader.child(&message)? {
            if inner.name == b"flight" {
                flight(reader, &inner, hear)?;
            } else {
                reader.skip(&inner)?;
            }
        }
    }
    Ok(())
}

fn flight<'a>(reader: &mut Reader<'a>, tag: &Tag<'a>, hear: &mut impl Hear) -> Read<()> {
    let mut sight = Sight::new(Feed::EnRoute);
    let mut filing = Filing::new(Feed::EnRoute);
    filing.at = tag.attribute(b"timestamp").and_then(time).unwrap_or(0);

    while let Some(part) = reader.child(tag)? {
        match part.name {
            b"gufi" => sight.key = key(Feed::EnRoute, [reader.text(&part)?, b""]),
            b"enRoute" => en_route(reader, &part, &mut sight)?,
            b"flightIdentification" => {
                sight.callsign = Callsign::new(part.attribute(b"aircraftIdentification").unwrap_or(b""));
                reader.skip(&part)?;
            }
            b"departure" => {
                filing.origin = Code::new(part.attribute(b"departurePoint").unwrap_or(b""));
                runway_times(reader, &part, &mut filing.departure)?;
            }
            b"arrival" => {
                filing.destination = Code::new(part.attribute(b"arrivalPoint").unwrap_or(b""));
                runway_times(reader, &part, &mut filing.arrival)?;
            }
            b"flightStatus" => {
                filing.status = match part.attribute(b"fdpsFlightStatus") {
                    Some(b"ACTIVE") => Status::EnRoute,
                    Some(b"PROPOSED") => Status::Scheduled,
                    Some(b"COMPLETED") => Status::Landed,
                    Some(b"CANCELLED") => Status::Cancelled,
                    // DROPPED is one center letting go of it, and says nothing about the flight.
                    _ => Status::Unknown,
                };
                reader.skip(&part)?;
            }
            b"aircraftDescription" => {
                for (name, value) in part.attributes() {
                    match name {
                        b"registration" => sight.registration = Registration::new(value),
                        b"aircraftAddress" => sight.address = address(value).unwrap_or(0),
                        _ => {}
                    }
                }
                sight.kind = Code::new(find_text(reader, &part, b"icaoModelIdentifier")?);
            }
            b"agreed" => {
                while let Some(route) = reader.child(&part)? {
                    if route.name == b"route" {
                        filing.route = route.attribute(b"nasRouteText").unwrap_or(b"");
                    }
                    reader.skip(&route)?;
                }
            }
            b"requestedAltitude" => {
                filing.altitude = whole(find_text(reader, &part, b"simple")?).unwrap_or(UNKNOWN);
            }
            b"assignedAltitude" => {
                let assigned = whole(find_text(reader, &part, b"simple")?).unwrap_or(UNKNOWN);
                if filing.altitude == UNKNOWN {
                    filing.altitude = assigned;
                }
            }
            _ => reader.skip(&part)?,
        }
    }

    if sight.key == 0 {
        return Ok(());
    }
    hear.sight(&sight);

    // A radar update repeats the airports and nothing else of the plan; the full one comes by itself.
    if filing.origin.is_some() || filing.destination.is_some() {
        filing.key = sight.key;
        filing.callsign = sight.callsign;
        (filing.registration, filing.address, filing.kind) = (sight.registration, sight.address, sight.kind);
        hear.filing(&filing);
    }
    Ok(())
}

fn en_route<'a>(reader: &mut Reader<'a>, tag: &Tag<'a>, sight: &mut Sight) -> Read<()> {
    while let Some(part) = reader.child(tag)? {
        match part.name {
            b"position" => position(reader, &part, &mut sight.fix)?,
            b"currentBeaconCode" => sight.squawk = super::squawk(reader.text(&part)?),
            _ => reader.skip(&part)?,
        }
    }
    Ok(())
}

fn position<'a>(reader: &mut Reader<'a>, tag: &Tag<'a>, fix: &mut Fix) -> Read<()> {
    fix.at = tag.attribute(b"positionTime").and_then(time).unwrap_or(0);
    while let Some(part) = reader.child(tag)? {
        match part.name {
            b"position" => {
                let text = find_text(reader, &part, b"pos")?;
                if let Some(space) = text.iter().position(|&b| b == b' ')
                    && let (Some(lat), Some(lon)) = (fixed::<5>(&text[..space]), fixed::<5>(&text[space + 1..]))
                {
                    fix.lat = i32::try_from(lat).unwrap_or(UNKNOWN);
                    fix.lon = i32::try_from(lon).unwrap_or(UNKNOWN);
                }
            }
            b"altitude" => fix.altitude = whole(reader.text(&part)?).unwrap_or(UNKNOWN),
            b"actualSpeed" => fix.speed = whole(find_text(reader, &part, b"surveillance")?).unwrap_or(UNKNOWN),
            b"trackVelocity" => {
                let (mut east, mut north) = (None, None);
                while let Some(axis) = reader.child(&part)? {
                    match axis.name {
                        b"x" => east = whole(reader.text(&axis)?),
                        b"y" => north = whole(reader.text(&axis)?),
                        _ => reader.skip(&axis)?,
                    }
                }
                if let (Some(east), Some(north)) = (east, north) {
                    let measured = fix.speed;
                    fix.set_velocity(east, north);
                    if measured != UNKNOWN {
                        fix.speed = measured;
                    }
                }
            }
            _ => reader.skip(&part)?,
        }
    }
    Ok(())
}

fn runway_times<'a>(reader: &mut Reader<'a>, tag: &Tag<'a>, times: &mut Times) -> Read<()> {
    while let Some(part) = reader.child(tag)? {
        match part.name {
            b"runwayPositionAndTime" | b"runwayTime" => runway_times(reader, &part, times)?,
            name => {
                let at = match name {
                    b"actual" => Some(&mut times.actual),
                    // A controlled time is an estimate that somebody decided.
                    b"estimated" | b"controlled" => Some(&mut times.estimated),
                    _ => None,
                };
                if let (Some(at), Some(value)) = (at, part.attribute(b"time").and_then(time)) {
                    *at = value;
                }
                reader.skip(&part)?;
            }
        }
    }
    Ok(())
}

/// The text of the first `name` anywhere inside.
fn find_text<'a>(reader: &mut Reader<'a>, tag: &Tag<'a>, name: &[u8]) -> Read<&'a [u8]> {
    let mut found: &[u8] = b"";
    while let Some(part) = reader.child(tag)? {
        let text = if part.name == name { reader.text(&part)? } else { find_text(reader, &part, name)? };
        if found.is_empty() {
            found = text;
        }
    }
    Ok(found)
}
