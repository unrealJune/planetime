//! How long the work takes that every message and every look at the map causes.
//!
//! `cargo bench` for all of it, `cargo bench -- read/` for the decoders.

use std::hint::black_box;
use std::time::Duration;

use criterion::{Criterion, Throughput, criterion_group, criterion_main};
use planetime_swim::fake::Fake;
use planetime_swim::feeds;
use planetime_swim::http::{self, Service};
use planetime_swim::news::{Filing, Hear, Sight};
use planetime_swim::num;
use planetime_swim::sky::Sky;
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
    targets = read, apply, answer
}
criterion_main!(benches);
