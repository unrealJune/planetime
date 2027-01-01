//! A made-up sky that speaks like the real one: for tests, benchmarks, and working on Planetime without a login.

use std::fmt::Write;

const AIRPORTS: [(&str, f64, f64); 16] = [
    ("KATL", 33.64, -84.43),
    ("KBOS", 42.36, -71.01),
    ("KCVG", 39.05, -84.66),
    ("KDEN", 39.86, -104.67),
    ("KDFW", 32.90, -97.04),
    ("KDTW", 42.21, -83.35),
    ("KIAH", 29.98, -95.34),
    ("KJFK", 40.64, -73.78),
    ("KLAX", 33.94, -118.41),
    ("KMCO", 28.43, -81.31),
    ("KMIA", 25.79, -80.29),
    ("KMSP", 44.88, -93.22),
    ("KORD", 41.98, -87.90),
    ("KPHX", 33.43, -112.01),
    ("KSEA", 47.45, -122.31),
    ("KSFO", 37.62, -122.38),
];
const AIRLINES: [&str; 8] = ["AAL", "ASA", "DAL", "FFT", "JBU", "NKS", "SWA", "UAL"];
const TYPES: [&str; 8] = ["A20N", "A321", "B38M", "B738", "B739", "B772", "CRJ9", "E75L"];

/// Not in every message, and nothing we want.
const CROSSING: &str = r#"<boundaryCrossings><handoff event="INITIATION"><receivingUnit xsi:type="ns2:IdentifiedUnitReferenceType" sectorIdentifier="12" unitIdentifier="ZOB"/></handoff></boundaryCrossings>"#;

/// Numbers that look random and are the same every time.
struct Dice(u64);

impl Dice {
    fn roll(&mut self, sides: usize) -> usize {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        (self.0 >> 16) as usize % sides
    }
}

struct Flight {
    callsign: String,
    address: u32,
    kind: &'static str,
    from: usize,
    to: usize,
    left: i64,
    lasts: i64,
}

struct Place {
    lat: f64,
    lon: f64,
    altitude: i32,
    speed: f64,
    east: f64,
    north: f64,
}

pub struct Fake {
    flights: Vec<Flight>,
}

/// `2030-01-02T03:04:05.678Z`
pub struct Stamp(pub i64);

impl std::fmt::Display for Stamp {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        let (days, rest) = (self.0.div_euclid(86_400_000), self.0.rem_euclid(86_400_000));
        let shifted = days + 719_468;
        let era = shifted.div_euclid(146_097);
        let of_era = shifted - era * 146_097;
        let year = (of_era - of_era / 1460 + of_era / 36_524 - of_era / 146_096) / 365;
        let of_year = of_era - (365 * year + year / 4 - year / 100);
        let month = (5 * of_year + 2) / 153;
        let day = of_year - (153 * month + 2) / 5 + 1;
        let month = if month < 10 { month + 3 } else { month - 9 };
        let year = year + era * 400 + (month <= 2) as i64;
        let (seconds, millis) = (rest / 1000, rest % 1000);
        write!(f, "{year:04}-{month:02}-{day:02}T{:02}:{:02}:{:02}.{millis:03}Z", seconds / 3600, seconds / 60 % 60, seconds % 60)
    }
}

impl Fake {
    /// `count` flights that are all in the air at `now`.
    pub fn new(count: usize, now: i64) -> Self {
        let mut dice = Dice(0x05EE_D0FA_115C_1E55);
        let flights = (0..count).map(|index| {
            let from = dice.roll(AIRPORTS.len());
            let to = (from + 1 + dice.roll(AIRPORTS.len() - 1)) % AIRPORTS.len();
            let miles = crate::sky::miles(AIRPORTS[from].1, AIRPORTS[from].2, AIRPORTS[to].1, AIRPORTS[to].2);
            let lasts = (miles / 440.0 * 3_600_000.0) as i64;
            Flight {
                callsign: format!("{}{}", AIRLINES[index % AIRLINES.len()], index / AIRLINES.len() + 1),
                address: 0xA0_0001 + index as u32 * 97,
                kind: TYPES[dice.roll(TYPES.len())],
                from,
                to,
                left: now - (lasts as f64 * (0.02 + dice.roll(900) as f64 / 1000.0)) as i64,
                lasts,
            }
        });
        Self { flights: flights.collect() }
    }

    pub fn len(&self) -> usize {
        self.flights.len()
    }

    pub fn is_empty(&self) -> bool {
        self.flights.is_empty()
    }

    fn place(&self, flight: &Flight, at: i64) -> Place {
        let (from, to) = (AIRPORTS[flight.from], AIRPORTS[flight.to]);
        // There and back again, so that it never runs out.
        let trip = ((at - flight.left) as f64 / flight.lasts as f64).rem_euclid(2.0);
        let (done, way) = if trip < 1.0 { (trip, 1.0) } else { (2.0 - trip, -1.0) };
        let (dlat, dlon) = (to.1 - from.1, to.2 - from.2);
        let lat = from.1 + dlat * done;
        let hours = flight.lasts as f64 / 3_600_000.0;
        let (east, north) = (way * dlon * 60.0 * lat.to_radians().cos() / hours, way * dlat * 60.0 / hours);
        let edge = done.min(1.0 - done) * hours;
        Place {
            lat,
            lon: from.2 + dlon * done,
            altitude: ((edge / 0.35).min(1.0) * 360.0) as i32 * 100,
            speed: east.hypot(north),
            east,
            north,
        }
    }

    /// An en route message with a position for each of these flights.
    pub fn en_route(&self, which: impl Iterator<Item = usize>, at: i64) -> String {
        let mut xml = String::with_capacity(64 * 1024);
        xml.push_str(concat!(
            r#"<?xml version="1.0" encoding="UTF-8" standalone="yes"?><ns5:MessageCollection xmlns:ns2="http://www.fixm.aero/base/3.0""#,
            r#" xmlns:ns4="http://www.fixm.aero/foundation/3.0" xmlns:ns3="http://www.fixm.aero/flight/3.0" xmlns:ns5="http://www.faa.aero/nas/3.0">"#
        ));
        for index in which {
            let flight = &self.flights[index];
            let place = self.place(flight, at);
            let (stamp, from, to) = (Stamp(at), AIRPORTS[flight.from].0, AIRPORTS[flight.to].0);
            let _ = write!(
                xml,
                r#"<message xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:type="ns5:FlightMessageType"><flight xsi:type="ns5:NasFlightType" centre="ZID" source="TH" system="ATL" timestamp="{stamp}"><agreed xsi:type="ns5:NasAgreedType"/><arrival xsi:type="ns5:NasArrivalType" arrivalPoint="{to}"><runwayPositionAndTime><runwayTime><estimated time="{}"/></runwayTime></runwayPositionAndTime></arrival><controllingUnit xsi:type="ns2:IdentifiedUnitReferenceType" sectorIdentifier="83" unitIdentifier="ZID"/><departure xsi:type="ns5:NasDepartureType" departurePoint="{from}"><runwayPositionAndTime><runwayTime><actual time="{}"/></runwayTime></runwayPositionAndTime></departure><enRoute xsi:type="ns5:NasEnRouteType">{}<position xsi:type="ns5:NasAircraftPositionType" positionTime="{stamp}" reportSource="SURVEILLANCE" targetPositionTime="{stamp}"><actualSpeed><surveillance uom="KNOTS">{:.1}</surveillance></actualSpeed><altitude uom="FEET">{}.0</altitude><position xsi:type="ns2:LocationPointType"><location srsName="urn:ogc:def:crs:EPSG::4326"><pos>{:.6} {:.6}</pos></location></position><targetAltitude uom="FEET">{}.0</targetAltitude><targetPosition srsName="urn:ogc:def:crs:EPSG::4326"><pos>{:.6} {:.6}</pos></targetPosition><trackVelocity><x uom="KNOTS">{:.1}</x><y uom="KNOTS">{:.1}</y></trackVelocity></position></enRoute><flightIdentification aircraftIdentification="{}" computerId="{index:03}" siteSpecificPlanId="{index}"/><flightStatus fdpsFlightStatus="ACTIVE"/><gufi codeSpace="urn:uuid">{:08x}-1111-4222-8333-{:012x}</gufi><operator><operatingOrganization><organization name="{}"/></operatingOrganization></operator><assignedAltitude><simple uom="FEET">36000.0</simple></assignedAltitude><supplementalData xsi:type="ns5:NasSupplementalDataType"><additionalFlightInformation><nameValue name="MSG_SEQ_NO" value="{index}"/><nameValue name="FDPS_GUFI" value="us.fdps.2030-01-01T00:00:00Z.000/00/{index}"/><nameValue name="FLIGHT_PLAN_SEQ_NO" value="1"/><nameValue name="SOURCE_FORMAT" value="NASD"/><nameValue name="SOURCE_FACILITY" value="ZID"/></additionalFlightInformation></supplementalData></flight></message>"#,
                Stamp(flight.left + flight.lasts),
                Stamp(flight.left),
                if index % 5 == 0 { CROSSING } else { "" },
                place.speed,
                place.altitude,
                place.lat,
                place.lon,
                place.altitude,
                place.lat,
                place.lon,
                place.east,
                place.north,
                flight.callsign,
                index,
                index,
                &flight.callsign[..3],
            );
        }
        xml.push_str("</ns5:MessageCollection>");
        xml
    }

    /// The en route message about a whole plan, which is where the address and the route come from.
    pub fn filed(&self, index: usize, at: i64) -> String {
        let flight = &self.flights[index];
        let name = crate::tail::registration(flight.address);
        format!(
            r#"<?xml version="1.0" encoding="UTF-8" standalone="yes"?><ns5:MessageCollection xmlns:ns2="http://www.fixm.aero/base/3.0" xmlns:ns4="http://www.fixm.aero/foundation/3.0" xmlns:ns3="http://www.fixm.aero/flight/3.0" xmlns:ns5="http://www.faa.aero/nas/3.0"><message xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:type="ns5:FlightMessageType"><flight xsi:type="ns5:NasFlightType" centre="ZID" source="AH" timestamp="{}" flightType="SCHEDULED"><agreed xsi:type="ns5:NasAgreedType"><route xsi:type="ns5:NasRouteType" nasRouteText="{}..ABCDE..FGHIJ.J85.KLMNO..PQRST.STAR2.{}/0130"/></agreed><aircraftDescription xsi:type="ns5:NasAircraftType" aircraftAddress="{:06X}" registration="{}" equipmentQualifier="L" wakeTurbulence="M"><aircraftType><icaoModelIdentifier>{}</icaoModelIdentifier></aircraftType></aircraftDescription><arrival xsi:type="ns5:NasArrivalType" arrivalPoint="{}"/><departure xsi:type="ns5:NasDepartureType" departurePoint="{}"/><flightIdentification aircraftIdentification="{}" computerId="{index:03}"/><flightStatus fdpsFlightStatus="ACTIVE"/><gufi codeSpace="urn:uuid">{index:08x}-1111-4222-8333-{index:012x}</gufi><requestedAltitude><simple uom="FEET">36000.0</simple></requestedAltitude></flight></message></ns5:MessageCollection>"#,
            Stamp(at),
            AIRPORTS[flight.from].0,
            AIRPORTS[flight.to].0,
            flight.address,
            name.as_str(),
            flight.kind,
            AIRPORTS[flight.to].0,
            AIRPORTS[flight.from].0,
            flight.callsign,
        )
    }

    /// An approach radar message with a track for each of these flights.
    pub fn terminal(&self, which: impl Iterator<Item = usize>, at: i64) -> String {
        let mut xml = String::with_capacity(32 * 1024);
        xml.push_str(r#"<?xml version="1.0" encoding="UTF-8"?><ns2:TATrackAndFlightPlan xmlns:ns2="urn:us:gov:dot:faa:atm:terminal:entities:v4-0:tais:terminalautomationinformation"><src>CVG</src>"#);
        for index in which {
            let flight = &self.flights[index];
            let place = self.place(flight, at);
            let _ = write!(
                xml,
                "<record>\n<track><trackNum>{}</trackNum><mrtTime>{}</mrtTime><status>active</status><acAddress>{:06X}</acAddress><xPos>1234</xPos><yPos>-4321</yPos><lat>{:.5}</lat><lon>{:.5}</lon><vVert>{}</vVert><vx>{:.0}</vx><vy>{:.0}</vy><vVertRaw>0</vVertRaw><vxRaw>0</vxRaw><vyRaw>0</vyRaw><frozen>0</frozen><new>0</new><pseudo>0</pseudo><adsb>1</adsb><reportedBeaconCode>{:04}</reportedBeaconCode><reportedAltitude>{}</reportedAltitude></track>\n<flightPlan><sfpn>{index}</sfpn><ocr>normal full</ocr><rnav>0</rnav><scratchPad1>RW9</scratchPad1><entryFix>ABC</entryFix><exitFix/><assignedBeaconCode>1200</assignedBeaconCode><requestedAltitude>0</requestedAltitude><category>F</category><dbi>0</dbi><acid>{}</acid><acType>{}</acType><ECID>{index:03}</ECID><cps>1A</cps><airport>CVG</airport><flightRules>IFR</flightRules><rawFlightRules>E</rawFlightRules><type>A</type><ptdTime/><status>active</status><delete>0</delete><suspended>0</suspended><lld>NONE</lld></flightPlan>\n<enhancedData><eramGufi>KK{index:08}</eramGufi><sfdpsGufi>us.fdps.{index}</sfdpsGufi><departureAirport>{}</departureAirport><destinationAirport>{}</destinationAirport></enhancedData></record>\n",
                index + 1,
                Stamp(at),
                flight.address,
                place.lat,
                place.lon,
                0,
                place.east,
                place.north,
                index % 1000,
                place.altitude,
                flight.callsign,
                flight.kind,
                AIRPORTS[flight.from].0,
                AIRPORTS[flight.to].0,
            );
        }
        xml.push_str("</ns2:TATrackAndFlightPlan>");
        xml
    }

    /// A surface message with these flights rolling at their destination.
    pub fn surface(&self, which: impl Iterator<Item = usize>, at: i64, full: bool) -> String {
        let mut xml = String::with_capacity(16 * 1024);
        xml.push_str(r#"<?xml version="1.0" encoding="UTF-8"?><ns2:asdexMsg xmlns:ns2="urn:us:gov:dot:faa:atm:terminal:entities:v4-0:smes:surfacemovementevent"><airport>KCVG</airport>"#);
        for index in which {
            let flight = &self.flights[index];
            let (_, lat, lon) = AIRPORTS[flight.to];
            let _ = write!(
                xml,
                r#"<positionReport full="{full}" seqNum="{}"><time>{}</time><track>{index}</track><stid>{index}</stid><flightId>{}<mode3ACode>{:04}</mode3ACode></flightId><flightInfo><tgtType>aircraft</tgtType><acType>{}</acType><wake>large</wake><fix>UNK</fix></flightInfo><position><x>100</x><y>200</y><latitude>{:.6}</latitude><longitude>{:.6}</longitude><altitude>875.0</altitude></position><movement><speed>12</speed><heading>271.4</heading></movement><status><di>0</di><dupMode3aCode>0</dupMode3aCode></status><enhancedData><eramGufi>KK{index:08}</eramGufi></enhancedData></positionReport>"#,
                at / 1000 % 10_000,
                Stamp(at),
                if full { format!("<aircraftId>{}</aircraftId>", flight.callsign) } else { String::new() },
                index % 1000,
                flight.kind,
                lat + index as f64 * 1e-5,
                lon + (at % 60_000) as f64 * 1e-7,
            );
        }
        xml.push_str("</ns2:asdexMsg>");
        xml
    }

    /// A traffic flow message with a position and times for each of these flights.
    pub fn flow(&self, which: impl Iterator<Item = usize>, at: i64) -> String {
        let mut xml = String::with_capacity(32 * 1024);
        xml.push_str(r#"<?xml version="1.0" encoding="UTF-8"?><ds:tfmDataService xmlns:ds="urn:us:gov:dot:faa:atm:tfms:tfmdataservice" xmlns:fdm="urn:us:gov:dot:faa:atm:tfms:flightdata" xmlns:nxce="urn:us:gov:dot:faa:atm:tfms:tfmdatacoreelements" xmlns:nxcm="urn:us:gov:dot:faa:atm:tfms:tfmdatacommonmessages"><ds:fltdOutput>"#);
        for index in which {
            let flight = &self.flights[index];
            let place = self.place(flight, at);
            let parts = |angle: f64| {
                let seconds = (angle.abs() * 3600.0).round() as u32;
                (seconds / 3600, seconds / 60 % 60, seconds % 60)
            };
            let ((lat_d, lat_m, lat_s), (lon_d, lon_m, lon_s)) = (parts(place.lat), parts(place.lon));
            let (from, to, stamp) = (AIRPORTS[flight.from].0, AIRPORTS[flight.to].0, Stamp(at));
            let (left, lands) = (Stamp(flight.left), Stamp(flight.left + flight.lasts));
            let head = format!(
                r#"<fdm:fltdMessage acid="{}" airline="{}" arrArpt="{to}" cdmPart="true" depArpt="{from}" fdTrigger="HCS_TRACK_MSG" flightRef="{}" major="{}" sensitivity="A" sourceFacility="KZID" sourceTimeStamp="{stamp}""#,
                flight.callsign,
                &flight.callsign[..3],
                100_000_000 + index,
                &flight.callsign[..3],
            );
            let who = format!(
                r#"<nxcm:qualifiedAircraftId aircraftCategory="JET" userCategory="COMMERCIAL"><nxce:aircraftId>{}</nxce:aircraftId><nxce:computerId><nxce:facilityIdentifier>KZID</nxce:facilityIdentifier><nxce:idNumber>{index:03}</nxce:idNumber></nxce:computerId><nxce:gufi>KK{index:08}</nxce:gufi><nxce:igtd>{left}</nxce:igtd><nxce:departurePoint><nxce:airport>{from}</nxce:airport></nxce:departurePoint><nxce:arrivalPoint><nxce:airport>{to}</nxce:airport></nxce:arrivalPoint></nxcm:qualifiedAircraftId>"#,
                flight.callsign,
            );
            let _ = write!(
                xml,
                r#"{head} msgType="trackInformation"><fdm:trackInformation>{who}<nxcm:speed>{:.0}</nxcm:speed><nxcm:reportedAltitude><nxce:assignedAltitude><nxce:simpleAltitude>{}</nxce:simpleAltitude></nxce:assignedAltitude></nxcm:reportedAltitude><nxcm:position><nxce:latitude><nxce:latitudeDMS degrees="{lat_d:02}" direction="NORTH" minutes="{lat_m:02}" seconds="{lat_s:02}"/></nxce:latitude><nxce:longitude><nxce:longitudeDMS degrees="{lon_d:03}" direction="WEST" minutes="{lon_m:02}" seconds="{lon_s:02}"/></nxce:longitude></nxcm:position><nxcm:timeAtPosition>{stamp}</nxcm:timeAtPosition><nxcm:ncsmTrackData><nxcm:eta etaType="ESTIMATED" timeValue="{lands}"/><nxcm:rvsmData currentCompliance="true" equipped="true" futureCompliance="true"/><nxcm:arrivalFixAndTime arrTime="{lands}" fixName="ARRFX"/><nxcm:departureFixAndTime arrTime="{left}" fixName="DEPFX"/><nxcm:nextEvent latitudeDecimal="41.9" longitudeDecimal="-84.5"/></nxcm:ncsmTrackData></fdm:trackInformation></fdm:fltdMessage>{head} msgType="FlightModify"><fdm:ncsmFlightModify>{who}<fdm:airlineData><nxcm:flightStatusAndSpec><nxcm:flightStatus>ACTIVE</nxcm:flightStatus><nxcm:aircraftModel>{}</nxcm:aircraftModel></nxcm:flightStatusAndSpec><nxcm:etd etdType="ACTUAL" timeValue="{left}"/><nxcm:eta etaType="ESTIMATED" timeValue="{lands}"/><nxcm:flightTimeData airlineOutTime="{left}" gateArrival="{lands}" gateDeparture="{left}" originalArrival="{lands}" originalDeparture="{left}"/><nxcm:rvsmData currentCompliance="true" equipped="true" futureCompliance="true"/></fdm:airlineData></fdm:ncsmFlightModify></fdm:fltdMessage>"#,
                place.speed,
                place.altitude / 100,
                flight.kind,
            );
        }
        xml.push_str("</ds:fltdOutput></ds:tfmDataService>");
        xml
    }
}
