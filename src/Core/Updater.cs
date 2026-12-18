#nullable enable
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace RamSweep
{
    /// <summary>
    /// Updater
    /// </summary>
    public static class Updater
    {
        private static WebClient? _client;
        // A newer version waiting for the user to choose "Update now" or "Later"
        private static UpdateInfo? _offeredUpdate;
        private static DateTimeOffset _lastCheck = DateTimeOffset.MinValue;

        internal static ProcessStartInfo? Process;

        /// <summary>
        /// Update state carried between the asynchronous download stages (version, checksum, file)
        /// </summary>
        private sealed class UpdateInfo
        {
            public string[]? Args { get; set; }
            public Version? NewestVersion { get; set; }
            public string? Sha256 { get; set; }
            public string? TargetPath { get; set; }
            public string? TempDirectory { get; set; }
            public string? TempFile { get; set; }
        }

        /// <summary>
        /// Creates a unique update download folder under %ProgramData% that only Administrators and SYSTEM can change.
        /// </summary>
        /// <returns>The folder path.</returns>
        private static string CreateUpdateDirectory()
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Constants.App.Name + ".Update." + Path.GetRandomFileName());

            if (Directory.Exists(directory))
                throw new IOException("The update folder already exists: " + directory);

            new DirectoryInfo(directory).Create(CreateUpdateDirectorySecurity());

            return directory;
        }

        /// <summary>
        /// Gets the access control of the update download folder: full control for Administrators and SYSTEM only, without inheritance.
        /// </summary>
        /// <returns>The directory security.</returns>
        internal static DirectorySecurity CreateUpdateDirectorySecurity()
        {
            const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

            var security = new DirectorySecurity();

            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));

            return security;
        }

        /// <summary>
        /// An update moved from the download folder keeps that folder's permissions (only Administrators and SYSTEM), so the
        /// taskbar and Explorer, which do not run elevated, cannot read the exe and show it without an icon. Gives the exe the
        /// permissions of the folder it is in, like any downloaded file. Only an exe with exactly those permissions is changed.
        /// </summary>
        /// <param name="path">The exe path.</param>
        /// <returns><c>true</c> if the permissions were reset.</returns>
        internal static bool RepairUpdatedFileAccess(string? path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return false;

                var file = new FileInfo(path);
                var identities = file.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
                    .Cast<FileSystemAccessRule>()
                    .Select(rule => rule.IdentityReference)
                    .Distinct()
                    .ToList();

                var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

                if (identities.Count == 0 || identities.Any(identity => !identity.Equals(administrators) && !identity.Equals(system)))
                    return false;

                // No explicit rules and inheritance on: Windows gives the file the permissions of its folder again
                var security = new FileSecurity();
                security.SetAccessRuleProtection(false, false);
                file.SetAccessControl(security);

                return true;
            }
            catch (Exception ex)
            {
                Logger.Debug(ex);
                return false;
            }
        }

        private static void DeleteTempDirectory(UpdateInfo? updateInfo)
        {
            try
            {
                if (updateInfo != null && !string.IsNullOrEmpty(updateInfo.TempDirectory) && Directory.Exists(updateInfo.TempDirectory))
                    Directory.Delete(updateInfo.TempDirectory, true);
            }
            catch
            {
                // ignored
            }
        }

        private static void EnableTls()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | SecurityProtocolType.Tls13;
            }
            catch (Exception ex)
            {
                // .NET 4.5-4.7 does not know TLS 1.3
                if (ex is not (NotSupportedException or ArgumentException))
                    throw;

                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
        }

        private static bool IsNotFound(Exception exception)
        {
            for (var ex = exception; ex != null; ex = ex.InnerException)
            {
                if (ex is WebException { Response: HttpWebResponse { StatusCode: HttpStatusCode.NotFound } })
                    return true;
            }

            return false;
        }

        private static void OnChecksumDownloadCompleted(DownloadStringCompletedEventArgs e, UpdateInfo updateInfo)
        {
            if (e.Cancelled)
            {
                DeleteTempDirectory(updateInfo);
                return;
            }

            if (e.Error != null)
            {
                // A public key token alone does not prove the file was signed, so the checksum is mandatory
                if (IsNotFound(e.Error))
                    Logger.Warning("SHA256 checksum file not found. Update skipped.");
                else
                    Logger.Error(new Exception("Checksum download failed.", e.Error));

                SuggestManualDownload(updateInfo);
                DeleteTempDirectory(updateInfo);
                Reset();
                return;
            }
            else
            {
                var checksum = ParseSha256(e.Result);

                if (checksum == null)
                    throw new Exception("Invalid SHA256 checksum file.");

                updateInfo.Sha256 = checksum;
            }

            // _client is assigned in Update() before any download starts; Reset() clears it only when the update flow ends
            _client!.DownloadFileAsync(Constants.App.Repository.LatestExeUri, updateInfo.TempFile, updateInfo);
        }

        /// <summary>
        /// Parses a SHA256 checksum file: "&lt;hash&gt;", "&lt;hash&gt;  &lt;file&gt;" or "&lt;hash&gt; *&lt;file&gt;" (sha256sum format).
        /// </summary>
        /// <param name="content">The checksum file content.</param>
        /// <returns>The 64-character hexadecimal hash, or <c>null</c> when the content is not a valid checksum.</returns>
        internal static string? ParseSha256(string? content)
        {
            var checksum = (content ?? string.Empty).Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

            return checksum != null && Regex.IsMatch(checksum, "^[0-9a-fA-F]{64}$") ? checksum : null;
        }

        private static void OnFileDownloadCompleted(object sender, AsyncCompletedEventArgs e)
        {
            var updateInfo = e.UserState as UpdateInfo;

            try
            {
                if (e.Error != null)
                    throw new Exception("File download failed.", e.Error);

                if (e.Cancelled || updateInfo == null)
                {
                    DeleteTempDirectory(updateInfo);
                    return;
                }

                string? reason;

                if (!Verify(updateInfo, out reason))
                {
                    Logger.Error("Update rejected: " + reason);

                    SuggestManualDownload(updateInfo);
                    DeleteTempDirectory(updateInfo);
                    Reset();
                    return;
                }

                int processId;

                using (var currentProcess = System.Diagnostics.Process.GetCurrentProcess())
                    processId = currentProcess.Id;

                var args = string.Join(" ", (updateInfo.Args ?? new string[0]).Select(arg => "\"" + arg.Replace("\"", string.Empty) + "\"").ToArray());

                // Without a tray next to the app, the new version starts by itself
                var start = string.Format(CultureInfo.InvariantCulture, @"start """" ""{0}"" ""/{1}"" {2}", updateInfo.TargetPath, updateInfo.NewestVersion, args);
                var tray = StartupTask.GetTaskPath(updateInfo.TargetPath!);

                // With the tray, it is replaced too (both or neither) and the new tray opens the new window
                if (!string.Equals(tray, updateInfo.TargetPath, StringComparison.OrdinalIgnoreCase))
                {
                    var trayTemp = Path.Combine(updateInfo.TempDirectory!, Constants.App.TrayExecutable);
                    string? trayReason;

                    if (!DownloadTray(Constants.App.Repository.LatestTrayUri, Constants.App.Repository.LatestTraySha256Uri, trayTemp, out trayReason))
                    {
                        Logger.Error("Update rejected: tray " + trayReason);

                        SuggestManualDownload(updateInfo);
                        DeleteTempDirectory(updateInfo);
                        Reset();
                        return;
                    }

                    var killTrays = string.Concat(GetTrayProcessIds(tray).Select(id => string.Format(CultureInfo.InvariantCulture, "taskkill /f /pid {0} >nul 2>&1 & ", id)).ToArray());

                    start = string.Format(CultureInfo.InvariantCulture, @"{0}ping -n 2 127.0.0.1 >nul & (move /y ""{1}"" ""{2}"" >nul 2>&1 || (ping -n 3 127.0.0.1 >nul & move /y ""{1}"" ""{2}"" >nul 2>&1)) & start """" ""{2}"" /Window ""/{3}"" {4}", killTrays, trayTemp, tray, updateInfo.NewestVersion, args);
                }

                Process = new ProcessStartInfo
                {
                    // Kill only this instance, wait for it to release the file, retry the move a few times, then start the new version
                    // (the download folder is removed last: the tray is moved out of it)
                    Arguments = string.Format
                    (
                        CultureInfo.InvariantCulture,
                        @"/c taskkill /f /pid {0} >nul 2>&1 & ping -n 3 127.0.0.1 >nul & (move /y ""{1}"" ""{2}"" >nul 2>&1 || (ping -n 3 127.0.0.1 >nul & move /y ""{1}"" ""{2}"" >nul 2>&1) || (ping -n 6 127.0.0.1 >nul & move /y ""{1}"" ""{2}"" >nul 2>&1)) & {4} & rmdir /s /q ""{3}""",
                        processId,
                        updateInfo.TempFile,
                        updateInfo.TargetPath,
                        updateInfo.TempDirectory,
                        start
                    ),
                    CreateNoWindow = true,
                    FileName = Helper.GetSystemExecutablePath("cmd.exe"),
                    RedirectStandardError = false,
                    RedirectStandardInput = false,
                    RedirectStandardOutput = false,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                App.Shutdown();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);

                SuggestManualDownload(updateInfo);
                DeleteTempDirectory(updateInfo);
                Reset();
            }
        }

        /// <summary>
        /// Puts the tray of this exact version next to an app that has none (updated from 3.0, whose updater only replaced
        /// the app), on Windows 10 or later. It is used from the next start; until then the app runs as before.
        /// </summary>
        /// <param name="appPath">The app executable path.</param>
        /// <param name="version">The app version.</param>
        /// <returns><c>true</c> if the tray was installed now.</returns>
        internal static bool InstallMissingTray(string appPath, Version version)
        {
            var folder = Path.GetDirectoryName(appPath);

            if (Environment.OSVersion.Version.Major < 10 || string.IsNullOrEmpty(folder))
                return false;

            var tray = Path.Combine(folder, Constants.App.TrayExecutable);

            if (File.Exists(tray))
                return false;

            var temp = tray + ".download";
            string? reason;

            try
            {
                if (DownloadTray(Constants.App.Repository.TrayUri(version, false), Constants.App.Repository.TrayUri(version, true), temp, out reason))
                {
                    File.Move(temp, tray);
                    Logger.Information("Tray installed next to the app: " + tray);
                    return true;
                }
            }
            catch (Exception ex)
            {
                reason = ex.GetMessage();
            }

            Logger.Warning("Tray not installed: " + reason);

            try
            {
                File.Delete(temp);
            }
            catch
            {
                // A leftover download is replaced on the next try
            }

            return false;
        }

        /// <summary>
        /// Downloads a tray and checks it against its published SHA256 checksum (mandatory, as for the app).
        /// </summary>
        /// <param name="uri">The tray to download.</param>
        /// <param name="sha256Uri">Its SHA256 checksum file.</param>
        /// <param name="path">Where to save it.</param>
        /// <param name="reason">Why it was rejected.</param>
        /// <returns><c>true</c> if it is downloaded and verified.</returns>
        private static bool DownloadTray(Uri uri, Uri sha256Uri, string path, out string? reason)
        {
            try
            {
                using (var client = new WebClient())
                {
                    var checksum = ParseSha256(client.DownloadString(sha256Uri));

                    if (checksum == null)
                    {
                        reason = "SHA256 checksum missing.";
                        return false;
                    }

                    client.DownloadFile(uri, path);

                    using (var algorithm = SHA256.Create())
                    using (var stream = File.OpenRead(path))
                    {
                        if (!BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-", string.Empty).Equals(checksum, StringComparison.OrdinalIgnoreCase))
                        {
                            reason = "SHA256 checksum mismatch.";
                            return false;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                reason = ex.GetMessage();
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>
        /// The running trays of this app (the given exe) in this Windows session.
        /// </summary>
        /// <param name="trayPath">The tray next to the app.</param>
        /// <returns>Their process IDs.</returns>
        private static int[] GetTrayProcessIds(string trayPath)
        {
            int sessionId;

            using (var currentProcess = System.Diagnostics.Process.GetCurrentProcess())
                sessionId = currentProcess.SessionId;

            return System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(trayPath)).Where(process =>
            {
                using (process)
                {
                    try
                    {
                        return process.SessionId == sessionId && string.Equals(process.MainModule?.FileName, trayPath, StringComparison.OrdinalIgnoreCase);
                    }
                    catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException)
                    {
                        // It exited, or cannot be read
                        return false;
                    }
                }
            }).Select(process => process.Id).ToArray();
        }

        private static void OnStringDownloadCompleted(object sender, DownloadStringCompletedEventArgs e)
        {
            var updateInfo = e.UserState as UpdateInfo;

            try
            {
                if (updateInfo == null)
                    return;

                // The version is only known after the first stage, so its absence identifies the version check
                if (updateInfo.NewestVersion == null)
                    OnVersionCheckCompleted(e, updateInfo);
                else
                    OnChecksumDownloadCompleted(e, updateInfo);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);

                SuggestManualDownload(updateInfo);
                DeleteTempDirectory(updateInfo);
                Reset();
            }
        }

        private static void OnVersionCheckCompleted(DownloadStringCompletedEventArgs e, UpdateInfo updateInfo)
        {
            if (e.Error != null)
                throw new Exception("Version check failed.", e.Error);

            if (e.Cancelled)
                return;

            var assemblyInfo = e.Result;
            var assemblyVersionMatch = Regex.Match(assemblyInfo, @"AssemblyVersion\(""(.*)""\)\]");

            if (!assemblyVersionMatch.Success)
                return;

            var newestVersion = Version.Parse(assemblyVersionMatch.Groups[1].Value);

            if (App.Version >= newestVersion)
            {
                Reset();
                return;
            }

            updateInfo.NewestVersion = newestVersion;

            // Ask first: closing the app to install without warning looks like a crash
            _offeredUpdate = updateInfo;

            DependencyInjection.Container.Resolve<INotificationService>().Ask
            (
                string.Format(Localizer.Culture, Localizer.String.UpdateAvailable, FormatVersion(newestVersion)),
                Localizer.String.UpdateNow,
                Install,
                Localizer.String.Later,
                Postpone
            );
        }

        private static string FormatVersion(Version version)
        {
            return string.Format(Localizer.Culture, Constants.App.VersionFormat, version.Major, version.Minor, version.Build);
        }

        /// <summary>
        /// "Update now": downloads the offered version, verifies it and restarts the app with it.
        /// </summary>
        internal static void Install()
        {
            var updateInfo = _offeredUpdate;

            _offeredUpdate = null;

            if (updateInfo == null || updateInfo.NewestVersion == null || _client == null)
                return;

            try
            {
                var tempDirectory = CreateUpdateDirectory();

                updateInfo.TargetPath = App.Path;
                updateInfo.TempDirectory = tempDirectory;
                updateInfo.TempFile = Path.Combine(tempDirectory, Path.GetFileName(App.Path));

                DependencyInjection.Container.Resolve<INotificationService>().Notify(string.Format(Localizer.Culture, Localizer.String.Updating, FormatVersion(updateInfo.NewestVersion)), null, 30, Enums.Icon.Notification.Information);

                _client.DownloadStringAsync(Constants.App.Repository.LatestSha256Uri, updateInfo);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);

                SuggestManualDownload(updateInfo);
                DeleteTempDirectory(updateInfo);
                Reset();
            }
        }

        /// <summary>
        /// "Later": forgets the offered version; the next check (one interval later) asks again.
        /// </summary>
        internal static void Postpone()
        {
            _offeredUpdate = null;
            Reset();
        }

        /// <summary>
        /// A newer version exists but could not be installed automatically: the notification links to the latest release on GitHub to download it by hand.
        /// </summary>
        private static void SuggestManualDownload(UpdateInfo? updateInfo)
        {
            // Without a newer version (the version check itself failed) there is nothing to suggest
            if (updateInfo?.NewestVersion == null)
                return;

            try
            {
                var version = FormatVersion(updateInfo.NewestVersion);

                DependencyInjection.Container.Resolve<INotificationService>().Notify(string.Format(Localizer.Culture, Localizer.String.UpdateFailed, version), Constants.App.Title, 10, Enums.Icon.Notification.Warning, Constants.App.Repository.LatestReleaseUri);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        private static void Reset()
        {
            try
            {
                if (_client != null)
                    _client.Dispose();
            }
            finally
            {
                _client = null;
            }

            Process = null;
        }

        /// <summary>
        /// Verifies the downloaded file: version, strong-name public key token and, when published, SHA256 checksum.
        /// </summary>
        private static bool Verify(UpdateInfo updateInfo, out string? reason)
        {
            try
            {
                if (!File.Exists(updateInfo.TempFile))
                {
                    reason = "downloaded file not found.";
                    return false;
                }

                var downloadedAssembly = AssemblyName.GetAssemblyName(updateInfo.TempFile);

                // NewestVersion is set by the version check, which always precedes the file download being verified
                if (!updateInfo.NewestVersion!.Equals(downloadedAssembly.Version))
                {
                    reason = string.Format(CultureInfo.InvariantCulture, "version mismatch (expected {0}, got {1}).", updateInfo.NewestVersion, downloadedAssembly.Version);
                    return false;
                }

                var expectedToken = Assembly.GetExecutingAssembly().GetName().GetPublicKeyToken();
                var downloadedToken = downloadedAssembly.GetPublicKeyToken();

                if (expectedToken == null || expectedToken.Length == 0 || downloadedToken == null || !expectedToken.SequenceEqual(downloadedToken))
                {
                    reason = "strong-name public key token mismatch.";
                    return false;
                }

                if (string.IsNullOrEmpty(updateInfo.Sha256))
                {
                    reason = "SHA256 checksum missing.";
                    return false;
                }

                {
                    string sha256;

                    using (var algorithm = SHA256.Create())
                    using (var stream = File.OpenRead(updateInfo.TempFile))
                        sha256 = BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-", string.Empty);

                    if (!sha256.Equals(updateInfo.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        reason = "SHA256 checksum mismatch.";
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                reason = ex.GetMessage();
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>
        /// Check for new version and update if available
        /// </summary>
        public static void Update(params string[]? args)
        {
            try
            {
                // Auto update disabled (or not supported): never check nor install
                if (!Settings.AutoUpdate || !Helper.IsAutoUpdateSupported)
                    return;

                // The user has not answered the last offer yet
                if (_offeredUpdate != null)
                    return;

                // Check at most once per interval
                if (DateTimeOffset.Now.Subtract(_lastCheck).TotalHours < Constants.App.AutoUpdateInterval)
                    return;

                _lastCheck = DateTimeOffset.Now;

                Reset();

                _client = new WebClient();
                _client.DownloadFileCompleted += new AsyncCompletedEventHandler(OnFileDownloadCompleted);
                _client.DownloadStringCompleted += new DownloadStringCompletedEventHandler(OnStringDownloadCompleted);

                ServicePointManager.DefaultConnectionLimit = 10;
                ServicePointManager.Expect100Continue = true;
                EnableTls();

                _client.DownloadStringAsync(Constants.App.Repository.AssemblyInfoUri, new UpdateInfo { Args = args ?? new string[0] });
            }
            catch (Exception ex)
            {
                Logger.Error(ex);

                Reset();
            }
        }
    }
}
