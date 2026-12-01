use std::ffi::{CStr, c_void};
use std::sync::OnceLock;
use std::sync::atomic::{AtomicBool, Ordering};

use log::info;
use minhook::MinHook;

use winapi::shared::minwindef::HMODULE;
use winapi::um::libloaderapi::{GetModuleHandleA, GetModuleHandleW, GetProcAddress};
use winapi::um::processthreadsapi::GetCurrentProcess;
use winapi::um::psapi::{GetModuleInformation, MODULEINFO};

// `void *__fastcall LoginBuilder(void *this, void *edx, char *userid, char *token, char a4)`
// in SdoBaseClient.dll. x86 __fastcall passes the first two args in ECX/EDX.
type LoginBuilderFn =
    unsafe extern "fastcall" fn(*mut c_void, *mut c_void, *const i8, *const i8, i8) -> *mut c_void;

static ORIGINAL_LOGIN_BUILDER: OnceLock<LoginBuilderFn> = OnceLock::new();

const SDO_BASE_CLIENT_MODULE: &str = "SdoBaseClient.dll";

// 20-byte signature for the start of LoginBuilder. Bytes 6..9 are an
// absolute SEH-handler address (`push offset SEH_xxx`) that the loader
// rewrites at load time when the DLL doesn't get its preferred image base,
// so they MUST be wildcarded. The remainder of the prologue
// (`mov eax, fs:0; push eax; sub esp, 0x134...`) contains no relocatable
// fields so it can be matched literally.
//
// patternscan uses a single `?` per byte for wildcards (NOT `??`).
const LOGIN_BUILDER_PATTERN: &str = "55 8B EC 6A FF 68 ? ? ? ? 64 A1 00 00 00 00 50 81 EC 34";

/// Atomic install gate — first caller wins, everyone else is a no-op.
/// Needed because `install_hooks` may race with the Ldr load callback if
/// SdoBaseClient.dll happens to be loaded just as we register.
static LOGIN_BUILDER_INSTALLED: AtomicBool = AtomicBool::new(false);

unsafe extern "fastcall" fn login_builder_detour(
    pthis: *mut c_void,
    edx: *mut c_void,
    userid: *const i8,
    token: *const i8,
    a4: i8,
) -> *mut c_void {
    let userid_str = if !userid.is_null() {
        CStr::from_ptr(userid).to_str().ok()
    } else {
        None
    };
    let token_str = if !token.is_null() {
        CStr::from_ptr(token).to_str().ok()
    } else {
        None
    };

    if let Some(s) = userid_str {
        info!("thirdpartylogin:");
        info!("  userid:{}", "************");
    }
    if let Some(s) = token_str {
        info!("  token:{}", "************");
    }

    if let (Some(u), Some(t)) = (userid_str, token_str) {
        crate::rpc::send_login_captured(u, t);
    }

    if let Some(orig) = ORIGINAL_LOGIN_BUILDER.get() {
        orig(pthis, edx, userid, token, a4)
    } else {
        std::ptr::null_mut()
    }
}

fn to_wstring(s: &str) -> Vec<u16> {
    use std::os::windows::ffi::OsStrExt;
    std::ffi::OsStr::new(s)
        .encode_wide()
        .chain(std::iter::once(0))
        .collect()
}

/// Pattern-scan the live image of `module` for `pattern` and return the
/// address of the first match.
///
/// The pattern is expected to wildcard any byte that the loader may have
/// rewritten via base relocations (typically the imm32 of `push <addr>`,
/// `mov reg,[addr]`, etc.). `call`/`jmp rel32` use IP-relative offsets and
/// do NOT need wildcarding.
unsafe fn scan_pattern(module: HMODULE, pattern: &str) -> Option<*mut c_void> {
    let mut module_info: MODULEINFO = std::mem::zeroed();
    if GetModuleInformation(
        GetCurrentProcess(),
        module,
        &mut module_info,
        std::mem::size_of::<MODULEINFO>() as u32,
    ) == 0
    {
        info!("[Pattern] GetModuleInformation failed");
        return None;
    }

    let base = module_info.lpBaseOfDll as *const u8;
    let size = module_info.SizeOfImage as usize;
    let data = std::slice::from_raw_parts(base, size);

    match patternscan::scan_first_match(std::io::Cursor::new(data), pattern) {
        Ok(Some(offset)) => Some(base.add(offset) as *mut c_void),
        Ok(None) => None,
        Err(e) => {
            // Log parse errors loudly — they look identical to "no match"
            // otherwise, which is a footgun (e.g. using `??` instead of `?`
            // for wildcards is silently treated as a parse failure).
            info!("[Pattern] patternscan error: {:?}", e);
            None
        }
    }
}

unsafe fn install_login_builder_hook(h_mod: HMODULE) {
    info!("SdoBaseClient: {:p}", h_mod);

    let Some(target) = scan_pattern(h_mod, LOGIN_BUILDER_PATTERN) else {
        info!("LoginBuilder pattern not found");
        return;
    };
    info!("LoginBuilder: {:p}", target);

    let orig_void = match MinHook::create_hook(target, login_builder_detour as *mut c_void) {
        Ok(o) => o,
        Err(e) => {
            info!("[Hook] LoginBuilder - MH_CreateHook failed: {:?}", e);
            return;
        }
    };

    let orig_fn: LoginBuilderFn = std::mem::transmute(orig_void);
    let _ = ORIGINAL_LOGIN_BUILDER.set(orig_fn);

    if let Err(e) = MinHook::enable_all_hooks() {
        info!("[Hook] LoginBuilder - MH_EnableHook failed: {:?}", e);
    } else {
        info!("[Hook] LoginBuilder Hooked");
    }
}

/// Atomic install gate for the LoginBuilder hook.
unsafe fn try_install_login_builder(h_mod: HMODULE) {
    if h_mod.is_null() {
        return;
    }
    if LOGIN_BUILDER_INSTALLED
        .compare_exchange(false, true, Ordering::SeqCst, Ordering::SeqCst)
        .is_err()
    {
        return;
    }
    install_login_builder_hook(h_mod);
}

// ===== ntdll!LdrRegisterDllNotification FFI =====
//
// Half-documented but stable since Windows 7. Lets us be notified the moment
// the loader finishes mapping a DLL (and running its DllMain) — synchronously,
// before LoadLibrary returns to the caller. This guarantees we install our
// hook before the caller can resolve and invoke LoginBuilder.

#[repr(C)]
struct UnicodeString {
    length: u16,
    maximum_length: u16,
    buffer: *const u16,
}

#[repr(C)]
struct LdrDllNotificationData {
    flags: u32,
    full_dll_name: *const UnicodeString,
    base_dll_name: *const UnicodeString,
    dll_base: *mut c_void,
    size_of_image: u32,
}

const LDR_DLL_NOTIFICATION_REASON_LOADED: u32 = 1;

type LdrDllNotificationFn = unsafe extern "system" fn(
    notification_reason: u32,
    notification_data: *const LdrDllNotificationData,
    context: *mut c_void,
);

type LdrRegisterDllNotificationFn = unsafe extern "system" fn(
    flags: u32,
    notification_function: LdrDllNotificationFn,
    context: *mut c_void,
    cookie: *mut *mut c_void,
) -> i32;

unsafe extern "system" fn dll_load_callback(
    reason: u32,
    data: *const LdrDllNotificationData,
    _context: *mut c_void,
) {
    if reason != LDR_DLL_NOTIFICATION_REASON_LOADED || data.is_null() {
        return;
    }
    let data = &*data;
    if data.base_dll_name.is_null() {
        return;
    }
    let name_ref = &*data.base_dll_name;
    if name_ref.buffer.is_null() || name_ref.length == 0 {
        return;
    }
    // UNICODE_STRING.Length is in bytes and excludes the trailing NUL.
    let chars = name_ref.length as usize / 2;
    let slice = std::slice::from_raw_parts(name_ref.buffer, chars);
    let name = String::from_utf16_lossy(slice);
    if name.eq_ignore_ascii_case(SDO_BASE_CLIENT_MODULE) {
        try_install_login_builder(data.dll_base as HMODULE);
    }
}

pub unsafe fn install_hooks() {
    info!("[Succ]Injected");

    let ntdll = GetModuleHandleA(c"ntdll.dll".as_ptr() as _);
    if ntdll.is_null() {
        info!("[Hook] ntdll handle is null, abort");
        return;
    }
    let proc = GetProcAddress(ntdll, c"LdrRegisterDllNotification".as_ptr() as _);
    if proc.is_null() {
        info!("[Hook] LdrRegisterDllNotification not exported, abort");
        return;
    }
    let register: LdrRegisterDllNotificationFn = std::mem::transmute(proc);

    let mut cookie: *mut c_void = std::ptr::null_mut();
    let status = register(0, dll_load_callback, std::ptr::null_mut(), &mut cookie);
    if status != 0 {
        info!(
            "[Hook] LdrRegisterDllNotification failed: NTSTATUS=0x{:08x}",
            status
        );
        return;
    }
    info!("[Hook] LdrRegisterDllNotification registered");

    // Cover the race where the target DLL was already loaded *before* we
    // registered the callback (so the callback won't fire for it).
    let wide_name = to_wstring(SDO_BASE_CLIENT_MODULE);
    let h_mod = GetModuleHandleW(wide_name.as_ptr());
    if !h_mod.is_null() {
        try_install_login_builder(h_mod);
    }
}
