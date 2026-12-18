#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Security.Principal;

namespace RamSweep
{
    /// <summary>
    /// Creates and deletes the scheduled task that starts the app at logon.
    /// </summary>
    internal static class StartupTask
    {
        /// <summary>
        /// Creates or deletes the startup task. Errors are logged, never thrown.
        /// </summary>
        /// <param name="enable">if set to <c>true</c> the task is created; otherwise, it is deleted.</param>
        public static void Set(bool enable)
        {
            try
            {
                if (enable)
                    Create();
                else
                    Delete();
            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Localizer.Culture, "An error occurred while managing the scheduled task for app startup. Error: {0}", e.GetMessage()));
            }
        }

        /// <summary>
        /// Checks that the startup task can point to a path: an .exe file outside the temporary folder.
        /// A task that points to a leftover update file (such as RamSweep.exe.3.0.8.0.new) makes Windows ask, at every sign-in, which app opens it.
        /// </summary>
        /// <param name="path">The executable path.</param>
        /// <param name="tempPath">The temporary folder.</param>
        /// <returns><c>true</c> if the task can point to the path; otherwise, <c>false</c>.</returns>
        internal static bool IsValidTaskPath(string path, string tempPath)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return false;

            if (string.IsNullOrWhiteSpace(tempPath))
                return true;

            var folder = Path.GetFullPath(tempPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

            return !Path.GetFullPath(path).StartsWith(folder, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The executable the startup task runs: the tray process (rust/tray) when it is next to the app, so only it stays
        /// in memory after sign-in and the window opens on demand; otherwise the app itself.
        /// </summary>
        /// <param name="appPath">The app executable path.</param>
        /// <returns>The executable path for the task.</returns>
        internal static string GetTaskPath(string appPath)
        {
            var folder = Path.GetDirectoryName(appPath);

            if (string.IsNullOrEmpty(folder))
                return appPath;

            var trayPath = Path.Combine(folder, Constants.App.TrayExecutable);

            return File.Exists(trayPath) ? trayPath : appPath;
        }

        /// <summary>
        /// Builds the task definition. Every value is XML-escaped, because paths and user names may contain characters such as &amp; or &lt;.
        /// </summary>
        /// <param name="title">The task description title.</param>
        /// <param name="path">The executable path.</param>
        /// <param name="userId">The user SID for the principal.</param>
        /// <param name="author">The task author.</param>
        /// <param name="date">The registration date.</param>
        /// <param name="userName">The DOMAIN\user name for the logon trigger.</param>
        /// <returns>The task XML, declared as UTF-16.</returns>
        internal static string CreateTaskXml(string title, string path, string userId, string author, DateTime date, string userName)
        {
            return string.Format
            (
                CultureInfo.InvariantCulture,
                @"<?xml version=""1.0"" encoding=""UTF-16""?>
                        <Task version=""1.2""
	                                xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
	                                <RegistrationInfo>
		                                <Author>{3}</Author>
		                                <Description>Runs {0} at logon.</Description>
		                                <Date>{4}</Date>
	                                </RegistrationInfo>
	                                <Triggers>
		                                <LogonTrigger>
			                                <Enabled>true</Enabled>
			                                <UserId>{5}</UserId>
		                                </LogonTrigger>
	                                </Triggers>
	                                <Principals>
		                                <Principal id=""Author"">
			                                <UserId>{2}</UserId>
			                                <LogonType>InteractiveToken</LogonType>
			                                <RunLevel>HighestAvailable</RunLevel>
		                                </Principal>
	                                </Principals>
	                                <Settings>
		                                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
		                                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
		                                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
		                                <AllowHardTerminate>true</AllowHardTerminate>
		                                <StartWhenAvailable>true</StartWhenAvailable>
		                                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
		                                <IdleSettings>
			                                <WaitTimeout>PT10M</WaitTimeout>
			                                <StopOnIdleEnd>false</StopOnIdleEnd>
			                                <RestartOnIdle>false</RestartOnIdle>
		                                </IdleSettings>
		                                <AllowStartOnDemand>true</AllowStartOnDemand>
		                                <Enabled>true</Enabled>
		                                <Hidden>false</Hidden>
		                                <RunOnlyIfIdle>false</RunOnlyIfIdle>
		                                <WakeToRun>false</WakeToRun>
		                                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
		                                <Priority>7</Priority>
	                                </Settings>
	                                <Actions Context=""Author"">
		                                <Exec>
			                                <Command>""{1}""</Command>
		                                </Exec>
	                                </Actions>
                        </Task>",
                SecurityElement.Escape(title),
                SecurityElement.Escape(path),
                SecurityElement.Escape(userId),
                SecurityElement.Escape(author),
                SecurityElement.Escape(date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
                SecurityElement.Escape(userName)
            );
        }

        /// <summary>
        /// Creates the task from its XML definition, or with the basic schtasks options when that fails.
        /// </summary>
        private static void Create()
        {
            var path = GetTaskPath(App.Path);

            if (!IsValidTaskPath(path, Path.GetTempPath()))
            {
                Logger.Warning(string.Format(CultureInfo.InvariantCulture, "The startup task was not changed, because the app is not running from an .exe file outside the temporary folder: {0}", path));
                return;
            }

            string userId;
            string userName;

            using (var identity = WindowsIdentity.GetCurrent())
            {
                userId = identity.User.Value;
                userName = identity.Name;
            }

            if (CreateFromXml(path, userId, userName))
                return;

            Logger.Information("Attempting basic fallback method to create startup task.");

            string errorMessage;

            if (RunSchtasks(string.Format(CultureInfo.InvariantCulture, @"/CREATE /F /SC ONLOGON /RL HIGHEST /IT /TN ""{0}"" /TR ""\""{1}\"""" /RU ""{2}""", Constants.App.Title, path, userName), out errorMessage) != Constants.Windows.SystemErrorCode.ErrorSuccess)
                Logger.Error(string.Format(Localizer.Culture, "Fallback task creation also failed for '{0}'. Error: {1}", Constants.App.Title, errorMessage));
        }

        /// <summary>
        /// Creates the task from a temporary XML file, written as UTF-16 because the XML declares it.
        /// </summary>
        /// <param name="path">The executable the task starts.</param>
        /// <param name="userId">The user SID.</param>
        /// <param name="userName">The DOMAIN\user name.</param>
        /// <returns><c>true</c> if the task was created; otherwise, <c>false</c>.</returns>
        private static bool CreateFromXml(string path, string userId, string userName)
        {
            string? tempXmlFile = null;

            try
            {
                var author = string.Format(CultureInfo.InvariantCulture, "WMC {0} ({1})", string.Format(Localizer.Culture, Constants.App.VersionFormat, App.Version.Major, App.Version.Minor, App.Version.Build), Environment.UserName);
                var taskXml = CreateTaskXml(Constants.App.Title, path, userId, author, DateTime.Now, userName);

                tempXmlFile = Path.GetTempFileName();

                File.WriteAllText(tempXmlFile, taskXml, System.Text.Encoding.Unicode);

                string errorMessage;

                if (RunSchtasks(string.Format(CultureInfo.InvariantCulture, @"/CREATE /F /TN ""{0}"" /XML ""{1}""", Constants.App.Title, tempXmlFile), out errorMessage) == Constants.Windows.SystemErrorCode.ErrorSuccess)
                    return true;

                Logger.Error(string.Format(Localizer.Culture, "XML task creation failed (will attempt fallback). Error: {0}", errorMessage));
            }
            catch (Exception ex)
            {
                Logger.Error(string.Format(Localizer.Culture, "An exception occurred during XML task creation (will attempt fallback): {0}", ex.GetMessage()));
            }
            finally
            {
                if (tempXmlFile != null)
                    Helper.DeleteFile(tempXmlFile);
            }

            return false;
        }

        /// <summary>
        /// Deletes the task.
        /// </summary>
        private static void Delete()
        {
            Delete(Constants.App.Title);
        }

        /// <summary>
        /// Deletes the task with the given name.
        /// </summary>
        /// <param name="title">The task name.</param>
        /// <returns><c>true</c> if the task existed and was deleted; otherwise, <c>false</c>.</returns>
        internal static bool Delete(string title)
        {
            var deleteStartInfo = new ProcessStartInfo(Helper.GetSystemExecutablePath("schtasks.exe"))
            {
                Arguments = string.Format(CultureInfo.InvariantCulture, @"/DELETE /F /TN ""{0}""", title),
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var deleteProcess = Process.Start(deleteStartInfo);
            deleteProcess.WaitForExit();

            return deleteProcess.ExitCode == 0;
        }

        /// <summary>
        /// Runs schtasks.exe from the system directory.
        /// </summary>
        /// <param name="arguments">The schtasks arguments.</param>
        /// <param name="errorMessage">The standard error output.</param>
        /// <returns>The exit code.</returns>
        private static int RunSchtasks(string arguments, out string errorMessage)
        {
            var startInfo = new ProcessStartInfo(Helper.GetSystemExecutablePath("schtasks.exe"))
            {
                Arguments = arguments,
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardError = true
            };

            using var process = Process.Start(startInfo);
            errorMessage = process.StandardError.ReadToEnd();
            process.WaitForExit();

            return process.ExitCode;
        }
    }
}
