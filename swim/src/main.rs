//! Reads its settings from the environment, listens to the feeds and answers.

use std::net::SocketAddr;
use std::path::PathBuf;
use std::sync::Arc;
use std::sync::mpsc::{self, RecvTimeoutError};
use std::thread::JoinHandle;
use std::time::{Duration, Instant, SystemTime};

use hyper::server::conn::http1;
use hyper::service::service_fn;
use hyper_util::rt::{TokioIo, TokioTimer};
use planetime_swim::fake::Fake;
use planetime_swim::hash::Set;
use planetime_swim::http::{Service, now};
use planetime_swim::keep;
use planetime_swim::sky::{Sky, Visible};
use planetime_swim::solace::{self, Subscription};
use planetime_swim::text::Callsign;
use tokio::net::TcpListener;

const TIDY: Duration = Duration::from_secs(30);
/// Only a crash needs what is kept in between, and it is of use for ten minutes.
const KEEP: Duration = Duration::from_secs(300);

fn main() {
    if let Err(why) = run() {
        eprintln!("{why}");
        std::process::exit(1);
    }
}

fn setting(name: &str) -> Option<String> {
    std::env::var(name).ok().map(|value| value.trim().to_string()).filter(|value| !value.is_empty())
}

fn run() -> Result<(), String> {
    let listen = setting("SWIM_LISTEN").unwrap_or_else(|| "127.0.0.1:8090".into());
    let address: SocketAddr = listen.parse().map_err(|_| format!("SWIM_LISTEN is not an address and a port: {listen}"))?;
    let subscriptions = subscriptions(setting)?;
    let fake = setting("SWIM_FAKE").map(|count| count.parse::<usize>().map_err(|_| "SWIM_FAKE is a number of flights.")).transpose()?;
    if subscriptions.is_empty() && fake.is_none() {
        return Err("No feed is set up. See README.md, or try SWIM_FAKE=2000.".into());
    }

    let blocked = setting("SWIM_BLOCKED_FILE");
    let visible = match &blocked {
        Some(path) => all_but(path)?,
        None => {
            eprintln!("No list of blocked aircraft, so only airline flights are shown");
            Visible::Airlines
        }
    };
    let mut sky = Sky::new(visible);
    let data = setting("SWIM_DATA").map(PathBuf::from);
    if let Some(folder) = &data {
        match keep::load(folder, &mut sky, now()) {
            Ok(count) => eprintln!("{count} flights go on from before"),
            Err(why) => eprintln!("What was kept in SWIM_DATA is not used: {why}"),
        }
    }
    let service = Arc::new(Service::new(sky));

    if !subscriptions.is_empty() {
        solace::load(&setting("SWIM_SOLCLIENT").unwrap_or_else(|| "libsolclient.so.1".into()))?;
        let certificates = setting("SWIM_CERTIFICATES").unwrap_or_else(|| "/etc/ssl/certs".into());
        for subscription in subscriptions {
            let (service, certificates) = (service.clone(), certificates.clone());
            spawn(subscription.name, move || solace::listen(&subscription, &certificates, &service));
        }
    }
    if let Some(count) = fake {
        let service = service.clone();
        spawn("fake", move || pretend(count, &service));
    }
    let (stop, stopped) = mpsc::channel::<()>();
    let tidy = {
        let service = service.clone();
        let keep = move |service: &Service| {
            let Some(folder) = &data else { return };
            let kept = service.sky().keep(now());
            if let Err(error) = keep::save(folder, &kept) {
                eprintln!("SWIM_DATA {}: {error}", folder.display());
            }
        };
        spawn("tidy", move || {
            let mut known = blocked.as_deref().and_then(changed);
            let mut kept = Instant::now();
            while stopped.recv_timeout(TIDY) == Err(RecvTimeoutError::Timeout) {
                service.sky().tidy(now());
                // A new list comes every month, and has to count without anybody thinking of a restart.
                let latest = blocked.as_deref().and_then(changed);
                let mut due = kept.elapsed() >= KEEP;
                if let Some(path) = &blocked
                    && latest != known
                {
                    known = latest;
                    match all_but(path) {
                        Ok(visible) => {
                            service.sky().show(visible);
                            // Nor does anybody on it stay in the file.
                            due = true;
                        }
                        Err(why) => eprintln!("The list before stays: {why}"),
                    }
                }
                if due {
                    keep(&service);
                    kept = Instant::now();
                }
            }
            keep(&service);
        })
    };

    let runtime = tokio::runtime::Builder::new_current_thread().enable_all().build().map_err(|error| error.to_string())?;
    let served = runtime.block_on(serve(address, service)).map_err(|error| format!("{address}: {error}"));
    drop(stop);
    _ = tidy.join();
    served
}

fn spawn(name: &str, work: impl FnOnce() + Send + 'static) -> JoinHandle<()> {
    std::thread::Builder::new().name(name.into()).spawn(work).expect("a thread")
}

fn changed(path: &str) -> Option<SystemTime> {
    std::fs::metadata(path).and_then(|file| file.modified()).ok()
}

fn all_but(path: &str) -> Result<Visible, String> {
    let list = std::fs::read_to_string(path).map_err(|error| format!("SWIM_BLOCKED_FILE {path}: {error}"))?;
    let blocked: Set<Callsign> = names(&list).collect();
    if blocked.is_empty() {
        // An empty list is more likely a mistake than a country without secrets.
        return Err(format!("There are no names in {path}."));
    }
    eprintln!("{} names are blocked", blocked.len());
    Ok(Visible::AllBut(blocked))
}

/// One name to a line, or the first of several separated by commas. `#` begins a comment.
fn names(list: &str) -> impl Iterator<Item = Callsign> {
    list.lines()
        .filter_map(|line| line.split(['#', ',']).next())
        .map(|name| Callsign::new(name.trim_matches('"').as_bytes()).plain())
        .filter(Callsign::is_some)
}

fn subscriptions(setting: impl Fn(&str) -> Option<String>) -> Result<Vec<Subscription>, String> {
    let mut found = vec![];
    for (name, vpn) in [("SFDPS", "FDPS"), ("STDDS", "STDDS"), ("TFMS", "TFMS")] {
        let get = |what: &str| setting(&format!("SWIM_{name}_{what}"));
        let Some(queue) = get("QUEUE") else { continue };
        // One login can hold all subscriptions, or each can have its own.
        let need = |what: &str| get(what).or_else(|| setting(&format!("SWIM_{what}"))).ok_or(format!("SWIM_{name}_{what} is missing."));
        let flows = get("FLOWS").unwrap_or_else(|| "2".into());
        found.push(Subscription {
            name,
            url: need("URL").unwrap_or_else(|_| "tcps://ems2.swim.faa.gov:55443".into()),
            vpn: get("VPN").unwrap_or_else(|| vpn.into()),
            user: need("USER")?,
            password: need("PASSWORD")?,
            queue,
            flows: flows.parse().ok().filter(|flows| (1..=32).contains(flows)).ok_or(format!("SWIM_{name}_FLOWS is from 1 to 32."))?,
        });
    }
    Ok(found)
}

async fn serve(address: SocketAddr, service: Arc<Service>) -> std::io::Result<()> {
    let listener = TcpListener::bind(address).await?;
    eprintln!("Listening on {}", listener.local_addr()?);
    let mut stop = std::pin::pin!(stop());
    loop {
        let stream = tokio::select! {
            () = &mut stop => return Ok(()),
            accepted = listener.accept() => match accepted {
                Ok((stream, _)) => stream,
                // Out of file handles, most likely. Trying again at once would not help.
                Err(_) => {
                    tokio::time::sleep(Duration::from_millis(100)).await;
                    continue;
                }
            },
        };
        _ = stream.set_nodelay(true);
        let service = service.clone();
        tokio::spawn(async move {
            let answer = service_fn(|request| std::future::ready(service.respond(&request)));
            // Whoever hangs up in the middle of an answer knows it already.
            _ = http1::Builder::new()
                .timer(TokioTimer::new())
                .header_read_timeout(Duration::from_secs(90))
                .serve_connection(TokioIo::new(stream), answer)
                .await;
        });
    }
}

async fn stop() {
    #[cfg(unix)]
    {
        use tokio::signal::unix::{SignalKind, signal};
        if let Ok(mut terminate) = signal(SignalKind::terminate()) {
            tokio::select! {
                _ = terminate.recv() => {}
                _ = tokio::signal::ctrl_c() => {}
            }
            return;
        }
    }
    _ = tokio::signal::ctrl_c().await;
}

/// A made-up sky at the pace of the real one: every flight every twelve seconds, and the other feeds in between.
fn pretend(count: usize, service: &Service) {
    // Counted from the full hour, so that the same flights go on after a restart.
    let fake = Fake::new(count, now() / 3_600_000 * 3_600_000);
    for index in 0..fake.len() {
        service.hear(fake.filed(index, now()).as_bytes(), now());
    }
    let batches = fake.len().div_ceil(50);
    let mut due = Instant::now();
    for batch in (0..batches).cycle() {
        let which = batch * 50..(batch * 50 + 50).min(fake.len());
        let at = now();
        service.hear(fake.en_route(which.clone(), at).as_bytes(), at);
        service.hear(fake.flow(which.clone().step_by(5), at).as_bytes(), at);
        if batch == 0 {
            service.hear(fake.terminal(which, at).as_bytes(), at);
        }
        due += Duration::from_secs(12) / batches as u32;
        std::thread::sleep(due.saturating_duration_since(Instant::now()));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reads_the_list_of_blocked_names() {
        let list = "# July\nN123AB\n\"XOJ77\",private\n\n  n9 # old\n???\nC-FABC\n";
        assert_eq!(names(list).map(|name| name.as_str().to_string()).collect::<Vec<_>>(), ["N123AB", "XOJ77", "N9", "CFABC"]);
    }

    #[test]
    fn an_empty_list_is_a_mistake() {
        let path = std::env::temp_dir().join(format!("planetime-swim-{}", std::process::id()));
        let path = path.to_str().unwrap();
        assert!(all_but(path).is_err() && changed(path).is_none());
        std::fs::write(path, "# nobody\n").unwrap();
        assert!(all_but(path).is_err() && changed(path).is_some());
        std::fs::write(path, "N1\n").unwrap();
        assert!(all_but(path).is_ok());
        std::fs::remove_file(path).unwrap();
    }

    #[test]
    fn reads_subscriptions() {
        let with = |pairs: &'static [(&str, &str)]| {
            subscriptions(move |name| pairs.iter().find(|(known, _)| *known == name).map(|(_, value)| value.to_string()))
        };
        assert!(with(&[]).unwrap().is_empty());
        assert!(with(&[("SWIM_TFMS_QUEUE", "q")]).unwrap_err().contains("SWIM_TFMS_USER"));
        let all = with(&[
            ("SWIM_USER", "me"),
            ("SWIM_PASSWORD", "p"),
            ("SWIM_SFDPS_QUEUE", "a"),
            ("SWIM_TFMS_QUEUE", "b"),
            ("SWIM_TFMS_USER", "you"),
            ("SWIM_TFMS_FLOWS", "6"),
        ])
        .unwrap();
        assert_eq!(
            all.iter().map(|one| (one.name, one.vpn.as_str(), one.user.as_str(), one.flows)).collect::<Vec<_>>(),
            [("SFDPS", "FDPS", "me", 2), ("TFMS", "TFMS", "you", 6)]
        );
        assert!(all[0].url.starts_with("tcps://"));
        assert!(with(&[("SWIM_USER", "me"), ("SWIM_PASSWORD", "p"), ("SWIM_TFMS_QUEUE", "b"), ("SWIM_TFMS_FLOWS", "0")]).is_err());
    }
}
