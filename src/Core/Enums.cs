#nullable enable
using System;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace RamSweep
{
    /// <summary>
    /// Enumerators
    /// </summary>
    public static class Enums
    {
        public static class Dialog
        {
            public enum Button
            {
                None,
                Yes,
                No
            }
        }

        public static class Icon
        {
            public enum Notification
            {
                None,
                Information,
                Warning,
                Error
            }
        }

        public static class Log
        {
            [Flags]
            public enum Levels
            {
                Debug = 1,
                Information = 2,
                Warning = 4,
                Error = 8
            }
        }

        public static class Memory
        {
            [Flags]
            public enum Areas
            {
                None = 0,
                CombinedPageList = 1,
                ModifiedFileCache = 2,
                ModifiedPageList = 4,
                RegistryCache = 8,
                StandbyList = 16,
                StandbyListLowPriority = 32,
                SystemFileCache = 64,
                WorkingSet = 128,
            }

            public static class Optimization
            {
                public enum Reason
                {
                    LowMemory,
                    Manual,
                    Schedule,
                    ProcessStart,

                    /// <summary>
                    /// Away-time maintenance (<see cref="AwayMaintenancePolicy" />): the user has been away and memory is under pressure
                    /// </summary>
                    Away
                }

                /// <summary>
                /// What the working set step does with a process (<see cref="TrimPlanner" />)
                /// </summary>
                public enum TrimDecision
                {
                    Trim,
                    Excluded,
                    Protected,
                    NotIdle,
                    OtherSession,
                    RecentlyStarted,
                    RecentlyTrimmed,
                    Budget
                }
            }

            public enum Unit { B, KB, MB, GB, TB, PB, EB, ZB, YB }
        }

        /// <summary>
        /// Result of checking a user preset name (<see cref="PresetStore.ValidateName" />)
        /// </summary>
        public enum PresetNameValidation
        {
            Valid,
            Empty,
            TooLong,
            InvalidCharacters,
            Reserved,
            Duplicate
        }

        public enum Priority
        {
            Low,
            Normal,
            High
        }
        public enum ServiceStatus
        {
            ContinuePending = 5,
            NotInstalled = 0,
            Paused = 7,
            PausePending = 6,
            Running = 4,
            StartPending = 2,
            Stopped = 1,
            StopPending = 3
        }

        public enum StartupType
        {
            App,
            Installation,
            Package,
            Pause,
            Reset,
            RestorePreset,
            Resume,
            Service,
            Silent,
            Uninstallation
        }

        public enum Theme
        {
            Dark,
            Light
        }

        /// <summary>
        /// Theme preference persisted in the settings (System follows the Windows app theme)
        /// </summary>
        public enum ThemeMode
        {
            System,
            Dark,
            Light
        }
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member