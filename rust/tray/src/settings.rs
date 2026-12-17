//! The app settings the tray needs, read from where the app saves them (HKLM\SOFTWARE\RamSweep, Settings.Load).

use crate::wide;
use std::{mem, ptr};
use windows_sys::Win32::{
    Foundation::FILETIME,
    System::{
        Registry::{
            HKEY, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, RRF_RT_REG_DWORD, RRF_RT_REG_QWORD,
            RRF_RT_REG_SZ, RegGetValueW,
        },
        SystemInformation::GetSystemTimeAsFileTime,
    },
};

const KEY: &str = r"SOFTWARE\RamSweep";

/// .NET ticks (100 ns since 0001-01-01) at the FILETIME epoch (1601-01-01).
pub const FILETIME_EPOCH_TICKS: i64 = 504_911_232_000_000_000;

pub struct Settings {
    pub language: String,
    pub optimize_on_middle_click: bool,
    pub show_memory_usage: bool,
    pub show_virtual_memory: bool,
    pub transparent_background: bool,
    pub warning_level: u32,
    pub danger_level: u32,
    pub background_color: u32,
    pub text_color: u32,
    pub warning_color: u32,
    pub danger_color: u32,
    pub optimizing_color: u32,
}

impl Settings {
    /// Reads the settings; a missing or unreadable value keeps the app default (Settings.Reset).
    pub fn load() -> Self {
        let flag = |name: &str, default: bool| {
            dword(HKEY_LOCAL_MACHINE, KEY, name).map_or(default, |value| value != 0)
        };
        // Convert.ToByte rejects values over 255, and the app then keeps the default
        let level = |name: &str, default: u32| {
            dword(HKEY_LOCAL_MACHINE, KEY, name)
                .filter(|&value| value <= 255)
                .unwrap_or(default)
        };
        let color = |name: &str, default: u32| {
            string(HKEY_LOCAL_MACHINE, KEY, name)
                .and_then(|value| parse_color(&value))
                .unwrap_or(default)
        };

        Self {
            language: string(HKEY_LOCAL_MACHINE, KEY, "Language").unwrap_or_else(|| "en".into()),
            optimize_on_middle_click: flag("TrayIconOptimizeOnMiddleMouseClick", false),
            show_memory_usage: flag("TrayIconShowMemoryUsage", false),
            show_virtual_memory: flag("ShowVirtualMemory", false),
            transparent_background: flag("TrayIconUseTransparentBackground", false),
            warning_level: level("TrayIconWarningLevel", 80),
            danger_level: level("TrayIconDangerLevel", 90),
            background_color: color("TrayIconBackgroundColor", 0xFF00_6400), // DarkGreen
            text_color: color("TrayIconTextColor", 0xFFFF_FFFF),             // White
            warning_color: color("TrayIconWarningColor", 0xFFB8_860B),       // DarkGoldenrod
            danger_color: color("TrayIconDangerColor", 0xFF8B_0000),         // DarkRed
            optimizing_color: color("TrayIconOptimizingColor", 0xFF69_6969), // DimGray
        }
    }
}

/// The end of the pause of the automatic optimization (UTC .NET ticks), while it lasts (AutoOptimizationPause).
pub fn paused_until() -> Option<i64> {
    let until = qword(HKEY_LOCAL_MACHINE, KEY, "AutoOptimizationPausedUntil")? as i64;
    (until > now_ticks()).then_some(until)
}

/// Whether the taskbar uses the light theme (a missing value means dark, as in ThemeManager).
pub fn taskbar_is_light() -> bool {
    dword(
        HKEY_CURRENT_USER,
        r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
        "SystemUsesLightTheme",
    )
    .is_some_and(|value| value != 0)
}

fn now_ticks() -> i64 {
    // SAFETY: GetSystemTimeAsFileTime only writes the struct.
    let time = unsafe {
        let mut time: FILETIME = mem::zeroed();
        GetSystemTimeAsFileTime(&mut time);
        time
    };
    (((time.dwHighDateTime as u64) << 32 | time.dwLowDateTime as u64) as i64) + FILETIME_EPOCH_TICKS
}

/// "#AARRGGBB", "#RRGGBB" or "#RGB" as ARGB, as the app saves its colors (Brush.GetHex). Anything else is rejected.
pub fn parse_color(text: &str) -> Option<u32> {
    let hex = text.trim().strip_prefix('#')?;
    if !hex.chars().all(|c| c.is_ascii_hexdigit()) {
        return None;
    }
    let value = u32::from_str_radix(hex, 16).ok()?;
    match hex.len() {
        8 => Some(value),
        6 => Some(0xFF00_0000 | value),
        3 => {
            let expand = |shift: u32| ((value >> shift) & 0xF) * 0x11;
            Some(0xFF00_0000 | expand(8) << 16 | expand(4) << 8 | expand(0))
        }
        _ => None,
    }
}

fn dword(root: HKEY, key: &str, name: &str) -> Option<u32> {
    let mut value = 0u32;
    let mut size = mem::size_of::<u32>() as u32;
    // SAFETY: the buffer is a u32 and size says so; the strings are zero-terminated.
    let status = unsafe {
        RegGetValueW(
            root,
            wide(key).as_ptr(),
            wide(name).as_ptr(),
            RRF_RT_REG_DWORD,
            ptr::null_mut(),
            (&raw mut value).cast(),
            &mut size,
        )
    };
    (status == 0).then_some(value)
}

fn qword(root: HKEY, key: &str, name: &str) -> Option<u64> {
    let mut value = 0u64;
    let mut size = mem::size_of::<u64>() as u32;
    // SAFETY: the buffer is a u64 and size says so; the strings are zero-terminated.
    let status = unsafe {
        RegGetValueW(
            root,
            wide(key).as_ptr(),
            wide(name).as_ptr(),
            RRF_RT_REG_QWORD,
            ptr::null_mut(),
            (&raw mut value).cast(),
            &mut size,
        )
    };
    (status == 0).then_some(value)
}

fn string(root: HKEY, key: &str, name: &str) -> Option<String> {
    let (key, name) = (wide(key), wide(name));
    let mut size = 0u32;
    // SAFETY: first call only asks the size; the second writes at most `size` bytes into the buffer.
    unsafe {
        if RegGetValueW(
            root,
            key.as_ptr(),
            name.as_ptr(),
            RRF_RT_REG_SZ,
            ptr::null_mut(),
            ptr::null_mut(),
            &mut size,
        ) != 0
        {
            return None;
        }
        let mut buffer = vec![0u16; size as usize / 2 + 1];
        size = (buffer.len() * 2) as u32;
        if RegGetValueW(
            root,
            key.as_ptr(),
            name.as_ptr(),
            RRF_RT_REG_SZ,
            ptr::null_mut(),
            buffer.as_mut_ptr().cast(),
            &mut size,
        ) != 0
        {
            return None;
        }
        let length = buffer.iter().position(|&c| c == 0).unwrap_or(buffer.len());
        Some(String::from_utf16_lossy(&buffer[..length]))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn colors_parse_like_the_app_saves_them() {
        assert_eq!(parse_color("#FFB8860B"), Some(0xFFB8_860B));
        assert_eq!(parse_color("#80FFFFFF"), Some(0x80FF_FFFF));
        assert_eq!(parse_color("#006400"), Some(0xFF00_6400));
        assert_eq!(parse_color("#FFF"), Some(0xFFFF_FFFF));
        // An empty value keeps the default instead of turning transparent (bug fixed in the app in 3.0.23)
        assert_eq!(parse_color(""), None);
        assert_eq!(parse_color("#+FFFFF"), None);
        assert_eq!(parse_color("White"), None);
    }
}
