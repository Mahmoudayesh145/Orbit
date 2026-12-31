using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace OrbitLauncher.Services
{
    /// <summary>
    /// Manages the per-user Windows Run and StartupApproved registry entries so OrbitLauncher
    /// reliably starts automatically at Windows sign-in without administrator privileges.
    /// </summary>
    public static class StartupService
    {
        private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupApprovedRunPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string AppValueName = "OrbitLauncher";

        private static readonly byte[] EnabledApprovedBytes = new byte[]
        {
            0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
        };

        public static string BuildStartupCommand(string executablePath)
        {
            return string.Format("\"{0}\" --startup", executablePath ?? string.Empty);
        }

        public static bool IsStartupApprovedBytesEnabled(byte[] rawBytes)
        {
            if (rawBytes == null || rawBytes.Length == 0) return true;
            // Windows Task Manager StartupApproved uses an even first byte (e.g. 0x02, 0x06) for enabled
            // and an odd first byte (e.g. 0x01, 0x03) for disabled.
            return (rawBytes[0] & 0x01) == 0;
        }

        public static string ResolveStartupExecutablePath()
        {
            try
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string installedExe = Path.Combine(localAppData, "Programs", "OrbitLauncher", "OrbitLauncher.exe");
                if (File.Exists(installedExe))
                {
                    return installedExe;
                }
            }
            catch
            {
            }

            try
            {
                return Process.GetCurrentProcess().MainModule.FileName;
            }
            catch
            {
                return string.Empty;
            }
        }

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey runKey = Registry.CurrentUser.OpenSubKey(RunRegistryPath, false))
                {
                    if (runKey == null) return false;
                    object val = runKey.GetValue(AppValueName);
                    if (val == null || string.IsNullOrWhiteSpace(val.ToString()))
                    {
                        return false;
                    }
                }

                using (RegistryKey approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedRunPath, false))
                {
                    if (approvedKey != null)
                    {
                        byte[] raw = approvedKey.GetValue(AppValueName) as byte[];
                        if (raw != null && !IsStartupApprovedBytesEnabled(raw))
                        {
                            return false;
                        }
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool EnsureCommandUpdated()
        {
            if (!IsEnabled()) return false;
            return SetEnabled(true);
        }

        public static bool SetEnabled(bool enabled)
        {
            try
            {
                if (enabled)
                {
                    string exePath = ResolveStartupExecutablePath();
                    if (string.IsNullOrWhiteSpace(exePath)) return false;

                    using (RegistryKey runKey = Registry.CurrentUser.CreateSubKey(RunRegistryPath))
                    {
                        if (runKey == null) return false;
                        runKey.SetValue(AppValueName, BuildStartupCommand(exePath), RegistryValueKind.String);
                    }

                    using (RegistryKey approvedKey = Registry.CurrentUser.CreateSubKey(StartupApprovedRunPath))
                    {
                        if (approvedKey != null)
                        {
                            approvedKey.SetValue(AppValueName, EnabledApprovedBytes, RegistryValueKind.Binary);
                        }
                    }
                }
                else
                {
                    using (RegistryKey runKey = Registry.CurrentUser.OpenSubKey(RunRegistryPath, true))
                    {
                        if (runKey != null && runKey.GetValue(AppValueName) != null)
                        {
                            runKey.DeleteValue(AppValueName, false);
                        }
                    }

                    using (RegistryKey approvedKey = Registry.CurrentUser.OpenSubKey(StartupApprovedRunPath, true))
                    {
                        if (approvedKey != null && approvedKey.GetValue(AppValueName) != null)
                        {
                            approvedKey.DeleteValue(AppValueName, false);
                        }
                    }

                    try
                    {
                        string startupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                        string lnk = Path.Combine(startupFolder, "OrbitLauncher.lnk");
                        if (File.Exists(lnk)) File.Delete(lnk);
                    }
                    catch
                    {
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
