//! Takes messages from the FAA's broker through Solace's C library, which is the only way in.
//!
//! The library is not ours to hand out, so it is not linked: it is opened when a feed is configured. These are the few
//! of its functions that we need, after its public reference.

use std::ffi::{CStr, CString, c_char, c_int, c_void};
use std::ptr::{null, null_mut};
use std::sync::mpsc::{Receiver, Sender, channel};
use std::sync::{Arc, OnceLock};
use std::time::Duration;

use libloading::Library;

use crate::http::{Service, now};

/// One subscription, as the SWIFT portal describes it.
#[derive(Clone, Debug)]
pub struct Subscription {
    pub name: &'static str,
    pub url: String,
    pub vpn: String,
    pub user: String,
    pub password: String,
    pub queue: String,
    /// How many times to ask for messages at once. Each waits for its own acknowledgments, so on a long way to the
    /// broker this decides how far behind we are, and nothing in this program does.
    pub flows: usize,
}

const OK: c_int = 0;
const CALLBACK_OK: c_int = 0;
const LOG_WARNING: c_int = 4;

const SESSION_DOWN: c_int = 1;
const SESSION_CONNECT_FAILED: c_int = 2;
const FLOW_DOWN: c_int = 1;
const FLOW_BIND_FAILED: c_int = 2;

type Handle = *mut c_void;
type Properties = *const *const c_char;

/// A function of ours and what it is called with. The library has these in groups of two or three.
#[repr(C)]
struct Callback {
    function: *const c_void,
    user: *mut c_void,
}

const NO_CALLBACK: Callback = Callback { function: null(), user: null_mut() };

/// For a session and for a flow alike: old-style messages, events, messages.
#[repr(C)]
struct Callbacks {
    deprecated: Callback,
    events: Callback,
    messages: Callback,
}

/// How a context would be told about sockets. All empty: it has a thread of its own.
#[repr(C)]
struct ContextCallbacks {
    register: *const c_void,
    unregister: *const c_void,
    user: *mut c_void,
}

/// The beginning of what comes with an event, for sessions and for flows alike.
#[repr(C)]
struct Event {
    kind: c_int,
    response: c_int,
    info: *const c_char,
}

#[repr(C)]
struct ErrorInfo {
    code: c_int,
    response: c_int,
    text: [c_char; 256],
}

macro_rules! functions {
    ($($field:ident = $name:literal: fn($($argument:ty),*) -> $result:ty;)*) => {
        struct Api {
            $($field: unsafe extern "C" fn($($argument),*) -> $result,)*
            _library: Library,
        }

        impl Api {
            fn open(path: &str) -> Result<Self, String> {
                let wrong = |error: libloading::Error| format!("Solace's library could not be opened at {path}: {error}");
                // SAFETY: this runs the library's own start-up code, which is what was asked for.
                let library = unsafe { Library::new(path) }.map_err(wrong)?;
                // SAFETY: the signatures are those of the reference.
                unsafe {
                    Ok(Self { $($field: *library.get($name).map_err(wrong)?,)* _library: library })
                }
            }
        }
    };
}

functions! {
    initialize = b"solClient_initialize\0": fn(c_int, Properties) -> c_int;
    last_error = b"solClient_getLastErrorInfo\0": fn() -> *const ErrorInfo;
    context_create = b"solClient_context_create\0": fn(Properties, *mut Handle, *const ContextCallbacks, usize) -> c_int;
    context_destroy = b"solClient_context_destroy\0": fn(*mut Handle) -> c_int;
    session_create = b"solClient_session_create\0": fn(Properties, Handle, *mut Handle, *const Callbacks, usize) -> c_int;
    session_connect = b"solClient_session_connect\0": fn(Handle) -> c_int;
    session_destroy = b"solClient_session_destroy\0": fn(*mut Handle) -> c_int;
    flow_create = b"solClient_session_createFlow\0": fn(Properties, Handle, *mut Handle, *const Callbacks, usize) -> c_int;
    flow_destroy = b"solClient_flow_destroy\0": fn(*mut Handle) -> c_int;
    flow_ack = b"solClient_flow_sendAck\0": fn(Handle, u64) -> c_int;
    message_id = b"solClient_msg_getMsgId\0": fn(Handle, *mut u64) -> c_int;
    message_binary = b"solClient_msg_getBinaryAttachmentPtr\0": fn(Handle, *mut *const u8, *mut u32) -> c_int;
    message_string = b"solClient_msg_getBinaryAttachmentString\0": fn(Handle, *mut *const c_char) -> c_int;
    message_xml = b"solClient_msg_getXmlPtr\0": fn(Handle, *mut *const u8, *mut u32) -> c_int;
}

static API: OnceLock<Api> = OnceLock::new();

/// Names and values, one after the other and then nothing, as the library wants them.
struct PropertyList {
    _texts: Vec<CString>,
    pointers: Vec<*const c_char>,
}

impl PropertyList {
    fn new(pairs: &[(&str, &str)]) -> Result<Self, String> {
        let texts = pairs.iter().flat_map(|(name, value)| [*name, *value]).map(CString::new).collect::<Result<Vec<_>, _>>();
        let texts = texts.map_err(|_| "A setting has a zero byte in it.".to_string())?;
        let pointers = texts.iter().map(|text| text.as_ptr()).chain([null()]).collect();
        Ok(Self { _texts: texts, pointers })
    }
}

/// What the callbacks of one connection share.
struct Line {
    name: &'static str,
    service: Arc<Service>,
    lost: Sender<String>,
}

/// Opens the library. Once, before anything else here.
pub fn load(path: &str) -> Result<(), String> {
    let api = Api::open(path)?;
    // SAFETY: no properties, which is allowed.
    if unsafe { (api.initialize)(LOG_WARNING, null()) } != OK {
        return Err(format!("Solace's library did not start: {}", reason(&api)));
    }
    _ = API.set(api);
    Ok(())
}

/// Keeps one subscription connected for as long as the program runs. Blocks.
pub fn listen(subscription: &Subscription, certificates: &str, service: &Arc<Service>) {
    let api = API.get().expect("load comes first");
    let mut wait = 1;
    loop {
        let (lost, news) = channel();
        let line = Box::new(Line { name: subscription.name, service: service.clone(), lost });
        let started = now();
        let why = match Connection::open(api, subscription, certificates, &line) {
            Ok(_connection) => {
                eprintln!("{}: connected, {} flows", subscription.name, subscription.flows);
                hear_the_end(&news)
            }
            Err(why) => why,
        };
        // A connection that held for a while was a good one.
        wait = if now() - started > 60_000 { 1 } else { (wait * 2).min(120) };
        eprintln!("{}: {why}. Again in {wait} s", subscription.name);
        std::thread::sleep(Duration::from_secs(wait));
    }
}

fn hear_the_end(news: &Receiver<String>) -> String {
    news.recv().unwrap_or_else(|_| "closed".into())
}

/// Everything that has to be taken down again, in this order.
struct Connection<'a> {
    api: &'a Api,
    flows: Vec<Handle>,
    session: Handle,
    context: Handle,
}

impl<'a> Connection<'a> {
    fn open(api: &'a Api, subscription: &Subscription, certificates: &str, line: &Line) -> Result<Self, String> {
        let user = std::ptr::from_ref(line).cast_mut().cast::<c_void>();
        let mut connection = Self { api, flows: vec![], session: null_mut(), context: null_mut() };
        let check = |code: c_int, what: &str| if code == OK { Ok(()) } else { Err(format!("{what}: {}", reason(api))) };

        let properties = PropertyList::new(&[("CONTEXT_CREATE_THREAD", "1")])?;
        let none = ContextCallbacks { register: null(), unregister: null(), user: null_mut() };
        // SAFETY: here and below, everything passed in outlives the call, and `line` outlives the connection, because
        // the connection is closed first. Destroying it waits for callbacks that are running.
        check(
            unsafe { (api.context_create)(properties.pointers.as_ptr(), &mut connection.context, &none, size_of::<ContextCallbacks>()) },
            "No context",
        )?;

        // The broker throws out the older of two with the same name.
        let name = format!("planetime-swim/{}/{:x}{:x}", subscription.name, now(), std::process::id());
        let properties = PropertyList::new(&[
            ("SESSION_HOST", &subscription.url),
            ("SESSION_VPN_NAME", &subscription.vpn),
            ("SESSION_USERNAME", &subscription.user),
            ("SESSION_PASSWORD", &subscription.password),
            // The FAA turns away who does not compress.
            ("SESSION_COMPRESSION_LEVEL", "1"),
            ("SESSION_SSL_TRUST_STORE_DIR", certificates),
            // Left alone, both would say on which computer this runs. Its login and host name go out in any case: in a
            // container they say nothing about anybody.
            ("SESSION_CLIENT_NAME", &name),
            ("SESSION_APPLICATION_DESCRIPTION", "planetime-swim"),
            ("SESSION_RECONNECT_RETRIES", "20"),
            ("SESSION_RECONNECT_RETRY_WAIT_MS", "3000"),
        ])?;
        let callbacks = Callbacks {
            deprecated: NO_CALLBACK,
            events: Callback { function: on_session_event as *const c_void, user },
            messages: Callback { function: on_stray_message as *const c_void, user },
        };
        check(
            unsafe {
                (api.session_create)(
                    properties.pointers.as_ptr(),
                    connection.context,
                    &mut connection.session,
                    &callbacks,
                    size_of::<Callbacks>(),
                )
            },
            "No session",
        )?;
        check(unsafe { (api.session_connect)(connection.session) }, "Could not connect")?;

        let properties = PropertyList::new(&[
            ("FLOW_BIND_ENTITY_ID", "2"),
            ("FLOW_BIND_NAME", &subscription.queue),
            ("FLOW_ACKMODE", "2"),
            ("FLOW_WINDOWSIZE", "255"),
        ])?;
        let callbacks = Callbacks {
            deprecated: NO_CALLBACK,
            events: Callback { function: on_flow_event as *const c_void, user },
            messages: Callback { function: on_message as *const c_void, user },
        };
        for _ in 0..subscription.flows {
            let mut flow = null_mut();
            let code = unsafe {
                (api.flow_create)(properties.pointers.as_ptr(), connection.session, &mut flow, &callbacks, size_of::<Callbacks>())
            };
            if code == OK {
                connection.flows.push(flow);
            } else if connection.flows.is_empty() {
                check(code, "Could not read from the queue")?;
            } else {
                // The queue allows fewer than we would like. What there is will do.
                eprintln!("{}: only {} flows: {}", subscription.name, connection.flows.len(), reason(api));
                break;
            }
        }
        Ok(connection)
    }
}

impl Drop for Connection<'_> {
    fn drop(&mut self) {
        // SAFETY: each was created here and is destroyed once.
        unsafe {
            for flow in &mut self.flows {
                (self.api.flow_destroy)(flow);
            }
            if !self.session.is_null() {
                (self.api.session_destroy)(&mut self.session);
            }
            if !self.context.is_null() {
                (self.api.context_destroy)(&mut self.context);
            }
        }
    }
}

fn reason(api: &Api) -> String {
    // SAFETY: the library keeps this for the calling thread, and the text ends in a zero.
    unsafe {
        let info = (api.last_error)();
        if info.is_null() {
            return "no reason given".into();
        }
        CStr::from_ptr((*info).text.as_ptr()).to_string_lossy().trim().to_string()
    }
}

/// The message as it arrived, wherever the sender put it.
///
/// # Safety
/// `message` is one that the library has just handed us. What comes back is good until the callback returns.
unsafe fn content<'a>(api: &Api, message: Handle) -> Option<&'a [u8]> {
    unsafe {
        let mut text = null();
        if (api.message_string)(message, &mut text) == OK && !text.is_null() {
            return Some(CStr::from_ptr(text).to_bytes());
        }
        for get in [api.message_binary, api.message_xml] {
            let (mut bytes, mut size) = (null(), 0);
            if get(message, &mut bytes, &mut size) == OK && !bytes.is_null() && size > 0 {
                return Some(std::slice::from_raw_parts(bytes, size as usize));
            }
        }
        None
    }
}

unsafe extern "C" fn on_message(flow: Handle, message: Handle, user: *mut c_void) -> c_int {
    // SAFETY: `user` is the line that was given with this function.
    let (Some(api), line) = (API.get(), unsafe { &*user.cast::<Line>() }) else { return CALLBACK_OK };
    // SAFETY: the message is ours until this returns.
    unsafe {
        if let Some(content) = content(api, message) {
            line.service.hear(content, now());
        }
        // Also when there was nothing in it: it would only come again.
        let mut id = 0;
        if (api.message_id)(message, &mut id) == OK {
            (api.flow_ack)(flow, id);
        }
    }
    CALLBACK_OK
}

unsafe extern "C" fn on_stray_message(_: Handle, _: Handle, _: *mut c_void) -> c_int {
    CALLBACK_OK
}

unsafe extern "C" fn on_session_event(_: Handle, event: *const Event, user: *mut c_void) {
    unsafe { on_event(event, user, [SESSION_DOWN, SESSION_CONNECT_FAILED]) }
}

unsafe extern "C" fn on_flow_event(_: Handle, event: *const Event, user: *mut c_void) {
    unsafe { on_event(event, user, [FLOW_DOWN, FLOW_BIND_FAILED]) }
}

unsafe fn on_event(event: *const Event, user: *mut c_void, ends: [c_int; 2]) {
    // SAFETY: both were handed to us for this call, and `user` is the line that was given with this function.
    let (event, line) = unsafe { (&*event, &*user.cast::<Line>()) };
    if ends.contains(&event.kind) {
        let info = if event.info.is_null() { "".into() } else { unsafe { CStr::from_ptr(event.info) }.to_string_lossy() };
        // Nobody listens any more once the connection is being closed, and that is fine.
        _ = line.lost.send(format!("lost the connection ({} {info})", event.response));
        _ = line.name;
    }
}
