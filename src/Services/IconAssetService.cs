using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OrbitLauncher.Services
{
    /// <summary>
    /// Generates crisp programmatic fallback app icons and the Windows system tray icon.
    /// </summary>
    public static class IconAssetService
    {
        private static BitmapSource _fallbackAppIcon;
        private static BitmapSource _webLinkIcon;

        public static BitmapSource GetWebLinkIcon()
        {
            if (_webLinkIcon != null) return _webLinkIcon;

            const int size = 64;
            DrawingVisual visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                System.Windows.Media.LinearGradientBrush bg = new System.Windows.Media.LinearGradientBrush(
                    System.Windows.Media.Color.FromRgb(34, 42, 54),
                    System.Windows.Media.Color.FromRgb(20, 24, 32),
                    45);
                System.Windows.Media.Pen borderPen = new System.Windows.Media.Pen(
                    new SolidColorBrush(System.Windows.Media.Color.FromArgb(120, 137, 207, 240)), 1.5);
                dc.DrawRoundedRectangle(bg, borderPen, new Rect(4, 4, 56, 56), 16, 16);

                System.Windows.Media.Pen globePen = new System.Windows.Media.Pen(
                    new SolidColorBrush(System.Windows.Media.Color.FromRgb(137, 207, 240)), 2.2);
                dc.DrawEllipse(null, globePen, new System.Windows.Point(32, 32), 16, 16);
                dc.DrawEllipse(null, globePen, new System.Windows.Point(32, 32), 7.5, 16);
                dc.DrawLine(globePen, new System.Windows.Point(16, 32), new System.Windows.Point(48, 32));
            }

            RenderTargetBitmap rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            _webLinkIcon = rtb;
            return _webLinkIcon;
        }

        public static BitmapSource GetFallbackAppIcon()
        {
            if (_fallbackAppIcon != null) return _fallbackAppIcon;

            const int size = 64;
            DrawingVisual visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                System.Windows.Media.LinearGradientBrush bg = new System.Windows.Media.LinearGradientBrush(
                    System.Windows.Media.Color.FromRgb(38, 44, 54),
                    System.Windows.Media.Color.FromRgb(21, 24, 31),
                    45);
                System.Windows.Media.Pen borderPen = new System.Windows.Media.Pen(
                    new SolidColorBrush(System.Windows.Media.Color.FromArgb(90, 181, 226, 250)), 1.5);
                dc.DrawRoundedRectangle(bg, borderPen, new Rect(4, 4, 56, 56), 14, 14);

                System.Windows.Media.Brush glyph = new SolidColorBrush(System.Windows.Media.Color.FromRgb(232, 240, 248));
                dc.DrawRoundedRectangle(glyph, null, new Rect(18, 18, 12, 12), 3, 3);
                dc.DrawRoundedRectangle(glyph, null, new Rect(34, 18, 12, 12), 3, 3);
                dc.DrawRoundedRectangle(glyph, null, new Rect(18, 34, 12, 12), 3, 3);
                dc.DrawRoundedRectangle(new SolidColorBrush(System.Windows.Media.Color.FromRgb(137, 207, 240)), null, new Rect(34, 34, 12, 12), 6, 6);
            }

            RenderTargetBitmap rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            _fallbackAppIcon = rtb;
            return _fallbackAppIcon;
        }

        public static Icon CreateTrayIcon()
        {
            const int size = 32;
            using (Bitmap bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(System.Drawing.Color.Transparent);

                using (GraphicsPath bgPath = new GraphicsPath())
                {
                    bgPath.AddEllipse(2, 2, size - 4, size - 4);
                    using (System.Drawing.Drawing2D.LinearGradientBrush bgBrush = new System.Drawing.Drawing2D.LinearGradientBrush(
                        new Rectangle(0, 0, size, size),
                        System.Drawing.Color.FromArgb(255, 30, 34, 42),
                        System.Drawing.Color.FromArgb(255, 15, 18, 23),
                        45f))
                    {
                        g.FillPath(bgBrush, bgPath);
                    }
                    using (System.Drawing.Pen ringPen = new System.Drawing.Pen(System.Drawing.Color.FromArgb(215, 165, 214, 244), 1.8f))
                    {
                        g.DrawEllipse(ringPen, 3f, 3f, size - 6f, size - 6f);
                    }
                }

                // 2x2 minimalist launcher dots
                using (SolidBrush dotBrush = new SolidBrush(System.Drawing.Color.FromArgb(245, 240, 245, 250)))
                using (SolidBrush accentBrush = new SolidBrush(System.Drawing.Color.FromArgb(255, 137, 207, 240)))
                {
                    g.FillEllipse(dotBrush, 9.5f, 9.5f, 5.2f, 5.2f);
                    g.FillEllipse(dotBrush, 17.3f, 9.5f, 5.2f, 5.2f);
                    g.FillEllipse(dotBrush, 9.5f, 17.3f, 5.2f, 5.2f);
                    g.FillEllipse(accentBrush, 17.3f, 17.3f, 5.2f, 5.2f);
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    OrbitLauncher.Interop.NativeMethods.DestroyIcon(hIcon);
                }
            }
        }
    }
}
