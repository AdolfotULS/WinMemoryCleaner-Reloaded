//! Windows 11 puts every new notification-area icon in the hidden overflow (^). The app's icon was RamSweep.exe; the tray is
//! a new exe, so after an update its icon would vanish from view and RamSweep would look closed. The first time Windows
//! lists the tray's icon, it is shown; once the user hides or shows it (IsPromoted set), that choice is kept.

use crate::wide;
use std::ptr;
use windows_sys::Win32::{
    Foundation::ERROR_SUCCESS,
    System::Registry::{
        HKEY, HKEY_CURRENT_USER, KEY_READ, KEY_SET_VALUE, REG_DWORD, RRF_RT_REG_DWORD,
        RRF_RT_REG_SZ, RegCloseKey, RegEnumKeyExW, RegGetValueW, RegOpenKeyExW, RegSetValueExW,
    },
};

const KEY: &str = r"Control Panel\NotifyIconSettings";

/// Shows the tray's icon if Windows lists it and nobody chose yet. True once there is nothing left to do (shown, or the
/// user's choice is there); false while Windows has not listed the icon yet, so the caller tries again later.
pub fn show_icon_once(exe: &str) -> bool {
    let key_name = wide(KEY);
    let mut root: HKEY = ptr::null_mut();
    // SAFETY: the key name outlives the call; the key is closed below.
    if unsafe { RegOpenKeyExW(HKEY_CURRENT_USER, key_name.as_ptr(), 0, KEY_READ, &mut root) }
        != ERROR_SUCCESS
    {
        return false;
    }
    let mut done = false;
    let mut name = [0u16; 256];
    for index in 0.. {
        let mut length = name.len() as u32;
        // SAFETY: writes at most `length` characters of the subkey name.
        let result = unsafe {
            RegEnumKeyExW(
                root,
                index,
                name.as_mut_ptr(),
                &mut length,
                ptr::null(),
                ptr::null_mut(),
                ptr::null_mut(),
                ptr::null_mut(),
            )
        };
        if result != ERROR_SUCCESS {
            break;
        }
        let subkey: Vec<u16> = name[..length as usize]
            .iter()
            .copied()
            .chain(Some(0))
            .collect();
        if !read_text(root, &subkey, "ExecutablePath").is_some_and(|path| is_same_exe(&path, exe)) {
            continue;
        }
        // Found: the user's choice stays; without one the icon is shown
        done = true;
        if read_dword(root, &subkey, "IsPromoted").is_none() {
            set_promoted(root, &subkey);
        }
        break;
    }
    // SAFETY: opened above.
    unsafe { RegCloseKey(root) };
    done
}

/// Whether Windows' path is this exe: Windows writes the Program Files part as a known folder GUID
/// ("{6D809377-...}\RamSweep\ramsweep-tray.exe"), so then only what follows it is compared.
fn is_same_exe(listed: &str, exe: &str) -> bool {
    let (listed, exe) = (listed.to_lowercase(), exe.to_lowercase());
    match listed
        .strip_prefix('{')
        .and_then(|rest| rest.split_once('}'))
    {
        Some((_, tail)) => !tail.is_empty() && exe.ends_with(tail),
        None => listed == exe,
    }
}

fn read_text(root: HKEY, subkey: &[u16], value: &str) -> Option<String> {
    let value = wide(value);
    let mut buffer = [0u16; 1024];
    let mut size = (buffer.len() * 2) as u32;
    // SAFETY: writes at most `size` bytes into the buffer.
    let result = unsafe {
        RegGetValueW(
            root,
            subkey.as_ptr(),
            value.as_ptr(),
            RRF_RT_REG_SZ,
            ptr::null_mut(),
            buffer.as_mut_ptr().cast(),
            &mut size,
        )
    };
    (result == ERROR_SUCCESS).then(|| {
        let length = (size as usize / 2).saturating_sub(1).min(buffer.len());
        String::from_utf16_lossy(&buffer[..length])
    })
}

fn read_dword(root: HKEY, subkey: &[u16], value: &str) -> Option<u32> {
    let value = wide(value);
    let mut data = 0u32;
    let mut size = 4u32;
    // SAFETY: writes a DWORD.
    let result = unsafe {
        RegGetValueW(
            root,
            subkey.as_ptr(),
            value.as_ptr(),
            RRF_RT_REG_DWORD,
            ptr::null_mut(),
            (&raw mut data).cast(),
            &mut size,
        )
    };
    (result == ERROR_SUCCESS).then_some(data)
}

fn set_promoted(root: HKEY, subkey: &[u16]) {
    let mut key: HKEY = ptr::null_mut();
    // SAFETY: the subkey name outlives the call; the key is closed below; the value is a local DWORD.
    unsafe {
        if RegOpenKeyExW(root, subkey.as_ptr(), 0, KEY_SET_VALUE, &mut key) != ERROR_SUCCESS {
            return;
        }
        let one = 1u32;
        RegSetValueExW(
            key,
            wide("IsPromoted").as_ptr(),
            0,
            REG_DWORD,
            (&raw const one).cast(),
            4,
        );
        RegCloseKey(key);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn matches_the_exe_with_or_without_a_known_folder() {
        let exe = r"C:\Program Files\RamSweep\ramsweep-tray.exe";
        assert!(is_same_exe(
            r"{6D809377-6AF0-444B-8957-A3773F02200E}\RamSweep\ramsweep-tray.exe",
            exe
        ));
        assert!(is_same_exe(
            r"C:\PROGRAM FILES\RamSweep\ramsweep-tray.exe",
            exe
        ));
        assert!(!is_same_exe(
            r"{6D809377-6AF0-444B-8957-A3773F02200E}\Other\ramsweep-tray.exe",
            exe
        ));
        assert!(!is_same_exe(
            r"{6D809377-6AF0-444B-8957-A3773F02200E}\RamSweep\RamSweep.exe",
            exe
        ));
        assert!(!is_same_exe(r"{6D809377-6AF0-444B-8957-A3773F02200E}", exe));
        assert!(!is_same_exe(r"C:\Downloads\ramsweep-tray.exe", exe));
    }
}
