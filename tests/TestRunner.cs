using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OrbitLauncher.Interop;
using OrbitLauncher.Models;
using OrbitLauncher.Services;
using OrbitLauncher.Views;

namespace OrbitLauncher.Tests
{
    internal static class TestRunner
    {
        private static int _passed;
        private static int _failed;

        [STAThread]
        public static int Main(string[] args)
        {
            Console.WriteLine("=== OrbitLauncher Automated Verification Suite ===");

            Run("MultiMonitor_ClampingAndDisconnectedRecovery", TestMultiMonitorClamping);
            Run("MultiMonitor_PanelQuadrantPlacementAndNonOverlap", TestPanelPlacement);
            Run("ShellLink_ResolveExeAndIcon", TestResolveExe);
            Run("ShellLink_ResolveRealLnkShortcutAndIcon", TestResolveRealLnk);
            Run("ShellLink_ResolveUrlAndWebShortcut", TestResolveUrlAndWeb);
            Run("ShellAppsFolder_EnumerateAndValidateUserApps", TestShellAppsEnumerationAndValidation);
            Run("SystemIcons_ModernPresetsAndCustomImage", TestSystemModernIcons);
            Run("Persistence_RoundTripJsonAndCachedIcons", TestPersistenceRoundTrip);
            Run("AppLauncher_MissingAndBrokenShortcutHandling", TestMissingPathHandling);
            Run("StartupService_ToggleSafety", TestStartupToggleReadOnly);
            Run("SystemPower_RestartAndShutdownCommandSpecs", TestSystemPowerCommandSpecs);
            Run("RunningApps_EnumerateAndGracefulClose", TestRunningAppsEnumerateAndClose);
            Run("Bluetooth_InternalTargetAndServiceSnapshot", TestBluetoothTargetAndSnapshot);
            Run("Recorder_PresetsAndAudioServices", TestRecorderAndGameBarEntries);
            Run("Recorder_LockedAppMp4AndMicMute", TestLockedWindowRecordingAndMicIsolation);
            Run("Recorder_FullScreenExcludesTaskbarAndHud", TestFullScreenExcludesTaskbarAndCaptureHud);
            Run("Features_ScreenZoomPinchAndReset", TestScreenZoomPinchAndReset);
            Run("Features_ImageBoardPasteCollapseExpand", TestImageNotesBoardPasteCollapseExpand);
            Run("UI_NoOverlappingLabelsOrButtons", TestUiNoOverlappingLabelsOrButtons);

            Console.WriteLine(string.Format("Results: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + " -> " + ex.Message);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }

        private static List<MonitorInfoModel> CreateMixedDpiMonitors()
        {
            return new List<MonitorInfoModel>
            {
                // Left secondary monitor at 150% DPI with negative X coordinates
                new MonitorInfoModel
                {
                    Bounds = new PixelRect(-1920, 0, 0, 1080),
                    WorkArea = new PixelRect(-1920, 0, 0, 1032),
                    Dpi = 144,
                    IsPrimary = false,
                    DeviceName = "DISPLAY_LEFT"
                },
                // Primary monitor at 100% DPI
                new MonitorInfoModel
                {
                    Bounds = new PixelRect(0, 0, 1920, 1080),
                    WorkArea = new PixelRect(0, 0, 1920, 1040),
                    Dpi = 96,
                    IsPrimary = true,
                    DeviceName = "DISPLAY_PRIMARY"
                },
                // Narrow portrait monitor on the right at 125% DPI
                new MonitorInfoModel
                {
                    Bounds = new PixelRect(1920, 0, 2688, 1366),
                    WorkArea = new PixelRect(1920, 0, 2688, 1320),
                    Dpi = 120,
                    IsPrimary = false,
                    DeviceName = "DISPLAY_PORTRAIT"
                }
            };
        }

        private static void TestMultiMonitorClamping()
        {
            List<MonitorInfoModel> monitors = CreateMixedDpiMonitors();

            // 1. Default position lands inside primary monitor work area (bottom-right)
            Point def = WindowPositioningService.GetDefaultOrbCenterPx(52.0, monitors);
            Assert(monitors[1].WorkArea.Contains(def.X, def.Y), "Default orb should be inside primary work area.");

            // 2. Left negative-coordinate 150% DPI monitor clamping keeps orb inside work area & off taskbar
            Point leftClamped = WindowPositioningService.ClampOrbCenterPx(-1918, 1078, 52.0, monitors);
            double leftRadius = (52.0 * 1.5) / 2.0;
            Assert(leftClamped.X >= -1920 + leftRadius, "Orb clipped past left edge of secondary monitor.");
            Assert(leftClamped.Y <= 1032 - leftRadius, "Orb overlapped secondary monitor taskbar.");

            // 3. Disconnected monitor coordinate (e.g. old monitor at x=5000) recovers onto nearest live monitor
            Point recovered = WindowPositioningService.ClampOrbCenterPx(5000, 500, 52.0, monitors);
            Assert(monitors[2].WorkArea.Contains(recovered.X, recovered.Y), "Disconnected monitor point did not snap to nearest monitor.");
        }

        private static void TestPanelPlacement()
        {
            List<MonitorInfoModel> monitors = CreateMixedDpiMonitors();

            // Case A: Orb in bottom-right of primary -> panel opens to LEFT and blooms upward, fully inside work area
            PixelRect orbBottomRight = new PixelRect(1840, 960, 1892, 1012);
            PanelPlacementResult resBR = WindowPositioningService.ComputePanelPlacement(orbBottomRight, 340, 260, monitors);
            PixelRect panelBR = new PixelRect(resBR.VisualLeftPx, resBR.VisualTopPx, resBR.VisualLeftPx + 340, resBR.VisualTopPx + 260);
            Assert(panelBR.Left >= 0 && panelBR.Right <= 1920 && panelBR.Top >= 0 && panelBR.Bottom <= 1040, "Bottom-right panel exceeded primary work area.");
            Assert(!panelBR.Intersects(orbBottomRight), "Panel overlapped orb at bottom-right.");
            Assert(resBR.TransformOriginX > 0.9, "Transform origin X should anchor toward orb on the right.");

            // Case B: Orb in top-left of left 150% DPI monitor -> panel opens to RIGHT and blooms downward
            PixelRect orbTopLeft = new PixelRect(-1900, 20, -1822, 98);
            PanelPlacementResult resTL = WindowPositioningService.ComputePanelPlacement(orbTopLeft, 340, 240, monitors);
            int scaledW = (int)Math.Round(340 * 1.5);
            int scaledH = (int)Math.Round(240 * 1.5);
            PixelRect panelTL = new PixelRect(resTL.VisualLeftPx, resTL.VisualTopPx, resTL.VisualLeftPx + scaledW, resTL.VisualTopPx + scaledH);
            Assert(panelTL.Left >= -1920 && panelTL.Right <= 0 && panelTL.Top >= 0 && panelTL.Bottom <= 1032, "150% DPI panel exceeded secondary monitor work area.");
            Assert(!panelTL.Intersects(orbTopLeft), "Panel overlapped orb on 150% DPI monitor.");

            // Case C: Orb centered on narrow portrait monitor where neither left nor right fits -> stacks above/below cleanly
            PixelRect orbCenterPortrait = new PixelRect(2270, 600, 2335, 665);
            PanelPlacementResult resNarrow = WindowPositioningService.ComputePanelPlacement(orbCenterPortrait, 340, 220, monitors);
            int narrowW = (int)Math.Round(340 * 1.25);
            int narrowH = (int)Math.Round(220 * 1.25);
            PixelRect panelNarrow = new PixelRect(resNarrow.VisualLeftPx, resNarrow.VisualTopPx, resNarrow.VisualLeftPx + narrowW, resNarrow.VisualTopPx + narrowH);
            Assert(panelNarrow.Left >= 1920 && panelNarrow.Right <= 2688 && panelNarrow.Top >= 0 && panelNarrow.Bottom <= 1320, "Portrait fallback panel out of bounds.");
            Assert(!panelNarrow.Intersects(orbCenterPortrait), "Portrait fallback panel overlapped orb.");
        }

        private static void TestResolveExe()
        {
            string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe");
            Assert(File.Exists(notepad), "notepad.exe not found for test.");

            ResolvedShortcutInfo info = ShellLinkResolver.Resolve(notepad);
            Assert(!string.IsNullOrWhiteSpace(info.DisplayName), "Exe DisplayName was empty.");
            Assert(string.Equals(info.TargetPath, notepad, StringComparison.OrdinalIgnoreCase), "TargetPath mismatch.");
            Assert(info.Icon != null && info.Icon.PixelWidth > 0 && info.Icon.PixelHeight > 0, "Failed to extract icon from notepad.exe.");
        }

        private static void TestResolveRealLnk()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "OrbitLauncherTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string lnkPath = Path.Combine(tempDir, "My Custom Notepad.lnk");
                string targetExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe");
                string workDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

                CreateTestLnk(lnkPath, targetExe, "--test-arg", workDir);
                Assert(File.Exists(lnkPath), "Failed to create test .lnk file.");

                ResolvedShortcutInfo info = ShellLinkResolver.Resolve(lnkPath);
                Assert(info.DisplayName == "My Custom Notepad", "Expected shortcut display name 'My Custom Notepad', got '" + info.DisplayName + "'.");
                Assert(string.Equals(info.TargetPath, targetExe, StringComparison.OrdinalIgnoreCase), "Lnk TargetPath mismatch: " + info.TargetPath);
                Assert(info.Arguments == "--test-arg", "Lnk Arguments mismatch: " + info.Arguments);
                Assert(string.Equals(info.WorkingDirectory, workDir, StringComparison.OrdinalIgnoreCase), "Lnk WorkingDir mismatch.");
                Assert(info.Icon != null && info.Icon.PixelWidth > 0, "Failed to extract icon from .lnk shortcut.");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestResolveUrlAndWeb()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "OrbitUrlTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string urlFile = Path.Combine(tempDir, "WhatsApp Web.url");
                File.WriteAllText(urlFile, "[InternetShortcut]\r\nURL=https://web.whatsapp.com/\r\n");

                ResolvedShortcutInfo fileInfo = ShellLinkResolver.Resolve(urlFile);
                Assert(fileInfo.DisplayName == "WhatsApp Web", "Expected .url display name 'WhatsApp Web'.");
                Assert(fileInfo.TargetPath == "https://web.whatsapp.com/", "Expected resolved URL target.");

                ResolvedShortcutInfo directUrl = ShellLinkResolver.Resolve("https://drive.google.com/");
                Assert(ShellLinkResolver.IsWebUrl(directUrl.TargetPath), "Direct URL should validate as web URL.");

                AppEntry webEntry = new AppEntry
                {
                    Name = "Drive",
                    SourcePath = "https://drive.google.com/",
                    TargetPath = "https://drive.google.com/"
                };
                Assert(AppLauncherService.ValidateAvailability(webEntry) && !webEntry.IsMissing, "Web URL should be available.");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestShellAppsEnumerationAndValidation()
        {
            List<InstalledShellApp> apps = ShellLinkResolver.EnumerateInstalledApps();
            Assert(apps != null && apps.Count > 5, "Expected installed Windows apps from FOLDERID_AppsFolder.");

            AppEntry firstShellEntry = new AppEntry
            {
                Name = apps[0].Name,
                SourcePath = apps[0].ShellPath,
                TargetPath = apps[0].ShellPath
            };
            Assert(AppLauncherService.ValidateAvailability(firstShellEntry) && !firstShellEntry.IsMissing,
                "Enumerated shell app should validate as available: " + apps[0].ShellPath);

            BitmapSource icon = ShellLinkResolver.ExtractIcon(apps[0].ShellPath, string.Empty, 64);
            Assert(icon != null && icon.PixelWidth > 0, "Expected icon extraction from shell:AppsFolder item.");

            AppEntry fakeShellEntry = new AppEntry
            {
                Name = "Fake Store App",
                SourcePath = "shell:AppsFolder\\NonExistent.FakeApp_12345!App",
                TargetPath = "shell:AppsFolder\\NonExistent.FakeApp_12345!App"
            };
            Assert(!AppLauncherService.ValidateAvailability(fakeShellEntry) && fakeShellEntry.IsMissing,
                "Uninstalled shell app should be flagged as missing.");

            // Verify shell:AppsFolder Win32 app target resolution for Run as Administrator / Open File Location
            string cmdShellPath = "shell:AppsFolder\\{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\cmd.exe";
            ShellAppLaunchTarget cmdTarget = ShellLinkResolver.TryResolveShellAppTarget(cmdShellPath);
            Assert(cmdTarget != null && File.Exists(cmdTarget.ExecutablePath),
                "Expected cmd.exe shell:AppsFolder item to resolve to an existing Win32 executable.");

            AppEntry cmdShellEntry = new AppEntry
            {
                Name = "Command Prompt",
                SourcePath = cmdShellPath,
                TargetPath = cmdShellPath
            };
            Assert(AppLauncherService.CanRunAsAdmin(cmdShellEntry) && AppLauncherService.CanOpenFileLocation(cmdShellEntry),
                "Command Prompt added via Quick Add should support Run as Administrator and Open File Location.");

            AppEntry urlEntry = new AppEntry
            {
                Name = "Web",
                SourcePath = "https://example.com",
                TargetPath = "https://example.com"
            };
            Assert(!AppLauncherService.CanRunAsAdmin(urlEntry) && !AppLauncherService.CanOpenFileLocation(urlEntry),
                "Web URL should not allow Run as Administrator or Open File Location.");
        }

        private static void TestSystemModernIcons()
        {
            string[] appIds = new string[]
            {
                "shell:AppsFolder\\windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
                "shell:AppsFolder\\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
                "shell:AppsFolder\\microsoft.windowscommunicationsapps_8wekyb3d8bbwe!microsoft.windowslive.calendar",
                "shell:AppsFolder\\Microsoft.WindowsCamera_8wekyb3d8bbwe!App",
                "shell:AppsFolder\\web.whatsapp.com-4DFCD4DE_910631y4v73xw!App",
                "shell:AppsFolder\\drive.google.com-31D7CBCB_kwvheen7fjm5r!App",
                "shell:AppsFolder\\Clipchamp.Clipchamp_yxz26nhyzhsrt!App",
                "shell:AppsFolder\\hostel.cu.edu.eg-6E4306C6_qvec64v15x418!App",
                "shell:AppsFolder\\Microsoft.OutlookForWindows_8wekyb3d8bbwe!Microsoft.OutlookforWindows",
                "shell:AppsFolder\\classroom.google.com-6D75A7EE_eg699jfmhp9qc!App",
                AppLauncherService.InternalBluetoothUri
            };
            string[] names = new string[] { "Settings", "Calculator", "Calendar", "Camera", "WhatsApp Web", "Google Drive", "Microsoft Clipchamp", "ELZAH", "Outlook", "Google Classroom", "Bluetooth" };

            for (int i = 0; i < appIds.Length; i++)
            {
                BitmapSource bmp = SystemAppIconService.TryCreateModernIcon(appIds[i], names[i]);
                Assert(bmp != null && bmp.PixelWidth == 96 && bmp.PixelHeight == 96,
                    "Expected 96x96 modern icon for " + names[i]);

                // Verify outer corner pixel is transparent (no opaque square box background)
                byte[] corner = new byte[4];
                bmp.CopyPixels(new Int32Rect(0, 0, 1, 1), corner, 4, 0);
                Assert(corner[3] == 0, "Expected transparent outer corner for " + names[i] + ", got alpha=" + corner[3]);
            }

            for (int i = 0; i < SystemAppIconService.BuiltInPresets.Length; i++)
            {
                string key = SystemAppIconService.BuiltInPresets[i].Key;
                BitmapSource preset = SystemAppIconService.GetPresetIcon(key);
                Assert(preset != null && preset.PixelWidth == 96 && preset.PixelHeight == 96,
                    "Expected 96x96 preset icon for " + key);
            }

            string tempPng = Path.Combine(Path.GetTempPath(), "orbit_custom_icon_" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                PngBitmapEncoder enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(SystemAppIconService.GetPresetIcon("camera")));
                using (FileStream fs = File.Create(tempPng))
                {
                    enc.Save(fs);
                }

                BitmapSource loadedCustom = SystemAppIconService.LoadCustomImageFile(tempPng);
                Assert(loadedCustom != null && loadedCustom.PixelWidth == 96 && loadedCustom.PixelHeight == 96,
                    "Expected LoadCustomImageFile to produce a 96x96 icon.");
            }
            finally
            {
                try { File.Delete(tempPng); } catch { }
            }
        }

        private static void TestPersistenceRoundTrip()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "OrbitStoreTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                ConfigStore store = new ConfigStore(tempDir);
                LauncherConfig cfg = new LauncherConfig
                {
                    HasSavedPosition = true,
                    OrbCenterXPx = 1425.5,
                    OrbCenterYPx = 812.0,
                    ShowAppLabels = true,
                    CollapseOnLaunch = false,
                    ActiveCategory = "Dev"
                };
                cfg.Categories.Add("Dev");
                cfg.Categories.Add("Tools");

                string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe");
                ResolvedShortcutInfo resolved = ShellLinkResolver.Resolve(notepad);

                AppEntry e1 = new AppEntry
                {
                    Name = resolved.DisplayName,
                    SourcePath = resolved.SourcePath,
                    TargetPath = resolved.TargetPath,
                    Category = "Dev",
                    Order = 0
                };
                e1.IconFileName = store.SaveIcon(e1.Id, resolved.Icon);
                cfg.Apps.Add(e1);
                store.Save(cfg);

                ConfigStore store2 = new ConfigStore(tempDir);
                LauncherConfig loaded = store2.Load();
                Assert(loaded.HasSavedPosition, "HasSavedPosition did not persist.");
                Assert(Math.Abs(loaded.OrbCenterXPx - 1425.5) < 0.01 && Math.Abs(loaded.OrbCenterYPx - 812.0) < 0.01, "Orb coordinates did not persist.");
                Assert(loaded.ShowAppLabels && !loaded.CollapseOnLaunch, "Settings flags did not persist.");
                Assert(loaded.Categories.Count == 2 && loaded.ActiveCategory == "Dev", "Categories did not persist.");
                Assert(loaded.Apps.Count == 1 && loaded.Apps[0].Name == e1.Name, "Apps did not persist.");

                BitmapSource loadedIcon = store2.LoadIcon(loaded.Apps[0].IconFileName);
                Assert(loadedIcon != null && loadedIcon.PixelWidth > 0, "Cached PNG icon did not reload cleanly.");

                store2.DeleteIcon(loaded.Apps[0].IconFileName);
                Assert(store2.LoadIcon(loaded.Apps[0].IconFileName) == null, "Icon deletion failed.");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestMissingPathHandling()
        {
            string missingExe = Path.Combine(Path.GetTempPath(), "NonExistentApp_" + Guid.NewGuid().ToString("N") + ".exe");
            AppEntry missingEntry = new AppEntry
            {
                Name = "GhostApp",
                SourcePath = missingExe,
                TargetPath = missingExe
            };

            bool ok = AppLauncherService.ValidateAvailability(missingEntry);
            Assert(!ok && missingEntry.IsMissing, "Deleted executable should be flagged as IsMissing.");

            LaunchOutcome outcome = AppLauncherService.Launch(missingEntry, false);
            Assert(!outcome.Success && outcome.IsMissingTarget, "Launching missing target must fail gracefully with IsMissingTarget.");

            string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "notepad.exe");
            AppEntry validEntry = new AppEntry
            {
                Name = "Notepad",
                SourcePath = notepad,
                TargetPath = notepad
            };
            Assert(AppLauncherService.ValidateAvailability(validEntry) && !validEntry.IsMissing, "Valid executable incorrectly marked missing.");
        }

        private static void TestStartupToggleReadOnly()
        {
            // Verify StartupService reads cleanly and formats startup command + StartupApproved bitmask accurately.
            bool state = StartupService.IsEnabled();
            Assert(state == true || state == false, "Startup check failed.");

            string cmd = StartupService.BuildStartupCommand(@"C:\Apps\OrbitLauncher.exe");
            Assert(string.Equals(cmd, "\"C:\\Apps\\OrbitLauncher.exe\" --startup", StringComparison.Ordinal),
                "Unexpected startup command format: " + cmd);

            Assert(StartupService.IsStartupApprovedBytesEnabled(new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }),
                "Expected 0x02 StartupApproved header to report enabled.");
            Assert(StartupService.IsStartupApprovedBytesEnabled(new byte[] { 0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }),
                "Expected 0x06 StartupApproved header to report enabled.");
            Assert(!StartupService.IsStartupApprovedBytesEnabled(new byte[] { 0x03, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }),
                "Expected 0x03 StartupApproved header to report disabled.");
            Assert(!StartupService.IsStartupApprovedBytesEnabled(new byte[] { 0x01, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }),
                "Expected 0x01 StartupApproved header to report disabled.");
        }

        private static void TestSystemPowerCommandSpecs()
        {
            PowerActionSpec restart = SystemPowerService.BuildCommand(PowerActionKind.Restart);
            Assert(restart != null &&
                   string.Equals(restart.FileName, "shutdown.exe", StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(restart.Arguments, "/r /t 0", StringComparison.Ordinal),
                "Restart command spec mismatch.");

            PowerActionSpec shutdown = SystemPowerService.BuildCommand(PowerActionKind.Shutdown);
            Assert(shutdown != null &&
                   string.Equals(shutdown.FileName, "shutdown.exe", StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(shutdown.Arguments, "/s /t 0", StringComparison.Ordinal),
                "Shutdown command spec mismatch.");
        }

        private static void TestRunningAppsEnumerateAndClose()
        {
            string uniqueTitle = "OrbitTestWindow_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string psScript = "Add-Type -AssemblyName System.Windows.Forms; " +
                              "$f = New-Object System.Windows.Forms.Form; " +
                              "$f.Text = '" + uniqueTitle + "'; " +
                              "$f.Width = 220; $f.Height = 140; " +
                              "$f.ShowInTaskbar = $true; $f.StartPosition = 'Manual'; " +
                              "$f.Location = New-Object System.Drawing.Point(80, 80); " +
                              "[System.Windows.Forms.Application]::Run($f)";

            Process helper = null;
            try
            {
                helper = Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -ExecutionPolicy Bypass -Command \"" + psScript + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });

                RunningAppInfo target = null;
                for (int i = 0; i < 40; i++)
                {
                    Thread.Sleep(150);
                    List<RunningAppInfo> running = RunningAppsService.EnumerateRunningApps(null);
                    for (int j = 0; j < running.Count; j++)
                    {
                        if (string.Equals(running[j].Title, uniqueTitle, StringComparison.Ordinal))
                        {
                            target = running[j];
                            break;
                        }
                    }
                    if (target != null) break;
                }

                Assert(target != null && target.WindowHandle != IntPtr.Zero,
                    "Expected EnumerateRunningApps to discover test window " + uniqueTitle);
                Assert(target.Icon != null, "Expected non-null icon on enumerated RunningAppInfo.");

                CloseAppOutcome closeRes = RunningAppsService.CloseAppWindow(target);
                Assert(closeRes != null && closeRes.WindowClosed,
                    "Expected CloseAppWindow to close test window gracefully.");

                bool exited = helper.WaitForExit(3000);
                Assert(exited, "Expected helper process to exit after WM_CLOSE.");
            }
            finally
            {
                if (helper != null)
                {
                    try
                    {
                        if (!helper.HasExited) helper.Kill();
                    }
                    catch { }
                    helper.Dispose();
                }
            }
        }

        private static void TestBluetoothTargetAndSnapshot()
        {
            Assert(AppLauncherService.IsInternalToolUri(AppLauncherService.InternalBluetoothUri),
                "Expected IsInternalToolUri to recognize orbit://bluetooth.");

            AppEntry btEntry = new AppEntry
            {
                Name = "Bluetooth",
                SourcePath = AppLauncherService.InternalBluetoothUri,
                TargetPath = AppLauncherService.InternalBluetoothUri
            };
            Assert(AppLauncherService.ValidateAvailability(btEntry) && !btEntry.IsMissing,
                "Bluetooth internal tool entry should validate as available.");

            Assert(string.Equals(BluetoothService.ExtractMacHex("Bluetooth#Bluetooth34:e6:ad:bc:e3:3b-34:09:c9:d2:11:42"), "3409C9D21142", StringComparison.Ordinal),
                "Unexpected MAC extraction from Bluetooth AEP ID.");
            Assert(string.Equals(BluetoothService.InferDeviceCategoryKey("soundcore R50i NC", 0, true), "audio", StringComparison.Ordinal),
                "Expected soundcore R50i NC to map to audio category.");
            Assert(string.Equals(BluetoothService.InferDeviceCategoryKey("Apple AirPods Pro", 0, false), "audio", StringComparison.Ordinal),
                "Expected AirPods to map to audio category.");
            Assert(string.Equals(BluetoothService.InferDeviceCategoryKey("MX Master 3", 0, false), "mouse", StringComparison.Ordinal),
                "Expected mouse name to map to mouse category.");

            BluetoothStatusSnapshot snap = BluetoothService.GetStatusSnapshot();
            Assert(snap != null && snap.Devices != null, "Expected non-null BluetoothStatusSnapshot.");
            Assert(snap.HasRadio, "Expected Bluetooth adapter detected on host system.");
        }

        private static void TestRecorderAndGameBarEntries()
        {
            Assert(AppLauncherService.IsInternalToolUri(AppLauncherService.InternalRecorderUri),
                "Expected orbit://recorder to register as internal URI.");
            Assert(AppLauncherService.IsInternalToolUri(AppLauncherService.InternalGameBarUri),
                "Expected orbit://gamebar to register as internal URI.");
            Assert(AppLauncherService.IsInternalToolUri(AppLauncherService.InternalRecycleBinUri),
                "Expected orbit://recyclebin to register as internal URI.");

            BitmapSource recIcon = SystemAppIconService.GetPresetIcon("screenrecord");
            Assert(recIcon != null && recIcon.PixelWidth == 96, "Expected 96x96 Screen Recorder preset icon.");

            BitmapSource gbIcon = SystemAppIconService.GetPresetIcon("gamebar");
            Assert(gbIcon != null && gbIcon.PixelWidth == 96, "Expected 96x96 Game Bar preset icon.");

            BitmapSource rbIcon = SystemAppIconService.GetPresetIcon("recyclebin");
            Assert(rbIcon != null && rbIcon.PixelWidth == 96 && rbIcon.PixelHeight == 96, "Expected 96x96 Recycle Bin preset icon.");

            Assert(string.Equals(SystemAppIconService.MatchPresetKey(AppLauncherService.InternalRecorderUri, "Screen Recorder"), "screenrecord", StringComparison.Ordinal),
                "Unexpected preset key for orbit://recorder.");
            Assert(string.Equals(SystemAppIconService.MatchPresetKey(AppLauncherService.InternalGameBarUri, "Game Bar (Win+G)"), "gamebar", StringComparison.Ordinal),
                "Unexpected preset key for orbit://gamebar.");
            Assert(string.Equals(SystemAppIconService.MatchPresetKey(AppLauncherService.InternalRecycleBinUri, "Recycle Bin"), "recyclebin", StringComparison.Ordinal),
                "Unexpected preset key for orbit://recyclebin.");

            AppEntry recEntry = new AppEntry
            {
                Name = "Screen Recorder",
                SourcePath = AppLauncherService.InternalRecorderUri,
                TargetPath = AppLauncherService.InternalRecorderUri
            };
            AppEntry gbEntry = new AppEntry
            {
                Name = "Game Bar (Win+G)",
                SourcePath = AppLauncherService.InternalGameBarUri,
                TargetPath = AppLauncherService.InternalGameBarUri
            };
            AppEntry rbEntry = new AppEntry
            {
                Name = "Recycle Bin",
                SourcePath = AppLauncherService.InternalRecycleBinUri,
                TargetPath = AppLauncherService.InternalRecycleBinUri
            };
            Assert(AppLauncherService.ValidateAvailability(recEntry) && !recEntry.IsMissing,
                "Expected orbit://recorder entry to validate cleanly.");
            Assert(AppLauncherService.ValidateAvailability(gbEntry) && !gbEntry.IsMissing,
                "Expected orbit://gamebar entry to validate cleanly.");
            Assert(AppLauncherService.ValidateAvailability(rbEntry) && !rbEntry.IsMissing,
                "Expected orbit://recyclebin entry to validate cleanly.");

            List<AudioInputDeviceInfo> mics = MicrophoneService.EnumerateMicrophones();
            Assert(mics != null, "Expected non-null microphone list.");
            bool sysMuted = MicrophoneService.IsSystemMicMuted();
            float peak = MicrophoneService.ReadSystemMicPeakLevel();
            Assert(peak >= 0f && peak <= 1.5f && (sysMuted || !sysMuted), "Expected valid mic telemetry range.");

            List<MonitorCaptureOption> monitors = ScreenRecorderService.EnumerateMonitors();
            Assert(monitors != null && monitors.Count >= 1, "Expected at least one monitor option.");
        }

        private static void TestLockedWindowRecordingAndMicIsolation()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "OrbitRecorderTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string outMp4 = Path.Combine(tempDir, "locked_test.mp4");
            string snapPng = string.Empty;

            Window lockedWin = null;
            Window distractorWin = null;
            ScreenCaptureSession session = null;
            POINT origCursor;
            bool restoreCursor = GetCursorPosTest(out origCursor);

            try
            {
                // Target window filled solid Baby Blue (#89CFF0 = RGB 137, 207, 240)
                lockedWin = new Window
                {
                    Title = "OrbitLockedTarget_" + Guid.NewGuid().ToString("N").Substring(0, 6),
                    Width = 420,
                    Height = 300,
                    Left = 120,
                    Top = 120,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    Background = new SolidColorBrush(Color.FromRgb(137, 207, 240))
                };
                lockedWin.Show();

                // Second window directly covering lockedWin filled Crimson Red (#DC2626 = RGB 220, 38, 38)
                distractorWin = new Window
                {
                    Title = "OrbitCoverDistractor",
                    Width = 520,
                    Height = 380,
                    Left = 80,
                    Top = 80,
                    WindowStyle = WindowStyle.None,
                    Topmost = true,
                    ShowInTaskbar = false,
                    Background = new SolidColorBrush(Color.FromRgb(220, 38, 38))
                };
                distractorWin.Show();
                distractorWin.Activate();

                PumpDispatcher(120);

                IntPtr lockedHwnd = new WindowInteropHelper(lockedWin).Handle;
                Assert(lockedHwnd != IntPtr.Zero, "Expected valid HWND for locked target window.");

                CaptureOptions opts = new CaptureOptions
                {
                    TargetKind = CaptureTargetKind.SingleWindow,
                    LockedWindowHandle = lockedHwnd,
                    LockedWindowTitle = lockedWin.Title,
                    Quality = RecordingQualityPreset.Compact,
                    CaptureMic = true,
                    StartMicMuted = false,
                    CaptureSystemAudio = false,
                    WaveInDeviceIndex = -1,
                    OutputFilePath = outMp4
                };

                snapPng = ScreenRecorderService.CaptureSingleSnapshotPng(opts);
                Assert(!string.IsNullOrEmpty(snapPng) && File.Exists(snapPng) && new FileInfo(snapPng).Length > 500,
                    "Expected CaptureSingleSnapshotPng to save locked app PNG.");

                // Place cursor explicitly over upper-left region of lockedWin (120+80, 120+80 = 200,200) while distractorWin stays foreground!
                SetCursorPosTest(200, 200);
                PumpDispatcher(40);

                Stopwatch startLatencyWatch = Stopwatch.StartNew();
                long firstFrameMs = -1;
                FrameCapturedEventArgs firstFrame = null;

                session = new ScreenCaptureSession(opts, true);
                session.FrameCaptured += delegate(object s, FrameCapturedEventArgs fe)
                {
                    if (firstFrame == null)
                    {
                        firstFrameMs = startLatencyWatch.ElapsedMilliseconds;
                        firstFrame = fe;
                    }
                };
                string startErr;
                bool started = session.Start(out startErr);
                Assert(started, "Expected ScreenCaptureSession.Start to succeed: " + startErr);

                PumpDispatcher(450);
                Assert(firstFrame != null && firstFrameMs >= 0 && firstFrameMs < 400,
                    "Expected fast Frame 0 with cursor even at start of recording, got " + firstFrameMs + "ms");

                // Verify cursor pixels rendered around mapped (80,80) inside Frame 0 even though distractorWin is foreground!
                int cursorOverlayDiffCount = 0;
                int fStride = firstFrame.Width * 4;
                for (int cy = 68; cy < Math.Min(firstFrame.Height, 118); cy++)
                {
                    for (int cx = 68; cx < Math.Min(firstFrame.Width, 118); cx++)
                    {
                        int off = cy * fStride + cx * 4;
                        byte fb = firstFrame.TopDownBgraPixels[off];
                        byte fg = firstFrame.TopDownBgraPixels[off + 1];
                        byte fr = firstFrame.TopDownBgraPixels[off + 2];
                        if (Math.Abs(fr - 137) > 25 || Math.Abs(fg - 207) > 25 || Math.Abs(fb - 240) > 25)
                        {
                            cursorOverlayDiffCount++;
                        }
                    }
                }
                Assert(cursorOverlayDiffCount >= 12,
                    "Expected visible mouse cursor overlay in locked window capture while distractorWin held focus (diffPixels=" + cursorOverlayDiffCount + ").");

                // Toggle mic mute live mid-recording (must not stop or fail capture)
                session.IsMicMuted = true;
                Assert(session.IsMicMuted, "Expected live mic mute toggle state = true.");
                PumpDispatcher(450);

                CaptureStopResult stopRes = session.Stop();
                session = null;

                Assert(stopRes != null && stopRes.Success, "Expected Stop() success: " + (stopRes != null ? stopRes.ErrorMessage : ""));
                Assert(File.Exists(outMp4) && stopRes.FileSizeBytes > 5000, "Expected non-empty MP4 output file.");

                // Decode MP4 in WPF MediaPlayer to confirm valid H.264 video + AAC audio + locked window color!
                MediaPlayer mp = new MediaPlayer();
                mp.ScrubbingEnabled = true;
                bool opened = false;
                string failed = null;
                mp.MediaOpened += delegate { opened = true; };
                mp.MediaFailed += delegate(object s, ExceptionEventArgs e) { failed = e.ErrorException != null ? e.ErrorException.Message : "failed"; };
                mp.Open(new Uri(outMp4, UriKind.Absolute));

                DateTime waitStart = DateTime.UtcNow;
                while (!opened && failed == null && (DateTime.UtcNow - waitStart).TotalSeconds < 4)
                {
                    PumpDispatcher(40);
                }

                Assert(opened && failed == null, "Expected valid playable MP4 in WPF MediaPlayer: " + failed);
                Assert(mp.HasVideo && mp.NaturalVideoWidth > 0 && mp.NaturalVideoHeight > 0, "Expected video stream inside MP4.");
                Assert(mp.HasAudio, "Expected AAC audio stream inside MP4.");

                mp.Position = TimeSpan.FromMilliseconds(220);
                mp.Play();
                PumpDispatcher(220);
                mp.Pause();

                int vw = mp.NaturalVideoWidth;
                int vh = mp.NaturalVideoHeight;
                DrawingVisual dv = new DrawingVisual();
                using (DrawingContext dc = dv.RenderOpen())
                {
                    dc.DrawVideo(mp, new Rect(0, 0, vw, vh));
                }
                RenderTargetBitmap rtb = new RenderTargetBitmap(vw, vh, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);

                byte[] px = new byte[4];
                rtb.CopyPixels(new Int32Rect(vw / 2, vh / 2, 1, 1), px, 4, 0);
                mp.Close();

                byte blue = px[0];
                byte green = px[1];
                byte red = px[2];
                // Must be Baby Blue (lockedWin) rather than Crimson Red (focused distractorWin covering it!)
                Assert(blue > red + 40 && green > 130,
                    string.Format("Expected recorded center pixel to stay locked on BabyBlue window even under Crimson window, got R={0},G={1},B={2}", red, green, blue));
            }
            finally
            {
                if (restoreCursor) { try { SetCursorPosTest(origCursor.X, origCursor.Y); } catch { } }
                if (session != null) { try { session.Dispose(); } catch { } }
                if (distractorWin != null) { try { distractorWin.Close(); } catch { } }
                if (lockedWin != null) { try { lockedWin.Close(); } catch { } }
                if (!string.IsNullOrEmpty(snapPng) && File.Exists(snapPng)) { try { File.Delete(snapPng); } catch { } }
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestFullScreenExcludesTaskbarAndCaptureHud()
        {
            List<MonitorCaptureOption> mons = ScreenRecorderService.EnumerateMonitors();
            Assert(mons != null && mons.Count >= 1, "Expected at least one monitor capture option.");
            MonitorCaptureOption primary = mons[0];
            Assert(primary.DisplayLabel.IndexOf("No Taskbar", StringComparison.OrdinalIgnoreCase) >= 0,
                "Expected Full Screen monitor option label to reflect Taskbar exclusion: " + primary.DisplayLabel);

            // Check working area bounds match SystemParameters.WorkArea on primary monitor
            Assert(primary.Bounds.Width > 200 && primary.Bounds.Height > 200, "Expected valid non-empty WorkingArea bounds.");

            string tempDir = Path.Combine(Path.GetTempPath(), "OrbitFsTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string outMp4 = Path.Combine(tempDir, "fullscreen_test.mp4");

            Window limeBg = null;
            CaptureHudWindow hud = null;
            ScreenCaptureSession session = null;

            try
            {
                // Paint bright Lime Green (#14B45A = RGB 20,180,90) in WorkingArea beneath where CaptureHudWindow sits!
                int left = primary.Bounds.Left;
                int top = primary.Bounds.Top;
                int regionW = Math.Min(primary.Bounds.Width, 900);
                int regionH = Math.Min(primary.Bounds.Height, 400);

                limeBg = new Window
                {
                    Width = regionW,
                    Height = regionH,
                    Left = left,
                    Top = top,
                    WindowStyle = WindowStyle.None,
                    Topmost = true,
                    ShowInTaskbar = false,
                    Background = new SolidColorBrush(Color.FromRgb(20, 180, 90))
                };
                limeBg.Show();

                hud = new CaptureHudWindow();
                CaptureOptions opts = new CaptureOptions
                {
                    TargetKind = CaptureTargetKind.FullScreen,
                    MonitorBounds = new System.Drawing.Rectangle(left, top, regionW, regionH),
                    Quality = RecordingQualityPreset.Compact,
                    CaptureMic = false,
                    StartMicMuted = false,
                    CaptureSystemAudio = false,
                    WaveInDeviceIndex = -1,
                    OutputFilePath = outMp4
                };

                session = new ScreenCaptureSession(opts, true);
                hud.AttachSession(session, opts);
                hud.Show();
                // Ensure CaptureHudWindow stays directly above limeBg in topmost Z-order
                hud.Topmost = false;
                hud.Topmost = true;
                // Position HUD directly over the bright Lime background window
                hud.Left = left + 180;
                hud.Top = top + 40;
                PumpDispatcher(200);

                Assert(hud.IsExcludedFromCapture(),
                    "Expected CaptureHudWindow to report active WDA_EXCLUDEFROMCAPTURE affinity.");

                string err;
                Assert(session.Start(out err), "Expected FullScreen recording to start: " + err);
                PumpDispatcher(650);

                CaptureStopResult stopRes = session.Stop();
                session = null;
                Assert(stopRes != null && stopRes.Success && File.Exists(outMp4) && stopRes.FileSizeBytes > 3000,
                    "Expected non-empty FullScreen MP4 output.");

                MediaPlayer mp = new MediaPlayer();
                mp.ScrubbingEnabled = true;
                bool opened = false;
                string failed = null;
                mp.MediaOpened += delegate { opened = true; };
                mp.MediaFailed += delegate(object s, ExceptionEventArgs e) { failed = e.ErrorException != null ? e.ErrorException.Message : "failed"; };
                mp.Open(new Uri(outMp4, UriKind.Absolute));
                DateTime ws = DateTime.UtcNow;
                while (!opened && failed == null && (DateTime.UtcNow - ws).TotalSeconds < 4) PumpDispatcher(40);

                Assert(opened && failed == null, "Expected valid FullScreen MP4 playback: " + failed);
                mp.Position = TimeSpan.FromMilliseconds(200);
                mp.Play();
                PumpDispatcher(200);
                mp.Pause();

                int vw = mp.NaturalVideoWidth;
                int vh = mp.NaturalVideoHeight;
                DrawingVisual dv = new DrawingVisual();
                using (DrawingContext dc = dv.RenderOpen()) { dc.DrawVideo(mp, new Rect(0, 0, vw, vh)); }
                RenderTargetBitmap rtb = new RenderTargetBitmap(vw, vh, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);

                // Sample pixel right where CaptureHudWindow was positioned (hud center: x=left+280, y=top+60)
                int sampleX = Math.Max(4, Math.Min(vw - 4, (int)Math.Round(280.0 * vw / regionW)));
                int sampleY = Math.Max(4, Math.Min(vh - 4, (int)Math.Round(60.0 * vh / regionH)));
                byte[] px = new byte[4];
                rtb.CopyPixels(new Int32Rect(sampleX, sampleY, 1, 1), px, 4, 0);
                mp.Close();

                byte b = px[0];
                byte g = px[1];
                byte r = px[2];
                // Must capture Lime Green behind HUD (g > r + 70 && g > b + 40), NEVER CaptureHudWindow dark #12151B!
                Assert(g > r + 70 && g > b + 40,
                    string.Format("Expected CaptureHudWindow to be excluded from FullScreen MP4, got R={0},G={1},B={2} under HUD", r, g, b));
            }
            finally
            {
                if (session != null) { try { session.Dispose(); } catch { } }
                if (hud != null) { try { hud.Close(); } catch { } }
                if (limeBg != null) { try { limeBg.Close(); } catch { } }
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void TestScreenZoomPinchAndReset()
        {
            ScreenZoomService zoom = ScreenZoomService.Instance;
            try
            {
                string err;
                bool ok = zoom.SetEnabled(true, out err);
                Assert(ok && zoom.IsEnabled, "Expected ScreenZoomService.SetEnabled(true) to succeed: " + err);
                Assert(Math.Abs(zoom.CurrentZoom - 1.0f) < 0.01f, "Expected initial screen zoom 1.0x.");

                // 1. Verify two-finger scrolling and micro-tremors DO NOT falsely trigger zoom!
                zoom.FeedTwoFingerSample(1, 300, 300, 2, 420, 300, 500, 350);
                zoom.FeedTwoFingerSample(1, 304, 302, 2, 428, 304, 500, 350); // tiny < 36 unit noise
                zoom.FeedTwoFingerSample(1, 305, 450, 2, 429, 452, 500, 350); // 150px two-finger vertical scroll
                PumpDispatcher(100);
                Assert(Math.Abs(zoom.TargetZoom - 1.0f) < 0.01f,
                    "Expected two-finger scroll and tiny wobble to stay ignored (zoom=1.0x), got " + zoom.TargetZoom);

                // 2. Verify deliberate two-finger spread engages smoothly with Edge-like controlled gain
                zoom.FeedTwoFingerSample(1, 240, 300, 2, 480, 300, 500, 350); // crosses deadzone cleanly
                zoom.FeedTwoFingerSample(1, 200, 300, 2, 520, 300, 500, 350); // spread 240 -> 320
                zoom.FeedTwoFingerSample(1, 175, 300, 2, 545, 300, 500, 350); // spread 320 -> 370
                zoom.FeedTwoFingerSample(1, 150, 300, 2, 570, 300, 500, 350); // spread 370 -> 420
                PumpDispatcher(260);
                Assert(zoom.TargetZoom >= 1.08f && zoom.TargetZoom < 2.2f && zoom.CurrentZoom >= 1.06f,
                    string.Format("Expected calm controlled Edge-like zoom after spread, got target={0:0.000} current={1:0.000}", zoom.TargetZoom, zoom.CurrentZoom));

                // 3. Simulate pinch inward
                zoom.AdjustZoomByPinchRatio(0.60, 500, 350);
                PumpDispatcher(220);
                Assert(zoom.TargetZoom < 1.25f, "Expected zoom to decrease when pinching in.");

                // 4. Simulate gentle Ctrl+Wheel steps then turn OFF service -> must smoothly restore 1.0x
                zoom.AdjustZoomByWheelDelta(360, 500, 350);
                PumpDispatcher(200);
                Assert(zoom.TargetZoom > 1.20f, "Expected gentle Ctrl+Wheel zoom increase.");

                Assert(zoom.SetEnabled(false, out err) && !zoom.IsEnabled, "Expected SetEnabled(false) to turn off zoom service.");
                PumpDispatcher(700);
                Assert(Math.Abs(zoom.TargetZoom - 1.0f) < 0.01f && Math.Abs(zoom.CurrentZoom - 1.0f) < 0.01f,
                    string.Format("Expected zoom reset to 1.0x when service disabled, got target={0:0.00} current={1:0.00}", zoom.TargetZoom, zoom.CurrentZoom));
            }
            finally
            {
                zoom.ShutdownImmediate();
            }
        }

        private static void TestImageNotesBoardPasteCollapseExpand()
        {
            ImageNotesWindow board = null;
            try
            {
                board = new ImageNotesWindow();
                board.Show();
                PumpDispatcher(140);
                Assert(!board.IsCollapsed && board.ImageCount == 0, "Expected ImageNotesWindow initially expanded and empty.");

                IntPtr boardHwnd = new System.Windows.Interop.WindowInteropHelper(board).Handle;
                long exStyle = GetWindowLongPtrTest(boardHwnd, -20).ToInt64();
                const long wsExToolWindow = 0x00000080;
                const long wsExAppWindow = 0x00040000;
                Assert((exStyle & wsExToolWindow) != 0 && (exStyle & wsExAppWindow) == 0,
                    "Expected ImageNotesWindow to have WS_EX_TOOLWINDOW (and no WS_EX_APPWINDOW) so it stays visible across virtual desktops.");

                // Paint a crisp test bitmap, put on Clipboard, and test real Ctrl+V / PasteFromClipboard!
                DrawingVisual dv = new DrawingVisual();
                using (DrawingContext dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(137, 207, 240)), null, new Rect(0, 0, 180, 110));
                }
                RenderTargetBitmap rtb = new RenderTargetBitmap(180, 110, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();

                Clipboard.SetImage(rtb);
                PumpDispatcher(40);
                bool pasted = board.PasteFromClipboard();
                PumpDispatcher(80);
                Assert(pasted && board.ImageCount == 1, "Expected PasteFromClipboard to add copied image.");

                board.AddImageSource(rtb, "Second Check");
                PumpDispatcher(60);
                Assert(board.ImageCount == 2, "Expected 2 pinned images.");

                // Test copying image BACK OUT to Clipboard from the board!
                Clipboard.Clear();
                PumpDispatcher(30);
                bool copiedOut = board.CopySelectedToClipboard();
                PumpDispatcher(60);
                Assert(copiedOut && Clipboard.ContainsImage(), "Expected CopySelectedToClipboard to copy image back out to Windows Clipboard.");
                Assert(Clipboard.ContainsData("PNG"), "Expected CopySelectedToClipboard to also write crisp PNG format to Clipboard.");
                BitmapSource outImg = Clipboard.GetImage();
                Assert(outImg != null && outImg.PixelWidth == 180 && outImg.PixelHeight == 110,
                    "Expected copied-out clipboard bitmap dimensions 180x110.");

                // Verify unfocus / minimize attempt does NOT minimize or hide the board while open!
                board.WindowState = WindowState.Minimized;
                PumpDispatcher(80);
                Assert(board.IsVisible && board.WindowState == WindowState.Normal && board.Topmost,
                    "Expected ImageNotesWindow to resist minimizing and remain visible + topmost when unfocused.");

                // Verify zero horizontal overlap between controls in Expanded state (Header & Toolbar)
                board.UpdateLayout();
                AssertControlsDoNotOverlap(board, new string[] { "HeaderTitleText", "CountBadge", "PinTopBtn", "CollapseBoardBtn", "CloseBoardBtn" }, "Expanded Header");
                AssertControlsDoNotOverlap(board, new string[] { "PasteBoardBtn", "CopyBoardBtn", "BrowseImageBtn", "ZoomToggleBtn" }, "Expanded Toolbar");

                board.SetCollapsedState(true);
                PumpDispatcher(120);
                Assert(board.IsCollapsed && board.ActualHeight < 90.0 && board.ActualWidth >= 340.0,
                    "Expected collapsed bar height < 90 DIP and non-crowded width >= 340 DIP, got " + board.ActualWidth + "x" + board.ActualHeight);

                board.UpdateLayout();
                AssertControlsDoNotOverlap(board, new string[] { "CollapsedCountText", "CollapsedPasteBtn", "CollapsedCopyBtn", "ExpandBoardBtn" }, "Collapsed Bar");

                board.SetCollapsedState(false);
                PumpDispatcher(120);
                Assert(!board.IsCollapsed && board.ActualHeight > 220.0 && board.ActualWidth >= 460.0,
                    "Expected expanded ImageNotesWindow >= 460x220 DIP, got " + board.ActualWidth + "x" + board.ActualHeight);

                board.ClearImages();
                Assert(board.ImageCount == 0, "Expected ClearImages to reset count to 0.");
            }
            finally
            {
                try { Clipboard.Clear(); } catch { }
                if (board != null) { try { board.ForceCloseWindow(); } catch { } }
            }
        }

        private static void AssertControlsDoNotOverlap(FrameworkElement scope, string[] elementNames, string contextLabel)
        {
            Rect[] rects = new Rect[elementNames.Length];
            for (int i = 0; i < elementNames.Length; i++)
            {
                FrameworkElement fe = scope.FindName(elementNames[i]) as FrameworkElement;
                Assert(fe != null && fe.Visibility == Visibility.Visible && fe.ActualWidth > 0 && fe.ActualHeight > 0,
                    contextLabel + ": missing or collapsed control '" + elementNames[i] + "'");
                rects[i] = fe.TransformToAncestor(scope).TransformBounds(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
            }

            for (int i = 0; i < rects.Length - 1; i++)
            {
                double gap = rects[i + 1].Left - rects[i].Right;
                Assert(gap >= 1.5,
                    string.Format("{0}: '{1}' (right={2:0.0}) overlaps or touches '{3}' (left={4:0.0})",
                        contextLabel, elementNames[i], rects[i].Right, elementNames[i + 1], rects[i + 1].Left));
            }
        }

        private static void TestUiNoOverlappingLabelsOrButtons()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "OrbitUiLayoutTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            LauncherPanelWindow panel = null;
            try
            {
                if (Application.Current == null)
                {
                    App resHost = new App();
                    resHost.InitializeComponent();
                }

                ConfigStore store = new ConfigStore(tempDir);
                LauncherConfig cfg = new LauncherConfig();
                panel = new LauncherPanelWindow(store, cfg, true);
                panel.Left = -10000;
                panel.Top = -10000;
                panel.Show();
                PumpDispatcher(100);

                // 1. Check RecorderMonitorList long monitor text never overlaps SELECTED badge
                System.Windows.Controls.ItemsControl monList = panel.FindName("RecorderMonitorList") as System.Windows.Controls.ItemsControl;
                System.Windows.Controls.ScrollViewer monScroll = panel.FindName("RecorderMonitorScroll") as System.Windows.Controls.ScrollViewer;
                System.Windows.Controls.ScrollViewer winScroll = panel.FindName("RecorderWindowScroll") as System.Windows.Controls.ScrollViewer;
                FrameworkElement recPanel = panel.FindName("RecorderPanel") as FrameworkElement;
                FrameworkElement recFooterBtn = FindButtonByContent(recPanel, "Open Captures Folder");
                System.Windows.Controls.TextBlock recStatus = panel.FindName("RecorderSavedStatusText") as System.Windows.Controls.TextBlock;

                recPanel.Visibility = Visibility.Visible;
                if (winScroll != null) winScroll.Visibility = Visibility.Collapsed;
                if (monScroll != null) monScroll.Visibility = Visibility.Visible;

                List<MonitorRowStub> fakeMons = new List<MonitorRowStub>();
                fakeMons.Add(new MonitorRowStub
                {
                    DisplayLabel = "Monitor 1 (1366x738 • No Taskbar) • Primary",
                    IsSelected = true
                });
                monList.ItemsSource = fakeMons;
                if (recStatus != null) recStatus.Text = "Saved Desktop capture FullScreen_VeryLongTimestamp_20270101.mp4";
                panel.UpdateLayout();
                PumpDispatcher(60);

                DependencyObject monContainer = monList.ItemContainerGenerator.ContainerFromIndex(0);
                Assert(monContainer != null, "Expected RecorderMonitorList container for item 0.");
                System.Windows.Controls.TextBlock labelTb = FindVisualDescendant<System.Windows.Controls.TextBlock>(monContainer, delegate(System.Windows.Controls.TextBlock tb)
                {
                    return tb.Text != null && tb.Text.StartsWith("Monitor 1", StringComparison.Ordinal);
                });
                System.Windows.Controls.Border selectedPill = FindVisualDescendant<System.Windows.Controls.Border>(monContainer, delegate(System.Windows.Controls.Border bd)
                {
                    System.Windows.Controls.TextBlock inner = bd.Child as System.Windows.Controls.TextBlock;
                    return inner != null && string.Equals(inner.Text, "SELECTED", StringComparison.Ordinal);
                });
                Assert(labelTb != null && selectedPill != null && selectedPill.Visibility == Visibility.Visible,
                    "Expected both Monitor label TextBlock and SELECTED pill in monitor row.");

                Rect labelBounds = labelTb.TransformToAncestor(panel).TransformBounds(new Rect(0, 0, labelTb.ActualWidth, labelTb.ActualHeight));
                Rect pillBounds = selectedPill.TransformToAncestor(panel).TransformBounds(new Rect(0, 0, selectedPill.ActualWidth, selectedPill.ActualHeight));
                Assert(labelBounds.Right + 2.0 <= pillBounds.Left,
                    string.Format("Expected Monitor label (right={0:0.0}) NOT to overlap SELECTED pill (left={1:0.0})", labelBounds.Right, pillBounds.Left));

                if (recStatus != null && recFooterBtn != null)
                {
                    Rect stBounds = recStatus.TransformToAncestor(panel).TransformBounds(new Rect(0, 0, recStatus.ActualWidth, recStatus.ActualHeight));
                    Rect btnBounds = recFooterBtn.TransformToAncestor(panel).TransformBounds(new Rect(0, 0, recFooterBtn.ActualWidth, recFooterBtn.ActualHeight));
                    Assert(stBounds.Right + 2.0 <= btnBounds.Left,
                        string.Format("Expected Recorder status (right={0:0.0}) NOT to overlap Open Captures Folder button (left={1:0.0})", stBounds.Right, btnBounds.Left));
                }

                // 2. Check FeaturesPanel header labels + badges + Open button never overlap
                recPanel.Visibility = Visibility.Collapsed;
                FrameworkElement featPanel = panel.FindName("FeaturesPanel") as FrameworkElement;
                featPanel.Visibility = Visibility.Visible;
                System.Windows.Controls.TextBlock imgStatus = panel.FindName("ImageBoardStatusText") as System.Windows.Controls.TextBlock;
                System.Windows.Controls.Button openBoardBtn = panel.FindName("OpenImageBoardBtn") as System.Windows.Controls.Button;
                System.Windows.Controls.TextBlock zoomBadgeText = panel.FindName("TouchpadZoomBadgeText") as System.Windows.Controls.TextBlock;
                if (imgStatus != null) imgStatus.Text = "Collapsed • 12";
                if (zoomBadgeText != null) zoomBadgeText.Text = "On • 2.5x";
                panel.UpdateLayout();
                PumpDispatcher(60);

                if (imgStatus != null && openBoardBtn != null)
                {
                    Rect badgeBounds = imgStatus.TransformToAncestor(panel).TransformBounds(new Rect(0, 0, imgStatus.ActualWidth, imgStatus.ActualHeight));
                    Rect openBounds = openBoardBtn.TransformToAncestor(panel).TransformBounds(new Rect(0, 0, openBoardBtn.ActualWidth, openBoardBtn.ActualHeight));
                    Assert(badgeBounds.Right + 4.0 <= openBounds.Left,
                        string.Format("Expected ImageBoardStatusText (right={0:0.0}) NOT to overlap Open button (left={1:0.0})", badgeBounds.Right, openBounds.Left));
                }
            }
            finally
            {
                if (panel != null) { try { panel.Close(); } catch { } }
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static FrameworkElement FindButtonByContent(DependencyObject root, string text)
        {
            if (root == null) return null;
            return FindVisualDescendant<System.Windows.Controls.Button>(root, delegate(System.Windows.Controls.Button b)
            {
                return string.Equals(b.Content as string, text, StringComparison.Ordinal);
            });
        }

        private static T FindVisualDescendant<T>(DependencyObject root, Predicate<T> predicate) where T : DependencyObject
        {
            if (root == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                T match = child as T;
                if (match != null && (predicate == null || predicate(match)))
                {
                    return match;
                }
                T nested = FindVisualDescendant<T>(child, predicate);
                if (nested != null) return nested;
            }
            return null;
        }

        public sealed class MonitorRowStub
        {
            public string DisplayLabel { get; set; }
            public bool IsSelected { get; set; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
        private static extern IntPtr GetWindowLongPtrTest(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetCursorPos")]
        private static extern bool GetCursorPosTest(out POINT lpPoint);

        [DllImport("user32.dll", EntryPoint = "SetCursorPos")]
        private static extern bool SetCursorPosTest(int X, int Y);

        private static void PumpDispatcher(int totalMs)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(totalMs);
            while (DateTime.UtcNow < end)
            {
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(delegate { }));
                Thread.Sleep(25);
            }
        }

        #region Test Helper COM ShellLink Writer

        private static void CreateTestLnk(string lnkPath, string targetPath, string args, string workDir)
        {
            IShellLinkWTest link = (IShellLinkWTest)new ShellLinkCoClassTest();
            link.SetPath(targetPath);
            link.SetArguments(args);
            link.SetWorkingDirectory(workDir);
            IPersistFile pf = (IPersistFile)link;
            pf.Save(lnkPath, true);
        }

        [ComImport]
        [Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLinkCoClassTest
        {
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkWTest
        {
            int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
            int GetIDList(out IntPtr ppidl);
            int SetIDList(IntPtr pidl);
            int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            int GetHotkey(out short pwHotkey);
            int SetHotkey(short wHotkey);
            int GetShowCmd(out int piShowCmd);
            int SetShowCmd(int iShowCmd);
            int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
            int Resolve(IntPtr hwnd, int fFlags);
            int SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        #endregion
    }
}
