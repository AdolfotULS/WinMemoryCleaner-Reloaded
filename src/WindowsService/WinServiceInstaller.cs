using System;
using System.Collections;
using System.ComponentModel;
using System.Configuration.Install;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;

namespace RamSweep
{
    /// <summary>
    /// RamSweep Service Installer
    /// </summary>
    [RunInstaller(true)]
    public class WinServiceInstaller : Installer
    {
        private const FileSystemRights WriteRights = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteAttributes | FileSystemRights.WriteExtendedAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

        private static readonly SecurityIdentifier[] TrustedSids =
        {
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.CreatorOwnerSid, null),
            new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464")
        };

        private readonly ServiceInstaller _serviceInstaller;
        private readonly ServiceProcessInstaller _processInstaller;

        /// <summary>
        /// Initializes a new instance of the <see cref="WinServiceInstaller" /> class.
        /// </summary>
        public WinServiceInstaller()
        {
            _processInstaller = new ServiceProcessInstaller
            {
                Account = ServiceAccount.LocalSystem
            };

            _serviceInstaller = new ServiceInstaller
            {
                DelayedAutoStart = true,
                Description = Constants.App.Repository.Uri.ToString(),
                DisplayName = Constants.App.Title,
                ServiceName = Constants.App.Name,
                StartType = ServiceStartMode.Automatic
            };

            Installers.Add(_processInstaller);
            Installers.Add(_serviceInstaller);
        }

        /// <summary>
        /// Installs the service
        /// </summary>
        public static void Install()
        {
            var path = Assembly.GetExecutingAssembly().Location;

            EnsureSecureLocation(path);

            Uninstall();

            ManagedInstallerClass.InstallHelper(new[]
            {
                "/LogFile=" + Constants.App.Name + ".log",
                "/LogToConsole=true",
                path
            });
        }

        /// <summary>
        /// Refuses to install the service when a non-administrator can change the executable or its folder, because the service runs it as SYSTEM.
        /// </summary>
        /// <param name="path">The executable path.</param>
        /// <exception cref="InvalidOperationException">The executable or its folder can be changed by a non-administrator.</exception>
        internal static void EnsureSecureLocation(string path)
        {
            var directory = Path.GetDirectoryName(path);

            if (IsWritableByNonAdministrators(File.GetAccessControl(path)) || IsWritableByNonAdministrators(Directory.GetAccessControl(directory)))
                throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.InvariantCulture, "The service runs as SYSTEM, so it cannot be installed from a folder that non-administrators can change: {0}. Move {1} to a protected folder such as Program Files and run /Install again.", directory, Path.GetFileName(path)));
        }

        /// <summary>
        /// Determines whether a principal other than Administrators, SYSTEM or TrustedInstaller owns or can change the secured object.
        /// </summary>
        /// <param name="security">The file or directory security.</param>
        /// <returns><c>true</c> if a non-administrator can change the object; otherwise, <c>false</c>.</returns>
        internal static bool IsWritableByNonAdministrators(FileSystemSecurity security)
        {
            if (security == null)
                throw new ArgumentNullException("security");

            var owner = security.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;

            if (owner == null || !TrustedSids.Contains(owner))
                return true;

            return security.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Any(rule => rule.AccessControlType == AccessControlType.Allow
                    && (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0
                    && (rule.FileSystemRights & WriteRights) != 0
                    && !TrustedSids.Contains((SecurityIdentifier)rule.IdentityReference));
        }

        /// <summary>
        /// Raises the <see cref="E:System.Configuration.Install.Installer.AfterInstall" /> event.
        /// </summary>
        /// <param name="savedState">An <see cref="T:System.Collections.IDictionary" /> that contains the state of the computer after all the installers contained in the <see cref="P:System.Configuration.Install.Installer.Installers" /> property have completed their installations.</param>
        protected override void OnAfterInstall(IDictionary savedState)
        {
            base.OnAfterInstall(savedState);

            // Service recommended settings
            // Only the values the service strictly needs are written: memory areas, priority, notifications and other
            // user settings are shared with the app (HKLM) and are left as the user configured them
            Settings.AutoOptimizationInterval = Settings.AutoOptimizationInterval == 0 ? 24 : Settings.AutoOptimizationInterval;
            Settings.AutoOptimizationMemoryUsage = Settings.AutoOptimizationMemoryUsage == 0 ? 10 : Settings.AutoOptimizationMemoryUsage;
            Settings.RunOnStartup = false;
            Settings.SaveServiceSettings();

            // Remove run on startup
            App.RunOnStartup(false);

            // Start service after install
            using (var sc = new ServiceController(_serviceInstaller.ServiceName))
                sc.Start();
        }

        /// <summary>
        /// Raises the <see cref="E:System.Configuration.Install.Installer.BeforeInstall" /> event.
        /// </summary>
        /// <param name="savedState">An <see cref="T:System.Collections.IDictionary" /> that contains the state of the computer before the installers in the <see cref="P:System.Configuration.Install.Installer.Installers" /> property are installed. This <see cref="T:System.Collections.IDictionary" /> object should be empty at this point.</param>
        protected override void OnBeforeInstall(IDictionary savedState)
        {
            Context.Parameters["assemblypath"] = "\"" + Context.Parameters["assemblypath"] + "\" /Service";

            base.OnBeforeInstall(savedState);
        }

        /// <summary>
        /// Raises the <see cref="E:System.Configuration.Install.Installer.BeforeUninstall" /> event.
        /// </summary>
        /// <param name="savedState">An <see cref="T:System.Collections.IDictionary" /> that contains the state of the computer before the installers in the <see cref="P:System.Configuration.Install.Installer.Installers" /> property uninstall their installations.</param>
        protected override void OnBeforeUninstall(IDictionary savedState)
        {
            Context.Parameters["assemblypath"] = "\"" + Context.Parameters["assemblypath"] + "\" /Service";

            base.OnBeforeUninstall(savedState);
        }

        /// <summary>
        /// Uninstalls the service
        /// </summary>
        public static void Uninstall()
        {
            if (WinService.IsInstalled)
            {
                // Tools such as services.msc (mmc), Task Manager or Process Explorer are no longer killed here:
                // if one of them holds a handle to the service, the SCM just marks it for deletion and removes it once they close

                ManagedInstallerClass.InstallHelper(new[]
                {
                    "/Uninstall",
                    "/LogFile=" + Constants.App.Name + ".log",
                    "/LogToConsole=true",
                    Assembly.GetExecutingAssembly().Location
                });

                // Kill any remaining process (e.g. the service host), but never this process:
                // Install() calls Uninstall() first, so killing ourselves would abort the reinstall
                int currentProcessId;

                using (var currentProcess = Process.GetCurrentProcess())
                    currentProcessId = currentProcess.Id;

                var remainingProcesses = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Assembly.GetExecutingAssembly().Location));

                try
                {
                    foreach (var process in remainingProcesses)
                    {
                        try
                        {
                            if (process.Id != currentProcessId)
                                process.Kill();
                        }
                        catch
                        {
                            // ignored
                        }
                    }
                }
                finally
                {
                    Helper.DisposeProcesses(remainingProcesses);
                }
            }
        }
    }
}
