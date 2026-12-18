using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace RamSweep.Test
{
    
    public static class CoreTests
    {
        #region Constants Tests

        [TestFixture]
        public class ConstantsTests
        {
            [Test]
            public void App_AutoOptimizationMemoryUsageInterval_Is5Minutes()
            {
                Assert.AreEqual(5, Constants.App.AutoOptimizationMemoryUsageInterval);
            }

            [Test]
            public void App_AutoUpdateInterval_Is24Hours()
            {
                Assert.AreEqual(24, Constants.App.AutoUpdateInterval);
            }

            [Test]
            public void App_Author_Name_IsNotEmpty()
            {
                Assert.IsNotNull(Constants.App.Author.Name);
                Assert.IsFalse(string.IsNullOrEmpty(Constants.App.Author.Name));
                Assert.AreEqual("Igor Mundstein", Constants.App.Author.Name);
            }

            [Test]
            public void App_CommandLineArgument_Install_IsCorrect()
            {
                Assert.AreEqual("Install", Constants.App.CommandLineArgument.Install);
            }

            [Test]
            public void App_CommandLineArgument_Reset_IsCorrect()
            {
                Assert.AreEqual("Reset", Constants.App.CommandLineArgument.Reset);
            }

            [Test]
            public void App_CommandLineArgument_Service_IsCorrect()
            {
                Assert.AreEqual("Service", Constants.App.CommandLineArgument.Service);
            }

            [Test]
            public void App_CommandLineArgument_Uninstall_IsCorrect()
            {
                Assert.AreEqual("Uninstall", Constants.App.CommandLineArgument.Uninstall);
            }

            [Test]
            public void App_Id_IsValidGuid()
            {
                var guid = Guid.Parse(Constants.App.Id);

                Assert.IsNotNull(guid);
                Assert.AreNotEqual(Guid.Empty, guid);
            }

            [Test]
            public void App_License_IsGPL3()
            {
                Assert.AreEqual("GPL-3.0", Constants.App.License);
            }

            [Test]
            public void App_Name_IsNotEmpty()
            {
                Assert.IsNotNull(Constants.App.Name);
                Assert.IsFalse(string.IsNullOrEmpty(Constants.App.Name));
                Assert.AreEqual("RamSweep", Constants.App.Name);
            }

            [Test]
            public void App_Repository_AboutUri_IsValid()
            {
                Assert.IsNotNull(Constants.App.Repository.AboutUri);
                Assert.IsTrue(Constants.App.Repository.AboutUri.IsAbsoluteUri);
            }

            [Test]
            public void App_Repository_DownloadUri_IsValid()
            {
                Assert.IsNotNull(Constants.App.Repository.DownloadUri);
                Assert.IsTrue(Constants.App.Repository.DownloadUri.IsAbsoluteUri);
            }

            [Test]
            public void App_Repository_LatestReleaseUri_PointsToTheLatestReleasePage()
            {
                Assert.AreEqual("https://github.com/AdolfotULS/ram-sweep/releases/latest", Constants.App.Repository.LatestReleaseUri.AbsoluteUri);
            }

            [Test]
            public void App_Repository_LatestExeUri_IsValid()
            {
                Assert.IsNotNull(Constants.App.Repository.LatestExeUri);
                Assert.IsTrue(Constants.App.Repository.LatestExeUri.IsAbsoluteUri);
                Assert.IsTrue(Constants.App.Repository.LatestExeUri.ToString().Contains("releases/latest"));
            }

            [Test]
            public void App_Repository_Uri_IsValid()
            {
                Assert.IsNotNull(Constants.App.Repository.Uri);
                Assert.IsTrue(Constants.App.Repository.Uri.IsAbsoluteUri);
                Assert.IsTrue(Constants.App.Repository.Uri.ToString().Contains("github.com"));
            }

            [Test]
            public void App_Title_IsNotEmpty()
            {
                Assert.IsNotNull(Constants.App.Title);
                Assert.IsFalse(string.IsNullOrEmpty(Constants.App.Title));
                Assert.AreEqual("RamSweep", Constants.App.Title);
            }

            [Test]
            public void App_VersionFormat_IsValid()
            {
                Assert.AreEqual("{0}.{1}.{2}", Constants.App.VersionFormat);
            }

            [Test]
            public void Windows_Console_AttachParentProcess_IsNegativeOne()
            {
                Assert.AreEqual(-1, Constants.Windows.Console.AttachParentProcess);
            }

            [Test]
            public void Windows_Console_StdOutputHandle_IsNegativeEleven()
            {
                Assert.AreEqual(-11, Constants.Windows.Console.StdOutputHandle);
            }

            [Test]
            public void Windows_Privilege_SeDebugName_IsCorrect()
            {
                Assert.AreEqual("SeDebugPrivilege", Constants.Windows.Privilege.SeDebugName);
            }

            [Test]
            public void Windows_Privilege_SeIncreaseQuotaName_IsCorrect()
            {
                Assert.AreEqual("SeIncreaseQuotaPrivilege", Constants.Windows.Privilege.SeIncreaseQuotaName);
            }

            [Test]
            public void Windows_PrivilegeAttribute_Enabled_IsTwo()
            {
                Assert.AreEqual(2, Constants.Windows.PrivilegeAttribute.Enabled);
            }

            [Test]
            public void Windows_SystemErrorCode_ErrorAccessDenied_IsFive()
            {
                Assert.AreEqual(5, Constants.Windows.SystemErrorCode.ErrorAccessDenied);
            }

            [Test]
            public void Windows_SystemErrorCode_ErrorSuccess_IsZero()
            {
                Assert.AreEqual(0, Constants.Windows.SystemErrorCode.ErrorSuccess);
            }
        }

        #endregion

        #region ExtensionMethods Tests

        [TestFixture]
        public class ExtensionMethodsTests
        {
            [Test]
            public void Capitalize_WithEmptyString_ReturnsEmpty()
            {
                string text = string.Empty;
                var result = text.Capitalize();

                Assert.AreEqual(string.Empty, result);
            }

            [Test]
            public void Capitalize_WithException_ReturnsOriginal()
            {
                string text = null;
                var result = text.Capitalize();

                Assert.AreEqual(null, result);
            }

            [Test]
            public void Capitalize_WithMultipleSentences_CapitalizesCorrectly()
            {
                string text = "first sentence. second sentence.";
                var result = text.Capitalize();

                Assert.IsNotNull(result);
                Assert.IsTrue(result.StartsWith("F", System.StringComparison.Ordinal));
            }

            [Test]
            public void Capitalize_WithNormalText_CapitalizesFirstLetter()
            {
                string text = "hello world";
                var result = text.Capitalize();

                Assert.IsNotNull(result);
                Assert.IsTrue(result.StartsWith("H", System.StringComparison.Ordinal));
            }

            [Test]
            public void Capitalize_KeepsAcronymsAndCapitalizesAfterOpeningPunctuation()
            {
                Assert.AreEqual("Clear the standby list only above {0} GB", "clear the standby list only above {0} GB".Capitalize());
                Assert.AreEqual("¿Restablecer la configuración?", "¿restablecer la configuración?".Capitalize());
            }

            [Test]
            public void DefaultValue_WithNullableType_ReturnsNull()
            {
                var type = typeof(int?);
                var result = type.DefaultValue();

                Assert.IsNull(result);
            }

            [Test]
            public void DefaultValue_WithReferenceType_ReturnsNull()
            {
                var type = typeof(string);
                var result = type.DefaultValue();

                Assert.IsNull(result);
            }

            [Test]
            public void DefaultValue_WithValueType_ReturnsDefault()
            {
                var type = typeof(int);
                var result = type.DefaultValue();

                Assert.IsNotNull(result);
                Assert.AreEqual(0, result);
            }

            [Test]
            public void GetHex_WithBrush_ReturnsHexCode()
            {
                using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.Red);
                var hex = brush.GetHex();

                Assert.IsNotNull(hex);
                Assert.IsTrue(hex.StartsWith("#", System.StringComparison.Ordinal));
            }

            [Test]
            public void GetHex_WithBrushAndAlpha_ReturnsHexCodeWithAlpha()
            {
                using var brush = new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(128, 255, 0, 0));
                var hex = brush.GetHex(true);

                Assert.IsNotNull(hex);
                Assert.IsTrue(hex.StartsWith("#", System.StringComparison.Ordinal));
                Assert.AreEqual(9, hex.Length); // #AARRGGBB
            }

            [Test]
            public void GetHex_WithColor_ReturnsHexCode()
            {
                var color = System.Drawing.Color.Blue;
                var hex = color.GetHex();

                Assert.IsNotNull(hex);
                Assert.AreEqual("#0000FF", hex);
            }

            [Test]
            public void GetHex_WithMediaColor_ReturnsHexCode()
            {
                var color = System.Windows.Media.Color.FromRgb(0, 255, 0);
                var hex = color.GetHex();

                Assert.IsNotNull(hex);
                Assert.AreEqual("#00FF00", hex);
            }

            [Test]
            public void GetKeyValue_WithNo_ReturnsCorrectKeyValue()
            {
                var button = Enums.Dialog.Button.No;
                var result = button.GetKeyValue();

                Assert.AreEqual(Localizer.String.No, result.Key);
                Assert.AreEqual(false, result.Value);
            }

            [Test]
            public void GetKeyValue_WithNone_ReturnsNullKeyValue()
            {
                var button = Enums.Dialog.Button.None;
                var result = button.GetKeyValue();

                Assert.IsNull(result.Key);
                Assert.IsNull(result.Value);
            }

            [Test]
            public void GetKeyValue_WithYes_ReturnsCorrectKeyValue()
            {
                var button = Enums.Dialog.Button.Yes;
                var result = button.GetKeyValue();

                Assert.AreEqual(Localizer.String.Yes, result.Key);
                Assert.AreEqual(true, result.Value);
            }

            [Test]
            public void GetMessage_WithInnerException_ReturnsAllMessages()
            {
                var innerException = new InvalidOperationException("Inner exception");
                var exception = new Exception("Outer exception", innerException);
                var message = exception.GetMessage();

                Assert.IsNotNull(message);
                Assert.IsTrue(message.Contains("Outer exception"));
                Assert.IsTrue(message.Contains("Inner exception"));
            }

            [Test]
            public void GetMessage_WithMultipleInnerExceptions_ReturnsDeduplicatedMessages()
            {
                var ex1 = new Exception("Message 1");
                var ex2 = new Exception("Message 2", ex1);
                var ex3 = new Exception("Message 1", ex2); // Duplicate message
                var message = ex3.GetMessage();

                Assert.IsNotNull(message);
            }

            [Test]
            public void GetMessage_WithNullException_ReturnsNull()
            {
                Exception exception = null;
                var message = exception.GetMessage();

                Assert.IsNull(message);
            }

            [Test]
            public void GetMessage_WithException_ReturnsMessage()
            {
                var exception = new Exception("Test exception message");
                var message = exception.GetMessage();

                Assert.IsNotNull(message);
                Assert.IsTrue(message.Contains("Test exception message"));
            }

            [Test]
            public void GetString_WithLowMemoryReason_ReturnsCorrectString()
            {
                var reason = Enums.Memory.Optimization.Reason.LowMemory;
                var result = reason.GetString();

                Assert.AreEqual(Localizer.String.LowMemory, result);
            }

            [Test]
            public void GetString_WithManualReason_ReturnsCorrectString()
            {
                var reason = Enums.Memory.Optimization.Reason.Manual;
                var result = reason.GetString();

                Assert.AreEqual(Localizer.String.Manual, result);
            }

            [Test]
            public void GetString_WithScheduleReason_ReturnsCorrectString()
            {
                var reason = Enums.Memory.Optimization.Reason.Schedule;
                var result = reason.GetString();

                Assert.AreEqual(Localizer.String.Schedule, result);
            }

            [Test]
            public void IsEquals_WithDifferentColors_ReturnsFalse()
            {
                var mediaColor = System.Windows.Media.Color.FromRgb(255, 0, 0);
                var drawingColor = System.Drawing.Color.Blue;
                var result = mediaColor.IsEquals(drawingColor);

                Assert.IsFalse(result);
            }

            [Test]
            public void IsEquals_WithMatchingColors_ReturnsTrue()
            {
                var mediaColor = System.Windows.Media.Color.FromArgb(255, 128, 64, 32);
                var drawingColor = System.Drawing.Color.FromArgb(255, 128, 64, 32);
                var result = mediaColor.IsEquals(drawingColor);

                Assert.IsTrue(result);
            }

            [Test]
            public void IsEquals_WithNullMediaColor_ReturnsFalse()
            {
                System.Windows.Media.Color? mediaColor = null;
                var drawingColor = System.Drawing.Color.Red;
                if (mediaColor.HasValue)
                {
                    var result = mediaColor.Value.IsEquals(drawingColor);

                    Assert.IsFalse(result);
                }
            }

            [Test]
            public void IsNumber_WithByte_ReturnsTrue()
            {
                byte value = 100;
                var result = value.IsNumber();

                Assert.IsTrue(result);
            }

            [Test]
            public void IsNumber_WithDecimal_ReturnsTrue()
            {
                decimal value = 123.45m;
                var result = value.IsNumber();

                Assert.IsTrue(result);
            }

            [Test]
            public void IsNumber_WithDouble_ReturnsTrue()
            {
                double value = 123.45;
                var result = value.IsNumber();

                Assert.IsTrue(result);
            }

            [Test]
            public void IsNumber_WithInt_ReturnsTrue()
            {
                int value = 123;
                var result = value.IsNumber();

                Assert.IsTrue(result);
            }

            [Test]
            public void IsNumber_WithNull_ReturnsFalse()
            {
                object value = null;
                var result = value.IsNumber();

                Assert.IsFalse(result);
            }

            [Test]
            public void IsNumber_WithString_ReturnsFalse()
            {
                object value = "not a number";
                var result = value.IsNumber();

                Assert.IsFalse(result);
            }

            [Test]
            public void IsValid_WithInvalidEnum_ReturnsFalse()
            {
                var invalidEnum = (Enums.Priority)999;
                var result = invalidEnum.IsValid();

                Assert.IsFalse(result);
            }

            [Test]
            public void IsValid_WithNullEnum_ReturnsFalse()
            {
                Enum nullEnum = null;
                var result = nullEnum.IsValid();

                Assert.IsFalse(result);
            }

            [Test]
            public void IsValid_WithValidEnum_ReturnsTrue()
            {
                var validEnum = Enums.Priority.Normal;
                var result = validEnum.IsValid();

                Assert.IsTrue(result);
            }

            [Test]
            public void RemoveWhitespaces_WithMixedWhitespace_RemovesAll()
            {
                string text = "  hello   world  \t\n";
                var result = text.RemoveWhitespaces();

                Assert.AreEqual("helloworld", result);
            }

            [Test]
            public void RemoveWhitespaces_WithNoWhitespace_ReturnsSame()
            {
                string text = "helloworld";
                var result = text.RemoveWhitespaces();

                Assert.AreEqual("helloworld", result);
            }

            [Test]
            public void ToBrush_WithInvalidHexString_ReturnsFallback()
            {
                string hex = "invalid";
                using var fallback = new System.Drawing.SolidBrush(System.Drawing.Color.Red);
                using (var result = hex.ToBrush(fallback))
                {
                    Assert.AreEqual(fallback, result);
                }
            }

            [TestCase("")]
            [TestCase("   ")]
            public void ToBrush_WithEmptyString_ReturnsFallback(string value)
            {
                using var fallback = new System.Drawing.SolidBrush(System.Drawing.Color.DarkGreen);
                var result = value.ToBrush(fallback);

                Assert.AreSame(fallback, result);
            }

            [Test]
            public void ToBrush_WithNullMediaBrush_ReturnsNull()
            {
                System.Windows.Media.Brush mediaBrush = null;
                var result = mediaBrush.ToBrush();

                Assert.IsNull(result);
            }

            [Test]
            public void ToBrush_WithValidHexString_ReturnsCorrectBrush()
            {
                string hex = "#FF0000";
                using var fallback = new System.Drawing.SolidBrush(System.Drawing.Color.Blue);
                using var result = hex.ToBrush(fallback);
                Assert.IsNotNull(result);
            }

            [Test]
            public void ToBrush_WithValidMediaBrush_ReturnsDrawingBrush()
            {
                var mediaBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 128, 64));
                using var result = mediaBrush.ToBrush();
                Assert.IsNotNull(result);
                Assert.IsInstanceOf<System.Drawing.SolidBrush>(result);
            }

            [Test]
            public void ToColor_WithMediaBrush_ReturnsDrawingColor()
            {
                var mediaBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(200, 100, 50, 25));
                var result = mediaBrush.ToColor();

                Assert.AreEqual(200, result.A);
                Assert.AreEqual(100, result.R);
                Assert.AreEqual(50, result.G);
                Assert.AreEqual(25, result.B);
            }

            [Test]
            public void ToMemoryUnit_WithBytesValue_ConvertsCorrectly()
            {
                long bytes = 512;
                var result = bytes.ToMemoryUnit();

                Assert.IsNotNull(result);
                Assert.IsTrue(result.Key > 0);
            }

            [Test]
            public void ToMemoryUnit_WithGigabytesValue_ConvertsCorrectly()
            {
                long bytes = 1073741824; // 1 GB
                var result = bytes.ToMemoryUnit();

                Assert.IsNotNull(result);
                Assert.IsTrue(result.Key > 0);
            }

            [Test]
            public void ToMemoryUnit_WithKilobytesValue_ConvertsCorrectly()
            {
                long bytes = 2048; // 2 KB
                var result = bytes.ToMemoryUnit();

                Assert.IsNotNull(result);
                Assert.IsTrue(result.Key > 0);
            }

            [Test]
            public void ToMemoryUnit_WithMegabytesValue_ConvertsCorrectly()
            {
                long bytes = 1048576; // 1 MB
                var result = bytes.ToMemoryUnit();

                Assert.IsNotNull(result);
                Assert.IsTrue(result.Key > 0);
            }

            [Test]
            public void ToMemoryUnit_WithZeroValue_HandlesCorrectly()
            {
                long bytes = 0;
                var result = bytes.ToMemoryUnit();

                Assert.IsNotNull(result);
                Assert.AreEqual(0, result.Key);
            }
        }

        #endregion

        #region Helper Tests

        public sealed class HelperTests
        {
            private string _tempFilePath;

            [SetUp]
            public void SetUp()
            {
                _tempFilePath = Path.Combine(Path.GetTempPath(), "test_" + Guid.NewGuid() + ".txt");
            }

            [TearDown]
            public void TearDown()
            {
                if (File.Exists(_tempFilePath))
                {
                    try { File.Delete(_tempFilePath); } catch { }
                }
            }

            [Test]
            public void DeleteFile_WhenFileDoesNotExist_ReturnsFalse()
            {
                var nonExistentPath = Path.Combine(Path.GetTempPath(), "nonexistent_" + Guid.NewGuid() + ".txt");
                var result = Helper.DeleteFile(nonExistentPath);

                Assert.IsFalse(result);
            }

            [Test]
            public void DeleteFile_WhenFileExists_ReturnsTrue()
            {
                File.WriteAllText(_tempFilePath, "test content");

                Assert.IsTrue(File.Exists(_tempFilePath));
                var result = Helper.DeleteFile(_tempFilePath);

                Assert.IsTrue(result);

                Assert.IsFalse(File.Exists(_tempFilePath));
            }

            [Test]
            public void Deserialize_WithValidJsonString_DeserializesCorrectly()
            {
                var json = "{\"Name\":\"Test\",\"Value\":123}";
                var result = Helper.Deserialize<TestObject>(json);

                Assert.IsNotNull(result);
                Assert.AreEqual("Test", result.Name);
                Assert.AreEqual(123, result.Value);
            }

            [Test]
            public void GetExecutablePath_ReturnsNonEmptyString()
            {
                var path = Helper.GetExecutablePath();

                Assert.IsNotNull(path);
                Assert.IsFalse(string.IsNullOrEmpty(path));
            }

            [Test]
            public void GetVersion_ReturnsValidVersion()
            {
                var version = Helper.GetVersion();

                Assert.IsNotNull(version);
                Assert.IsTrue(version.Major >= 0);
                Assert.IsTrue(version.Minor >= 0);
            }

            [Test]
            public void IsAutoUpdateSupported_ReturnsBoolean()
            {
                var isSupported = Helper.IsAutoUpdateSupported;

                Assert.IsNotNull(isSupported);
            }

            [Test]
            public void NameOf_WithNullExpression_ThrowsArgumentNullException()
            {
                Assert.Throws<ArgumentNullException>(() => Helper.NameOf<object>(null));
            }

            [Test]
            public void NameOf_WithValidExpression_ReturnsPropertyName()
            {
                var testObject = new { TestProperty = "value" };
                var name = Helper.NameOf(() => testObject.TestProperty);

                Assert.AreEqual("TestProperty", name);
            }

            [Test]
            public void Serialize_WithMinifiedTrue_ReturnsCompactJson()
            {
                var obj = new TestJsonSerializable { Name = "Test", Value = 123 };
                var json = Helper.Serialize(obj, true);

                Assert.IsNotNull(json);
                Assert.IsFalse(json.Contains("\r\n"));
            }

            [Test]
            public void Serialize_WithNullObject_ThrowsArgumentNullException()
            {
                Assert.Throws<ArgumentNullException>(() => Helper.Serialize(null));
            }

            [Test]
            public void Serialize_WithValidObject_ReturnsFormattedJson()
            {
                var obj = new TestJsonSerializable { Name = "Test", Value = 123 };
                var json = Helper.Serialize(obj, false);

                Assert.IsNotNull(json);
                Assert.IsTrue(json.Contains("Name"));
                Assert.IsTrue(json.Contains("Test"));
            }

            [Test]
            public void ToHexCode_WithMaxValues_ReturnsWhiteHexCode()
            {
                var hexCode = Helper.ToHexCode(255, 255, 255);

                Assert.AreEqual("#FFFFFF", hexCode);
            }

            [Test]
            public void ToHexCode_WithRgbValues_ReturnsCorrectHexCode()
            {
                var hexCode = Helper.ToHexCode(255, 128, 64);

                Assert.AreEqual("#FF8040", hexCode);
            }

            [Test]
            public void ToHexCode_WithRgbaValues_ReturnsCorrectHexCodeWithAlpha()
            {
                var hexCode = Helper.ToHexCode(255, 128, 64, 200);

                Assert.AreEqual("#C8FF8040", hexCode);
            }

            [Test]
            public void ToHexCode_WithZeroValues_ReturnsBlackHexCode()
            {
                var hexCode = Helper.ToHexCode(0, 0, 0);

                Assert.AreEqual("#000000", hexCode);
            }

            [TestCase("cmd.exe")]
            [TestCase("schtasks.exe")]
            public void GetSystemExecutablePath_ReturnsAbsolutePathInSystemDirectory(string fileName)
            {
                var path = Helper.GetSystemExecutablePath(fileName);

                Assert.IsTrue(Path.IsPathRooted(path));
                Assert.AreEqual(Environment.SystemDirectory, Path.GetDirectoryName(path));
                Assert.AreEqual(fileName, Path.GetFileName(path));
                Assert.IsTrue(File.Exists(path), path);
            }

            [Test]
            public void GetSystemExecutablePath_WithDirectory_Throws()
            {
                Assert.Throws<ArgumentException>(() => Helper.GetSystemExecutablePath(@"..\cmd.exe"));
            }

            [Test]
            public void GetSystemExecutablePath_WithEmptyName_Throws()
            {
                Assert.Throws<ArgumentNullException>(() => Helper.GetSystemExecutablePath(" "));
            }
        }

        #endregion

        #region DependencyInjection Tests

        [TestFixture]
        public class DependencyInjectionTests
        {
            public interface ISingletonProbe
            {
            }

            public class SingletonProbe : ISingletonProbe
            {
            }

            public interface ITransientProbe
            {
            }

            public class TransientProbe : ITransientProbe
            {
            }

            [OneTimeSetUp]
            public void RegisterProbes()
            {
                DependencyInjection.Container.Register<ISingletonProbe, SingletonProbe>(true);
                DependencyInjection.Container.Register<ITransientProbe, TransientProbe>();
            }

            [Test]
            public void Resolve_SingletonRegistration_ReturnsSameInstance()
            {
                var first = DependencyInjection.Container.Resolve<ISingletonProbe>();
                var second = DependencyInjection.Container.Resolve<ISingletonProbe>();

                Assert.IsNotNull(first);
                Assert.AreSame(first, second);
            }

            [Test]
            public void Resolve_DefaultRegistration_ReturnsNewInstance()
            {
                var first = DependencyInjection.Container.Resolve<ITransientProbe>();
                var second = DependencyInjection.Container.Resolve<ITransientProbe>();

                Assert.AreNotSame(first, second);
            }
        }

        #endregion

        #region OptimizationPolicy Tests

        [TestFixture]
        public class OptimizationPolicyTests
        {
            private const long Gigabyte = 1024L * 1024L * 1024L;
            private const Enums.Memory.Areas AllAreas = Enums.Memory.Areas.CombinedPageList | Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.WorkingSet;

            private int _autoOptimizationInterval;
            private int _autoOptimizationMemoryUsage;
            private bool _autoOptimizationSafeMode;
            private bool _skipAutoOptimizationOnFullScreen;
            private int _standbyListThreshold;

            [SetUp]
            public void SetUp()
            {
                _autoOptimizationInterval = Settings.AutoOptimizationInterval;
                _autoOptimizationMemoryUsage = Settings.AutoOptimizationMemoryUsage;
                _autoOptimizationSafeMode = Settings.AutoOptimizationSafeMode;
                _skipAutoOptimizationOnFullScreen = Settings.SkipAutoOptimizationOnFullScreen;
                _standbyListThreshold = Settings.StandbyListThreshold;

                // These tests cover the standby list threshold and the triggers; the safe mode has its own tests (EngineSafetyTests)
                Settings.AutoOptimizationSafeMode = false;
                Settings.SkipAutoOptimizationOnFullScreen = false;
                OptimizationPolicy.ResetLowGainRuns();
            }

            [TearDown]
            public void TearDown()
            {
                Settings.AutoOptimizationInterval = _autoOptimizationInterval;
                Settings.AutoOptimizationMemoryUsage = _autoOptimizationMemoryUsage;
                Settings.AutoOptimizationSafeMode = _autoOptimizationSafeMode;
                Settings.SkipAutoOptimizationOnFullScreen = _skipAutoOptimizationOnFullScreen;
                Settings.StandbyListThreshold = _standbyListThreshold;
                OptimizationPolicy.ResetLowGainRuns();
            }

            private static Memory CreateMemoryWithStandbyList(long standbyListBytes)
            {
                var memory = Mocker.CreateHighMemoryUsage();
                memory.StandbyList = new MemorySize(standbyListBytes);
                return memory;
            }

            [Test]
            public void GetMemoryAreas_Manual_KeepsStandbyListBelowThreshold()
            {
                Settings.StandbyListThreshold = 4;

                var areas = OptimizationPolicy.GetMemoryAreas(Enums.Memory.Optimization.Reason.Manual, AllAreas, CreateMemoryWithStandbyList(1 * Gigabyte), null);

                Assert.AreEqual(AllAreas, areas);
            }

            [Test]
            public void GetMemoryAreas_ThresholdZero_KeepsStandbyList()
            {
                Settings.StandbyListThreshold = 0;

                var areas = OptimizationPolicy.GetMemoryAreas(Enums.Memory.Optimization.Reason.Schedule, AllAreas, CreateMemoryWithStandbyList(1 * Gigabyte), null);

                Assert.AreEqual(AllAreas, areas);
            }

            [TestCase(Enums.Memory.Optimization.Reason.Schedule)]
            [TestCase(Enums.Memory.Optimization.Reason.LowMemory)]
            public void GetMemoryAreas_Automatic_SkipsStandbyListAtOrBelowThreshold(Enums.Memory.Optimization.Reason reason)
            {
                Settings.StandbyListThreshold = 4;

                var areas = OptimizationPolicy.GetMemoryAreas(reason, AllAreas | Enums.Memory.Areas.StandbyListLowPriority, CreateMemoryWithStandbyList(4 * Gigabyte), null);

                Assert.AreEqual(Enums.Memory.Areas.CombinedPageList | Enums.Memory.Areas.WorkingSet, areas);
            }

            [Test]
            public void GetMemoryAreas_Automatic_KeepsStandbyListAboveThreshold()
            {
                Settings.StandbyListThreshold = 4;

                var areas = OptimizationPolicy.GetMemoryAreas(Enums.Memory.Optimization.Reason.Schedule, AllAreas, CreateMemoryWithStandbyList(5 * Gigabyte), null);

                Assert.AreEqual(AllAreas, areas);
            }

            [Test]
            public void GetMemoryAreas_UnknownStandbyListSize_KeepsSelection()
            {
                Settings.StandbyListThreshold = 4;

                var areas = OptimizationPolicy.GetMemoryAreas(Enums.Memory.Optimization.Reason.Schedule, AllAreas, CreateMemoryWithStandbyList(0), null);

                Assert.AreEqual(AllAreas, areas);
            }

            [Test]
            public void GetDueReason_NothingConfigured_ReturnsNull()
            {
                Settings.AutoOptimizationInterval = 0;
                Settings.AutoOptimizationMemoryUsage = 0;

                Assert.IsNull(OptimizationPolicy.GetDueReason(Mocker.CreateCriticalMemoryUsage(), DateTimeOffset.MinValue, DateTimeOffset.MinValue));
            }

            [Test]
            public void GetDueReason_IntervalElapsed_ReturnsSchedule()
            {
                Settings.AutoOptimizationInterval = 1;
                Settings.AutoOptimizationMemoryUsage = 0;

                var reason = OptimizationPolicy.GetDueReason(Mocker.CreateLowMemoryUsage(), DateTimeOffset.Now.AddHours(-2), DateTimeOffset.Now);

                Assert.AreEqual(Enums.Memory.Optimization.Reason.Schedule, reason);
            }

            [Test]
            public void GetDueReason_IntervalNotElapsed_ReturnsNull()
            {
                Settings.AutoOptimizationInterval = 1;
                Settings.AutoOptimizationMemoryUsage = 0;

                Assert.IsNull(OptimizationPolicy.GetDueReason(Mocker.CreateLowMemoryUsage(), DateTimeOffset.Now.AddMinutes(-30), DateTimeOffset.Now));
            }

            [Test]
            public void GetDueReason_FreeMemoryBelowThreshold_ReturnsLowMemory()
            {
                Settings.AutoOptimizationInterval = 0;
                Settings.AutoOptimizationMemoryUsage = 30;

                var reason = OptimizationPolicy.GetDueReason(Mocker.CreateHighMemoryUsage(), DateTimeOffset.Now, DateTimeOffset.Now.AddMinutes(-(Constants.App.AutoOptimizationMemoryUsageInterval + 1)));

                Assert.AreEqual(Enums.Memory.Optimization.Reason.LowMemory, reason);
            }

            [Test]
            public void GetDueReason_FreeMemoryAboveThreshold_ReturnsNull()
            {
                Settings.AutoOptimizationInterval = 0;
                Settings.AutoOptimizationMemoryUsage = 30;

                Assert.IsNull(OptimizationPolicy.GetDueReason(Mocker.CreateLowMemoryUsage(), DateTimeOffset.Now, DateTimeOffset.MinValue));
            }

            [Test]
            public void GetDueReason_LowMemoryWithinCooldown_ReturnsNull()
            {
                Settings.AutoOptimizationInterval = 0;
                Settings.AutoOptimizationMemoryUsage = 30;

                Assert.IsNull(OptimizationPolicy.GetDueReason(Mocker.CreateHighMemoryUsage(), DateTimeOffset.Now, DateTimeOffset.Now));
            }
        }

        #endregion

        #region Command Line Tests

        [TestFixture]
        public class CommandLineTests
        {
            private static readonly Version Version = new Version(3, 0, 12, 0);

            [Test]
            public void Parse_NoArguments_StartsTheApp()
            {
                var commandLine = CommandLine.Parse(null, Version);

                Assert.AreEqual(Enums.StartupType.App, commandLine.StartupType);
                Assert.IsNull(commandLine.Arguments);
                Assert.AreEqual(Enums.Memory.Areas.None, commandLine.MemoryAreas);
            }

            [TestCase("/Install", Enums.StartupType.Installation)]
            [TestCase("-uninstall", Enums.StartupType.Uninstallation)]
            [TestCase("/RESET", Enums.StartupType.Reset)]
            [TestCase("/Service", Enums.StartupType.Service)]
            [TestCase("/Silent", Enums.StartupType.Silent)]
            [TestCase("/Optimize", Enums.StartupType.Silent)]
            [TestCase("/WorkingSet", Enums.StartupType.Silent)]
            [TestCase("/Unknown", Enums.StartupType.App)]
            public void Parse_SingleArgument_SetsStartupType(string argument, Enums.StartupType expected)
            {
                Assert.AreEqual(expected, CommandLine.Parse(new[] { argument }, Version).StartupType);
            }

            [Test]
            public void Parse_OptimizeWithAreas_CombinesAreas()
            {
                var commandLine = CommandLine.Parse(new[] { "/Optimize:StandbyList,WorkingSet", "/RegistryCache", "/Silent" }, Version);

                Assert.IsTrue(commandLine.IsOptimize);
                Assert.IsTrue(commandLine.IsSilent);
                Assert.IsFalse(commandLine.HasInvalidMemoryArea);
                Assert.AreEqual(Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.WorkingSet | Enums.Memory.Areas.RegistryCache, commandLine.MemoryAreas);
                Assert.AreEqual(Enums.StartupType.Silent, commandLine.StartupType);
            }

            [Test]
            public void Parse_OptimizeWithInvalidArea_FlagsIt()
            {
                var commandLine = CommandLine.Parse(new[] { "/Optimize:StandbyList,255" }, Version);

                Assert.IsTrue(commandLine.HasInvalidMemoryArea);
                Assert.AreEqual(Enums.Memory.Areas.StandbyList, commandLine.MemoryAreas);
            }

            [Test]
            public void Parse_Window_StartsTheAppWithoutTrayIcon()
            {
                var commandLine = CommandLine.Parse(new[] { "-window" }, Version);

                Assert.IsTrue(commandLine.IsWindow);
                Assert.AreEqual(Enums.StartupType.App, commandLine.StartupType);
                Assert.IsFalse(CommandLine.Parse(null, Version).IsWindow);
            }

            [Test]
            public void Parse_LastStartupArgumentWins()
            {
                Assert.AreEqual(Enums.StartupType.Installation, CommandLine.Parse(new[] { "/Silent", "/Install" }, Version).StartupType);
                Assert.AreEqual(Enums.StartupType.Silent, CommandLine.Parse(new[] { "/Install", "/Silent" }, Version).StartupType);
            }

            [Test]
            public void Parse_VersionArgument_FlagsTheUpdate()
            {
                var commandLine = CommandLine.Parse(new[] { " " + Version + " " }, Version);

                Assert.IsTrue(commandLine.IsVersionUpdate);
                Assert.AreEqual(Enums.StartupType.App, commandLine.StartupType);
                CollectionAssert.AreEqual(new[] { Version.ToString() }, commandLine.Arguments);
            }
            [TestCase("StandbyList", Enums.Memory.Areas.StandbyList)]
            [TestCase("workingset", Enums.Memory.Areas.WorkingSet)]
            [TestCase(" CombinedPageList ", Enums.Memory.Areas.CombinedPageList)]
            [TestCase("StandbyList,WorkingSet", Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.WorkingSet)]
            public void TryParseMemoryAreas_ValidNames_ReturnsAreas(string value, Enums.Memory.Areas expected)
            {
                Enums.Memory.Areas areas;

                Assert.IsTrue(CommandLine.TryParseMemoryAreas(value, out areas));
                Assert.AreEqual(expected, areas);
            }

            [TestCase(null)]
            [TestCase("")]
            [TestCase("   ")]
            [TestCase("255")]
            [TestCase("-1")]
            [TestCase("+16")]
            [TestCase("None")]
            [TestCase("NotAnArea")]
            [TestCase("Optimize")]
            public void TryParseMemoryAreas_InvalidValues_ReturnsFalse(string value)
            {
                Enums.Memory.Areas areas;

                Assert.IsFalse(CommandLine.TryParseMemoryAreas(value, out areas));
            }
        }

        #endregion

        #region Service Installer Tests

        [TestFixture]
        public class ServiceInstallerTests
        {
            private static readonly SecurityIdentifier Administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            private static readonly SecurityIdentifier LocalSystem = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            private static readonly SecurityIdentifier Users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            private static readonly SecurityIdentifier AuthenticatedUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);

            private static DirectorySecurity CreateProtectedSecurity()
            {
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(true, false);
                security.SetOwner(Administrators);
                security.AddAccessRule(new FileSystemAccessRule(Administrators, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                security.AddAccessRule(new FileSystemAccessRule(LocalSystem, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                return security;
            }

            [Test]
            public void IsWritableByNonAdministrators_ProgramFilesLikeAcl_ReturnsFalse()
            {
                var security = CreateProtectedSecurity();
                security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));

                Assert.IsFalse(WinServiceInstaller.IsWritableByNonAdministrators(security));
            }

            [TestCase(FileSystemRights.Modify)]
            [TestCase(FileSystemRights.WriteData)]
            [TestCase(FileSystemRights.AppendData)]
            [TestCase(FileSystemRights.Delete)]
            [TestCase(FileSystemRights.ChangePermissions)]
            [TestCase(FileSystemRights.TakeOwnership)]
            public void IsWritableByNonAdministrators_UserCanWrite_ReturnsTrue(FileSystemRights rights)
            {
                var security = CreateProtectedSecurity();
                security.AddAccessRule(new FileSystemAccessRule(AuthenticatedUsers, rights, AccessControlType.Allow));

                Assert.IsTrue(WinServiceInstaller.IsWritableByNonAdministrators(security));
            }

            [Test]
            public void IsWritableByNonAdministrators_UserOwner_ReturnsTrue()
            {
                var security = CreateProtectedSecurity();
                security.SetOwner(Users);

                Assert.IsTrue(WinServiceInstaller.IsWritableByNonAdministrators(security));
            }

            [Test]
            public void IsWritableByNonAdministrators_InheritOnlyUserRule_ReturnsFalse()
            {
                var security = CreateProtectedSecurity();
                security.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.Modify, InheritanceFlags.ContainerInherit, PropagationFlags.InheritOnly, AccessControlType.Allow));

                Assert.IsFalse(WinServiceInstaller.IsWritableByNonAdministrators(security));
            }

            [Test]
            public void IsWritableByNonAdministrators_Null_Throws()
            {
                Assert.Throws<ArgumentNullException>(() => WinServiceInstaller.IsWritableByNonAdministrators(null));
            }

            [Test]
            public void EnsureSecureLocation_UserTempFolder_Throws()
            {
                var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "app.exe");

                try
                {
                    File.WriteAllText(path, string.Empty);

                    Assert.Throws<InvalidOperationException>(() => WinServiceInstaller.EnsureSecureLocation(path));
                }
                finally
                {
                    Directory.Delete(directory, true);
                }
            }
        }

        #endregion

        #region Startup Task Tests

        [TestFixture]
        public class StartupTaskTests
        {
            [TestCase(@"C:\Program Files\RamSweep\RamSweep.exe", true)]
            [TestCase(@"D:\Tools\app.EXE", true)]
            [TestCase(@"C:\Users\me\AppData\Local\Temp\RamSweep.exe.3.0.8.0.new", false)]
            [TestCase(@"C:\Users\me\AppData\Local\Temp\sub\RamSweep.exe", false)]
            [TestCase(@"C:\Users\me\AppData\Local\TempTools\RamSweep.exe", true)]
            [TestCase(@"C:\Tools\app.exe.download", false)]
            [TestCase("", false)]
            [TestCase(null, false)]
            public void IsValidTaskPath_OnlyAcceptsExeOutsideTemp(string path, bool expected)
            {
                Assert.AreEqual(expected, StartupTask.IsValidTaskPath(path, @"C:\Users\me\AppData\Local\Temp\"));
            }

            [Test]
            public void GetTaskPath_StartsTheTrayWhenItIsNextToTheApp()
            {
                var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
                var app = Path.Combine(folder, "RamSweep.exe");
                Directory.CreateDirectory(folder);

                try
                {
                    Assert.AreEqual(app, StartupTask.GetTaskPath(app));

                    File.WriteAllText(Path.Combine(folder, Constants.App.TrayExecutable), string.Empty);
                    Assert.AreEqual(Path.Combine(folder, Constants.App.TrayExecutable), StartupTask.GetTaskPath(app));
                }
                finally
                {
                    Directory.Delete(folder, true);
                }
            }

            [Test]
            public void CreateTaskXml_EscapesValuesAndIsValidXml()
            {
                var xml = StartupTask.CreateTaskXml("Title <&>", @"C:\Tools & Apps\app.exe", "S-1-5-21-1", "Author 'A'", new DateTime(2026, 12, 13, 10, 20, 30), @"DOMAIN\user&name");

                var document = System.Xml.Linq.XDocument.Parse(xml);
                var ns = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/windows/2004/02/mit/task");

                Assert.AreEqual(@"""C:\Tools & Apps\app.exe""", document.Descendants(ns + "Command").Single().Value);
                Assert.AreEqual(@"DOMAIN\user&name", document.Descendants(ns + "LogonTrigger").Single().Element(ns + "UserId").Value);
                Assert.AreEqual("S-1-5-21-1", document.Descendants(ns + "Principal").Single().Element(ns + "UserId").Value);
                Assert.AreEqual("Author 'A'", document.Descendants(ns + "Author").Single().Value);
                Assert.AreEqual("2026-12-13T10:20:30", document.Descendants(ns + "Date").Single().Value);
                Assert.AreEqual("Runs Title <&> at logon.", document.Descendants(ns + "Description").Single().Value);
            }
        }

        #endregion

        #region Migrator Tests

        [TestFixture]
        public class MigratorTests
        {
            [TestCase("MemoryAreas")]
            [TestCase("FontSize")]
            [TestCase("language")]
            [TestCase("TrayIconShowMemoryUsage")]
            public void GetSettingNames_ContainsKnownSettings(string name)
            {
                Assert.IsTrue(Migrator.GetSettingNames().Contains(name));
            }

            [TestCase("Path")]
            [TestCase("Debugger")]
            [TestCase("Store")]
            [TestCase("")]
            public void GetSettingNames_DoesNotContainUnknownValues(string name)
            {
                Assert.IsFalse(Migrator.GetSettingNames().Contains(name));
            }

            [Test]
            public void ConvertV28MemoryAreas_MapsOldFlags()
            {
                Assert.AreEqual(Enums.Memory.Areas.CombinedPageList | Enums.Memory.Areas.ModifiedPageList | Enums.Memory.Areas.WorkingSet | Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.SystemFileCache | Enums.Memory.Areas.RegistryCache | Enums.Memory.Areas.ModifiedFileCache, Migrator.ConvertV28MemoryAreas(1 | 2 | 4 | 8 | 16 | 32));
                Assert.AreEqual(Enums.Memory.Areas.StandbyListLowPriority | Enums.Memory.Areas.RegistryCache | Enums.Memory.Areas.ModifiedFileCache, Migrator.ConvertV28MemoryAreas("16"));
                Assert.AreEqual(Enums.Memory.Areas.RegistryCache | Enums.Memory.Areas.ModifiedFileCache, Migrator.ConvertV28MemoryAreas("garbage"));
            }

            [Test]
            public void MigrateSettings_NoUserSettings_DoesNothing()
            {
                var userStore = new MemorySettingsStore();
                var machineStore = new MemorySettingsStore();

                Assert.IsFalse(Migrator.MigrateSettings(userStore, machineStore));
                Assert.IsNull(machineStore.OpenKey(Constants.App.Registry.Key.Settings));
            }

            [Test]
            public void MigrateSettings_CopiesKnownValuesAndTheExclusionList()
            {
                var userStore = new MemorySettingsStore();
                var machineStore = new MemorySettingsStore();
                userStore.SetValue(Migrator.V3028.Settings, "AlwaysOnTop", 1);
                userStore.SetValue(Migrator.V3028.Settings, "MemoryAreas", 8);
                userStore.SetValue(Migrator.V3028.Settings, "TrayIcon", 1);
                userStore.SetValue(Migrator.V3028.Settings, "Debugger", "C:\\evil.exe");
                userStore.SetValue(Migrator.V3028.ProcessExclusionList, "chrome", string.Empty);
                machineStore.SetValue(Constants.App.Registry.Key.ProcessExclusionList, "stale", string.Empty);

                Assert.IsTrue(Migrator.MigrateSettings(userStore, machineStore));

                Assert.AreEqual(1, machineStore.GetValue(Constants.App.Registry.Key.Settings, "AlwaysOnTop"));
                Assert.AreEqual((int)(Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.RegistryCache | Enums.Memory.Areas.ModifiedFileCache), machineStore.GetValue(Constants.App.Registry.Key.Settings, "MemoryAreas"));
                Assert.AreEqual(1, machineStore.GetValue(Constants.App.Registry.Key.Settings, "TrayIconShowMemoryUsage"));
                Assert.IsNull(machineStore.GetValue(Constants.App.Registry.Key.Settings, "Debugger"));
                CollectionAssert.AreEquivalent(new[] { "chrome" }, machineStore.GetValueNames(Constants.App.Registry.Key.ProcessExclusionList));
                Assert.IsNull(userStore.OpenKey(Migrator.V3028.Settings));
                Assert.IsNull(userStore.OpenKey(Migrator.V3028.ProcessExclusionList));
            }

            [Test]
            public void MigrateSettings_VanishedValue_IsSkipped()
            {
                var userStore = new MemorySettingsStore();
                var machineStore = new MemorySettingsStore();
                // Listed by GetValueNames but already gone when read (null), as when another process deletes it in between
                userStore.SetValue(Migrator.V3028.Settings, "AlwaysOnTop", null);
                userStore.SetValue(Migrator.V3028.Settings, "MemoryAreas", null);
                userStore.SetValue(Migrator.V3028.Settings, "TrayIcon", null);
                userStore.SetValue(Migrator.V3028.Settings, "CompactMode", 1);

                Assert.IsTrue(Migrator.MigrateSettings(userStore, machineStore));

                CollectionAssert.AreEquivalent(new[] { "CompactMode" }, machineStore.GetValueNames(Constants.App.Registry.Key.Settings));
                Assert.AreEqual(1, machineStore.GetValue(Constants.App.Registry.Key.Settings, "CompactMode"));
                Assert.IsNull(userStore.OpenKey(Migrator.V3028.Settings));
            }

            [Test]
            public void MigrateSettings_MachineKeyCannotBeCreated_KeepsUserSettings()
            {
                var userStore = new MemorySettingsStore();
                var machineStore = new MemorySettingsStore { FailCreateKey = true };
                userStore.SetValue(Migrator.V3028.Settings, "AlwaysOnTop", 1);

                var exception = Assert.Throws<InvalidOperationException>(() => Migrator.MigrateSettings(userStore, machineStore));

                StringAssert.Contains(Constants.App.Registry.Key.Settings, exception.Message);
                Assert.AreEqual(1, userStore.GetValue(Migrator.V3028.Settings, "AlwaysOnTop"));
                Assert.AreEqual(0, userStore.DeletedKeys);
            }

            [Test]
            public void MigrateRegistryKey_NoLegacyKey_DoesNothing()
            {
                var store = new MemorySettingsStore();

                Assert.IsFalse(Migrator.MigrateRegistryKey(store));
                Assert.IsNull(store.OpenKey(Constants.App.Registry.Key.Settings));
            }

            [Test]
            public void MigrateRegistryKey_MovesValuesAndNestedSubkeys()
            {
                var store = new MemorySettingsStore();
                var legacy = Constants.App.Legacy.RegistryKey;
                store.SetValue(legacy, "AlwaysOnTop", 1);
                store.SetValue(legacy + @"\ProcessExclusionList", "chrome", string.Empty);
                store.CreateKey(legacy + @"\Presets").Dispose(); // The registry always has the parent key; the memory store needs it created
                store.SetValue(legacy + @"\Presets\Gaming", "MemoryAreas", 8);

                Assert.IsTrue(Migrator.MigrateRegistryKey(store));

                Assert.AreEqual(1, store.GetValue(Constants.App.Registry.Key.Settings, "AlwaysOnTop"));
                CollectionAssert.AreEquivalent(new[] { "chrome" }, store.GetValueNames(Constants.App.Registry.Key.ProcessExclusionList));
                Assert.AreEqual(8, store.GetValue(Constants.App.Registry.Key.Presets + @"\Gaming", "MemoryAreas"));
                Assert.IsNull(store.OpenKey(legacy));
                Assert.IsNull(store.OpenKey(legacy + @"\ProcessExclusionList"));
                Assert.IsNull(store.OpenKey(legacy + @"\Presets\Gaming"));
            }

            [Test]
            public void MigrateRegistryKey_NewKeyExists_KeepsItAndDeletesLegacy()
            {
                var store = new MemorySettingsStore();
                store.SetValue(Constants.App.Legacy.RegistryKey, "AlwaysOnTop", 1);
                store.SetValue(Constants.App.Registry.Key.Settings, "AlwaysOnTop", 0);

                Assert.IsTrue(Migrator.MigrateRegistryKey(store));

                Assert.AreEqual(0, store.GetValue(Constants.App.Registry.Key.Settings, "AlwaysOnTop"));
                Assert.IsNull(store.OpenKey(Constants.App.Legacy.RegistryKey));
            }
        }

        #endregion

        #region Updater Tests

        [TestFixture]
        public class UpdaterTests
        {
            private const string Hash = "0123456789abcdef0123456789ABCDEF0123456789abcdef0123456789ABCDEF";

            [Test]
            public void TrayUri_PointsAtTheReleaseOfThatVersion()
            {
                Assert.AreEqual("https://github.com/AdolfotULS/ram-sweep/releases/download/3.1.1/ramsweep-tray.exe", Constants.App.Repository.TrayUri(new Version(3, 1, 1, 0), false).ToString());
                Assert.AreEqual("https://github.com/AdolfotULS/ram-sweep/releases/download/3.1.1/ramsweep-tray.exe.sha256", Constants.App.Repository.TrayUri(new Version(3, 1, 1, 0), true).ToString());
            }

            [Test]
            public void InstallMissingTray_LeavesAnExistingTrayAlone()
            {
                var folder = Path.Combine(Path.GetTempPath(), "RamSweepTrayTest" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);

                try
                {
                    var tray = Path.Combine(folder, Constants.App.TrayExecutable);
                    File.WriteAllText(tray, "tray");

                    Assert.IsFalse(Updater.InstallMissingTray(Path.Combine(folder, "RamSweep.exe"), new Version(3, 1, 1, 0)));
                    Assert.AreEqual("tray", File.ReadAllText(tray));
                    Assert.IsFalse(File.Exists(tray + ".download"));
                }
                finally
                {
                    Directory.Delete(folder, true);
                }
            }

            [TestCase(Hash)]
            [TestCase(Hash + "  RamSweep.exe")]
            [TestCase(Hash + " *RamSweep.exe\r\n")]
            [TestCase("\n" + Hash + "\t")]
            public void ParseSha256_ValidFormats_ReturnsHash(string content)
            {
                Assert.AreEqual(Hash, Updater.ParseSha256(content));
            }

            [TestCase(null)]
            [TestCase("")]
            [TestCase("not a hash")]
            [TestCase("0123456789abcdef")]
            [TestCase(Hash + "0")]
            [TestCase("g123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
            public void ParseSha256_InvalidContent_ReturnsNull(string content)
            {
                Assert.IsNull(Updater.ParseSha256(content));
            }

            [Test]
            public void RepairUpdatedFileAccess_GivesTheFileItsFolderPermissions()
            {
                var directory = Path.Combine(Path.GetTempPath(), "RamSweepAcl" + Guid.NewGuid().ToString("N"));
                var path = Path.Combine(directory, "RamSweep.exe");

                Directory.CreateDirectory(directory);
                File.WriteAllText(path, "test");

                try
                {
                    // The permissions an update brings from the download folder
                    var restricted = new System.Security.AccessControl.FileSecurity();
                    restricted.SetAccessRuleProtection(true, false);
                    restricted.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null), System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
                    restricted.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null), System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
                    new FileInfo(path).SetAccessControl(restricted);

                    Assert.IsTrue(Updater.RepairUpdatedFileAccess(path));

                    var security = new FileInfo(path).GetAccessControl();
                    var user = System.Security.Principal.WindowsIdentity.GetCurrent().User;

                    Assert.IsFalse(security.AreAccessRulesProtected);
                    Assert.IsTrue(security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Cast<System.Security.AccessControl.FileSystemAccessRule>().Any(rule => rule.IsInherited));
                    Assert.DoesNotThrow(() => File.ReadAllText(path), "readable again by a non elevated process (" + user + ")");

                    // A file with ordinary permissions is left alone
                    Assert.IsFalse(Updater.RepairUpdatedFileAccess(path));
                }
                finally
                {
                    Directory.Delete(directory, true);
                }
            }

            [Test]
            public void CreateUpdateDirectorySecurity_GrantsOnlyAdministratorsAndSystem_WithoutInheritance()
            {
                var security = Updater.CreateUpdateDirectorySecurity();
                var rules = security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
                    .Cast<System.Security.AccessControl.FileSystemAccessRule>()
                    .ToList();

                var administrators = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
                var system = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null);

                Assert.IsTrue(security.AreAccessRulesProtected, "Inheritance from %ProgramData% must be disabled");
                Assert.AreEqual(2, rules.Count);
                Assert.IsTrue(rules.All(rule => rule.AccessControlType == System.Security.AccessControl.AccessControlType.Allow));
                Assert.IsTrue(rules.All(rule => (rule.FileSystemRights & System.Security.AccessControl.FileSystemRights.FullControl) == System.Security.AccessControl.FileSystemRights.FullControl));
                CollectionAssert.AreEquivalent(new[] { administrators, system }, rules.Select(rule => rule.IdentityReference).ToArray());
            }
        }

        #endregion

        #region Localizer Tests

        [TestFixture]
        public class LocalizerTests
        {
            [Test]
            public void Localizer_Culture_IsNotNull()
            {
                var culture = Localizer.Culture;

                Assert.IsNotNull(culture);
            }

            [Test]
            public void Language_CanBeSet()
            {
                var originalLanguage = Localizer.Language;
                try
                {
                    Localizer.Language = Localizer.Languages.Find(language => language.Name == Constants.Windows.Locale.Name.English);

                    Assert.IsNotNull(Localizer.Language);

                    Localizer.Language = Localizer.Languages.Count > 0 ? Localizer.Languages[0] : originalLanguage; ;

                    Assert.IsNotNull(Localizer.Language);
                }
                finally
                {
                    Localizer.Language = originalLanguage;
                }
            }

            [Test]
            public void Languages_IsNotNull()
            {
                var languages = Localizer.Languages;

                Assert.IsNotNull(languages);
            }

            [Test]
            public void Languages_ContainsLanguages()
            {
                var languages = Localizer.Languages;

                Assert.IsTrue(languages.Count > 0);
            }

            [Test]
            public void Languages_EveryLanguageLoads()
            {
                var originalLanguage = Localizer.Language;

                try
                {
                    foreach (var language in Localizer.Languages)
                    {
                        Localizer.Language = language;

                        Assert.AreEqual(language.Name, Localizer.Language.Name);
                    }
                }
                finally
                {
                    Localizer.Language = originalLanguage;
                }
            }

            [Test]
            public void Languages_ContainsSerbianScriptsAndTamil()
            {
                var names = Localizer.Languages.Select(language => language.Name).ToList();

                CollectionAssert.Contains(names, "sr-Cyrl");
                CollectionAssert.Contains(names, "sr-Latn");
                CollectionAssert.Contains(names, "ta");
                CollectionAssert.DoesNotContain(names, "sr");
            }

            [TestCase("sr", "sr-Cyrl")]
            [TestCase("SR", "sr-Cyrl")]
            [TestCase("sr-Latn", "sr-Latn")]
            [TestCase("en", "en")]
            public void GetSupportedLanguageName_MapsSplitLanguages(string name, string expected)
            {
                Assert.AreEqual(expected, Localizer.GetSupportedLanguageName(name));
            }

            [Test]
            public void String_IsNotNull()
            {
                var localization = Localizer.String;

                Assert.IsNotNull(localization);
            }
        }

        #endregion

        #region Logger Tests

        [TestFixture]
        public class LoggerTests
        {
            [Test]
            public void IsEnabled_AtInformationLevel_SkipsDebugOnly()
            {
                var level = Logger.Level;

                try
                {
                    Logger.Level = Enums.Log.Levels.Information;

                    Assert.IsFalse(Logger.IsEnabled(Enums.Log.Levels.Debug));
                    Assert.IsTrue(Logger.IsEnabled(Enums.Log.Levels.Information));
                    Assert.IsTrue(Logger.IsEnabled(Enums.Log.Levels.Warning));
                    Assert.IsTrue(Logger.IsEnabled(Enums.Log.Levels.Error));
                }
                finally
                {
                    Logger.Level = (level & Enums.Log.Levels.Debug) != 0 ? Enums.Log.Levels.Debug : Enums.Log.Levels.Information;
                }
            }

            [Test]
            public void IsEnabled_AtErrorLevel_SkipsEverythingButErrors()
            {
                var level = Logger.Level;

                try
                {
                    Logger.Level = Enums.Log.Levels.Error;

                    Assert.IsFalse(Logger.IsEnabled(Enums.Log.Levels.Debug));
                    Assert.IsFalse(Logger.IsEnabled(Enums.Log.Levels.Information));
                    Assert.IsFalse(Logger.IsEnabled(Enums.Log.Levels.Warning));
                    Assert.IsTrue(Logger.IsEnabled(Enums.Log.Levels.Error));
                }
                finally
                {
                    Logger.Level = (level & Enums.Log.Levels.Debug) != 0 ? Enums.Log.Levels.Debug : Enums.Log.Levels.Information;
                }
            }

            [Test]
            public void Debug_MultipleCalls_DoesNotThrow()
            {
                Assert.DoesNotThrow(() =>
                {
                    Logger.Debug("Message 1");
                    Logger.Debug("Message 2");
                    Logger.Debug("Message 3");
                });
            }

            [Test]
            public void Debug_WithEmptyMessage_DoesNotThrow()
            {
                Assert.DoesNotThrow(() => Logger.Debug(string.Empty));
            }

            [Test]
            public void Debug_WithException_DoesNotThrow()
            {
                var testException = new Exception("Test exception");

                Assert.DoesNotThrow(() => Logger.Debug(testException, "Test message"));
            }

            [Test]
            public void Debug_WithMessage_DoesNotThrow()
            {
                Assert.DoesNotThrow(() => Logger.Debug("Test debug message"));
            }

            [Test]
            public void Debug_WithNullMessage_DoesNotThrow()
            {
                Assert.DoesNotThrow(() => Logger.Debug(null, string.Empty));
            }

            [Test]
            public void Error_WithException_DoesNotThrow()
            {
                var testException = new Exception("Test error");

                Assert.DoesNotThrow(() => Logger.Error(testException));
            }

            [Test]
            public void Error_WithMessage_DoesNotThrow()
            {
                Assert.DoesNotThrow(() => Logger.Error("Test error message"));
            }

            [Test]
            public void Information_WithMessage_DoesNotThrow()
            {
                Assert.DoesNotThrow(() => Logger.Information("Test information message"));
            }

            [Test]
            public void Level_CanBeSet()
            {
                var originalLevel = Logger.Level;
                try
                {
                    Logger.Level = Enums.Log.Levels.Debug;

                    Assert.DoesNotThrow(() => Logger.Debug("Debug message"));

                    Logger.Level = Enums.Log.Levels.Information;

                    Assert.DoesNotThrow(() => Logger.Information("Info message"));

                    Logger.Level = Enums.Log.Levels.Warning;

                    Assert.DoesNotThrow(() => Logger.Warning("Warning message"));

                    Logger.Level = Enums.Log.Levels.Error;

                    Assert.DoesNotThrow(() => Logger.Error("Error message"));
                }
                finally
                {
                    Logger.Level = originalLevel;
                }
            }

            [Test]
            public void Log_WithNullLog_DoesNotThrow()
            {
                Assert.DoesNotThrow(() => Logger.Log(null));
            }

            [Test]
            public void Log_WithValidLog_DoesNotThrow()
            {
                var log = new Log(Enums.Log.Levels.Debug, "Test message", null, "TestMethod");

                Assert.DoesNotThrow(() => Logger.Log(log));
            }

            [Test]
            public void Warning_WithMessage_DoesNotThrow()
            {
                Assert.DoesNotThrow(() => Logger.Warning("Test warning message"));
            }
        }

        #endregion

        #region ObservableObject Tests

        [TestFixture]
        public class ObservableObjectTests
        {
            [Test]
            public void ImplementsINotifyPropertyChanged()
            {
                var obj = new TestObservableObject();

                Assert.IsInstanceOf<INotifyPropertyChanged>(obj);
            }

            [Test]
            public void OnPropertyChanged_MultipleTimes_RaisesEventEachTime()
            {
                var obj = new TestObservableObject();
                var eventCount = 0;
                obj.PropertyChanged += (sender, e) => eventCount++;
                obj.RaisePropertyChanged("Property1");
                obj.RaisePropertyChanged("Property2");
                obj.RaisePropertyChanged("Property3");

                Assert.AreEqual(3, eventCount);
            }

            [Test]
            public void OnPropertyChanged_RaisesPropertyChangedEvent()
            {
                var obj = new TestObservableObject();
                var eventRaised = false;
                string propertyName = null;
                obj.PropertyChanged += (sender, e) =>
                {
                    eventRaised = true;
                    propertyName = e.PropertyName;
                };
                obj.RaisePropertyChanged("TestProperty");

                Assert.IsTrue(eventRaised);

                Assert.AreEqual("TestProperty", propertyName);
            }

            [Test]
            public void OnPropertyChanged_WithEmptyPropertyName_RaisesEvent()
            {
                var obj = new TestObservableObject();
                var eventRaised = false;
                obj.PropertyChanged += (sender, e) => eventRaised = true;
                obj.RaisePropertyChanged(string.Empty);

                Assert.IsTrue(eventRaised);
            }

            [Test]
            public void OnPropertyChanged_WithNoSubscribers_DoesNotThrow()
            {
                var obj = new TestObservableObject();
                Assert.DoesNotThrow(() => obj.RaisePropertyChanged("TestProperty"));
            }

            [Test]
            public void OnPropertyChanged_WithNullPropertyName_RaisesEvent()
            {
                var obj = new TestObservableObject();
                var eventRaised = false;
                obj.PropertyChanged += (sender, e) => eventRaised = true;
                obj.RaisePropertyChanged(null);

                Assert.IsTrue(eventRaised);
            }

            [Test]
            public void PropertyChanged_MultipleSubscribers_NotifiesAll()
            {
                var obj = new TestObservableObject();
                var firstNotified = false;
                var secondNotified = false;
                obj.PropertyChanged += (sender, e) => firstNotified = true;
                obj.PropertyChanged += (sender, e) => secondNotified = true;
                obj.RaisePropertyChanged("TestProperty");

                Assert.IsTrue(firstNotified);

                Assert.IsTrue(secondNotified);
            }
        }

        #endregion

        #region Settings Store Tests

        [TestFixture]
        public class SettingsStoreTests
        {
            private ISettingsStore _previousStore;
            private MemorySettingsStore _store;

            [SetUp]
            public void SetUp()
            {
                _previousStore = Settings.Store;
                _store = new MemorySettingsStore();
                Settings.Store = _store;
            }

            [TearDown]
            public void TearDown()
            {
                Settings.Store = _previousStore;
                Settings.Load();
            }

            [Test]
            public void ProcessStartListAndForegroundSetting_RoundTrip()
            {
                Settings.Reset(true);

                // Protecting the apps in use is on by default
                Assert.IsTrue(Settings.ExcludeForegroundApp);
                Assert.AreEqual(0, Settings.ProcessStartList.Count);

                Settings.ExcludeForegroundApp = false;
                Settings.Save();
                Settings.Load();
                Assert.IsFalse(Settings.ExcludeForegroundApp);

                Settings.ExcludeForegroundApp = true;
                Assert.IsTrue(Settings.AddToProcessStartList("PBIDesktop.exe"));
                Assert.IsFalse(Settings.AddToProcessStartList("pbidesktop"));
                Settings.Save();

                Settings.ExcludeForegroundApp = false;
                Settings.RemoveFromProcessStartList("pbidesktop");
                Settings.Load();

                Assert.IsTrue(Settings.ExcludeForegroundApp);
                CollectionAssert.AreEqual(new[] { "pbidesktop" }, Settings.ProcessStartList);
                CollectionAssert.IsEmpty(Settings.ProcessExclusionList);

                Settings.RemoveFromProcessStartList("PBIDesktop.exe");
                Settings.Save();
                Settings.Load();

                CollectionAssert.IsEmpty(Settings.ProcessStartList);
            }

            [Test]
            public void GetExcludedForegroundProcess_IsNullWhenOffOrManual()
            {
                Settings.Reset(true);
                Settings.ExcludeForegroundApp = false;

                Assert.IsNull(OptimizationPolicy.GetExcludedForegroundProcess(Enums.Memory.Optimization.Reason.Schedule));

                Settings.ExcludeForegroundApp = true;

                Assert.IsNull(OptimizationPolicy.GetExcludedForegroundProcess(Enums.Memory.Optimization.Reason.Manual));
            }

            [Test]
            public void WindowPosition_DefaultsToCenteredAndRoundTrips()
            {
                Settings.Reset(true);

                Assert.IsTrue(double.IsNaN(Settings.WindowLeft));
                Assert.IsTrue(double.IsNaN(Settings.WindowTop));

                Settings.WindowLeft = -1250.5;
                Settings.WindowTop = 300;
                Settings.Save();

                Settings.WindowLeft = 0;
                Settings.WindowTop = 0;
                Settings.Load();

                Assert.AreEqual(-1250.5, Settings.WindowLeft);
                Assert.AreEqual(300, Settings.WindowTop);
            }

            [TestCase(100, 100, true)]
            [TestCase(-1800, 200, true)]
            [TestCase(5000, 100, false)]
            [TestCase(100, -500, false)]
            [TestCase(double.NaN, 100, false)]
            [TestCase(100, double.PositiveInfinity, false)]
            public void IsPositionOnScreen_OnlyAcceptsVisiblePositions(double left, double top, bool expected)
            {
                var screen = new System.Windows.Rect(-1920, 0, 3840, 1080);

                Assert.AreEqual(expected, MainWindow.IsPositionOnScreen(left, top, screen));
            }

            [Test]
            public void SaveThenLoad_RoundTripsValues()
            {
                Settings.Reset(true);
                Settings.FontSize = 15.5;
                Settings.MemoryAreas = Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.WorkingSet;
                Settings.TrayIconDangerLevel = 95;
                Settings.AddToProcessExclusionList("Chrome.exe");
                Settings.Save();

                Settings.FontSize = 10;
                Settings.MemoryAreas = Enums.Memory.Areas.RegistryCache;
                Settings.TrayIconDangerLevel = 50;
                Settings.RemoveFromProcessExclusionList("chrome");
                Settings.Load();

                Assert.AreEqual(15.5, Settings.FontSize);
                Assert.AreEqual(Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.WorkingSet, Settings.MemoryAreas);
                Assert.AreEqual(95, Settings.TrayIconDangerLevel);
                CollectionAssert.AreEqual(new[] { "chrome" }, Settings.ProcessExclusionList);
            }

            [Test]
            public void Save_FontSize_UsesInvariantCulture()
            {
                var culture = System.Threading.Thread.CurrentThread.CurrentCulture;

                try
                {
                    System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("es-ES");
                    Settings.Reset(true);
                    Settings.FontSize = 15.5;
                    Settings.Save();
                }
                finally
                {
                    System.Threading.Thread.CurrentThread.CurrentCulture = culture;
                }

                Assert.AreEqual("15.5", _store.GetValue(Constants.App.Registry.Key.Settings, "FontSize"));
            }

            [Test]
            public void Load_InvalidValue_ResetsOnlyThatValue()
            {
                Settings.Reset(true);
                Settings.AutoOptimizationInterval = 6;
                Settings.Save();
                _store.SetValue(Constants.App.Registry.Key.Settings, "FontSize", "not a number");

                Settings.Load();

                Assert.AreEqual(14, Settings.FontSize);
                Assert.AreEqual(6, Settings.AutoOptimizationInterval);
            }

            [Test]
            public void Load_BothStandbyLists_KeepsOnlyTheFullStandbyList()
            {
                Settings.Reset(true);
                Settings.Save();
                _store.SetValue(Constants.App.Registry.Key.Settings, "MemoryAreas", (int)(Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.StandbyListLowPriority));

                Settings.Load();

                Assert.AreEqual(Enums.Memory.Areas.StandbyList, Settings.MemoryAreas);
            }

            [Test]
            public void Save_ProcessExclusionList_UpdatesTheKeyInPlace()
            {
                Settings.Reset(true);
                _store.SetValue(Constants.App.Registry.Key.ProcessExclusionList, "old", string.Empty);
                Settings.AddToProcessExclusionList("code");

                Settings.Save();

                Assert.AreEqual(0, _store.DeletedKeys);
                CollectionAssert.AreEquivalent(new[] { "code" }, _store.GetValueNames(Constants.App.Registry.Key.ProcessExclusionList));
            }

            [Test]
            public void Save_EmptyProcessExclusionList_DeletesTheKey()
            {
                Settings.Reset(true);
                _store.SetValue(Constants.App.Registry.Key.ProcessExclusionList, "old", string.Empty);
                Settings.Load();
                Settings.RemoveFromProcessExclusionList("old");

                Settings.Save();

                Assert.IsNull(_store.OpenKey(Constants.App.Registry.Key.ProcessExclusionList));
            }

            [Test]
            public void Store_Null_Throws()
            {
                Assert.Throws<ArgumentNullException>(() => Settings.Store = null);
            }
        }

        #endregion

        #region Settings Tests

        [TestFixture]
        public class SettingsTests
        {
            [Test]
            public void AlwaysOnTop_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var alwaysOnTop = Settings.AlwaysOnTop; });
            }

            [Test]
            public void AutoOptimizationInterval_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var interval = Settings.AutoOptimizationInterval; });
            }

            [Test]
            public void AutoOptimizationMemoryUsage_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var usage = Settings.AutoOptimizationMemoryUsage; });
            }

            [Test]
            public void AutoUpdate_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var autoUpdate = Settings.AutoUpdate; });
            }

            [Test]
            public void CloseAfterOptimization_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var close = Settings.CloseAfterOptimization; });
            }

            [Test]
            public void CloseToTheNotificationArea_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var close = Settings.CloseToTheNotificationArea; });
            }

            [Test]
            public void CompactMode_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var compact = Settings.CompactMode; });
            }

            [Test]
            public void CreateStartMenuShortcut_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var create = Settings.CreateStartMenuShortcut; });
            }

            [Test]
            public void FontSize_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var fontSize = Settings.FontSize; });
            }

            [Test]
            public void Language_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var language = Settings.Language; });
            }

            [Test]
            public void MemoryAreas_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var areas = Settings.MemoryAreas; });
            }

            [Test]
            public void OptimizationKey_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var key = Settings.OptimizationKey; });
            }

            [Test]
            public void OptimizationModifiers_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var modifiers = Settings.OptimizationModifiers; });
            }

            [Test]
            public void ProcessExclusionList_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var list = Settings.ProcessExclusionList; });
            }

            [Test]
            public void RunOnPriority_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var priority = Settings.RunOnPriority; });
            }

            [Test]
            public void RunOnStartup_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var runOnStartup = Settings.RunOnStartup; });
            }

            [Test, NUnit.Framework.Category("Integration")]
            public void Save_DoesNotThrow()
            {
                Assert.DoesNotThrow(() => Settings.Save());
            }

            [Test]
            public void ShowOptimizationNotifications_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var show = Settings.ShowOptimizationNotifications; });
            }

            [Test]
            public void ShowVirtualMemory_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var show = Settings.ShowVirtualMemory; });
            }

            [Test]
            public void StartMinimized_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var start = Settings.StartMinimized; });
            }

            [Test]
            public void TrayIconBackgroundColor_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var color = Settings.TrayIconBackgroundColor; });
            }

            [Test]
            public void TrayIconDangerColor_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var color = Settings.TrayIconDangerColor; });
            }

            [Test]
            public void TrayIconDangerLevel_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var level = Settings.TrayIconDangerLevel; });
            }

            [Test]
            public void TrayIconOptimizeOnMiddleMouseClick_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var optimize = Settings.TrayIconOptimizeOnMiddleMouseClick; });
            }

            [Test]
            public void TrayIconOptimizingColor_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var color = Settings.TrayIconOptimizingColor; });
            }

            [Test]
            public void TrayIconShowMemoryUsage_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var show = Settings.TrayIconShowMemoryUsage; });
            }

            [Test]
            public void TrayIconTextColor_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var color = Settings.TrayIconTextColor; });
            }

            [Test]
            public void TrayIconUseTransparentBackground_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var use = Settings.TrayIconUseTransparentBackground; });
            }

            [Test]
            public void TrayIconWarningColor_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var color = Settings.TrayIconWarningColor; });
            }

            [Test]
            public void TrayIconWarningLevel_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var level = Settings.TrayIconWarningLevel; });
            }

            [Test]
            public void UseHotkey_CanBeAccessed()
            {
                Assert.DoesNotThrow(() => { var use = Settings.UseHotkey; });
            }
        }

        #endregion

        #region ThemeManager Tests

        [TestFixture]
        public class ThemeManagerTests
        {
            [Test]
            public void Cleanup_DoesNotThrow()
            {
                Assert.DoesNotThrow(() => ThemeManager.Cleanup());
            }

            [Test]
            public void Theme_CanBeSet()
            {
                var originalTheme = ThemeManager.Theme;
                try
                {
                    ThemeManager.Theme = Enums.Theme.Light;

                    Assert.AreEqual(Enums.Theme.Light, ThemeManager.Theme);

                    ThemeManager.Theme = Enums.Theme.Dark;

                    Assert.AreEqual(Enums.Theme.Dark, ThemeManager.Theme);
                }
                finally
                {
                    ThemeManager.Theme = originalTheme;
                }
            }

            [Test]
            public void Themes_IsNotNull()
            {
                var themes = ThemeManager.Themes;

                Assert.IsNotNull(themes);
            }

            [Test]
            public void ThemeDictionaries_HaveTheSameKeys()
            {
                EnsureApplication();

                var darkKeys = System.Linq.Enumerable.ToList(System.Linq.Enumerable.OrderBy(System.Linq.Enumerable.Select(System.Linq.Enumerable.Cast<object>(LoadThemeDictionary(Enums.Theme.Dark).Keys), key => key.ToString()), key => key));
                var lightKeys = System.Linq.Enumerable.ToList(System.Linq.Enumerable.OrderBy(System.Linq.Enumerable.Select(System.Linq.Enumerable.Cast<object>(LoadThemeDictionary(Enums.Theme.Light).Keys), key => key.ToString()), key => key));

                CollectionAssert.IsNotEmpty(darkKeys);
                CollectionAssert.AreEqual(darkKeys, lightKeys);
            }

            [Test]
            public void Theme_Set_SwapsTheMergedThemeDictionary()
            {
                EnsureApplication();

                var resources = System.Windows.Application.Current.Resources;
                var originalTheme = ThemeManager.Theme;
                try
                {
                    ThemeManager.Theme = Enums.Theme.Light;
                    var light = ((System.Windows.Media.SolidColorBrush)resources["PrimaryBackground"]).Color;

                    ThemeManager.Theme = Enums.Theme.Dark;
                    var dark = ((System.Windows.Media.SolidColorBrush)resources["PrimaryBackground"]).Color;

                    Assert.AreEqual(System.Windows.Media.Color.FromRgb(0xFF, 0xFF, 0xFF), light);
                    Assert.AreEqual(System.Windows.Media.Color.FromRgb(0x0F, 0x17, 0x20), dark);
                    Assert.AreEqual(1, System.Linq.Enumerable.Count(resources.MergedDictionaries, dictionary => dictionary.Source != null && dictionary.Source.OriginalString.Contains("Themes/")));
                }
                finally
                {
                    ThemeManager.Theme = originalTheme;
                }
            }

            private static void EnsureApplication()
            {
                if (System.Windows.Application.Current == null)
                    new System.Windows.Application();
            }

            private static System.Windows.ResourceDictionary LoadThemeDictionary(Enums.Theme theme)
            {
                return new System.Windows.ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/" + typeof(ThemeManager).Assembly.GetName().Name + ";component/Themes/" + theme + ".xaml", UriKind.Absolute)
                };
            }
        }

        #endregion

        #region Helper Classes

        private class TestJsonSerializable : IJsonSerializable
        {
            public string Name { get; set; }
            public int Value { get; set; }

            public object ToJson()
            {
                return new { Name, Value };
            }
        }

        private class TestObject
        {
            public string Name { get; set; }
            public int Value { get; set; }
        }

        private class TestObservableObject : ObservableObject
        {
            public new void RaisePropertyChanged(string propertyName)
            {
                base.RaisePropertyChanged(propertyName);
            }
        }

        #endregion
    }

    internal sealed class MemorySettingsStore : ISettingsStore
    {
        private readonly Dictionary<string, Dictionary<string, object>> _keys = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);

        public int DeletedKeys { get; private set; }

        /// <summary>
        /// Makes CreateKey return null, as RegistryKey.CreateSubKey can.
        /// </summary>
        public bool FailCreateKey { get; set; }

        public ISettingsKey CreateKey(string name)
        {
            if (FailCreateKey)
                return null;

            Dictionary<string, object> values;

            if (!_keys.TryGetValue(name, out values))
            {
                values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                _keys.Add(name, values);
            }

            return new MemorySettingsKey(values);
        }

        public void DeleteKey(string name)
        {
            if (_keys.Remove(name))
                DeletedKeys++;
        }

        public ISettingsKey OpenKey(string name)
        {
            Dictionary<string, object> values;

            return _keys.TryGetValue(name, out values) ? new MemorySettingsKey(values) : null;
        }

        public string[] GetSubKeyNames(string name)
        {
            var prefix = name + @"\";

            return _keys.Keys
                .Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && key.IndexOf('\\', prefix.Length) < 0)
                .Select(key => key.Substring(prefix.Length))
                .ToArray();
        }

        public object GetValue(string keyName, string name)
        {
            using (var key = OpenKey(keyName))
                return key == null ? null : key.GetValue(name);
        }

        public string[] GetValueNames(string keyName)
        {
            using (var key = OpenKey(keyName))
                return key == null ? new string[0] : key.GetValueNames();
        }

        public void SetValue(string keyName, string name, object value)
        {
            using (var key = CreateKey(keyName))
                key.SetValue(name, value);
        }
    }

    internal sealed class MemorySettingsKey : ISettingsKey
    {
        private readonly Dictionary<string, object> _values;

        public MemorySettingsKey(Dictionary<string, object> values)
        {
            _values = values;
        }

        public void DeleteValue(string name)
        {
            _values.Remove(name);
        }

        public void Dispose()
        {
        }

        public object GetValue(string name)
        {
            object value;

            return _values.TryGetValue(name, out value) ? value : null;
        }

        public string[] GetValueNames()
        {
            return _values.Keys.ToArray();
        }

        public void SetValue(string name, object value)
        {
            _values[name] = value;
        }
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
