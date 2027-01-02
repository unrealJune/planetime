//! How long the work takes that every message and every look at the map causes.
//!
//! `cargo bench` for all of it, `cargo bench -- read/` for the decoders.

use std::hint::black_box;
use std::time::Duration;

use criterion::{Criterion, Throughput, criterion_group, criterion_main};
use planetime_swim::fake::Fake;
use planetime_swim::feeds;
use planetime_swim::http::{self, Service};
use planetime_swim::keep::{self, Kept};
use planetime_swim::news::{Feed, Filing, Fix, Hear, Sight, UNKNOWN};
use planetime_swim::num;
use planetime_swim::sky::Sky;
use planetime_swim::tail;
use planetime_swim::text::{Callsign, Code};

/// Keeps the optimizer honest and does nothing else.
#[derive(Default)]
struct Nobody(u64);

impl Hear for Nobody {
    fn sight(&mut self, sight: &Sight) {
        self.0 += black_box(sight).fix.at as u64;
    }
    fn filing(&mut self, filing: &Filing<'_>) {
        self.0 += black_box(filing).at as u64;
    }
}

const SKY: usize = 7_000;

fn read(c: &mut Criterion) {
    let now = http::now();
    let fake = Fake::new(SKY, now);
    // Many different messages in turn: a processor learns a single one by heart.
    let spread = |step: usize, size: usize| (0..64).map(move |from| (from * step)..(from * step + size));
    let kinds: [(&str, Vec<String>); 5] = [
        ("sfdps", spread(97, 50).map(|which| fake.en_route(which, now)).collect()),
        ("sfdps-plan", spread(97, 1).map(|which| fake.filed(which.start, now)).collect()),
        ("tais", spread(97, 50).map(|which| fake.terminal(which, now)).collect()),
        ("smes", spread(97, 20).map(|which| fake.surface(which, now, true)).collect()),
        ("tfms", spread(97, 20).map(|which| fake.flow(which, now)).collect()),
    ];
    let mut group = c.benchmark_group("read");
    for (name, messages) in &kinds {
        group.throughput(Throughput::Bytes(messages.iter().map(|message| message.len() as u64).sum::<u64>() / 64));
        group.bench_function(*name, |b| {
            let (mut nobody, mut next) = (Nobody::default(), messages.iter().cycle());
            b.iter(|| feeds::read(black_box(next.next().unwrap().as_bytes()), &mut nobody).unwrap());
        });
    }
    group.throughput(Throughput::Bytes(kinds[0].1.iter().map(|message| message.len() as u64).sum::<u64>() / 64));
    group.bench_function("sfdps-marks-only", |b| {
        let (mut marks, mut next) = (vec![], kinds[0].1.iter().cycle());
        b.iter(|| planetime_swim::marks::find(black_box(next.next().unwrap().as_bytes()), &mut marks));
    });
    // The same fields of the same messages with the usual streaming parser.
    let messages = &kinds[0].1;
    group.throughput(Throughput::Bytes(messages.iter().map(|message| message.len() as u64).sum::<u64>() / 64));
    group.bench_function("sfdps-with-quick-xml", |b| {
        let mut next = messages.iter().cycle();
        b.iter(|| quick(black_box(next.next().unwrap().as_bytes())));
    });
    group.finish();
}

fn apply(c: &mut Criterion) {
    let now = http::now();
    let fake = Fake::new(SKY, now);
    let service = full(&fake, now);
    let mut group = c.benchmark_group("apply");
    // Each round is the next twelve seconds of fifty flights, so that every position is news.
    for (name, build) in [("sfdps", Fake::en_route as fn(&Fake, std::ops::Range<usize>, i64) -> String), ("tais", Fake::terminal)] {
        let rounds: Vec<(i64, String)> = (1..=140)
            .flat_map(|round| {
                [(round, 0), (round, 50)].map(|(round, from)| (now + round * 12_000, build(&fake, from..from + 50, now + round * 12_000)))
            })
            .collect();
        group.throughput(Throughput::Elements(50));
        group.bench_function(name, |b| {
            let mut next = rounds.iter().cycle();
            b.iter(|| {
                let (at, message) = next.next().unwrap();
                service.hear(message.as_bytes(), *at);
            });
        });
    }
    group.finish();
}

fn answer(c: &mut Criterion) {
    let now = http::now();
    let fake = Fake::new(SKY, now);
    let service = full(&fake, now);
    let mut group = c.benchmark_group("answer");
    let mut found = Vec::new();
    for radius in [50.0, 250.0, 1000.0] {
        found.clear();
        service.sky().around(39.05, -84.66, radius, &mut found);
        let name = format!("{radius} nm, {} aircraft", found.len());
        group.bench_function(format!("search/{name}"), |b| {
            b.iter(|| {
                found.clear();
                service.sky().around(black_box(39.05), black_box(-84.66), radius, &mut found);
                found.len()
            });
        });
        group.bench_function(format!("whole/{name}"), |b| {
            b.iter(|| service.answer(black_box(&format!("/v2/point/39.05/-84.66/{radius}"))).1.len())
        });
    }
    group.bench_function("flight", |b| b.iter(|| service.answer(black_box("/v1/flight/UAL1")).1.len()));
    group.bench_function("tidy", |b| b.iter(|| service.sky().tidy(black_box(now))));
    group.finish();
}

/// What a restart costs, with trails as long as the real ones are, which is some 138 points.
fn over_a_restart(c: &mut Criterion) {
    let now = http::now();
    let folder = std::env::temp_dir().join(format!("planetime-swim-bench-{}", std::process::id()));
    let mut group = c.benchmark_group("keep");
    for count in [1_000, 6_000] {
        let sky = wandering(count, now);
        let kept = sky.keep(now);
        let bytes = kept.write();
        println!("keep/{count} flights: {} points in {} bytes", kept.trails.len(), bytes.len());
        // Only this keeps the feeds waiting.
        group.bench_function(format!("copy/{count}"), |b| b.iter(|| sky.keep(black_box(now))));
        group.bench_function(format!("write/{count}"), |b| b.iter(|| black_box(&kept).write()));
        group.bench_function(format!("save/{count}"), |b| b.iter(|| keep::save(&folder, black_box(&kept)).unwrap()));
        group.bench_function(format!("load/{count}"), |b| {
            b.iter(|| {
                let mut sky = Sky::default();
                sky.recall(Kept::read(black_box(&bytes), now).ok().unwrap(), now);
                assert_eq!(sky.aircraft(), count);
                sky
            });
        });
    }
    group.finish();
    _ = std::fs::remove_dir_all(folder);
}

/// Flights that turn and climb as often as real ones, seen by radars that are not quite sure.
fn wandering(count: usize, now: i64) -> Sky {
    let mut sky = Sky::default();
    let mut dice = 0x05EE_D0FA_115C_1E55u64;
    let mut roll = |sides: i32| {
        dice ^= dice << 13;
        dice ^= dice >> 7;
        dice ^= dice << 17;
        ((dice >> 16) % sides as u64) as i32
    };
    for index in 0..count {
        let mut sight = Sight::new(Feed::EnRoute);
        (sight.key, sight.callsign) = (index as u64 + 1, Callsign::new(format!("AAL{index}").as_bytes()));
        (sight.address, sight.kind) = (0xA0_0001 + index as u32 * 97, Code::new(b"B738"));
        sight.registration = tail::registration(sight.address);
        let (mut lat, mut lon, mut heading) = (3_000_000 + roll(1_500_000), -11_000_000 + roll(3_500_000), roll(360));
        let steps = 40 + roll(1_450) as i64;
        let mut filing = Filing::new(Feed::Flow);
        (filing.key, filing.at, filing.callsign, filing.origin) = (sight.key, now, sight.callsign, Code::new(b"KCVG"));
        (filing.registration, filing.address, filing.destination) = (sight.registration, sight.address, Code::new(b"KBOS"));
        (filing.departure.actual, filing.arrival.estimated) = (now - steps * 12_000, now + 3_600_000);
        filing.route = b"KCVG..ABCDE.J85.FGHIJ..KLMNO.Q480.PQRST..UVWXY.STARR2.KBOS/0210";
        (sky.now, _) = (now, sky.filing(&filing));
        for step in 0..steps {
            if roll(7) == 0 {
                heading += roll(24) - 12;
            }
            let (north, east) = (heading as f64).to_radians().sin_cos();
            (lat, lon) = (lat + (north * 2_400.0) as i32, lon + (east * 3_000.0) as i32);
            sky.now = now - (steps - 1 - step) * 12_000;
            let altitude = (step as i32 * 400).min(36_000);
            let (lat, lon) = (lat + roll(40) - 20, lon + roll(40) - 20);
            sight.fix = Fix { at: sky.now, lat, lon, altitude, speed: 440, track: 900, climb: UNKNOWN, ground: false };
            sky.sight(&sight);
        }
    }
    sky
}

fn full(fake: &Fake, now: i64) -> Service {
    let service = Service::new(Sky::default());
    for index in 0..fake.len() {
        service.hear(fake.filed(index, now).as_bytes(), now);
    }
    for at in (now - 60_000..=now).step_by(12_000) {
        for from in (0..fake.len()).step_by(50) {
            service.hear(fake.en_route(from..from + 50, at).as_bytes(), at);
        }
    }
    assert_eq!(service.sky().aircraft(), fake.len());
    service
}

fn quick(message: &[u8]) -> u64 {
    use quick_xml::{Reader, events::Event};
    #[derive(PartialEq, Clone, Copy)]
    enum In {
        Other,
        Gufi,
        Speed,
        Altitude,
        Pos,
        East,
        North,
        Assigned,
    }
    let mut reader = Reader::from_reader(message);
    let (mut total, mut at, mut target, mut text) = (0u64, 0i64, false, In::Other);
    let mut sight = Sight::new(planetime_swim::news::Feed::EnRoute);
    let (mut status, mut from, mut to, mut times) = (0u8, Code::NONE, Code::NONE, 0i64);
    loop {
        match reader.read_event().unwrap() {
            Event::Start(tag) | Event::Empty(tag) => {
                let name = tag.local_name();
                text = In::Other;
                let one = |wanted: &[u8], with: &mut dyn FnMut(&[u8])| {
                    for attribute in tag.attributes().with_checks(false).flatten() {
                        if attribute.key.as_ref().as_bytes() == wanted {
                            with(attribute.value.as_bytes());
                        }
                    }
                };
                match name.as_ref().as_bytes() {
                    b"flight" => one(b"timestamp", &mut |v| at = num::time(v).unwrap_or(0)),
                    b"arrival" => one(b"arrivalPoint", &mut |v| to = Code::new(v)),
                    b"departure" => one(b"departurePoint", &mut |v| from = Code::new(v)),
                    b"estimated" | b"actual" => one(b"time", &mut |v| times = num::time(v).unwrap_or(0)),
                    b"position" => one(b"positionTime", &mut |v| sight.fix.at = num::time(v).unwrap_or(0)),
                    b"flightIdentification" => one(b"aircraftIdentification", &mut |v| sight.callsign = Callsign::new(v)),
                    b"flightStatus" => one(b"fdpsFlightStatus", &mut |v| status = v[0]),
                    b"targetPosition" => target = true,
                    b"pos" if !target => text = In::Pos,
                    b"surveillance" => text = In::Speed,
                    b"altitude" => text = In::Altitude,
                    b"x" => text = In::East,
                    b"y" => text = In::North,
                    b"gufi" => text = In::Gufi,
                    b"simple" => text = In::Assigned,
                    _ => {}
                }
            }
            Event::Text(value) => {
                let value = value.as_bytes();
                match text {
                    In::Gufi => sight.key = planetime_swim::news::key(sight.feed, [value, b""]),
                    In::Speed => sight.fix.speed = num::whole(value).unwrap_or(0),
                    In::Altitude | In::Assigned => sight.fix.altitude = num::whole(value).unwrap_or(0),
                    In::East | In::North => sight.fix.track = num::whole(value).unwrap_or(0),
                    In::Pos => {
                        let space = value.iter().position(|&b| b == b' ').unwrap();
                        sight.fix.lat = num::fixed::<5>(&value[..space]).unwrap() as i32;
                        sight.fix.lon = num::fixed::<5>(&value[space + 1..]).unwrap() as i32;
                    }
                    In::Other => {}
                }
            }
            Event::End(tag) => {
                text = In::Other;
                match tag.local_name().as_ref().as_bytes() {
                    b"targetPosition" => target = false,
                    b"flight" => total += black_box((&sight, at, status, from, to, times)).1 as u64,
                    _ => {}
                }
            }
            Event::Eof => return total,
            _ => {}
        }
    }
}

criterion_group! {
    name = benches;
    config = Criterion::default().warm_up_time(Duration::from_millis(400)).measurement_time(Duration::from_millis(1500)).sample_size(40);
    targets = read, apply, answer, over_a_restart
}
criterion_main!(benches);
