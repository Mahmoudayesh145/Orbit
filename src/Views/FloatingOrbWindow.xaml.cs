using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
        public const double WindowDipSize = 84.0;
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

            // Apply initial physical position once HWND exists.
            ApplyPhysicalCenter(_centerXPx, _centerYPx);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                // Keep the orb completely non-activating so dragging/clicking never steals focus
                // from the user's current foreground app or causes premature panel deactivation.
                handled = true;
                return new IntPtr(NativeMethods.MA_NOACTIVATE);
            }

            if (msg == NativeMethods.WM_DPICHANGED)
            {
                // Keep visual center locked when crossing mixed-DPI monitor boundaries.
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    ApplyPhysicalCenter(_centerXPx, _centerYPx);
                }));
            }

            return IntPtr.Zero;
        }

        public void SetCenterPositionPx(double centerXPx, double centerYPx)
        {
            List<MonitorInfoModel> monitors = WindowPositioningService.GetAllMonitors();
            Point clamped = WindowPositioningService.ClampOrbCenterPx(centerXPx, centerYPx, OrbVisualDipSize, monitors);
            _centerXPx = clamped.X;
            _centerYPx = clamped.Y;
            ApplyPhysicalCenter(_centerXPx, _centerYPx);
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
                Duration = TimeSpan.FromMilliseconds(180),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            ActiveGlowRing.BeginAnimation(OpacityProperty, ringAnim);

            DoubleAnimation rotAnim = new DoubleAnimation
            {
                To = expanded ? 45.0 : 0.0,
                Duration = TimeSpan.FromMilliseconds(220),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            GlyphRotate.BeginAnimation(RotateTransform.AngleProperty, rotAnim);
        }

        private void ApplyPhysicalCenter(double centerXPx, double centerYPx)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            List<MonitorInfoModel> monitors = WindowPositioningService.GetAllMonitors();
            MonitorInfoModel mon = WindowPositioningService.FindMonitorForPoint(centerXPx, centerYPx, monitors);
            double targetScale = mon.ScaleFactor;

            // Use the current HWND scale or target monitor scale to convert window size to physical pixels.
            double currentScale = WindowPositioningService.GetWindowScaleFactor(this);
            double effectiveScale = currentScale > 0 ? currentScale : targetScale;

            int windowHalfPx = (int)Math.Round((WindowDipSize * effectiveScale) / 2.0);
            int leftPx = (int)Math.Round(centerXPx - windowHalfPx);
            int topPx = (int)Math.Round(centerYPx - windowHalfPx);

            WindowPositioningService.PositionWindowPhysical(this, leftPx, topPx, false);

            // If window crossed into a monitor with a different DPI, re-align once WPF adjusts its scale.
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

        private void AnimateOrbScale(double scale, int durationMs)
        {
            CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            DoubleAnimation ax = new DoubleAnimation(scale, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease };
            DoubleAnimation ay = new DoubleAnimation(scale, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease };
            OrbScale.BeginAnimation(ScaleTransform.ScaleXProperty, ax);
            OrbScale.BeginAnimation(ScaleTransform.ScaleYProperty, ay);
        }

        private void OrbShell_MouseEnter(object sender, MouseEventArgs e)
        {
            _isHovered = true;
            if (!_isPressed)
            {
                AnimateOrbScale(1.06, 150);
            }
        }

        private void OrbShell_MouseLeave(object sender, MouseEventArgs e)
        {
            _isHovered = false;
            if (!_isPressed && !_isDragging)
            {
                AnimateOrbScale(1.0, 160);
            }
        }

        private void OrbShell_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isPressed = true;
            _isDragging = false;
            _mouseDownScreenPt = WindowPositioningService.GetPhysicalCursorPos();
            _dragStartCenterPx = new Point(_centerXPx, _centerYPx);

            OrbShell.CaptureMouse();
            AnimateOrbScale(0.93, 85);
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
                    AnimateOrbScale(1.07, 110);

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
            AnimateOrbScale(_isHovered ? 1.06 : 1.0, 140);

            if (wasDragging)
            {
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
            // Let ContextMenu open natively without triggering drag/click.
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
