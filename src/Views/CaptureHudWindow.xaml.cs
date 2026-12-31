using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OrbitLauncher.Interop;
using OrbitLauncher.Services;

namespace OrbitLauncher.Views
{
    public partial class CaptureHudWindow : Window
    {
        private ScreenCaptureSession _session;
        private CaptureOptions _options;
        private DispatcherTimer _uiTimer;
        private string _lastSavedPath = string.Empty;
        private int _pulseTick;

        public event EventHandler SessionStopped;
        public event EventHandler MicMuteToggled;

        public CaptureHudWindow()
        {
            InitializeComponent();
        }

        public void AttachSession(ScreenCaptureSession session, CaptureOptions options)
        {
            _session = session;
            _options = options;
            _lastSavedPath = string.Empty;

            ActiveControlsPanel.Visibility = Visibility.Visible;
            SavedSummaryPanel.Visibility = Visibility.Collapsed;

            string label = session != null ? session.LockedLabel : "Screen";
            if (options != null && options.TargetKind == CaptureTargetKind.SingleWindow)
            {
                LockedTargetText.Text = label;
            }
            else
            {
                LockedTargetText.Text = "Full Screen";
            }

            bool isRecording = session != null && session.IsRecordingToFile;
            HudPauseButton.Visibility = isRecording ? Visibility.Visible : Visibility.Collapsed;
            HudMicButton.Visibility = (options != null && options.CaptureMic && isRecording)
                ? Visibility.Visible
                : Visibility.Collapsed;
            RecDot.Fill = isRecording
                ? new SolidColorBrush(Color.FromRgb(244, 78, 99))
                : new SolidColorBrush(Color.FromRgb(137, 207, 240));
            TimerText.Text = isRecording ? "00:00" : "STAGE";

            UpdateMicVisual();
            PositionTopCenterOnCurrentScreen();

            if (_uiTimer == null)
            {
                _uiTimer = new DispatcherTimer(DispatcherPriority.Render);
                _uiTimer.Interval = TimeSpan.FromMilliseconds(90);
                _uiTimer.Tick += UiTimer_Tick;
            }
            _uiTimer.Start();
        }

        public void SyncMicVisual()
        {
            UpdateMicVisual();
        }

        private void Window_SourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                NativeMethods.ApplyExtendedStyle(hwnd, NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);
                ApplyExcludeFromCaptureAndRoundedRegion(hwnd);

                HwndSource src = HwndSource.FromHwnd(hwnd);
                if (src != null)
                {
                    src.AddHook(HudWndProc);
                }
            }
        }

        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                ApplyRoundedRegion(hwnd);
            }
        }

        public bool IsExcludedFromCapture()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return false;
            uint affinity;
            return NativeMethods.GetWindowDisplayAffinity(hwnd, out affinity) &&
                   affinity == NativeMethods.WDA_EXCLUDEFROMCAPTURE;
        }

        private void ApplyExcludeFromCaptureAndRoundedRegion(IntPtr hwnd)
        {
            ApplyRoundedRegion(hwnd);
            try
            {
                NativeMethods.SetWindowDisplayAffinity(hwnd, NativeMethods.WDA_EXCLUDEFROMCAPTURE);
            }
            catch
            {
            }
        }

        private void ApplyRoundedRegion(IntPtr hwnd)
        {
            try
            {
                NativeMethods.RECT r;
                if (!NativeMethods.GetWindowRect(hwnd, out r)) return;
                int w = Math.Max(20, r.Right - r.Left);
                int h = Math.Max(20, r.Bottom - r.Top);
                PresentationSource src = PresentationSource.FromVisual(this);
                double dpi = src != null && src.CompositionTarget != null ? src.CompositionTarget.TransformToDevice.M11 : 1.0;
                int rad = Math.Max(12, (int)Math.Round(36.0 * dpi));
                IntPtr rgn = NativeMethods.CreateRoundRectRgn(0, 0, w + 1, h + 1, rad, rad);
                if (rgn != IntPtr.Zero)
                {
                    NativeMethods.SetWindowRgn(hwnd, rgn, true);
                }
            }
            catch
            {
            }
        }

        private IntPtr HudWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                handled = true;
                return new IntPtr(NativeMethods.MA_NOACTIVATE);
            }
            return IntPtr.Zero;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            PositionTopCenterOnCurrentScreen();
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                ApplyExcludeFromCaptureAndRoundedRegion(hwnd);
            }
            QuarticEase ease = new QuarticEase { EasingMode = EasingMode.EaseOut };

            DoubleAnimation fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
            Timeline.SetDesiredFrameRate(fade, 120);
            HudRoot.BeginAnimation(OpacityProperty, fade);
        }

        private void PositionTopCenterOnCurrentScreen()
        {
            UpdateLayout();
            NativeMethods.POINT pt;
            Screen target = NativeMethods.GetCursorPos(out pt)
                ? Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y))
                : Screen.PrimaryScreen;
            if (target == null) return;

            PresentationSource source = PresentationSource.FromVisual(this);
            double dpiX = source != null && source.CompositionTarget != null ? source.CompositionTarget.TransformToDevice.M11 : 1.0;
            double dpiY = source != null && source.CompositionTarget != null ? source.CompositionTarget.TransformToDevice.M22 : 1.0;

            double waLeft = target.WorkingArea.Left / dpiX;
            double waTop = target.WorkingArea.Top / dpiY;
            double waWidth = target.WorkingArea.Width / dpiX;

            double w = ActualWidth > 20 ? ActualWidth : 440;
            Left = waLeft + Math.Max(12, (waWidth - w) / 2.0);
            Top = waTop + 10;
        }

        private void UiTimer_Tick(object sender, EventArgs e)
        {
            if (_session == null) return;

            _pulseTick++;
            if (_session.IsRecordingToFile)
            {
                TimeSpan elapsed = _session.Elapsed;
                TimerText.Text = string.Format("{0:00}:{1:00}", (int)elapsed.TotalMinutes, elapsed.Seconds);
                if (_session.IsPaused)
                {
                    RecDot.Fill = new SolidColorBrush(Color.FromRgb(242, 139, 60));
                    RecDot.Opacity = 1.0;
                }
                else
                {
                    RecDot.Fill = new SolidColorBrush(Color.FromRgb(244, 78, 99));
                    RecDot.Opacity = (_pulseTick % 8) < 4 ? 1.0 : 0.45;
                }
            }
            else
            {
                TimerText.Text = _session.IsTargetMinimized ? "MINIMIZED" : "SHARING";
            }

            if (_session.IsTargetMinimized)
            {
                LockedTargetText.Foreground = new SolidColorBrush(Color.FromRgb(255, 204, 153));
            }
            else
            {
                LockedTargetText.Foreground = new SolidColorBrush(Color.FromRgb(189, 230, 252));
            }

            float lvl = _session.IsMicMuted ? 0f : _session.CurrentMicLevel;
            HudMicLevelBar.Width = Math.Max(0, Math.Min(20, Math.Round(lvl * 20.0)));
        }

        private void UpdateMicVisual()
        {
            bool muted = _session != null && _session.IsMicMuted;
            HudMicIcon.Text = muted ? "🔇" : "🎙";
            HudMicLabel.Text = muted ? "Muted" : "Mic On";
            HudMicLabel.Foreground = muted
                ? new SolidColorBrush(Color.FromRgb(252, 165, 165))
                : new SolidColorBrush(Color.FromRgb(220, 239, 255));
            if (muted) HudMicLevelBar.Width = 0;
        }

        private void HudDrag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void HudMicButton_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null) return;
            bool nextMuted = !_session.IsMicMuted;
            _session.IsMicMuted = nextMuted;
            if (_options != null && _options.CaptureMic)
            {
                MicrophoneService.SetSystemMicMuted(nextMuted);
            }
            UpdateMicVisual();
            EventHandler handler = MicMuteToggled;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private void HudPauseButton_Click(object sender, RoutedEventArgs e)
        {
            if (_session == null || !_session.IsRecordingToFile) return;
            bool nextPaused = !_session.IsPaused;
            _session.SetPaused(nextPaused);
            HudPauseText.Text = nextPaused ? "Resume" : "Pause";
        }

        private void HudSnapButton_Click(object sender, RoutedEventArgs e)
        {
            if (_options == null) return;
            string saved = ScreenRecorderService.CaptureSingleSnapshotPng(_options);
            if (!string.IsNullOrEmpty(saved))
            {
                _lastSavedPath = saved;
                TimerText.Text = "SNAP!";
            }
        }

        private void HudStopButton_Click(object sender, RoutedEventArgs e)
        {
            StopAndFinalizeSession();
        }

        public CaptureStopResult StopAndFinalizeSession()
        {
            if (_uiTimer != null) _uiTimer.Stop();

            CaptureStopResult res = new CaptureStopResult { Success = true };
            if (_session != null)
            {
                bool wasRecording = _session.IsRecordingToFile;
                res = _session.Stop();
                _session = null;

                EventHandler handler = SessionStopped;
                if (handler != null) handler(this, EventArgs.Empty);

                if (wasRecording && res != null && res.Success && !string.IsNullOrEmpty(res.OutputFilePath))
                {
                    _lastSavedPath = res.OutputFilePath;
                    ShowSavedSummary("Saved " + Path.GetFileName(res.OutputFilePath));
                    return res;
                }
            }

            try { Close(); } catch { }
            return res;
        }

        private void ShowSavedSummary(string message)
        {
            ActiveControlsPanel.Visibility = Visibility.Collapsed;
            SavedSummaryPanel.Visibility = Visibility.Visible;
            SavedSummaryText.Text = message;
            OpenSavedFileButton.Visibility = File.Exists(_lastSavedPath) ? Visibility.Visible : Visibility.Collapsed;

            DispatcherTimer autoClose = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            autoClose.Tick += delegate
            {
                autoClose.Stop();
                if (IsVisible && SavedSummaryPanel.Visibility == Visibility.Visible)
                {
                    try { Close(); } catch { }
                }
            };
            autoClose.Start();
        }

        private void OpenSavedFileButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_lastSavedPath) && File.Exists(_lastSavedPath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = _lastSavedPath, UseShellExecute = true });
                }
                catch { }
            }
            try { Close(); } catch { }
        }

        private void OpenSavedFolderButton_Click(object sender, RoutedEventArgs e)
        {
            string dir = ScreenRecorderService.GetCapturesDirectory();
            try
            {
                if (!string.IsNullOrEmpty(_lastSavedPath) && File.Exists(_lastSavedPath))
                {
                    Process.Start("explorer.exe", string.Format("/select,\"{0}\"", _lastSavedPath));
                }
                else
                {
                    Directory.CreateDirectory(dir);
                    Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
                }
            }
            catch { }
            try { Close(); } catch { }
        }

        private void CloseSavedHudButton_Click(object sender, RoutedEventArgs e)
        {
            try { Close(); } catch { }
        }
    }
}
