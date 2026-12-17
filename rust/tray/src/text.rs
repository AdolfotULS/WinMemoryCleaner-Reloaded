//! Texts in the app language, from the app's own translation files, capitalized and formatted as the app does
//! (Localizer, ExtensionMethods.Capitalize, NotificationService.GetText).

use crate::wide;
use ramsweep_engine::settings::FILETIME_EPOCH_TICKS;
use serde_json::{Map, Value};
use std::{mem, ptr};
use windows_sys::Win32::{
    Foundation::{FILETIME, SYSTEMTIME},
    Globalization::{
        DATE_SHORTDATE, GetDateFormatEx, GetLocaleInfoEx, GetTimeFormatEx, LCMAP_LINGUISTIC_CASING,
        LCMAP_UPPERCASE, LCMapStringEx, LOCALE_SDECIMAL, LOCALE_SENGLISHDISPLAYNAME,
        TIME_NOSECONDS,
    },
    System::{
        SystemInformation::GetLocalTime,
        Time::{FileTimeToSystemTime, SystemTimeToTzSpecificLocalTime},
    },
};

include!(concat!(env!("OUT_DIR"), "/languages.rs"));

pub struct Texts {
    /// The language as saved by the app (a culture name such as "es" or "pt-BR").
    pub language: String,
    locale: Vec<u16>,
    strings: Map<String, Value>,
}

impl Texts {
    /// Loads the language the app uses: its file is named after the culture's English name (Localizer.Languages); English when there is none.
    pub fn load(language: &str) -> Self {
        // A saved "sr" is Serbian (Cyrillic) since that file was split (Localizer.GetSupportedLanguageName)
        let culture = if language.eq_ignore_ascii_case("sr") {
            "sr-Cyrl"
        } else {
            language
        };
        let file = english_name(culture);
        let (culture, json) = match LANGUAGES
            .iter()
            .find(|(name, _)| name.eq_ignore_ascii_case(&file))
        {
            Some((_, json)) => (culture, *json),
            None => (
                "en",
                LANGUAGES
                    .iter()
                    .find(|(name, _)| *name == "English")
                    .map_or("{}", |(_, json)| *json),
            ),
        };
        Self {
            language: language.to_owned(),
            locale: wide(culture),
            strings: serde_json::from_str(json).unwrap_or_default(),
        }
    }

    /// The text for a key, capitalized as the app shows it (every label goes through Capitalize).
    pub fn get(&self, key: &str) -> String {
        capitalize(
            self.strings.get(key).and_then(Value::as_str).unwrap_or(key),
            &self.locale,
        )
    }

    /// A number with at most one decimal, with the language's decimal separator (the format "0.#").
    pub fn number(&self, value: f64) -> String {
        // .NET rounds the half away from zero (6.25 is 6.3); f64::round does too, `{:.1}` would not
        let text = format!("{:.1}", (value * 10.0).round() / 10.0);
        let text = text.strip_suffix(".0").unwrap_or(&text);
        let separator = read_text(|buffer, length| unsafe {
            // SAFETY: the locale outlives the call, which writes at most `length` characters.
            GetLocaleInfoEx(self.locale.as_ptr(), LOCALE_SDECIMAL, buffer, length)
        });
        text.replace(
            '.',
            if separator.is_empty() {
                "."
            } else {
                &separator
            },
        )
    }

    /// The tray tooltip (NotificationService.GetText): physical memory, then the virtual memory or, while paused, until when.
    pub fn tooltip(
        &self,
        physical: u32,
        virtual_memory: Option<u32>,
        optimizing: bool,
        paused_until: Option<i64>,
    ) -> String {
        if optimizing {
            return upper(&self.get("Optimizing"), &self.locale);
        }
        let mut text = format!("{}: {physical}%", self.get("PhysicalMemory"));
        match (paused_until, virtual_memory) {
            (Some(until), _) => {
                text += &format!(
                    "\n{}",
                    self.get("AutoOptimizationPausedUntil")
                        .replace("{0}", &self.until(until))
                )
            }
            (None, Some(virtual_memory)) => {
                text += &format!("\n{}: {virtual_memory}%", self.get("VirtualMemory"))
            }
            _ => {}
        }
        text
    }

    /// The end of the pause in local time: the time when it ends today, the date and time otherwise (AutoOptimizationPause.FormatUntil).
    fn until(&self, ticks: i64) -> String {
        let filetime = (ticks - FILETIME_EPOCH_TICKS) as u64;
        let filetime = FILETIME {
            dwLowDateTime: filetime as u32,
            dwHighDateTime: (filetime >> 32) as u32,
        };
        // SAFETY: each call only writes the SYSTEMTIME passed to it.
        let (local, now) = unsafe {
            let (mut utc, mut local, mut now): (SYSTEMTIME, SYSTEMTIME, SYSTEMTIME) =
                (mem::zeroed(), mem::zeroed(), mem::zeroed());
            FileTimeToSystemTime(&filetime, &mut utc);
            SystemTimeToTzSpecificLocalTime(ptr::null(), &utc, &mut local);
            GetLocalTime(&mut now);
            (local, now)
        };
        // SAFETY: the locale and time outlive the calls, which write at most `length` characters.
        let time = read_text(|buffer, length| unsafe {
            GetTimeFormatEx(
                self.locale.as_ptr(),
                TIME_NOSECONDS,
                &local,
                ptr::null(),
                buffer,
                length,
            )
        });
        if (local.wYear, local.wMonth, local.wDay) == (now.wYear, now.wMonth, now.wDay) {
            return time;
        }
        // SAFETY: as above.
        let date = read_text(|buffer, length| unsafe {
            GetDateFormatEx(
                self.locale.as_ptr(),
                DATE_SHORTDATE,
                &local,
                ptr::null(),
                buffer,
                length,
                ptr::null(),
            )
        });
        format!("{date} {time}")
    }
}

/// The English name Windows gives a culture ("es" is "Spanish"), which names its translation file.
fn english_name(culture: &str) -> String {
    // SAFETY: the call writes at most `length` characters into the buffer.
    read_text(|buffer, length| unsafe {
        GetLocaleInfoEx(
            wide(culture).as_ptr(),
            LOCALE_SENGLISHDISPLAYNAME,
            buffer,
            length,
        )
    })
}

/// Text written by a Windows call that returns its length with the terminating zero (0 on failure).
fn read_text(call: impl FnOnce(*mut u16, i32) -> i32) -> String {
    let mut buffer = [0u16; 256];
    let length = call(buffer.as_mut_ptr(), buffer.len() as i32);
    String::from_utf16_lossy(&buffer[..(length.max(1) - 1) as usize])
}

/// Upper case in the language's rules (Turkish i is İ), as .NET's TextInfo.ToUpper.
fn upper(text: &str, locale: &[u16]) -> String {
    let source: Vec<u16> = text.encode_utf16().collect();
    let mut target = vec![0u16; source.len()];
    // SAFETY: both buffers have the length passed; upper casing keeps the length of the text.
    let length = unsafe {
        LCMapStringEx(
            locale.as_ptr(),
            LCMAP_UPPERCASE | LCMAP_LINGUISTIC_CASING,
            source.as_ptr(),
            source.len() as i32,
            target.as_mut_ptr(),
            target.len() as i32,
            ptr::null(),
            ptr::null(),
            0,
        )
    };
    if length <= 0 {
        text.to_uppercase()
    } else {
        String::from_utf16_lossy(&target[..length as usize])
    }
}

/// The first letter of the text and of each sentence in upper case, after spaces and then opening marks (¿ ¡ " ' ( «);
/// other letters keep their case (ExtensionMethods.Capitalize).
fn capitalize(text: &str, locale: &[u16]) -> String {
    // 2: spaces or marks may still come before the letter, 1: only marks, 0: not looking for a letter
    let mut state = 2;
    let mut result = String::with_capacity(text.len());
    for c in text.chars() {
        if state > 0 {
            if is_letter(c) {
                result += &upper(c.encode_utf8(&mut [0; 4]), locale);
                state = 0;
                continue;
            }
            state = if state == 2 && c.is_whitespace() {
                2
            } else if "¿¡\"'(«".contains(c) {
                1
            } else {
                0
            };
        }
        if c == '.' {
            state = 2;
        }
        result.push(c);
    }
    result
}

/// A letter for the app's `\p{L}`, which .NET matches on single UTF-16 units: never outside the BMP. Alphabetic
/// characters that are not letters only matter when upper casing changes them: ypogegrammeni, small Roman
/// numerals and circled small letters (checked against the app on 11,000 texts).
fn is_letter(c: char) -> bool {
    c <= '\u{FFFF}'
        && c.is_alphabetic()
        && !matches!(c, '\u{0345}' | '\u{2170}'..='\u{217F}' | '\u{24D0}'..='\u{24E9}')
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn capitalizes_like_the_app() {
        let english = wide("en");
        assert_eq!(capitalize("pause for 1 hour", &english), "Pause for 1 hour");
        assert_eq!(
            capitalize("¿listo? sí. ¡vamos", &wide("es")),
            "¿Listo? sí. ¡Vamos"
        );
        assert_eq!(capitalize("in GB", &english), "In GB");
        assert_eq!(capitalize("1 hour", &english), "1 hour");
        assert_eq!(capitalize("iptal", &wide("tr")), "İptal");
        // Not \p{L} for the app: small Roman numerals, circled letters, letters outside the BMP
        assert_eq!(capitalize("ⅰ ⓐ", &english), "ⅰ ⓐ");
        assert_eq!(capitalize("𐐨.ᾳ", &english), "𐐨.ᾼ");
    }

    #[test]
    fn every_translation_file_is_found_from_its_culture() {
        let cultures = [
            ("sq", "Albanian"),
            ("ar", "Arabic"),
            ("bg", "Bulgarian"),
            ("zh-Hans", "Chinese (Simplified)"),
            ("zh-Hant", "Chinese (Traditional)"),
            ("nl", "Dutch"),
            ("en", "English"),
            ("fr", "French"),
            ("de", "German"),
            ("el", "Greek"),
            ("he", "Hebrew"),
            ("hu", "Hungarian"),
            ("id", "Indonesian"),
            ("ga", "Irish"),
            ("it", "Italian"),
            ("ja", "Japanese"),
            ("ko", "Korean"),
            ("mk", "Macedonian"),
            ("no", "Norwegian"),
            ("fa", "Persian"),
            ("pl", "Polish"),
            ("pt-BR", "Portuguese (Brazil)"),
            ("pt-PT", "Portuguese (Portugal)"),
            ("ru", "Russian"),
            ("sr-Cyrl", "Serbian (Cyrillic)"),
            ("sr-Latn", "Serbian (Latin)"),
            ("sl", "Slovenian"),
            ("es", "Spanish"),
            ("ta", "Tamil"),
            ("th", "Thai"),
            ("tr", "Turkish"),
            ("uk", "Ukrainian"),
        ];
        assert_eq!(cultures.len(), LANGUAGES.len());
        for (culture, file) in cultures {
            assert_eq!(english_name(culture), file, "{culture}");
        }
    }

    #[test]
    fn tooltip_and_menu_texts() {
        let spanish = Texts::load("es");
        assert_eq!(spanish.get("Exit"), "Salir");
        assert!(spanish.tooltip(42, None, false, None).ends_with(": 42%"));
        assert_eq!(spanish.tooltip(42, Some(7), false, None).lines().count(), 2);
        assert_eq!(Texts::load("xx").get("Exit"), "Exit");
        assert_eq!(Texts::load("sr").locale, wide("sr-Cyrl"));
    }
}
