using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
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
        public const double WindowWidthDip = 88.0;
        public const double WindowHeightDip = 440.0;
        public const double OrbVisualDipSize = 52.0;
        public const double SatelliteVisualDipSize = 36.0;
        private const double DragThresholdPx = 5.0;

        private double _centerXPx;
        private double _centerYPx;
        private double _lastScaleFactor = 1.0;
        private double _runningAppsOffsetYDip = -98.0;
        private double _restartOffsetYDip = -54.0;
        private double _shutdownOffsetYDip = 54.0;
        private double _featuresOffsetYDip = 98.0;
        private bool _isPressed;
        private bool _isDragging;
        private bool _isExpanded;
        private bool _isHovered;
        private bool _isRunningAppsActive;
        private bool _isFeaturesActive;
        private Button _pressedSatelliteButton;

        private Point _mouseDownScreenPt;
        private Point _dragStartCenterPx;
        private EventHandler _glideHandler;

        public event Action OrbClicked;
        public event Action RunningAppsRequested;
        public event Action FeaturesRequested;
        public event Action<PowerActionKind> PowerActionRequested;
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
            double totalMs = Math.Max(160.0, durationMs);
            _glideHandler = delegate
            {
                double elapsed = (DateTime.UtcNow - startTime).TotalMilliseconds;
                double t = Math.Min(1.0, elapsed / totalMs);
                // Smooth quartic ease-in-out locked to DWM VSync
                double eased = t < 0.5
                    ? 8.0 * t * t * t * t
                    : 1.0 - Math.Pow(-2.0 * t + 2.0, 4.0) / 2.0;

                _centerXPx = startX + (target.X - startX) * eased;
                _centerYPx = startY + (target.Y - startY) * eased;
                ApplyPhysicalCenter(_centerXPx, _centerYPx);

                if (t >= 1.0)
                {
                    StopGlideAnimation();
                    AnimateOrbScale(_isHovered ? 1.08 : 1.0, 260, true);
                    PlayOrbPulseWave();
                }
            };
            AnimateOrbScale(1.09, 180, false);
            CompositionTarget.Rendering += _glideHandler;
        }

        private void StopGlideAnimation()
        {
            if (_glideHandler != null)
            {
                CompositionTarget.Rendering -= _glideHandler;
                _glideHandler = null;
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

        public bool ContainsInteractivePointPx(int screenPxX, int screenPxY)
        {
            double scale = _lastScaleFactor > 0 ? _lastScaleFactor : 1.0;
            double orbHalf = (OrbVisualDipSize * scale) / 2.0;
            if (screenPxX >= _centerXPx - orbHalf && screenPxX <= _centerXPx + orbHalf &&
                screenPxY >= _centerYPx - orbHalf && screenPxY <= _centerYPx + orbHalf)
            {
                return true;
            }

            if (_isExpanded)
            {
                double satHalf = ((SatelliteVisualDipSize + 4.0) * scale) / 2.0;
                double[] ys = new double[] { _runningAppsOffsetYDip, _restartOffsetYDip, _shutdownOffsetYDip, _featuresOffsetYDip };
                for (int i = 0; i < ys.Length; i++)
                {
                    double cy = _centerYPx + ys[i] * scale;
                    if (screenPxX >= _centerXPx - satHalf && screenPxX <= _centerXPx + satHalf &&
                        screenPxY >= cy - satHalf && screenPxY <= cy + satHalf)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void ComputeSatelliteOffsetsDip(
            out double runningAppsOffsetDip,
            out double restartOffsetDip,
            out double shutdownOffsetDip,
            out double featuresOffsetDip)
        {
            List<MonitorInfoModel> monitors = WindowPositioningService.GetAllMonitors();
            MonitorInfoModel mon = WindowPositioningService.FindMonitorForPoint(_centerXPx, _centerYPx, monitors);
            double scale = mon.ScaleFactor > 0 ? mon.ScaleFactor : 1.0;

            double availAboveDip = (_centerYPx - mon.WorkArea.Top) / scale;
            double availBelowDip = (mon.WorkArea.Bottom - _centerYPx) / scale;
            const double singleNeededDip = 54.0 + 18.0 + 4.0;
            const double doubleNeededDip = 98.0 + 18.0 + 4.0;
            const double tripleNeededDip = 142.0 + 18.0 + 4.0;
            const double quadNeededDip = 186.0 + 18.0 + 4.0;

            if (availAboveDip >= doubleNeededDip && availBelowDip >= doubleNeededDip)
            {
                runningAppsOffsetDip = -98.0;
                restartOffsetDip = -54.0;
                shutdownOffsetDip = 54.0;
                featuresOffsetDip = 98.0;
            }
            else if (availBelowDip < singleNeededDip && availAboveDip >= quadNeededDip)
            {
                runningAppsOffsetDip = -186.0;
                restartOffsetDip = -142.0;
                shutdownOffsetDip = -98.0;
                featuresOffsetDip = -54.0;
            }
            else if (availAboveDip < singleNeededDip && availBelowDip >= quadNeededDip)
            {
                runningAppsOffsetDip = 54.0;
                restartOffsetDip = 98.0;
                shutdownOffsetDip = 142.0;
                featuresOffsetDip = 186.0;
            }
            else if (availBelowDip < doubleNeededDip && availAboveDip >= tripleNeededDip)
            {
                runningAppsOffsetDip = -142.0;
                restartOffsetDip = -98.0;
                shutdownOffsetDip = -54.0;
                featuresOffsetDip = 54.0;
            }
            else if (availAboveDip < doubleNeededDip && availBelowDip >= tripleNeededDip)
            {
                runningAppsOffsetDip = -54.0;
                restartOffsetDip = 54.0;
                shutdownOffsetDip = 98.0;
                featuresOffsetDip = 142.0;
            }
            else
            {
                runningAppsOffsetDip = -98.0;
                restartOffsetDip = -54.0;
                shutdownOffsetDip = 54.0;
                featuresOffsetDip = 98.0;
            }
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
            EnsureTopmostNoActivate();
        }

        public void EnsureTopmostNoActivate()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                NativeMethods.SetWindowPos(
                    hwnd,
                    NativeMethods.HWND_TOPMOST,
                    0,
                    0,
                    0,
                    0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
            }
            Topmost = true;
        }

        public void SetExpandedState(bool expanded)
        {
            _isExpanded = expanded;

            QuarticEase easeOut = new QuarticEase { EasingMode = EasingMode.EaseOut };
            DoubleAnimation ringAnim = new DoubleAnimation
            {
                To = expanded ? 1.0 : 0.0,
                Duration = TimeSpan.FromMilliseconds(240),
                EasingFunction = easeOut
            };
            ActiveGlowRing.BeginAnimation(OpacityProperty, ringAnim);

            double targetAngle = expanded ? 45.0 : (_isHovered ? 12.0 : 0.0);
            DoubleAnimation rotAnim = new DoubleAnimation
            {
                To = targetAngle,
                Duration = TimeSpan.FromMilliseconds(300),
                EasingFunction = easeOut
            };
            GlyphRotate.BeginAnimation(RotateTransform.AngleProperty, rotAnim);

            AnimateSatellites(expanded);

            if (expanded)
            {
                PlayOrbPulseWave();
            }
        }

        public void SetRunningAppsActive(bool active)
        {
            _isRunningAppsActive = active;
            if (_isExpanded)
            {
                AnimateSatelliteHover(RunningAppsSatellite, active || RunningAppsSatellite.IsMouseOver);
            }
        }

        public void SetFeaturesActive(bool active)
        {
            _isFeaturesActive = active;
            if (_isExpanded)
            {
                AnimateSatelliteHover(FeaturesSatellite, active || FeaturesSatellite.IsMouseOver);
            }
        }

        private void AnimateSatellites(bool show)
        {
            if (show)
            {
                ComputeSatelliteOffsetsDip(
                    out _runningAppsOffsetYDip,
                    out _restartOffsetYDip,
                    out _shutdownOffsetYDip,
                    out _featuresOffsetYDip);

                AnimateSatelliteOpen(RunningAppsSatellite, RunningAppsScale, RunningAppsTranslate, _runningAppsOffsetYDip, 0);
                AnimateSatelliteOpen(RestartSatellite, RestartScale, RestartTranslate, _restartOffsetYDip, 24);
                AnimateSatelliteOpen(ShutdownSatellite, ShutdownScale, ShutdownTranslate, _shutdownOffsetYDip, 48);
                AnimateSatelliteOpen(FeaturesSatellite, FeaturesScale, FeaturesTranslate, _featuresOffsetYDip, 72);
                if (_isRunningAppsActive)
                {
                    AnimateSatelliteHover(RunningAppsSatellite, true);
                }
                if (_isFeaturesActive)
                {
                    AnimateSatelliteHover(FeaturesSatellite, true);
                }
            }
            else
            {
                _pressedSatelliteButton = null;
                _isRunningAppsActive = false;
                _isFeaturesActive = false;
                AnimateSatelliteClose(RunningAppsSatellite, RunningAppsScale, RunningAppsTranslate);
                AnimateSatelliteClose(RestartSatellite, RestartScale, RestartTranslate);
                AnimateSatelliteClose(ShutdownSatellite, ShutdownScale, ShutdownTranslate);
                AnimateSatelliteClose(FeaturesSatellite, FeaturesScale, FeaturesTranslate);
            }
        }

        private void AnimateSatelliteOpen(
            Control root,
            ScaleTransform scale,
            TranslateTransform translate,
            double targetY,
            int delayMs)
        {
            root.Visibility = Visibility.Visible;
            root.IsHitTestVisible = true;

            QuarticEase easeOut = new QuarticEase { EasingMode = EasingMode.EaseOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(270);
            TimeSpan fadeDur = TimeSpan.FromMilliseconds(210);
            TimeSpan delay = TimeSpan.FromMilliseconds(delayMs);

            root.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, fadeDur) { BeginTime = delay, EasingFunction = easeOut });
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.0, dur) { BeginTime = delay, EasingFunction = easeOut });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.0, dur) { BeginTime = delay, EasingFunction = easeOut });
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(targetY, dur) { BeginTime = delay, EasingFunction = easeOut });
        }

        private void AnimateSatelliteClose(Control root, ScaleTransform scale, TranslateTransform translate)
        {
            root.IsHitTestVisible = false;
            if (root.Visibility != Visibility.Visible) return;

            CubicEase easeInOut = new CubicEase { EasingMode = EasingMode.EaseInOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(185);

            DoubleAnimation fade = new DoubleAnimation(0.0, dur) { EasingFunction = easeInOut };
            fade.Completed += delegate
            {
                if (!_isExpanded)
                {
                    root.Visibility = Visibility.Collapsed;
                }
            };

            root.BeginAnimation(OpacityProperty, fade);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.62, dur) { EasingFunction = easeInOut });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.62, dur) { EasingFunction = easeInOut });
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0.0, dur) { EasingFunction = easeInOut });
        }

        private void PlayOrbPulseWave()
        {
            ClickPulseRing.BeginAnimation(OpacityProperty, null);
            ClickPulseScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            ClickPulseScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);

            ClickPulseRing.Opacity = 0.85;
            ClickPulseScale.ScaleX = 0.96;
            ClickPulseScale.ScaleY = 0.96;

            QuarticEase easeOut = new QuarticEase { EasingMode = EasingMode.EaseOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(420);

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
            _lastScaleFactor = effectiveScale;

            int windowHalfWidthPx = (int)Math.Round((WindowWidthDip * effectiveScale) / 2.0);
            int windowHalfHeightPx = (int)Math.Round((WindowHeightDip * effectiveScale) / 2.0);
            int leftPx = (int)Math.Round(centerXPx - windowHalfWidthPx);
            int topPx = (int)Math.Round(centerYPx - windowHalfHeightPx);

            WindowPositioningService.PositionWindowPhysical(this, leftPx, topPx, false);

            double postScale = WindowPositioningService.GetWindowScaleFactor(this);
            if (Math.Abs(postScale - effectiveScale) > 0.01)
            {
                _lastScaleFactor = postScale;
                int postHalfW = (int)Math.Round((WindowWidthDip * postScale) / 2.0);
                int postHalfH = (int)Math.Round((WindowHeightDip * postScale) / 2.0);
                WindowPositioningService.PositionWindowPhysical(
                    this,
                    (int)Math.Round(centerXPx - postHalfW),
                    (int)Math.Round(centerYPx - postHalfH),
                    false);
            }
        }

        private void AnimateOrbScale(double scale, int durationMs, bool useGentleDecel)
        {
            IEasingFunction ease = useGentleDecel
                ? (IEasingFunction)new QuarticEase { EasingMode = EasingMode.EaseOut }
                : new CubicEase { EasingMode = EasingMode.EaseOut };

            TimeSpan dur = TimeSpan.FromMilliseconds(durationMs);
            OrbScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale, dur) { EasingFunction = ease });
            OrbScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale, dur) { EasingFunction = ease });
        }

        private void AnimateHoverVisuals(bool hovered)
        {
            QuarticEase ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(hovered ? 240 : 220);

            HoverAuraRing.BeginAnimation(OpacityProperty, new DoubleAnimation(hovered ? 0.9 : 0.0, dur) { EasingFunction = ease });
            HoverAuraScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(hovered ? 1.06 : 0.85, dur) { EasingFunction = ease });
            HoverAuraScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(hovered ? 1.06 : 0.85, dur) { EasingFunction = ease });
            OrbHoverInnerGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(hovered ? 1.0 : 0.0, dur) { EasingFunction = ease });

            double glyphTargetScale = hovered ? 1.11 : 1.0;
            GlyphScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(glyphTargetScale, dur) { EasingFunction = ease });
            GlyphScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(glyphTargetScale, dur) { EasingFunction = ease });

            if (!_isExpanded)
            {
                GlyphRotate.BeginAnimation(
                    RotateTransform.AngleProperty,
                    new DoubleAnimation(hovered ? 12.0 : 0.0, TimeSpan.FromMilliseconds(260))
                    {
                        EasingFunction = ease
                    });
            }
        }

        private void OrbShell_MouseEnter(object sender, MouseEventArgs e)
        {
            _isHovered = true;
            if (!_isPressed)
            {
                AnimateOrbScale(1.08, 240, true);
                AnimateHoverVisuals(true);
            }
        }

        private void OrbShell_MouseLeave(object sender, MouseEventArgs e)
        {
            _isHovered = false;
            if (!_isPressed && !_isDragging)
            {
                AnimateOrbScale(1.0, 220, false);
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
                    AnimateOrbScale(1.10, 150, true);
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
            AnimateOrbScale(_isHovered ? 1.08 : 1.0, 240, true);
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

        private ScaleTransform GetSatelliteScaleTransform(Button button)
        {
            if (button == RunningAppsSatellite) return RunningAppsScale;
            if (button == RestartSatellite) return RestartScale;
            if (button == ShutdownSatellite) return ShutdownScale;
            if (button == FeaturesSatellite) return FeaturesScale;
            return null;
        }

        private void AnimateSatelliteHover(Button button, bool hovered)
        {
            ScaleTransform scale = GetSatelliteScaleTransform(button);
            if (scale == null) return;

            bool keepActive = hovered ||
                              (button == RunningAppsSatellite && _isRunningAppsActive) ||
                              (button == FeaturesSatellite && _isFeaturesActive);
            QuarticEase ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
            TimeSpan dur = TimeSpan.FromMilliseconds(keepActive ? 190 : 180);

            double s = hovered ? 1.12 : (keepActive ? 1.06 : 1.0);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(s, dur) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(s, dur) { EasingFunction = ease });

            if (button.Template != null)
            {
                UIElement glow = button.Template.FindName("PART_HoverGlow", button) as UIElement;
                UIElement rim = button.Template.FindName("PART_HoverRim", button) as UIElement;
                if (glow != null) glow.BeginAnimation(OpacityProperty, new DoubleAnimation(keepActive ? 1.0 : 0.0, dur) { EasingFunction = ease });
                if (rim != null) rim.BeginAnimation(OpacityProperty, new DoubleAnimation(keepActive ? 1.0 : 0.0, dur) { EasingFunction = ease });
            }
        }

        private void Satellite_MouseEnter(object sender, MouseEventArgs e)
        {
            Button btn = sender as Button;
            if (!_isExpanded || btn == null || _pressedSatelliteButton == btn) return;
            AnimateSatelliteHover(btn, true);
        }

        private void Satellite_MouseLeave(object sender, MouseEventArgs e)
        {
            Button btn = sender as Button;
            if (_pressedSatelliteButton == btn) _pressedSatelliteButton = null;
            if (!_isExpanded || btn == null) return;
            AnimateSatelliteHover(btn, false);
        }

        private void Satellite_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Button btn = sender as Button;
            ScaleTransform scale = GetSatelliteScaleTransform(btn);
            if (!_isExpanded || btn == null || scale == null) return;

            _pressedSatelliteButton = btn;
            CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.90, TimeSpan.FromMilliseconds(80)) { EasingFunction = ease });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.90, TimeSpan.FromMilliseconds(80)) { EasingFunction = ease });
        }

        private void Satellite_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            Button btn = sender as Button;
            if (btn == null || _pressedSatelliteButton != btn) return;
            _pressedSatelliteButton = null;
            AnimateSatelliteHover(btn, btn.IsMouseOver);
        }

        private void Satellite_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (!_isExpanded || btn == null) return;
            e.Handled = true;

            string tag = btn.Tag as string;
            if (string.Equals(tag, "RunningApps", StringComparison.OrdinalIgnoreCase))
            {
                Action handler = RunningAppsRequested;
                if (handler != null) handler();
            }
            else if (string.Equals(tag, "Features", StringComparison.OrdinalIgnoreCase))
            {
                Action handler = FeaturesRequested;
                if (handler != null) handler();
            }
            else if (string.Equals(tag, "Restart", StringComparison.OrdinalIgnoreCase))
            {
                Action<PowerActionKind> handler = PowerActionRequested;
                if (handler != null) handler(PowerActionKind.Restart);
            }
            else if (string.Equals(tag, "Shutdown", StringComparison.OrdinalIgnoreCase))
            {
                Action<PowerActionKind> handler = PowerActionRequested;
                if (handler != null) handler(PowerActionKind.Shutdown);
            }
        }
    }
}
