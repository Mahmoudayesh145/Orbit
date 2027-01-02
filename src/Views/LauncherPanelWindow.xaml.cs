using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using OrbitLauncher.Interop;
using OrbitLauncher.Models;
using OrbitLauncher.Services;

namespace OrbitLauncher.Views
{
    /// <summary>
    /// Expandable, minimalist dark application launcher panel positioned dynamically
    /// adjacent to the floating orb across single or multiple monitors.
    /// </summary>
    public partial class LauncherPanelWindow : Window, INotifyPropertyChanged
    {
        private const double CardShadowMarginDip = 16.0;
        private const double CardVisualWidthDip = 340.0;
        private const string DragFormatApp = "OrbitLauncher_AppEntry";

        private readonly ConfigStore _store;
        private readonly LauncherConfig _config;
        private readonly ObservableCollection<AppEntry> _visibleApps = new ObservableCollection<AppEntry>();

        private bool _isExpanded;
        private bool _isAnimatingOut;
        private bool _isSettingsOpen;
        private bool _isAddModeOpen;
        private bool _isRunningAppsOpen;
        private bool _isBluetoothOpen;
        private bool _isRecorderOpen;
        private bool _isFeaturesOpen;
        private bool _isModalOrDragActive;
        private bool _isTileContextMenuOpen;

        private readonly ObservableCollection<InstalledAppPickItem> _filteredInstalledApps = new ObservableCollection<InstalledAppPickItem>();
        private List<InstalledAppPickItem> _allInstalledAppsCache;
        private bool _isLoadingInstalledApps;

        private readonly ObservableCollection<RunningAppInfo> _visibleRunningApps = new ObservableCollection<RunningAppInfo>();
        private List<RunningAppInfo> _allRunningAppsCache = new List<RunningAppInfo>();
        private bool _isLoadingRunningApps;

        private readonly ObservableCollection<BluetoothDeviceItem> _bluetoothDevices = new ObservableCollection<BluetoothDeviceItem>();
        private bool _isLoadingBluetooth;
        private bool _isBluetoothRadioBusy;

        private readonly ObservableCollection<RecorderTargetPickItem> _recorderWindows = new ObservableCollection<RecorderTargetPickItem>();
        private readonly ObservableCollection<MonitorTargetPickItem> _recorderMonitors = new ObservableCollection<MonitorTargetPickItem>();
        private bool _isLoadingRecorderTargets;
        private bool _recorderUseSingleWindow = true;
        private IntPtr _selectedLockedHwnd = IntPtr.Zero;
        private string _selectedLockedTitle = string.Empty;
        private int _selectedMonitorIndex = 0;
        private RecordingQualityPreset _recordingQuality = RecordingQualityPreset.Standard;
        private bool _recorderMicMuted = false;
        private bool _recorderIncludeSystemAudio = true;
        private List<AudioInputDeviceInfo> _microphones = new List<AudioInputDeviceInfo>();
        private int _selectedMicIdx = 0;
        private System.Windows.Threading.DispatcherTimer _recorderMeterTimer;
        private ScreenCaptureSession _activeCaptureSession;
        private CaptureHudWindow _activeCaptureHud;
        private ShareStageWindow _activeShareStage;
        private ImageNotesWindow _imageNotesWindow;
        private bool _isOrbHiddenForCapture;
        private bool _hasWarmedEntries;
        private bool _isBackgroundValidating;
        private bool _categoryBarBuilt;

        private Point _tileMouseDownPoint;
        private AppEntry _dragSourceEntry;
        private Border _dragSourceBorder;
        private bool _suppressNextTileClick;

        private AppEntry _alertMissingEntry;
        private AppEntry _contextMenuTargetEntry;
        private Border _contextMenuTargetBorder;
        private PixelRect _lastOrbVisualRectPx;
        private IntPtr _mouseHookHandle = IntPtr.Zero;
        private NativeMethods.LowLevelMouseProc _mouseHookDelegate;

        public event Action<bool> ExpandedChanged;
        public event Action<bool> RunningAppsStateChanged;
        public event Action<bool> FeaturesStateChanged;
        public event Action<bool> CapturePrivacyRequested;
        public event Action ResetPositionRequested;
        public event Action ExitRequested;
        public event PropertyChangedEventHandler PropertyChanged;

        public Func<int, int, bool> IsPointInOrbInteractiveAreaPx;

        public bool IsExpanded { get { return _isExpanded; } }

        public void SetExternalModalActive(bool active)
        {
            _isModalOrDragActive = active;
        }

        public bool ShowLabels
        {
            get { return _config.ShowAppLabels; }
        }

        public LauncherPanelWindow(ConfigStore store, LauncherConfig config)
            : this(store, config, false)
        {
        }

        public LauncherPanelWindow(ConfigStore store, LauncherConfig config, bool deferInitialRefresh)
        {
            _store = store;
            _config = config;

            InitializeComponent();
            DataContext = this;
            AppsItemsControl.ItemsSource = _visibleApps;
            InstalledAppsList.ItemsSource = _filteredInstalledApps;
            RunningAppsList.ItemsSource = _visibleRunningApps;
            BluetoothDevicesList.ItemsSource = _bluetoothDevices;
            RecorderWindowList.ItemsSource = _recorderWindows;
            RecorderMonitorList.ItemsSource = _recorderMonitors;
            ScreenZoomService.Instance.StateChanged += OnScreenZoomStateChanged;
            SourceInitialized += OnSourceInitialized;
            Closed += delegate
            {
                ScreenZoomService.Instance.StateChanged -= OnScreenZoomStateChanged;
                UninstallOutsideClickHook();
                ShutdownActiveCaptureSession();
                ShutdownImageNotesWindow();
            };

            if (!deferInitialRefresh)
            {
                WarmUpEntries();
            }
        }

        public void WarmUpEntries()
        {
            RefreshAllEntriesState();
            RebuildCategoryBar();
            ApplyCategoryFilter();
            _hasWarmedEntries = true;
            _categoryBarBuilt = true;
            try
            {
                PanelRoot.Measure(new Size(CardVisualWidthDip, 460.0));
                PanelRoot.Arrange(new Rect(new Size(CardVisualWidthDip, Math.Max(140.0, Math.Min(452.0, PanelRoot.DesiredSize.Height)))));
                AppsItemsControl.ApplyTemplate();
                AppsItemsControl.UpdateLayout();
            }
            catch
            {
            }
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.ApplyExtendedStyle(hwnd, NativeMethods.WS_EX_TOOLWINDOW);
        }

        public void ExpandNearOrb(PixelRect orbVisualRectPx)
        {
            _lastOrbVisualRectPx = orbVisualRectPx;
            _isAnimatingOut = false;
            _isExpanded = true;
            _isSettingsOpen = false;
            _isAddModeOpen = false;
            _isRunningAppsOpen = false;
            _isBluetoothOpen = false;
            _isRecorderOpen = false;
            _isFeaturesOpen = false;

            // Start the Orb satellite open animation immediately at t=0 before layout work!
            NotifyExpandedChanged(true);

            UpdateSettingsModeUiCore(true);

            if (!_hasWarmedEntries)
            {
                RefreshAllEntriesState();
                ApplyCategoryFilter();
                RebuildCategoryBar();
                _hasWarmedEntries = true;
                _categoryBarBuilt = true;
            }
            else if (!_categoryBarBuilt)
            {
                RebuildCategoryBar();
                _categoryBarBuilt = true;
            }

            PanelPlacementResult placement = ComputeAndApplyPlacement(orbVisualRectPx);

            PanelRoot.RenderTransformOrigin = new Point(placement.TransformOriginX, placement.TransformOriginY);
            PanelRoot.Opacity = 0.0;
            PanelScale.ScaleX = 0.93;
            PanelScale.ScaleY = 0.93;
            PanelTranslate.X = placement.SlideOffsetXPx * 0.72;
            PanelTranslate.Y = placement.SlideOffsetYPx * 0.72;

            double preScale = placement.MonitorScaleFactor > 0 ? placement.MonitorScaleFactor : 1.0;
            double preMarginPx = CardShadowMarginDip * preScale;
            Left = (placement.VisualLeftPx - preMarginPx) / preScale;
            Top = (placement.VisualTopPx - preMarginPx) / preScale;

            if (!IsVisible)
            {
                Show();
            }

            ApplyWindowPhysicalPlacement(placement);

            Topmost = true;
            Activate();
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                NativeMethods.SetForegroundWindow(hwnd);
            }

            QuarticEase easeOut = new QuarticEase { EasingMode = EasingMode.EaseOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(220);

            PanelRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(195)) { EasingFunction = easeOut });
            PanelScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, dur) { EasingFunction = easeOut });
            PanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, dur) { EasingFunction = easeOut });
            PanelTranslate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0.0, dur) { EasingFunction = easeOut });
            PanelTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, dur) { EasingFunction = easeOut });

            PlayTilesEntranceImmediateIfMaterialized();
            InstallOutsideClickHook();
            RefreshAvailabilityInBackground();
        }

        private void RefreshAvailabilityInBackground()
        {
            if (_isBackgroundValidating || _config == null || _config.Apps == null || _config.Apps.Count == 0)
            {
                return;
            }
            _isBackgroundValidating = true;
            List<AppEntry> snapshot = new List<AppEntry>(_config.Apps);

            Thread bg = new Thread(delegate()
            {
                try
                {
                    for (int i = 0; i < snapshot.Count; i++)
                    {
                        AppEntry e = snapshot[i];
                        bool prevMissing = e.IsMissing;
                        string prevHint = e.StatusHint;

                        // Validate onto temporary status cleanly, then update UI-bound props on Dispatcher if changed.
                        AppEntry probe = new AppEntry
                        {
                            Name = e.Name,
                            SourcePath = e.SourcePath,
                            TargetPath = e.TargetPath
                        };
                        AppLauncherService.ValidateAvailability(probe);

                        if (probe.IsMissing != prevMissing || !string.Equals(probe.StatusHint, prevHint, StringComparison.Ordinal))
                        {
                            AppEntry target = e;
                            bool newMissing = probe.IsMissing;
                            string newHint = probe.StatusHint;
                            Dispatcher.BeginInvoke(new Action(delegate
                            {
                                target.IsMissing = newMissing;
                                target.StatusHint = newHint;
                            }), System.Windows.Threading.DispatcherPriority.Background);
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    _isBackgroundValidating = false;
                }
            });
            bg.IsBackground = true;
            bg.SetApartmentState(ApartmentState.STA);
            bg.Start();
        }

        private PanelPlacementResult ComputeAndApplyPlacement(PixelRect orbVisualRectPx)
        {
            UpdateLayout();
            PanelRoot.Measure(new Size(CardVisualWidthDip, 460.0));
            double measuredHeight = Math.Max(140.0, Math.Min(452.0, PanelRoot.DesiredSize.Height));

            List<MonitorInfoModel> monitors = WindowPositioningService.GetAllMonitors();
            return WindowPositioningService.ComputePanelPlacement(
                orbVisualRectPx,
                CardVisualWidthDip,
                measuredHeight,
                monitors);
        }

        private void ApplyWindowPhysicalPlacement(PanelPlacementResult placement)
        {
            double scale = placement.MonitorScaleFactor;
            int marginPx = (int)Math.Round(CardShadowMarginDip * scale);
            int winLeftPx = placement.VisualLeftPx - marginPx;
            int winTopPx = placement.VisualTopPx - marginPx;

            Left = winLeftPx / scale;
            Top = winTopPx / scale;
            WindowPositioningService.PositionWindowPhysical(this, winLeftPx, winTopPx, true);

            double postScale = WindowPositioningService.GetWindowScaleFactor(this);
            if (Math.Abs(postScale - scale) > 0.01)
            {
                int postMarginPx = (int)Math.Round(CardShadowMarginDip * postScale);
                WindowPositioningService.PositionWindowPhysical(
                    this,
                    placement.VisualLeftPx - postMarginPx,
                    placement.VisualTopPx - postMarginPx,
                    true);
            }
        }

        private void RepositionNearLastOrbIfExpanded()
        {
            if (!_isExpanded || !IsVisible || _lastOrbVisualRectPx.Width <= 0) return;

            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (!_isExpanded || !IsVisible) return;
                PanelPlacementResult placement = ComputeAndApplyPlacement(_lastOrbVisualRectPx);
                PanelRoot.RenderTransformOrigin = new Point(placement.TransformOriginX, placement.TransformOriginY);
                ApplyWindowPhysicalPlacement(placement);
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        public void Collapse(bool immediate)
        {
            CollapseWithDelay(immediate, 0);
        }

        private void CollapseWithDelay(bool immediate, int delayMs)
        {
            UninstallOutsideClickHook();

            if (!_isExpanded && !IsVisible) return;

            _isExpanded = false;
            StopRecorderMeterTimer();
            NotifyExpandedChanged(false);

            if (immediate || !IsVisible)
            {
                _isAnimatingOut = false;
                Hide();
                return;
            }

            if (_isAnimatingOut) return;
            _isAnimatingOut = true;

            CubicEase easeInOut = new CubicEase { EasingMode = EasingMode.EaseInOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(195);
            TimeSpan begin = TimeSpan.FromMilliseconds(Math.Max(0, delayMs));

            DoubleAnimation fadeOut = new DoubleAnimation(0.0, dur)
            {
                BeginTime = begin,
                EasingFunction = easeInOut
            };
            fadeOut.Completed += delegate
            {
                if (!_isExpanded)
                {
                    _isAnimatingOut = false;
                    Hide();
                }
            };

            PanelRoot.BeginAnimation(OpacityProperty, fadeOut);
            PanelScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, dur) { BeginTime = begin, EasingFunction = easeInOut });
            PanelScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, dur) { BeginTime = begin, EasingFunction = easeInOut });
        }

        public void OpenAddApplicationDialog(PixelRect orbVisualRectPx)
        {
            if (!_isExpanded)
            {
                ExpandNearOrb(orbVisualRectPx);
            }

            EnterAddMode();
        }

        private void EnterAddMode()
        {
            _isSettingsOpen = false;
            _isRunningAppsOpen = false;
            _isBluetoothOpen = false;
            _isRecorderOpen = false;
            _isFeaturesOpen = false;
            _isAddModeOpen = true;
            UpdateSettingsModeUi();
            RepositionNearLastOrbIfExpanded();

            Dispatcher.BeginInvoke(new Action(delegate
            {
                AddSearchBox.Focus();
            }), System.Windows.Threading.DispatcherPriority.Input);

            EnsureInstalledAppsLoaded();
        }

        private void EnterBluetoothMode()
        {
            _isSettingsOpen = false;
            _isAddModeOpen = false;
            _isRunningAppsOpen = false;
            _isRecorderOpen = false;
            _isFeaturesOpen = false;
            _isBluetoothOpen = true;
            UpdateSettingsModeUi();
            RepositionNearLastOrbIfExpanded();
            RefreshBluetoothSnapshotAsync();
        }

        private void EnterRecorderMode()
        {
            _isSettingsOpen = false;
            _isAddModeOpen = false;
            _isRunningAppsOpen = false;
            _isBluetoothOpen = false;
            _isFeaturesOpen = false;
            _isRecorderOpen = true;
            UpdateSettingsModeUi();
            RepositionNearLastOrbIfExpanded();
            RefreshRecorderStateUi();
            RefreshRecorderTargetsAsync();
            StartRecorderMeterTimer();
        }

        public void ToggleRunningAppsView(PixelRect orbVisualRectPx)
        {
            if (!_isExpanded)
            {
                ExpandNearOrb(orbVisualRectPx);
            }

            if (_isRunningAppsOpen)
            {
                _isRunningAppsOpen = false;
                UpdateSettingsModeUi();
                RepositionNearLastOrbIfExpanded();
            }
            else
            {
                _isAddModeOpen = false;
                _isSettingsOpen = false;
                _isBluetoothOpen = false;
                _isRecorderOpen = false;
                _isFeaturesOpen = false;
                _isRunningAppsOpen = true;
                RunningSearchBox.Text = string.Empty;
                UpdateSettingsModeUi();
                RepositionNearLastOrbIfExpanded();
                EnsureRunningAppsLoaded();
            }
        }

        public void ToggleFeaturesView(PixelRect orbVisualRectPx)
        {
            if (!_isExpanded)
            {
                ExpandNearOrb(orbVisualRectPx);
            }

            if (_isFeaturesOpen)
            {
                _isFeaturesOpen = false;
                UpdateSettingsModeUi();
                RepositionNearLastOrbIfExpanded();
            }
            else
            {
                _isAddModeOpen = false;
                _isSettingsOpen = false;
                _isBluetoothOpen = false;
                _isRecorderOpen = false;
                _isRunningAppsOpen = false;
                _isFeaturesOpen = true;
                RefreshFeaturesStateUi();
                UpdateSettingsModeUi();
                RepositionNearLastOrbIfExpanded();
            }
        }

        private void OpenFileBrowserPicker()
        {
            _isModalOrDragActive = true;
            try
            {
                OpenFileDialog dlg = new OpenFileDialog
                {
                    Title = "Select Application, Shortcut, or Web Link",
                    Filter = "Apps & Shortcuts (*.exe;*.lnk;*.url)|*.exe;*.lnk;*.url|Executables (*.exe)|*.exe|Shortcuts (*.lnk)|*.lnk|Web Shortcuts (*.url)|*.url|All files (*.*)|*.*",
                    Multiselect = true,
                    CheckFileExists = true,
                    DereferenceLinks = false
                };

                bool? ok = dlg.ShowDialog(this);
                if (ok == true && dlg.FileNames != null && dlg.FileNames.Length > 0)
                {
                    AddFiles(dlg.FileNames);
                }
            }
            finally
            {
                _isModalOrDragActive = false;
                if (_isExpanded && IsVisible)
                {
                    Activate();
                }
            }
        }

        private void EnsureInstalledAppsLoaded()
        {
            if (_allInstalledAppsCache != null)
            {
                SyncInstalledAddedFlags();
                FilterInstalledAppsList();
                return;
            }

            if (_isLoadingInstalledApps) return;
            _isLoadingInstalledApps = true;
            AddStatusText.Text = "Scanning installed Windows apps...";
            AddStatusText.Visibility = Visibility.Visible;
            InstalledAppsScroll.Visibility = Visibility.Collapsed;

            Thread staThread = new Thread(delegate()
            {
                List<InstalledShellApp> raw = ShellLinkResolver.EnumerateInstalledApps();
                List<InstalledAppPickItem> items = new List<InstalledAppPickItem>(raw.Count + 3);
                items.Add(new InstalledAppPickItem
                {
                    Name = "Bluetooth",
                    AppId = AppLauncherService.InternalBluetoothUri,
                    ShellPath = AppLauncherService.InternalBluetoothUri,
                    Icon = SystemAppIconService.GetPresetIcon("bluetooth") ?? IconAssetService.GetFallbackAppIcon()
                });
                items.Add(new InstalledAppPickItem
                {
                    Name = "Screen Recorder",
                    AppId = AppLauncherService.InternalRecorderUri,
                    ShellPath = AppLauncherService.InternalRecorderUri,
                    Icon = SystemAppIconService.GetPresetIcon("screenrecord") ?? IconAssetService.GetFallbackAppIcon()
                });
                items.Add(new InstalledAppPickItem
                {
                    Name = "Game Bar (Win+G)",
                    AppId = AppLauncherService.InternalGameBarUri,
                    ShellPath = AppLauncherService.InternalGameBarUri,
                    Icon = SystemAppIconService.GetPresetIcon("gamebar") ?? IconAssetService.GetFallbackAppIcon()
                });
                items.Add(new InstalledAppPickItem
                {
                    Name = "Recycle Bin",
                    AppId = AppLauncherService.InternalRecycleBinUri,
                    ShellPath = AppLauncherService.InternalRecycleBinUri,
                    Icon = SystemAppIconService.GetPresetIcon("recyclebin") ?? IconAssetService.GetFallbackAppIcon()
                });
                for (int i = 0; i < raw.Count; i++)
                {
                    items.Add(new InstalledAppPickItem
                    {
                        Name = raw[i].Name,
                        AppId = raw[i].AppId,
                        ShellPath = raw[i].ShellPath,
                        Icon = IconAssetService.GetFallbackAppIcon()
                    });
                }

                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _allInstalledAppsCache = items;
                    _isLoadingInstalledApps = false;
                    AddStatusText.Visibility = Visibility.Collapsed;
                    InstalledAppsScroll.Visibility = Visibility.Visible;
                    SyncInstalledAddedFlags();
                    FilterInstalledAppsList();
                    RepositionNearLastOrbIfExpanded();
                    LoadIconsForItemsAsync(items);
                }));
            });
            staThread.IsBackground = true;
            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
        }

        private void LoadIconsForItemsAsync(List<InstalledAppPickItem> items)
        {
            if (items == null || items.Count == 0) return;

            Thread iconThread = new Thread(delegate()
            {
                for (int i = 0; i < items.Count; i++)
                {
                    InstalledAppPickItem item = items[i];
                    BitmapSource modern = SystemAppIconService.TryCreateModernIcon(item.ShellPath, item.Name);
                    BitmapSource bmp = modern ?? ShellLinkResolver.ExtractIcon(item.ShellPath, string.Empty, 48);
                    if (bmp != null)
                    {
                        InstalledAppPickItem captured = item;
                        BitmapSource capturedBmp = bmp;
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            captured.Icon = capturedBmp;
                        }), System.Windows.Threading.DispatcherPriority.Background);
                    }
                }
            });
            iconThread.IsBackground = true;
            iconThread.SetApartmentState(ApartmentState.STA);
            iconThread.Start();
        }

        private void SyncInstalledAddedFlags()
        {
            if (_allInstalledAppsCache == null) return;

            HashSet<string> existingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _config.Apps.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(_config.Apps[i].SourcePath))
                {
                    existingPaths.Add(_config.Apps[i].SourcePath);
                }
            }

            for (int i = 0; i < _allInstalledAppsCache.Count; i++)
            {
                _allInstalledAppsCache[i].IsAdded = existingPaths.Contains(_allInstalledAppsCache[i].ShellPath);
            }
        }

        private void FilterInstalledAppsList()
        {
            if (_allInstalledAppsCache == null) return;

            string query = AddSearchBox.Text != null ? AddSearchBox.Text.Trim() : string.Empty;
            SearchPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;

            _filteredInstalledApps.Clear();
            for (int i = 0; i < _allInstalledAppsCache.Count; i++)
            {
                InstalledAppPickItem item = _allInstalledAppsCache[i];
                if (string.IsNullOrEmpty(query) ||
                    item.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _filteredInstalledApps.Add(item);
                }
            }
        }

        private void AddShellOrUrlApp(string displayName, string sourcePath, BitmapSource customIcon)
        {
            string defaultCategory = string.Equals(_config.ActiveCategory, "All", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : _config.ActiveCategory;

            AppEntry existing = _config.Apps.FirstOrDefault(delegate(AppEntry a)
            {
                return string.Equals(a.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase);
            });

            if (existing != null)
            {
                return;
            }

            BitmapSource icon = customIcon;
            string iconSource = string.Empty;
            BitmapSource modern = SystemAppIconService.TryCreateModernIcon(sourcePath, displayName);
            if (modern != null)
            {
                icon = modern;
                iconSource = "modern-system";
            }
            else if (icon == null)
            {
                if (ShellLinkResolver.IsWebUrl(sourcePath))
                {
                    icon = IconAssetService.GetWebLinkIcon();
                }
                else
                {
                    icon = ShellLinkResolver.ExtractIcon(sourcePath, string.Empty, 96);
                }
            }

            AppEntry entry = new AppEntry
            {
                Name = displayName,
                SourcePath = sourcePath,
                TargetPath = sourcePath,
                Arguments = string.Empty,
                WorkingDirectory = string.Empty,
                Category = defaultCategory,
                IconSource = iconSource,
                Order = _config.Apps.Count
            };

            if (icon != null)
            {
                entry.IconFileName = _store.SaveIcon(entry.Id, icon);
                entry.IconImage = icon;
            }
            else
            {
                entry.IconImage = IconAssetService.GetFallbackAppIcon();
            }

            AppLauncherService.ValidateAvailability(entry);
            _config.Apps.Add(entry);
            SaveConfigAndRefresh();
            SyncInstalledAddedFlags();
        }

        private void AddFiles(IEnumerable<string> paths)
        {
            if (paths == null) return;

            bool addedAny = false;
            string defaultCategory = string.Equals(_config.ActiveCategory, "All", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : _config.ActiveCategory;

            foreach (string rawPath in paths)
            {
                if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath)) continue;
                string ext = Path.GetExtension(rawPath);
                if (!string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(ext, ".url", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    ResolvedShortcutInfo info = ShellLinkResolver.Resolve(rawPath);
                    AppEntry entry = new AppEntry
                    {
                        Name = info.DisplayName,
                        SourcePath = info.SourcePath,
                        TargetPath = info.TargetPath,
                        Arguments = info.Arguments,
                        WorkingDirectory = info.WorkingDirectory,
                        Category = defaultCategory,
                        Order = _config.Apps.Count
                    };

                    BitmapSource modern = SystemAppIconService.TryCreateModernIcon(info.SourcePath, info.DisplayName);
                    if (modern != null)
                    {
                        entry.IconFileName = _store.SaveIcon(entry.Id, modern);
                        entry.IconImage = modern;
                        entry.IconSource = "modern-system";
                    }
                    else if (info.Icon != null)
                    {
                        entry.IconFileName = _store.SaveIcon(entry.Id, info.Icon);
                        entry.IconImage = info.Icon;
                    }
                    else if (ShellLinkResolver.IsWebUrl(entry.TargetPath))
                    {
                        entry.IconImage = IconAssetService.GetWebLinkIcon();
                    }
                    else
                    {
                        entry.IconImage = IconAssetService.GetFallbackAppIcon();
                    }

                    AppLauncherService.ValidateAvailability(entry);
                    _config.Apps.Add(entry);
                    addedAny = true;
                }
                catch
                {
                    // Skip unreadable file without disrupting batch add.
                }
            }

            if (addedAny)
            {
                _isSettingsOpen = false;
                _isAddModeOpen = false;
                UpdateSettingsModeUi();
                SaveConfigAndRefresh();
                SyncInstalledAddedFlags();
            }
        }

        private void RefreshAllEntriesState()
        {
            bool upgradedAny = false;

            if (!_config.HasSeededBluetoothTool)
            {
                bool alreadyHasBt = _config.Apps.Any(delegate(AppEntry a)
                {
                    return string.Equals(a.SourcePath, AppLauncherService.InternalBluetoothUri, StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(a.TargetPath, AppLauncherService.InternalBluetoothUri, StringComparison.OrdinalIgnoreCase);
                });
                if (!alreadyHasBt)
                {
                    BitmapSource btIcon = SystemAppIconService.GetPresetIcon("bluetooth");
                    AppEntry btEntry = new AppEntry
                    {
                        Name = "Bluetooth",
                        SourcePath = AppLauncherService.InternalBluetoothUri,
                        TargetPath = AppLauncherService.InternalBluetoothUri,
                        Arguments = string.Empty,
                        WorkingDirectory = string.Empty,
                        Category = string.Empty,
                        Order = _config.Apps.Count,
                        IconImage = btIcon,
                        IconSource = "modern-system"
                    };
                    if (btIcon != null)
                    {
                        btEntry.IconFileName = _store.SaveIcon(btEntry.Id, btIcon);
                    }
                    _config.Apps.Add(btEntry);
                }
                _config.HasSeededBluetoothTool = true;
                upgradedAny = true;
            }

            if (!_config.HasSeededCaptureTools)
            {
                bool hasRecorder = _config.Apps.Any(delegate(AppEntry a)
                {
                    return AppLauncherService.IsUriMatch(a.SourcePath, AppLauncherService.InternalRecorderUri) ||
                           AppLauncherService.IsUriMatch(a.TargetPath, AppLauncherService.InternalRecorderUri);
                });
                if (!hasRecorder)
                {
                    BitmapSource recIcon = SystemAppIconService.GetPresetIcon("screenrecord");
                    AppEntry recEntry = new AppEntry
                    {
                        Name = "Screen Recorder",
                        SourcePath = AppLauncherService.InternalRecorderUri,
                        TargetPath = AppLauncherService.InternalRecorderUri,
                        Arguments = string.Empty,
                        WorkingDirectory = string.Empty,
                        Category = string.Empty,
                        Order = _config.Apps.Count,
                        IconImage = recIcon,
                        IconSource = "modern-system"
                    };
                    if (recIcon != null) recEntry.IconFileName = _store.SaveIcon(recEntry.Id, recIcon);
                    _config.Apps.Add(recEntry);
                }

                bool hasGameBar = _config.Apps.Any(delegate(AppEntry a)
                {
                    return AppLauncherService.IsUriMatch(a.SourcePath, AppLauncherService.InternalGameBarUri) ||
                           AppLauncherService.IsUriMatch(a.TargetPath, AppLauncherService.InternalGameBarUri);
                });
                if (!hasGameBar)
                {
                    BitmapSource gbIcon = SystemAppIconService.GetPresetIcon("gamebar");
                    AppEntry gbEntry = new AppEntry
                    {
                        Name = "Game Bar (Win+G)",
                        SourcePath = AppLauncherService.InternalGameBarUri,
                        TargetPath = AppLauncherService.InternalGameBarUri,
                        Arguments = string.Empty,
                        WorkingDirectory = string.Empty,
                        Category = string.Empty,
                        Order = _config.Apps.Count,
                        IconImage = gbIcon,
                        IconSource = "modern-system"
                    };
                    if (gbIcon != null) gbEntry.IconFileName = _store.SaveIcon(gbEntry.Id, gbIcon);
                    _config.Apps.Add(gbEntry);
                }

                _config.HasSeededCaptureTools = true;
                upgradedAny = true;
            }

            if (!_config.HasSeededRecycleBinTool)
            {
                bool hasRecycle = _config.Apps.Any(delegate(AppEntry a)
                {
                    return AppLauncherService.IsUriMatch(a.SourcePath, AppLauncherService.InternalRecycleBinUri) ||
                           AppLauncherService.IsUriMatch(a.TargetPath, AppLauncherService.InternalRecycleBinUri);
                });
                if (!hasRecycle)
                {
                    BitmapSource rbIcon = SystemAppIconService.GetPresetIcon("recyclebin");
                    AppEntry rbEntry = new AppEntry
                    {
                        Name = "Recycle Bin",
                        SourcePath = AppLauncherService.InternalRecycleBinUri,
                        TargetPath = AppLauncherService.InternalRecycleBinUri,
                        Arguments = string.Empty,
                        WorkingDirectory = string.Empty,
                        Category = string.Empty,
                        Order = _config.Apps.Count,
                        IconImage = rbIcon,
                        IconSource = "modern-system"
                    };
                    if (rbIcon != null) rbEntry.IconFileName = _store.SaveIcon(rbEntry.Id, rbIcon);
                    _config.Apps.Add(rbEntry);
                }

                _config.HasSeededRecycleBinTool = true;
                upgradedAny = true;
            }

            for (int i = 0; i < _config.Apps.Count; i++)
            {
                AppEntry entry = _config.Apps[i];

                // Auto-upgrade monochrome UWP/System tiles (Settings, Calculator, Calendar, Camera, etc.)
                // to catchy modern icons unless user explicitly chose a custom or native icon.
                bool allowAutoModern = string.IsNullOrEmpty(entry.IconSource) ||
                                       string.Equals(entry.IconSource, "auto", StringComparison.OrdinalIgnoreCase);

                if (allowAutoModern)
                {
                    BitmapSource modern = SystemAppIconService.TryCreateModernIcon(entry.SourcePath, entry.Name);
                    if (modern != null)
                    {
                        entry.IconFileName = _store.SaveIcon(entry.Id, modern);
                        entry.IconImage = modern;
                        entry.IconSource = "modern-system";
                        upgradedAny = true;
                    }
                }

                if (entry.IconImage == null)
                {
                    BitmapSource cached = _store.LoadIcon(entry.IconFileName);
                    if (cached == null)
                    {
                        if (ShellLinkResolver.IsWebUrl(entry.TargetPath) || ShellLinkResolver.IsWebUrl(entry.SourcePath))
                        {
                            cached = IconAssetService.GetWebLinkIcon();
                        }
                        else
                        {
                            string lookupPath = ShellLinkResolver.IsShellAppPath(entry.SourcePath)
                                ? entry.SourcePath
                                : (!string.IsNullOrWhiteSpace(entry.SourcePath) && File.Exists(entry.SourcePath)
                                    ? entry.SourcePath
                                    : entry.TargetPath);
                            cached = ShellLinkResolver.ExtractIcon(lookupPath, entry.TargetPath, 96);
                            if (cached != null)
                            {
                                entry.IconFileName = _store.SaveIcon(entry.Id, cached);
                            }
                        }
                    }
                    entry.IconImage = cached ?? IconAssetService.GetFallbackAppIcon();
                }

                AppLauncherService.ValidateAvailability(entry);
            }

            if (upgradedAny)
            {
                _store.Save(_config);
            }
        }

        private void ApplyCategoryFilter()
        {
            _visibleApps.Clear();

            string active = _config.ActiveCategory ?? "All";
            bool showAll = string.Equals(active, "All", StringComparison.OrdinalIgnoreCase);

            List<AppEntry> ordered = _config.Apps.OrderBy(delegate(AppEntry a) { return a.Order; }).ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                AppEntry item = ordered[i];
                if (showAll || string.Equals(item.Category ?? string.Empty, active, StringComparison.OrdinalIgnoreCase))
                {
                    _visibleApps.Add(item);
                }
            }

            UpdateEmptyStateUi();
        }

        private void RebuildCategoryBar()
        {
            CategoryBar.Children.Clear();

            if (_isAddModeOpen || _isSettingsOpen || _config.Categories == null || _config.Categories.Count == 0)
            {
                CategoryBar.Visibility = Visibility.Collapsed;
                if (_config.Categories == null || _config.Categories.Count == 0)
                {
                    _config.ActiveCategory = "All";
                }
                return;
            }

            CategoryBar.Visibility = Visibility.Visible;
            Style pillStyle = (Style)FindResource("CategoryPillStyle");

            ToggleButton allBtn = new ToggleButton
            {
                Content = "All",
                Style = pillStyle,
                IsChecked = string.Equals(_config.ActiveCategory, "All", StringComparison.OrdinalIgnoreCase)
            };
            allBtn.Click += delegate
            {
                _config.ActiveCategory = "All";
                _store.Save(_config);
                RebuildCategoryBar();
                ApplyCategoryFilter();
                PlayTilesEntranceAnimation();
                RepositionNearLastOrbIfExpanded();
            };
            CategoryBar.Children.Add(allBtn);

            for (int i = 0; i < _config.Categories.Count; i++)
            {
                string cat = _config.Categories[i];
                ToggleButton catBtn = new ToggleButton
                {
                    Content = cat,
                    Style = pillStyle,
                    IsChecked = string.Equals(_config.ActiveCategory, cat, StringComparison.OrdinalIgnoreCase)
                };

                string capturedCat = cat;
                catBtn.Click += delegate
                {
                    _config.ActiveCategory = capturedCat;
                    _store.Save(_config);
                    RebuildCategoryBar();
                    ApplyCategoryFilter();
                    PlayTilesEntranceAnimation();
                    RepositionNearLastOrbIfExpanded();
                };

                ContextMenu catMenu = new ContextMenu();
                catMenu.Opened += delegate { _isTileContextMenuOpen = true; };
                catMenu.Closed += delegate { _isTileContextMenuOpen = false; };
                MenuItem renameItem = new MenuItem { Header = "Rename Category..." };
                renameItem.Click += delegate { RenameCategory(capturedCat); };
                MenuItem deleteItem = new MenuItem { Header = "Delete Category" };
                deleteItem.Click += delegate { DeleteCategory(capturedCat); };
                catMenu.Items.Add(renameItem);
                catMenu.Items.Add(deleteItem);
                catBtn.ContextMenu = catMenu;

                CategoryBar.Children.Add(catBtn);
            }

            Button addCatBtn = new Button
            {
                Content = "+",
                ToolTip = "New Category",
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                Background = new SolidColorBrush(Color.FromArgb(16, 255, 255, 255)),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 0, 4),
                Cursor = Cursors.Hand
            };
            ControlTemplate roundTmpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
            bd.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));
            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            roundTmpl.VisualTree = bd;
            addCatBtn.Template = roundTmpl;
            addCatBtn.Click += NewCategory_Click;
            CategoryBar.Children.Add(addCatBtn);
        }

        private void SaveConfigAndRefresh()
        {
            for (int i = 0; i < _config.Apps.Count; i++)
            {
                _config.Apps[i].Order = i;
            }
            _store.Save(_config);
            RebuildCategoryBar();
            ApplyCategoryFilter();
            RepositionNearLastOrbIfExpanded();
        }

        private void UpdateEmptyStateUi()
        {
            if (_isSettingsOpen || _isAddModeOpen || _isRunningAppsOpen || _isBluetoothOpen || _isRecorderOpen || _isFeaturesOpen)
            {
                AppsScrollViewer.Visibility = Visibility.Collapsed;
                EmptyStateBox.Visibility = Visibility.Collapsed;
                return;
            }

            bool hasItems = _visibleApps.Count > 0;
            AppsScrollViewer.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
            EmptyStateBox.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        }

        private void AnimateSubViewEntrance(UIElement view, TranslateTransform translate)
        {
            if (view == null) return;
            QuarticEase easeOut = new QuarticEase { EasingMode = EasingMode.EaseOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(240);
            view.Opacity = 0.0;
            view.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = easeOut });
            if (translate != null)
            {
                translate.Y = 8.0;
                translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8.0, 0.0, dur) { EasingFunction = easeOut });
            }
        }

        private void UpdateSettingsModeUi()
        {
            UpdateSettingsModeUiCore(false);
        }

        private void UpdateSettingsModeUiCore(bool skipAppsEntranceAnimation)
        {
            if (!_isRecorderOpen)
            {
                StopRecorderMeterTimer();
            }

            if (_isFeaturesOpen)
            {
                HeaderTitle.Text = "Features & Services";
                FeaturesPanel.Visibility = Visibility.Visible;
                RecorderPanel.Visibility = Visibility.Collapsed;
                BluetoothPanel.Visibility = Visibility.Collapsed;
                RunningAppsPanel.Visibility = Visibility.Collapsed;
                AddAppPanel.Visibility = Visibility.Collapsed;
                SettingsPanel.Visibility = Visibility.Collapsed;
                AppsScrollViewer.Visibility = Visibility.Collapsed;
                EmptyStateBox.Visibility = Visibility.Collapsed;
                CategoryBar.Visibility = Visibility.Collapsed;
                RefreshFeaturesStateUi();
                AnimateSubViewEntrance(FeaturesPanel, FeaturesPanelTranslate);
                AnimateFooterHint(false, "Image Board & Touchpad Screen Zoom services");
            }
            else if (_isRecorderOpen)
            {
                HeaderTitle.Text = "Screen Recorder";
                FeaturesPanel.Visibility = Visibility.Collapsed;
                RecorderPanel.Visibility = Visibility.Visible;
                BluetoothPanel.Visibility = Visibility.Collapsed;
                RunningAppsPanel.Visibility = Visibility.Collapsed;
                AddAppPanel.Visibility = Visibility.Collapsed;
                SettingsPanel.Visibility = Visibility.Collapsed;
                AppsScrollViewer.Visibility = Visibility.Collapsed;
                EmptyStateBox.Visibility = Visibility.Collapsed;
                CategoryBar.Visibility = Visibility.Collapsed;
                AnimateSubViewEntrance(RecorderPanel, RecorderPanelTranslate);
                AnimateFooterHint(false, "Locked onto 1 app • Mic Mute works live anytime");
            }
            else if (_isBluetoothOpen)
            {
                HeaderTitle.Text = "Bluetooth";
                FeaturesPanel.Visibility = Visibility.Collapsed;
                RecorderPanel.Visibility = Visibility.Collapsed;
                BluetoothPanel.Visibility = Visibility.Visible;
                RunningAppsPanel.Visibility = Visibility.Collapsed;
                AddAppPanel.Visibility = Visibility.Collapsed;
                SettingsPanel.Visibility = Visibility.Collapsed;
                AppsScrollViewer.Visibility = Visibility.Collapsed;
                EmptyStateBox.Visibility = Visibility.Collapsed;
                CategoryBar.Visibility = Visibility.Collapsed;
                AnimateSubViewEntrance(BluetoothPanel, BluetoothPanelTranslate);
                AnimateFooterHint(false, "Toggle Bluetooth on/off or connect paired devices");
            }
            else if (_isRunningAppsOpen)
            {
                HeaderTitle.Text = "Running Apps";
                FeaturesPanel.Visibility = Visibility.Collapsed;
                RecorderPanel.Visibility = Visibility.Collapsed;
                BluetoothPanel.Visibility = Visibility.Collapsed;
                RunningAppsPanel.Visibility = Visibility.Visible;
                AddAppPanel.Visibility = Visibility.Collapsed;
                SettingsPanel.Visibility = Visibility.Collapsed;
                AppsScrollViewer.Visibility = Visibility.Collapsed;
                EmptyStateBox.Visibility = Visibility.Collapsed;
                CategoryBar.Visibility = Visibility.Collapsed;
                AnimateSubViewEntrance(RunningAppsPanel, RunningAppsTranslate);
                AnimateFooterHint(false, "Click window to focus • Click ✕ to close app");
            }
            else if (_isAddModeOpen)
            {
                HeaderTitle.Text = "Add Applications";
                FeaturesPanel.Visibility = Visibility.Collapsed;
                RecorderPanel.Visibility = Visibility.Collapsed;
                BluetoothPanel.Visibility = Visibility.Collapsed;
                RunningAppsPanel.Visibility = Visibility.Collapsed;
                AddAppPanel.Visibility = Visibility.Visible;
                SettingsPanel.Visibility = Visibility.Collapsed;
                AppsScrollViewer.Visibility = Visibility.Collapsed;
                EmptyStateBox.Visibility = Visibility.Collapsed;
                CategoryBar.Visibility = Visibility.Collapsed;
                AnimateSubViewEntrance(AddAppPanel, AddPanelTranslate);
                AnimateFooterHint(false, "Click + Add to pin apps, or browse files / URLs");
            }
            else if (_isSettingsOpen)
            {
                HeaderTitle.Text = "Settings";
                FeaturesPanel.Visibility = Visibility.Collapsed;
                RecorderPanel.Visibility = Visibility.Collapsed;
                BluetoothPanel.Visibility = Visibility.Collapsed;
                RunningAppsPanel.Visibility = Visibility.Collapsed;
                AddAppPanel.Visibility = Visibility.Collapsed;
                SettingsPanel.Visibility = Visibility.Visible;
                AppsScrollViewer.Visibility = Visibility.Collapsed;
                EmptyStateBox.Visibility = Visibility.Collapsed;
                CategoryBar.Visibility = Visibility.Collapsed;

                AutostartCheck.IsChecked = StartupService.IsEnabled();
                ShowLabelsCheck.IsChecked = _config.ShowAppLabels;
                CollapseLaunchCheck.IsChecked = _config.CollapseOnLaunch;
                AnimateSubViewEntrance(SettingsPanel, SettingsPanelTranslate);
                AnimateFooterHint(false, "OrbitLauncher • Background desktop launcher");
            }
            else
            {
                HeaderTitle.Text = "Applications";
                FeaturesPanel.Visibility = Visibility.Collapsed;
                RecorderPanel.Visibility = Visibility.Collapsed;
                BluetoothPanel.Visibility = Visibility.Collapsed;
                RunningAppsPanel.Visibility = Visibility.Collapsed;
                AddAppPanel.Visibility = Visibility.Collapsed;
                SettingsPanel.Visibility = Visibility.Collapsed;
                if (!_categoryBarBuilt)
                {
                    RebuildCategoryBar();
                    _categoryBarBuilt = true;
                }
                UpdateEmptyStateUi();
                if (!skipAppsEntranceAnimation && AppsScrollViewer.Visibility == Visibility.Visible)
                {
                    AnimateSubViewEntrance(AppsScrollViewer, AppsViewTranslate);
                    PlayTilesEntranceAnimation();
                }
                else
                {
                    AppsViewTranslate.Y = 0.0;
                    AppsScrollViewer.Opacity = 1.0;
                }
                AnimateFooterHint(false, "Click icon to launch • Drag to reorder");
            }

            Action<bool> runningHandler = RunningAppsStateChanged;
            if (runningHandler != null)
            {
                runningHandler(_isRunningAppsOpen);
            }

            Action<bool> featuresHandler = FeaturesStateChanged;
            if (featuresHandler != null)
            {
                featuresHandler(_isFeaturesOpen);
            }
        }

        private void ShowMissingAlert(AppEntry entry, string message)
        {
            _alertMissingEntry = entry;
            AlertText.Text = message;
            AlertActionsPanel.Visibility = entry != null ? Visibility.Visible : Visibility.Collapsed;
            AlertBanner.Visibility = Visibility.Visible;
            RepositionNearLastOrbIfExpanded();
        }

        private void HideAlert()
        {
            _alertMissingEntry = null;
            AlertBanner.Visibility = Visibility.Collapsed;
            RepositionNearLastOrbIfExpanded();
        }

        private string ShowPrompt(string title, string initialValue)
        {
            _isModalOrDragActive = true;
            try
            {
                PromptDialog dlg = new PromptDialog(title, initialValue)
                {
                    Owner = this
                };
                if (dlg.ShowDialog() == true)
                {
                    return dlg.ResultText;
                }
                return null;
            }
            finally
            {
                _isModalOrDragActive = false;
                if (_isExpanded && IsVisible)
                {
                    Activate();
                }
            }
        }

        private void CreateNewCategoryAndAssign(AppEntry optionalTargetApp)
        {
            string name = ShowPrompt("New Category", string.Empty);
            if (string.IsNullOrWhiteSpace(name)) return;
            if (string.Equals(name, "All", StringComparison.OrdinalIgnoreCase)) return;

            bool exists = _config.Categories.Any(delegate(string c)
            {
                return string.Equals(c, name, StringComparison.OrdinalIgnoreCase);
            });

            if (!exists)
            {
                _config.Categories.Add(name);
            }

            if (optionalTargetApp != null)
            {
                optionalTargetApp.Category = name;
            }
            else
            {
                _config.ActiveCategory = name;
            }

            _isSettingsOpen = false;
            UpdateSettingsModeUi();
            SaveConfigAndRefresh();
        }

        private void RenameCategory(string oldName)
        {
            string newName = ShowPrompt("Rename Category", oldName);
            if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, "All", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            int idx = _config.Categories.IndexOf(oldName);
            if (idx >= 0)
            {
                _config.Categories[idx] = newName;
            }

            for (int i = 0; i < _config.Apps.Count; i++)
            {
                if (string.Equals(_config.Apps[i].Category, oldName, StringComparison.OrdinalIgnoreCase))
                {
                    _config.Apps[i].Category = newName;
                }
            }

            if (string.Equals(_config.ActiveCategory, oldName, StringComparison.OrdinalIgnoreCase))
            {
                _config.ActiveCategory = newName;
            }

            SaveConfigAndRefresh();
        }

        private void DeleteCategory(string categoryName)
        {
            _config.Categories.Remove(categoryName);
            for (int i = 0; i < _config.Apps.Count; i++)
            {
                if (string.Equals(_config.Apps[i].Category, categoryName, StringComparison.OrdinalIgnoreCase))
                {
                    _config.Apps[i].Category = string.Empty;
                }
            }

            if (string.Equals(_config.ActiveCategory, categoryName, StringComparison.OrdinalIgnoreCase))
            {
                _config.ActiveCategory = "All";
            }

            SaveConfigAndRefresh();
        }

        private void LocateEntryTarget(AppEntry entry)
        {
            if (entry == null) return;

            _isModalOrDragActive = true;
            try
            {
                OpenFileDialog dlg = new OpenFileDialog
                {
                    Title = string.Format("Locate Target for {0}", entry.Name),
                    Filter = "Applications & Shortcuts (*.exe;*.lnk)|*.exe;*.lnk|All files (*.*)|*.*",
                    Multiselect = false,
                    CheckFileExists = true,
                    DereferenceLinks = false
                };

                if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FileName))
                {
                    ResolvedShortcutInfo info = ShellLinkResolver.Resolve(dlg.FileName);
                    entry.SourcePath = info.SourcePath;
                    entry.TargetPath = info.TargetPath;
                    entry.Arguments = info.Arguments;
                    entry.WorkingDirectory = info.WorkingDirectory;
                    if (info.Icon != null)
                    {
                        entry.IconFileName = _store.SaveIcon(entry.Id, info.Icon);
                        entry.IconImage = info.Icon;
                    }
                    AppLauncherService.ValidateAvailability(entry);
                    HideAlert();
                    SaveConfigAndRefresh();
                }
            }
            finally
            {
                _isModalOrDragActive = false;
                if (_isExpanded && IsVisible) Activate();
            }
        }

        private void RemoveEntry(AppEntry entry)
        {
            if (entry == null) return;
            _config.Apps.Remove(entry);
            _store.DeleteIcon(entry.IconFileName);
            if (_alertMissingEntry == entry)
            {
                HideAlert();
            }
            SaveConfigAndRefresh();
        }

        private void LaunchAppEntry(AppEntry entry, bool runAsAdmin, Border tileBorder)
        {
            if (entry == null) return;

            if (AppLauncherService.IsInternalToolUri(entry.TargetPath) || AppLauncherService.IsInternalToolUri(entry.SourcePath))
            {
                HideAlert();
                if (tileBorder != null)
                {
                    PlayTileLaunchPulse(tileBorder);
                }

                if (AppLauncherService.IsUriMatch(entry.SourcePath, AppLauncherService.InternalRecorderUri) ||
                    AppLauncherService.IsUriMatch(entry.TargetPath, AppLauncherService.InternalRecorderUri))
                {
                    EnterRecorderMode();
                    return;
                }

                if (AppLauncherService.IsUriMatch(entry.SourcePath, AppLauncherService.InternalGameBarUri) ||
                    AppLauncherService.IsUriMatch(entry.TargetPath, AppLauncherService.InternalGameBarUri))
                {
                    if (_config.CollapseOnLaunch)
                    {
                        Collapse(true);
                    }
                    LaunchOutcome gbOutcome = AppLauncherService.Launch(entry, false);
                    if (!gbOutcome.Success && !gbOutcome.Cancelled)
                    {
                        ShowMissingAlert(null, gbOutcome.Message);
                    }
                    return;
                }

                if (AppLauncherService.IsUriMatch(entry.SourcePath, AppLauncherService.InternalRecycleBinUri) ||
                    AppLauncherService.IsUriMatch(entry.TargetPath, AppLauncherService.InternalRecycleBinUri))
                {
                    LaunchOutcome rbOutcome = AppLauncherService.Launch(entry, false);
                    if (rbOutcome.Success)
                    {
                        if (_config.CollapseOnLaunch)
                        {
                            CollapseWithDelay(false, tileBorder != null ? 95 : 0);
                        }
                    }
                    else if (!rbOutcome.Cancelled)
                    {
                        ShowMissingAlert(null, rbOutcome.Message);
                    }
                    return;
                }

                EnterBluetoothMode();
                return;
            }

            LaunchOutcome outcome = AppLauncherService.Launch(entry, runAsAdmin);
            if (outcome.Success)
            {
                HideAlert();
                if (tileBorder != null)
                {
                    PlayTileLaunchPulse(tileBorder);
                }
                if (_config.CollapseOnLaunch)
                {
                    CollapseWithDelay(false, tileBorder != null ? 95 : 0);
                }
            }
            else if (!outcome.Cancelled)
            {
                ShowMissingAlert(outcome.IsMissingTarget ? entry : null, outcome.Message);
            }
        }

        private void NotifyExpandedChanged(bool expanded)
        {
            Action<bool> handler = ExpandedChanged;
            if (handler != null) handler(expanded);
        }

        private void InstallOutsideClickHook()
        {
            if (_mouseHookHandle != IntPtr.Zero) return;

            _mouseHookDelegate = OutsideMouseHookCallback;
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule)
            {
                IntPtr hMod = curModule != null ? NativeMethods.GetModuleHandle(curModule.ModuleName) : IntPtr.Zero;
                _mouseHookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseHookDelegate, hMod, 0);
            }
        }

        private void UninstallOutsideClickHook()
        {
            if (_mouseHookHandle != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_mouseHookHandle);
                _mouseHookHandle = IntPtr.Zero;
            }
            _mouseHookDelegate = null;
        }

        private IntPtr OutsideMouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _isExpanded && !_isModalOrDragActive && !_isTileContextMenuOpen && !_isAnimatingOut)
            {
                int msg = wParam.ToInt32();
                if (msg == NativeMethods.WM_LBUTTONDOWN || msg == NativeMethods.WM_RBUTTONDOWN || msg == NativeMethods.WM_MBUTTONDOWN)
                {
                    NativeMethods.MSLLHOOKSTRUCT hookStruct = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(
                        lParam,
                        typeof(NativeMethods.MSLLHOOKSTRUCT));

                    int px = hookStruct.pt.X;
                    int py = hookStruct.pt.Y;

                    PixelRect panelRect = WindowPositioningService.GetWindowPhysicalRect(this);
                    double scale = WindowPositioningService.GetWindowScaleFactor(this);
                    int marginPx = (int)Math.Round(CardShadowMarginDip * scale);
                    PixelRect cardVisualRect = new PixelRect(
                        panelRect.Left + marginPx,
                        panelRect.Top + marginPx,
                        panelRect.Right - marginPx,
                        panelRect.Bottom - marginPx);

                    bool insideCard = cardVisualRect.Contains(px, py);
                    bool insideOrb = (_lastOrbVisualRectPx.Width > 0 && _lastOrbVisualRectPx.Contains(px, py)) ||
                                     (IsPointInOrbInteractiveAreaPx != null && IsPointInOrbInteractiveAreaPx(px, py));

                    if (!insideCard && !insideOrb)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            if (_isExpanded && !_isModalOrDragActive && !_isTileContextMenuOpen)
                            {
                                Collapse(false);
                            }
                        }));
                    }
                }
            }

            return NativeMethods.CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
        }

        #region Window & Header Event Handlers

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (_isFeaturesOpen)
                {
                    _isFeaturesOpen = false;
                    UpdateSettingsModeUi();
                    RepositionNearLastOrbIfExpanded();
                }
                else if (_isRecorderOpen)
                {
                    _isRecorderOpen = false;
                    UpdateSettingsModeUi();
                    RepositionNearLastOrbIfExpanded();
                }
                else if (_isBluetoothOpen)
                {
                    _isBluetoothOpen = false;
                    UpdateSettingsModeUi();
                    RepositionNearLastOrbIfExpanded();
                }
                else if (_isRunningAppsOpen)
                {
                    _isRunningAppsOpen = false;
                    UpdateSettingsModeUi();
                    RepositionNearLastOrbIfExpanded();
                }
                else if (_isAddModeOpen)
                {
                    _isAddModeOpen = false;
                    UpdateSettingsModeUi();
                    RepositionNearLastOrbIfExpanded();
                }
                else if (_isSettingsOpen)
                {
                    _isSettingsOpen = false;
                    UpdateSettingsModeUi();
                    RepositionNearLastOrbIfExpanded();
                }
                else
                {
                    Collapse(false);
                }
            }
        }

        private void Window_Deactivated(object sender, EventArgs e)
        {
            if (_isModalOrDragActive || _isTileContextMenuOpen || _isAnimatingOut)
            {
                return;
            }
            Collapse(false);
        }

        private void AddAppButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isAddModeOpen)
            {
                _isAddModeOpen = false;
                UpdateSettingsModeUi();
                RepositionNearLastOrbIfExpanded();
            }
            else
            {
                EnterAddMode();
            }
        }

        private void AddSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            FilterInstalledAppsList();
        }

        private void QuickAddItem_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            InstalledAppPickItem item = btn != null ? btn.DataContext as InstalledAppPickItem : null;
            if (item == null) return;

            if (item.IsAdded)
            {
                AppEntry existing = _config.Apps.FirstOrDefault(delegate(AppEntry a)
                {
                    return string.Equals(a.SourcePath, item.ShellPath, StringComparison.OrdinalIgnoreCase);
                });
                if (existing != null)
                {
                    RemoveEntry(existing);
                    SyncInstalledAddedFlags();
                }
            }
            else
            {
                AddShellOrUrlApp(item.Name, item.ShellPath, null);
            }
        }

        private void BrowseFileButton_Click(object sender, RoutedEventArgs e)
        {
            OpenFileBrowserPicker();
        }

        private void AddUrlButton_Click(object sender, RoutedEventArgs e)
        {
            string url = ShowPrompt("Add Web URL", "https://");
            if (string.IsNullOrWhiteSpace(url)) return;

            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://" + url.Trim();
            }

            if (!ShellLinkResolver.IsWebUrl(url))
            {
                ShowMissingAlert(null, "Please enter a valid http:// or https:// URL.");
                return;
            }

            Uri uri = new Uri(url);
            string suggestedName = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                ? uri.Host.Substring(4)
                : uri.Host;
            string name = ShowPrompt("Display Name", suggestedName);
            if (string.IsNullOrWhiteSpace(name)) name = suggestedName;

            AddShellOrUrlApp(name, url, null);
        }

        private void CloseAddPanel_Click(object sender, RoutedEventArgs e)
        {
            _isAddModeOpen = false;
            UpdateSettingsModeUi();
            RepositionNearLastOrbIfExpanded();
        }

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            _isAddModeOpen = false;
            _isRunningAppsOpen = false;
            _isBluetoothOpen = false;
            _isRecorderOpen = false;
            _isFeaturesOpen = false;
            _isSettingsOpen = !_isSettingsOpen;
            UpdateSettingsModeUi();
            RepositionNearLastOrbIfExpanded();
        }

        private void RefreshBluetoothSnapshotAsync()
        {
            if (_isLoadingBluetooth) return;
            _isLoadingBluetooth = true;

            if (_bluetoothDevices.Count == 0)
            {
                BluetoothStatusMessage.Text = "Scanning paired Bluetooth devices...";
                BluetoothStatusMessage.Visibility = Visibility.Visible;
            }

            Thread worker = new Thread(delegate()
            {
                BluetoothStatusSnapshot snapshot = BluetoothService.GetStatusSnapshot();
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _isLoadingBluetooth = false;
                    ApplyBluetoothSnapshot(snapshot);
                    RepositionNearLastOrbIfExpanded();
                }));
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }

        private void ApplyBluetoothSnapshot(BluetoothStatusSnapshot snapshot)
        {
            if (snapshot == null) return;

            BluetoothRadioSwitch.IsEnabled = snapshot.HasRadio && !_isBluetoothRadioBusy;
            BluetoothRadioSwitch.IsChecked = snapshot.RadioEnabled;

            if (!snapshot.HasRadio)
            {
                BluetoothStateText.Text = "Unavailable";
                BluetoothStateText.Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 165));
                BluetoothStateBadge.Background = new SolidColorBrush(Color.FromArgb(30, 242, 116, 116));
                BluetoothStateBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(80, 242, 116, 116));
                BluetoothSubText.Text = "No Bluetooth adapter found";
            }
            else if (snapshot.RadioEnabled)
            {
                BluetoothStateText.Text = "On";
                BluetoothStateText.Foreground = new SolidColorBrush(Color.FromRgb(189, 230, 252));
                BluetoothStateBadge.Background = new SolidColorBrush(Color.FromArgb(36, 137, 207, 240));
                BluetoothStateBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(100, 137, 207, 240));
                int connCount = 0;
                for (int i = 0; i < snapshot.Devices.Count; i++)
                {
                    if (snapshot.Devices[i].IsConnected) connCount++;
                }
                BluetoothSubText.Text = connCount > 0
                    ? (connCount == 1 ? "1 device connected" : (connCount + " devices connected"))
                    : "Ready • Click Connect to pair audio";
            }
            else
            {
                BluetoothStateText.Text = "Off";
                BluetoothStateText.Foreground = (Brush)FindResource("TextSecondaryBrush");
                BluetoothStateBadge.Background = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
                BluetoothStateBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255));
                BluetoothSubText.Text = "Radio is off";
            }

            _bluetoothDevices.Clear();
            if (snapshot.Devices != null)
            {
                for (int i = 0; i < snapshot.Devices.Count; i++)
                {
                    _bluetoothDevices.Add(snapshot.Devices[i]);
                }
            }

            if (!string.IsNullOrEmpty(snapshot.ErrorMessage))
            {
                BluetoothStatusMessage.Text = snapshot.ErrorMessage;
                BluetoothStatusMessage.Visibility = Visibility.Visible;
                BluetoothDevicesScroll.Visibility = Visibility.Collapsed;
            }
            else if (_bluetoothDevices.Count == 0)
            {
                BluetoothStatusMessage.Text = "No paired devices yet. Click Pair New... to pair AirPods or earbuds in Windows.";
                BluetoothStatusMessage.Visibility = Visibility.Visible;
                BluetoothDevicesScroll.Visibility = Visibility.Collapsed;
            }
            else
            {
                BluetoothStatusMessage.Visibility = Visibility.Collapsed;
                BluetoothDevicesScroll.Visibility = Visibility.Visible;
            }
        }

        private void BluetoothRadioSwitch_Click(object sender, RoutedEventArgs e)
        {
            if (_isBluetoothRadioBusy) return;
            bool desired = BluetoothRadioSwitch.IsChecked == true;
            _isBluetoothRadioBusy = true;
            BluetoothRadioSwitch.IsEnabled = false;
            BluetoothStateText.Text = desired ? "Turning on..." : "Turning off...";
            HideAlert();

            Thread worker = new Thread(delegate()
            {
                BluetoothActionResult res = BluetoothService.SetRadioEnabled(desired);
                if (desired && res.Success)
                {
                    Thread.Sleep(450);
                }
                BluetoothStatusSnapshot snapshot = BluetoothService.GetStatusSnapshot();
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _isBluetoothRadioBusy = false;
                    ApplyBluetoothSnapshot(snapshot);
                    if (!res.Success && !string.IsNullOrEmpty(res.Message))
                    {
                        ShowMissingAlert(null, res.Message);
                    }
                }));
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }

        private void RefreshBluetoothButton_Click(object sender, RoutedEventArgs e)
        {
            HideAlert();
            RefreshBluetoothSnapshotAsync();
        }

        private void OpenBtSettingsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "ms-settings:bluetooth",
                    UseShellExecute = true
                });
            }
            catch
            {
            }
        }

        private void CloseBluetoothPanel_Click(object sender, RoutedEventArgs e)
        {
            _isBluetoothOpen = false;
            UpdateSettingsModeUi();
            RepositionNearLastOrbIfExpanded();
        }

        private void BluetoothDeviceActionButton_Click(object sender, RoutedEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            BluetoothDeviceItem device = fe != null ? fe.DataContext as BluetoothDeviceItem : null;
            if (device == null || device.IsBusy) return;

            bool connectAction = !device.IsConnected;
            device.IsBusy = true;
            HideAlert();
            AnimateFooterHint(true, (connectAction ? "Connecting to " : "Disconnecting ") + device.Name + "...");

            Thread worker = new Thread(delegate()
            {
                BluetoothActionResult outcome = connectAction
                    ? BluetoothService.ConnectDevice(device)
                    : BluetoothService.DisconnectDevice(device);

                BluetoothStatusSnapshot refreshed = BluetoothService.GetStatusSnapshot();
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    device.IsBusy = false;
                    ApplyBluetoothSnapshot(refreshed);
                    if (outcome.Success)
                    {
                        AnimateFooterHint(true, outcome.Message);
                    }
                    else if (!string.IsNullOrEmpty(outcome.Message))
                    {
                        ShowMissingAlert(null, outcome.Message);
                    }
                }));
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }

        private void BluetoothRowBorder_Loaded(object sender, RoutedEventArgs e)
        {
            Border bd = sender as Border;
            BluetoothDeviceItem item = bd != null ? bd.DataContext as BluetoothDeviceItem : null;
            if (bd == null || item == null) return;

            ScaleTransform rowScale;
            TranslateTransform rowTrans;
            EnsureMutableTransformPair(bd, out rowScale, out rowTrans);

            bd.Opacity = 0.0;
            if (rowTrans != null) rowTrans.Y = 12.0;

            int delayMs = Math.Min(item.EntranceIndex * 22, 140);
            TimeSpan delay = TimeSpan.FromMilliseconds(delayMs);
            QuarticEase easeOut = new QuarticEase { EasingMode = EasingMode.EaseOut };

            bd.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(220))
            {
                BeginTime = delay,
                EasingFunction = easeOut
            });
            if (rowTrans != null)
            {
                rowTrans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12.0, 0.0, TimeSpan.FromMilliseconds(250))
                {
                    BeginTime = delay,
                    EasingFunction = easeOut
                });
            }
        }

        private void BluetoothRowBorder_MouseEnter(object sender, MouseEventArgs e)
        {
            Border bd = sender as Border;
            BluetoothDeviceItem item = bd != null ? bd.DataContext as BluetoothDeviceItem : null;
            if (bd == null) return;

            bd.Background = new SolidColorBrush(Color.FromArgb(28, 137, 207, 240));
            bd.BorderBrush = new SolidColorBrush(Color.FromArgb(95, 137, 207, 240));

            ScaleTransform rowScale;
            TranslateTransform rowTrans;
            EnsureMutableTransformPair(bd, out rowScale, out rowTrans);
            if (rowTrans != null)
            {
                QuarticEase ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
                rowTrans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(3.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            }

            if (item != null)
            {
                AnimateFooterHint(true, item.DeviceKindLabel + " • " + item.StatusText);
            }
        }

        private void BluetoothRowBorder_MouseLeave(object sender, MouseEventArgs e)
        {
            Border bd = sender as Border;
            if (bd == null) return;

            bd.Background = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255));
            bd.BorderBrush = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));

            ScaleTransform rowScale;
            TranslateTransform rowTrans;
            EnsureMutableTransformPair(bd, out rowScale, out rowTrans);
            if (rowTrans != null)
            {
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                rowTrans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            }
            AnimateFooterHint(false, "Toggle Bluetooth on/off or connect paired devices");
        }

        private void EnsureRunningAppsLoaded()
        {
            if (_isLoadingRunningApps) return;
            _isLoadingRunningApps = true;

            List<AppEntry> snapshot = new List<AppEntry>(_config.Apps);
            Thread worker = new Thread(delegate()
            {
                List<RunningAppInfo> found = RunningAppsService.EnumerateRunningApps(snapshot);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _isLoadingRunningApps = false;
                    _allRunningAppsCache = found ?? new List<RunningAppInfo>();
                    FilterRunningAppsList();
                    RepositionNearLastOrbIfExpanded();
                }));
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        private void FilterRunningAppsList()
        {
            string query = RunningSearchBox.Text != null ? RunningSearchBox.Text.Trim() : string.Empty;
            RunningSearchPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;

            _visibleRunningApps.Clear();
            int idx = 0;
            for (int i = 0; i < _allRunningAppsCache.Count; i++)
            {
                RunningAppInfo app = _allRunningAppsCache[i];
                bool matches = string.IsNullOrEmpty(query) ||
                               (!string.IsNullOrEmpty(app.DisplayName) && app.DisplayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) ||
                               (!string.IsNullOrEmpty(app.SubLabel) && app.SubLabel.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) ||
                               (!string.IsNullOrEmpty(app.ProcessName) && app.ProcessName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
                if (matches)
                {
                    app.EntranceIndex = idx++;
                    _visibleRunningApps.Add(app);
                }
            }

            int total = _visibleRunningApps.Count;
            RunningCountText.Text = total == 1 ? "1 active" : (total + " active");
            RunningEmptyText.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
            RunningAppsScroll.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RunningSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            FilterRunningAppsList();
        }

        private void RefreshRunningButton_Click(object sender, RoutedEventArgs e)
        {
            EnsureRunningAppsLoaded();
        }

        private void CloseRunningAppsPanel_Click(object sender, RoutedEventArgs e)
        {
            _isRunningAppsOpen = false;
            UpdateSettingsModeUi();
            RepositionNearLastOrbIfExpanded();
        }

        private void RunningRowBorder_Loaded(object sender, RoutedEventArgs e)
        {
            Border bd = sender as Border;
            RunningAppInfo info = bd != null ? bd.DataContext as RunningAppInfo : null;
            if (bd == null || info == null) return;

            ScaleTransform rowScale;
            TranslateTransform rowTrans;
            EnsureMutableTransformPair(bd, out rowScale, out rowTrans);

            bd.Opacity = 0.0;
            if (rowTrans != null) rowTrans.Y = 12.0;

            int delayMs = Math.Min(info.EntranceIndex * 22, 140);
            TimeSpan delay = TimeSpan.FromMilliseconds(delayMs);
            QuarticEase easeOut = new QuarticEase { EasingMode = EasingMode.EaseOut };

            bd.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(220))
            {
                BeginTime = delay,
                EasingFunction = easeOut
            });
            if (rowTrans != null)
            {
                rowTrans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12.0, 0.0, TimeSpan.FromMilliseconds(250))
                {
                    BeginTime = delay,
                    EasingFunction = easeOut
                });
            }
        }

        private void RunningRowBorder_MouseEnter(object sender, MouseEventArgs e)
        {
            Border bd = sender as Border;
            RunningAppInfo info = bd != null ? bd.DataContext as RunningAppInfo : null;
            if (bd == null || (info != null && info.IsClosing)) return;

            bd.Background = new SolidColorBrush(Color.FromArgb(30, 137, 207, 240));
            bd.BorderBrush = new SolidColorBrush(Color.FromArgb(95, 137, 207, 240));

            ScaleTransform rowScale;
            TranslateTransform rowTrans;
            EnsureMutableTransformPair(bd, out rowScale, out rowTrans);
            if (rowTrans != null)
            {
                QuarticEase ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
                rowTrans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(3.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            }
            string verb = (info != null && info.IsOnOtherDesktop) ? "switch desktop" : "focus";
            AnimateFooterHint(true, "Click to " + verb + " • ✕ to close " + (info != null ? info.DisplayName : "app"));
        }

        private void RunningRowBorder_MouseLeave(object sender, MouseEventArgs e)
        {
            Border bd = sender as Border;
            RunningAppInfo info = bd != null ? bd.DataContext as RunningAppInfo : null;
            if (bd == null || (info != null && info.IsClosing)) return;

            bd.Background = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255));
            bd.BorderBrush = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));

            ScaleTransform rowScale;
            TranslateTransform rowTrans;
            EnsureMutableTransformPair(bd, out rowScale, out rowTrans);
            if (rowTrans != null)
            {
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                rowTrans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            }
            AnimateFooterHint(false, "Click window to focus • Click ✕ to close app");
        }

        private void RunningRowBorder_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            Border bd = sender as Border;
            RunningAppInfo info = bd != null ? bd.DataContext as RunningAppInfo : null;
            if (info == null || info.IsClosing) return;

            RunningAppsService.FocusAppWindow(info.WindowHandle);
            if (_config.CollapseOnLaunch)
            {
                Collapse(false);
            }
        }

        private void CloseRunningAppButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            DependencyObject src = sender as DependencyObject;
            Border rowBorder = FindAncestorBorder(src, "RunningRowBorder");
            FrameworkElement fe = sender as FrameworkElement;
            RunningAppInfo info = fe != null ? fe.DataContext as RunningAppInfo : null;
            CloseRunningAppAnimated(info, rowBorder, false);
        }

        private void RunningRowSwitch_Click(object sender, RoutedEventArgs e)
        {
            RunningAppInfo info = GetRunningAppFromMenuItem(sender);
            if (info != null)
            {
                RunningAppsService.FocusAppWindow(info.WindowHandle);
                if (_config.CollapseOnLaunch) Collapse(false);
            }
        }

        private void RunningRowCloseMenu_Click(object sender, RoutedEventArgs e)
        {
            RunningAppInfo info = GetRunningAppFromMenuItem(sender);
            CloseRunningAppAnimated(info, FindRowContainer(info), false);
        }

        private void RunningRowForceQuit_Click(object sender, RoutedEventArgs e)
        {
            RunningAppInfo info = GetRunningAppFromMenuItem(sender);
            CloseRunningAppAnimated(info, FindRowContainer(info), true);
        }

        private void CloseRunningAppAnimated(RunningAppInfo info, Border rowBorder, bool forceQuit)
        {
            if (info == null || info.IsClosing) return;
            info.IsClosing = true;

            if (rowBorder != null)
            {
                ScaleTransform rowScale;
                TranslateTransform rowTrans;
                EnsureMutableTransformPair(rowBorder, out rowScale, out rowTrans);
                CubicEase easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
                TimeSpan dur = TimeSpan.FromMilliseconds(180);
                rowBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, dur) { EasingFunction = easeOut });
                if (rowTrans != null)
                {
                    rowTrans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(24.0, dur) { EasingFunction = easeOut });
                }
            }

            Thread closeThread = new Thread(delegate()
            {
                bool closed = false;
                string err = string.Empty;
                if (forceQuit)
                {
                    closed = RunningAppsService.ForceCloseProcess(info, out err);
                }
                else
                {
                    CloseAppOutcome outcome = RunningAppsService.CloseAppWindow(info);
                    closed = outcome.WindowClosed;
                    err = outcome.ErrorMessage;
                }

                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (closed)
                    {
                        HideAlert();
                        _allRunningAppsCache.Remove(info);
                        _visibleRunningApps.Remove(info);
                        int total = _visibleRunningApps.Count;
                        RunningCountText.Text = total == 1 ? "1 active" : (total + " active");
                        RunningEmptyText.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
                        RunningAppsScroll.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
                        RepositionNearLastOrbIfExpanded();
                    }
                    else
                    {
                        info.IsClosing = false;
                        if (rowBorder != null)
                        {
                            ScaleTransform rs;
                            TranslateTransform rt;
                            EnsureMutableTransformPair(rowBorder, out rs, out rt);
                            rowBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160)));
                            if (rt != null) rt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(160)));
                        }
                        if (!string.IsNullOrEmpty(err))
                        {
                            ShowMissingAlert(null, err);
                        }
                    }
                }));
            });
            closeThread.IsBackground = true;
            closeThread.Start();
        }

        private static Border FindAncestorBorder(DependencyObject start, string name)
        {
            DependencyObject cur = start;
            while (cur != null)
            {
                Border bd = cur as Border;
                if (bd != null && string.Equals(bd.Name, name, StringComparison.Ordinal))
                {
                    return bd;
                }
                cur = VisualTreeHelper.GetParent(cur);
            }
            return null;
        }

        private Border FindRowContainer(RunningAppInfo info)
        {
            if (info == null) return null;
            DependencyObject container = RunningAppsList.ItemContainerGenerator.ContainerFromItem(info);
            ContentPresenter cp = container as ContentPresenter;
            if (cp == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(cp);
            return count > 0 ? VisualTreeHelper.GetChild(cp, 0) as Border : null;
        }

        private static RunningAppInfo GetRunningAppFromMenuItem(object sender)
        {
            MenuItem mi = sender as MenuItem;
            ContextMenu cm = mi != null ? mi.Parent as ContextMenu : null;
            FrameworkElement target = cm != null ? cm.PlacementTarget as FrameworkElement : null;
            return target != null ? target.DataContext as RunningAppInfo : null;
        }

        private void AutostartCheck_Click(object sender, RoutedEventArgs e)
        {
            bool desired = AutostartCheck.IsChecked == true;
            bool ok = StartupService.SetEnabled(desired);
            if (ok)
            {
                _config.StartWithWindows = desired;
                _store.Save(_config);
            }
            else
            {
                AutostartCheck.IsChecked = StartupService.IsEnabled();
            }
        }

        private void ShowLabelsCheck_Click(object sender, RoutedEventArgs e)
        {
            _config.ShowAppLabels = ShowLabelsCheck.IsChecked == true;
            _store.Save(_config);
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs("ShowLabels"));
            RepositionNearLastOrbIfExpanded();
        }

        private void CollapseLaunchCheck_Click(object sender, RoutedEventArgs e)
        {
            _config.CollapseOnLaunch = CollapseLaunchCheck.IsChecked == true;
            _store.Save(_config);
        }

        private void NewCategory_Click(object sender, RoutedEventArgs e)
        {
            CreateNewCategoryAndAssign(null);
        }

        private void ResetPosition_Click(object sender, RoutedEventArgs e)
        {
            Collapse(true);
            Action handler = ResetPositionRequested;
            if (handler != null) handler();
        }

        private void ExitApp_Click(object sender, RoutedEventArgs e)
        {
            Action handler = ExitRequested;
            if (handler != null) handler();
        }

        private void DismissAlert_Click(object sender, RoutedEventArgs e)
        {
            HideAlert();
        }

        private void AlertLocate_Click(object sender, RoutedEventArgs e)
        {
            if (_alertMissingEntry != null)
            {
                LocateEntryTarget(_alertMissingEntry);
            }
        }

        private void AlertRemove_Click(object sender, RoutedEventArgs e)
        {
            if (_alertMissingEntry != null)
            {
                RemoveEntry(_alertMissingEntry);
            }
        }

        #endregion

        #region Tile Hover, Launch, Reorder & Explorer Drop

        private static T FindNamedChild<T>(DependencyObject root, string name) where T : FrameworkElement
        {
            if (root == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                T typed = child as T;
                if (typed != null && string.Equals(typed.Name, name, StringComparison.Ordinal))
                {
                    return typed;
                }
                T nested = FindNamedChild<T>(child, name);
                if (nested != null) return nested;
            }
            return null;
        }

        private static void EnsureMutableTransformPair(FrameworkElement element, out ScaleTransform scale, out TranslateTransform translate)
        {
            scale = null;
            translate = null;
            if (element == null) return;

            TransformGroup grp = element.RenderTransform as TransformGroup;
            if (grp != null && !grp.IsFrozen && grp.Children.Count >= 2)
            {
                scale = grp.Children[0] as ScaleTransform;
                translate = grp.Children[1] as TranslateTransform;
                if (scale != null && !scale.IsFrozen && translate != null && !translate.IsFrozen)
                {
                    return;
                }
            }

            scale = new ScaleTransform(1.0, 1.0);
            translate = new TranslateTransform(0.0, 0.0);
            TransformGroup fresh = new TransformGroup();
            fresh.Children.Add(scale);
            fresh.Children.Add(translate);
            element.RenderTransform = fresh;
        }

        private static ScaleTransform EnsureMutableScaleTransform(FrameworkElement element, double defaultScale)
        {
            if (element == null) return null;
            ScaleTransform st = element.RenderTransform as ScaleTransform;
            if (st != null && !st.IsFrozen)
            {
                return st;
            }

            st = new ScaleTransform(defaultScale, defaultScale);
            element.RenderTransform = st;
            return st;
        }

        private void PlayTilesEntranceImmediateIfMaterialized()
        {
            if (!_isExpanded || _isAddModeOpen || _isSettingsOpen || _isRunningAppsOpen || _isBluetoothOpen || _isRecorderOpen || _isFeaturesOpen)
            {
                return;
            }

            if (AppsItemsControl.ItemContainerGenerator.Status != System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
            {
                return;
            }

            QuarticEase easeOut = new QuarticEase { EasingMode = EasingMode.EaseOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(200);
            int animatedLimit = Math.Min(_visibleApps.Count, 16);

            for (int i = 0; i < animatedLimit; i++)
            {
                DependencyObject container = AppsItemsControl.ItemContainerGenerator.ContainerFromIndex(i);
                Border bd = FindNamedChild<Border>(container, "TileBorder");
                if (bd == null) continue;

                ScaleTransform tileScale;
                TranslateTransform tileTranslate;
                EnsureMutableTransformPair(bd, out tileScale, out tileTranslate);

                TimeSpan delay = TimeSpan.FromMilliseconds(Math.Min(i * 4, 32));
                if (tileScale != null)
                {
                    tileScale.ScaleX = 0.94;
                    tileScale.ScaleY = 0.94;
                    tileScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1.0, dur) { BeginTime = delay, EasingFunction = easeOut });
                    tileScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1.0, dur) { BeginTime = delay, EasingFunction = easeOut });
                }

                if (tileTranslate != null)
                {
                    tileTranslate.Y = 5.0;
                    tileTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5.0, 0.0, dur) { BeginTime = delay, EasingFunction = easeOut });
                }
            }
        }

        private void PlayTilesEntranceAnimation()
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (!_isExpanded || _isAddModeOpen || _isSettingsOpen || _isRunningAppsOpen || _isBluetoothOpen || _isRecorderOpen || _isFeaturesOpen)
                {
                    return;
                }

                AppsItemsControl.UpdateLayout();
                QuarticEase easeOut = new QuarticEase { EasingMode = EasingMode.EaseOut };
                TimeSpan dur = TimeSpan.FromMilliseconds(210);

                // Only animate tiles visible in the initial viewport (first 16) so offscreen rows don't waste animation clocks.
                int animatedLimit = Math.Min(_visibleApps.Count, 16);
                for (int i = 0; i < animatedLimit; i++)
                {
                    DependencyObject container = AppsItemsControl.ItemContainerGenerator.ContainerFromIndex(i);
                    Border bd = FindNamedChild<Border>(container, "TileBorder");
                    if (bd == null) continue;

                    ScaleTransform tileScale;
                    TranslateTransform tileTranslate;
                    EnsureMutableTransformPair(bd, out tileScale, out tileTranslate);

                    TimeSpan delay = TimeSpan.FromMilliseconds(Math.Min(i * 6, 48));
                    bd.Opacity = 0.0;
                    DoubleAnimation fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(185))
                    {
                        BeginTime = delay,
                        EasingFunction = easeOut
                    };
                    bd.BeginAnimation(OpacityProperty, fade);

                    if (tileScale != null)
                    {
                        tileScale.ScaleX = 0.94;
                        tileScale.ScaleY = 0.94;
                        tileScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1.0, dur) { BeginTime = delay, EasingFunction = easeOut });
                        tileScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1.0, dur) { BeginTime = delay, EasingFunction = easeOut });
                    }

                    if (tileTranslate != null)
                    {
                        tileTranslate.Y = 6.0;
                        tileTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6.0, 0.0, dur) { BeginTime = delay, EasingFunction = easeOut });
                    }
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void AnimateFooterHint(bool active, string text)
        {
            FooterHintText.Text = text;
            QuarticEase easeOut = new QuarticEase { EasingMode = EasingMode.EaseOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(220);

            FooterDot.BeginAnimation(OpacityProperty, new DoubleAnimation(active ? 1.0 : 0.0, dur) { EasingFunction = easeOut });
            FooterDotScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(active ? 1.0 : 0.5, dur) { EasingFunction = easeOut });
            FooterDotScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(active ? 1.0 : 0.5, dur) { EasingFunction = easeOut });
            FooterHintTranslate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(active ? 0.0 : -12.0, dur) { EasingFunction = easeOut });
            FooterHintText.Foreground = (Brush)FindResource(active ? "TextPrimaryBrush" : "TextSecondaryBrush");
        }

        private void AnimateTileHover(Border bd, bool hovered)
        {
            if (bd == null) return;

            IEasingFunction motionEase = hovered
                ? (IEasingFunction)new QuarticEase { EasingMode = EasingMode.EaseOut }
                : new CubicEase { EasingMode = EasingMode.EaseOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(hovered ? 235 : 210);

            ScaleTransform tileScale;
            TranslateTransform tileTranslate;
            EnsureMutableTransformPair(bd, out tileScale, out tileTranslate);

            if (tileScale != null)
            {
                tileScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(hovered ? 1.06 : 1.0, dur) { EasingFunction = motionEase });
                tileScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(hovered ? 1.06 : 1.0, dur) { EasingFunction = motionEase });
            }

            if (tileTranslate != null)
            {
                tileTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(hovered ? -2.5 : 0.0, dur) { EasingFunction = motionEase });
            }

            Border glowOverlay = FindNamedChild<Border>(bd, "HoverGlowOverlay");
            if (glowOverlay != null)
            {
                glowOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(hovered ? 1.0 : 0.0, dur) { EasingFunction = motionEase });
            }

            System.Windows.Shapes.Ellipse aura = FindNamedChild<System.Windows.Shapes.Ellipse>(bd, "AmbientIconAura");
            if (aura != null)
            {
                aura.BeginAnimation(OpacityProperty, new DoubleAnimation(hovered ? 1.0 : 0.0, dur) { EasingFunction = motionEase });
                ScaleTransform auraScale = EnsureMutableScaleTransform(aura, 0.65);
                if (auraScale != null)
                {
                    auraScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(hovered ? 1.15 : 0.65, dur) { EasingFunction = motionEase });
                    auraScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(hovered ? 1.15 : 0.65, dur) { EasingFunction = motionEase });
                }
            }

            Grid iconHolder = FindNamedChild<Grid>(bd, "IconHolder");
            ScaleTransform iconScale;
            TranslateTransform iconTranslate;
            EnsureMutableTransformPair(iconHolder, out iconScale, out iconTranslate);

            if (iconScale != null)
            {
                iconScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(hovered ? 1.17 : 1.0, dur) { EasingFunction = motionEase });
                iconScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(hovered ? 1.17 : 1.0, dur) { EasingFunction = motionEase });
            }

            if (iconTranslate != null)
            {
                iconTranslate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(hovered ? -3.0 : 0.0, dur) { EasingFunction = motionEase });
            }
        }

        private void PlayTilePress(Border bd)
        {
            if (bd == null) return;
            CubicEase easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(95);

            ScaleTransform tileScale;
            TranslateTransform tileTranslate;
            EnsureMutableTransformPair(bd, out tileScale, out tileTranslate);
            if (tileScale != null)
            {
                tileScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, dur) { EasingFunction = easeOut });
                tileScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, dur) { EasingFunction = easeOut });
            }

            Grid iconHolder = FindNamedChild<Grid>(bd, "IconHolder");
            ScaleTransform iconScale;
            TranslateTransform iconTranslate;
            EnsureMutableTransformPair(iconHolder, out iconScale, out iconTranslate);
            if (iconScale != null)
            {
                iconScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.91, dur) { EasingFunction = easeOut });
                iconScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.91, dur) { EasingFunction = easeOut });
            }
        }

        private void PlayTileLaunchPulse(Border bd)
        {
            if (bd == null) return;

            QuarticEase easeOut = new QuarticEase { EasingMode = EasingMode.EaseOut };

            System.Windows.Shapes.Ellipse ripple = FindNamedChild<System.Windows.Shapes.Ellipse>(bd, "LaunchRipple");
            if (ripple != null)
            {
                ripple.BeginAnimation(OpacityProperty, null);
                ripple.Opacity = 0.92;
                ripple.BeginAnimation(OpacityProperty, new DoubleAnimation(0.92, 0.0, TimeSpan.FromMilliseconds(310)) { EasingFunction = easeOut });

                ScaleTransform rScale = EnsureMutableScaleTransform(ripple, 0.74);
                if (rScale != null)
                {
                    rScale.ScaleX = 0.74;
                    rScale.ScaleY = 0.74;
                    rScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.74, 1.65, TimeSpan.FromMilliseconds(310)) { EasingFunction = easeOut });
                    rScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.74, 1.65, TimeSpan.FromMilliseconds(310)) { EasingFunction = easeOut });
                }
            }

            ScaleTransform tileScale;
            TranslateTransform tileTranslate;
            EnsureMutableTransformPair(bd, out tileScale, out tileTranslate);
            if (tileScale != null)
            {
                DoubleAnimationUsingKeyFrames kfTile = new DoubleAnimationUsingKeyFrames();
                kfTile.KeyFrames.Add(new EasingDoubleKeyFrame(1.09, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(95)), easeOut));
                kfTile.KeyFrames.Add(new EasingDoubleKeyFrame(bd.IsMouseOver ? 1.06 : 1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), easeOut));
                tileScale.BeginAnimation(ScaleTransform.ScaleXProperty, kfTile);
                tileScale.BeginAnimation(ScaleTransform.ScaleYProperty, kfTile);
            }

            Grid iconHolder = FindNamedChild<Grid>(bd, "IconHolder");
            ScaleTransform iconScale;
            TranslateTransform iconTranslate;
            EnsureMutableTransformPair(iconHolder, out iconScale, out iconTranslate);
            if (iconScale != null)
            {
                DoubleAnimationUsingKeyFrames kfIcon = new DoubleAnimationUsingKeyFrames();
                kfIcon.KeyFrames.Add(new EasingDoubleKeyFrame(1.22, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(100)), easeOut));
                kfIcon.KeyFrames.Add(new EasingDoubleKeyFrame(bd.IsMouseOver ? 1.17 : 1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(270)), easeOut));
                iconScale.BeginAnimation(ScaleTransform.ScaleXProperty, kfIcon);
                iconScale.BeginAnimation(ScaleTransform.ScaleYProperty, kfIcon);
            }
        }

        private void Tile_MouseEnter(object sender, MouseEventArgs e)
        {
            Border bd = sender as Border;
            if (bd == null) return;
            AppEntry entry = bd.DataContext as AppEntry;
            if (entry != null)
            {
                string label;
                if (entry.IsMissing)
                {
                    label = string.Format("{0} (Path missing)", entry.Name);
                }
                else if (!string.IsNullOrWhiteSpace(entry.Category))
                {
                    label = string.Format("{0} • {1}", entry.Name, entry.Category);
                }
                else
                {
                    label = entry.Name;
                }
                AnimateFooterHint(true, label);
            }

            AnimateTileHover(bd, true);
        }

        private void Tile_MouseLeave(object sender, MouseEventArgs e)
        {
            if (!_isSettingsOpen && !_isAddModeOpen)
            {
                AnimateFooterHint(false, "Click icon to launch • Drag to reorder");
            }

            Border bd = sender as Border;
            if (bd == null) return;
            AnimateTileHover(bd, false);
        }

        private void Tile_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Border bd = sender as Border;
            if (bd == null) return;

            _tileMouseDownPoint = e.GetPosition(this);
            _dragSourceEntry = bd.DataContext as AppEntry;
            _dragSourceBorder = bd;
            _suppressNextTileClick = false;

            PlayTilePress(bd);
        }

        private void Tile_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragSourceEntry == null || _dragSourceBorder == null)
            {
                return;
            }

            Point current = e.GetPosition(this);
            Vector diff = current - _tileMouseDownPoint;
            if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                _suppressNextTileClick = true;
                _isModalOrDragActive = true;
                Border sourceBorder = _dragSourceBorder;
                AppEntry dragged = _dragSourceEntry;
                sourceBorder.Opacity = 0.36;

                ScaleTransform srcScale;
                TranslateTransform srcTrans;
                EnsureMutableTransformPair(sourceBorder, out srcScale, out srcTrans);
                if (srcScale != null)
                {
                    srcScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.88, TimeSpan.FromMilliseconds(120)));
                    srcScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.88, TimeSpan.FromMilliseconds(120)));
                }

                try
                {
                    DataObject data = new DataObject(DragFormatApp, dragged);
                    DragDrop.DoDragDrop(sourceBorder, data, DragDropEffects.Move);
                }
                finally
                {
                    sourceBorder.Opacity = 1.0;
                    AnimateTileHover(sourceBorder, sourceBorder.IsMouseOver);
                    _dragSourceEntry = null;
                    _dragSourceBorder = null;
                    _isModalOrDragActive = false;
                }
            }
        }

        private void Tile_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _dragSourceEntry = null;
            _dragSourceBorder = null;

            Border bd = sender as Border;
            if (_suppressNextTileClick)
            {
                _suppressNextTileClick = false;
                if (bd != null) AnimateTileHover(bd, bd.IsMouseOver);
                return;
            }

            if (bd == null) return;
            AppEntry entry = bd.DataContext as AppEntry;
            if (entry != null)
            {
                LaunchAppEntry(entry, false, bd);
            }
        }

        private void Tile_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            _dragSourceEntry = null;
            _dragSourceBorder = null;
        }

        private void Tile_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DragFormatApp))
            {
                Border bd = sender as Border;
                AppEntry target = bd != null ? bd.DataContext as AppEntry : null;
                AppEntry source = e.Data.GetData(DragFormatApp) as AppEntry;
                if (bd != null && target != null && source != null && target != source)
                {
                    bd.BorderBrush = new LinearGradientBrush(
                        Color.FromRgb(189, 230, 252),
                        Color.FromRgb(137, 207, 240),
                        45);
                    bd.BorderThickness = new Thickness(1.8);
                    AnimateTileHover(bd, true);

                    ScaleTransform tScale;
                    TranslateTransform tTrans;
                    EnsureMutableTransformPair(bd, out tScale, out tTrans);
                    if (tScale != null)
                    {
                        BackEase pop = new BackEase { Amplitude = 0.45, EasingMode = EasingMode.EaseOut };
                        tScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.12, TimeSpan.FromMilliseconds(160)) { EasingFunction = pop });
                        tScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.12, TimeSpan.FromMilliseconds(160)) { EasingFunction = pop });
                    }
                    if (tTrans != null)
                    {
                        tTrans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(4.0, TimeSpan.FromMilliseconds(140)));
                    }
                }
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
        }

        private void Tile_DragLeave(object sender, DragEventArgs e)
        {
            Border bd = sender as Border;
            if (bd != null)
            {
                bd.BorderBrush = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
                bd.BorderThickness = new Thickness(1.0);
                ScaleTransform tScale;
                TranslateTransform tTrans;
                EnsureMutableTransformPair(bd, out tScale, out tTrans);
                if (tTrans != null)
                {
                    tTrans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140)));
                }
                AnimateTileHover(bd, false);
            }
        }

        private void Tile_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DragFormatApp))
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
        }

        private void Tile_Drop(object sender, DragEventArgs e)
        {
            Border bd = sender as Border;
            if (bd != null)
            {
                bd.BorderBrush = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
                bd.BorderThickness = new Thickness(1.0);
                ScaleTransform tScale;
                TranslateTransform tTrans;
                EnsureMutableTransformPair(bd, out tScale, out tTrans);
                if (tTrans != null)
                {
                    tTrans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(120)));
                }
                AnimateTileHover(bd, false);
            }

            if (!e.Data.GetDataPresent(DragFormatApp)) return;

            AppEntry source = e.Data.GetData(DragFormatApp) as AppEntry;
            AppEntry target = bd != null ? bd.DataContext as AppEntry : null;
            if (source == null || target == null || source == target)
            {
                return;
            }

            int oldIndex = _config.Apps.IndexOf(source);
            int newIndex = _config.Apps.IndexOf(target);
            if (oldIndex < 0 || newIndex < 0)
            {
                return;
            }

            int oldVisIdx = _visibleApps.IndexOf(source);
            int newVisIdx = _visibleApps.IndexOf(target);

            // Snapshot pre-move visual coordinates so every shifted tile glides smoothly into its new slot.
            Dictionary<AppEntry, Point> oldPositions = new Dictionary<AppEntry, Point>();
            if (oldVisIdx >= 0 && newVisIdx >= 0)
            {
                for (int i = 0; i < _visibleApps.Count; i++)
                {
                    DependencyObject c = AppsItemsControl.ItemContainerGenerator.ContainerFromIndex(i);
                    Border tileBd = FindNamedChild<Border>(c, "TileBorder");
                    if (tileBd != null)
                    {
                        try
                        {
                            Point pt = tileBd.TransformToAncestor(AppsItemsControl).Transform(new Point(0, 0));
                            oldPositions[_visibleApps[i]] = pt;
                        }
                        catch
                        {
                        }
                    }
                }
            }

            _config.Apps.RemoveAt(oldIndex);
            _config.Apps.Insert(newIndex, source);
            for (int i = 0; i < _config.Apps.Count; i++)
            {
                _config.Apps[i].Order = i;
            }
            _store.Save(_config);

            if (oldVisIdx >= 0 && newVisIdx >= 0)
            {
                _visibleApps.Move(oldVisIdx, newVisIdx);
                AppsItemsControl.UpdateLayout();

                QuarticEase glideEase = new QuarticEase { EasingMode = EasingMode.EaseOut };
                TimeSpan glideDur = TimeSpan.FromMilliseconds(340);

                for (int i = 0; i < _visibleApps.Count; i++)
                {
                    AppEntry item = _visibleApps[i];
                    Point oldPt;
                    if (!oldPositions.TryGetValue(item, out oldPt)) continue;

                    DependencyObject c = AppsItemsControl.ItemContainerGenerator.ContainerFromIndex(i);
                    Border newTileBd = FindNamedChild<Border>(c, "TileBorder");
                    if (newTileBd == null) continue;

                    try
                    {
                        Point newPt = newTileBd.TransformToAncestor(AppsItemsControl).Transform(new Point(0, 0));
                        double dx = oldPt.X - newPt.X;
                        double dy = oldPt.Y - newPt.Y;

                        if (Math.Abs(dx) > 0.5 || Math.Abs(dy) > 0.5)
                        {
                            ScaleTransform mScale;
                            TranslateTransform mTrans;
                            EnsureMutableTransformPair(newTileBd, out mScale, out mTrans);
                            if (mTrans != null)
                            {
                                mTrans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0.0, glideDur) { EasingFunction = glideEase });
                                mTrans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0.0, glideDur) { EasingFunction = glideEase });
                            }
                        }

                        if (item == source)
                        {
                            newTileBd.Opacity = 1.0;
                            PlayTileLaunchPulse(newTileBd);
                        }
                    }
                    catch
                    {
                    }
                }
            }
            else
            {
                SaveConfigAndRefresh();
                PlayTilesEntranceAnimation();
            }

            e.Handled = true;
        }

        private void PanelCard_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                e.Handled = true;
            }
        }

        private void PanelCard_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length > 0)
            {
                AddFiles(files);
                e.Handled = true;
            }
        }

        #endregion

        #region Tile Context Menu Handlers

        private AppEntry GetEntryFromMenuItem(object sender)
        {
            MenuItem mi = sender as MenuItem;
            if (mi == null) return _contextMenuTargetEntry;
            ContextMenu cm = FindParentContextMenu(mi);
            Border bd = cm != null ? cm.PlacementTarget as Border : null;
            AppEntry resolved = bd != null ? bd.DataContext as AppEntry : null;
            return resolved ?? _contextMenuTargetEntry;
        }

        private static ContextMenu FindParentContextMenu(DependencyObject obj)
        {
            DependencyObject current = obj;
            while (current != null)
            {
                ContextMenu cm = current as ContextMenu;
                if (cm != null) return cm;
                if (current is MenuItem)
                {
                    current = LogicalTreeHelper.GetParent(current) ?? VisualTreeHelper.GetParent(current);
                }
                else
                {
                    break;
                }
            }
            return null;
        }

        private void TileContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            _isTileContextMenuOpen = true;
            ContextMenu cm = sender as ContextMenu;
            if (cm == null) return;
            Border bd = cm.PlacementTarget as Border;
            AppEntry entry = bd != null ? bd.DataContext as AppEntry : null;
            if (entry == null) return;
            _contextMenuTargetEntry = entry;
            _contextMenuTargetBorder = bd;

            for (int i = 0; i < cm.Items.Count; i++)
            {
                MenuItem item = cm.Items[i] as MenuItem;
                if (item == null) continue;
                string header = item.Header as string;
                if (string.Equals(header, "Run as Administrator", StringComparison.Ordinal))
                {
                    item.IsEnabled = AppLauncherService.CanRunAsAdmin(entry);
                }
                else if (string.Equals(header, "Open File Location", StringComparison.Ordinal))
                {
                    item.IsEnabled = AppLauncherService.CanOpenFileLocation(entry);
                }
                if (string.Equals(item.Name, "MoveCategoryMenu", StringComparison.Ordinal))
                {
                    PopulateCategorySubmenu(item, entry);
                }
                else if (string.Equals(item.Name, "ChangeIconMenu", StringComparison.Ordinal))
                {
                    PopulatePresetIconsSubmenu(item, entry);
                }
            }
        }

        private void PopulatePresetIconsSubmenu(MenuItem changeIconMenu, AppEntry entry)
        {
            MenuItem presetsMenu = null;
            for (int i = 0; i < changeIconMenu.Items.Count; i++)
            {
                MenuItem sub = changeIconMenu.Items[i] as MenuItem;
                if (sub != null && string.Equals(sub.Name, "PresetIconsMenu", StringComparison.Ordinal))
                {
                    presetsMenu = sub;
                    break;
                }
            }

            if (presetsMenu == null) return;
            presetsMenu.Items.Clear();

            string matchedKey = SystemAppIconService.MatchPresetKey(entry);
            for (int i = 0; i < SystemAppIconService.BuiltInPresets.Length; i++)
            {
                KeyValuePair<string, string> preset = SystemAppIconService.BuiltInPresets[i];
                string presetKey = preset.Key;
                MenuItem pItem = new MenuItem
                {
                    Header = preset.Value,
                    IsChecked = string.Equals(entry.IconSource, "preset:" + presetKey, StringComparison.OrdinalIgnoreCase)
                        || (string.Equals(entry.IconSource, "modern-system", StringComparison.OrdinalIgnoreCase)
                            && string.Equals(matchedKey, presetKey, StringComparison.OrdinalIgnoreCase))
                };
                pItem.Click += delegate
                {
                    BitmapSource bmp = SystemAppIconService.GetPresetIcon(presetKey);
                    if (bmp != null)
                    {
                        entry.IconFileName = _store.SaveIcon(entry.Id, bmp);
                        entry.IconImage = bmp;
                        entry.IconSource = "preset:" + presetKey;
                        _store.Save(_config);
                    }
                };
                presetsMenu.Items.Add(pItem);
            }
        }

        private void TileContextMenu_Closed(object sender, RoutedEventArgs e)
        {
            _isTileContextMenuOpen = false;
        }

        private void PopulateCategorySubmenu(MenuItem parentMenu, AppEntry entry)
        {
            parentMenu.Items.Clear();

            MenuItem noneItem = new MenuItem
            {
                Header = "None (General)",
                IsChecked = string.IsNullOrWhiteSpace(entry.Category)
            };
            noneItem.Click += delegate
            {
                entry.Category = string.Empty;
                SaveConfigAndRefresh();
            };
            parentMenu.Items.Add(noneItem);

            if (_config.Categories != null && _config.Categories.Count > 0)
            {
                parentMenu.Items.Add(new Separator());
                for (int i = 0; i < _config.Categories.Count; i++)
                {
                    string cat = _config.Categories[i];
                    MenuItem catItem = new MenuItem
                    {
                        Header = cat,
                        IsChecked = string.Equals(entry.Category, cat, StringComparison.OrdinalIgnoreCase)
                    };
                    string captured = cat;
                    catItem.Click += delegate
                    {
                        entry.Category = captured;
                        SaveConfigAndRefresh();
                    };
                    parentMenu.Items.Add(catItem);
                }
            }

            parentMenu.Items.Add(new Separator());
            MenuItem newCatItem = new MenuItem { Header = "+ New Category..." };
            newCatItem.Click += delegate { CreateNewCategoryAndAssign(entry); };
            parentMenu.Items.Add(newCatItem);
        }

        private void TileLaunch_Click(object sender, RoutedEventArgs e)
        {
            LaunchAppEntry(GetEntryFromMenuItem(sender), false, _contextMenuTargetBorder);
        }

        private void TileRunAdmin_Click(object sender, RoutedEventArgs e)
        {
            LaunchAppEntry(GetEntryFromMenuItem(sender), true, _contextMenuTargetBorder);
        }

        private void TileRename_Click(object sender, RoutedEventArgs e)
        {
            AppEntry entry = GetEntryFromMenuItem(sender);
            if (entry == null) return;
            string renamed = ShowPrompt("Rename Application", entry.Name);
            if (!string.IsNullOrWhiteSpace(renamed))
            {
                entry.Name = renamed;
                SaveConfigAndRefresh();
            }
        }

        private void TileChooseIconFile_Click(object sender, RoutedEventArgs e)
        {
            AppEntry entry = GetEntryFromMenuItem(sender);
            if (entry == null) return;

            _isModalOrDragActive = true;
            try
            {
                OpenFileDialog dlg = new OpenFileDialog
                {
                    Title = string.Format("Choose Icon for {0}", entry.Name),
                    Filter = "Images & Icons (*.png;*.ico;*.jpg;*.jpeg;*.bmp)|*.png;*.ico;*.jpg;*.jpeg;*.bmp|Apps & Shortcuts (*.exe;*.lnk)|*.exe;*.lnk|All files (*.*)|*.*",
                    Multiselect = false,
                    CheckFileExists = true,
                    DereferenceLinks = false
                };

                if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FileName))
                {
                    BitmapSource custom = SystemAppIconService.LoadCustomImageFile(dlg.FileName);
                    if (custom != null)
                    {
                        entry.IconFileName = _store.SaveIcon(entry.Id, custom);
                        entry.IconImage = custom;
                        entry.IconSource = "custom";
                        _store.Save(_config);
                    }
                    else
                    {
                        ShowMissingAlert(null, "Could not load an icon from the selected file.");
                    }
                }
            }
            finally
            {
                _isModalOrDragActive = false;
                if (_isExpanded && IsVisible) Activate();
            }
        }

        private void TileResetIcon_Click(object sender, RoutedEventArgs e)
        {
            AppEntry entry = GetEntryFromMenuItem(sender);
            if (entry == null) return;

            BitmapSource restored = null;
            if (ShellLinkResolver.IsWebUrl(entry.TargetPath) || ShellLinkResolver.IsWebUrl(entry.SourcePath))
            {
                restored = IconAssetService.GetWebLinkIcon();
            }
            else
            {
                string lookupPath = ShellLinkResolver.IsShellAppPath(entry.SourcePath)
                    ? entry.SourcePath
                    : (!string.IsNullOrWhiteSpace(entry.SourcePath) && File.Exists(entry.SourcePath)
                        ? entry.SourcePath
                        : entry.TargetPath);
                restored = ShellLinkResolver.ExtractIcon(lookupPath, entry.TargetPath, 96);
            }

            if (restored != null)
            {
                entry.IconFileName = _store.SaveIcon(entry.Id, restored);
                entry.IconImage = restored;
            }
            else
            {
                entry.IconImage = IconAssetService.GetFallbackAppIcon();
            }

            entry.IconSource = "windows-native";
            _store.Save(_config);
        }

        private void TileOpenLocation_Click(object sender, RoutedEventArgs e)
        {
            AppLauncherService.OpenFileLocation(GetEntryFromMenuItem(sender));
        }

        private void TileLocate_Click(object sender, RoutedEventArgs e)
        {
            LocateEntryTarget(GetEntryFromMenuItem(sender));
        }

        private void TileRemove_Click(object sender, RoutedEventArgs e)
        {
            RemoveEntry(GetEntryFromMenuItem(sender));
        }

        #endregion

        #region Screen Recorder & Locked App Share Handlers

        private void RefreshRecorderTargetsAsync()
        {
            if (_isLoadingRecorderTargets) return;
            _isLoadingRecorderTargets = true;

            List<AppEntry> snapshot = new List<AppEntry>(_config.Apps);
            Thread worker = new Thread(delegate()
            {
                List<RunningAppInfo> windows = RunningAppsService.EnumerateRunningApps(snapshot);
                List<MonitorCaptureOption> monitors = ScreenRecorderService.EnumerateMonitors();
                List<AudioInputDeviceInfo> mics = MicrophoneService.EnumerateMicrophones();
                bool sysMuted = MicrophoneService.IsSystemMicMuted();

                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _isLoadingRecorderTargets = false;
                    _microphones = mics ?? new List<AudioInputDeviceInfo>();
                    if (_selectedMicIdx >= _microphones.Count) _selectedMicIdx = 0;

                    _recorderWindows.Clear();
                    if (windows != null)
                    {
                        bool matchedPrev = false;
                        for (int i = 0; i < windows.Count; i++)
                        {
                            RunningAppInfo w = windows[i];
                            bool sel = _selectedLockedHwnd != IntPtr.Zero && w.WindowHandle == _selectedLockedHwnd;
                            if (sel) matchedPrev = true;
                            _recorderWindows.Add(new RecorderTargetPickItem
                            {
                                WindowHandle = w.WindowHandle,
                                DisplayName = w.DisplayName,
                                SubLabel = w.SubLabel,
                                Icon = w.Icon,
                                IsSelectedTarget = sel
                            });
                        }

                        if (!matchedPrev && _recorderWindows.Count > 0)
                        {
                            _recorderWindows[0].IsSelectedTarget = true;
                            _selectedLockedHwnd = _recorderWindows[0].WindowHandle;
                            _selectedLockedTitle = _recorderWindows[0].DisplayName;
                        }
                    }

                    _recorderMonitors.Clear();
                    if (monitors != null)
                    {
                        if (_selectedMonitorIndex >= monitors.Count) _selectedMonitorIndex = 0;
                        for (int i = 0; i < monitors.Count; i++)
                        {
                            _recorderMonitors.Add(new MonitorTargetPickItem
                            {
                                Option = monitors[i],
                                DisplayLabel = monitors[i].DisplayLabel,
                                IsSelected = (i == _selectedMonitorIndex)
                            });
                        }
                    }

                    if (_activeCaptureSession == null && sysMuted)
                    {
                        // Reflect real system mute when opening drawer if hardware mic is muted.
                        RecorderWinMicStatusText.Text = "Win Mic: Muted";
                        RecorderWinMicStatusText.Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 165));
                        RecorderWinMicStatusBtn.ToolTip = "Windows microphone is muted — click to unmute";
                    }
                    else
                    {
                        RecorderWinMicStatusText.Text = sysMuted ? "Win Mic: Muted" : "Win Mic: Active";
                        RecorderWinMicStatusText.Foreground = sysMuted
                            ? new SolidColorBrush(Color.FromRgb(252, 165, 165))
                            : (Brush)FindResource("TextSecondaryBrush");
                        RecorderWinMicStatusBtn.ToolTip = sysMuted
                            ? "Windows microphone is muted — click to unmute"
                            : "Windows microphone is active — click to mute";
                    }

                    RefreshRecorderStateUi();
                    RepositionNearLastOrbIfExpanded();
                }));
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        private void RefreshRecorderStateUi()
        {
            RecorderModeWindowBtn.IsChecked = _recorderUseSingleWindow;
            RecorderModeScreenBtn.IsChecked = !_recorderUseSingleWindow;
            RecorderWindowScroll.Visibility = _recorderUseSingleWindow ? Visibility.Visible : Visibility.Collapsed;
            RecorderMonitorScroll.Visibility = _recorderUseSingleWindow ? Visibility.Collapsed : Visibility.Visible;
            RecorderTargetHintText.Text = _recorderUseSingleWindow
                ? "Pick 1 app to lock — switching windows won't switch share:"
                : "Select monitor display for full screen capture:";

            if (_recordingQuality == RecordingQualityPreset.High) RecorderQualityText.Text = "1440p High";
            else if (_recordingQuality == RecordingQualityPreset.Compact) RecorderQualityText.Text = "720p 24fps";
            else RecorderQualityText.Text = "1080p 30fps";

            if (_microphones.Count > 0 && _selectedMicIdx >= 0 && _selectedMicIdx < _microphones.Count)
            {
                RecorderMicNameText.Text = _microphones[_selectedMicIdx].Name;
            }
            else
            {
                string defName = MicrophoneService.GetDefaultCaptureDeviceName();
                RecorderMicNameText.Text = string.IsNullOrWhiteSpace(defName) ? "Default Microphone" : defName;
            }

            bool isMuted = _activeCaptureSession != null ? _activeCaptureSession.IsMicMuted : _recorderMicMuted;
            RecorderMicEmoji.Text = isMuted ? "🔇" : "🎙";
            RecorderMicMuteText.Text = isMuted ? "Mic Muted" : "Mic On";
            RecorderMicMuteBtn.Background = isMuted
                ? new SolidColorBrush(Color.FromArgb(36, 242, 116, 116))
                : new SolidColorBrush(Color.FromArgb(38, 137, 207, 240));
            RecorderMicMuteBtn.BorderBrush = isMuted
                ? new SolidColorBrush(Color.FromArgb(95, 242, 116, 116))
                : new SolidColorBrush(Color.FromArgb(100, 137, 207, 240));
            RecorderMicMuteText.Foreground = isMuted
                ? new SolidColorBrush(Color.FromRgb(252, 165, 165))
                : new SolidColorBrush(Color.FromRgb(214, 240, 253));
            if (isMuted) RecorderMicMeterBar.Width = 0;

            RecorderSystemAudioCheck.IsChecked = _recorderIncludeSystemAudio;

            bool recording = _activeCaptureSession != null && _activeCaptureSession.IsRunning && _activeCaptureSession.IsRecordingToFile;
            StartStopRecordText.Text = recording ? "■ Stop & Save" : "● Record Video";
            StartStopRecordBtn.Background = recording
                ? new SolidColorBrush(Color.FromRgb(234, 72, 92))
                : new SolidColorBrush(Color.FromRgb(212, 62, 82));
            StartStopRecordBtn.BorderBrush = new SolidColorBrush(Color.FromArgb(130, 255, 160, 174));

            bool sysMuted = MicrophoneService.IsSystemMicMuted();
            RecorderWinMicStatusText.Text = sysMuted ? "Win Mic: Muted" : "Win Mic: Active";
            RecorderWinMicStatusText.Foreground = sysMuted
                ? new SolidColorBrush(Color.FromRgb(252, 165, 165))
                : (Brush)FindResource("TextSecondaryBrush");
            RecorderWinMicStatusBtn.ToolTip = sysMuted
                ? "Windows microphone is muted — click to unmute"
                : "Windows microphone is active — click to mute";
        }

        private void StartRecorderMeterTimer()
        {
            if (_recorderMeterTimer == null)
            {
                _recorderMeterTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background);
                _recorderMeterTimer.Interval = TimeSpan.FromMilliseconds(85);
                _recorderMeterTimer.Tick += RecorderMeterTimer_Tick;
            }
            _recorderMeterTimer.Start();
        }

        private void StopRecorderMeterTimer()
        {
            if (_recorderMeterTimer != null)
            {
                _recorderMeterTimer.Stop();
            }
        }

        private void RecorderMeterTimer_Tick(object sender, EventArgs e)
        {
            if (!_isRecorderOpen)
            {
                StopRecorderMeterTimer();
                return;
            }

            bool isMuted = _activeCaptureSession != null ? _activeCaptureSession.IsMicMuted : _recorderMicMuted;
            if (isMuted)
            {
                RecorderMicMeterBar.Width = 0;
                return;
            }

            float lvl = _activeCaptureSession != null && _activeCaptureSession.IsRecordingToFile
                ? _activeCaptureSession.CurrentMicLevel
                : MicrophoneService.ReadSystemMicPeakLevel();
            RecorderMicMeterBar.Width = Math.Max(0, Math.Min(150, Math.Round(lvl * 150.0)));
        }

        private CaptureOptions BuildCurrentCaptureOptions(string outputPath)
        {
            CaptureOptions opts = new CaptureOptions
            {
                TargetKind = _recorderUseSingleWindow ? CaptureTargetKind.SingleWindow : CaptureTargetKind.FullScreen,
                LockedWindowHandle = _selectedLockedHwnd,
                LockedWindowTitle = _selectedLockedTitle,
                Quality = _recordingQuality,
                CaptureMic = true,
                StartMicMuted = _recorderMicMuted,
                CaptureSystemAudio = _recorderIncludeSystemAudio,
                WaveInDeviceIndex = (_selectedMicIdx >= 0 && _selectedMicIdx < _microphones.Count)
                    ? _microphones[_selectedMicIdx].WaveInIndex
                    : -1,
                OutputFilePath = outputPath
            };

            if (_selectedMonitorIndex >= 0 && _selectedMonitorIndex < _recorderMonitors.Count)
            {
                opts.MonitorBounds = _recorderMonitors[_selectedMonitorIndex].Option.Bounds;
            }
            else
            {
                List<MonitorCaptureOption> mons = ScreenRecorderService.EnumerateMonitors();
                if (mons.Count > 0) opts.MonitorBounds = mons[0].Bounds;
            }

            return opts;
        }

        private bool EnsureValidTargetSelected()
        {
            if (!_recorderUseSingleWindow)
            {
                return true;
            }
            if (_selectedLockedHwnd != IntPtr.Zero && NativeMethods.IsWindow(_selectedLockedHwnd))
            {
                return true;
            }
            ShowMissingAlert(null, "Select an open application window to lock onto first.");
            return false;
        }

        private void RecorderModeWindowBtn_Click(object sender, RoutedEventArgs e)
        {
            _recorderUseSingleWindow = true;
            RefreshRecorderStateUi();
            RepositionNearLastOrbIfExpanded();
        }

        private void RecorderModeScreenBtn_Click(object sender, RoutedEventArgs e)
        {
            _recorderUseSingleWindow = false;
            RefreshRecorderStateUi();
            RepositionNearLastOrbIfExpanded();
        }

        private void RecorderQualityBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_recordingQuality == RecordingQualityPreset.Standard) _recordingQuality = RecordingQualityPreset.High;
            else if (_recordingQuality == RecordingQualityPreset.High) _recordingQuality = RecordingQualityPreset.Compact;
            else _recordingQuality = RecordingQualityPreset.Standard;
            RefreshRecorderStateUi();
        }

        private void RefreshRecorderTargetsBtn_Click(object sender, RoutedEventArgs e)
        {
            RefreshRecorderTargetsAsync();
        }

        private void RecorderCycleMic_Click(object sender, MouseButtonEventArgs e)
        {
            if (_microphones.Count > 1)
            {
                _selectedMicIdx = (_selectedMicIdx + 1) % _microphones.Count;
                RefreshRecorderStateUi();
            }
        }

        private void RecorderMicMuteBtn_Click(object sender, RoutedEventArgs e)
        {
            _recorderMicMuted = !_recorderMicMuted;
            MicrophoneService.SetSystemMicMuted(_recorderMicMuted);
            if (_activeCaptureSession != null)
            {
                _activeCaptureSession.IsMicMuted = _recorderMicMuted;
            }
            if (_activeCaptureHud != null)
            {
                _activeCaptureHud.SyncMicVisual();
            }
            RefreshRecorderStateUi();
        }

        private void RecorderSystemAudioCheck_Click(object sender, RoutedEventArgs e)
        {
            _recorderIncludeSystemAudio = RecorderSystemAudioCheck.IsChecked == true;
        }

        private void RecorderWinMicStatusBtn_Click(object sender, RoutedEventArgs e)
        {
            bool nextMuted = !MicrophoneService.IsSystemMicMuted();
            MicrophoneService.SetSystemMicMuted(nextMuted);
            _recorderMicMuted = nextMuted;
            if (_activeCaptureSession != null) _activeCaptureSession.IsMicMuted = nextMuted;
            if (_activeCaptureHud != null) _activeCaptureHud.SyncMicVisual();
            RefreshRecorderStateUi();
        }

        private void RecorderTargetRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            Border bd = sender as Border;
            RecorderTargetPickItem picked = bd != null ? bd.DataContext as RecorderTargetPickItem : null;
            if (picked == null) return;

            for (int i = 0; i < _recorderWindows.Count; i++)
            {
                _recorderWindows[i].IsSelectedTarget = false;
            }
            picked.IsSelectedTarget = true;
            _selectedLockedHwnd = picked.WindowHandle;
            _selectedLockedTitle = picked.DisplayName;
        }

        private void RecorderMonitorRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            Border bd = sender as Border;
            MonitorTargetPickItem picked = bd != null ? bd.DataContext as MonitorTargetPickItem : null;
            if (picked == null || picked.Option == null) return;

            for (int i = 0; i < _recorderMonitors.Count; i++)
            {
                _recorderMonitors[i].IsSelected = false;
            }
            picked.IsSelected = true;
            _selectedMonitorIndex = picked.Option.Index;
        }

        private void StartStopRecordBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_activeCaptureSession != null && _activeCaptureSession.IsRunning && _activeCaptureSession.IsRecordingToFile)
            {
                CaptureStopResult res = _activeCaptureHud != null
                    ? _activeCaptureHud.StopAndFinalizeSession()
                    : _activeCaptureSession.Stop();
                if (res != null && !string.IsNullOrEmpty(res.OutputFilePath))
                {
                    RecorderSavedStatusText.Text = res.Success
                        ? ("Saved " + Path.GetFileName(res.OutputFilePath))
                        : ("Error: " + res.ErrorMessage);
                }
                RefreshRecorderStateUi();
                return;
            }

            if (!EnsureValidTargetSelected()) return;

            bool keepStageOpen = _activeShareStage != null && _activeShareStage.IsVisible;
            if (_activeCaptureSession != null)
            {
                ScreenCaptureSession old = _activeCaptureSession;
                _activeCaptureSession = null;
                try { old.Stop(); } catch { }
            }
            if (_activeCaptureHud != null)
            {
                CaptureHudWindow oldHud = _activeCaptureHud;
                _activeCaptureHud = null;
                try { oldHud.Close(); } catch { }
            }

            CaptureOptions opts = BuildCurrentCaptureOptions(string.Empty);
            bool hideOrbitWindows = opts.TargetKind == CaptureTargetKind.FullScreen;
            Collapse(true);
            if (hideOrbitWindows)
            {
                SetOrbHiddenForCapture(true);
            }

            ScreenCaptureSession session = new ScreenCaptureSession(opts, true);
            string err;
            if (!session.Start(out err))
            {
                if (hideOrbitWindows)
                {
                    SetOrbHiddenForCapture(false);
                }
                session.Dispose();
                ShowMissingAlert(null, string.IsNullOrWhiteSpace(err) ? "Could not start screen recording." : err);
                return;
            }

            AttachActiveSession(session, opts, keepStageOpen);
            RecorderSavedStatusText.Text = "Recording started...";
            RefreshRecorderStateUi();
        }

        private void OpenShareStageBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureValidTargetSelected()) return;

            if (_activeCaptureSession != null && _activeCaptureSession.IsRunning)
            {
                ShowOrReuseShareStage(_activeCaptureSession, _activeCaptureSession.LockedLabel);
                Collapse(true);
                return;
            }

            CaptureOptions opts = BuildCurrentCaptureOptions(string.Empty);
            bool hideOrbitWindows = opts.TargetKind == CaptureTargetKind.FullScreen;
            Collapse(true);
            if (hideOrbitWindows)
            {
                SetOrbHiddenForCapture(true);
            }

            ScreenCaptureSession session = new ScreenCaptureSession(opts, false);
            string err;
            if (!session.Start(out err))
            {
                if (hideOrbitWindows)
                {
                    SetOrbHiddenForCapture(false);
                }
                session.Dispose();
                ShowMissingAlert(null, string.IsNullOrWhiteSpace(err) ? "Could not start live share stage." : err);
                return;
            }

            AttachActiveSession(session, opts, true);
            RecorderSavedStatusText.Text = "Share Stage active";
            RefreshRecorderStateUi();
        }

        private void SetOrbHiddenForCapture(bool hidden)
        {
            if (_isOrbHiddenForCapture == hidden) return;
            _isOrbHiddenForCapture = hidden;
            Action<bool> handler = CapturePrivacyRequested;
            if (handler != null)
            {
                handler(hidden);
            }
        }

        private void AttachActiveSession(ScreenCaptureSession session, CaptureOptions opts, bool openShareStage)
        {
            _activeCaptureSession = session;

            _activeCaptureHud = new CaptureHudWindow();
            _activeCaptureHud.AttachSession(session, opts);
            _activeCaptureHud.MicMuteToggled += delegate
            {
                _recorderMicMuted = session.IsMicMuted;
                RefreshRecorderStateUi();
            };
            _activeCaptureHud.SessionStopped += delegate
            {
                if (_activeShareStage != null)
                {
                    ShareStageWindow s = _activeShareStage;
                    _activeShareStage = null;
                    try { s.Close(); } catch { }
                }
                if (_activeCaptureSession == session)
                {
                    _activeCaptureSession = null;
                }
                SetOrbHiddenForCapture(false);
                RefreshRecorderStateUi();
            };
            _activeCaptureHud.Closed += delegate
            {
                _activeCaptureHud = null;
            };
            _activeCaptureHud.Show();

            if (openShareStage)
            {
                ShowOrReuseShareStage(session, session.LockedLabel);
            }
        }

        private void ShowOrReuseShareStage(ScreenCaptureSession session, string label)
        {
            if (_activeShareStage == null)
            {
                _activeShareStage = new ShareStageWindow();
                _activeShareStage.StageClosed += delegate
                {
                    _activeShareStage = null;
                    // If session was preview-only (not recording video), stopping Share Stage ends the session too.
                    if (_activeCaptureSession != null && !_activeCaptureSession.IsRecordingToFile)
                    {
                        if (_activeCaptureHud != null)
                        {
                            _activeCaptureHud.StopAndFinalizeSession();
                        }
                        else if (_activeCaptureSession != null)
                        {
                            _activeCaptureSession.Stop();
                            _activeCaptureSession = null;
                        }
                    }
                };
            }

            _activeShareStage.AttachSession(session, label);
            if (!_activeShareStage.IsVisible)
            {
                _activeShareStage.Show();
            }
            _activeShareStage.Activate();
        }

        private void RecorderSnapBtn_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureValidTargetSelected()) return;
            CaptureOptions opts = BuildCurrentCaptureOptions(string.Empty);
            string saved = ScreenRecorderService.CaptureSingleSnapshotPng(opts);
            if (!string.IsNullOrEmpty(saved))
            {
                RecorderSavedStatusText.Text = "Snapshot saved: " + Path.GetFileName(saved);
                AnimateFooterHint(false, "Saved PNG snapshot to Videos\\Orbit Captures");
            }
            else
            {
                ShowMissingAlert(null, "Could not capture snapshot (target may be minimized).");
            }
        }

        private void CloseRecorderPanel_Click(object sender, RoutedEventArgs e)
        {
            _isRecorderOpen = false;
            UpdateSettingsModeUi();
            RepositionNearLastOrbIfExpanded();
        }

        private void OpenCapturesFolder_Click(object sender, RoutedEventArgs e)
        {
            string dir = ScreenRecorderService.GetCapturesDirectory();
            try
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
            }
            catch { }
        }

        public void ShutdownActiveCaptureSession()
        {
            if (_activeShareStage != null)
            {
                ShareStageWindow st = _activeShareStage;
                _activeShareStage = null;
                try { st.Close(); } catch { }
            }
            if (_activeCaptureHud != null)
            {
                CaptureHudWindow hud = _activeCaptureHud;
                _activeCaptureHud = null;
                try { hud.StopAndFinalizeSession(); } catch { }
            }
            else if (_activeCaptureSession != null)
            {
                ScreenCaptureSession sess = _activeCaptureSession;
                _activeCaptureSession = null;
                try { sess.Stop(); } catch { }
            }
            SetOrbHiddenForCapture(false);
        }

        #endregion

        #region Additional Features / Quick Services Handlers

        private ImageNotesWindow EnsureImageNotesWindow()
        {
            if (_imageNotesWindow == null)
            {
                _imageNotesWindow = new ImageNotesWindow();
                _imageNotesWindow.BoardChanged += delegate
                {
                    RefreshFeaturesStateUi();
                };
            }
            return _imageNotesWindow;
        }

        public void ShutdownImageNotesWindow()
        {
            if (_imageNotesWindow != null)
            {
                ImageNotesWindow w = _imageNotesWindow;
                _imageNotesWindow = null;
                w.ForceCloseWindow();
            }
        }

        private void OnScreenZoomStateChanged()
        {
            Dispatcher.BeginInvoke(new Action(RefreshFeaturesStateUi));
        }

        private void RefreshFeaturesStateUi()
        {
            if (_imageNotesWindow != null && _imageNotesWindow.IsVisible)
            {
                ImageBoardStatusText.Text = _imageNotesWindow.IsCollapsed
                    ? ("Collapsed • " + _imageNotesWindow.ImageCount)
                    : ("Open • " + _imageNotesWindow.ImageCount);
                OpenImageBoardBtnText.Text = _imageNotesWindow.IsCollapsed ? "Expand" : "Focus";
                ToggleBoardCollapseBtn.IsEnabled = true;
                ToggleBoardCollapseText.Text = _imageNotesWindow.IsCollapsed ? "Expand Bar" : "Collapse Bar";
            }
            else
            {
                int cnt = _imageNotesWindow != null ? _imageNotesWindow.ImageCount : 0;
                ImageBoardStatusText.Text = cnt > 0 ? (cnt + " saved") : "Ready";
                OpenImageBoardBtnText.Text = "Open";
                ToggleBoardCollapseBtn.IsEnabled = false;
                ToggleBoardCollapseText.Text = "Collapse Bar";
            }

            ScreenZoomService zoom = ScreenZoomService.Instance;
            TouchpadZoomSwitch.IsChecked = zoom.IsEnabled;
            float shownZoom = Math.Max(1.0f, zoom.TargetZoom);
            if (zoom.IsEnabled)
            {
                TouchpadZoomBadgeText.Text = string.Format("On • {0:0.0}x", shownZoom);
                TouchpadZoomBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(189, 230, 252));
                TouchpadZoomBadge.Background = new SolidColorBrush(Color.FromArgb(36, 137, 207, 240));
                TouchpadZoomBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(95, 137, 207, 240));
            }
            else
            {
                TouchpadZoomBadgeText.Text = "Off • 1.0x";
                TouchpadZoomBadgeText.Foreground = (Brush)FindResource("TextSecondaryBrush");
                TouchpadZoomBadge.Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
                TouchpadZoomBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(54, 255, 255, 255));
            }
        }

        private void OpenImageBoardBtn_Click(object sender, RoutedEventArgs e)
        {
            ImageNotesWindow board = EnsureImageNotesWindow();
            if (board.IsCollapsed) board.SetCollapsedState(false);
            RefreshFeaturesStateUi();
            Collapse(true);
            board.BringToFrontAndEnsurePinned();
            RefreshFeaturesStateUi();
        }

        private void QuickPasteBoardBtn_Click(object sender, RoutedEventArgs e)
        {
            ImageNotesWindow board = EnsureImageNotesWindow();
            if (board.IsCollapsed) board.SetCollapsedState(false);
            board.PasteFromClipboard();
            RefreshFeaturesStateUi();
            Collapse(true);
            board.BringToFrontAndEnsurePinned();
            RefreshFeaturesStateUi();
        }

        private void ToggleBoardCollapseBtn_Click(object sender, RoutedEventArgs e)
        {
            ImageNotesWindow board = EnsureImageNotesWindow();
            board.BringToFrontAndEnsurePinned();
            board.SetCollapsedState(!board.IsCollapsed);
            RefreshFeaturesStateUi();
        }

        private void TouchpadZoomSwitch_Click(object sender, RoutedEventArgs e)
        {
            bool enable = TouchpadZoomSwitch.IsChecked == true;
            string err;
            if (!ScreenZoomService.Instance.SetEnabled(enable, out err))
            {
                TouchpadZoomSwitch.IsChecked = false;
                ShowMissingAlert(null, string.IsNullOrWhiteSpace(err) ? "Could not enable screen zoom." : err);
            }
            RefreshFeaturesStateUi();
        }

        private void ScreenZoomInBtn_Click(object sender, RoutedEventArgs e)
        {
            ScreenZoomService.Instance.StepZoom(true);
            RefreshFeaturesStateUi();
        }

        private void ScreenZoomOutBtn_Click(object sender, RoutedEventArgs e)
        {
            ScreenZoomService.Instance.StepZoom(false);
            RefreshFeaturesStateUi();
        }

        private void ResetScreenZoomBtn_Click(object sender, RoutedEventArgs e)
        {
            ScreenZoomService.Instance.ResetZoom();
            RefreshFeaturesStateUi();
        }

        private void CloseFeaturesPanel_Click(object sender, RoutedEventArgs e)
        {
            _isFeaturesOpen = false;
            UpdateSettingsModeUi();
            RepositionNearLastOrbIfExpanded();
        }

        #endregion
    }

    internal class RecorderTargetPickItem : INotifyPropertyChanged
    {
        private bool _isSelectedTarget;

        public IntPtr WindowHandle { get; set; }
        public string DisplayName { get; set; }
        public string SubLabel { get; set; }
        public ImageSource Icon { get; set; }

        public bool IsSelectedTarget
        {
            get { return _isSelectedTarget; }
            set
            {
                if (_isSelectedTarget != value)
                {
                    _isSelectedTarget = value;
                    PropertyChangedEventHandler h = PropertyChanged;
                    if (h != null) h(this, new PropertyChangedEventArgs("IsSelectedTarget"));
                }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    internal class MonitorTargetPickItem : INotifyPropertyChanged
    {
        private bool _isSelected;

        public MonitorCaptureOption Option { get; set; }
        public string DisplayLabel { get; set; }

        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    PropertyChangedEventHandler h = PropertyChanged;
                    if (h != null) h(this, new PropertyChangedEventArgs("IsSelected"));
                }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    internal class InstalledAppPickItem : INotifyPropertyChanged
    {
        private BitmapSource _icon;
        private bool _isAdded;

        public string Name { get; set; }
        public string AppId { get; set; }
        public string ShellPath { get; set; }

        public BitmapSource Icon
        {
            get { return _icon; }
            set { _icon = value; OnPropertyChanged("Icon"); }
        }

        public bool IsAdded
        {
            get { return _isAdded; }
            set { _isAdded = value; OnPropertyChanged("IsAdded"); }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged(string name)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }
    }
}
