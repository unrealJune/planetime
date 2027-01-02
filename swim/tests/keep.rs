//! What goes on after a restart, and what must not.

use planetime_swim::hash::Set;
use planetime_swim::keep::{self, Kept};
use planetime_swim::news::{Feed, Filing, Fix, Hear, Sight, Status, UNKNOWN};
use planetime_swim::sky::{Sky, Visible};
use planetime_swim::tail;
use planetime_swim::text::{Callsign, Code, Registration};

const T: i64 = 1_893_553_445_678;
const MINUTE: i64 = 60_000;
const HOUR: i64 = 60 * MINUTE;

fn name(name: &str) -> Callsign {
    Callsign::new(name.as_bytes())
}

fn all_but(blocked: &[&str]) -> Visible {
    Visible::AllBut(blocked.iter().map(|one| name(one)).collect::<Set<_>>())
}

fn open() -> Sky {
    let mut sky = Sky::new(all_but(&[]));
    sky.now = T;
    sky
}

/// Where somebody is who set out at `T` and turns every few minutes.
fn sight(key: u64, callsign: &str, address: u32, at: i64) -> Sight {
    let mut sight = Sight::new(Feed::EnRoute);
    (sight.key, sight.callsign, sight.address) = (key, name(callsign), address);
    let step = ((at - T) / 12_000) as i32;
    let (east, north) = (step * 1_500, (step / 20 % 2 * 20 - step % 20).abs() * 900);
    let (lat, lon) = (3_900_000 + north, -8_400_000 + east);
    sight.fix = Fix { at, lat, lon, altitude: (step * 400).min(36_000), speed: 440, track: 900, climb: UNKNOWN, ground: false };
    sight
}

fn fly(sky: &mut Sky, key: u64, callsign: &str, address: u32, from: i64, to: i64) {
    for at in (from..=to).step_by(12_000) {
        sky.now = at;
        sky.sight(&sight(key, callsign, address, at));
    }
}

fn filing(key: u64, callsign: &str, leaves: i64) -> Filing<'static> {
    let mut filing = Filing::new(Feed::Flow);
    (filing.key, filing.at, filing.callsign, filing.status) = (key, T, name(callsign), Status::EnRoute);
    (filing.origin, filing.destination) = (Code::new(b"KCVG"), Code::new(b"KBOS"));
    filing.departure.scheduled = leaves;
    filing.route = b"KCVG..ABCDE.J85.FGHIJ..KBOS";
    filing
}

/// Through the file's own bytes, as a restart does it.
fn restart(sky: &Sky, visible: Visible, down: i64) -> Sky {
    let bytes = sky.keep(sky.now).write();
    let mut next = Sky::new(visible);
    next.recall(Kept::read(&bytes, sky.now + down).ok().unwrap(), sky.now + down);
    next
}

fn has(bytes: &[u8], text: &str) -> bool {
    bytes.windows(text.len()).any(|window| window == text.as_bytes())
}

#[test]
fn a_flight_goes_on_where_it_was() {
    let mut before = open();
    let mut plan = filing(7, "DAL1", T - 5 * MINUTE);
    let (address, registration) = (0xA32C70, tail::registration(0xA32C70));
    (plan.registration, plan.address, plan.kind) = (registration, address, Code::new(b"B739"));
    before.filing(&plan);
    fly(&mut before, 1, "DAL1", 0, T, T + HOUR);
    let trail = before.trail(name("DAL1")).to_vec();
    assert!(trail.len() > 20);

    let mut after = restart(&before, all_but(&[]), MINUTE);
    let of = |sky: &Sky| format!("{:?}", sky.by_callsign(name("DAL1")).unwrap());
    assert_eq!(of(&after), of(&before));
    assert!(after.by_address(address).is_some() && after.by_registration(registration).is_some());
    assert_eq!(after.trail(name("DAL1")), trail);
    let plan = after.plan(name("DAL1")).unwrap();
    assert_eq!((plan.departure.scheduled, plan.route.as_deref()), (T - 5 * MINUTE, Some("KCVG..ABCDE.J85.FGHIJ..KBOS")));
    assert_eq!((after.counts.sights, after.counts.moves), (0, 0), "those were counted before");

    // The next message only says the callsign, and perhaps another center sends it.
    fly(&mut after, 2, "DAL1", 0, T + HOUR + MINUTE, T + HOUR + 10 * MINUTE);
    assert_eq!(after.aircraft(), 1);
    let more = after.trail(name("DAL1"));
    assert!(more.len() > trail.len() && more[..trail.len() - 1] == trail[..trail.len() - 1]);

    // It is still the same plan, with the gate times of traffic flow, wherever it goes now.
    let mut runway = filing(1, "DAL1", T - MINUTE);
    (runway.feed, runway.at, runway.departure.actual) = (Feed::EnRoute, T + 30 * MINUTE, T - MINUTE);
    after.filing(&runway);
    let mut elsewhere = filing(7, "DAL1", 0);
    (elsewhere.at, elsewhere.destination) = (T + HOUR, Code::new(b"KPVD"));
    after.filing(&elsewhere);
    let plan = after.plan(name("DAL1")).unwrap();
    assert_eq!((plan.departure.scheduled, plan.departure.actual), (T - 5 * MINUTE, T - MINUTE));
    assert_eq!((plan.destination.as_str(), after.flights()), ("KPVD", 1));
}

#[test]
fn keeps_flights_and_nothing_else() {
    let mut sky = open();
    fly(&mut sky, 1, "DAL1", 0, T, T + 20 * MINUTE);
    fly(&mut sky, 2, "", 0xA00002, T, T + 20 * MINUTE);
    // Somebody who left before the sky was last looked at.
    fly(&mut sky, 3, "UAL3", 0, T, T + 5 * MINUTE);
    // Taxiing, and not gone anywhere yet.
    for step in 0..50 {
        let mut taxi = sight(4, "SWA4", 0, T + 10 * MINUTE + step * 12_000);
        (taxi.fix.ground, taxi.fix.speed) = (true, 12);
        sky.now = taxi.fix.at;
        sky.sight(&taxi);
    }
    sky.filing(&filing(10, "DAL1", T - MINUTE));
    sky.filing(&filing(11, "JBU5", T - MINUTE));
    sky.filing(&filing(12, "SWA4", T + 20 * MINUTE));
    sky.now = T + 20 * MINUTE;
    assert_eq!((sky.aircraft(), sky.flights()), (4, 3));

    let kept = sky.keep(sky.now);
    assert_eq!(kept.flights.len(), 1);
    assert!(kept.flights[0].now.callsign == name("DAL1") && kept.flights[0].plan.is_some());
    let bytes = kept.write();
    for other in ["UAL3", "SWA4", "JBU5"] {
        assert!(!has(&bytes, other), "{other}");
    }
    assert!(bytes.len() < 400, "{}", bytes.len());
}

#[test]
fn a_plan_is_kept_with_its_own_flight_only() {
    let plan = |change: &dyn Fn(&mut Filing<'static>)| {
        let mut sky = open();
        fly(&mut sky, 1, "DAL1", 0xA32C70, T, T + 20 * MINUTE);
        let mut filing = filing(1, "DAL1", T - MINUTE);
        filing.registration = tail::registration(0xA32C70);
        change(&mut filing);
        sky.filing(&filing);
        sky.keep(sky.now).flights.remove(0).plan.is_some()
    };
    assert!(plan(&|_| {}));
    assert!(plan(&|plan| plan.departure.scheduled = 0), "nobody has said when");
    assert!(plan(&|plan| plan.arrival.actual = T + 19 * MINUTE), "it has just landed");
    assert!(!plan(&|plan| plan.departure.scheduled = T + HOUR), "the next one");
    assert!(!plan(&|plan| (plan.departure.scheduled, plan.arrival.actual) = (T - 3 * HOUR, T - HOUR)), "the one before");
    assert!(!plan(&|plan| plan.address = 0xA32C71), "another aircraft's");

    // Of several it is the one that was flown, also when the next one is nearer by now.
    let mut sky = open();
    fly(&mut sky, 1, "DAL1", 0, T, T + 50 * MINUTE);
    for (key, leaves, origin) in [(1, T - MINUTE, b"KCVG"), (2, T + 25 * MINUTE, b"KBOS"), (3, T - 24 * HOUR, b"KCVG")] {
        let mut filing = filing(key, "DAL1", leaves);
        filing.origin = Code::new(origin);
        sky.filing(&filing);
    }
    assert_eq!(restart(&sky, all_but(&[]), 0).plan(name("DAL1")).unwrap().departure.scheduled, T - MINUTE);
}

/// A gate: the list may have changed while it was off.
#[test]
fn who_is_blocked_by_now_does_not_come_back() {
    // N1 flies as GTX9. What says so is its own registration, its address, its plan, or the address in its plan.
    type Say = fn(&mut Sight, &mut Filing<'static>);
    let ways: [(&str, Say); 5] = [
        ("a registration", |sight, _| sight.registration = Registration::new(b"N1")),
        ("an address", |sight, _| sight.address = 0xA00001),
        ("a plan", |_, plan| plan.registration = Registration::new(b"N1")),
        ("an address in a plan", |_, plan| plan.address = 0xA00001),
        ("the next plan", |_, plan| (plan.registration, plan.departure.scheduled) = (Registration::new(b"N1"), T + 5 * HOUR)),
    ];
    for (how, say) in ways {
        let mut before = open();
        let (mut first, mut plan) = (sight(1, "GTX9", 0, T), filing(1, "GTX9", T));
        say(&mut first, &mut plan);
        before.sight(&first);
        fly(&mut before, 1, "GTX9", 0, T + 12_000, T + 20 * MINUTE);
        before.filing(&plan);
        fly(&mut before, 2, "DAL1", 0, T, T + 20 * MINUTE);
        assert!(before.by_callsign(name("GTX9")).is_some());

        for blocked in ["N1", "GTX9"] {
            let mut after = restart(&before, all_but(&[blocked]), MINUTE);
            let seen = |sky: &Sky| {
                sky.by_callsign(name("GTX9")).is_some()
                    || sky.by_address(0xA00001).is_some()
                    || sky.by_registration(Registration::new(b"N1")).is_some()
                    || sky.plan(name("GTX9")).is_some()
                    || !sky.trail(name("GTX9")).is_empty()
                    || sky.aircraft() != 1
            };
            assert!(!seen(&after), "{blocked} by {how}");
            if how == "the next plan" && blocked == "N1" {
                // It was not in the file at all, so here nobody knows yet who that is.
                continue;
            }
            // Nor does it when somebody sees it who knows no more than the callsign.
            after.sight(&sight(3, "GTX9", 0, T + 21 * MINUTE));
            assert!(!seen(&after), "{blocked} by {how}, seen again");
        }
        // While nobody is blocked, it is there, unless what it was known by is not.
        assert_eq!(restart(&before, all_but(&[]), MINUTE).aircraft(), if how == "the next plan" { 1 } else { 2 }, "{how}");

        // And a new list takes it out of the next file.
        before.show(all_but(&["N1"]));
        let bytes = before.keep(before.now).write();
        assert!(has(&bytes, "DAL1") && !has(&bytes, "GTX9") && !has(&bytes, "N1"), "{how}");
    }

    let mut private = open();
    fly(&mut private, 1, "N123AB", 0, T, T + 20 * MINUTE);
    fly(&mut private, 2, "DAL1", 0, T, T + 20 * MINUTE);
    assert_eq!(restart(&private, Visible::Airlines, MINUTE).aircraft(), 1, "without a list, airlines only");
}

#[test]
fn an_old_trail_belongs_to_nobody_else() {
    let mut before = open();
    fly(&mut before, 1, "DAL1", 0xA32C70, T, T + 20 * MINUTE);
    let (later, old) = (T + 21 * MINUTE, before.trail(name("DAL1")).len());
    let next = |change: &dyn Fn(&mut Sight)| {
        let mut after = restart(&before, all_but(&[]), MINUTE);
        let mut sight = sight(9, "DAL1", 0, later);
        change(&mut sight);
        after.now = later;
        after.sight(&sight);
        after
    };
    assert!(next(&|_| {}).trail(name("DAL1")).len() >= old);
    // The same callsign on another aircraft, or far away.
    assert_eq!(next(&|sight| sight.address = 0xA32C71).trail(name("DAL1")).len(), 1);
    assert_eq!(next(&|sight| sight.fix.lat -= 500_000).trail(name("DAL1")).len(), 1);
    // The same aircraft on its next flight.
    let after = next(&|sight| (sight.callsign, sight.address) = (name("DAL2"), 0xA32C70));
    assert_eq!((after.trail(name("DAL2")).len(), after.trail(name("DAL1")).len(), after.aircraft()), (1, 1, 1));

    // It landed, and takes off again under the same callsign.
    for (at, ground) in [(later, true), (later + 12_000, true)] {
        let mut roll = sight(1, "DAL1", 0, at);
        roll.fix.ground = ground;
        before.now = at;
        before.sight(&roll);
    }
    let mut after = restart(&before, all_but(&[]), MINUTE);
    assert!(after.trail(name("DAL1")).len() > old);
    after.now = later + 2 * MINUTE;
    after.sight(&sight(1, "DAL1", 0, after.now));
    assert_eq!(after.trail(name("DAL1")).len(), 1);

    // And nobody is kept for longer than without a restart.
    assert_eq!(restart(&before, all_but(&[]), 9 * MINUTE).aircraft(), 1);
    before.now += 5 * MINUTE;
    assert_eq!(restart(&before, all_but(&[]), 6 * MINUTE).aircraft(), 0);
}

#[test]
fn there_is_one_file_and_it_is_replaced() {
    let folder = std::path::Path::new(env!("CARGO_TARGET_TMPDIR")).join(format!("keep-{}", std::process::id())).join("new");
    let load = |now: i64| {
        let mut sky = Sky::new(all_but(&[]));
        keep::load(&folder, &mut sky, now).map(|count| (count, sky.trail(name("DAL1")).len()))
    };
    assert_eq!(load(T), Ok((0, 0)), "the first time there is none");
    let mut sky = open();
    let mut sizes = vec![];
    for minutes in [20, 40] {
        let from = sky.now;
        fly(&mut sky, 1, "DAL1", 0, from, T + minutes * MINUTE);
        sizes.push(keep::save(&folder, &sky.keep(sky.now)).unwrap() as u64);
        assert_eq!(load(sky.now), Ok((1, sky.trail(name("DAL1")).len())));
        let files: Vec<_> = std::fs::read_dir(&folder).unwrap().map(|file| file.unwrap()).collect();
        assert_eq!((files.len(), files[0].metadata().unwrap().len()), (1, *sizes.last().unwrap()));
    }
    assert!(sizes[1] > sizes[0]);

    assert!(load(sky.now + 10 * MINUTE).unwrap_err().contains("old"));
    let file = folder.join("sky");
    let bytes = std::fs::read(&file).unwrap();
    for other in [&bytes[..bytes.len() / 2], b"", b"something else"] {
        std::fs::write(&file, other).unwrap();
        let why = load(sky.now).unwrap_err();
        assert!(!why.contains("DAL") && !why.contains('\n'), "{why}");
    }
    std::fs::File::create(&file).unwrap().set_len(1 << 30).unwrap();
    assert!(load(sky.now).is_err(), "too much to be one of ours");
    std::fs::remove_dir_all(folder.parent().unwrap()).unwrap();
}
