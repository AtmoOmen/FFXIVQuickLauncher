// Just proxied functions in this file
use proxygen_macros::forward;

#[forward]
#[unsafe(export_name = "GetFileVersionInfoA")]
pub extern "C" fn GetFileVersionInfoA() {}

#[forward]
#[unsafe(export_name = "GetFileVersionInfoByHandle")]
pub extern "C" fn GetFileVersionInfoByHandle() {}

#[forward]
#[unsafe(export_name = "GetFileVersionInfoExA")]
pub extern "C" fn GetFileVersionInfoExA() {}

#[forward]
#[unsafe(export_name = "GetFileVersionInfoExW")]
pub extern "C" fn GetFileVersionInfoExW() {}

#[forward]
#[unsafe(export_name = "GetFileVersionInfoSizeA")]
pub extern "C" fn GetFileVersionInfoSizeA() {}

#[forward]
#[unsafe(export_name = "GetFileVersionInfoSizeExA")]
pub extern "C" fn GetFileVersionInfoSizeExA() {}

#[forward]
#[unsafe(export_name = "GetFileVersionInfoSizeExW")]
pub extern "C" fn GetFileVersionInfoSizeExW() {}

#[forward]
#[unsafe(export_name = "GetFileVersionInfoSizeW")]
pub extern "C" fn GetFileVersionInfoSizeW() {}

#[forward]
#[unsafe(export_name = "GetFileVersionInfoW")]
pub extern "C" fn GetFileVersionInfoW() {}

#[forward]
#[unsafe(export_name = "VerFindFileA")]
pub extern "C" fn VerFindFileA() {}

#[forward]
#[unsafe(export_name = "VerFindFileW")]
pub extern "C" fn VerFindFileW() {}

#[forward]
#[unsafe(export_name = "VerInstallFileA")]
pub extern "C" fn VerInstallFileA() {}

#[forward]
#[unsafe(export_name = "VerInstallFileW")]
pub extern "C" fn VerInstallFileW() {}

#[forward]
#[unsafe(export_name = "VerLanguageNameA")]
pub extern "C" fn VerLanguageNameA() {}

#[forward]
#[unsafe(export_name = "VerLanguageNameW")]
pub extern "C" fn VerLanguageNameW() {}

#[forward]
#[unsafe(export_name = "VerQueryValueA")]
pub extern "C" fn VerQueryValueA() {}

#[forward]
#[unsafe(export_name = "VerQueryValueW")]
pub extern "C" fn VerQueryValueW() {}
