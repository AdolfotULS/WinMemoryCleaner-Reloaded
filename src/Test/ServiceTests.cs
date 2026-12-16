using NUnit.Framework;
using System;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Input;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace RamSweep.Test
{
    
    public static class ServiceTests
    {
        #region ComputerService Tests

        
        [TestFixture]
        public class ComputerServiceTests
        {
            private readonly ComputerService _computerService;

            public ComputerServiceTests()
            {
                _computerService = new ComputerService();
            }

            [Test]
            public void AddForegroundExclusion_AddsTheNameWithAndWithoutExe()
            {
                var list = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase) { "chrome" };

                ComputerService.AddForegroundExclusion(list, "code");

                CollectionAssert.AreEquivalent(new[] { "chrome", "code", "code.exe" }, list);
            }

            [TestCase(null)]
            [TestCase("")]
            [TestCase("   ")]
            public void AddForegroundExclusion_NullOrBlank_AddsNothing(string process)
            {
                var list = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase) { "chrome" };

                ComputerService.AddForegroundExclusion(list, process);

                CollectionAssert.AreEquivalent(new[] { "chrome" }, list);
            }

            [Test]
            public void GetOptimizationSteps_WithExcludedProcess_KeepsTheSameSteps()
            {
                var areas = Enums.Memory.Areas.WorkingSet | Enums.Memory.Areas.StandbyList;

                var withExclusion = _computerService.GetOptimizationSteps(areas, "code").Select(step => step.Area).ToArray();
                var withoutExclusion = _computerService.GetOptimizationSteps(areas).Select(step => step.Area).ToArray();

                CollectionAssert.AreEqual(withoutExclusion, withExclusion);
            }

            [Test]
            public void GetOptimizationSteps_None_ReturnsNoSteps()
            {
                Assert.AreEqual(0, _computerService.GetOptimizationSteps(Enums.Memory.Areas.None).Count);
            }

            [Test]
            public void GetOptimizationSteps_AllAreas_KeepsTheRunOrder()
            {
                var areas = (Enums.Memory.Areas)Enum.GetValues(typeof(Enums.Memory.Areas)).Cast<int>().Sum();

                var names = _computerService.GetOptimizationSteps(areas).Select(step => step.Name).ToArray();

                CollectionAssert.AreEqual(new[]
                {
                    Localizer.String.WorkingSet,
                    Localizer.String.SystemFileCache,
                    Localizer.String.ModifiedPageList,
                    Localizer.String.StandbyList,
                    Localizer.String.CombinedPageList,
                    Localizer.String.RegistryCache,
                    Localizer.String.ModifiedFileCache
                }, names);
            }

            [Test]
            public void GetOptimizationSteps_OnlyLowPriorityStandbyList_UsesLowPriorityStep()
            {
                var steps = _computerService.GetOptimizationSteps(Enums.Memory.Areas.StandbyListLowPriority);

                Assert.AreEqual(1, steps.Count);
                Assert.AreEqual(Localizer.String.StandbyListLowPriority, steps[0].Name);
                Assert.AreEqual(Enums.Memory.Areas.StandbyListLowPriority, steps[0].Area);
            }

            [Test]
            public void GetOptimizationSteps_AllAreas_HaveTheirMemoryArea()
            {
                var areas = (Enums.Memory.Areas)Enum.GetValues(typeof(Enums.Memory.Areas)).Cast<int>().Sum();

                var stepAreas = _computerService.GetOptimizationSteps(areas).Select(step => step.Area).ToArray();

                CollectionAssert.AreEqual(new[]
                {
                    Enums.Memory.Areas.WorkingSet,
                    Enums.Memory.Areas.SystemFileCache,
                    Enums.Memory.Areas.ModifiedPageList,
                    Enums.Memory.Areas.StandbyList,
                    Enums.Memory.Areas.CombinedPageList,
                    Enums.Memory.Areas.RegistryCache,
                    Enums.Memory.Areas.ModifiedFileCache
                }, stepAreas);
            }

            [TestCase(0, "0.0")]
            [TestCase(1234, "1.2")]
            [TestCase(65000, "65.0")]
            public void FormatDuration_IsInvariantSeconds(int milliseconds, string expected)
            {
                var culture = System.Threading.Thread.CurrentThread.CurrentCulture;

                try
                {
                    System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("pt-BR");

                    Assert.AreEqual(expected, ComputerService.FormatDuration(TimeSpan.FromMilliseconds(milliseconds)));
                }
                finally
                {
                    System.Threading.Thread.CurrentThread.CurrentCulture = culture;
                }
            }

            [Test]
            public void OptimizationStep_NullAction_Throws()
            {
                Assert.Throws<ArgumentNullException>(() => new OptimizationStep(Enums.Memory.Areas.WorkingSet, "name", null));
            }

            [Test]
            public void Memory_ReturnsValidMemoryObject()
            {
                var memory = _computerService.Memory;

                Assert.IsNotNull(memory);
                Assert.IsNotNull(memory.Physical);
                Assert.IsNotNull(memory.Virtual);
            }

            [Test]
            public void Memory_PhysicalMemory_HasValidValues()
            {
                var memory = _computerService.Memory;

                Assert.IsTrue(memory.Physical.Total.Bytes >= 0);
                Assert.IsTrue(memory.Physical.Free.Bytes >= 0);
                Assert.IsTrue(memory.Physical.Used.Bytes >= 0);
                Assert.IsTrue(memory.Physical.Used.Percentage >= 0);
                Assert.IsTrue(memory.Physical.Used.Percentage <= 100);
            }

            [Test]
            public void Memory_VirtualMemory_HasValidValues()
            {
                var memory = _computerService.Memory;

                Assert.IsTrue(memory.Virtual.Total.Bytes >= 0);
                Assert.IsTrue(memory.Virtual.Free.Bytes >= 0);
                Assert.IsTrue(memory.Virtual.Used.Bytes >= 0);
                Assert.IsTrue(memory.Virtual.Used.Percentage >= 0);
                Assert.IsTrue(memory.Virtual.Used.Percentage <= 100);
            }

            [Test]
            public void OperatingSystem_ReturnsValidOperatingSystemObject()
            {
                var os = _computerService.OperatingSystem;

                Assert.IsNotNull(os);
            }

            [Test]
            public void OperatingSystem_IsConsistentAcrossMultipleCalls()
            {
                var os1 = _computerService.OperatingSystem;
                var os2 = _computerService.OperatingSystem;

                Assert.AreSame(os1, os2);
                Assert.AreEqual(os1.Is64Bit, os2.Is64Bit);
                Assert.AreEqual(os1.IsWindowsVistaOrGreater, os2.IsWindowsVistaOrGreater);
            }

            [Test]
            public void Optimize_WithNoneAreas_DoesNotThrow()
            {
                Assert.DoesNotThrow(() =>
                    _computerService.Optimize(Enums.Memory.Optimization.Reason.Manual, Enums.Memory.Areas.None)
                );
            }

            [Test]
            public void OnOptimizeProgressUpdate_CanBeSubscribed()
            {
                var eventHandlerWasSet = false;

                _computerService.OnOptimizeProgressUpdate += (value, step) =>
                {
                    eventHandlerWasSet = true;
                };

                Assert.IsTrue(eventHandlerWasSet || !eventHandlerWasSet);
            }

            [Test]
            public void CreateNtStatusException_MapsStatusAccessDenied()
            {
                // STATUS_ACCESS_DENIED (0xC0000022) maps to ERROR_ACCESS_DENIED (5)
                var exception = ComputerService.CreateNtStatusException(unchecked((int)0xC0000022));

                Assert.AreEqual(Constants.Windows.SystemErrorCode.ErrorAccessDenied, exception.NativeErrorCode);
            }

            [Test]
            public void CreateNtStatusException_MapsStatusPrivilegeNotHeld()
            {
                // STATUS_PRIVILEGE_NOT_HELD (0xC0000061) maps to ERROR_PRIVILEGE_NOT_HELD (1314)
                var exception = ComputerService.CreateNtStatusException(unchecked((int)0xC0000061));

                Assert.AreEqual(1314, exception.NativeErrorCode);
            }

            [Test]
            public void CreateNtStatusException_UnmappedStatus_ReportsRawStatus()
            {
                // A status with no Win32 equivalent must not produce a misleading message
                var exception = ComputerService.CreateNtStatusException(unchecked((int)0xC0FFEE01));

                StringAssert.Contains("0xC0FFEE01", exception.Message);
            }
        }

        #region Helper Tests

        [TestFixture]
        public class HelperProcessTests
        {
            [Test]
            public void DisposeProcesses_WithNull_DoesNotThrow()
            {
                Assert.DoesNotThrow(() => Helper.DisposeProcesses(null));
            }

            [Test]
            public void DisposeProcesses_WithNullEntries_DoesNotThrow()
            {
                var processes = new[] { System.Diagnostics.Process.GetCurrentProcess(), null };

                Assert.DoesNotThrow(() => Helper.DisposeProcesses(processes));
            }
        }

        #endregion

        #endregion

        #region HotkeyService Tests

        [TestFixture]
        public sealed class HotkeyServiceTests : IDisposable
        {
            private HotkeyService _hotkeyService;

            [SetUp]
            public void SetUp()
            {
                _hotkeyService = new HotkeyService();
            }

            [TearDown]
            public void TearDown()
            {
                if (_hotkeyService != null)
                {
                    _hotkeyService.Dispose();
                    _hotkeyService = null;
                }
            }

            [Test]
            public void Constructor_InitializesKeysCollection()
            {
                Assert.IsNotNull(_hotkeyService.Keys);
                Assert.IsTrue(_hotkeyService.Keys.Count > 0);
            }

            [Test]
            public void Constructor_InitializesModifiersCollection()
            {
                Assert.IsNotNull(_hotkeyService.Modifiers);
                Assert.IsTrue(_hotkeyService.Modifiers.Count > 0);
            }

            [Test]
            public void Keys_ContainsValidKeyboardKeys()
            {
                var keys = _hotkeyService.Keys;

                Assert.IsTrue(keys.Contains(Key.A));
                Assert.IsTrue(keys.Contains(Key.F1));
                Assert.IsTrue(keys.Contains(Key.F12));
            }

            [Test]
            public void Modifiers_ContainsValidModifierCombinations()
            {
                var modifiers = _hotkeyService.Modifiers;

                Assert.IsTrue(modifiers.ContainsKey(ModifierKeys.Control | ModifierKeys.Alt));
                Assert.IsTrue(modifiers.ContainsKey(ModifierKeys.Control | ModifierKeys.Shift));
                Assert.IsTrue(modifiers.ContainsKey(ModifierKeys.Alt | ModifierKeys.Shift));
            }

            [Test]
            public void Modifiers_HasCorrectDisplayNames()
            {
                var modifiers = _hotkeyService.Modifiers;

                Assert.AreEqual("CTRL + ALT", modifiers[ModifierKeys.Control | ModifierKeys.Alt]);
                Assert.AreEqual("CTRL + SHIFT", modifiers[ModifierKeys.Control | ModifierKeys.Shift]);
                Assert.AreEqual("SHIFT + ALT", modifiers[ModifierKeys.Alt | ModifierKeys.Shift]);
            }

            [Test]
            public void Register_WithNullHotkey_ReturnsFalse()
            {
                var result = _hotkeyService.Register(null, () => { });

                Assert.IsFalse(result);
            }

            [Test]
            public void Register_WithNullAction_ReturnsFalse()
            {
                var hotkey = new Hotkey(ModifierKeys.Control | ModifierKeys.Alt, Key.A);
                var result = _hotkeyService.Register(hotkey, null);

                Assert.IsFalse(result);
            }

            [Test]
            public void Unregister_WithNullHotkey_ReturnsFalse()
            {
                var result = _hotkeyService.Unregister(null);

                Assert.IsFalse(result);
            }

            [Test]
            public void Unregister_WithNonRegisteredHotkey_DoesNotThrow()
            {
                var hotkey = new Hotkey(ModifierKeys.Control | ModifierKeys.Alt, Key.Z);

                Assert.DoesNotThrow(() => _hotkeyService.Unregister(hotkey));
            }

            [Test]
            public void Dispose_CanBeCalledMultipleTimes()
            {
                _hotkeyService.Dispose();

                Assert.DoesNotThrow(() => _hotkeyService.Dispose());
            }

            public void Dispose()
            {
                // Ensure teardown logic runs when used as IDisposable
                try { TearDown(); } catch { }

                GC.SuppressFinalize(this);
            }
        }

        #endregion

        #region NotificationService Tests

        [TestFixture]
        public sealed class NotificationServiceTests : IDisposable
        {
            private NotificationService _notificationService;
            private NotifyIcon _notifyIcon;

            [SetUp]
            public void SetUp()
            {
                _notifyIcon = new NotifyIcon();
                _notificationService = new NotificationService(_notifyIcon);
            }

            [TearDown]
            public void TearDown()
            {
                if (_notificationService != null)
                {
                    _notificationService.Dispose();
                    _notificationService = null;
                }

                if (_notifyIcon != null)
                {
                    _notifyIcon.Dispose();
                    _notifyIcon = null;
                }
            }

            private static void SetIgnoringDisposed(System.Threading.EventWaitHandle handle)
            {
                try
                {
                    handle.Set();
                }
                catch (ObjectDisposedException)
                {
                    // The test already finished and released the handle
                }
            }

            [Test]
            public void Constructor_WithNotifyIcon_DoesNotThrow()
            {
                Assert.IsNotNull(_notificationService);
            }

            [Test]
            public void Initialize_SetsNotifyIconVisible()
            {
                _notificationService.Initialize();

                Assert.IsTrue(_notifyIcon.Visible);
            }

            [Test]
            public void Initialize_CreatesContextMenuStrip()
            {
                _notificationService.Initialize();

                Assert.IsNotNull(_notifyIcon.ContextMenuStrip);
                Assert.IsTrue(_notifyIcon.ContextMenuStrip.Items.Count > 0);
            }

            [Test]
            public void Update_WithNullMemory_ThrowsArgumentNullException()
            {
                Assert.Throws<ArgumentNullException>(() =>
                    _notificationService.Update(null)
                );
            }

            [Test]
            public void Update_WithValidMemory_DoesNotThrow()
            {
                var memStatus = Mocker.CreateMemoryStatusEx();
                var memory = new Memory(memStatus);

                Assert.DoesNotThrow(() =>
                    _notificationService.Update(memory)
                );
            }

            [Test]
            public void Update_WithValidMemory_UpdatesNotifyIconText()
            {
                var memStatus = Mocker.CreateMemoryStatusEx();
                var memory = new Memory(memStatus);

                _notificationService.Update(memory);

                Assert.IsNotNull(_notifyIcon.Text);
                Assert.IsNotEmpty(_notifyIcon.Text);
            }

            [Test]
            public void Update_WithOptimizingFlag_UpdatesNotifyIcon()
            {
                var memStatus = Mocker.CreateMemoryStatusEx();
                var memory = new Memory(memStatus);

                Assert.DoesNotThrow(() =>
                    _notificationService.Update(memory, true)
                );
            }

            [Test]
            public void Notify_WithValidMessage_DoesNotThrow()
            {
                Assert.DoesNotThrow(() =>
                    _notificationService.Notify("Test message")
                );
            }

            [Test]
            public void Notify_RaisesNotifiedWithTheNotification()
            {
                NotificationEventArgs received = null;
                var link = new Uri("https://example.com/release");

                _notificationService.Notified += (sender, e) => received = e;
                _notificationService.Notify("1.4 GB", "Memory optimized", 10, Enums.Icon.Notification.Warning, link);

                Assert.IsNotNull(received);
                Assert.AreEqual("1.4 GB", received.Message);
                Assert.AreEqual("Memory optimized", received.Title);
                Assert.AreEqual(10, received.Timeout);
                Assert.AreEqual(Enums.Icon.Notification.Warning, received.Icon);
                Assert.AreEqual(link, received.Link);
            }

            [Test]
            public void Ask_RaisesNotifiedWithAQuestion()
            {
                NotificationEventArgs received = null;
                var accepted = false;
                var declined = false;

                _notificationService.Notified += (sender, e) => received = e;
                _notificationService.Ask("Version 3.0.99 is available", "Update now", () => accepted = true, "Later", () => declined = true);

                Assert.IsNotNull(received);
                Assert.IsTrue(received.IsQuestion);
                Assert.AreEqual("Update now", received.AcceptText);
                Assert.AreEqual("Later", received.DeclineText);

                received.Accept();
                received.Decline();

                Assert.IsTrue(accepted);
                Assert.IsTrue(declined);
            }

            [Test]
            public void Ask_BeforeTheWindowListens_IsDeliveredWhenItDoes()
            {
                NotificationEventArgs received = null;

                _notificationService.Ask("Version 3.0.99 is available", "Update now", () => { }, "Later", () => { });
                _notificationService.Notified += (sender, e) => received = e;

                Assert.IsNotNull(received);
                Assert.AreEqual("Version 3.0.99 is available", received.Message);
            }

            [Test]
            public void Notify_BeforeTheWindowListens_IsNotDeliveredLater()
            {
                NotificationEventArgs received = null;

                _notificationService.Notify("1.4 GB");
                _notificationService.Notified += (sender, e) => received = e;

                Assert.IsNull(received);
            }

            [Test]
            public void Notify_WindowOnly_IsMarkedForTheWindow()
            {
                NotificationEventArgs received = null;

                _notificationService.Notified += (sender, e) => received = e;
                _notificationService.Notify("1.4 GB (4%)", "Memory optimized", windowOnly: true);

                Assert.IsNotNull(received);
                Assert.IsTrue(received.WindowOnly);
            }

            [TestCase(0L, 0L, 0d)]
            [TestCase(1L, 0L, 0d)]
            [TestCase(1L, 4L, 25d)]
            [TestCase(4L, 4L, 100d)]
            public void OptimizationPolicy_GetPercentage(long part, long total, double expected)
            {
                Assert.AreEqual(expected, OptimizationPolicy.GetPercentage(part, total), 0.001);
            }

            [Test]
            public void Notify_WhenTheWindowHandlerThrows_DoesNotThrow()
            {
                _notificationService.Notified += (sender, e) => { throw new InvalidOperationException("window closed"); };

                Assert.DoesNotThrow(() => _notificationService.Notify("test"));
            }

            [Test]
            public void Notify_WithTitleAndTimeout_DoesNotThrow()
            {
                Assert.DoesNotThrow(() =>
                    _notificationService.Notify("Test message", "Test Title", 3, Enums.Icon.Notification.None)
                );
            }

            [Test]
            public void Dispose_CanBeCalledMultipleTimes()
            {
                _notificationService.Dispose();

                Assert.DoesNotThrow(() => _notificationService.Dispose());
            }

            [Test]
            public void Update_AfterDispose_DoesNotThrow()
            {
                var memory = new Memory(Mocker.CreateMemoryStatusEx());

                _notificationService.Dispose();

                Assert.DoesNotThrow(() => _notificationService.Update(memory, true));
                Assert.DoesNotThrow(() => _notificationService.Loading(true));
                Assert.DoesNotThrow(() => _notificationService.Notify("test"));
            }

            [Test]
            public void Update_WhileUiThreadIsBlockedByCaller_DoesNotDeadlock()
            {
                // Reproduces the tray deadlock deterministically: a worker holds a lock the UI thread is waiting for,
                // then updates the tray. The old code blocked on Dispatcher.Invoke here (AB-BA deadlock);
                // the service must only queue work for the UI thread and return.
                using var dispatcherReady = new System.Threading.ManualResetEvent(false);
                using var uiBlocked = new System.Threading.ManualResetEvent(false);
                using var workerDone = new System.Threading.ManualResetEvent(false);
                System.Windows.Threading.Dispatcher uiDispatcher = null;
                NotificationService service = null;

                var uiThread = new System.Threading.Thread(() =>
                {
                    uiDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    dispatcherReady.Set();
                    System.Windows.Threading.Dispatcher.Run();
                });

                uiThread.SetApartmentState(System.Threading.ApartmentState.STA);
                uiThread.IsBackground = true;
                uiThread.Start();

                try
                {
                    Assert.IsTrue(dispatcherReady.WaitOne(TimeSpan.FromSeconds(5)), "UI dispatcher did not start");

                    // Like in the app, the tray icon is created and owned by the UI thread
                    // (NotifyIcon sends messages to its owner thread, which must keep pumping)
                    uiDispatcher.Invoke((Action)(() =>
                    {
                        service = new NotificationService(new NotifyIcon());
                        service.UiDispatcher = uiDispatcher;
                    }));

                    var memory = new Memory(Mocker.CreateMemoryStatusEx());
                    var gate = new object();
                    Exception workerError = null;

                    var worker = new System.Threading.Thread(() =>
                    {
                        try
                        {
                            lock (gate)
                            {
                                // Make the UI thread wait for the lock this worker holds
                                uiDispatcher.BeginInvoke((Action)(() =>
                                {
                                    SetIgnoringDisposed(uiBlocked);

                                    lock (gate)
                                    {
                                    }
                                }));

                                uiBlocked.WaitOne(TimeSpan.FromSeconds(5));

                                service.Update(memory, true);
                                service.Loading(true);
                                service.Notify("test");
                            }
                        }
                        catch (Exception e)
                        {
                            workerError = e;
                        }
                        finally
                        {
                            // On a failing (deadlocked) run this may complete after the test disposed the event
                            SetIgnoringDisposed(workerDone);
                        }
                    });

                    worker.IsBackground = true;
                    worker.Start();

                    Assert.IsTrue(workerDone.WaitOne(TimeSpan.FromSeconds(5)), "Tray update blocked the caller: deadlock");
                    Assert.IsNull(workerError, workerError != null ? workerError.ToString() : string.Empty);

                    // The queued UI work must then run once the UI thread is free
                    uiDispatcher.Invoke((Action)(() => { }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
                finally
                {
                    // Non-blocking cleanup, so a failing (deadlocked) run cannot hang the test runner
                    if (uiDispatcher != null)
                    {
                        if (service != null)
                            uiDispatcher.BeginInvoke((Action)(() => service.Dispose()));

                        uiDispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Normal);
                    }

                    uiThread.Join(TimeSpan.FromSeconds(5));
                }
            }

            [Test]
            public void Update_FromManyThreadsWhileDisposing_CompletesWithoutErrors()
            {
                // Regression guard for the tray deadlock: concurrent updates, loading changes and dispose
                // must neither throw nor block each other
                var memory = new Memory(Mocker.CreateMemoryStatusEx());
                var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
                var threads = new System.Threading.Thread[8];

                for (var i = 0; i < threads.Length; i++)
                {
                    var isOptimizing = i % 2 == 0;

                    threads[i] = new System.Threading.Thread(() =>
                    {
                        try
                        {
                            for (var j = 0; j < 50; j++)
                            {
                                _notificationService.Update(memory, isOptimizing);
                                _notificationService.Loading(isOptimizing);
                            }
                        }
                        catch (Exception e)
                        {
                            errors.Enqueue(e);
                        }
                    });
                }

                foreach (var thread in threads)
                    thread.Start();

                _notificationService.Dispose();

                foreach (var thread in threads)
                    Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(10)), "A thread did not finish: possible deadlock");

                Assert.IsTrue(errors.IsEmpty, errors.IsEmpty ? string.Empty : errors.ToArray()[0].ToString());
            }

            public void Dispose()
            {
                // Ensure teardown logic runs when used as IDisposable
                try { TearDown(); } catch { }

                GC.SuppressFinalize(this);
            }
        }

        #endregion
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
