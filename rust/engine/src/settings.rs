//! The app settings, read from where the app saves them (HKLM\SOFTWARE\RamSweep, Settings.Load): the app window
//! writes them, the engine reads them again before each use, so a change applies without restarting anything.

use crate::{
    types::{Priority, areas},
    wide,
};
use std::{mem, ptr};
use windows_sys::Win32::{
    Foundation::{ERROR_FILE_NOT_FOUND, ERROR_NO_MORE_ITEMS, FILETIME},
    System::{
        Registry::{
            HKEY, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_READ, KEY_WRITE, REG_DWORD, REG_QWORD,
            REG_SZ, RRF_RT_ANY, RegCloseKey, RegCreateKeyExW, RegDeleteValueW, RegEnumValueW,
            RegGetValueW, RegOpenKeyExW, RegSetValueExW,
        },
        SystemInformation::GetSystemTimeAsFileTime,
    },
};

/// The settings key (Constants.App.Registry.Key.Settings).
pub const KEY: &str = r"SOFTWARE\RamSweep";
const PROCESS_EXCLUSION_LIST: &str = r"SOFTWARE\RamSweep\ProcessExclusionList";
const PROCESS_START_LIST: &str = r"SOFTWARE\RamSweep\ProcessStartList";

/// .NET ticks (100 ns since 0001-01-01) at the FILETIME epoch (1601-01-01).
pub const FILETIME_EPOCH_TICKS: i64 = 504_911_232_000_000_000;

pub const DEFAULT_AUTO_OPTIMIZATION_IDLE_MINUTES: i32 = 5;
pub const MAX_AUTO_OPTIMIZATION_IDLE_MINUTES: i32 = 60;
pub const DEFAULT_AWAY_MAINTENANCE_MINUTES: i32 = 10;
pub const MIN_AWAY_MAINTENANCE_MINUTES: i32 = 1;
pub const MAX_AWAY_MAINTENANCE_MINUTES: i32 = 60;

/// The settings the engine and the tray use, with the app's defaults (Settings.Load).
#[derive(Clone, Debug, PartialEq)]
pub struct Settings {
    pub auto_optimization_idle_minutes: i32,
    /// Hours (0 = off).
    pub auto_optimization_interval: i32,
    /// Percent of physical memory in use (0 = off).
    pub auto_optimization_memory_usage: i32,
    pub auto_optimization_safe_mode: bool,
    pub auto_update: bool,
    pub away_maintenance: bool,
    pub away_maintenance_minutes: i32,
    pub background_efficiency_mode: bool,
    pub exclude_foreground_app: bool,
    pub language: String,
    /// `areas` bits.
    pub memory_areas: u32,
    /// WPF `Key` value (Key.M = 54).
    pub optimization_key: i32,
    /// WPF `ModifierKeys` bits: Alt 1, Control 2, Shift 4, Windows 8.
    pub optimization_modifiers: u32,
    /// The chosen preset was changed by hand: the tray has the app apply it again when it starts.
    pub preset_edited: bool,
    /// Normalized process names (lower case, no ".exe"), sorted.
    pub process_exclusion_list: Vec<String>,
    pub process_start_list: Vec<String>,
    pub run_on_priority: Priority,
    pub show_optimization_notifications: bool,
    pub show_virtual_memory: bool,
    pub skip_auto_optimization_on_full_screen: bool,
    /// GB (0 = always).
    pub standby_list_threshold: i32,
    pub use_hotkey: bool,
    pub optimize_on_middle_click: bool,
    pub show_memory_usage: bool,
    pub transparent_background: bool,
    pub warning_level: u32,
    pub danger_level: u32,
    pub background_color: u32,
    pub text_color: u32,
    pub warning_color: u32,
    pub danger_color: u32,
    pub optimizing_color: u32,
}

impl Default for Settings {
    fn default() -> Self {
        Self {
            auto_optimization_idle_minutes: DEFAULT_AUTO_OPTIMIZATION_IDLE_MINUTES,
            auto_optimization_interval: 0,
            auto_optimization_memory_usage: 0,
            auto_optimization_safe_mode: true,
            auto_update: true,
            away_maintenance: false,
            away_maintenance_minutes: DEFAULT_AWAY_MAINTENANCE_MINUTES,
            background_efficiency_mode: false,
            exclude_foreground_app: true,
            language: "en".into(),
            memory_areas: areas::COMBINED_PAGE_LIST
                | areas::MODIFIED_FILE_CACHE
                | areas::MODIFIED_PAGE_LIST
                | areas::REGISTRY_CACHE
                | areas::STANDBY_LIST
                | areas::SYSTEM_FILE_CACHE
                | areas::WORKING_SET,
            optimization_key: 54,      // Key.M
            optimization_modifiers: 3, // Control | Alt
            preset_edited: false,
            process_exclusion_list: Vec::new(),
            process_start_list: Vec::new(),
            run_on_priority: Priority::Low,
            show_optimization_notifications: true,
            show_virtual_memory: false,
            skip_auto_optimization_on_full_screen: true,
            standby_list_threshold: 0,
            use_hotkey: false,
            optimize_on_middle_click: false,
            show_memory_usage: false,
            transparent_background: false,
            warning_level: 80,
            danger_level: 90,
            background_color: 0xFF00_6400, // DarkGreen
            text_color: 0xFFFF_FFFF,       // White
            warning_color: 0xFFB8_860B,    // DarkGoldenrod
            danger_color: 0xFF8B_0000,     // DarkRed
            optimizing_color: 0xFF69_6969, // DimGray
        }
    }
}

impl Settings {
    /// Reads the settings; a missing or invalid value keeps the default, as in the app (Settings.Read).
    pub fn load() -> Self {
        let d = Self::default();
        let int =
            |name: &str, default: i32| read(name).and_then(|value| value.int()).unwrap_or(default);
        let flag = |name: &str, default: bool| {
            read(name).and_then(|value| value.bool()).unwrap_or(default)
        };
        // Convert.ToByte rejects values over 255, and the app then keeps the default
        let level = |name: &str, default: u32| {
            read(name)
                .and_then(|value| value.int())
                .filter(|value| (0..=255).contains(value))
                .map_or(default, |value| value as u32)
        };
        let color = |name: &str, default: u32| {
            read(name)
                .and_then(|value| value.text())
                .and_then(|value| parse_color(&value))
                .unwrap_or(default)
        };

        // Enum.TryParse plus IsValid: a flags value with an undefined bit keeps the default
        let mut memory_areas = read("MemoryAreas")
            .and_then(|value| value.int())
            .filter(|value| *value as u32 & !areas::ALL == 0)
            .map_or(d.memory_areas, |value| value as u32);
        if memory_areas & areas::STANDBY_LIST != 0 {
            memory_areas &= !areas::STANDBY_LIST_LOW_PRIORITY;
        }

        Self {
            auto_optimization_idle_minutes: int(
                "AutoOptimizationIdleMinutes",
                d.auto_optimization_idle_minutes,
            )
            .clamp(0, MAX_AUTO_OPTIMIZATION_IDLE_MINUTES),
            auto_optimization_interval: int(
                "AutoOptimizationInterval",
                d.auto_optimization_interval,
            ),
            auto_optimization_memory_usage: int(
                "AutoOptimizationMemoryUsage",
                d.auto_optimization_memory_usage,
            ),
            auto_optimization_safe_mode: flag(
                "AutoOptimizationSafeMode",
                d.auto_optimization_safe_mode,
            ),
            auto_update: flag("AutoUpdate", d.auto_update),
            away_maintenance: flag("AwayMaintenance", d.away_maintenance),
            away_maintenance_minutes: int("AwayMaintenanceMinutes", d.away_maintenance_minutes)
                .clamp(MIN_AWAY_MAINTENANCE_MINUTES, MAX_AWAY_MAINTENANCE_MINUTES),
            background_efficiency_mode: flag(
                "BackgroundEfficiencyMode",
                d.background_efficiency_mode,
            ),
            exclude_foreground_app: flag("ExcludeForegroundApp", d.exclude_foreground_app),
            language: read("Language")
                .and_then(|value| value.text())
                .unwrap_or(d.language),
            memory_areas,
            optimization_key: int("OptimizationKey", d.optimization_key),
            optimization_modifiers: read("OptimizationModifiers")
                .and_then(|value| value.int())
                .filter(|value| (0..=15).contains(value))
                .map_or(d.optimization_modifiers, |value| value as u32),
            process_exclusion_list: process_list(PROCESS_EXCLUSION_LIST),
            process_start_list: process_list(PROCESS_START_LIST),
            run_on_priority: match read("RunOnPriority").and_then(|value| value.int()) {
                Some(0) => Priority::Low,
                Some(1) => Priority::Normal,
                Some(2) => Priority::High,
                _ => d.run_on_priority,
            },
            preset_edited: flag("PresetEdited", d.preset_edited),
            show_optimization_notifications: flag(
                "ShowOptimizationNotifications",
                d.show_optimization_notifications,
            ),
            show_virtual_memory: flag("ShowVirtualMemory", d.show_virtual_memory),
            skip_auto_optimization_on_full_screen: flag(
                "SkipAutoOptimizationOnFullScreen",
                d.skip_auto_optimization_on_full_screen,
            ),
            standby_list_threshold: int("StandbyListThreshold", d.standby_list_threshold).max(0),
            use_hotkey: flag("UseHotkey", d.use_hotkey),
            optimize_on_middle_click: flag(
                "TrayIconOptimizeOnMiddleMouseClick",
                d.optimize_on_middle_click,
            ),
            show_memory_usage: flag("TrayIconShowMemoryUsage", d.show_memory_usage),
            transparent_background: flag(
                "TrayIconUseTransparentBackground",
                d.transparent_background,
            ),
            warning_level: level("TrayIconWarningLevel", d.warning_level),
            danger_level: level("TrayIconDangerLevel", d.danger_level),
            background_color: color("TrayIconBackgroundColor", d.background_color),
            text_color: color("TrayIconTextColor", d.text_color),
            warning_color: color("TrayIconWarningColor", d.warning_color),
            danger_color: color("TrayIconDangerColor", d.danger_color),
            optimizing_color: color("TrayIconOptimizingColor", d.optimizing_color),
        }
    }
}

/// As Settings.NormalizeProcessName: trimmed, without ".exe", lower case; None for an empty name.
pub fn normalize_process_name(process: &str) -> Option<String> {
    let mut name = process.trim();
    let cut = name.len().wrapping_sub(4);
    if name.len() >= 4 && name.is_char_boundary(cut) && name[cut..].eq_ignore_ascii_case(".exe") {
        name = name[..cut].trim_end();
    }
    // ToLowerInvariant: per character, no language rules
    (!name.is_empty()).then(|| name.chars().flat_map(char::to_lowercase).collect())
}

/// The end of the pause of the automatic optimization (UTC .NET ticks), while it lasts (AutoOptimizationPause).
pub fn paused_until() -> Option<i64> {
    let until = read("AutoOptimizationPausedUntil")?.int64()?;
    (until > now_ticks()).then_some(until)
}

/// Whether the taskbar uses the light theme (a missing value means dark, as in ThemeManager).
pub fn taskbar_is_light() -> bool {
    matches!(
        read_value(
            HKEY_CURRENT_USER,
            r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme",
        ),
        Some(Value::Dword(value)) if value != 0
    )
}

/// Now, in UTC .NET ticks (DateTime.UtcNow.Ticks).
pub fn now_ticks() -> i64 {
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

/// A registry value as the app reads it with RegistryKey.GetValue.
#[derive(Clone, Debug, PartialEq)]
pub enum Value {
    Dword(u32),
    Qword(u64),
    Text(String),
}

impl Value {
    /// Convert.ToInt32: a DWORD as the signed int .NET reads, or a number written as text.
    pub fn int(&self) -> Option<i32> {
        match self {
            Value::Dword(value) => Some(*value as i32),
            Value::Qword(value) => i32::try_from(*value as i64).ok(),
            Value::Text(text) => text.trim().parse().ok(),
        }
    }

    /// The value as a 64-bit integer (QWORD ticks).
    pub fn int64(&self) -> Option<i64> {
        match self {
            Value::Dword(value) => Some(i64::from(*value as i32)),
            Value::Qword(value) => Some(*value as i64),
            Value::Text(text) => text.trim().parse().ok(),
        }
    }

    /// Convert.ToBoolean: a number is true when not zero, text must be "True" or "False" (any case).
    pub fn bool(&self) -> Option<bool> {
        match self {
            Value::Dword(value) => Some(*value != 0),
            Value::Qword(value) => Some(*value != 0),
            Value::Text(text) => {
                let text = text.trim();
                if text.eq_ignore_ascii_case("true") {
                    Some(true)
                } else if text.eq_ignore_ascii_case("false") {
                    Some(false)
                } else {
                    None
                }
            }
        }
    }

    pub fn text(&self) -> Option<String> {
        Some(match self {
            Value::Text(text) => text.clone(),
            Value::Dword(value) => value.to_string(),
            Value::Qword(value) => value.to_string(),
        })
    }
}

/// A value of the settings key.
pub fn read(name: &str) -> Option<Value> {
    read_value(HKEY_LOCAL_MACHINE, KEY, name)
}

/// A DWORD, QWORD or string value; other types read as missing.
fn read_value(root: HKEY, key: &str, name: &str) -> Option<Value> {
    let (key, name) = (wide(key), wide(name));
    let mut kind = 0u32;
    let mut size = 0u32;
    // SAFETY: the first call only asks the type and size; the second writes at most `size` bytes into a buffer that big.
    unsafe {
        if RegGetValueW(
            root,
            key.as_ptr(),
            name.as_ptr(),
            RRF_RT_ANY,
            &mut kind,
            ptr::null_mut(),
            &mut size,
        ) != 0
        {
            return None;
        }
        let mut buffer = vec![0u8; size as usize + 2];
        size = buffer.len() as u32;
        if RegGetValueW(
            root,
            key.as_ptr(),
            name.as_ptr(),
            RRF_RT_ANY,
            &mut kind,
            buffer.as_mut_ptr().cast(),
            &mut size,
        ) != 0
        {
            return None;
        }
        let bytes = &buffer[..size as usize];
        match kind {
            REG_DWORD if bytes.len() >= 4 => Some(Value::Dword(u32::from_le_bytes(
                bytes[..4].try_into().ok()?,
            ))),
            REG_QWORD if bytes.len() >= 8 => Some(Value::Qword(u64::from_le_bytes(
                bytes[..8].try_into().ok()?,
            ))),
            REG_SZ => {
                let units: Vec<u16> = bytes
                    .as_chunks::<2>()
                    .0
                    .iter()
                    .map(|pair| u16::from_le_bytes(*pair))
                    .collect();
                let length = units.iter().position(|&c| c == 0).unwrap_or(units.len());
                Some(Value::Text(String::from_utf16_lossy(&units[..length])))
            }
            _ => None,
        }
    }
}

/// Writes a value to the settings key (creating it if needed); false when it could not.
pub fn write(name: &str, value: &Value) -> bool {
    let (key, name) = (wide(KEY), wide(name));
    let (kind, data): (u32, Vec<u8>) = match value {
        Value::Dword(value) => (REG_DWORD, value.to_le_bytes().to_vec()),
        Value::Qword(value) => (REG_QWORD, value.to_le_bytes().to_vec()),
        Value::Text(text) => (
            REG_SZ,
            wide(text)
                .iter()
                .flat_map(|unit| unit.to_le_bytes())
                .collect(),
        ),
    };
    // SAFETY: the key handle is closed below; `data` lives for the call and its length is passed.
    unsafe {
        let mut handle: HKEY = ptr::null_mut();
        if RegCreateKeyExW(
            HKEY_LOCAL_MACHINE,
            key.as_ptr(),
            0,
            ptr::null(),
            0,
            KEY_WRITE,
            ptr::null(),
            &mut handle,
            ptr::null_mut(),
        ) != 0
        {
            return false;
        }
        let status = RegSetValueExW(
            handle,
            name.as_ptr(),
            0,
            kind,
            data.as_ptr(),
            data.len() as u32,
        );
        RegCloseKey(handle);
        status == 0
    }
}

/// Deletes a value of the settings key; true when it is gone (or was never there).
pub fn delete(name: &str) -> bool {
    let (key, name) = (wide(KEY), wide(name));
    // SAFETY: the key handle is closed below.
    unsafe {
        let mut handle: HKEY = ptr::null_mut();
        if RegOpenKeyExW(HKEY_LOCAL_MACHINE, key.as_ptr(), 0, KEY_WRITE, &mut handle) != 0 {
            return true;
        }
        let status = RegDeleteValueW(handle, name.as_ptr());
        RegCloseKey(handle);
        status == 0 || status == ERROR_FILE_NOT_FOUND
    }
}

/// A process list key: one value per process name (Settings.ReadProcessList), normalized and sorted.
fn process_list(path: &str) -> Vec<String> {
    let mut names = Vec::new();
    // SAFETY: the key handle is closed below; each RegEnumValueW call writes at most `length` characters into `name`.
    unsafe {
        let mut handle: HKEY = ptr::null_mut();
        if RegOpenKeyExW(
            HKEY_LOCAL_MACHINE,
            wide(path).as_ptr(),
            0,
            KEY_READ,
            &mut handle,
        ) != 0
        {
            return names;
        }
        let mut name = vec![0u16; 16_384];
        for index in 0.. {
            let mut length = name.len() as u32;
            let status = RegEnumValueW(
                handle,
                index,
                name.as_mut_ptr(),
                &mut length,
                ptr::null(),
                ptr::null_mut(),
                ptr::null_mut(),
                ptr::null_mut(),
            );
            if status == ERROR_NO_MORE_ITEMS {
                break;
            }
            if status == 0
                && let Some(process) =
                    normalize_process_name(&String::from_utf16_lossy(&name[..length as usize]))
            {
                names.push(process);
            }
        }
        RegCloseKey(handle);
    }
    names.sort();
    names.dedup();
    names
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

    #[test]
    fn values_convert_like_dotnet() {
        assert_eq!(Value::Dword(0xFFFF_FFFF).int(), Some(-1));
        assert_eq!(Value::Text(" 12 ".into()).int(), Some(12));
        assert_eq!(Value::Dword(2).bool(), Some(true));
        assert_eq!(Value::Text("FALSE".into()).bool(), Some(false));
        assert_eq!(Value::Text("yes".into()).bool(), None);
    }

    #[test]
    fn process_names_are_normalized_like_the_app() {
        assert_eq!(
            normalize_process_name(" Chrome.EXE "),
            Some("chrome".into())
        );
        assert_eq!(normalize_process_name("game .exe"), Some("game".into()));
        assert_eq!(normalize_process_name("  "), None);
        assert_eq!(normalize_process_name(".exe"), None);
        assert_eq!(normalize_process_name("Ñandú.exe"), Some("ñandú".into()));
    }

    #[test]
    fn settings_load_without_panicking() {
        let settings = Settings::load();
        assert_eq!(settings.memory_areas & !areas::ALL, 0);
    }
}
