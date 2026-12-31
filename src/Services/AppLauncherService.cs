using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using OrbitLauncher.Interop;
using OrbitLauncher.Models;

namespace OrbitLauncher.Services
{
    public class LaunchOutcome
    {
        public bool Success { get; set; }
        public bool Cancelled { get; set; }
        public bool IsMissingTarget { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// Validates shortcut targets and launches executables, Windows .lnk/.url shortcuts,
    /// shell:AppsFolder UWP/PWA apps, and web URLs safely.
    /// </summary>
    public static class AppLauncherService
    {
        public const string InternalBluetoothUri = "orbit://bluetooth";
        public const string InternalRecorderUri = "orbit://recorder";
        public const string InternalGameBarUri = "orbit://gamebar";
        public const string InternalRecycleBinUri = "orbit://recyclebin";

        public static bool IsInternalToolUri(string path)
        {
            return !string.IsNullOrWhiteSpace(path) &&
                   path.Trim().StartsWith("orbit://", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsUriMatch(string path, string expectedUri)
        {
            return !string.IsNullOrWhiteSpace(path) &&
                   string.Equals(path.Trim(), expectedUri, StringComparison.OrdinalIgnoreCase);
        }

        public static bool ValidateAvailability(AppEntry entry)
        {
            if (entry == null) return false;

            if (IsInternalToolUri(entry.TargetPath) || IsInternalToolUri(entry.SourcePath))
            {
                entry.IsMissing = false;
                if (IsUriMatch(entry.SourcePath, InternalRecorderUri) || IsUriMatch(entry.TargetPath, InternalRecorderUri))
                {
                    entry.StatusHint = "Built-in Screen Recorder & Locked App Share";
                }
                else if (IsUriMatch(entry.SourcePath, InternalGameBarUri) || IsUriMatch(entry.TargetPath, InternalGameBarUri))
                {
                    entry.StatusHint = "Xbox Game Bar Overlay (Win+G)";
                }
                else if (IsUriMatch(entry.SourcePath, InternalRecycleBinUri) || IsUriMatch(entry.TargetPath, InternalRecycleBinUri))
                {
                    entry.StatusHint = "Windows Recycle Bin";
                }
                else
                {
                    entry.StatusHint = "Built-in Orbit Bluetooth Manager";
                }
                return true;
            }

            if (ShellLinkResolver.IsWebUrl(entry.TargetPath) || ShellLinkResolver.IsWebUrl(entry.SourcePath))
            {
                string url = ShellLinkResolver.IsWebUrl(entry.TargetPath) ? entry.TargetPath : entry.SourcePath;
                entry.IsMissing = false;
                entry.StatusHint = url;
                return true;
            }

            string shellPath = ShellLinkResolver.IsShellAppPath(entry.SourcePath)
                ? entry.SourcePath
                : (ShellLinkResolver.IsShellAppPath(entry.TargetPath) ? entry.TargetPath : string.Empty);

            if (!string.IsNullOrWhiteSpace(shellPath))
            {
                bool shellExists = ShellLinkResolver.DoesShellAppExist(shellPath);
                entry.IsMissing = !shellExists;
                entry.StatusHint = shellExists ? "Windows App" : string.Format("App not installed: {0}", shellPath);
                return shellExists;
            }

            bool exists = false;
            string checkedPath = string.Empty;

            if (!string.IsNullOrWhiteSpace(entry.TargetPath))
            {
                checkedPath = entry.TargetPath;
                exists = File.Exists(entry.TargetPath) || Directory.Exists(entry.TargetPath);
            }
            else if (!string.IsNullOrWhiteSpace(entry.SourcePath))
            {
                checkedPath = entry.SourcePath;
                exists = File.Exists(entry.SourcePath) || Directory.Exists(entry.SourcePath);
            }

            entry.IsMissing = !exists;
            if (entry.IsMissing)
            {
                entry.StatusHint = string.IsNullOrWhiteSpace(checkedPath)
                    ? "Application path is empty."
                    : string.Format("Missing: {0}", checkedPath);
            }
            else
            {
                entry.StatusHint = !string.IsNullOrWhiteSpace(entry.TargetPath)
                    ? entry.TargetPath
                    : entry.SourcePath;
            }

            return exists;
        }

        public static bool CanRunAsAdmin(AppEntry entry)
        {
            if (entry == null) return false;
            if (IsInternalToolUri(entry.TargetPath) || IsInternalToolUri(entry.SourcePath) ||
                ShellLinkResolver.IsWebUrl(entry.TargetPath) || ShellLinkResolver.IsWebUrl(entry.SourcePath))
            {
                return false;
            }

            string ext = !string.IsNullOrWhiteSpace(entry.SourcePath) ? Path.GetExtension(entry.SourcePath) : string.Empty;
            if (string.Equals(ext, ".url", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string shellPath = GetShellPath(entry);
            if (!string.IsNullOrWhiteSpace(shellPath))
            {
                ShellAppLaunchTarget resolved = ShellLinkResolver.TryResolveShellAppTarget(shellPath);
                return resolved != null && File.Exists(resolved.ExecutablePath);
            }

            return (!string.IsNullOrWhiteSpace(entry.TargetPath) && File.Exists(entry.TargetPath))
                || (!string.IsNullOrWhiteSpace(entry.SourcePath) && File.Exists(entry.SourcePath));
        }

        public static bool CanOpenFileLocation(AppEntry entry)
        {
            if (entry == null) return false;
            if (IsInternalToolUri(entry.TargetPath) || IsInternalToolUri(entry.SourcePath) ||
                ShellLinkResolver.IsWebUrl(entry.TargetPath) || ShellLinkResolver.IsWebUrl(entry.SourcePath))
            {
                return false;
            }

            string shellPath = GetShellPath(entry);
            if (!string.IsNullOrWhiteSpace(shellPath))
            {
                ShellAppLaunchTarget resolved = ShellLinkResolver.TryResolveShellAppTarget(shellPath);
                return resolved != null && (File.Exists(resolved.ExecutablePath) || Directory.Exists(resolved.ExecutablePath));
            }

            return (!string.IsNullOrWhiteSpace(entry.TargetPath) && (File.Exists(entry.TargetPath) || Directory.Exists(entry.TargetPath)))
                || (!string.IsNullOrWhiteSpace(entry.SourcePath) && (File.Exists(entry.SourcePath) || Directory.Exists(entry.SourcePath)));
        }

        private static string GetShellPath(AppEntry entry)
        {
            if (entry == null) return string.Empty;
            if (ShellLinkResolver.IsShellAppPath(entry.SourcePath)) return entry.SourcePath;
            if (ShellLinkResolver.IsShellAppPath(entry.TargetPath)) return entry.TargetPath;
            return string.Empty;
        }

        public static LaunchOutcome Launch(AppEntry entry, bool runAsAdmin)
        {
            if (entry == null)
            {
                return new LaunchOutcome { Success = false, Message = "Invalid application entry." };
            }

            bool available = ValidateAvailability(entry);
            if (!available)
            {
                return new LaunchOutcome
                {
                    Success = false,
                    IsMissingTarget = true,
                    Message = entry.StatusHint
                };
            }

            try
            {
                if (IsInternalToolUri(entry.TargetPath) || IsInternalToolUri(entry.SourcePath))
                {
                    if (IsUriMatch(entry.SourcePath, InternalGameBarUri) || IsUriMatch(entry.TargetPath, InternalGameBarUri))
                    {
                        return OpenGameBarOverlay();
                    }
                    if (IsUriMatch(entry.SourcePath, InternalRecycleBinUri) || IsUriMatch(entry.TargetPath, InternalRecycleBinUri))
                    {
                        return OpenRecycleBinFolder();
                    }
                    return new LaunchOutcome { Success = true };
                }

                string shellPath = GetShellPath(entry);

                if (!string.IsNullOrWhiteSpace(shellPath))
                {
                    if (runAsAdmin)
                    {
                        ShellAppLaunchTarget shellTarget = ShellLinkResolver.TryResolveShellAppTarget(shellPath);
                        if (shellTarget == null || !File.Exists(shellTarget.ExecutablePath))
                        {
                            return new LaunchOutcome
                            {
                                Success = false,
                                Message = string.Format("{0} is a Windows app that cannot be launched as Administrator.", entry.Name)
                            };
                        }

                        ProcessStartInfo adminShellPsi = new ProcessStartInfo
                        {
                            FileName = shellTarget.ExecutablePath,
                            Arguments = shellTarget.Arguments ?? string.Empty,
                            WorkingDirectory = shellTarget.WorkingDirectory ?? string.Empty,
                            UseShellExecute = true,
                            Verb = "runas"
                        };
                        Process.Start(adminShellPsi);
                        return new LaunchOutcome { Success = true };
                    }

                    ProcessStartInfo shellPsi = new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = shellPath,
                        UseShellExecute = true
                    };
                    Process.Start(shellPsi);
                    return new LaunchOutcome { Success = true };
                }

                if (ShellLinkResolver.IsWebUrl(entry.TargetPath) || ShellLinkResolver.IsWebUrl(entry.SourcePath))
                {
                    string url = ShellLinkResolver.IsWebUrl(entry.TargetPath) ? entry.TargetPath : entry.SourcePath;
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = url,
                        UseShellExecute = true
                    });
                    return new LaunchOutcome { Success = true };
                }

                string ext = !string.IsNullOrWhiteSpace(entry.SourcePath) ? Path.GetExtension(entry.SourcePath) : string.Empty;
                bool useShortcutFile = !runAsAdmin
                    && (string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".url", StringComparison.OrdinalIgnoreCase))
                    && File.Exists(entry.SourcePath);

                ProcessStartInfo psi;
                if (useShortcutFile)
                {
                    psi = new ProcessStartInfo
                    {
                        FileName = entry.SourcePath,
                        UseShellExecute = true
                    };
                }
                else
                {
                    string launchExe = !string.IsNullOrWhiteSpace(entry.TargetPath) && (File.Exists(entry.TargetPath) || Directory.Exists(entry.TargetPath))
                        ? entry.TargetPath
                        : entry.SourcePath;

                    string workDir = entry.WorkingDirectory;
                    if (string.IsNullOrWhiteSpace(workDir) || !Directory.Exists(workDir))
                    {
                        workDir = Path.GetDirectoryName(launchExe) ?? string.Empty;
                    }

                    psi = new ProcessStartInfo
                    {
                        FileName = launchExe,
                        Arguments = entry.Arguments ?? string.Empty,
                        WorkingDirectory = workDir,
                        UseShellExecute = true
                    };

                    if (runAsAdmin)
                    {
                        psi.Verb = "runas";
                    }
                }

                Process.Start(psi);
                return new LaunchOutcome { Success = true };
            }
            catch (Win32Exception ex)
            {
                // ERROR_CANCELLED (1223) when user declines UAC elevation prompt.
                if (ex.NativeErrorCode == 1223)
                {
                    return new LaunchOutcome { Success = false, Cancelled = true };
                }
                return new LaunchOutcome
                {
                    Success = false,
                    Message = string.Format("Could not launch {0}: {1}", entry.Name, ex.Message)
                };
            }
            catch (Exception ex)
            {
                return new LaunchOutcome
                {
                    Success = false,
                    Message = string.Format("Could not launch {0}: {1}", entry.Name, ex.Message)
                };
            }
        }

        public static void OpenFileLocation(AppEntry entry)
        {
            if (entry == null) return;
            if (ShellLinkResolver.IsWebUrl(entry.SourcePath) || ShellLinkResolver.IsWebUrl(entry.TargetPath)) return;

            string path = string.Empty;
            string shellPath = GetShellPath(entry);
            if (!string.IsNullOrWhiteSpace(shellPath))
            {
                ShellAppLaunchTarget resolved = ShellLinkResolver.TryResolveShellAppTarget(shellPath);
                if (resolved != null)
                {
                    path = resolved.ExecutablePath;
                }
            }
            else
            {
                path = !string.IsNullOrWhiteSpace(entry.TargetPath) && (File.Exists(entry.TargetPath) || Directory.Exists(entry.TargetPath))
                    ? entry.TargetPath
                    : entry.SourcePath;
            }

            if (string.IsNullOrWhiteSpace(path)) return;

            try
            {
                if (File.Exists(path) || Directory.Exists(path))
                {
                    Process.Start("explorer.exe", string.Format("/select,\"{0}\"", path));
                }
            }
            catch
            {
            }
        }

        public static LaunchOutcome OpenGameBarOverlay()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "ms-gamebar:",
                    UseShellExecute = true
                });
                return new LaunchOutcome { Success = true };
            }
            catch
            {
                try
                {
                    NativeMethods.SendWinPlusG();
                    return new LaunchOutcome { Success = true };
                }
                catch (Exception ex)
                {
                    return new LaunchOutcome
                    {
                        Success = false,
                        Message = string.Format("Could not open Xbox Game Bar (Win+G): {0}", ex.Message)
                    };
                }
            }
        }

        public static LaunchOutcome OpenRecycleBinFolder()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "shell:RecycleBinFolder",
                    UseShellExecute = true
                });
                return new LaunchOutcome { Success = true };
            }
            catch (Exception ex)
            {
                return new LaunchOutcome
                {
                    Success = false,
                    Message = string.Format("Could not open Recycle Bin: {0}", ex.Message)
                };
            }
        }
    }
}
