using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using OrbitLauncher.Models;
using OrbitLauncher.Services;
using OrbitLauncher.Views;
using Forms = System.Windows.Forms;

namespace OrbitLauncher
{
    /// <summary>
    /// Application entry point coordinating the independent floating orb window,
    /// expandable launcher panel, system tray icon, single-instance guard, and persistence.
    /// </summary>
    public partial class App : Application
    {
        private SingleInstanceService _singleInstance;
        private ConfigStore _store;
        private LauncherConfig _config;
        private FloatingOrbWindow _orbWindow;
        private LauncherPanelWindow _panelWindow;
        private Forms.NotifyIcon _trayIcon;
        private Forms.ToolStripMenuItem _trayShowHideOrbItem;
        private Forms.ToolStripMenuItem _trayAutostartItem;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            try
            {
                Timeline.DesiredFrameRateProperty.OverrideMetadata(
                    typeof(Timeline),
                    new FrameworkPropertyMetadata { DefaultValue = 120 });
            }
            catch
            {
            }

            DispatcherUnhandledException += delegate(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs args)
            {
                args.Handled = true;
            };

            _singleInstance = new SingleInstanceService();
            if (!_singleInstance.TryAcquireOrNotifyExisting())
            {
                Shutdown();
                return;
            }

            _singleInstance.ActivationRequested += delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_orbWindow != null)
                    {
                        if (!_orbWindow.IsVisible) _orbWindow.Show();
                        _orbWindow.EnsureVisibleOnValidMonitor();
                        if (_panelWindow != null && !_panelWindow.IsExpanded)
                        {
                            _panelWindow.ExpandNearOrb(_orbWindow.GetOrbVisualRectPx());
                        }
                    }
                }));
            };

            _store = new ConfigStore();
            _config = _store.Load();

            // Keep saved autostart setting synchronized with actual registry state.
            bool actualAutostart = StartupService.IsEnabled();
            if (_config.StartWithWindows != actualAutostart)
            {
                _config.StartWithWindows = actualAutostart;
                _store.Save(_config);
            }

            InitializeWindows();
            InitializeTrayIcon();

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        }

        private void InitializeWindows()
        {
            _orbWindow = new FloatingOrbWindow();
            _panelWindow = new LauncherPanelWindow(_store, _config);

            List<MonitorInfoModel> monitors = WindowPositioningService.GetAllMonitors();
            Point initialCenter;
            if (_config.HasSavedPosition)
            {
                initialCenter = WindowPositioningService.ClampOrbCenterPx(
                    _config.OrbCenterXPx,
                    _config.OrbCenterYPx,
                    FloatingOrbWindow.OrbVisualDipSize,
                    monitors);
            }
            else
            {
                initialCenter = WindowPositioningService.GetDefaultOrbCenterPx(
                    FloatingOrbWindow.OrbVisualDipSize,
                    monitors);
                _config.OrbCenterXPx = initialCenter.X;
                _config.OrbCenterYPx = initialCenter.Y;
                _config.HasSavedPosition = true;
                _store.Save(_config);
            }

            _orbWindow.OrbClicked += ToggleLauncherPanel;
            _orbWindow.RunningAppsRequested += HandleRunningAppsRequested;
            _orbWindow.PowerActionRequested += HandlePowerActionRequested;
            _orbWindow.DragStarted += delegate
            {
                if (_panelWindow.IsExpanded)
                {
                    _panelWindow.Collapse(true);
                }
            };
            _orbWindow.PositionCommitted += delegate(double cx, double cy)
            {
                _config.OrbCenterXPx = cx;
                _config.OrbCenterYPx = cy;
                _config.HasSavedPosition = true;
                _store.Save(_config);
            };
            _orbWindow.AddAppRequested += delegate
            {
                _panelWindow.OpenAddApplicationDialog(_orbWindow.GetOrbVisualRectPx());
            };
            _orbWindow.AutostartToggled += delegate(bool enabled)
            {
                if (StartupService.SetEnabled(enabled))
                {
                    _config.StartWithWindows = enabled;
                    _store.Save(_config);
                }
            };
            _orbWindow.ResetPositionRequested += ResetOrbPosition;
            _orbWindow.ExitRequested += ExitApplication;
            _orbWindow.QueryExpandedState = delegate { return _panelWindow != null && _panelWindow.IsExpanded; };
            _orbWindow.QueryAutostartState = delegate { return StartupService.IsEnabled(); };

            _panelWindow.IsPointInOrbInteractiveAreaPx = delegate(int px, int py)
            {
                return _orbWindow != null && _orbWindow.ContainsInteractivePointPx(px, py);
            };
            _panelWindow.ExpandedChanged += delegate(bool expanded)
            {
                _orbWindow.SetExpandedState(expanded);
            };
            _panelWindow.RunningAppsStateChanged += delegate(bool active)
            {
                if (_orbWindow != null)
                {
                    _orbWindow.SetRunningAppsActive(active);
                }
            };
            _panelWindow.ResetPositionRequested += ResetOrbPosition;
            _panelWindow.ExitRequested += ExitApplication;

            _orbWindow.SetCenterPositionPx(initialCenter.X, initialCenter.Y);
            _orbWindow.Show();
            _orbWindow.SetCenterPositionPx(initialCenter.X, initialCenter.Y);
        }

        private void InitializeTrayIcon()
        {
            _trayIcon = new Forms.NotifyIcon();
            _trayIcon.Icon = IconAssetService.CreateTrayIcon();
            _trayIcon.Text = "OrbitLauncher";
            _trayIcon.Visible = true;

            Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
            menu.Opening += delegate
            {
                if (_trayShowHideOrbItem != null && _orbWindow != null)
                {
                    _trayShowHideOrbItem.Text = _orbWindow.IsVisible ? "Hide Floating Icon" : "Show Floating Icon";
                }
                if (_trayAutostartItem != null)
                {
                    _trayAutostartItem.Checked = StartupService.IsEnabled();
                }
            };

            Forms.ToolStripMenuItem openItem = new Forms.ToolStripMenuItem("Open Launcher");
            openItem.Click += delegate
            {
                if (_orbWindow != null)
                {
                    if (!_orbWindow.IsVisible) _orbWindow.Show();
                    _orbWindow.EnsureVisibleOnValidMonitor();
                    if (!_panelWindow.IsExpanded)
                    {
                        _panelWindow.ExpandNearOrb(_orbWindow.GetOrbVisualRectPx());
                    }
                }
            };

            _trayShowHideOrbItem = new Forms.ToolStripMenuItem("Hide Floating Icon");
            _trayShowHideOrbItem.Click += delegate
            {
                if (_orbWindow == null) return;
                if (_orbWindow.IsVisible)
                {
                    if (_panelWindow.IsExpanded) _panelWindow.Collapse(true);
                    _orbWindow.Hide();
                }
                else
                {
                    _orbWindow.Show();
                    _orbWindow.EnsureVisibleOnValidMonitor();
                }
            };

            Forms.ToolStripMenuItem resetPosItem = new Forms.ToolStripMenuItem("Reset Position");
            resetPosItem.Click += delegate { ResetOrbPosition(); };

            _trayAutostartItem = new Forms.ToolStripMenuItem("Start with Windows");
            _trayAutostartItem.CheckOnClick = true;
            _trayAutostartItem.Click += delegate
            {
                bool desired = _trayAutostartItem.Checked;
                if (StartupService.SetEnabled(desired))
                {
                    _config.StartWithWindows = desired;
                    _store.Save(_config);
                }
                else
                {
                    _trayAutostartItem.Checked = StartupService.IsEnabled();
                }
            };

            Forms.ToolStripMenuItem exitItem = new Forms.ToolStripMenuItem("Exit");
            exitItem.Click += delegate { ExitApplication(); };

            menu.Items.Add(openItem);
            menu.Items.Add(_trayShowHideOrbItem);
            menu.Items.Add(resetPosItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(_trayAutostartItem);
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(exitItem);

            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.MouseClick += delegate(object sender, Forms.MouseEventArgs e)
            {
                if (e.Button == Forms.MouseButtons.Left)
                {
                    if (_orbWindow != null)
                    {
                        if (!_orbWindow.IsVisible) _orbWindow.Show();
                        _orbWindow.EnsureVisibleOnValidMonitor();
                        ToggleLauncherPanel();
                    }
                }
            };
        }

        private void HandleRunningAppsRequested()
        {
            if (_panelWindow == null || _orbWindow == null) return;
            _orbWindow.EnsureVisibleOnValidMonitor();
            _panelWindow.ToggleRunningAppsView(_orbWindow.GetOrbVisualRectPx());
        }

        private void HandlePowerActionRequested(PowerActionKind action)
        {
            if (_orbWindow == null) return;

            bool isShutdown = action == PowerActionKind.Shutdown;
            string title = isShutdown ? "Shut Down Windows?" : "Restart Windows?";
            string message = isShutdown
                ? "Your computer will close open apps and turn off immediately."
                : "Your computer will close open apps and restart immediately.";
            string confirmLabel = isShutdown ? "Shut Down" : "Restart";

            if (_panelWindow != null)
            {
                _panelWindow.SetExternalModalActive(true);
            }

            try
            {
                Point orbCenter = _orbWindow.GetCenterPositionPx();
                List<MonitorInfoModel> monitors = WindowPositioningService.GetAllMonitors();
                MonitorInfoModel mon = WindowPositioningService.FindMonitorForPoint(orbCenter.X, orbCenter.Y, monitors);
                double scale = mon.ScaleFactor > 0 ? mon.ScaleFactor : 1.0;

                ConfirmActionDialog dlg = new ConfirmActionDialog(title, message, confirmLabel, isShutdown);
                double approxWidthDip = 344.0;
                double approxHeightDip = 186.0;
                dlg.Left = ((mon.WorkArea.Left + mon.WorkArea.Right) / 2.0) / scale - approxWidthDip / 2.0;
                dlg.Top = ((mon.WorkArea.Top + mon.WorkArea.Bottom) / 2.0) / scale - approxHeightDip / 2.0;

                if (dlg.ShowDialog() == true)
                {
                    if (_panelWindow != null && _panelWindow.IsExpanded)
                    {
                        _panelWindow.Collapse(true);
                    }

                    string err;
                    if (!SystemPowerService.ExecutePowerAction(action, out err))
                    {
                        MessageBox.Show(
                            "Could not complete request: " + err,
                            "OrbitLauncher",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }
            }
            finally
            {
                if (_panelWindow != null)
                {
                    _panelWindow.SetExternalModalActive(false);
                    if (_panelWindow.IsExpanded && _panelWindow.IsVisible)
                    {
                        _panelWindow.Activate();
                    }
                }
            }
        }

        private void ToggleLauncherPanel()
        {
            if (_panelWindow == null || _orbWindow == null) return;

            if (_panelWindow.IsExpanded)
            {
                _panelWindow.Collapse(false);
            }
            else
            {
                _orbWindow.EnsureVisibleOnValidMonitor();
                _panelWindow.ExpandNearOrb(_orbWindow.GetOrbVisualRectPx());
            }
        }

        private void ResetOrbPosition()
        {
            if (_orbWindow == null) return;
            List<MonitorInfoModel> monitors = WindowPositioningService.GetAllMonitors();
            Point def = WindowPositioningService.GetDefaultOrbCenterPx(FloatingOrbWindow.OrbVisualDipSize, monitors);
            if (!_orbWindow.IsVisible) _orbWindow.Show();
            _orbWindow.AnimateToCenterPx(def.X, def.Y, 340);

            _config.OrbCenterXPx = def.X;
            _config.OrbCenterYPx = def.Y;
            _config.HasSavedPosition = true;
            _store.Save(_config);
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_orbWindow != null)
                {
                    _orbWindow.EnsureVisibleOnValidMonitor();
                    if (_panelWindow != null && _panelWindow.IsExpanded)
                    {
                        _panelWindow.ExpandNearOrb(_orbWindow.GetOrbVisualRectPx());
                    }
                }
            }));
        }

        private void ExitApplication()
        {
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }

            if (_singleInstance != null)
            {
                _singleInstance.Dispose();
                _singleInstance = null;
            }

            base.OnExit(e);
        }
    }
}
