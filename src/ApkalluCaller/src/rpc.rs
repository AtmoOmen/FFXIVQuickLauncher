//! JSON-RPC 2.0 client over a Windows named pipe.
//!
//! Wire format: NDJSON (one JSON message per line, terminated by `\n`).
//! On the .NET side, this matches `StreamJsonRpc` configured with
//! `NewLineDelimitedMessageHandler` + `SystemTextJsonFormatter`.
//!
//! Pipe address: `\\.\pipe\ApkalluCaller`
//! (passed to `interprocess` as the namespaced name `ApkalluCaller`).

use std::io::{BufRead, BufReader, Write};
use std::sync::atomic::{AtomicI64, Ordering};
use std::sync::mpsc;
use std::thread;
use std::time::Duration;

use interprocess::local_socket::{GenericNamespaced, Stream as IpcStream, prelude::*};
use jsonrpc_lite::{Id, JsonRpc};
use log::{info, warn};
use serde_json::{Value, json};
use winapi::um::handleapi::{CloseHandle, INVALID_HANDLE_VALUE};
use winapi::um::processthreadsapi::{
    GetCurrentProcess, GetCurrentProcessId, OpenProcess, TerminateProcess,
};
use winapi::um::tlhelp32::{
    CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW, TH32CS_SNAPPROCESS,
};
use winapi::um::winnt::HANDLE;
use winapi::um::winnt::PROCESS_TERMINATE;

const PIPE_NAME: &str = "ApkalluCaller";
const REQUEST_TIMEOUT: Duration = Duration::from_secs(5);

static REQ_ID: AtomicI64 = AtomicI64::new(1);

struct SnapshotHandle(HANDLE);

impl Drop for SnapshotHandle {
    fn drop(&mut self) {
        unsafe {
            CloseHandle(self.0);
        }
    }
}

/// Open a connection, send a JSON-RPC request and wait for its response.
fn do_request(method: &'static str, params: Value) -> Result<Value, String> {
    let name = PIPE_NAME
        .to_ns_name::<GenericNamespaced>()
        .map_err(|e| format!("invalid pipe name: {e}"))?;

    let mut stream = IpcStream::connect(name).map_err(|e| format!("connect failed: {e}"))?;

    let id = REQ_ID.fetch_add(1, Ordering::Relaxed);
    let req = JsonRpc::request_with_params(Id::Num(id), method, params);
    let mut payload = serde_json::to_vec(&req).map_err(|e| format!("serialize: {e}"))?;
    payload.push(b'\n');

    stream
        .write_all(&payload)
        .map_err(|e| format!("write: {e}"))?;
    stream.flush().ok();

    let mut reader = BufReader::new(stream);
    let mut line = String::new();
    reader
        .read_line(&mut line)
        .map_err(|e| format!("read: {e}"))?;
    if line.is_empty() {
        return Err("empty response (peer closed)".into());
    }

    let resp = JsonRpc::parse(line.trim_end()).map_err(|e| format!("parse: {e}"))?;
    if let Some(err) = resp.get_error() {
        return Err(format!("server error: {err:?}"));
    }
    Ok(resp.get_result().cloned().unwrap_or(Value::Null))
}

/// Run [`do_request`] on a worker thread so the caller cannot block indefinitely if the pipe stalls.
///
/// On timeout the handle is leaked (no join); the worker still exits after `do_request` completes
/// and silently drops sending on `tx` once the caller has timed out — same as spawning a detached task.
fn call_with_timeout(method: &'static str, params: Value) -> Result<Value, String> {
    let (tx, rx) = mpsc::channel();
    thread::spawn(move || {
        let _ = tx.send(do_request(method, params));
    });
    match rx.recv_timeout(REQUEST_TIMEOUT) {
        Ok(res) => res,
        Err(_) => Err(format!("timed out after {}s", REQUEST_TIMEOUT.as_secs())),
    }
}

/// Notify the .NET host that a third-party login attempt was captured.
///
/// On a successful round-trip we terminate the *parent* process first and
/// then this process (sdologin.exe). Killing the parent prevents whatever
/// launcher spawned sdologin from re-launching it or continuing its own
/// post-login flow; killing self stops the in-flight login from completing
/// any further work that would interfere with our own launcher.
///
/// Failures (RPC timeout, .NET not connected, etc.) are logged but never
/// propagated, and we do NOT terminate anything in that case — sdologin's
/// own login flow must remain unaffected so the user can retry manually.
pub fn send_login_captured(userid: &str, token: &str) {
    let params = json!({
        "userid": userid,
        "token": token,
    });
    match call_with_timeout("login.captured", params) {
        Ok(v) => {
            info!("[rpc] login.captured -> {v}");
            info!("[rpc] terminating parent then self");
            unsafe {
                kill_parent_then_self();
            }
        }
        Err(e) => warn!("[rpc] login.captured failed: {e}"),
    }
}

/// Walk the system process snapshot to find the parent PID of the current
/// process. Returns `None` if the snapshot can't be taken or our entry
/// isn't found (which shouldn't happen unless something is very wrong).
unsafe fn get_parent_pid() -> Option<u32> {
    let snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if snap == INVALID_HANDLE_VALUE {
        return None;
    }

    let _guard = SnapshotHandle(snap);

    let my_pid = GetCurrentProcessId();
    let mut entry: PROCESSENTRY32W = std::mem::zeroed();
    entry.dwSize = std::mem::size_of::<PROCESSENTRY32W>() as u32;

    if Process32FirstW(snap, &mut entry) == 0 {
        return None;
    }

    while entry.th32ProcessID != my_pid {
        if Process32NextW(snap, &mut entry) == 0 {
            return None;
        }
    }

    Some(entry.th32ParentProcessID)
}

/// Terminate the parent process (best-effort) and then this process.
/// This call never returns under normal circumstances.
unsafe fn kill_parent_then_self() {
    match get_parent_pid() {
        Some(ppid) if ppid != 0 => {
            info!("[rpc] parent PID = {}", ppid);
            let h = OpenProcess(PROCESS_TERMINATE, 0, ppid);
            if !h.is_null() {
                let ok = TerminateProcess(h, 0);
                info!("[rpc] TerminateProcess(parent={}) = {}", ppid, ok);
                CloseHandle(h);
            } else {
                warn!("[rpc] OpenProcess(parent={}) returned null", ppid);
            }
        }
        Some(_) => warn!("[rpc] parent PID is 0, skipping"),
        None => warn!("[rpc] could not resolve parent PID"),
    }

    log::logger().flush();
    TerminateProcess(GetCurrentProcess(), 0);
}
