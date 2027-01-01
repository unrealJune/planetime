//! The whole program, with a stand-in for Solace's library and for the broker behind it.
#![cfg(unix)]

use std::io::{BufRead, BufReader, Read, Write};
use std::net::TcpStream;
use std::path::PathBuf;
use std::process::{Child, Command, Stdio};
use std::time::{Duration, Instant};

use planetime_swim::fake::Fake;
use planetime_swim::http::now;
use serde_json::Value;

struct Program {
    child: Child,
    address: String,
}

impl Drop for Program {
    fn drop(&mut self) {
        _ = self.child.kill();
        _ = self.child.wait();
    }
}

impl Program {
    fn start(settings: &[(&str, &str)]) -> Self {
        let mut command = Command::new(env!("CARGO_BIN_EXE_planetime-swim"));
        command.env_clear().env("SWIM_LISTEN", "127.0.0.1:0").envs(settings.iter().copied()).stderr(Stdio::piped());
        let mut child = command.spawn().unwrap();
        let mut lines = BufReader::new(child.stderr.take().unwrap()).lines();
        let address = lines
            .by_ref()
            .map_while(Result::ok)
            .find_map(|line| line.strip_prefix("Listening on ").map(String::from))
            .expect("it did not start");
        // Somebody has to keep reading, or the program would stop at a full pipe.
        std::thread::spawn(move || lines.map_while(Result::ok).for_each(|line| eprintln!("{line}")));
        Self { child, address }
    }

    fn ask(&self, path: &str) -> (u16, Value) {
        let mut stream = TcpStream::connect(&self.address).unwrap();
        write!(stream, "GET {path} HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n").unwrap();
        let mut answer = String::new();
        stream.read_to_string(&mut answer).unwrap();
        let (head, body) = answer.split_once("\r\n\r\n").unwrap();
        (head.split(' ').nth(1).unwrap().parse().unwrap(), serde_json::from_str(body).unwrap())
    }

    fn wait_for(&self, what: &str, done: impl Fn(&Value) -> bool) -> Value {
        let start = Instant::now();
        loop {
            let status = self.ask("/v1/status").1;
            if done(&status) {
                return status;
            }
            assert!(start.elapsed() < Duration::from_secs(20), "{what}: {status}");
            std::thread::sleep(Duration::from_millis(50));
        }
    }
}

fn folder(name: &str) -> PathBuf {
    let folder = PathBuf::from(env!("CARGO_TARGET_TMPDIR")).join(format!("{name}-{}", std::process::id()));
    std::fs::create_dir_all(&folder).unwrap();
    folder
}

#[test]
fn listens_acknowledges_and_comes_back() {
    let folder = folder("stand-in");
    let (library, messages, log) = (folder.join("libstandin.so"), folder.join("messages"), folder.join("log"));
    let source = concat!(env!("CARGO_MANIFEST_DIR"), "/tests/stand_in.c");
    assert!(
        Command::new("cc").args(["-shared", "-fPIC", "-O1", "-w", "-pthread", "-o"]).arg(&library).arg(source).status().unwrap().success()
    );
    let fake = Fake::new(30, now());
    let lines: Vec<String> =
        (0..30).map(|index| fake.filed(index, now())).chain([fake.en_route(0..30, now()), "nonsense".into()]).collect();
    std::fs::write(&messages, lines.join("\n") + "\n").unwrap();

    let program = Program::start(&[
        ("SWIM_SOLCLIENT", library.to_str().unwrap()),
        ("SWIM_USER", "me"),
        ("SWIM_PASSWORD", "test-only"),
        ("SWIM_SFDPS_QUEUE", "me.FDPS.queue"),
        ("STAND_IN_LOG", log.to_str().unwrap()),
        ("STAND_IN_MESSAGES", messages.to_str().unwrap()),
    ]);
    // Two flows, and two more after the connection was lost.
    let status = program.wait_for("messages", |status| status["feeds"]["sfdps"]["messages"] == 4 * 31);
    assert_eq!((&status["aircraft"], &status["flights"]), (&30.into(), &30.into()));
    program.wait_for("broken messages", |status| status["broken"] == 4);
    assert_eq!(program.ask("/readyz").0, 200);

    let log = std::fs::read_to_string(&log).unwrap();
    for line in [
        "session SESSION_VPN_NAME=FDPS",
        "session SESSION_COMPRESSION_LEVEL=1",
        "session SESSION_USERNAME=me",
        "session SESSION_APPLICATION_DESCRIPTION=planetime-swim",
        "flow FLOW_BIND_NAME=me.FDPS.queue",
        "flow FLOW_BIND_ENTITY_ID=2",
        "flow FLOW_ACKMODE=2",
    ] {
        assert!(log.lines().any(|known| known == line), "{line}");
    }
    assert!(log.lines().any(|line| line.starts_with("session SESSION_CLIENT_NAME=planetime-swim/SFDPS/")), "not this computer's name");
    assert_eq!(log.lines().filter(|line| line.starts_with("ack ")).count(), 4 * 32, "also what could not be read");
    assert_eq!(log.lines().filter(|line| *line == "flow destroyed").count(), 2);
    assert_eq!(log.lines().filter(|line| *line == "session destroyed").count(), 2);
    _ = std::fs::remove_dir_all(folder);
}

#[test]
fn says_what_is_missing() {
    let run = |settings: &[(&str, &str)]| {
        let output = Command::new(env!("CARGO_BIN_EXE_planetime-swim")).env_clear().envs(settings.iter().copied()).output().unwrap();
        assert!(!output.status.success());
        String::from_utf8(output.stderr).unwrap()
    };
    assert!(run(&[]).contains("SWIM_FAKE"));
    assert!(run(&[("SWIM_TFMS_QUEUE", "q")]).contains("SWIM_TFMS_USER"));
    assert!(run(&[("SWIM_FAKE", "9"), ("SWIM_LISTEN", "here")]).contains("SWIM_LISTEN"));
    assert!(run(&[("SWIM_FAKE", "9"), ("SWIM_BLOCKED_FILE", "/nowhere")]).contains("/nowhere"));
    assert!(
        run(&[("SWIM_TFMS_QUEUE", "q"), ("SWIM_USER", "u"), ("SWIM_PASSWORD", "p"), ("SWIM_SOLCLIENT", "/nowhere.so")])
            .contains("/nowhere.so")
    );
}

#[test]
fn makes_up_a_sky() {
    let program = Program::start(&[("SWIM_FAKE", "500")]);
    program.wait_for("flights", |status| status["aircraft"].as_u64() > Some(300));
    let (code, answer) = program.ask("/v2/point/39/-95/1000");
    assert_eq!(code, 200);
    assert!(answer["ac"].as_array().unwrap().len() > 100);
    assert_eq!(program.ask("/nothing").0, 404);
}
