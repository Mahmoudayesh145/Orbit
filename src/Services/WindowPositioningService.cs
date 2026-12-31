using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using OrbitLauncher.Interop;

namespace OrbitLauncher.Services
{
    public struct PixelRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public PixelRect(int left, int top, int right, int bottom)
        {
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }

        public int Width { get { return Math.Max(0, Right - Left); } }
        public int Height { get { return Math.Max(0, Bottom - Top); } }

        public bool Contains(double x, double y)
        {
            return x >= Left && x <= Right && y >= Top && y <= Bottom;
        }

        public bool Intersects(PixelRect other)
        {
            return Left < other.Right && Right > other.Left && Top < other.Bottom && Bottom > other.Top;
        }
    }

    public class MonitorInfoModel
    {
        public PixelRect Bounds { get; set; }
        public PixelRect WorkArea { get; set; }
        public uint Dpi { get; set; }
        public bool IsPrimary { get; set; }
        public string DeviceName { get; set; }

        public double ScaleFactor
        {
            get { return (Dpi > 0 ? Dpi : 96u) / 96.0; }
        }
    }

    public class PanelPlacementResult
    {
        public int VisualLeftPx { get; set; }
        public int VisualTopPx { get; set; }
        public double TransformOriginX { get; set; }
        public double TransformOriginY { get; set; }
        public double SlideOffsetXPx { get; set; }
        public double SlideOffsetYPx { get; set; }
        public double MonitorScaleFactor { get; set; }
    }

    /// <summary>
    /// Handles multi-monitor display enumeration, per-monitor DPI conversion,
    /// floating orb clamping across displays, and smart non-overlapping panel placement.
    /// </summary>
    public static class WindowPositioningService
    {
        public static List<MonitorInfoModel> GetAllMonitors()
        {
            List<MonitorInfoModel> monitors = new List<MonitorInfoModel>();

            NativeMethods.EnumDisplayMonitors(
                IntPtr.Zero,
                IntPtr.Zero,
                delegate(IntPtr hMonitor, IntPtr hdc, ref NativeMethods.RECT rect, IntPtr data)
                {
                    NativeMethods.MONITORINFOEX mi = new NativeMethods.MONITORINFOEX();
                    mi.cbSize = Marshal.SizeOf(typeof(NativeMethods.MONITORINFOEX));
                    if (NativeMethods.GetMonitorInfo(hMonitor, ref mi))
                    {
                        MonitorInfoModel model = new MonitorInfoModel
                        {
                            Bounds = new PixelRect(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom),
                            WorkArea = new PixelRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom),
                            IsPrimary = (mi.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) != 0,
                            DeviceName = mi.szDevice ?? string.Empty,
                            Dpi = NativeMethods.QueryMonitorDpi(hMonitor)
                        };
                        monitors.Add(model);
                    }
                    return true;
                },
                IntPtr.Zero);

            if (monitors.Count == 0)
            {
                monitors.Add(new MonitorInfoModel
                {
                    Bounds = new PixelRect(0, 0, 1920, 1080),
                    WorkArea = new PixelRect(0, 0, 1920, 1040),
                    IsPrimary = true,
                    Dpi = 96,
                    DeviceName = "DEFAULT"
                });
            }

            return monitors;
        }

        public static MonitorInfoModel FindMonitorForPoint(double xPx, double yPx, IList<MonitorInfoModel> monitors)
        {
            if (monitors == null || monitors.Count == 0)
            {
                return new MonitorInfoModel
                {
                    Bounds = new PixelRect(0, 0, 1920, 1080),
                    WorkArea = new PixelRect(0, 0, 1920, 1040),
                    IsPrimary = true,
                    Dpi = 96
                };
            }

            for (int i = 0; i < monitors.Count; i++)
            {
                if (monitors[i].Bounds.Contains(xPx, yPx))
                {
                    return monitors[i];
                }
            }

            // If point is outside all current monitors (e.g. unplugged secondary screen),
            // find nearest monitor by clamped Euclidean distance.
            MonitorInfoModel nearest = monitors[0];
            double bestDistSq = double.MaxValue;
            for (int i = 0; i < monitors.Count; i++)
            {
                PixelRect b = monitors[i].WorkArea;
                double cx = Clamp(xPx, b.Left, b.Right);
                double cy = Clamp(yPx, b.Top, b.Bottom);
                double dx = xPx - cx;
                double dy = yPx - cy;
                double distSq = dx * dx + dy * dy;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    nearest = monitors[i];
                }
            }

            return nearest;
        }

        public static MonitorInfoModel GetPrimaryMonitor(IList<MonitorInfoModel> monitors)
        {
            if (monitors != null)
            {
                for (int i = 0; i < monitors.Count; i++)
                {
                    if (monitors[i].IsPrimary) return monitors[i];
                }
                if (monitors.Count > 0) return monitors[0];
            }
            return FindMonitorForPoint(0, 0, monitors);
        }

        public static Point GetDefaultOrbCenterPx(double orbVisualDip, IList<MonitorInfoModel> monitors)
        {
            MonitorInfoModel primary = GetPrimaryMonitor(monitors);
            double scale = primary.ScaleFactor;
            double radiusPx = (orbVisualDip * scale) / 2.0;
            double marginPx = 28.0 * scale;

            double centerX = primary.WorkArea.Right - radiusPx - marginPx;
            double centerY = primary.WorkArea.Bottom - radiusPx - marginPx;
            return ClampOrbCenterPx(centerX, centerY, orbVisualDip, monitors);
        }

        /// <summary>
        /// Clamps the floating orb's visual center within the work area of the monitor
        /// containing (or closest to) the desired point, ensuring the orb always stays reachable.
        /// </summary>
        public static Point ClampOrbCenterPx(double desiredCenterX, double desiredCenterY, double orbVisualDip, IList<MonitorInfoModel> monitors)
        {
            MonitorInfoModel target = FindMonitorForPoint(desiredCenterX, desiredCenterY, monitors);
            double scale = target.ScaleFactor;
            double radiusPx = (orbVisualDip * scale) / 2.0;
            double edgePaddingPx = 6.0 * scale;

            double minX = target.WorkArea.Left + radiusPx + edgePaddingPx;
            double maxX = target.WorkArea.Right - radiusPx - edgePaddingPx;
            double minY = target.WorkArea.Top + radiusPx + edgePaddingPx;
            double maxY = target.WorkArea.Bottom - radiusPx - edgePaddingPx;

            if (maxX < minX) maxX = minX = (target.WorkArea.Left + target.WorkArea.Right) / 2.0;
            if (maxY < minY) maxY = minY = (target.WorkArea.Top + target.WorkArea.Bottom) / 2.0;

            return new Point(Clamp(desiredCenterX, minX, maxX), Clamp(desiredCenterY, minY, maxY));
        }

        /// <summary>
        /// Calculates the optimal screen position for the expandable panel adjacent to the floating orb,
        /// keeping it fully inside the monitor's work area and non-overlapping with the orb whenever possible.
        /// </summary>
        public static PanelPlacementResult ComputePanelPlacement(
            PixelRect orbVisualRectPx,
            double panelVisualWidthDip,
            double panelVisualHeightDip,
            IList<MonitorInfoModel> monitors)
        {
            double orbCenterX = (orbVisualRectPx.Left + orbVisualRectPx.Right) / 2.0;
            double orbCenterY = (orbVisualRectPx.Top + orbVisualRectPx.Bottom) / 2.0;
            MonitorInfoModel monitor = FindMonitorForPoint(orbCenterX, orbCenterY, monitors);

            double scale = monitor.ScaleFactor;
            int panelW = (int)Math.Round(panelVisualWidthDip * scale);
            int panelH = (int)Math.Round(panelVisualHeightDip * scale);
            int gap = (int)Math.Round(12.0 * scale);
            int margin = (int)Math.Round(10.0 * scale);

            PixelRect work = monitor.WorkArea;

            int availRight = work.Right - margin - (orbVisualRectPx.Right + gap);
            int availLeft = (orbVisualRectPx.Left - gap) - (work.Left + margin);
            int availBottom = work.Bottom - margin - (orbVisualRectPx.Bottom + gap);
            int availTop = (orbVisualRectPx.Top - gap) - (work.Top + margin);

            int left;
            int top;
            double originX;
            double originY;
            double slideX = 0;
            double slideY = 0;

            bool fitsRight = availRight >= panelW;
            bool fitsLeft = availLeft >= panelW;

            if (fitsRight || fitsLeft)
            {
                // Prefer the side with more room, or right by default if orb is on the left half.
                bool placeRight = fitsRight && (!fitsLeft || (orbCenterX <= (work.Left + work.Right) / 2.0));
                if (placeRight)
                {
                    left = orbVisualRectPx.Right + gap;
                    originX = 0.0;
                    slideX = -10.0;
                }
                else
                {
                    left = orbVisualRectPx.Left - gap - panelW;
                    originX = 1.0;
                    slideX = 10.0;
                }

                // Vertical alignment: bloom upward when orb is in lower half, downward when in upper half.
                bool lowerHalf = orbCenterY > (work.Top + work.Bottom) / 2.0;
                if (lowerHalf)
                {
                    top = orbVisualRectPx.Bottom - panelH;
                    originY = 1.0;
                }
                else
                {
                    top = orbVisualRectPx.Top;
                    originY = 0.0;
                }

                top = (int)Clamp(top, work.Top + margin, Math.Max(work.Top + margin, work.Bottom - margin - panelH));
                // Recompute originY relative to where orb center actually sits beside the clamped panel.
                if (panelH > 0)
                {
                    originY = Clamp((orbCenterY - top) / panelH, 0.05, 0.95);
                }
            }
            else
            {
                // Narrow screen / large panel: stack cleanly above or below the orb without overlapping it.
                bool placeAbove = availTop >= panelH || availTop >= availBottom;
                if (placeAbove)
                {
                    top = orbVisualRectPx.Top - gap - panelH;
                    originY = 1.0;
                    slideY = 10.0;
                }
                else
                {
                    top = orbVisualRectPx.Bottom + gap;
                    originY = 0.0;
                    slideY = -10.0;
                }

                left = (int)Math.Round(orbCenterX - panelW / 2.0);
                left = (int)Clamp(left, work.Left + margin, Math.Max(work.Left + margin, work.Right - margin - panelW));
                top = (int)Clamp(top, work.Top + margin, Math.Max(work.Top + margin, work.Bottom - margin - panelH));
                originX = panelW > 0 ? Clamp((orbCenterX - left) / panelW, 0.05, 0.95) : 0.5;
            }

            return new PanelPlacementResult
            {
                VisualLeftPx = left,
                VisualTopPx = top,
                TransformOriginX = originX,
                TransformOriginY = originY,
                SlideOffsetXPx = slideX,
                SlideOffsetYPx = slideY,
                MonitorScaleFactor = scale
            };
        }

        public static void PositionWindowPhysical(Window window, int windowLeftPx, int windowTopPx, bool activate)
        {
            if (window == null) return;
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            uint flags = NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER;
            if (!activate)
            {
                flags |= NativeMethods.SWP_NOACTIVATE;
            }
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, windowLeftPx, windowTopPx, 0, 0, flags);
        }

        public static PixelRect GetWindowPhysicalRect(Window window)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return new PixelRect();
            NativeMethods.RECT r;
            if (NativeMethods.GetWindowRect(hwnd, out r))
            {
                return new PixelRect(r.Left, r.Top, r.Right, r.Bottom);
            }
            return new PixelRect();
        }

        public static double GetWindowScaleFactor(Window window)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                try
                {
                    uint dpi = NativeMethods.GetDpiForWindow(hwnd);
                    if (dpi > 0) return dpi / 96.0;
                }
                catch
                {
                    // Fallback below
                }
            }

            PresentationSource src = PresentationSource.FromVisual(window);
            if (src != null && src.CompositionTarget != null)
            {
                return src.CompositionTarget.TransformToDevice.M11;
            }
            return 1.0;
        }

        public static Point GetPhysicalCursorPos()
        {
            NativeMethods.POINT pt;
            if (NativeMethods.GetCursorPos(out pt))
            {
                return new Point(pt.X, pt.Y);
            }
            return new Point(0, 0);
        }

        private static double Clamp(double val, double min, double max)
        {
            if (max < min) return min;
            if (val < min) return min;
            if (val > max) return max;
            return val;
        }
    }
}
