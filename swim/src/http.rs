//! What Planetime's server asks. Not for the internet: there is no sign-in here.

use std::convert::Infallible;
use std::sync::atomic::{AtomicI64, AtomicU64, Ordering::Relaxed};
use std::sync::{Mutex, MutexGuard, PoisonError};
use std::time::{SystemTime, UNIX_EPOCH};

use http_body_util::Full;
use hyper::body::{Body, Bytes};
use hyper::header::{CACHE_CONTROL, CONTENT_TYPE, HeaderValue};
use hyper::{Method, Request, Response, StatusCode};

use crate::feeds;
use crate::json::Json;
use crate::news::Feed;
use crate::sky::Sky;
use crate::text::{Callsign, Registration};
use crate::xml::Bad;

const FARTHEST: f64 = 1_000.0;

/// What one feed has brought since the start.
#[derive(Default)]
pub struct Tally {
    pub messages: AtomicU64,
    pub bytes: AtomicU64,
    pub last: AtomicI64,
}

/// The sky and how it is doing, shared by the feeds and the answers.
#[derive(Default)]
pub struct Service {
    sky: Mutex<Sky>,
    tallies: [Tally; 4],
    /// Messages that could not be read to the end, and those of a kind we do not know.
    pub broken: AtomicU64,
    pub unknown: AtomicU64,
}

pub fn now() -> i64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |since| since.as_millis() as i64)
}

impl Service {
    pub fn new(sky: Sky) -> Self {
        Self { sky: Mutex::new(sky), ..Self::default() }
    }

    pub fn sky(&self) -> MutexGuard<'_, Sky> {
        self.sky.lock().unwrap_or_else(PoisonError::into_inner)
    }

    /// Takes in one message. Reading it is so quick that the sky can wait, and nothing has to be copied.
    pub fn hear(&self, message: &[u8], now: i64) {
        let result = {
            let mut sky = self.sky();
            sky.now = now;
            feeds::read(message, &mut *sky)
        };
        match result {
            Ok(Some(feed)) => {
                let tally = &self.tallies[feed as usize];
                tally.messages.fetch_add(1, Relaxed);
                tally.bytes.fetch_add(message.len() as u64, Relaxed);
                tally.last.store(now, Relaxed);
            }
            Ok(None) => _ = self.unknown.fetch_add(1, Relaxed),
            Err(Bad) => _ = self.broken.fetch_add(1, Relaxed),
        }
    }

    /// Whether anything has come in lately.
    fn fresh(&self, now: i64) -> bool {
        self.tallies.iter().any(|tally| tally.last.load(Relaxed) > now - 120_000)
    }

    /// Each answer is made in one go: there is nothing in here to wait for.
    pub fn answer(&self, path: &str) -> (StatusCode, Vec<u8>) {
        self.answer_at(path, now())
    }

    pub fn answer_at(&self, path: &str, now: i64) -> (StatusCode, Vec<u8>) {
        let mut parts = path.trim_matches('/').split('/');
        let mut next = || parts.next().unwrap_or("");
        let asked = (next(), next(), next(), next(), next(), next());
        match asked {
            // An old sky looks just like a quiet one, so whoever asks has to be told to look elsewhere.
            ("v2", ..) | ("v1", "flight", ..) | ("readyz", "", ..) if !self.fresh(now) => {
                refuse(StatusCode::SERVICE_UNAVAILABLE, "Nothing has come in for two minutes.")
            }
            ("v2", "point", lat, lon, radius, "") => {
                let number = |text: &str, most: f64| text.parse::<f64>().ok().filter(|number| number.abs() <= most);
                let (Some(lat), Some(lon), Some(radius)) = (number(lat, 90.0), number(lon, 180.0), number(radius, FARTHEST)) else {
                    return refuse(StatusCode::BAD_REQUEST, "A latitude, a longitude and a radius of at most 1000 nautical miles.");
                };
                let mut found = Vec::with_capacity(512);
                self.sky().around(lat, lon, radius, &mut found);
                (StatusCode::OK, list(&found, now))
            }
            ("v2", "callsign", name, "", ..) => {
                (StatusCode::OK, list(self.sky().by_callsign(Callsign::new(name.as_bytes())).as_slice(), now))
            }
            ("v2", "registration" | "reg", name, "", ..) => {
                (StatusCode::OK, list(self.sky().by_registration(Registration::new(name.as_bytes())).as_slice(), now))
            }
            ("v2", "hex" | "icao", name, "", ..) => {
                let found = u32::from_str_radix(name, 16).ok().and_then(|address| self.sky().by_address(address));
                (StatusCode::OK, list(found.as_slice(), now))
            }
            ("v1", "flight", name, "", ..) => self.flight(Callsign::new(name.as_bytes())),
            ("v1", "status", "", ..) => (StatusCode::OK, self.status(now)),
            ("healthz" | "readyz", "", ..) => (StatusCode::OK, br#"{"status":"ok"}"#.to_vec()),
            _ => refuse(StatusCode::NOT_FOUND, "There is nothing here."),
        }
    }

    fn flight(&self, callsign: Callsign) -> (StatusCode, Vec<u8>) {
        let mut json = Json::with_capacity(16 * 1024);
        let sky = self.sky();
        let (plan, trail) = (sky.plan(callsign), sky.trail(callsign));
        if plan.is_none() && trail.is_empty() {
            drop(sky);
            return refuse(StatusCode::NOT_FOUND, "Nobody has said anything about this flight.");
        }
        json.open(b'{');
        if let Some(plan) = plan {
            json.name("plan");
            json.plan(plan);
        }
        json.name("trail");
        json.trail(trail);
        json.close(b'}');
        (StatusCode::OK, json.into_bytes())
    }

    fn status(&self, now: i64) -> Vec<u8> {
        let (aircraft, flights, counts) = {
            let sky = self.sky();
            (sky.aircraft(), sky.flights(), sky.counts)
        };
        let mut json = Json::with_capacity(1024);
        let put = |json: &mut Json, name: &str, value: u64| {
            json.name(name);
            json.number(value as i64, 0);
        };
        json.open(b'{');
        put(&mut json, "now", now as u64);
        put(&mut json, "aircraft", aircraft as u64);
        put(&mut json, "flights", flights as u64);
        put(&mut json, "sights", counts.sights);
        put(&mut json, "moves", counts.moves);
        put(&mut json, "withheld", counts.withheld);
        put(&mut json, "refused", counts.refused);
        put(&mut json, "broken", self.broken.load(Relaxed));
        put(&mut json, "unknown", self.unknown.load(Relaxed));
        json.name("feeds");
        json.open(b'{');
        for feed in Feed::ALL {
            let tally = &self.tallies[feed as usize];
            json.name(feed.name());
            json.open(b'{');
            put(&mut json, "messages", tally.messages.load(Relaxed));
            put(&mut json, "bytes", tally.bytes.load(Relaxed));
            put(&mut json, "last", tally.last.load(Relaxed) as u64);
            json.close(b'}');
        }
        json.close(b'}');
        json.close(b'}');
        json.into_bytes()
    }

    pub fn respond(&self, request: &Request<impl Body>) -> Result<Response<Full<Bytes>>, Infallible> {
        let (status, body) = match *request.method() {
            Method::GET | Method::HEAD => self.answer(request.uri().path()),
            _ => refuse(StatusCode::METHOD_NOT_ALLOWED, "Only GET."),
        };
        let mut response = Response::new(Full::new(Bytes::from(body)));
        *response.status_mut() = status;
        response.headers_mut().insert(CONTENT_TYPE, HeaderValue::from_static("application/json"));
        response.headers_mut().insert(CACHE_CONTROL, HeaderValue::from_static("no-store"));
        Ok(response)
    }
}

fn list(found: &[crate::sky::Aircraft], now: i64) -> Vec<u8> {
    let mut json = Json::with_capacity(64 + found.len() * 200);
    json.open(b'{');
    json.name("now");
    json.number(now, 0);
    json.name("total");
    json.number(found.len() as i64, 0);
    json.name("ac");
    json.open(b'[');
    for aircraft in found {
        json.aircraft(aircraft, now);
    }
    json.close(b']');
    json.close(b'}');
    json.into_bytes()
}

fn refuse(status: StatusCode, why: &str) -> (StatusCode, Vec<u8>) {
    let mut json = Json::default();
    json.open(b'{');
    json.name("error");
    json.text(why);
    json.close(b'}');
    (status, json.into_bytes())
}
