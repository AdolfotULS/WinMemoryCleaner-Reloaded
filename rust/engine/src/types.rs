//! Types shared by the engine modules (Enums.cs, Memory.cs, MemoryStats.cs, ProcessSnapshot.cs).

/// Memory areas to optimize, the same bits as the app's `Enums.Memory.Areas` (saved in the settings as a DWORD).
pub mod areas {
    pub const NONE: u32 = 0;
    pub const COMBINED_PAGE_LIST: u32 = 1;
    pub const MODIFIED_FILE_CACHE: u32 = 2;
    pub const MODIFIED_PAGE_LIST: u32 = 4;
    pub const REGISTRY_CACHE: u32 = 8;
    pub const STANDBY_LIST: u32 = 16;
    pub const STANDBY_LIST_LOW_PRIORITY: u32 = 32;
    pub const SYSTEM_FILE_CACHE: u32 = 64;
    pub const WORKING_SET: u32 = 128;
    /// Every defined bit (`IsValid` of a flags enum).
    pub const ALL: u32 = 0xFF;

    const NAMES: [&str; 8] = [
        "CombinedPageList",
        "ModifiedFileCache",
        "ModifiedPageList",
        "RegistryCache",
        "StandbyList",
        "StandbyListLowPriority",
        "SystemFileCache",
        "WorkingSet",
    ];

    /// As the flags enum's ToString: the names of the set bits, lowest first, or "None".
    pub fn names(areas: u32) -> String {
        if areas == NONE {
            return "None".into();
        }
        if areas & !ALL != 0 {
            return areas.to_string();
        }
        let names: Vec<&str> = (0..8)
            .filter(|bit| areas & (1 << bit) != 0)
            .map(|bit| NAMES[bit])
            .collect();
        names.join(", ")
    }
}

/// Why an optimization runs (`Enums.Memory.Optimization.Reason`, same order).
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum Reason {
    LowMemory,
    Manual,
    Schedule,
    ProcessStart,
    /// Away-time maintenance: the user has been away and memory is under pressure.
    Away,
}

/// What the working set step does with a process (`Enums.Memory.Optimization.TrimDecision`, same order).
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum TrimDecision {
    Trim,
    Excluded,
    Protected,
    NotIdle,
    OtherSession,
    RecentlyStarted,
    RecentlyTrimmed,
    Budget,
}

/// The process priority setting (`Enums.Priority`).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Priority {
    Low,
    Normal,
    High,
}

/// Free, used and total memory with their percentages (`MemoryStats`).
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct MemoryStats {
    pub free_bytes: i64,
    pub total_bytes: i64,
    pub used_bytes: i64,
    pub free_percentage: i32,
    pub used_percentage: i32,
}

impl MemoryStats {
    /// As `new MemoryStats(free, total, used)`: `used` is the load Windows reports, or computed from the bytes when None.
    pub fn new(free: i64, total: i64, used: Option<i32>) -> Self {
        let used_bytes = if total >= free {
            total - free
        } else {
            free - total
        };
        let used = used.unwrap_or(if used_bytes > 0 && total > 0 {
            (used_bytes as f64 * 100.0 / total as f64) as i32
        } else {
            0
        });
        Self {
            free_bytes: free,
            total_bytes: total,
            used_bytes,
            free_percentage: 100 - used,
            used_percentage: used,
        }
    }
}

/// The memory state (`Memory`). `virtual_memory` is the commit charge (limit and available commit).
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Memory {
    pub physical: MemoryStats,
    pub virtual_memory: MemoryStats,
    /// Working set of the "Memory Compression" process (0 when not available).
    pub compressed_bytes: i64,
    /// Modified page list (0 when not available).
    pub modified_list_bytes: i64,
    /// Standby list, every priority (0 when not available).
    pub standby_list_bytes: i64,
}

/// A process across samples: its ID plus its start time, so a reused ID is never taken for the same process (`ProcessKey`).
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub struct ProcessKey {
    pub id: i32,
    pub create_time: i64,
}

/// A process as seen in one snapshot (`ProcessEntry`).
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ProcessEntry {
    pub id: i32,
    /// 0 when unknown.
    pub parent_id: i32,
    /// Without ".exe", as `Process.ProcessName` reports it.
    pub name: String,
    /// -1 when unknown.
    pub session_id: i32,
    /// FILETIME ticks (0 when unknown).
    pub create_time: i64,
    /// User plus kernel CPU time, in 100 ns units (0 when unknown).
    pub cpu_time: i64,
    /// Bytes.
    pub working_set: i64,
    /// What the process alone uses, without shared pages, in bytes; -1 when unknown.
    pub private_working_set: i64,
}

impl ProcessEntry {
    pub fn key(&self) -> ProcessKey {
        ProcessKey {
            id: self.id,
            create_time: self.create_time,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn memory_stats_like_the_app() {
        let stats = MemoryStats::new(25, 100, None);
        assert_eq!(
            (
                stats.used_bytes,
                stats.used_percentage,
                stats.free_percentage
            ),
            (75, 75, 25)
        );
        // The load Windows reports wins over the bytes
        assert_eq!(MemoryStats::new(25, 100, Some(60)).used_percentage, 60);
        assert_eq!(MemoryStats::new(0, 0, None).used_percentage, 0);
    }

    #[test]
    fn area_names_like_the_flags_enum() {
        assert_eq!(areas::names(0), "None");
        assert_eq!(
            areas::names(areas::STANDBY_LIST | areas::COMBINED_PAGE_LIST),
            "CombinedPageList, StandbyList"
        );
        assert_eq!(areas::names(256), "256");
    }
}
