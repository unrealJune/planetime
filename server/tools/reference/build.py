#!/usr/bin/env python3
"""Turns the source CSVs into the compact tables embedded in the server.

    python3 build.py <airports.csv> <runways.csv> <airlines.csv> [output dir]

  airports.csv, runways.csv   https://ourairports.com/data/ (public domain)
  airlines.csv                https://github.com/vradarserver/standing-data (CC0),
                              airlines/schema-01/airlines.csv
"""

import csv
import gzip
import io
import pathlib
import re
import sys
import unicodedata

# An IATA code is often shared by a parent, a subsidiary and a carrier that stopped flying.
# This says which one a person typing "YX4540" means; every other code keeps the file's order.
PREFERRED = {
    "BA": "BAW", "JL": "JAL", "LH": "DLH", "MQ": "ENY", "OH": "JIA",
    "QF": "QFA", "SQ": "SIA", "U2": "EZY", "YX": "RPA",
}


def rows(path, encoding="utf-8-sig"):
    with open(path, encoding=encoding, newline="") as file:
        yield from csv.DictReader(file)


def clean(text):
    return re.sub(r"\s+", " ", text or "").strip()


def ascii_fold(text):
    text = text.replace("ø", "o").replace("Ø", "O").replace("ł", "l").replace("Ł", "L").replace("ß", "ss").replace("æ", "ae")
    return unicodedata.normalize("NFKD", text).encode("ascii", "ignore").decode()


def number(text, digits=5):
    return f"{float(text):.{digits}f}".rstrip("0").rstrip(".") if text else ""


def city(text):
    """"Cincinnati / Covington" and "Paris (Roissy-en-France, Val-d'Oise)" are each one city to a traveler."""
    return clean(re.split(r"\s*/\s*|\s*\(|,", text or "")[0])


def rank(row):
    """Order of importance on the map, 0 first. The styles show rank 0 from afar and 2 only up close."""
    scheduled = row["scheduled_service"] == "yes"
    if row["type"] == "large_airport":
        return 0
    if row["type"] == "medium_airport" and scheduled:
        return 1
    return 2


def write(path, lines):
    buffer = io.BytesIO()
    # A fixed timestamp, so the same input always gives the same file.
    with gzip.GzipFile(fileobj=buffer, mode="wb", compresslevel=9, mtime=0) as file:
        for line in lines:
            file.write(("\t".join(str(cell) for cell in line) + "\n").encode())
    path.write_bytes(buffer.getvalue())
    print(f"{path.name}: {len(lines)} rows, {len(buffer.getvalue()) // 1024} KB")


def main(airports_csv, runways_csv, airlines_csv, out):
    out = pathlib.Path(out)
    code_of = {}
    airports = []
    for row in rows(airports_csv):
        kept = row["type"] in ("large_airport", "medium_airport") or (
            row["type"] == "small_airport" and row["scheduled_service"] == "yes")
        if not kept:
            continue
        code = row["icao_code"] or (row["gps_code"] if len(row["gps_code"]) == 4 else "") or row["ident"]
        code_of[row["ident"]] = code
        name, town = clean(row["name"]), city(row["municipality"])
        folded = ascii_fold(f"{name} {town}")
        airports.append((
            code, row["iata_code"], name, town, row["iso_country"],
            number(row["latitude_deg"]), number(row["longitude_deg"]), row["elevation_ft"], rank(row),
            folded if folded != f"{name} {town}" else ""))
    airports.sort(key=lambda line: (line[8], line[0]))
    write(out / "airports.tsv.gz", airports)

    runways = []
    for row in rows(runways_csv):
        ends = [row["le_latitude_deg"], row["le_longitude_deg"], row["he_latitude_deg"], row["he_longitude_deg"]]
        if row["airport_ident"] not in code_of or row["closed"] == "1" or not all(ends):
            continue
        name = "/".join(end for end in (row["le_ident"], row["he_ident"]) if end)
        runways.append((code_of[row["airport_ident"]], name, row["width_ft"] or "", row["length_ft"] or "", *map(number, ends)))
    runways.sort()
    write(out / "runways.tsv.gz", runways)

    airlines = [(row["ICAO"], row["IATA"], clean(row["Name"])) for row in rows(airlines_csv) if len(row["ICAO"]) == 3]
    airlines.sort(key=lambda line: (PREFERRED.get(line[1]) != line[0], line[0]))
    write(out / "airlines.tsv.gz", airlines)


if __name__ == "__main__":
    if len(sys.argv) not in (4, 5):
        sys.exit(__doc__)
    default = pathlib.Path(__file__).resolve().parents[2] / "src/Planetime.Server/Reference/Data"
    main(*sys.argv[1:4], sys.argv[4] if len(sys.argv) == 5 else default)
