#!/usr/bin/env python3
"""Builds the simulated sky that `Feeds:Replay` serves during development.

    python3 build.py <recording.json> <routes dir> [output file]

  recording.json   one answer from https://api.adsb.lol/v2/point/39.05/-84.67/250 (ODbL 1.0)
  routes dir       <AIRLINE>-all.csv files from
                   https://github.com/vradarserver/standing-data, routes/schema-01 (CC0)

Overflights and light aircraft are the recorded ones, continued along their tracks. Arrivals and
departures at CVG are scripted: real callsigns on real routes, flown by airframes from the recording.
Every path is a list of [lat, lon, altitude or null on the ground, seconds], repeated for ever.
"""

import csv
import gzip
import io
import json
import math
import pathlib
import random
import sys

CVG = (39.0488, -84.6678)
REACH = 245  # nm round CVG: what one upstream request can cover
EARTH = 3440.065
CYCLE = 1920  # seconds between two landings of the same scripted flight
RUNWAYS = {"18L": (39.0559, -84.6467), "18C": (39.0647, -84.6686), "18R": (39.0709, -84.6837)}
CARRIERS = ("DAL", "EDV", "AAL", "UAL", "RPA", "SKW", "SWA", "FFT", "AAY", "JIA", "ENY", "GTI", "GJS")

random.seed(2824)


def distance(a, b):
    la, lb = math.radians(a[0]), math.radians(b[0])
    dlat, dlon = lb - la, math.radians(b[1] - a[1])
    h = math.sin(dlat / 2) ** 2 + math.cos(la) * math.cos(lb) * math.sin(dlon / 2) ** 2
    return 2 * EARTH * math.asin(min(1, math.sqrt(h)))


def bearing(a, b):
    la, lb, dlon = math.radians(a[0]), math.radians(b[0]), math.radians(b[1] - a[1])
    y = math.sin(dlon) * math.cos(lb)
    x = math.cos(la) * math.sin(lb) - math.sin(la) * math.cos(lb) * math.cos(dlon)
    return math.degrees(math.atan2(y, x)) % 360


def travel(a, course, nm):
    la, lo, c, d = math.radians(a[0]), math.radians(a[1]), math.radians(course), nm / EARTH
    lat = math.asin(math.sin(la) * math.cos(d) + math.cos(la) * math.sin(d) * math.cos(c))
    lon = lo + math.atan2(math.sin(c) * math.sin(d) * math.cos(la), math.cos(d) - math.sin(la) * math.sin(lat))
    return math.degrees(lat), (math.degrees(lon) + 540) % 360 - 180


def curve(points, closed=False, steps=24):
    """A centripetal Catmull-Rom spline through (lat, lon, altitude, speed): turns instead of corners."""
    flat = [(p[1] * math.cos(math.radians(CVG[0])), p[0], p[2], p[3]) for p in points]
    if closed:
        flat = [flat[-1], *flat, flat[0], flat[1]]
    else:
        flat = [tuple(2 * a - b for a, b in zip(flat[0], flat[1])), *flat, tuple(2 * a - b for a, b in zip(flat[-1], flat[-2]))]
    out = []
    for p0, p1, p2, p3 in zip(flat, flat[1:], flat[2:], flat[3:]):
        def knot(t, a, b):
            return t + max(1e-6, math.hypot(b[0] - a[0], b[1] - a[1])) ** 0.5
        t0 = 0
        t1 = knot(t0, p0, p1)
        t2 = knot(t1, p1, p2)
        t3 = knot(t2, p2, p3)
        for step in range(steps):
            f = step / steps
            t = t1 + (t2 - t1) * f
            xy = []
            for axis in (0, 1):
                a1 = (t1 - t) / (t1 - t0) * p0[axis] + (t - t0) / (t1 - t0) * p1[axis]
                a2 = (t2 - t) / (t2 - t1) * p1[axis] + (t - t1) / (t2 - t1) * p2[axis]
                a3 = (t3 - t) / (t3 - t2) * p2[axis] + (t - t2) / (t3 - t2) * p3[axis]
                b1 = (t2 - t) / (t2 - t0) * a1 + (t - t0) / (t2 - t0) * a2
                b2 = (t3 - t) / (t3 - t1) * a2 + (t - t1) / (t3 - t1) * a3
                xy.append((t2 - t) / (t2 - t1) * b1 + (t - t1) / (t2 - t1) * b2)
            out.append((xy[1], xy[0] / math.cos(math.radians(CVG[0])), p1[2] + (p2[2] - p1[2]) * f, p1[3] + (p2[3] - p1[3]) * f))
    out.append((points[0] if closed else points[-1])[:4])
    return out


def timed(path, ground_below=None, near=10, far=60):
    """Adds the clock, and keeps one sample every `near` seconds close to CVG and `far` further out."""
    out, clock, last = [], 0.0, None
    for index, point in enumerate(path):
        if last is not None:
            clock += distance(last, point) / max(8, (last[3] + point[3]) / 2) * 3600
        last = point
        gap = near if distance(point, CVG) < 45 else far
        if out and index < len(path) - 1 and clock - out[-1][3] < gap:
            continue
        on_ground = ground_below is not None and ground_below(point)
        out.append([round(point[0], 5), round(point[1], 5), None if on_ground else round(point[2]), round(clock, 1)])
    return out


def delta_2824():
    """Orlando to Cincinnati, up the east side of the field and round onto the 18C localizer."""
    return [
        (28.4180, -81.2830, 90, 145), (28.5600, -81.2900, 3800, 220), (28.9500, -81.5000, 12000, 320), (29.8000, -81.9500, 24000, 420),
        (31.0000, -82.4500, 33000, 452), (33.0000, -83.2000, 36000, 455), (34.9000, -83.7500, 36000, 450), (36.4000, -84.0500, 36000, 446),
        (37.3000, -84.1800, 29000, 425), (38.0500, -84.2300, 17000, 350), (38.5500, -84.2700, 11000, 290), (38.8500, -84.3600, 8000, 250),
        (39.0500, -84.4150, 5800, 220), (39.1900, -84.4250, 4200, 200), (39.2750, -84.4650, 3400, 186), (39.2700, -84.5350, 2950, 176),
        (39.2234, -84.6012, 2725, 169), (39.1800, -84.6560, 2550, 158), (39.1400, -84.6685, 2350, 146), (39.1000, -84.6686, 1600, 140),
        (39.0647, -84.6686, 890, 136), (39.0450, -84.6687, 880, 50), (39.0415, -84.6660, 880, 18), (39.0470, -84.6635, 880, 14)]


def landing(origin, runway):
    """From `origin`'s direction, onto a southbound final."""
    lat, lon = RUNWAYS[runway]
    start = bearing(CVG, origin)
    far = travel(CVG, start, min(150, 0.8 * distance(CVG, origin)))
    side = 1 if start < 180 else -1
    points = [(*far, 27000, 420), (*travel(CVG, start, 80), 17000, 360), (*travel(CVG, start, 42), 11000, 290)]
    base = random.uniform(8.5, 12.5)
    if 90 < start < 270:
        # From the south: a downwind leg, then base.
        wide = lon + side * random.uniform(0.16, 0.24)
        points += [(lat - 0.20, wide + side * 0.03, 7500, 245), (lat + 0.02, wide, 5500, 215), (lat + base / 60 - 0.03, wide, 3900, 195),
                   (lat + base / 60 + 0.01, lon + side * 0.10, 3200, 180)]
    else:
        points += [(*travel((lat + base / 60 + 0.04, lon), start, 11), 5200, 215), (lat + base / 60 + 0.03, lon + side * 0.045, 3500, 185)]
    points += [(lat + 0.110, lon + side * 0.004, 2750, 160), (lat + 0.070, lon, 2150, 145), (lat + 0.035, lon, 1550, 138),
               (lat, lon, 890, 134), (lat - 0.019, lon, 880, 55), (lat - 0.023, lon + 0.004, 880, 18), (39.0480, -84.6640, 880, 14)]
    return points


def takeoff(destination, runway):
    lat, lon = RUNWAYS[runway]
    course = bearing(CVG, destination)
    turn = 1 if course < 180 else -1
    points = [(39.0480, -84.6640, 880, 12), (lat - 0.003, lon + 0.004, 880, 14), (lat - 0.004, lon, 880, 30), (lat - 0.016, lon, 880, 140),
              (lat - 0.030, lon, 1500, 165), (lat - 0.085, lon, 3800, 210)]
    if course < 70 or course > 290:
        points += [(lat - 0.11, lon + turn * 0.10, 5800, 240), (lat + 0.02, lon + turn * 0.20, 8200, 255)]
    else:
        points += [(lat - 0.13, lon + turn * 0.05, 5600, 240)]
    return points + [(*travel(CVG, course, 30), 12500, 300), (*travel(CVG, course, 65), 21000, 380), (*travel(CVG, course, 150), 33000, 440)]


def overflight(seen):
    """The chord its track cuts across the recorded circle, flown end to end."""
    here, course, speed = (seen["lat"], seen["lon"]), seen["track"], seen["gs"]

    def edge(heading):
        nm = 0
        while distance(travel(here, heading, nm), CVG) < REACH and nm < 2 * REACH:
            nm += 1
        return nm

    behind, ahead = edge((course + 180) % 360), edge(course)
    rate = seen.get("baro_rate") or 0
    rate = rate if abs(rate) > 300 else 0
    low, high = (min(seen["alt_baro"], 12000), max(seen["alt_baro"], 35000)) if rate else (seen["alt_baro"],) * 2
    points = []
    for nm in range(-behind, ahead + 1, 6):
        seconds = nm / speed * 3600
        altitude = min(high, max(low, seen["alt_baro"] + rate * seconds / 60))
        points.append([*(round(x, 5) for x in travel(here, course + (0 if nm >= 0 else 180), abs(nm))), round(altitude / 25) * 25, round((nm + behind) / speed * 3600, 1)])
    return points, behind / speed * 3600


def wander(seen):
    """A closed tour of the neighborhood that passes through the recorded position."""
    here, course, speed = (seen["lat"], seen["lon"]), seen.get("track") or 0, max(55, seen.get("gs") or 90)
    radius = random.uniform(4, 11)
    side = random.choice((90, -90))
    center = travel(here, course + side, radius)
    first = bearing(center, here)
    points = [(*here, seen["alt_baro"], speed)]
    for step in range(1, 7):
        angle = first + step * 360 / 7 * (1 if side > 0 else -1)
        points.append((*travel(center, angle, radius * random.uniform(0.55, 1.35)), max(1100, seen["alt_baro"] + random.uniform(-500, 500)), speed * random.uniform(0.92, 1.06)))
    return timed(curve(points, closed=True), near=15, far=25)


def main(recording, routes_dir, out):
    seen = [a for a in json.load(open(recording, encoding="utf-8"))["ac"] if "alt_baro" in a and "lat" in a]
    places = {}
    reference = pathlib.Path(__file__).resolve().parents[2] / "src/Planetime.Server/Reference/Data/airports.tsv.gz"
    for line in gzip.open(reference, "rt", encoding="utf-8"):
        cells = line.split("\t")
        places[cells[0]] = (float(cells[5]), float(cells[6]))

    sky, used = [], {"a44cfd"}

    def add(airframe, callsign, points, period, phase, start=0):
        used.add(airframe["hex"])
        sky.append({
            "hex": airframe["hex"], "flight": callsign, "r": airframe.get("r"), "t": airframe.get("t"), "category": airframe.get("category"),
            "squawk": airframe.get("squawk") or f"{random.randrange(0o1000, 0o7000):04o}",
            "period": round(period, 1), "phase": round(phase, 1), "start": round(start, 1), "points": points})

    # DAL2824 appears 110 nm out with its whole flight behind it, and is first seen 12 minutes from landing.
    def grounded(point):
        return point[2] <= 890 and distance(point, CVG) < 3

    delta = timed(curve(delta_2824()), ground_below=grounded)
    appears = next(p[3] for p in delta if distance(p, CVG) < 110)
    touchdown = next(p[3] for p in delta if p[2] is None)
    period = delta[-1][3] - appears + 60
    add({"hex": "a44cfd", "r": "N3764D", "t": "B738", "category": "A3", "squawk": "3401"}, "DAL2824", delta, period, touchdown - 12 * 60 - appears, appears)

    routes = []
    for file in sorted(pathlib.Path(routes_dir).glob("*.csv")):
        if file.stat().st_size > 1000:
            routes += [(row["Callsign"], row["AirportCodes"].split("-")) for row in csv.DictReader(open(file, encoding="utf-8-sig"))]
    flown = {(a.get("flight") or "").strip() for a in seen}
    pool = {}
    # Airframes that were low or parked when recorded, so the overflights keep their own.
    for a in seen:
        if a.get("r") and a.get("category") in ("A2", "A3", "A4", "A5") and (a["alt_baro"] == "ground" or a["alt_baro"] < 14000):
            pool.setdefault((a.get("flight") or "").strip()[:3], []).append(a)
    random.shuffle(routes)
    for kind, wanted in (("arrival", 16), ("departure", 14)):
        made, per = 0, {}
        for callsign, legs in routes:
            carrier = callsign[:3]
            if made == wanted:
                break
            if carrier not in CARRIERS or len(legs) != 2 or not pool.get(carrier) or per.get(carrier, 0) >= 3 or callsign in flown or callsign == "DAL2824":
                continue
            other = places.get(legs[0] if kind == "arrival" else legs[1])
            if legs[1 if kind == "arrival" else 0] != "KCVG" or other is None or not 180 < distance(CVG, other) < 1900:
                continue
            runway = ("18L", "18R", "18C")[made % 3]
            path = timed(curve(landing(other, runway) if kind == "arrival" else takeoff(other, runway)), ground_below=grounded)
            add(pool[carrier].pop(), callsign, path, max(CYCLE, path[-1][3] + 30), CYCLE * made / wanted)
            flown.add(callsign)
            per[carrier] = per.get(carrier, 0) + 1
            made += 1
        print(f"{kind}s: {made}")

    for a in seen:
        if a["hex"] in used or a["hex"].startswith("~") or not a.get("r") or a["alt_baro"] == "ground" or not a.get("gs"):
            continue
        callsign = (a.get("flight") or "").strip()
        if a["alt_baro"] >= 14000 and a.get("track") is not None and a["gs"] > 200:
            points, phase = overflight(a)
            if len(points) > 8:
                add(a, callsign, points, points[-1][3] + 5, phase)
        elif a["alt_baro"] < 12000 and a.get("category") in ("A1", "A7") and distance((a["lat"], a["lon"]), CVG) < 200:
            points = wander(a)
            add(a, callsign, points, points[-1][3], 0)

    buffer = io.BytesIO()
    with gzip.GzipFile(fileobj=buffer, mode="wb", compresslevel=9, mtime=0) as file:
        file.write(json.dumps({"source": "https://www.adsb.lol/ (ODbL 1.0), continued by simulation", "aircraft": sky}, separators=(",", ":")).encode())
    out = pathlib.Path(out)
    out.write_bytes(buffer.getvalue())
    print(f"{out.name}: {len(sky)} aircraft, {sum(len(a['points']) for a in sky)} points, {len(buffer.getvalue()) // 1024} KB")


if __name__ == "__main__":
    if len(sys.argv) not in (3, 4):
        sys.exit(__doc__)
    default = pathlib.Path(__file__).resolve().parents[2] / "src/Planetime.Server/Feeds/Replay/sky.json.gz"
    main(*sys.argv[1:3], sys.argv[3] if len(sys.argv) == 4 else default)
