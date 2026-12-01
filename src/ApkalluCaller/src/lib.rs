#![allow(named_asm_labels)]
#![allow(non_snake_case)]
#![allow(static_mut_refs)]
#![allow(unsafe_op_in_unsafe_fn)]

mod export_indices;
mod intercepted_exports;
mod login_hook;
mod orig_exports;
mod proxied_exports;
mod rpc;

#[allow(unused_imports)]
pub use intercepted_exports::*;
pub use proxied_exports::*;

#[cfg(target_arch = "x86")]
use std::arch::x86::_mm_pause;
#[cfg(target_arch = "x86_64")]
use std::arch::x86_64::_mm_pause;
use std::ffi::OsString;
use std::fs::File;
use std::os::windows::prelude::{AsRawHandle, OsStrExt, OsStringExt};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicPtr, Ordering};

use export_indices::TOTAL_EXPORTS;
use log::{LevelFilter, info};
use orig_exports::load_dll_funcs;
use simplelog::{
    ColorChoice, CombinedLogger, Config, SharedLogger, TermLogger, TerminalMode, WriteLogger,
};

use winapi::ctypes::c_void;
use winapi::shared::minwindef::{FARPROC, HMODULE};
use winapi::shared::ntdef::LPCSTR;
use winapi::um::consoleapi::AllocConsole;
use winapi::um::errhandlingapi::GetLastError;
use winapi::um::libloaderapi::{
    DisableThreadLibraryCalls, FreeLibrary, GetModuleFileNameW, LoadLibraryW,
};
use winapi::um::processenv::SetStdHandle;
use winapi::um::processthreadsapi::{CreateThread, GetCurrentProcess, TerminateProcess};
use winapi::um::sysinfoapi::GetSystemDirectoryW;
use winapi::um::winbase::{STD_ERROR_HANDLE, STD_OUTPUT_HANDLE};
use winapi::um::winnt::{DLL_PROCESS_ATTACH, DLL_PROCESS_DETACH};
use winapi::um::winuser::{MB_OK, MessageBoxA};

static THIS_HANDLE: AtomicPtr<c_void> = AtomicPtr::new(std::ptr::null_mut());
static ORIG_DLL_HANDLE: AtomicPtr<c_void> = AtomicPtr::new(std::ptr::null_mut());

pub(crate) fn orig_dll_handle() -> Option<HMODULE> {
    let p = ORIG_DLL_HANDLE.load(Ordering::Acquire);
    (!p.is_null()).then_some(p as HMODULE)
}

// Original funcs
#[unsafe(no_mangle)]
static mut ORIGINAL_FUNCS: [FARPROC; TOTAL_EXPORTS] = [std::ptr::null_mut(); TOTAL_EXPORTS];
#[unsafe(no_mangle)]
static mut ORIG_FUNCS_PTR: *const FARPROC = std::ptr::null_mut();

static PROXYGEN_READY: AtomicBool = AtomicBool::new(false);

// Max path length is 32767
//https://learn.microsoft.com/en-us/windows/win32/fileio/maximum-file-path-limitation?tabs=registry
const STRING_BUFF_SIZE: usize = 32767;

#[unsafe(no_mangle)]
pub unsafe extern "system" fn DllMain(module: HMODULE, reason: u32, reserved: *const c_void) -> i32 {
    DisableThreadLibraryCalls(module);
    THIS_HANDLE.store(module as *mut c_void, Ordering::Release);

    if reason == DLL_PROCESS_ATTACH {
        CreateThread(
            std::ptr::null_mut(),
            0,
            Some(init),
            std::ptr::null_mut(),
            0,
            std::ptr::null_mut(),
        );
    } else if reason == DLL_PROCESS_DETACH {
        // `lpReserved` is non-null when the process is terminating; unloading
        // dependencies at that point is undefined behaviour, so only unload on
        // explicit `FreeLibrary` calls.
        let orig = ORIG_DLL_HANDLE.load(Ordering::Acquire);
        if reserved.is_null()
            && !orig.is_null()
        {
            info!("Freeing original DLL");
            FreeLibrary(orig as HMODULE);
        }
    }

    1
}

unsafe fn module_file_name(h_module: HMODULE) -> Option<OsString> {
    let mut buffer: Vec<u16> = vec![0; STRING_BUFF_SIZE];
    let size = GetModuleFileNameW(h_module, buffer.as_mut_ptr(), buffer.len() as u32);
    if size == 0 {
        return None;
    }
    buffer.truncate(size as usize);
    Some(OsString::from_wide(&buffer))
}

unsafe fn get_dll_path() -> Option<PathBuf> {
    let this_mod = THIS_HANDLE.load(Ordering::Acquire);
    if this_mod.is_null() {
        return None;
    }
    let dll_path = PathBuf::from(module_file_name(this_mod as HMODULE)?);

    let mut suffixed = dll_path.clone().into_os_string();
    suffixed.push("_");
    let suffixed = PathBuf::from(suffixed);
    if suffixed.exists() {
        return Some(suffixed);
    }

    let mut sys_dir_buffer: Vec<u16> = vec![0; STRING_BUFF_SIZE];
    let sys_dir_len = GetSystemDirectoryW(sys_dir_buffer.as_mut_ptr(), sys_dir_buffer.len() as u32);

    if sys_dir_len > 0 {
        sys_dir_buffer.truncate(sys_dir_len as usize);
        let sys_dir = OsString::from_wide(&sys_dir_buffer);

        if let Some(filename) = dll_path.file_name() {
            let system32_dll_path = PathBuf::from(sys_dir).join(filename);
            if system32_dll_path.exists() {
                return Some(system32_dll_path);
            }
        }
    }

    Some(dll_path)
}

unsafe fn die() -> ! {
    show_message("ApkalluCaller", "About to exit...");
    info!("Exiting...");
    TerminateProcess(GetCurrentProcess(), 0);
    std::process::abort();
}

fn show_message(title: &str, message: &str) {
    let title = format!("{}\0", title);
    let message = format!("{}\0", message);
    unsafe {
        MessageBoxA(
            std::ptr::null_mut(),
            message.as_bytes().as_ptr() as LPCSTR,
            title.as_bytes().as_ptr() as LPCSTR,
            MB_OK,
        );
    }
}

#[warn(dead_code)]
fn init_console() {
    unsafe {
        AllocConsole();
        let stdout = std::io::stdout();
        let out_handle = stdout.as_raw_handle() as *mut c_void;
        SetStdHandle(STD_OUTPUT_HANDLE, out_handle);
        let stderr = std::io::stderr();
        let err_handle = stderr.as_raw_handle() as *mut c_void;
        SetStdHandle(STD_ERROR_HANDLE, err_handle);
    }
}

fn fail_orig_dll_load(msg_prefix: &'static str) -> ! {
    let err = unsafe { GetLastError() };
    show_message("ApkalluCaller", &format!("{}. Error: {}", msg_prefix, err));
    unsafe { die() }
}

/// Called when the thread is spawned
unsafe extern "system" fn init(_: *mut c_void) -> u32 {
    ORIG_FUNCS_PTR = ORIGINAL_FUNCS.as_ptr();

    let exe_path = unsafe { module_file_name(std::ptr::null_mut()) };
    let is_sdologin = exe_path
        .as_ref()
        .and_then(|p| Path::new(p).file_name()?.to_str())
        .is_some_and(|n| n.eq_ignore_ascii_case("sdologin.exe"));

    if is_sdologin {
        let mut loggers: Vec<Box<dyn SharedLogger>> = Vec::new();
        #[cfg(debug_assertions)]
        {
            init_console();
            loggers.push(TermLogger::new(
                LevelFilter::Info,
                Config::default(),
                TerminalMode::Mixed,
                ColorChoice::Auto,
            ));
        }
        // The hosting process usually lives in a read-only install directory,
        // so a failing log file must never abort initialisation.
        if let Ok(file) = File::create(std::env::temp_dir().join("ApkalluCaller.log")) {
            loggers.push(WriteLogger::new(
                LevelFilter::Info,
                Config::default(),
                file,
            ));
        }
        let _ = CombinedLogger::init(loggers);
        if let Some(ref p) = exe_path
            && let Some(name) = Path::new(p).file_name().and_then(|n| n.to_str())
        {
            info!("Current Process Name: {}", name);
        }
    }

    let dll_path = if let Some(p) = unsafe { get_dll_path() } {
        p
    } else {
        show_message("ApkalluCaller", "Failed to get DLL path");
        return 1;
    };

    info!("Loading original DLL from: {}", dll_path.display());

    let wide_path: Vec<u16> = dll_path
        .as_os_str()
        .encode_wide()
        .chain(std::iter::once(0))
        .collect();

    let orig_handle = unsafe { LoadLibraryW(wide_path.as_ptr()) };
    ORIG_DLL_HANDLE.store(orig_handle as *mut c_void, Ordering::Release);

    if orig_handle.is_null() {
        fail_orig_dll_load("Failed to load original DLL");
    }

    load_dll_funcs();
    PROXYGEN_READY.store(true, Ordering::Release);

    if is_sdologin {
        login_hook::install_hooks();
    }
    0
}

/// Call before invoking proxied DLL exports; blocks until proxygen finishes initialization.
#[unsafe(no_mangle)]
pub extern "C" fn wait_dll_proxy_init() {
    // NOTE TO SELF: DO NO PRINT STUFF IN HERE

    // `PROXYGEN_READY` flips once with Release semantics; loaders spin with Acquire.
    if is_x86_feature_detected!("sse2") {
        while !PROXYGEN_READY.load(Ordering::Acquire) {
            unsafe { _mm_pause() };
        }
    } else {
        while !PROXYGEN_READY.load(Ordering::Acquire) {
            std::thread::sleep(std::time::Duration::from_millis(100));
        }
    }
}
