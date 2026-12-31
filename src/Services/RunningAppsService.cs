using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OrbitLauncher.Interop;
using OrbitLauncher.Models;

namespace OrbitLauncher.Services
{
    public sealed class RunningAppInfo : INotifyPropertyChanged
    {
        private ImageSource _icon;
        private bool _isClosing;

        public IntPtr WindowHandle { get; set; }
        public int ProcessId { get; set; }
        public string ProcessName { get; set; }
        public string ExecutablePath { get; set; }
        public string Title { get; set; }
        public string DisplayName { get; set; }
        public string SubLabel { get; set; }
        public bool CanForceQuit { get; set; }
        public bool IsOnOtherDesktop { get; set; }
        public Guid DesktopId { get; set; }
        public int EntranceIndex { get; set; }

        public ImageSource Icon
        {
            get { return _icon; }
            set
            {
                if (_icon != value)
                {
                    _icon = value;
                    RaiseChanged("Icon");
                }
            }
        }

        public bool IsClosing
        {
            get { return _isClosing; }
            set
            {
                if (_isClosing != value)
                {
                    _isClosing = value;
                    RaiseChanged("IsClosing");
                }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void RaiseChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }
    }

    public sealed class CloseAppOutcome
    {
        public bool WindowClosed { get; set; }
        public bool TimedOutOrPrompted { get; set; }
        public string ErrorMessage { get; set; }
    }

    /// <summary>
    /// Discovers visible top-level Windows and UWP/PWA running applications, resolves icons and names,
    /// focuses windows on click, and gracefully closes windows cleanly.
    /// </summary>
    public static class RunningAppsService
    {
        private static readonly HashSet<string> IgnoredClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Progman",
            "WorkerW",
            "Shell_TrayWnd",
            "Shell_SecondaryTrayWnd",
            "Windows.UI.Core.CoreWindow",
            "EdgeUiInputTopWndClass",
            "EdgeUiInputWndClass",
            "DummyDwmListenerWindow",
            "NativeHWNDHost",
            "TopLevelWindowForOverflowXamlIsland",
            "ControlCenterWindow",
            "XamlExplorerHostIslandWindow"
        };

        private static readonly HashSet<string> IgnoredProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SearchHost",
            "SearchApp",
            "StartMenuExperienceHost",
            "ShellExperienceHost",
            "TextInputHost",
            "LockApp",
            "SystemSettingsBroker",
            "ApplicationFrameHost",
            "OrbitLauncher"
        };

        private static readonly HashSet<string> SharedHostProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "msedge",
            "chrome",
            "brave",
            "firefox",
            "opera",
            "explorer",
            "ApplicationFrameHost",
            "svchost",
            "dwm",
            "csrss"
        };

        public static List<RunningAppInfo> EnumerateRunningApps(IList<AppEntry> configuredApps)
        {
            List<RunningAppInfo> results = new List<RunningAppInfo>();
            int selfPid = Process.GetCurrentProcess().Id;

            NativeMethods.IVirtualDesktopManager vdm = CreateVirtualDesktopManager();
            try
            {
                NativeMethods.EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
                {
                    try
                    {
                        bool isOnOtherDesktop;
                        Guid desktopId;
                        if (!ShouldIncludeWindow(hwnd, vdm, out isOnOtherDesktop, out desktopId)) return true;

                        string className = ReadClassName(hwnd);
                        if (IgnoredClasses.Contains(className)) return true;

                        string title = ReadWindowText(hwnd);
                        if (string.IsNullOrWhiteSpace(title)) return true;
                        if (string.Equals(title, "Program Manager", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(title, "Default IME", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(title, "MSCTFIME UI", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(title, "OrbitLauncher", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(title, "OrbitLauncher Panel", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }

                        int pid;
                        NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
                        if (pid <= 0 || pid == selfPid) return true;

                        string procName = SafeGetProcessName(pid);
                        if (string.Equals(procName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                        {
                            int innerPid = FindUwpCoreWindowPid(hwnd, pid);
                            if (innerPid > 0 && innerPid != selfPid)
                            {
                                pid = innerPid;
                                procName = SafeGetProcessName(pid);
                            }
                        }

                        if (string.IsNullOrEmpty(procName) || IgnoredProcesses.Contains(procName)) return true;

                        string exePath = SafeGetProcessExecutablePath(pid);
                        AppEntry matched = MatchConfiguredApp(configuredApps, exePath, procName, title);

                        string displayName = DeriveDisplayName(title, procName, exePath, matched);
                        string subLabel = DeriveSubLabel(title, displayName, procName);
                        ImageSource icon = ResolveAppIcon(hwnd, exePath, title, matched);

                        results.Add(new RunningAppInfo
                        {
                            WindowHandle = hwnd,
                            ProcessId = pid,
                            ProcessName = procName,
                            ExecutablePath = exePath ?? string.Empty,
                            Title = title,
                            DisplayName = displayName,
                            SubLabel = subLabel,
                            Icon = icon ?? IconAssetService.GetFallbackAppIcon(),
                            CanForceQuit = !SharedHostProcesses.Contains(procName),
                            IsOnOtherDesktop = isOnOtherDesktop,
                            DesktopId = desktopId,
                            EntranceIndex = 0
                        });
                    }
                    catch
                    {
                        // Skip transient windows whose process exited mid-enumeration.
                    }

                    return true;
                }, IntPtr.Zero);
            }
            finally
            {
                if (vdm != null)
                {
                    try { Marshal.FinalReleaseComObject(vdm); } catch { }
                }
            }

            // Show current desktop apps first, followed cleanly by apps on other virtual desktops.
            results.Sort(delegate(RunningAppInfo a, RunningAppInfo b)
            {
                int cmp = a.IsOnOtherDesktop.CompareTo(b.IsOnOtherDesktop);
                return cmp;
            });

            for (int i = 0; i < results.Count; i++)
            {
                results[i].EntranceIndex = i;
            }

            return results;
        }

        public static bool FocusAppWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;
            if (NativeMethods.IsIconic(hwnd))
            {
                NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
            }
            NativeMethods.SwitchToThisWindow(hwnd, true);
            return NativeMethods.SetForegroundWindow(hwnd);
        }

        public static CloseAppOutcome CloseAppWindow(RunningAppInfo app)
        {
            if (app == null || app.WindowHandle == IntPtr.Zero)
            {
                return new CloseAppOutcome { WindowClosed = false, ErrorMessage = "Invalid window handle." };
            }

            if (!NativeMethods.IsWindow(app.WindowHandle) || !NativeMethods.IsWindowVisible(app.WindowHandle))
            {
                return new CloseAppOutcome { WindowClosed = true };
            }

            if (!NativeMethods.PostMessage(app.WindowHandle, NativeMethods.WM_CLOSE, IntPtr.Zero, IntPtr.Zero))
            {
                return new CloseAppOutcome
                {
                    WindowClosed = false,
                    ErrorMessage = "Could not send close signal to window."
                };
            }

            for (int i = 0; i < 16; i++)
            {
                Thread.Sleep(25);
                if (!NativeMethods.IsWindow(app.WindowHandle) || !NativeMethods.IsWindowVisible(app.WindowHandle))
                {
                    return new CloseAppOutcome { WindowClosed = true };
                }
            }

            return new CloseAppOutcome
            {
                WindowClosed = false,
                TimedOutOrPrompted = true,
                ErrorMessage = app.DisplayName + " is still open (it may have unsaved changes or minimized)."
            };
        }

        public static bool ForceCloseProcess(RunningAppInfo app, out string errorMessage)
        {
            errorMessage = string.Empty;
            if (app == null || app.ProcessId <= 0 || !app.CanForceQuit)
            {
                errorMessage = "This shared host window can only be closed gracefully.";
                return false;
            }

            try
            {
                using (Process proc = Process.GetProcessById(app.ProcessId))
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill();
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        public static bool IsSafeWindowForDisplay(IntPtr hwnd)
        {
            bool other;
            Guid desk;
            return ShouldIncludeWindow(hwnd, null, out other, out desk);
        }

        private static NativeMethods.IVirtualDesktopManager CreateVirtualDesktopManager()
        {
            try
            {
                Type vdmType = Type.GetTypeFromCLSID(new Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a"));
                if (vdmType == null) return null;
                return Activator.CreateInstance(vdmType) as NativeMethods.IVirtualDesktopManager;
            }
            catch
            {
                return null;
            }
        }

        private static bool ShouldIncludeWindow(
            IntPtr hwnd,
            NativeMethods.IVirtualDesktopManager vdm,
            out bool isOnOtherDesktop,
            out Guid desktopId)
        {
            isOnOtherDesktop = false;
            desktopId = Guid.Empty;

            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd) || !NativeMethods.IsWindowVisible(hwnd))
            {
                return false;
            }

            long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            bool isAppWindow = (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;
            if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0 && !isAppWindow)
            {
                return false;
            }

            IntPtr owner = NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER);
            if (owner != IntPtr.Zero && !isAppWindow)
            {
                return false;
            }

            NativeMethods.RECT rect;
            if (!NativeMethods.GetWindowRect(hwnd, out rect))
            {
                return false;
            }

            if ((rect.Right - rect.Left) <= 2 || (rect.Bottom - rect.Top) <= 2)
            {
                return false;
            }

            int cloaked = 0;
            if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out cloaked, Marshal.SizeOf(typeof(int))) != 0)
            {
                cloaked = 0;
            }

            bool onCurrentDesktop = true;
            if (vdm != null)
            {
                try
                {
                    onCurrentDesktop = vdm.IsWindowOnCurrentVirtualDesktop(hwnd);
                    desktopId = vdm.GetWindowDesktopId(hwnd);
                }
                catch
                {
                    onCurrentDesktop = cloaked == 0;
                    desktopId = Guid.Empty;
                }
            }

            if (cloaked != 0)
            {
                // Keep real applications living on other virtual desktops (DWM_CLOAKED_SHELL with valid desktop ID),
                // while still filtering suspended UWP host shells and hidden system panes (cloaked on current / empty desktop).
                bool isOtherDesktopApp = (cloaked & NativeMethods.DWM_CLOAKED_SHELL) != 0 &&
                                         !onCurrentDesktop &&
                                         desktopId != Guid.Empty;
                if (!isOtherDesktopApp)
                {
                    return false;
                }
                isOnOtherDesktop = true;
            }
            else
            {
                isOnOtherDesktop = vdm != null && !onCurrentDesktop && desktopId != Guid.Empty;
            }

            return true;
        }

        private static int FindUwpCoreWindowPid(IntPtr frameHwnd, int hostPid)
        {
            int foundPid = 0;
            NativeMethods.EnumChildWindows(frameHwnd, delegate(IntPtr child, IntPtr lp)
            {
                int childPid;
                NativeMethods.GetWindowThreadProcessId(child, out childPid);
                if (childPid > 0 && childPid != hostPid)
                {
                    foundPid = childPid;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return foundPid;
        }

        private static AppEntry MatchConfiguredApp(IList<AppEntry> configuredApps, string exePath, string procName, string title)
        {
            if (configuredApps == null || configuredApps.Count == 0) return null;

            string exeName = !string.IsNullOrEmpty(exePath) ? Path.GetFileNameWithoutExtension(exePath) : string.Empty;
            bool isBrowserHost = string.Equals(procName, "msedge", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(procName, "chrome", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(procName, "brave", StringComparison.OrdinalIgnoreCase);

            // First try title match (critical for Edge/Chrome PWAs and UWP frames)
            for (int i = 0; i < configuredApps.Count; i++)
            {
                AppEntry app = configuredApps[i];
                if (app == null || string.IsNullOrWhiteSpace(app.Name)) continue;

                if (!string.IsNullOrEmpty(title))
                {
                    if (string.Equals(title, app.Name, StringComparison.OrdinalIgnoreCase) ||
                        title.IndexOf(app.Name, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return app;
                    }

                    // Match "WhatsApp" window title against "WhatsApp Web" or "Google Drive" / "Classroom"
                    if (app.Name.IndexOf("WhatsApp", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        title.IndexOf("WhatsApp", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return app;
                    }
                    if (app.Name.IndexOf("Classroom", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        title.IndexOf("Classroom", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return app;
                    }
                }
            }

            if (isBrowserHost) return null;

            // Match by executable file name against non-browser desktop executables
            for (int i = 0; i < configuredApps.Count; i++)
            {
                AppEntry app = configuredApps[i];
                if (app == null) continue;
                string target = !string.IsNullOrWhiteSpace(app.TargetPath) ? app.TargetPath : app.SourcePath;
                if (string.IsNullOrWhiteSpace(target)) continue;

                try
                {
                    string targetNoExt = Path.GetFileNameWithoutExtension(target);
                    if (!string.IsNullOrEmpty(targetNoExt) &&
                        (string.Equals(targetNoExt, exeName, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(targetNoExt, procName, StringComparison.OrdinalIgnoreCase)))
                    {
                        return app;
                    }
                }
                catch
                {
                }
            }

            return null;
        }

        private static string DeriveDisplayName(string title, string procName, string exePath, AppEntry matched)
        {
            if (matched != null && !string.IsNullOrWhiteSpace(matched.Name))
            {
                return matched.Name;
            }

            if (!string.IsNullOrWhiteSpace(exePath) &&
                !string.Equals(procName, "msedge", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(procName, "chrome", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(exePath);
                    if (fvi != null && !string.IsNullOrWhiteSpace(fvi.FileDescription) &&
                        fvi.FileDescription.Length <= 38)
                    {
                        return fvi.FileDescription.Trim();
                    }
                }
                catch
                {
                }
            }

            if (!string.IsNullOrWhiteSpace(title))
            {
                int sep = title.LastIndexOf(" - ", StringComparison.Ordinal);
                if (sep > 0 && sep + 3 < title.Length)
                {
                    string tail = title.Substring(sep + 3).Trim();
                    if (tail.Length > 0 && tail.Length <= 32)
                    {
                        return tail;
                    }
                }
                return title.Length > 36 ? title.Substring(0, 36).Trim() : title;
            }

            return procName;
        }

        private static string DeriveSubLabel(string title, string displayName, string procName)
        {
            if (!string.IsNullOrWhiteSpace(title) &&
                !string.Equals(title.Trim(), (displayName ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return title.Trim();
            }
            return procName;
        }

        private static ImageSource ResolveAppIcon(IntPtr hwnd, string exePath, string title, AppEntry matched)
        {
            if (matched != null && matched.IconImage != null && matched.IconImage.IsFrozen)
            {
                return matched.IconImage;
            }

            BitmapSource modern = SystemAppIconService.TryCreateModernIcon(exePath, title);
            if (modern != null)
            {
                return modern;
            }

            BitmapSource winIcon = ExtractWindowHIcon(hwnd);
            if (winIcon != null)
            {
                return winIcon;
            }

            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
            {
                try
                {
                    using (Icon ico = Icon.ExtractAssociatedIcon(exePath))
                    {
                        if (ico != null)
                        {
                            BitmapSource bmp = Imaging.CreateBitmapSourceFromHIcon(
                                ico.Handle,
                                Int32Rect.Empty,
                                BitmapSizeOptions.FromWidthAndHeight(48, 48));
                            bmp.Freeze();
                            return bmp;
                        }
                    }
                }
                catch
                {
                }
            }

            return IconAssetService.GetFallbackAppIcon();
        }

        private static BitmapSource ExtractWindowHIcon(IntPtr hwnd)
        {
            IntPtr hIcon = IntPtr.Zero;
            IntPtr result;

            if (NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_GETICON, new IntPtr(NativeMethods.ICON_BIG), IntPtr.Zero, NativeMethods.SMTO_ABORTIFHUNG, 50, out result) != IntPtr.Zero)
            {
                hIcon = result;
            }
            if (hIcon == IntPtr.Zero &&
                NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_GETICON, new IntPtr(NativeMethods.ICON_SMALL2), IntPtr.Zero, NativeMethods.SMTO_ABORTIFHUNG, 50, out result) != IntPtr.Zero)
            {
                hIcon = result;
            }
            if (hIcon == IntPtr.Zero)
            {
                hIcon = NativeMethods.GetClassLongPtrCompat(hwnd, NativeMethods.GCLP_HICON);
            }
            if (hIcon == IntPtr.Zero)
            {
                hIcon = NativeMethods.GetClassLongPtrCompat(hwnd, NativeMethods.GCLP_HICONSM);
            }

            if (hIcon == IntPtr.Zero) return null;

            try
            {
                BitmapSource bmp = Imaging.CreateBitmapSourceFromHIcon(
                    hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(48, 48));
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private static string SafeGetProcessName(int pid)
        {
            try
            {
                using (Process proc = Process.GetProcessById(pid))
                {
                    return proc.ProcessName ?? string.Empty;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string SafeGetProcessExecutablePath(int pid)
        {
            IntPtr hProc = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc != IntPtr.Zero)
            {
                try
                {
                    int cap = 512;
                    StringBuilder sb = new StringBuilder(cap);
                    if (NativeMethods.QueryFullProcessImageName(hProc, 0, sb, ref cap))
                    {
                        return sb.ToString();
                    }
                }
                finally
                {
                    NativeMethods.CloseHandle(hProc);
                }
            }

            try
            {
                using (Process proc = Process.GetProcessById(pid))
                {
                    return proc.MainModule != null ? proc.MainModule.FileName : string.Empty;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ReadWindowText(IntPtr hwnd)
        {
            int len = NativeMethods.GetWindowTextLength(hwnd);
            if (len <= 0) return string.Empty;
            StringBuilder sb = new StringBuilder(len + 1);
            NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString().Trim();
        }

        private static string ReadClassName(IntPtr hwnd)
        {
            StringBuilder sb = new StringBuilder(256);
            NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }
    }
}
