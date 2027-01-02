//! Everything in the air, put together from feeds that each know a part of it.

use std::f64::consts::PI;

use crate::hash::{Map, Set};
use crate::keep::{Flight, Kept};
use crate::news::{self, Feed, Filing, Fix, Hear, Sight, Status, Times, UNKNOWN};
use crate::tail;
use crate::text::{Callsign, Code, Registration};
use crate::xml;

const SECOND: i64 = 1000;
const MINUTE: i64 = 60 * SECOND;
const HOUR: i64 = 60 * MINUTE;

/// An aircraft nobody has heard for this long has landed or left.
pub(crate) const GONE: i64 = 10 * MINUTE;
/// A source's own name for an aircraft is forgotten after this.
const STALE: i64 = 30 * MINUTE;
/// No fix may claim to be from later than now, but clocks differ.
pub(crate) const EARLY: i64 = 15 * SECOND;
/// A backlog is not news.
const LATE: i64 = 5 * MINUTE;
pub(crate) const MOST_AIRCRAFT: usize = 60_000;
const MOST_FLIGHTS: usize = 200_000;
pub(crate) const MOST_POINTS: usize = 500;
pub(crate) const LONGEST_ROUTE: usize = 2_000;

/// A place in the list that knows when somebody else has taken it.
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
struct Seat {
    slot: u32,
    turn: u32,
}

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
#[repr(C)]
pub struct Point {
    /// Seconds since 1970.
    pub at: u32,
    pub lat: i32,
    pub lon: i32,
    pub altitude: i32,
}

/// What is known of one aircraft right now.
#[derive(Clone, Copy, Debug)]
pub struct Aircraft {
    pub address: u32,
    pub squawk: u16,
    pub feed: Feed,
    pub callsign: Callsign,
    pub registration: Registration,
    pub kind: Code,
    pub fix: Fix,
}

struct Plane {
    turn: u32,
    alive: bool,
    now: Aircraft,
    /// Where the climb is measured from, for sources that do not send one.
    level_at: i64,
    level: i32,
    trail: Vec<Point>,
}

#[derive(Clone, Debug)]
pub struct Plan {
    pub(crate) key: u64,
    pub at: i64,
    /// When traffic flow last said something: its gate times are not to be replaced with runway times.
    pub(crate) flow_at: i64,
    pub(crate) route_hash: u64,
    pub status: Status,
    pub registration: Registration,
    pub(crate) address: u32,
    pub(crate) kind: Code,
    pub origin: Code,
    pub destination: Code,
    pub departure: Times,
    pub arrival: Times,
    pub altitude: i32,
    pub route: Option<Box<str>>,
}

#[derive(Default, Clone, Copy, Debug)]
pub struct Counts {
    pub sights: u64,
    /// Fixes that moved an aircraft.
    pub moves: u64,
    /// Not shown, because we may not or cannot say who it is.
    pub withheld: u64,
    /// Too old, from the future, or too far to have been flown.
    pub refused: u64,
}

/// Who may be shown.
#[derive(Default)]
pub enum Visible {
    /// Without the FAA's list of blocked aircraft, only flights under an airline's callsign are certainly public.
    #[default]
    Airlines,
    /// Callsigns and registrations, the latter without dashes.
    AllBut(Set<Callsign>),
}

impl Visible {
    fn allows(&self, callsign: Callsign, registration: Registration, address: u32) -> bool {
        match self {
            Visible::Airlines => {
                let name = callsign.bytes();
                name.len() >= 4 && name[..3].iter().all(u8::is_ascii_uppercase) && name[3].is_ascii_digit()
            }
            Visible::AllBut(blocked) => {
                let known = tail::registration(address);
                // Who cannot be told apart from a blocked aircraft is treated as one.
                (callsign.is_some() || address != 0)
                    && ![callsign, registration, known].iter().any(|name| name.is_some() && blocked.contains(&name.plain()))
            }
        }
    }
}

#[derive(Default)]
pub struct Sky {
    /// Now, set by whoever brings a message: one look at the clock is enough for all that is in it.
    pub now: i64,
    pub counts: Counts,
    visible: Visible,
    planes: Vec<Plane>,
    free: Vec<u32>,
    places: Places,
    by_key: Map<u64, (Seat, i64)>,
    by_address: Map<u32, Seat>,
    by_callsign: Map<Callsign, Seat>,
    flights: Map<Callsign, Vec<Plan>>,
    /// Callsigns that traffic flow marks as not for the public.
    restricted: Map<Callsign, i64>,
}

/// Where each plane is as a point on a ball of radius one, apart from everything else about it, so that a search reads
/// nothing but this. Distance is then three subtractions, and neither the poles nor the date line are special.
#[derive(Default)]
struct Places {
    x: Vec<f32>,
    y: Vec<f32>,
    z: Vec<f32>,
}

impl Places {
    fn of(lat: f32, lon: f32) -> [f32; 3] {
        let ((up, flat), (east, front)) = (lat.to_radians().sin_cos(), lon.to_radians().sin_cos());
        [flat * front, flat * east, up]
    }

    #[inline]
    fn set(&mut self, slot: u32, [x, y, z]: [f32; 3]) {
        let slot = slot as usize;
        (self.x[slot], self.y[slot], self.z[slot]) = (x, y, z);
    }

    fn push(&mut self, [x, y, z]: [f32; 3]) {
        self.x.push(x);
        self.y.push(y);
        self.z.push(z);
    }

    /// Calls `hit` with each slot within `radius` nautical miles.
    #[inline]
    fn within(&self, lat: f64, lon: f64, radius: f64, mut hit: impl FnMut(usize)) {
        const LANES: usize = 32;
        let [x, y, z] = Self::of(lat as f32, lon as f32);
        // The straight line through the ball, squared.
        let most = (2.0 * (radius / (2.0 * EARTH)).min(PI / 2.0).sin()).powi(2) as f32;
        let near = |px: f32, py: f32, pz: f32| {
            let (dx, dy, dz) = (px - x, py - y, pz - z);
            dx * dx + dy * dy + dz * dz <= most
        };
        let ((xs, x_rest), (ys, y_rest), (zs, z_rest)) =
            (self.x.as_chunks::<LANES>(), self.y.as_chunks::<LANES>(), self.z.as_chunks::<LANES>());
        for (block, ((xs, ys), zs)) in xs.iter().zip(ys).zip(zs).enumerate() {
            let mut hits = 0u32;
            for lane in 0..LANES {
                hits |= (near(xs[lane], ys[lane], zs[lane]) as u32) << lane;
            }
            while hits != 0 {
                hit(block * LANES + hits.trailing_zeros() as usize);
                hits &= hits - 1;
            }
        }
        for (index, ((&px, &py), &pz)) in x_rest.iter().zip(y_rest).zip(z_rest).enumerate() {
            if near(px, py, pz) {
                hit(xs.len() * LANES + index);
            }
        }
    }
}

/// Not near anything, whatever it is compared with.
const NOWHERE: [f32; 3] = [f32::NAN; 3];
/// In nautical miles.
const EARTH: f64 = 3440.065;

impl Sky {
    pub fn new(visible: Visible) -> Self {
        Self { visible, ..Self::default() }
    }

    /// Changes who may be seen, and forgets everybody else at once.
    pub fn show(&mut self, visible: Visible) {
        self.visible = visible;
        for slot in 0..self.planes.len() {
            let Aircraft { callsign, registration, address, .. } = self.planes[slot].now;
            if self.planes[slot].alive && !self.visible.allows(callsign, registration, address) {
                self.hide(callsign);
                if self.planes[slot].alive {
                    self.remove(slot as u32);
                }
            }
        }
        let blocked = |(callsign, plans): (&Callsign, &Vec<Plan>)| {
            plans.iter().any(|plan| !self.visible.allows(*callsign, plan.registration, plan.address)).then_some(*callsign)
        };
        for callsign in self.flights.iter().filter_map(blocked).collect::<Vec<_>>() {
            self.hide(callsign);
        }
    }

    /// Forgets a flight, and who it was: most messages about it only say its callsign, and that alone gives nothing away.
    fn hide(&mut self, callsign: Callsign) {
        if callsign.is_none() {
            return;
        }
        if self.visible.allows(callsign, Registration::NONE, 0) {
            self.restricted.entry(callsign).or_insert(self.now + 24 * HOUR);
        }
        self.flights.remove(&callsign);
        if let Some(slot) = self.by_callsign.get(&callsign).and_then(|&seat| self.seated(seat)) {
            self.remove(slot);
        }
    }

    pub fn aircraft(&self) -> usize {
        self.planes.len() - self.free.len()
    }

    pub fn flights(&self) -> usize {
        self.flights.len()
    }

    // ---- Coming in ----

    #[inline]
    fn seated(&self, seat: Seat) -> Option<u32> {
        let plane = &self.planes[seat.slot as usize];
        (plane.turn == seat.turn && plane.alive).then_some(seat.slot)
    }

    #[inline]
    fn seat(&self, slot: u32) -> Seat {
        Seat { slot, turn: self.planes[slot as usize].turn }
    }

    /// Whose news this is: the source's own name for it, then the address, then the callsign.
    #[inline]
    fn resolve(&mut self, sight: &Sight) -> Option<u32> {
        let mut keyed = None;
        if let Some((seat, used)) = self.by_key.get_mut(&sight.key) {
            *used = self.now;
            let seat = *seat;
            if let Some(slot) = self.seated(seat) {
                let plane = &self.planes[slot as usize].now;
                let other = sight.address != 0 && plane.address != 0 && sight.address != plane.address;
                // Radars number their tracks from one again and again.
                let reused = sight.feed != Feed::EnRoute && plane.callsign.contradicts(&sight.callsign);
                if !other && !reused {
                    keyed = Some(slot);
                }
            }
        }

        let addressed = if sight.address != 0 { self.by_address.get(&sight.address).and_then(|&seat| self.seated(seat)) } else { None };
        let slot = match (keyed, addressed) {
            (Some(slot), Some(same)) if slot == same => return Some(slot),
            // Two sources had one aircraft each, and now one of them says it is the same.
            (Some(slot), Some(other)) => {
                let (keep, drop) = if self.planes[other as usize].trail.len() >= self.planes[slot as usize].trail.len() {
                    (other, slot)
                } else {
                    (slot, other)
                };
                self.remove(drop);
                Some(keep)
            }
            (Some(slot), None) => return Some(slot),
            (None, Some(slot)) => Some(slot),
            (None, None) => None,
        };
        let slot = slot.or_else(|| {
            let slot = self.by_callsign.get(&sight.callsign).and_then(|&seat| self.seated(seat))?;
            let plane = &self.planes[slot as usize].now;
            let same = (sight.address == 0 || plane.address == 0 || sight.address == plane.address) && reachable(&plane.fix, &sight.fix);
            same.then_some(slot)
        });
        if let Some(slot) = slot {
            self.by_key.insert(sight.key, (self.seat(slot), self.now));
        }
        slot
    }

    fn add(&mut self, sight: &Sight) -> Option<u32> {
        if sight.partial || !sight.fix.is_somewhere() || (sight.callsign.is_none() && sight.address == 0) {
            return None;
        }
        if self.aircraft() >= MOST_AIRCRAFT {
            return None;
        }
        let now = Aircraft {
            address: 0,
            squawk: Sight::NO_SQUAWK,
            feed: sight.feed,
            callsign: Callsign::NONE,
            registration: Registration::NONE,
            kind: Code::NONE,
            fix: Fix::NOWHERE,
        };
        let slot = match self.free.pop() {
            Some(slot) => {
                let plane = &mut self.planes[slot as usize];
                (plane.alive, plane.now, plane.level_at, plane.level) = (true, now, 0, UNKNOWN);
                slot
            }
            None => {
                self.planes.push(Plane { turn: 0, alive: true, now, level_at: 0, level: UNKNOWN, trail: Vec::new() });
                self.places.push(NOWHERE);
                self.planes.len() as u32 - 1
            }
        };
        self.by_key.insert(sight.key, (self.seat(slot), self.now));
        Some(slot)
    }

    fn remove(&mut self, slot: u32) {
        let plane = &mut self.planes[slot as usize];
        plane.alive = false;
        plane.turn = plane.turn.wrapping_add(1);
        plane.trail.clear();
        plane.trail.shrink_to(64);
        self.places.set(slot, NOWHERE);
        self.free.push(slot);
    }

    /// Puts together what the names say. False when it turns out that this one may not be shown.
    #[inline]
    fn identify(&mut self, slot: u32, sight: &Sight) -> bool {
        let seat = self.seat(slot);
        let plane = &mut self.planes[slot as usize];
        // What its plan said before anybody saw it.
        let mut filed = *sight;
        let sight = if sight.callsign.is_some() && sight.callsign != plane.now.callsign && sight.address == 0 {
            if let Some(plan) = self.flights.get(&sight.callsign).and_then(|plans| plans.iter().rev().find(|plan| plan.address != 0)) {
                (filed.address, filed.registration, filed.kind) =
                    (plan.address, sight.registration.or(plan.registration), sight.kind.or(plan.kind));
            }
            &filed
        } else {
            sight
        };
        let known = &mut plane.now;
        if sight.squawk != Sight::NO_SQUAWK {
            known.squawk = sight.squawk;
        }
        if sight.kind.is_some() && sight.kind != known.kind {
            known.kind = sight.kind;
        }

        // Nearly always there is nothing new below here.
        let named = sight.callsign.is_some() && sight.callsign != known.callsign;
        let addressed = sight.address != 0 && sight.address != known.address;
        let registered = sight.registration.is_some() && sight.registration != known.registration;
        if !(named || addressed || registered) {
            return true;
        }
        if named {
            if known.callsign.is_some() {
                // The same aircraft on its next flight.
                plane.trail.clear();
            }
            known.callsign = sight.callsign;
            self.by_callsign.insert(sight.callsign, seat);
        }
        if registered {
            known.registration = sight.registration;
        }
        let address = if sight.address != 0 {
            Some(sight.address)
        } else if known.address == 0 {
            tail::address(&known.registration)
        } else {
            None
        };
        if let Some(address) = address {
            known.address = address;
            self.by_address.insert(address, seat);
            if known.registration.is_none() {
                known.registration = tail::registration(address);
            }
        }
        let known = *known;
        self.visible.allows(known.callsign, known.registration, known.address) && !self.restricted.contains_key(&known.callsign)
    }

    #[inline]
    fn advance(&mut self, slot: u32, feed: Feed, fix: &Fix) {
        let plane = &mut self.planes[slot as usize];
        let old = plane.now.fix;
        if fix.at <= old.at {
            return;
        }
        // Radars disagree by a few hundred meters, and following all of them at once would look like a zigzag.
        if old.at > 0 && rank(feed) < rank(plane.now.feed) && fix.at - old.at < patience(feed) {
            return;
        }
        if fix.at > self.now + EARLY || fix.at < self.now - LATE || (old.at > 0 && fix.at - old.at < MINUTE && !reachable(&old, fix)) {
            self.counts.refused += 1;
            return;
        }

        let mut next = *fix;
        if next.altitude == UNKNOWN {
            next.altitude = old.altitude;
        }
        if next.speed == UNKNOWN {
            next.speed = old.speed;
            // Surface reports of what stands still leave out that it does.
            next.ground = next.ground || (feed == Feed::Surface && old.ground);
        }
        if next.track == UNKNOWN {
            next.track = old.track;
        }
        if next.climb == UNKNOWN {
            next.climb = old.climb;
            if fix.altitude != UNKNOWN {
                let passed = next.at - plane.level_at;
                if plane.level == UNKNOWN || passed > 2 * MINUTE {
                    (plane.level_at, plane.level, next.climb) = (next.at, fix.altitude, UNKNOWN);
                } else if passed >= 20 * SECOND {
                    next.climb = ((fix.altitude - plane.level) as i64 * MINUTE / passed) as i32;
                    (plane.level_at, plane.level) = (next.at, fix.altitude);
                }
            }
        }
        if next.ground {
            next.climb = UNKNOWN;
        } else if old.ground && plane.trail.len() > 1 {
            // Airborne: the way through the airport is not part of the flight.
            plane.trail.clear();
        }

        plane.now.fix = next;
        plane.now.feed = feed;
        self.places.set(slot, Places::of(next.lat as f32 * 1e-5, next.lon as f32 * 1e-5));
        self.counts.moves += 1;
        extend(&mut plane.trail, &next);
    }

    /// Forgets what is over. Takes a fraction of a millisecond, and wants to be called every half a minute or so.
    pub fn tidy(&mut self, now: i64) {
        self.now = now;
        for slot in 0..self.planes.len() {
            if self.planes[slot].alive && self.planes[slot].now.fix.at < now - GONE {
                self.remove(slot as u32);
            }
        }
        let planes = &self.planes;
        let alive = |seat: &Seat| {
            let plane = &planes[seat.slot as usize];
            plane.alive && plane.turn == seat.turn
        };
        self.by_key.retain(|_, (seat, used)| *used > now - STALE && alive(seat));
        self.by_address.retain(|_, seat| alive(seat));
        self.by_callsign.retain(|_, seat| alive(seat));
        self.restricted.retain(|_, until| *until > now);
        self.flights.retain(|_, plans| {
            plans.retain(|plan| {
                let over = matches!(plan.status, Status::Landed | Status::Cancelled) || plan.arrival.actual != 0;
                plan.at > now - if over { 4 * HOUR } else { 30 * HOUR }
            });
            !plans.is_empty()
        });
    }

    // ---- Over a restart ----

    /// The flights in the air, or just landed, with their trails and plans. A copy, so that nobody has to wait while it is
    /// written down.
    pub fn keep(&self, now: i64) -> Kept {
        let worth = |(&callsign, &seat): (&Callsign, &Seat)| {
            let plane = &self.planes[self.seated(seat)? as usize];
            let Aircraft { registration, address, .. } = plane.now;
            // Before it takes off, it has been nowhere yet.
            let flew = plane.trail.iter().any(|point| point.altitude != 0);
            let known = plane.now.callsign == callsign && self.visible.allows(callsign, registration, address);
            if !flew || !known || plane.now.fix.at < now - GONE {
                return None;
            }
            // Another plan may be all that says who this is. It is not kept, and who is on the next list could then hide
            // behind the callsign.
            let plan = self.plan_of(plane);
            let named = |plan: &Plan| plan.registration.or(tail::registration(plan.address)).is_some();
            let unsaid = registration.is_none()
                && !plan.is_some_and(named)
                && self.flights.get(&callsign).is_some_and(|plans| plans.iter().any(named));
            (!unsaid).then_some((plane, plan))
        };
        let mut flights: Vec<(&Plane, Option<&Plan>)> = self.by_callsign.iter().filter_map(worth).collect();
        // Should two turn out to be one aircraft when they are read again, then it is the later flight that stays.
        flights.sort_unstable_by_key(|(plane, _)| plane.now.fix.at);
        let mut kept = Kept {
            at: now,
            flights: Vec::with_capacity(flights.len()),
            trails: Vec::with_capacity(flights.iter().map(|(plane, _)| plane.trail.len()).sum()),
        };
        for (plane, plan) in flights {
            kept.trails.extend_from_slice(&plane.trail);
            kept.flights.push(Flight { now: plane.now, plan: plan.cloned(), points: plane.trail.len() });
        }
        kept
    }

    /// The plan of the flight that left this trail: neither that of the one before, nor of the next.
    fn plan_of(&self, plane: &Plane) -> Option<&Plan> {
        let (Aircraft { callsign, address, .. }, began) = (plane.now, plane.trail.first()?.at as i64 * SECOND);
        let leaves = |plan: &Plan| first([plan.departure.actual, plan.departure.estimated, plan.departure.scheduled, 0]);
        let fits = |plan: &&Plan| {
            (plan.address == 0 || address == 0 || plan.address == address)
                && leaves(plan) < began + HOUR / 2
                && (plan.arrival.actual == 0 || plan.arrival.actual >= began)
                && self.visible.allows(callsign, plan.registration, plan.address)
        };
        self.flights.get(&callsign)?.iter().filter(fits).min_by_key(|plan| (first([leaves(plan), plan.at, 0, 0]) - began).abs())
    }

    /// Hears once more what was kept, each flight at its own time: whoever may not be shown anymore stays away as if all of
    /// it were news, and whatever is over by now is forgotten.
    pub fn recall(&mut self, kept: Kept, now: i64) {
        let mut trails = &kept.trails[..];
        for Flight { now: known, plan, points } in kept.flights {
            let (trail, rest) = trails.split_at(points);
            trails = rest;
            self.now = known.fix.at;
            if let Some(plan) = plan {
                let mut filing = Filing::new(known.feed);
                (filing.key, filing.at, filing.callsign) = (plan.key, plan.at, known.callsign);
                (filing.registration, filing.address) = (plan.registration, plan.address);
                self.filing(&filing);
                if let Some(plans) = self.flights.get_mut(&known.callsign) {
                    *plans = vec![plan];
                }
            }
            let mut sight = Sight::new(known.feed);
            // No source calls it that, so from now on its address and its callsign say whose news it is.
            sight.key = news::key(known.feed, [b"kept", known.callsign.bytes()]);
            (sight.callsign, sight.registration, sight.address) = (known.callsign, known.registration, known.address);
            (sight.kind, sight.squawk, sight.fix) = (known.kind, known.squawk, known.fix);
            self.sight(&sight);
            if let Some(slot) = self.by_callsign.get(&known.callsign).and_then(|&seat| self.seated(seat)) {
                self.planes[slot as usize].trail = trail.to_vec();
            }
        }
        self.counts = Counts::default();
        self.tidy(now);
    }

    // ---- Going out ----

    /// Every aircraft within `radius` nautical miles.
    pub fn around(&self, lat: f64, lon: f64, radius: f64, found: &mut Vec<Aircraft>) {
        self.places.within(lat, lon, radius, |slot| found.push(self.planes[slot].now));
    }

    pub fn by_address(&self, address: u32) -> Option<Aircraft> {
        self.by_address.get(&address).and_then(|&seat| self.seated(seat)).map(|slot| self.planes[slot as usize].now)
    }

    pub fn by_callsign(&self, callsign: Callsign) -> Option<Aircraft> {
        self.by_callsign.get(&callsign).and_then(|&seat| self.seated(seat)).map(|slot| self.planes[slot as usize].now)
    }

    pub fn by_registration(&self, registration: Registration) -> Option<Aircraft> {
        if let Some(address) = tail::address(&registration) {
            return self.by_address(address);
        }
        let registration = registration.plain();
        self.planes
            .iter()
            .find(|plane| plane.alive && registration.is_some() && plane.now.registration.plain() == registration)
            .map(|plane| plane.now)
    }

    /// Where it has been on this flight.
    pub fn trail(&self, callsign: Callsign) -> &[Point] {
        match self.by_callsign.get(&callsign).and_then(|&seat| self.seated(seat)) {
            Some(slot) => &self.planes[slot as usize].trail,
            None => &[],
        }
    }

    /// The plan of the flight that is under way, or else of the one nearest to now.
    pub fn plan(&self, callsign: Callsign) -> Option<&Plan> {
        self.flights.get(&callsign)?.iter().min_by_key(|plan| {
            let over = matches!(plan.status, Status::Landed | Status::Cancelled) || plan.arrival.actual != 0;
            let flying = plan.status == Status::EnRoute || plan.departure.actual != 0;
            let leaves = first([plan.departure.actual, plan.departure.estimated, plan.departure.scheduled, plan.at]);
            (over || !flying, (leaves - self.now).abs())
        })
    }
}

impl Hear for Sky {
    fn sight(&mut self, sight: &Sight) {
        self.counts.sights += 1;
        let Some(slot) = self.resolve(sight).or_else(|| self.add(sight)) else {
            self.counts.withheld += (!sight.partial && sight.fix.is_somewhere()) as u64;
            return;
        };
        if !self.identify(slot, sight) {
            self.hide(self.planes[slot as usize].now.callsign);
            if self.planes[slot as usize].alive {
                self.remove(slot);
            }
            self.counts.withheld += 1;
            return;
        }
        if sight.fix.is_somewhere() {
            self.advance(slot, sight.feed, &sight.fix);
        }
    }

    fn filing(&mut self, filing: &Filing<'_>) {
        if filing.callsign.is_none() || filing.at < self.now - 48 * HOUR {
            return;
        }
        if filing.restricted || !self.visible.allows(filing.callsign, filing.registration, filing.address) {
            self.restricted.remove(&filing.callsign);
            self.hide(filing.callsign);
            return;
        }
        if self.restricted.contains_key(&filing.callsign) {
            return;
        }
        if self.flights.len() >= MOST_FLIGHTS && !self.flights.contains_key(&filing.callsign) {
            return;
        }

        let plans = self.flights.entry(filing.callsign).or_default();
        let index = plans.iter().position(|plan| plan.key == filing.key).or_else(|| plans.iter().rposition(|plan| plan.fits(filing)));
        let plan = match index {
            Some(index) => &mut plans[index],
            None => {
                if plans.len() >= 4 {
                    plans.remove(0);
                }
                plans.push(Plan::new(filing));
                plans.last_mut().unwrap()
            }
        };
        plan.take(filing);
    }
}

impl Plan {
    fn new(filing: &Filing<'_>) -> Self {
        Self {
            key: filing.key,
            at: 0,
            flow_at: 0,
            route_hash: 0,
            status: Status::Unknown,
            registration: Registration::NONE,
            address: 0,
            kind: Code::NONE,
            origin: filing.origin,
            destination: filing.destination,
            departure: Times::default(),
            arrival: Times::default(),
            altitude: UNKNOWN,
            route: None,
        }
    }

    /// Whether this could be about the same flight: the same two airports, and not tomorrow's.
    fn fits(&self, filing: &Filing<'_>) -> bool {
        let leaves = |times: &Times| first([times.actual, times.estimated, times.scheduled, 0]);
        let (mine, theirs) = (leaves(&self.departure), leaves(&filing.departure));
        let over = matches!(self.status, Status::Landed | Status::Cancelled);
        !self.origin.contradicts(&filing.origin)
            && !self.destination.contradicts(&filing.destination)
            && if mine != 0 && theirs != 0 { (mine - theirs).abs() < 8 * HOUR } else { !over && (filing.at - self.at).abs() < 20 * HOUR }
    }

    fn take(&mut self, filing: &Filing<'_>) {
        let flow = filing.feed == Feed::Flow;
        // Centers let go of a flight without knowing how it ended; only traffic flow can say that one begins again.
        let settled = matches!(self.status, Status::Landed | Status::Cancelled);
        if filing.status != Status::Unknown && (flow || !settled) {
            self.status = filing.status;
        }
        if flow {
            self.key = filing.key;
            self.flow_at = filing.at;
        }
        self.at = self.at.max(filing.at);
        self.origin = filing.origin.or(self.origin);
        self.destination = filing.destination.or(self.destination);
        self.registration = filing.registration.or(self.registration);
        self.kind = filing.kind.or(self.kind);
        if filing.address != 0 {
            self.address = filing.address;
        }
        if filing.altitude != UNKNOWN {
            self.altitude = filing.altitude;
        }
        if flow || self.flow_at < filing.at - HOUR {
            self.departure.take(&filing.departure);
            self.arrival.take(&filing.arrival);
        } else {
            for (mine, theirs) in [(&mut self.departure, filing.departure), (&mut self.arrival, filing.arrival)] {
                let mut all = theirs;
                all.take(mine);
                *mine = all;
            }
        }
        if !filing.route.is_empty() {
            let hash = news::key(Feed::EnRoute, [filing.route, b""]);
            if hash != self.route_hash {
                self.route_hash = hash;
                self.route = Some(xml::plain(filing.route, LONGEST_ROUTE));
            }
        }
    }
}

fn first(times: [i64; 4]) -> i64 {
    times.into_iter().find(|&time| time != 0).unwrap_or(0)
}

/// Which source to follow when several see the same aircraft.
const fn rank(feed: Feed) -> u8 {
    match feed {
        Feed::Surface => 3,
        Feed::Terminal => 2,
        Feed::EnRoute => 1,
        Feed::Flow => 0,
    }
}

/// How long the better source may be quiet before this one is believed instead.
const fn patience(feed: Feed) -> i64 {
    match feed {
        Feed::Flow => 30 * SECOND,
        _ => 10 * SECOND,
    }
}

/// Whether anything that flies could have come from one to the other.
#[inline]
fn reachable(from: &Fix, to: &Fix) -> bool {
    if !from.is_somewhere() || !to.is_somewhere() {
        return true;
    }
    let (lat, lon) =
        ((to.lat - from.lat) as f64 * 60e-5, ((to.lon as i64 - from.lon as i64 + 54_000_000) % 36_000_000 - 18_000_000) as f64 * 60e-5);
    // cos² of the latitude, by its series: this only has to be right to a few percent.
    let angle = from.lat as f64 * (PI / 180e5);
    let squared = angle * angle;
    let narrow = (1.0 - squared * (1.0 - squared * (1.0 / 3.0 - squared * (2.0 / 45.0)))).max(0.0);
    let hours = (to.at - from.at).abs() as f64 / HOUR as f64;
    let most = 2.0 + 1_100.0 * hours;
    lat * lat + lon * lon * narrow <= most * most
}

/// Great-circle distance in nautical miles between places in degrees.
pub fn miles(lat1: f64, lon1: f64, lat2: f64, lon2: f64) -> f64 {
    let (a, b) = (lat1.to_radians(), lat2.to_radians());
    let (dlat, dlon) = ((b - a) / 2.0, (lon2 - lon1).to_radians() / 2.0);
    let h = dlat.sin().powi(2) + a.cos() * b.cos() * dlon.sin().powi(2);
    2.0 * EARTH * h.sqrt().min(1.0).asin()
}

/// Adds a place to a trail unless the line between its neighbors already says it.
#[inline]
fn extend(trail: &mut Vec<Point>, fix: &Fix) {
    let point = Point { at: (fix.at / SECOND) as u32, lat: fix.lat, lon: fix.lon, altitude: if fix.ground { 0 } else { fix.altitude } };
    let Some(&last) = trail.last() else {
        trail.push(point);
        return;
    };
    let ((dx, dy), moved) = step(&last, &point);
    // 0.05 nm.
    if moved < 0.0025 {
        return;
    }
    if let [.., before, _] = trail[..] {
        let ((px, py), past) = step(&before, &last);
        // The sine of the turn is at most that of 1.5 degrees, and it did not turn back.
        let (cross, dot) = (px * dy - py * dx, px * dx + py * dy);
        let straight = dot > 0.0 && cross * cross <= 0.000_685 * past * moved;
        let climbs = before.altitude != UNKNOWN && last.altitude != UNKNOWN && point.altitude != UNKNOWN;
        let level = !climbs || {
            let (whole, part) = ((point.at - before.at).max(1) as i64, (last.at - before.at) as i64);
            let expected = before.altitude as i64 + (point.altitude - before.altitude) as i64 * part / whole;
            (expected - last.altitude as i64).abs() <= 100
        };
        if straight && level && point.at.saturating_sub(before.at) <= 120 {
            *trail.last_mut().unwrap() = point;
            return;
        }
    }
    if trail.len() >= MOST_POINTS {
        // Every second one of the older half, so that a long flight keeps its beginning.
        let mut index = 0;
        trail.retain(|_| {
            index += 1;
            index > MOST_POINTS / 2 || index % 2 == 1
        });
    }
    trail.push(point);
}

/// East and north in nautical miles, and the square of the distance. Good for the short way between two updates.
#[inline]
fn step(from: &Point, to: &Point) -> ((f64, f64), f64) {
    let angle = from.lat as f64 * (PI / 180e5);
    let squared = angle * angle;
    let narrow = 1.0 - squared * (0.5 - squared * (1.0 / 24.0 - squared * (1.0 / 720.0)));
    let (east, north) = ((to.lon as i64 - from.lon as i64) as f64 * 60e-5 * narrow, (to.lat - from.lat) as f64 * 60e-5);
    ((east, north), east * east + north * north)
}
