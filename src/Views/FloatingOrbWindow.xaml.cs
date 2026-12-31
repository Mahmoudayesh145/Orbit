using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OrbitLauncher.Interop;
using OrbitLauncher.Services;

namespace OrbitLauncher.Views
{
    /// <summary>
    /// Independent, always-on-top circular floating icon that stays unobtrusively on the desktop,
    /// supports smooth multi-monitor dragging without stealing active focus, and toggles the launcher panel.
    /// </summary>
    public partial class FloatingOrbWindow : Window
    {
        public const double WindowDipSize = 88.0;
        public const double OrbVisualDipSize = 52.0;
        private const double DragThresholdPx = 5.0;

        private double _centerXPx;
        private double _centerYPx;
        private bool _isPressed;
        private bool _isDragging;
        private bool _isExpanded;
        private bool _isHovered;

        private Point _mouseDownScreenPt;
        private Point _dragStartCenterPx;
        private DispatcherTimer _glideTimer;

        public event Action OrbClicked;
        public event Action DragStarted;
        public event Action<double, double> PositionCommitted;
        public event Action AddAppRequested;
        public event Action<bool> AutostartToggled;
        public event Action ResetPositionRequested;
        public event Action ExitRequested;

        public Func<bool> QueryExpandedState;
        public Func<bool> QueryAutostartState;

        public FloatingOrbWindow()
        {
            InitializeComponent();
            SourceInitialized += OnSourceInitialized;
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.ApplyExtendedStyle(hwnd, NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE);

            HwndSource source = HwndSource.FromHwnd(hwnd);
            if (source != null)
            {
                source.AddHook(WndProc);
            }

            ApplyPhysicalCenter(_centerXPx, _centerYPx);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                handled = true;
                return new IntPtr(NativeMethods.MA_NOACTIVATE);
            }

            if (msg == NativeMethods.WM_DPICHANGED)
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    ApplyPhysicalCenter(_centerXPx, _centerYPx);
                }));
            }

            return IntPtr.Zero;
        }

        public void SetCenterPositionPx(double centerXPx, double centerYPx)
        {
            StopGlideAnimation();
            List<MonitorInfoModel> monitors = WindowPositioningService.GetAllMonitors();
            Point clamped = WindowPositioningService.ClampOrbCenterPx(centerXPx, centerYPx, OrbVisualDipSize, monitors);
            _centerXPx = clamped.X;
            _centerYPx = clamped.Y;
            ApplyPhysicalCenter(_centerXPx, _centerYPx);
        }

        public void AnimateToCenterPx(double targetCenterXPx, double targetCenterYPx, int durationMs)
        {
            StopGlideAnimation();
            List<MonitorInfoModel> monitors = WindowPositioningService.GetAllMonitors();
            Point target = WindowPositioningService.ClampOrbCenterPx(targetCenterXPx, targetCenterYPx, OrbVisualDipSize, monitors);
            double startX = _centerXPx;
            double startY = _centerYPx;

            if (Math.Abs(target.X - startX) < 1.0 && Math.Abs(target.Y - startY) < 1.0)
            {
                SetCenterPositionPx(target.X, target.Y);
                PlayOrbPulseWave();
                return;
            }

            DateTime startTime = DateTime.UtcNow;
            double totalMs = Math.Max(120.0, durationMs);
            _glideTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(15)
            };
            _glideTimer.Tick += delegate
            {
                double elapsed = (DateTime.UtcNow - startTime).TotalMilliseconds;
                double t = Math.Min(1.0, elapsed / totalMs);
                // Smooth cubic ease-in-out
                double eased = t < 0.5
                    ? 4.0 * t * t * t
                    : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) / 2.0;

                _centerXPx = startX + (target.X - startX) * eased;
                _centerYPx = startY + (target.Y - startY) * eased;
                ApplyPhysicalCenter(_centerXPx, _centerYPx);

                if (t >= 1.0)
                {
                    StopGlideAnimation();
                    AnimateOrbScale(_isHovered ? 1.09 : 1.0, 220, true);
                    PlayOrbPulseWave();
                }
            };
            AnimateOrbScale(1.10, 140, false);
            _glideTimer.Start();
        }

        private void StopGlideAnimation()
        {
            if (_glideTimer != null)
            {
                _glideTimer.Stop();
                _glideTimer = null;
            }
        }

        public Point GetCenterPositionPx()
        {
            return new Point(_centerXPx, _centerYPx);
        }

        public PixelRect GetOrbVisualRectPx()
        {
            double scale = WindowPositioningService.GetWindowScaleFactor(this);
            double halfPx = (OrbVisualDipSize * scale) / 2.0;
            return new PixelRect(
                (int)Math.Round(_centerXPx - halfPx),
                (int)Math.Round(_centerYPx - halfPx),
                (int)Math.Round(_centerXPx + halfPx),
                (int)Math.Round(_centerYPx + halfPx));
        }

        public void EnsureVisibleOnValidMonitor()
        {
            List<MonitorInfoModel> monitors = WindowPositioningService.GetAllMonitors();
            Point clamped = WindowPositioningService.ClampOrbCenterPx(_centerXPx, _centerYPx, OrbVisualDipSize, monitors);
            if (Math.Abs(clamped.X - _centerXPx) > 0.5 || Math.Abs(clamped.Y - _centerYPx) > 0.5)
            {
                _centerXPx = clamped.X;
                _centerYPx = clamped.Y;
                ApplyPhysicalCenter(_centerXPx, _centerYPx);

                Action<double, double> committed = PositionCommitted;
                if (committed != null)
                {
                    committed(_centerXPx, _centerYPx);
                }
            }
            Topmost = true;
        }

        public void SetExpandedState(bool expanded)
        {
            _isExpanded = expanded;

            DoubleAnimation ringAnim = new DoubleAnimation
            {
                To = expanded ? 1.0 : 0.0,
                Duration = TimeSpan.FromMilliseconds(200),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            ActiveGlowRing.BeginAnimation(OpacityProperty, ringAnim);

            double targetAngle = expanded ? 45.0 : (_isHovered ? 12.0 : 0.0);
            DoubleAnimation rotAnim = new DoubleAnimation
            {
                To = targetAngle,
                Duration = TimeSpan.FromMilliseconds(260),
                EasingFunction = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut }
            };
            GlyphRotate.BeginAnimation(RotateTransform.AngleProperty, rotAnim);

            if (expanded)
            {
                PlayOrbPulseWave();
            }
        }

        private void PlayOrbPulseWave()
        {
            ClickPulseRing.BeginAnimation(OpacityProperty, null);
            ClickPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            ClickPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

            ClickPulseRing.Opacity = 0.85;
            ClickPulseScale.ScaleX = 0.96;
            ClickPulseScale.ScaleY = 0.96;

            CubicEase easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(360);

            ClickPulseRing.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, dur) { EasingFunction = easeOut });
            ClickPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.42, dur) { EasingFunction = easeOut });
            ClickPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.42, dur) { EasingFunction = easeOut });
        }

        private void ApplyPhysicalCenter(double centerXPx, double centerYPx)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            List<MonitorInfoModel> monitors = WindowPositioningService.GetAllMonitors();
            MonitorInfoModel mon = WindowPositioningService.FindMonitorForPoint(centerXPx, centerYPx, monitors);
            double targetScale = mon.ScaleFactor;

            double currentScale = WindowPositioningService.GetWindowScaleFactor(this);
            double effectiveScale = currentScale > 0 ? currentScale : targetScale;

            int windowHalfPx = (int)Math.Round((WindowDipSize * effectiveScale) / 2.0);
            int leftPx = (int)Math.Round(centerXPx - windowHalfPx);
            int topPx = (int)Math.Round(centerYPx - windowHalfPx);

            WindowPositioningService.PositionWindowPhysical(this, leftPx, topPx, false);

            double postScale = WindowPositioningService.GetWindowScaleFactor(this);
            if (Math.Abs(postScale - effectiveScale) > 0.01)
            {
                int postHalfPx = (int)Math.Round((WindowDipSize * postScale) / 2.0);
                WindowPositioningService.PositionWindowPhysical(
                    this,
                    (int)Math.Round(centerXPx - postHalfPx),
                    (int)Math.Round(centerYPx - postHalfPx),
                    false);
            }
        }

        private void AnimateOrbScale(double scale, int durationMs, bool useSpring)
        {
            IEasingFunction ease = useSpring
                ? (IEasingFunction)new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut }
                : new CubicEase { EasingMode = EasingMode.EaseOut };

            TimeSpan dur = TimeSpan.FromMilliseconds(durationMs);
            OrbScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale, dur) { EasingFunction = ease });
            OrbScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale, dur) { EasingFunction = ease });
        }

        private void AnimateHoverVisuals(bool hovered)
        {
            CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(hovered ? 190 : 170);

            HoverAuraRing.BeginAnimation(OpacityProperty, new DoubleAnimation(hovered ? 0.9 : 0.0, dur) { EasingFunction = ease });
            HoverAuraScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(hovered ? 1.06 : 0.85, dur) { EasingFunction = ease });
            HoverAuraScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(hovered ? 1.06 : 0.85, dur) { EasingFunction = ease });
            OrbHoverInnerGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(hovered ? 1.0 : 0.0, dur) { EasingFunction = ease });

            double glyphTargetScale = hovered ? 1.12 : 1.0;
            GlyphScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(glyphTargetScale, dur) { EasingFunction = ease });
            GlyphScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(glyphTargetScale, dur) { EasingFunction = ease });

            if (!_isExpanded)
            {
                GlyphRotate.BeginAnimation(
                    RotateTransform.AngleProperty,
                    new DoubleAnimation(hovered ? 12.0 : 0.0, TimeSpan.FromMilliseconds(220))
                    {
                        EasingFunction = new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut }
                    });
            }
        }

        private void OrbShell_MouseEnter(object sender, MouseEventArgs e)
        {
            _isHovered = true;
            if (!_isPressed)
            {
                AnimateOrbScale(1.09, 200, true);
                AnimateHoverVisuals(true);
            }
        }

        private void OrbShell_MouseLeave(object sender, MouseEventArgs e)
        {
            _isHovered = false;
            if (!_isPressed && !_isDragging)
            {
                AnimateOrbScale(1.0, 180, false);
                AnimateHoverVisuals(false);
            }
        }

        private void StartDragAura()
        {
            CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            ActiveGlowRing.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
            HoverAuraRing.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
            HoverAuraScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.18, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            HoverAuraScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.18, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });

            DoubleAnimation spin = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(1400))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            ActiveGlowRotate.BeginAnimation(RotateTransform.AngleProperty, spin);
        }

        private void StopDragAura()
        {
            ActiveGlowRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            ActiveGlowRotate.Angle = 0;

            if (!_isExpanded)
            {
                ActiveGlowRing.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(220)));
            }
            PlayOrbPulseWave();
        }

        private void OrbShell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            StopGlideAnimation();
            _isPressed = true;
            _isDragging = false;
            _mouseDownScreenPt = WindowPositioningService.GetPhysicalCursorPos();
            _dragStartCenterPx = new Point(_centerXPx, _centerYPx);

            OrbShell.CaptureMouse();
            AnimateOrbScale(0.90, 85, false);
            e.Handled = true;
        }

        private void OrbShell_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isPressed) return;

            Point curPt = WindowPositioningService.GetPhysicalCursorPos();
            double dx = curPt.X - _mouseDownScreenPt.X;
            double dy = curPt.Y - _mouseDownScreenPt.Y;

            if (!_isDragging)
            {
                double dist = Math.Sqrt(dx * dx + dy * dy);
                if (dist >= DragThresholdPx)
                {
                    _isDragging = true;
                    OrbShell.Cursor = Cursors.SizeAll;
                    AnimateOrbScale(1.12, 130, true);
                    StartDragAura();

                    Action dragHandler = DragStarted;
                    if (dragHandler != null)
                    {
                        dragHandler();
                    }
                }
            }

            if (_isDragging)
            {
                double desiredX = _dragStartCenterPx.X + dx;
                double desiredY = _dragStartCenterPx.Y + dy;

                List<MonitorInfoModel> monitors = WindowPositioningService.GetAllMonitors();
                Point clamped = WindowPositioningService.ClampOrbCenterPx(desiredX, desiredY, OrbVisualDipSize, monitors);
                _centerXPx = clamped.X;
                _centerYPx = clamped.Y;
                ApplyPhysicalCenter(_centerXPx, _centerYPx);
            }
        }

        private void OrbShell_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isPressed) return;

            bool wasDragging = _isDragging;
            _isPressed = false;
            _isDragging = false;

            if (OrbShell.IsMouseCaptured)
            {
                OrbShell.ReleaseMouseCapture();
            }

            OrbShell.Cursor = Cursors.Hand;
            AnimateOrbScale(_isHovered ? 1.09 : 1.0, 240, true);
            AnimateHoverVisuals(_isHovered);

            if (wasDragging)
            {
                StopDragAura();
                Action<double, double> committed = PositionCommitted;
                if (committed != null)
                {
                    committed(_centerXPx, _centerYPx);
                }
            }
            else
            {
                Action clicked = OrbClicked;
                if (clicked != null)
                {
                    clicked();
                }
            }

            e.Handled = true;
        }

        private void OrbShell_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            e.Handled = false;
        }

        private void OrbContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                NativeMethods.SetForegroundWindow(hwnd);
            }

            bool expanded = QueryExpandedState != null ? QueryExpandedState() : _isExpanded;
            ToggleMenuItem.Header = expanded ? "Collapse Launcher" : "Open Launcher";

            bool autoStart = QueryAutostartState != null && QueryAutostartState();
            AutostartMenuItem.IsChecked = autoStart;
        }

        private void MenuToggle_Click(object sender, RoutedEventArgs e)
        {
            Action clicked = OrbClicked;
            if (clicked != null) clicked();
        }

        private void MenuAddApp_Click(object sender, RoutedEventArgs e)
        {
            Action handler = AddAppRequested;
            if (handler != null) handler();
        }

        private void MenuAutostart_Click(object sender, RoutedEventArgs e)
        {
            Action<bool> handler = AutostartToggled;
            if (handler != null) handler(AutostartMenuItem.IsChecked);
        }

        private void MenuResetPos_Click(object sender, RoutedEventArgs e)
        {
            Action handler = ResetPositionRequested;
            if (handler != null) handler();
        }

        private void MenuExit_Click(object sender, RoutedEventArgs e)
        {
            Action handler = ExitRequested;
            if (handler != null) handler();
        }
    }
}
