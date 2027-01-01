//! TFMS: the plan and the times of every flight, and where it is once a minute.

use crate::news::{Feed, Filing, Hear, Sight, Status, UNKNOWN, key};
use crate::num::{fixed, time, whole};
use crate::text::{Callsign, Code};
use crate::xml::{Read, Reader, Tag};

pub fn service(reader: &mut Reader<'_>, root: &Tag<'_>, hear: &mut impl Hear) -> Read<()> {
    while let Some(output) = reader.child(root)? {
        // The other kinds are about airspace, not flights.
        if output.name != b"fltdOutput" {
            reader.skip(&output)?;
            continue;
        }
        while let Some(message) = reader.child(&output)? {
            if message.name == b"fltdMessage" {
                flight(reader, &message, hear)?;
            } else {
                reader.skip(&message)?;
            }
        }
    }
    Ok(())
}

fn flight<'a>(reader: &mut Reader<'a>, tag: &Tag<'a>, hear: &mut impl Hear) -> Read<()> {
    let mut news = News { sight: Sight::new(Feed::Flow), filing: Filing::new(Feed::Flow), legacy: b"", ground_speed: false };
    let filing = &mut news.filing;
    filing.restricted = true;
    for (name, value) in tag.attributes() {
        match name {
            b"acid" => filing.callsign = Callsign::new(value),
            b"depArpt" => filing.origin = Code::new(value),
            b"arrArpt" => filing.destination = Code::new(value),
            b"flightRef" => filing.key = key(Feed::Flow, [value, b""]),
            b"sourceTimeStamp" => filing.at = time(value).unwrap_or(0),
            // "A" is for everybody. Whatever else there is, or nothing, is not.
            b"sensitivity" => filing.restricted = value != b"A",
            b"msgType" => {
                news.ground_speed = value == b"trackInformation";
                if value.windows(5).any(|part| part.eq_ignore_ascii_case(b"ancel")) {
                    filing.status = Status::Cancelled;
                } else if value == b"arrivalInformation" {
                    filing.status = Status::Landed;
                }
            }
            _ => {}
        }
    }
    news.read(reader, tag)?;

    let News { mut sight, mut filing, legacy, .. } = news;
    if filing.callsign.is_none() || filing.key == 0 {
        return Ok(());
    }
    if filing.route.is_empty() {
        filing.route = legacy;
    }
    // Airlines send what they plan in the same fields as what has happened.
    for times in [&mut filing.departure, &mut filing.arrival] {
        if times.actual > filing.at + 60_000 {
            times.estimated = times.actual;
            times.actual = 0;
        }
    }
    filing.kind = sight.kind;
    hear.filing(&filing);
    if sight.fix.is_somewhere() && !filing.restricted {
        (sight.key, sight.callsign) = (filing.key, filing.callsign);
        hear.sight(&sight);
    }
    Ok(())
}

struct News<'a> {
    sight: Sight,
    filing: Filing<'a>,
    /// The route as air traffic control writes it, for when there is no better one.
    legacy: &'a [u8],
    /// Elsewhere `speed` is the one in the plan.
    ground_speed: bool,
}

impl<'a> News<'a> {
    /// Each kind of message wraps the same pieces differently, so they are known by their own names.
    fn read(&mut self, reader: &mut Reader<'a>, tag: &Tag<'a>) -> Read<()> {
        while let Some(part) = reader.child(tag)? {
            let (sight, filing) = (&mut self.sight, &mut self.filing);
            match part.name {
                b"igtd" => filing.departure.scheduled = time(reader.text(&part)?).unwrap_or(0),
                b"etd" | b"eta" => {
                    let times = if part.name == b"etd" { &mut filing.departure } else { &mut filing.arrival };
                    let at = part.attribute(b"timeValue").and_then(time).unwrap_or(0);
                    let kind = part.attribute(if part.name == b"etd" { b"etdType" } else { b"etaType" });
                    // The gate times of `flightTimeData` are what people wait for, so they win over these.
                    let slot = if kind == Some(b"ACTUAL") { &mut times.actual } else { &mut times.estimated };
                    if *slot == 0 {
                        *slot = at;
                    }
                    reader.skip(&part)?;
                }
                b"flightTimeData" => {
                    self.times(&part);
                    reader.skip(&part)?;
                }
                b"timeOfDeparture" | b"timeOfArrival" => {
                    let times = if part.name == b"timeOfDeparture" { &mut filing.departure } else { &mut filing.arrival };
                    let slot = if part.attribute(b"estimated") == Some(b"false") { &mut times.actual } else { &mut times.estimated };
                    let at = time(reader.text(&part)?).unwrap_or(0);
                    if *slot == 0 {
                        *slot = at;
                    }
                }
                b"flightStatus" => {
                    filing.status = match reader.text(&part)? {
                        b"ACTIVE" => Status::EnRoute,
                        b"COMPLETED" => Status::Landed,
                        b"CANCELLED" => Status::Cancelled,
                        b"SCHEDULED" | b"PLANNED" | b"FILED" | b"PROPOSED" => Status::Scheduled,
                        _ => filing.status,
                    }
                }
                b"aircraftModel" | b"aircraftSpecification" | b"flightAircraftSpecs" => {
                    sight.kind = sight.kind.or(Code::new(reader.text(&part)?))
                }
                b"routeOfFlight" => {
                    if let Some(legacy) = part.attribute(b"legacyFormat") {
                        self.legacy = legacy;
                    }
                    let text = reader.text(&part)?;
                    if !text.is_empty() {
                        filing.route = text;
                    }
                }
                b"requestedAltitude" => filing.altitude = hundreds(simple_altitude(reader, &part)?),
                b"assignedAltitude" => {
                    let assigned = hundreds(simple_altitude(reader, &part)?);
                    if filing.altitude == UNKNOWN {
                        filing.altitude = assigned;
                    }
                }
                b"reportedAltitude" => sight.fix.altitude = hundreds(simple_altitude(reader, &part)?),
                b"timeAtPosition" => sight.fix.at = time(reader.text(&part)?).unwrap_or(0),
                b"latitudeDMS" | b"longitudeDMS" => {
                    let at = degrees(&part);
                    if part.name == b"latitudeDMS" {
                        sight.fix.lat = at;
                    } else {
                        sight.fix.lon = at;
                    }
                    reader.skip(&part)?;
                }
                b"speed" if self.ground_speed => sight.fix.speed = whole(reader.text(&part)?).unwrap_or(UNKNOWN),
                // Long, and about where it might cross something.
                b"flightTraversalData2" | b"speed" | b"remarksKeywords" | b"plannedPositionData" | b"boundaryPosition" | b"computerId" => {
                    reader.skip(&part)?
                }
                _ => self.read(reader, &part)?,
            }
        }
        Ok(())
    }

    fn times(&mut self, tag: &Tag<'_>) {
        let (departure, arrival) = (&mut self.filing.departure, &mut self.filing.arrival);
        let (mut off, mut on) = (0, 0);
        for (name, value) in tag.attributes() {
            let at = match name {
                b"airlineOutTime" => &mut departure.actual,
                b"airlineInTime" => &mut arrival.actual,
                b"airlineOffTime" => &mut off,
                b"airlineOnTime" => &mut on,
                b"gateDeparture" => &mut departure.estimated,
                b"gateArrival" => &mut arrival.estimated,
                b"originalDeparture" => &mut departure.scheduled,
                b"originalArrival" => &mut arrival.scheduled,
                _ => continue,
            };
            if let Some(value) = time(value) {
                *at = value;
            }
        }
        if departure.actual == 0 {
            departure.actual = off;
        }
        if arrival.actual == 0 {
            arrival.actual = on;
        }
    }
}

/// `degrees="084" minutes="30" seconds="36" direction="WEST"`, without going through a string.
fn degrees(tag: &Tag<'_>) -> i32 {
    let (mut thousandths, mut sign) = (0i64, 1);
    for (name, value) in tag.attributes() {
        let scale = match name {
            b"degrees" => 3600,
            b"minutes" => 60,
            b"seconds" => 1,
            b"direction" => {
                if matches!(value.first(), Some(b'S' | b'W')) {
                    sign = -1;
                }
                continue;
            }
            _ => continue,
        };
        let Some(part) = fixed::<3>(value).filter(|part| (0..=360_000).contains(part)) else { return UNKNOWN };
        thousandths += part * scale;
    }
    // Thousandths of a second to hundred-thousandths of a degree.
    (sign * (thousandths + 18) / 36) as i32
}

/// Hundreds of feet, sometimes with a letter after them.
fn hundreds(text: &[u8]) -> i32 {
    let digits = text.iter().take_while(|byte| byte.is_ascii_digit()).count();
    match whole(&text[..digits]) {
        Some(level @ 0..=700) => level * 100,
        _ => UNKNOWN,
    }
}

fn simple_altitude<'a>(reader: &mut Reader<'a>, tag: &Tag<'a>) -> Read<&'a [u8]> {
    let mut found: &[u8] = b"";
    while let Some(part) = reader.child(tag)? {
        let text = if part.name == b"simpleAltitude" { reader.text(&part)? } else { simple_altitude(reader, &part)? };
        if found.is_empty() {
            found = text;
        }
    }
    Ok(found)
}
