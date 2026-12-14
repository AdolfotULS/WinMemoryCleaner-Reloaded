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

namespace WinMemoryCleaner
{
    /// <summary>
    /// Updater
    /// </summary>
    public static class Updater
    {
        private static WebClient _client;
        private static DateTimeOffset _lastCheck = DateTimeOffset.MinValue;

        internal static ProcessStartInfo Process;

        /// <summary>
        /// Update state carried between the asynchronous download stages (version, checksum, file)
        /// </summary>
        private sealed class UpdateInfo
        {
            public string[] Args { get; set; }
            public Version NewestVersion { get; set; }
            public string Sha256 { get; set; }
            public string TargetPath { get; set; }
            public string TempDirectory { get; set; }
            public string TempFile { get; set; }
        }

        /// <summary>
        /// Creates a unique download folder that only administrators (elevated) and SYSTEM can change.
        /// The file is verified here and moved over the app later by an elevated process. In %TEMP% a non-elevated process
        /// of the same user could swap it in between (TOCTOU). A random folder directly under %ProgramData% cannot be
        /// pre-created or renamed by standard users, and its protected ACL blocks writes from non-elevated processes.
        /// </summary>
        /// <returns>The folder path.</returns>
        private static string CreateUpdateDirectory()
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), Constants.App.Name + ".Update." + Path.GetRandomFileName());

            // A folder with this random name must not exist yet: if it does, someone else created it
            if (Directory.Exists(directory))
                throw new IOException("The update folder already exists: " + directory);

            Directory.CreateDirectory(directory, CreateUpdateDirectorySecurity());

            return directory;
        }

        /// <summary>
        /// Gets the access control for the update download folder: full control for Administrators and SYSTEM only,
        /// with inheritance from the parent folder disabled.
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

        private static void DeleteTempDirectory(UpdateInfo updateInfo)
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
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072 | (SecurityProtocolType)12288; // TLS 1.2 | TLS 1.3
            }
            catch (Exception ex)
            {
                // .NET 4.5-4.7 does not know TLS 1.3
                if (!(ex is NotSupportedException) && !(ex is ArgumentException))
                    throw;

                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // TLS 1.2
            }
        }

        private static bool IsNotFound(Exception exception)
        {
            for (var ex = exception; ex != null; ex = ex.InnerException)
            {
                var webException = ex as WebException;

                if (webException == null)
                    continue;

                var response = webException.Response as HttpWebResponse;

                if (response != null && response.StatusCode == HttpStatusCode.NotFound)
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

                DeleteTempDirectory(updateInfo);
                Reset();
                return;
            }
            else
            {
                // Accepts "<hash>", "<hash>  <file>" and "<hash> *<file>" (sha256sum format)
                var checksum = (e.Result ?? string.Empty).Split(new[] { ' ', '\t', '\r', '\n', '*' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

                if (checksum == null || !Regex.IsMatch(checksum, "^[0-9a-fA-F]{64}$"))
                    throw new Exception("Invalid SHA256 checksum file.");

                updateInfo.Sha256 = checksum;
            }

            _client.DownloadFileAsync(Constants.App.Repository.LatestExeUri, updateInfo.TempFile, updateInfo);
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

                string reason;

                if (!Verify(updateInfo, out reason))
                {
                    Logger.Error("Update rejected: " + reason);

                    DeleteTempDirectory(updateInfo);
                    Reset();
                    return;
                }

                int processId;

                using (var currentProcess = System.Diagnostics.Process.GetCurrentProcess())
                    processId = currentProcess.Id;

                var args = string.Join(" ", (updateInfo.Args ?? new string[0]).Select(arg => "\"" + arg.Replace("\"", string.Empty) + "\"").ToArray());

                Process = new ProcessStartInfo
                {
                    // Kill only this instance, wait for it to release the file, retry the move a few times, then start the new version
                    Arguments = string.Format
                    (
                        CultureInfo.InvariantCulture,
                        @"/c taskkill /f /pid {0} >nul 2>&1 & ping -n 3 127.0.0.1 >nul & (move /y ""{1}"" ""{2}"" >nul 2>&1 || (ping -n 3 127.0.0.1 >nul & move /y ""{1}"" ""{2}"" >nul 2>&1) || (ping -n 6 127.0.0.1 >nul & move /y ""{1}"" ""{2}"" >nul 2>&1)) & rmdir /s /q ""{3}"" & start """" ""{2}"" ""/{4}"" {5}",
                        processId,
                        updateInfo.TempFile,
                        updateInfo.TargetPath,
                        updateInfo.TempDirectory,
                        updateInfo.NewestVersion,
                        args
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

                DeleteTempDirectory(updateInfo);
                Reset();
            }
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

            // Unique folder per download, so a stale or planted file is never reused
            var tempDirectory = CreateUpdateDirectory();

            updateInfo.NewestVersion = newestVersion;
            updateInfo.TargetPath = App.Path;
            updateInfo.TempDirectory = tempDirectory;
            updateInfo.TempFile = Path.Combine(tempDirectory, Path.GetFileName(App.Path));

            _client.DownloadStringAsync(Constants.App.Repository.LatestSha256Uri, updateInfo);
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
        private static bool Verify(UpdateInfo updateInfo, out string reason)
        {
            try
            {
                if (!File.Exists(updateInfo.TempFile))
                {
                    reason = "downloaded file not found.";
                    return false;
                }

                var downloadedAssembly = AssemblyName.GetAssemblyName(updateInfo.TempFile);

                if (!updateInfo.NewestVersion.Equals(downloadedAssembly.Version))
                {
                    reason = string.Format(CultureInfo.InvariantCulture, "version mismatch (expected {0}, got {1}).", updateInfo.NewestVersion, downloadedAssembly.Version);
                    return false;
                }

                // Sanity check only, not proof of origin: WinMemoryCleaner.snk (the full key pair) is public in the repository,
                // so anyone can sign an executable with this token. Authenticity relies on HTTPS and the SHA256 checksum below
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
        public static void Update(params string[] args)
        {
            try
            {
                // Auto update disabled (or not supported): never check nor install
                if (!Settings.AutoUpdate || !Helper.IsAutoUpdateSupported)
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
