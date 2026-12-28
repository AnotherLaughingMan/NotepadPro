using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Versioning;

namespace InstallMe.Lite
{
    [SupportedOSPlatform("windows")]
    public static class Uninstaller
    {
        private static string UninstallRegKey => InstallerProfile.UninstallRegistryPath;
        private const string StartupRegKey = "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run";
        private static readonly string[] AppNameKeywords = InstallerProfile.RegistryKeywords;
        public static Action<string>? LogSink;

        private static void Log(string message)
        {
            try { LogSink?.Invoke(message); } catch { }
        }

        public static int RunFromArgs()
        {
            try
            {
                var installPath = ReadInstallPathFromRegistry();
                if (string.IsNullOrEmpty(installPath) || !Directory.Exists(installPath))
                {
                    RemoveShortcuts();
                    RemoveFromStartup();
                    RemoveTaskbarPins();
                    CleanupTrayIconSettings();
                    RemoveAllRegistryEntries();
                    RemoveRegistryKey();
                    return 0;
                }

                // Attempt to stop running processes that might lock files
                TryKillProcessesUsingPath(installPath);

                RemoveFromStartup();
                RemoveTaskbarPins();
                CleanupTrayIconSettings();
                RemoveShortcuts();

                // Attempt to delete directory with retries
                if (!TryDeleteDirectoryWithRetries(installPath, 5, TimeSpan.FromSeconds(1)))
                {
                    MoveToTempAndScheduleDelete(installPath);
                }

                RemoveAllRegistryEntries();
                RemoveRegistryKey();

                return 0;
            }
            catch
            {
                return 2;
            }
        }

        public static void WriteInstallPathToRegistry(string path)
        {
            var installPath = Path.GetFullPath(path);
            var exe = Path.Combine(installPath, InstallerProfile.InstallerExeName);
            using var key = Registry.CurrentUser.CreateSubKey(UninstallRegKey)
                ?? throw new InvalidOperationException("Could not create the Notepad Pro uninstall registration.");

            key.SetValue("DisplayName", InstallerProfile.AppDisplayName);
            key.SetValue("DisplayVersion", InstallerProfile.InstallerVersion);
            key.SetValue("Publisher", InstallerProfile.InstallerPublisher);
            key.SetValue("InstallLocation", installPath);
            key.SetValue("DisplayIcon", $"\"{Path.Combine(installPath, InstallerProfile.AppExeName)}\",0");
            key.SetValue("UninstallString", $"\"{exe}\" /uninstall");
            key.SetValue("QuietUninstallString", $"\"{exe}\" /uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            Log("Registry: Set uninstall info (HKCU) at " + UninstallRegKey);
        }

        private static string? ReadInstallPathFromRegistry()
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegKey);
            return key?.GetValue("InstallLocation") as string;
        }

        public static string? GetInstallPath()
        {
            return ReadInstallPathFromRegistry();
        }

        private static void MoveToTempAndScheduleDelete(string path)
        {
            if (!Directory.Exists(path)) return;

            var deletePath = path;
            var tempPath = Path.Combine(Path.GetTempPath(), InstallerProfile.TempUninstallPrefix + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.Move(path, tempPath);
                deletePath = tempPath;
                Log("Files: Moved locked install folder to " + tempPath);
            }
            catch (Exception ex)
            {
                Log("Files: Could not move locked install folder; will retry deleting it after uninstall exits: " + ex.Message);
            }

            try
            {
                ScheduleDirectoryDelete(deletePath);
            }
            catch
            {
                if (!string.Equals(deletePath, path, StringComparison.OrdinalIgnoreCase) && Directory.Exists(deletePath))
                {
                    Directory.Move(deletePath, path);
                }

                throw;
            }
        }

        private static void ScheduleDirectoryDelete(string path)
        {
            var scriptPath = Path.Combine(Path.GetTempPath(), InstallerProfile.TempUninstallPrefix + Guid.NewGuid().ToString("N") + ".ps1");
            var escapedPath = Path.GetFullPath(path).Replace("'", "''");
            var script = $"$target = '{escapedPath}'{Environment.NewLine}" +
                         "for ($attempt = 0; $attempt -lt 30 -and (Test-Path -LiteralPath $target); $attempt++) {" + Environment.NewLine +
                         "    try { Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction Stop } catch {}" + Environment.NewLine +
                         "    if (Test-Path -LiteralPath $target) { Start-Sleep -Seconds 2 }" + Environment.NewLine +
                         "}" + Environment.NewLine +
                         "try { Remove-Item -LiteralPath $PSCommandPath -Force } catch {}" + Environment.NewLine;

            try
            {
                File.WriteAllText(scriptPath, script);
                var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                var startInfo = new ProcessStartInfo(powerShell)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                startInfo.ArgumentList.Add("-NoProfile");
                startInfo.ArgumentList.Add("-ExecutionPolicy");
                startInfo.ArgumentList.Add("Bypass");
                startInfo.ArgumentList.Add("-File");
                startInfo.ArgumentList.Add(scriptPath);

                if (Process.Start(startInfo) == null)
                {
                    throw new InvalidOperationException("Could not start the deferred install-folder cleanup process.");
                }
            }
            catch
            {
                try { File.Delete(scriptPath); } catch { }
                throw;
            }

            Log("Files: Scheduled retry cleanup for " + path);
        }

        private static void TryKillProcessesUsingPath(string path)
        {
            try
            {
                var procs = Process.GetProcesses();
                foreach (var p in procs)
                {
                    try
                    {
                        if (p.Id == Environment.ProcessId) continue;

                        var mod = p.MainModule?.FileName;
                        if (string.IsNullOrEmpty(mod)) continue;
                        var root = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                            + Path.DirectorySeparatorChar;
                        var processPath = Path.GetFullPath(mod);
                        if (processPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        {
                            try { p.Kill(); p.WaitForExit(2000); } catch { }
                        }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
        }

        private static bool TryDeleteDirectoryWithRetries(string path, int attempts, TimeSpan delay)
        {
            for (int i = 0; i < attempts; i++)
            {
                try
                {
                    if (Directory.Exists(path)) Directory.Delete(path, true);
                    return true;
                }
                catch
                {
                    System.Threading.Thread.Sleep(delay);
                }
            }
            return !Directory.Exists(path);
        }

        // Public wrappers so UI code can use the safer uninstall helpers
        public static void StopProcesses(string path) => TryKillProcessesUsingPath(path);

        public static bool DeleteDirectoryWithRetries(string path, int attempts, TimeSpan delay) => TryDeleteDirectoryWithRetries(path, attempts, delay);

        public static void ScheduleDelete(string path) => MoveToTempAndScheduleDelete(path);

        public static void RemoveRegistryKey()
        {
            using var key = Registry.CurrentUser.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall", true);
            key?.DeleteSubKeyTree(InstallerProfile.UninstallRegistryKeyName, false);
            Log("Registry: Removed uninstall registration (HKCU) at " + UninstallRegKey);
        }

        public static void RemoveShortcutsNow()
        {
            try { RemoveShortcuts(); } catch { }
        }

        public static void CleanupRegistryHiveEntries()
        {
            try { RemoveAllRegistryEntries(); } catch { }
        }

        /// <summary>
        /// Removes all target-app entries from Windows startup
        /// </summary>
        public static void RemoveFromStartup()
        {
            // Remove from HKCU Run key
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(StartupRegKey, true);
                if (key != null)
                {
                    var valueNames = key.GetValueNames();
                    foreach (var valueName in valueNames)
                    {
                        if (ContainsAppKeyword(valueName))
                        {
                            try
                            {
                                key.DeleteValue(valueName, false);
                                Log("Registry: Removed HKCU Run value " + valueName);
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            // Remove from HKLM Run key (if exists)
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(StartupRegKey, true);
                if (key != null)
                {
                    var valueNames = key.GetValueNames();
                    foreach (var valueName in valueNames)
                    {
                        if (ContainsAppKeyword(valueName))
                        {
                            try
                            {
                                key.DeleteValue(valueName, false);
                                Log("Registry: Removed HKLM Run value " + valueName);
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            // Remove from Startup folder
            try
            {
                var startupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                var startupFiles = Directory.GetFiles(startupFolder, "*.lnk");
                foreach (var file in startupFiles)
                {
                    var fileName = Path.GetFileNameWithoutExtension(file);
                    if (ContainsAppKeyword(fileName))
                    {
                        try
                        {
                            File.Delete(file);
                            Log("File: Removed startup shortcut " + file);
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Complete uninstall including Windows 11 Apps and Startup removal
        /// </summary>
        public static void CompleteUninstall(string installPath)
        {
            // Stop processes
            TryKillProcessesUsingPath(installPath);

            // Remove from startup
            RemoveFromStartup();

            // Remove taskbar pins
            RemoveTaskbarPins();

            // Remove tray icon entries (Windows 11 Taskbar settings list)
            CleanupTrayIconSettings();

            // Remove shortcuts
            RemoveShortcuts();

            // Remove files
            if (!TryDeleteDirectoryWithRetries(installPath, 6, TimeSpan.FromSeconds(1)))
            {
                try { MoveToTempAndScheduleDelete(installPath); } catch { }
            }

            // Aggressive registry cleanup for Windows 11 Apps
            RemoveAllRegistryEntries();
        }

        /// <summary>
        /// Aggressively removes all target-app registry entries from all known locations
        /// </summary>
        private static void RemoveAllRegistryEntries()
        {
            var registryPaths = new[]
            {
                // Standard uninstall locations
                ("HKCU", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall"),
                ("HKLM", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall"),
                ("HKLM", "SOFTWARE\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall"),
                
                // Windows Installer paths
                ("HKCU", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Installer\\UserData"),
                ("HKLM", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Installer\\UserData"),
                
                // App Paths
                ("HKCU", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\App Paths"),
                ("HKLM", "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\App Paths"),
                
                // Applications
                ("HKCU", "SOFTWARE\\Classes\\Applications"),
                ("HKLM", "SOFTWARE\\Classes\\Applications"),
                
                // RegisteredApplications
                ("HKCU", "SOFTWARE\\RegisteredApplications"),
                ("HKLM", "SOFTWARE\\RegisteredApplications"),
                
                // Capabilities
                ("HKCU", "SOFTWARE\\Clients"),
                ("HKLM", "SOFTWARE\\Clients")
            };

            foreach (var (hive, path) in registryPaths)
            {
                try
                {
                    var baseKey = hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                    using var key = baseKey.OpenSubKey(path, true);
                    if (key == null) continue;

                    var subkeys = key.GetSubKeyNames().ToList();
                    foreach (var subkey in subkeys)
                    {
                        using var child = key.OpenSubKey(subkey);
                        if (IsUninstallSubkeyMatch(subkey, child) || ContainsAppKeyword(subkey))
                        {
                            try
                            {
                                key.DeleteSubKeyTree(subkey, false);
                                Log("Registry: Removed " + hive + "\\" + path + "\\" + subkey);
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }

            // Clean up any values (not just subkeys) that reference the target app
            CleanupRegistryValues();
        }

        /// <summary>
        /// Removes registry values that reference the target app
        /// </summary>
        private static void CleanupRegistryValues()
        {
            var valuePaths = new[]
            {
                ("HKCU", "SOFTWARE\\RegisteredApplications"),
                ("HKLM", "SOFTWARE\\RegisteredApplications")
            };

            foreach (var (hive, path) in valuePaths)
            {
                try
                {
                    var baseKey = hive == "HKCU" ? Registry.CurrentUser : Registry.LocalMachine;
                    using var key = baseKey.OpenSubKey(path, true);
                    if (key == null) continue;

                    var values = key.GetValueNames().ToList();
                    foreach (var value in values)
                    {
                        var valueData = key.GetValue(value)?.ToString() ?? string.Empty;
                        if (ContainsAppKeyword(value) || ContainsAppKeyword(valueData))
                        {
                            try
                            {
                                key.DeleteValue(value, false);
                                Log("Registry: Removed value " + hive + "\\" + path + " : " + value);
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// Remove all target-app shortcuts
        /// </summary>
        private static void RemoveShortcuts()
        {
            foreach (var shortcutName in InstallerProfile.ShortcutNames)
            {
                try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), shortcutName)); } catch { }
                try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), shortcutName)); } catch { }
                try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", shortcutName)); } catch { }
                try { File.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs", shortcutName)); } catch { }
            }
        }

        /// <summary>
        /// Removes pinned taskbar/start menu shortcuts for the target app
        /// </summary>
        public static void RemoveTaskbarPins()
        {
            var locations = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\StartMenu"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs")
            };

            foreach (var location in locations)
            {
                try
                {
                    if (!Directory.Exists(location)) continue;
                    foreach (var file in Directory.GetFiles(location, "*.lnk", SearchOption.TopDirectoryOnly))
                    {
                        var fileName = Path.GetFileNameWithoutExtension(file) ?? string.Empty;
                        if (ContainsAppKeyword(fileName))
                        {
                            try { File.Delete(file); } catch { }
                            Log("File: Removed pin/shortcut " + file);
                        }
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// Removes target-app entries from Windows tray icon settings list (Windows 10/11)
        /// </summary>
        public static void CleanupTrayIconSettings()
        {
            try { RemoveNotifyIconSettings(@"Control Panel\NotifyIconSettings"); } catch { }
            try { RemoveNotifyIconSettings(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\TrayNotify\NotifyIconSettings"); } catch { }
        }

        private static void RemoveNotifyIconSettings(string subKeyPath)
        {
            using var key = Registry.CurrentUser.OpenSubKey(subKeyPath, true);
            if (key == null) return;

            foreach (var sub in key.GetSubKeyNames())
            {
                try
                {
                    using var child = key.OpenSubKey(sub);
                    if (child == null) continue;

                    var exePath = child.GetValue("ExecutablePath")?.ToString() ?? string.Empty;
                    var tooltip = child.GetValue("InitialTooltip")?.ToString() ?? string.Empty;
                    var appName = child.GetValue("ApplicationName")?.ToString() ?? string.Empty;
                    var appId = child.GetValue("AppUserModelID")?.ToString() ?? string.Empty;

                    if (ContainsAppKeyword(sub) || ContainsAppKeyword(exePath) || ContainsAppKeyword(tooltip) ||
                        ContainsAppKeyword(appName) || ContainsAppKeyword(appId))
                    {
                        try
                        {
                            key.DeleteSubKeyTree(sub, false);
                            Log("Registry: Removed tray icon entry " + subKeyPath + "\\" + sub);
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        private static bool IsUninstallSubkeyMatch(string subkeyName, RegistryKey? subkey)
        {
            if (ContainsAppKeyword(subkeyName)) return true;
            if (subkey == null) return false;

            var displayName = subkey.GetValue("DisplayName")?.ToString() ?? string.Empty;
            var uninstallString = subkey.GetValue("UninstallString")?.ToString() ?? string.Empty;
            var installLocation = subkey.GetValue("InstallLocation")?.ToString() ?? string.Empty;
            var displayIcon = subkey.GetValue("DisplayIcon")?.ToString() ?? string.Empty;

            return ContainsAppKeyword(displayName) || ContainsAppKeyword(uninstallString) ||
                   ContainsAppKeyword(installLocation) || ContainsAppKeyword(displayIcon);
        }

        private static bool ContainsAppKeyword(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            foreach (var keyword in AppNameKeywords)
            {
                if (value.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

    }
}