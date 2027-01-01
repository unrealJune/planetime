//! From messages to answers, as Planetime's server sees them.

use std::collections::HashSet;

use planetime_swim::fake::{Fake, Stamp};
use planetime_swim::feeds;
use planetime_swim::http::{self, Service};
use planetime_swim::news::{Feed, Filing, Fix, Hear, Sight, Status, UNKNOWN};
use planetime_swim::sky::{Sky, Visible};
use planetime_swim::text::{Callsign, Code, Registration};
use serde_json::{Value, json};

/// Callsign, status, origin, destination, actual departure, estimated arrival, route, restricted.
type HeardPlan = (Callsign, Status, Code, Code, i64, i64, String, bool);

#[derive(Default)]
struct Heard {
    sights: Vec<Sight>,
    plans: Vec<HeardPlan>,
}

impl Hear for Heard {
    fn sight(&mut self, sight: &Sight) {
        self.sights.push(*sight);
    }

    fn filing(&mut self, f: &Filing<'_>) {
        let route = String::from_utf8_lossy(f.route).into_owned();
        self.plans.push((f.callsign, f.status, f.origin, f.destination, f.departure.actual, f.arrival.estimated, route, f.restricted));
    }
}

fn hear(message: &str) -> (Option<Feed>, Heard) {
    let mut heard = Heard::default();
    let feed = feeds::read(message.as_bytes(), &mut heard).unwrap();
    (feed, heard)
}

fn ask(service: &Service, path: &str) -> Value {
    let (status, body) = service.answer(path);
    let body: Value = serde_json::from_slice(&body).unwrap();
    assert_eq!(status, 200, "{path}: {body}");
    body
}

const T: i64 = 1_893_553_445_678;

#[test]
fn reads_en_route_positions_and_plans() {
    let fake = Fake::new(40, T);
    let (feed, heard) = hear(&fake.en_route(0..40, T));
    assert_eq!(feed, Some(Feed::EnRoute));
    assert_eq!((heard.sights.len(), heard.plans.len()), (40, 40));
    let sight = heard.sights[7];
    assert_eq!(sight.callsign.as_str(), "UAL1");
    assert_eq!(sight.fix.at, T);
    assert!(sight.fix.is_somewhere() && sight.fix.altitude > 0 && (300..600).contains(&sight.fix.speed));
    assert!((0..3600).contains(&sight.fix.track));
    assert_eq!(heard.sights.iter().map(|s| s.key).collect::<HashSet<_>>().len(), 40);

    let (_, heard) = hear(&fake.filed(7, T));
    let sight = heard.sights[0];
    assert_eq!(sight.address, 0xA0_0001 + 7 * 97);
    assert!(sight.registration.is_some() && sight.kind.is_some() && !sight.fix.is_somewhere());
    assert!(heard.plans[0].6.contains("J85"));
}

#[test]
fn reads_approach_radar() {
    let record = |more: &str, frozen: u8| {
        format!(
            "<x:TATrackAndFlightPlan xmlns:x='u'><src>CVG</src><record><track><trackNum>12</trackNum><mrtTime>{}</mrtTime><acAddress>A1B2C3</acAddress>\
             <lat>39.05</lat><lon>-84.66</lon><vVert>-640</vVert><vx>-120</vx><vy>0</vy><frozen>{frozen}</frozen><reportedBeaconCode>4521</reportedBeaconCode>\
             <reportedAltitude>2300</reportedAltitude></track>{more}</record><record><track><xPos>1</xPos></track></record></x:TATrackAndFlightPlan>",
            Stamp(T)
        )
    };
    let (feed, heard) = hear(&record(
        "<flightPlan><acid>DAL12</acid><acType>A321</acType></flightPlan><enhancedData><departureAirport>KATL</departureAirport><destinationAirport>KCVG</destinationAirport></enhancedData>",
        0,
    ));
    assert_eq!(feed, Some(Feed::Terminal));
    assert_eq!(heard.sights.len(), 1);
    let sight = heard.sights[0];
    assert_eq!((sight.address, sight.squawk, sight.callsign.as_str(), sight.kind.as_str()), (0xA1B2C3, 4521, "DAL12", "A321"));
    assert_eq!(
        sight.fix,
        Fix { at: T, lat: 3_905_000, lon: -8_466_000, altitude: 2300, speed: 120, track: 2700, climb: -640, ground: false }
    );
    assert_eq!((heard.plans[0].2.as_str(), heard.plans[0].3.as_str()), ("KATL", "KCVG"));
    assert!(hear(&record("", 1)).1.sights.is_empty(), "a frozen track is not where the aircraft is");
}

#[test]
fn reads_surface_movements() {
    let message = format!(
        "<asdexMsg><airport>KCVG</airport>\
         <positionReport full='true'><time>{0}</time><track>9</track><flightId><aircraftId>DAL12</aircraftId><mode3ACode>4521</mode3ACode></flightId>\
         <flightInfo><tgtType>aircraft</tgtType><acType>A321</acType></flightInfo><position><x>1</x><latitude>39.05</latitude><longitude>-84.66</longitude></position>\
         <movement><speed>12</speed><heading>271.4</heading></movement></positionReport>\
         <positionReport full='true'><time>{0}</time><track>10</track><flightInfo><tgtType>vehicle</tgtType></flightInfo></positionReport>\
         <adsbReport full='false'><report><basicReport><time>{0}</time><track>11</track><position><lat>39.06</lat><lon>-84.67</lon></position></basicReport></report>\
         <mode3ACode><code>1234</code></mode3ACode><acAddress>A1B2C3</acAddress><enhancedData><callsign>UAL9</callsign><aircraftType>B738</aircraftType></enhancedData></adsbReport></asdexMsg>",
        Stamp(T)
    );
    let (feed, heard) = hear(&message);
    assert_eq!(feed, Some(Feed::Surface));
    let [a, b] = heard.sights[..] else { panic!("a vehicle is not an aircraft") };
    assert_eq!((a.callsign.as_str(), a.squawk, a.fix.track, a.fix.ground, a.partial), ("DAL12", 4521, 2714, true, false));
    assert_eq!(
        (b.callsign.as_str(), b.squawk, b.address, b.fix.lat, b.fix.lon, b.partial),
        ("UAL9", 1234, 0xA1B2C3, 3_906_000, -8_467_000, true)
    );
    assert_ne!(a.key, b.key);
}

#[test]
fn reads_traffic_flow() {
    let fake = Fake::new(3, T);
    let (feed, heard) = hear(&fake.flow(0..3, T));
    assert_eq!(feed, Some(Feed::Flow));
    assert_eq!((heard.sights.len(), heard.plans.len()), (3, 6));
    let radar = hear(&fake.en_route(0..1, T)).1.sights[0];
    let flow = heard.sights[0];
    assert!((flow.fix.lat - radar.fix.lat).abs() < 30 && (flow.fix.lon - radar.fix.lon).abs() < 30, "degrees, minutes and seconds");
    assert!((flow.fix.altitude - radar.fix.altitude).abs() < 100);

    let message = |sensitivity: &str, out: i64, kind: &str| {
        format!(
            "<d:tfmDataService><d:fltdOutput><f:fltdMessage acid='AAL1' depArpt='KJFK' arrArpt='KLAX' flightRef='77' sensitivity='{sensitivity}' sourceTimeStamp='{}' msgType='{kind}'>\
             <f:x><a:flightTimeData airlineOutTime='{}' gateArrival='{}'/></f:x></f:fltdMessage></d:fltdOutput></d:tfmDataService>",
            Stamp(T),
            Stamp(out),
            Stamp(T + 9_000_000)
        )
    };
    let plan = |message: String| hear(&message).1.plans.remove(0);
    assert_eq!(plan(message("A", T - 60_000, "FlightModify")).4, T - 60_000);
    assert_eq!(plan(message("A", T + 3_600_000, "FlightModify")).4, 0, "what has yet to happen has not happened");
    assert_eq!(plan(message("A", T, "flightPlanCancellation")).1, Status::Cancelled);
    assert!(!plan(message("A", T, "FlightModify")).7);
    assert!(plan(message("D", T, "FlightModify")).7);
    assert!(plan(message("", T, "FlightModify")).7);
}

#[test]
fn ignores_other_messages_and_survives_broken_ones() {
    assert!(feeds::read(b"<STDDSStatus><a/></STDDSStatus>", &mut Heard::default()).unwrap().is_none());
    assert!(feeds::read(b"", &mut Heard::default()).is_err());
    assert!(feeds::read(b"not xml", &mut Heard::default()).is_err());

    let fake = Fake::new(6, T);
    let whole = [fake.en_route(0..2, T), fake.filed(1, T), fake.terminal(0..2, T), fake.surface(0..2, T, true), fake.flow(0..1, T)];
    let mut dice = 88_172_645_463_325_252u64;
    let mut roll = |most: usize| {
        dice ^= dice << 13;
        dice ^= dice >> 7;
        dice ^= dice << 17;
        (dice >> 11) as usize % most
    };
    let mut sky = Sky::new(Visible::AllBut(Default::default()));
    sky.now = T;
    for message in whole {
        for end in 0..message.len() {
            assert!(feeds::read(&message.as_bytes()[..end], &mut sky).is_err());
        }
        for _ in 0..20_000 {
            let mut bytes = message.clone().into_bytes();
            for _ in 0..1 + roll(6) {
                let at = roll(bytes.len());
                match roll(4) {
                    0 => bytes[at] = b"<>/=\"'&! :-.0"[roll(13)],
                    1 => bytes[at] = roll(256) as u8,
                    2 => _ = bytes.drain(at..(at + roll(40)).min(bytes.len())),
                    _ => bytes.insert(at, b"<>/\"'9"[roll(6)]),
                }
            }
            let _ = feeds::read(&bytes, &mut sky);
        }
    }
    let mut found = vec![];
    sky.around(39.0, -95.0, 9_000.0, &mut found);
    sky.tidy(T + 86_400_000 * 3);
    assert_eq!(sky.aircraft(), 0);
}

#[test]
fn puts_the_feeds_together() {
    let now = http::now();
    let fake = Fake::new(200, now);
    let service = Service::new(Sky::default());
    for index in 0..200 {
        service.hear(fake.filed(index, now).as_bytes(), now);
    }
    for (step, at) in (now - 48_000..=now).step_by(12_000).enumerate() {
        service.hear(fake.en_route(0..200, at).as_bytes(), at);
        service.hear(fake.terminal(0..50, at + 1).as_bytes(), at + 1);
        service.hear(fake.flow(0..200, at + step as i64).as_bytes(), at + 2);
    }
    let status = ask(&service, "/v1/status");
    assert_eq!(
        (&status["aircraft"], &status["flights"], &status["broken"], &status["refused"]),
        (&json!(200), &json!(200), &json!(0), &json!(0))
    );
    assert_eq!(status["feeds"]["sfdps"]["messages"], 205);

    let all = ask(&service, "/v2/point/38/-95/1000");
    assert!(all["total"].as_u64().unwrap() > 100);
    let one = ask(&service, "/v2/callsign/UAL1")["ac"][0].clone();
    assert_eq!(one["hex"], format!("{:06x}", 0xA0_0001 + 7 * 97));
    assert!(one["r"].as_str().unwrap().starts_with("N1"));
    assert!(one["seen_pos"].as_f64().unwrap() < 5.0 && one["gs"].as_i64().unwrap() > 300);
    assert_eq!(ask(&service, &format!("/v2/hex/{}", one["hex"].as_str().unwrap()))["ac"][0]["flight"], "UAL1");
    assert_eq!(ask(&service, &format!("/v2/registration/{}", one["r"].as_str().unwrap()))["ac"][0]["flight"], "UAL1");

    let flight = ask(&service, "/v1/flight/UAL1");
    assert_eq!(flight["plan"]["status"], "en-route");
    assert!(flight["plan"]["route"].as_str().unwrap().contains("J85"));
    assert!(flight["plan"]["departure"]["actual"].as_i64().unwrap() < now);
    assert!(flight["trail"].as_array().unwrap().len() >= 2);

    for (path, code) in [
        ("/", 404),
        ("/v2/point/91/0/5", 400),
        ("/v2/point/a/0/5", 400),
        ("/v2/point/1/0/5000", 400),
        ("/v1/flight/NOBODY1", 404),
        ("/v2/point/NaN/0/5", 400),
    ] {
        assert_eq!(service.answer(path).0, code, "{path}");
    }
    assert_eq!(ask(&service, "/v2/callsign/NOBODY1")["total"], 0);
    assert_eq!(service.answer("/readyz").0, 200);

    // Better no sky than an old one.
    let later = now + 180_000;
    for path in ["/readyz", "/v2/point/39/-95/1000", "/v2/callsign/UAL1", "/v1/flight/UAL1"] {
        assert_eq!((service.answer_at(path, later).0.as_u16(), Service::default().answer(path).0.as_u16()), (503, 503), "{path}");
    }
    assert_eq!((service.answer_at("/healthz", later).0.as_u16(), service.answer_at("/v1/status", later).0.as_u16()), (200, 200));
}

/// Planetime's server reads the same files in its own tests, so that neither side can change what they agreed on alone.
#[test]
fn answers_as_agreed() {
    let fake = Fake::new(3, T);
    let service = Service::new(Sky::default());
    for index in 0..3 {
        service.hear(fake.filed(index, T - 60_000).as_bytes(), T - 60_000);
    }
    for at in [T - 48_000, T - 36_000, T - 24_000, T - 12_000] {
        service.hear(fake.en_route(0..3, at).as_bytes(), at);
    }
    service.hear(fake.flow(0..3, T - 500).as_bytes(), T - 500);
    for (path, file) in [("/v2/point/38/-95/1000", "point"), ("/v1/flight/AAL1", "flight"), ("/v1/status", "status")] {
        let (status, body) = service.answer_at(path, T);
        assert_eq!(status, 200);
        let body: Value = serde_json::from_slice(&body).unwrap();
        let file = format!("{}/tests/answers/{file}.json", env!("CARGO_MANIFEST_DIR"));
        if std::env::var_os("WRITE_ANSWERS").is_some() {
            std::fs::write(&file, serde_json::to_string_pretty(&body).unwrap() + "\n").unwrap();
        }
        let agreed: Value = serde_json::from_str(&std::fs::read_to_string(&file).unwrap()).unwrap();
        assert_eq!(body, agreed, "{file}");
    }
}

fn sight(feed: Feed, key: u64, callsign: &str, address: u32, at: i64, lat: i32, lon: i32) -> Sight {
    let mut sight = Sight::new(feed);
    (sight.key, sight.callsign, sight.address) = (key, Callsign::new(callsign.as_bytes()), address);
    sight.fix = Fix { at, lat, lon, altitude: 30_000, speed: 400, track: 900, climb: UNKNOWN, ground: false };
    sight
}

fn sky() -> Sky {
    let mut sky = Sky::default();
    sky.now = T;
    sky
}

#[test]
fn one_aircraft_from_several_sources() {
    let mut sky = sky();
    sky.sight(&sight(Feed::EnRoute, 1, "DAL1", 0, T, 3_900_000, -8_400_000));
    // The next center has its own name for the same flight.
    sky.sight(&sight(Feed::EnRoute, 2, "DAL1", 0, T + 1000, 3_900_000, -8_399_800));
    sky.sight(&sight(Feed::Terminal, 3, "DAL1", 0xA1B2C3, T + 2000, 3_900_000, -8_399_600));
    assert_eq!(sky.aircraft(), 1);
    assert_eq!(sky.by_address(0xA1B2C3).unwrap().fix.lon, -8_399_600);
    // While the better radar sees it, the other one does not pull it back.
    sky.sight(&sight(Feed::EnRoute, 1, "DAL1", 0, T + 3000, 3_905_000, -8_399_600));
    assert_eq!(sky.by_address(0xA1B2C3).unwrap().fix.lat, 3_900_000);
    sky.sight(&sight(Feed::EnRoute, 1, "DAL1", 0, T + 14_000, 3_905_000, -8_399_600));
    assert_eq!(sky.by_address(0xA1B2C3).unwrap().fix.lat, 3_905_000);
}

#[test]
fn a_plan_knows_the_aircraft_before_anybody_sees_it() {
    let mut sky = sky();
    let fake = Fake::new(8, T);
    feeds::read(fake.filed(7, T).as_bytes(), &mut sky).unwrap();
    assert_eq!((sky.aircraft(), sky.counts.withheld), (0, 0));
    sky.sight(&sight(Feed::EnRoute, 1, "UAL1", 0, T, 3_900_000, -8_400_000));
    let plane = sky.by_callsign(Callsign::new(b"UAL1")).unwrap();
    assert_eq!(plane.address, 0xA0_0001 + 7 * 97);
    assert!(plane.registration.is_some() && plane.kind.is_some());
}

#[test]
fn a_new_list_counts_at_once() {
    let mut sky = Sky::new(Visible::AllBut(Default::default()));
    let fake = Fake::new(4, T);
    for index in 0..4 {
        feeds::read(fake.filed(index, T).as_bytes(), &mut sky).unwrap();
    }
    feeds::read(fake.en_route(0..4, T).as_bytes(), &mut sky).unwrap();
    assert_eq!((sky.aircraft(), sky.flights()), (4, 4));
    let registration = sky.by_callsign(Callsign::new(b"AAL1")).unwrap().registration;
    sky.show(Visible::AllBut([Callsign::new(registration.as_str().as_bytes()), Callsign::new(b"DAL1")].into_iter().collect()));
    assert_eq!((sky.aircraft(), sky.flights()), (2, 2));
    assert!(
        sky.by_callsign(Callsign::new(b"AAL1")).is_none()
            && sky.by_address(0xA0_0001).is_none()
            && sky.plan(Callsign::new(b"DAL1")).is_none()
    );
    // And stays that way.
    feeds::read(fake.en_route(0..4, T + 12_000).as_bytes(), &mut sky).unwrap();
    assert_eq!(sky.aircraft(), 2);
}

#[test]
fn a_blocked_aircraft_cannot_hide_behind_its_callsign() {
    let blocked = || Sky::new(Visible::AllBut([Callsign::new(b"N1")].into_iter().collect()));
    let fake = Fake::new(1, T);
    let seen = |sky: &Sky| {
        sky.by_callsign(Callsign::new(b"AAL1")).is_some()
            || sky.by_address(0xA0_0001).is_some()
            || sky.plan(Callsign::new(b"AAL1")).is_some()
    };

    // The plan first, then somebody who knows no more than the callsign.
    let mut sky = blocked();
    feeds::read(fake.filed(0, T).as_bytes(), &mut sky).unwrap();
    sky.sight(&sight(Feed::EnRoute, 1, "AAL1", 0, T, 3_900_000, -8_400_000));
    assert!(!seen(&sky) && sky.aircraft() == 0);

    // The other way around.
    let mut sky = blocked();
    sky.sight(&sight(Feed::EnRoute, 1, "AAL1", 0, T, 3_900_000, -8_400_000));
    feeds::read(fake.filed(0, T).as_bytes(), &mut sky).unwrap();
    assert!(!seen(&sky) && sky.aircraft() == 0);

    // And a radar that heard the address once.
    let mut sky = blocked();
    sky.sight(&sight(Feed::Terminal, 1, "AAL1", 0, T, 3_900_000, -8_400_000));
    sky.sight(&sight(Feed::Terminal, 1, "AAL1", 0xA0_0001, T + 1000, 3_900_100, -8_400_000));
    sky.sight(&sight(Feed::Terminal, 1, "AAL1", 0, T + 2000, 3_900_200, -8_400_000));
    sky.sight(&sight(Feed::EnRoute, 2, "AAL1", 0, T + 3000, 3_900_300, -8_400_000));
    assert!(!seen(&sky) && sky.aircraft() == 0);
}

#[test]
fn two_sources_that_turn_out_to_mean_one() {
    let mut sky = Sky::new(Visible::AllBut(Default::default()));
    sky.now = T;
    sky.sight(&sight(Feed::Terminal, 1, "", 0xA1B2C3, T, 3_900_000, -8_400_000));
    sky.sight(&sight(Feed::EnRoute, 2, "DAL1", 0, T, 3_900_000, -8_400_000));
    assert_eq!(sky.aircraft(), 2);
    sky.sight(&sight(Feed::EnRoute, 2, "DAL1", 0xA1B2C3, T + 1000, 3_900_000, -8_400_000));
    assert_eq!(sky.aircraft(), 1);
    assert_eq!(sky.by_callsign(Callsign::new(b"DAL1")).unwrap().address, 0xA1B2C3);
}

#[test]
fn track_numbers_are_used_again() {
    let mut sky = sky();
    sky.sight(&sight(Feed::Terminal, 1, "DAL1", 0xA1B2C3, T, 3_900_000, -8_400_000));
    sky.sight(&sight(Feed::Terminal, 1, "UAL2", 0xA1B2C4, T + 1000, 3_950_000, -8_450_000));
    assert_eq!(sky.aircraft(), 2);
    assert_eq!(sky.by_address(0xA1B2C3).unwrap().fix.lat, 3_900_000);
}

#[test]
fn refuses_what_cannot_be() {
    let mut sky = sky();
    sky.sight(&sight(Feed::EnRoute, 1, "DAL1", 0, T, 3_900_000, -8_400_000));
    for (at, lat) in [(T + 1000, 4_900_000), (T + 600_000, 3_900_100), (T - 1000, 3_900_100), (T, 3_900_100)] {
        sky.sight(&sight(Feed::EnRoute, 1, "DAL1", 0, at, lat, -8_400_000));
        assert_eq!(sky.by_callsign(Callsign::new(b"DAL1")).unwrap().fix.lat, 3_900_000);
    }
    sky.sight(&sight(Feed::EnRoute, 5, "DAL5", 0, T, 0, 0));
    assert_eq!(sky.aircraft(), 1);
}

#[test]
fn shows_only_who_may_be_shown() {
    let mut open = sky();
    for (key, name) in ["N123AB", "", "DAL", "LN456", "DAL12", "SWA1"].iter().enumerate() {
        open.sight(&sight(Feed::EnRoute, key as u64 + 1, name, 0, T, 3_900_000, -8_400_000));
    }
    assert_eq!(open.aircraft(), 2, "without the list, airlines only");

    let blocked = ["N1", "XOJ77"].map(|name| Callsign::new(name.as_bytes())).into_iter().collect();
    let mut listed = Sky::new(Visible::AllBut(blocked));
    listed.now = T;
    listed.sight(&sight(Feed::EnRoute, 1, "N123AB", 0, T, 3_900_000, -8_400_000));
    listed.sight(&sight(Feed::EnRoute, 2, "XOJ77", 0, T, 3_900_000, -8_400_000));
    listed.sight(&sight(Feed::EnRoute, 3, "", 0, T, 3_900_000, -8_400_000));
    listed.sight(&sight(Feed::Terminal, 4, "", 0xA00001, T, 3_900_000, -8_400_000));
    assert_eq!(listed.aircraft(), 1);
    // It was under another name until its address gave it away.
    listed.sight(&sight(Feed::EnRoute, 5, "GTX9", 0, T, 3_900_000, -8_400_000));
    assert_eq!(listed.aircraft(), 2);
    listed.sight(&sight(Feed::EnRoute, 5, "GTX9", 0xA00001, T + 1000, 3_900_000, -8_400_000));
    assert_eq!(listed.aircraft(), 1);
    assert!(listed.by_callsign(Callsign::new(b"GTX9")).is_none());
}

#[test]
fn a_restricted_flight_disappears() {
    let mut sky = sky();
    sky.sight(&sight(Feed::EnRoute, 1, "DAL1", 0, T, 3_900_000, -8_400_000));
    let mut filing = Filing::new(Feed::Flow);
    (filing.key, filing.at, filing.callsign) = (9, T, Callsign::new(b"DAL1"));
    sky.filing(&filing);
    assert!(sky.plan(filing.callsign).is_some());
    filing.restricted = true;
    sky.filing(&filing);
    assert_eq!((sky.aircraft(), sky.flights()), (0, 0));
    sky.sight(&sight(Feed::EnRoute, 1, "DAL1", 0, T + 1000, 3_900_000, -8_400_000));
    filing.feed = Feed::EnRoute;
    filing.restricted = false;
    sky.filing(&filing);
    assert_eq!((sky.aircraft(), sky.flights()), (0, 0));
}

#[test]
fn finds_across_the_date_line_and_leaves_out_the_rest() {
    let mut sky = Sky::new(Visible::AllBut(Default::default()));
    sky.now = T;
    let mut places = vec![];
    for step in 0..2_000i64 {
        let (lat, lon) = (((step * 7_919) % 16_000 - 8_000) * 1000, ((step * 104_729) % 36_000 - 18_000) * 1000);
        places.push((lat as f64 / 1e5, lon as f64 / 1e5));
        sky.sight(&sight(Feed::EnRoute, step as u64 + 1, &format!("AAL{step}"), 0, T, lat as i32, lon as i32));
    }
    assert_eq!(sky.aircraft(), 2_000);
    for (lat, lon, radius) in
        [(39.0, -84.0, 250.0), (52.0, 179.9, 400.0), (52.0, -179.9, 400.0), (0.0, 0.0, 900.0), (79.0, 10.0, 800.0), (-45.0, 180.0, 1000.0)]
    {
        let mut found = vec![];
        sky.around(lat, lon, radius, &mut found);
        let expected = places.iter().filter(|place| planetime_swim::sky::miles(lat, lon, place.0, place.1) <= radius).count();
        assert_eq!(found.len(), expected, "{lat} {lon} {radius}");
        assert!(expected > 0);
    }
}

#[test]
fn a_trail_keeps_its_turns_and_its_size() {
    let mut sky = sky();
    let name = Callsign::new(b"DAL1");
    let (mut lat, mut lon) = (3_900_000, -8_400_000);
    for step in 0..20_000 {
        // Two minutes east, two minutes north.
        if step / 24 % 2 == 0 {
            lon += 1_000
        } else {
            lat += 800
        }
        if lat > 6_000_000 {
            lat = 3_000_000
        }
        sky.now = T + step * 5_000;
        sky.sight(&sight(Feed::Terminal, 1, "DAL1", 0, sky.now, lat, lon));
        if step == 47 {
            let trail = sky.trail(name);
            assert!((3..=8).contains(&trail.len()), "straight ahead needs few points, not {}", trail.len());
            assert!(trail.iter().any(|point| point.lat == 3_900_000 && point.lon == -8_376_000), "the corner is still there");
        }
    }
    assert!(sky.trail(name).len() <= 500);
    assert!(sky.trail(name).is_sorted_by_key(|point| point.at));
}

#[test]
fn climbs_are_measured_when_nobody_sends_them() {
    let mut sky = sky();
    for step in 0..6 {
        let mut one = sight(Feed::EnRoute, 1, "DAL1", 0, T + step * 12_000, 3_900_000 + step as i32 * 1000, -8_400_000);
        one.fix.altitude = 10_000 + step as i32 * 400;
        sky.now = one.fix.at;
        sky.sight(&one);
    }
    assert_eq!(sky.by_callsign(Callsign::new(b"DAL1")).unwrap().fix.climb, 2_000);
}

#[test]
fn the_plan_of_today_is_not_the_one_of_tomorrow() {
    let mut sky = sky();
    let name = Callsign::new(b"DAL1");
    let day = 86_400_000;
    for (key, leaves, status) in [(1, T - 3_600_000, Status::EnRoute), (2, T + day, Status::Scheduled), (3, T - day, Status::Landed)] {
        let mut filing = Filing::new(Feed::Flow);
        (filing.key, filing.at, filing.callsign, filing.status, filing.route) = (key, T, name, status, b"A&amp;B");
        filing.departure.scheduled = leaves;
        sky.filing(&filing);
    }
    let plan = sky.plan(name).unwrap();
    assert_eq!((plan.departure.scheduled, plan.route.as_deref()), (T - 3_600_000, Some("A&B")));

    // Runway times fill what is missing, and do not replace the gate times.
    let mut runway = Filing::new(Feed::EnRoute);
    (runway.key, runway.at, runway.callsign) = (50, T, name);
    (runway.departure.scheduled, runway.departure.actual, runway.arrival.estimated) = (T - 3_000_000, T - 3_000_000, T + 9_000_000);
    sky.filing(&runway);
    let plan = sky.plan(name).unwrap();
    assert_eq!((plan.departure.scheduled, plan.departure.actual, plan.arrival.estimated), (T - 3_600_000, T - 3_000_000, T + 9_000_000));
}

#[test]
fn registrations_are_written_as_they_are_painted_on() {
    let foreign = |registration: &[u8]| {
        let mut sight = sight(Feed::EnRoute, 1, "ACA1", 0xC0_1234, T, 3_900_000, -8_400_000);
        sight.registration = Registration::new(registration);
        sight
    };
    let service = Service::new(sky());
    // Something has to come in before it answers at all.
    service.hear(Fake::new(1, T).filed(0, T).as_bytes(), T);
    service.sky().sight(&foreign(b"CFEJY"));
    for name in ["C-FEJY", "CFEJY", "c-fejy"] {
        assert_eq!(ask(&service, &format!("/v2/registration/{name}"))["ac"][0]["r"], "C-FEJY", "{name}");
    }
    assert!(ask(&service, "/v2/registration/-")["ac"].as_array().unwrap().is_empty());

    // And however it is written, a blocked one is blocked.
    for written in [&b"CFEJY"[..], b"C-FEJY"] {
        let mut sky = Sky::new(Visible::AllBut([Callsign::new(b"CFEJY")].into_iter().collect()));
        sky.sight(&foreign(written));
        assert_eq!(sky.aircraft(), 0);
    }
}
