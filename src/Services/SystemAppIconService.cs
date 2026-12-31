using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OrbitLauncher.Interop;
using OrbitLauncher.Models;

namespace OrbitLauncher.Services
{
    /// <summary>
    /// Generates vibrant, high-resolution (96x96) modern vector icons for monochrome Windows UWP/System
    /// applications (Settings, Calculator, Calendar, Camera, etc.) and loads custom user image icons.
    /// </summary>
    public static class SystemAppIconService
    {
        private static readonly Dictionary<string, BitmapSource> _presetCache =
            new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        private static readonly object _cacheLock = new object();

        public static readonly KeyValuePair<string, string>[] BuiltInPresets = new KeyValuePair<string, string>[]
        {
            new KeyValuePair<string, string>("settings", "Settings"),
            new KeyValuePair<string, string>("calculator", "Calculator"),
            new KeyValuePair<string, string>("calendar", "Calendar"),
            new KeyValuePair<string, string>("camera", "Camera"),
            new KeyValuePair<string, string>("clock", "Clock & Alarms"),
            new KeyValuePair<string, string>("photos", "Photos"),
            new KeyValuePair<string, string>("mail", "Mail"),
            new KeyValuePair<string, string>("weather", "Weather"),
            new KeyValuePair<string, string>("store", "Microsoft Store"),
            new KeyValuePair<string, string>("recorder", "Voice Recorder"),
            new KeyValuePair<string, string>("snip", "Snip & Sketch")
        };

        public static string MatchPresetKey(AppEntry entry)
        {
            if (entry == null) return null;
            return MatchPresetKey(entry.SourcePath, entry.Name);
        }

        public static string MatchPresetKey(string sourceOrAppId, string displayName)
        {
            string s = sourceOrAppId ?? string.Empty;
            string n = displayName ?? string.Empty;

            if (ContainsIgnoreCase(s, "immersivecontrolpanel")) return "settings";
            if (ContainsIgnoreCase(s, "WindowsCalculator")) return "calculator";
            if (ContainsIgnoreCase(s, "windowslive.calendar")) return "calendar";
            if (ContainsIgnoreCase(s, "WindowsCamera")) return "camera";
            if (ContainsIgnoreCase(s, "WindowsAlarms")) return "clock";
            if (ContainsIgnoreCase(s, "Windows.Photos")) return "photos";
            if (ContainsIgnoreCase(s, "windowslive.mail")) return "mail";
            if (ContainsIgnoreCase(s, "BingWeather")) return "weather";
            if (ContainsIgnoreCase(s, "WindowsStore")) return "store";
            if (ContainsIgnoreCase(s, "WindowsSoundRecorder")) return "recorder";
            if (ContainsIgnoreCase(s, "ScreenSketch")) return "snip";

            // Fallback name match only for known shell:AppsFolder UWP apps
            if (ShellLinkResolver.IsShellAppPath(s))
            {
                if (string.Equals(n, "Settings", StringComparison.OrdinalIgnoreCase)) return "settings";
                if (string.Equals(n, "Calculator", StringComparison.OrdinalIgnoreCase)) return "calculator";
                if (string.Equals(n, "Calendar", StringComparison.OrdinalIgnoreCase)) return "calendar";
                if (string.Equals(n, "Camera", StringComparison.OrdinalIgnoreCase)) return "camera";
                if (string.Equals(n, "Clock", StringComparison.OrdinalIgnoreCase)) return "clock";
                if (string.Equals(n, "Photos", StringComparison.OrdinalIgnoreCase)) return "photos";
                if (string.Equals(n, "Mail", StringComparison.OrdinalIgnoreCase)) return "mail";
                if (string.Equals(n, "Weather", StringComparison.OrdinalIgnoreCase)) return "weather";
                if (string.Equals(n, "Microsoft Store", StringComparison.OrdinalIgnoreCase)) return "store";
                if (string.Equals(n, "Voice Recorder", StringComparison.OrdinalIgnoreCase)) return "recorder";
                if (string.Equals(n, "Snip & Sketch", StringComparison.OrdinalIgnoreCase)) return "snip";
            }

            return null;
        }

        public static BitmapSource TryCreateModernIcon(string sourceOrAppId, string displayName)
        {
            string key = MatchPresetKey(sourceOrAppId, displayName);
            if (string.IsNullOrEmpty(key)) return null;
            return GetPresetIcon(key);
        }

        public static BitmapSource GetPresetIcon(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;

            lock (_cacheLock)
            {
                BitmapSource cached;
                if (_presetCache.TryGetValue(key, out cached))
                {
                    return cached;
                }

                BitmapSource rendered = RenderPreset(key.ToLowerInvariant());
                if (rendered != null)
                {
                    _presetCache[key] = rendered;
                }
                return rendered;
            }
        }

        public static BitmapSource LoadCustomImageFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return null;
            }

            string ext = Path.GetExtension(filePath);
            if (string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase))
            {
                return ShellLinkResolver.ExtractIcon(filePath, string.Empty, 96);
            }

            try
            {
                BitmapImage src = new BitmapImage();
                src.BeginInit();
                src.CacheOption = BitmapCacheOption.OnLoad;
                src.UriSource = new Uri(filePath, UriKind.Absolute);
                src.EndInit();
                src.Freeze();

                const int target = 96;
                DrawingVisual dv = new DrawingVisual();
                using (DrawingContext dc = dv.RenderOpen())
                {
                    double scale = Math.Min((double)target / src.PixelWidth, (double)target / src.PixelHeight);
                    double w = src.PixelWidth * scale;
                    double h = src.PixelHeight * scale;
                    double x = (target - w) / 2.0;
                    double y = (target - h) / 2.0;
                    RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
                    dc.DrawImage(src, new Rect(x, y, w, h));
                }

                RenderTargetBitmap rtb = new RenderTargetBitmap(target, target, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Freeze();
                return rtb;
            }
            catch
            {
                return ShellLinkResolver.ExtractIcon(filePath, string.Empty, 96);
            }
        }

        private static bool ContainsIgnoreCase(string text, string pattern)
        {
            return !string.IsNullOrEmpty(text) && text.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static BitmapSource RenderPreset(string key)
        {
            const int size = 96;
            DrawingVisual visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                if (key == "settings") DrawSettings(dc);
                else if (key == "calculator") DrawCalculator(dc);
                else if (key == "calendar") DrawCalendar(dc);
                else if (key == "camera") DrawCamera(dc);
                else if (key == "clock") DrawClock(dc);
                else if (key == "photos") DrawPhotos(dc);
                else if (key == "mail") DrawMail(dc);
                else if (key == "weather") DrawWeather(dc);
                else if (key == "store") DrawStore(dc);
                else if (key == "recorder") DrawRecorder(dc);
                else if (key == "snip") DrawSnip(dc);
                else return null;
            }

            RenderTargetBitmap rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }

        private static void DrawSquircleBase(DrawingContext dc, Color topColor, Color bottomColor, Color rimColor)
        {
            LinearGradientBrush bg = new LinearGradientBrush(topColor, bottomColor, 90);
            Pen rim = new Pen(new SolidColorBrush(rimColor), 2.0);
            dc.DrawRoundedRectangle(bg, rim, new Rect(6, 6, 84, 84), 22, 22);

            // Top glass specular shine
            LinearGradientBrush sheen = new LinearGradientBrush(
                Color.FromArgb(72, 255, 255, 255),
                Color.FromArgb(0, 255, 255, 255),
                90);
            dc.DrawRoundedRectangle(sheen, null, new Rect(8, 8, 80, 34), 19, 19);
        }

        private static void DrawSettings(DrawingContext dc)
        {
            DrawSquircleBase(dc, Color.FromRgb(56, 70, 110), Color.FromRgb(26, 33, 54), Color.FromArgb(145, 130, 165, 255));

            // 8 gear teeth rotated evenly around (48, 48)
            LinearGradientBrush gearBrush = new LinearGradientBrush(
                Color.FromRgb(242, 246, 255),
                Color.FromRgb(168, 184, 214),
                90);

            for (int i = 0; i < 8; i++)
            {
                dc.PushTransform(new RotateTransform(i * 45.0, 48, 48));
                dc.DrawRoundedRectangle(gearBrush, null, new Rect(42, 19, 12, 16), 3.5, 3.5);
                dc.Pop();
            }

            // Gear main ring
            dc.DrawEllipse(gearBrush, new Pen(new SolidColorBrush(Color.FromArgb(90, 15, 23, 42)), 1.5), new Point(48, 48), 21, 21);

            // Dark inner recess
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(26, 33, 54)), null, new Point(48, 48), 11, 11);

            // Glowing indigo-cyan core
            LinearGradientBrush core = new LinearGradientBrush(Color.FromRgb(139, 155, 255), Color.FromRgb(92, 225, 230), 45);
            dc.DrawEllipse(core, null, new Point(48, 48), 6.5, 6.5);
        }

        private static void DrawCalculator(DrawingContext dc)
        {
            DrawSquircleBase(dc, Color.FromRgb(48, 54, 72), Color.FromRgb(22, 26, 36), Color.FromArgb(130, 155, 175, 220));

            // LCD screen header
            LinearGradientBrush lcd = new LinearGradientBrush(Color.FromRgb(22, 38, 58), Color.FromRgb(14, 24, 38), 90);
            dc.DrawRoundedRectangle(lcd, new Pen(new SolidColorBrush(Color.FromArgb(80, 92, 225, 230)), 1.2), new Rect(18, 17, 60, 18), 6, 6);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(92, 225, 230)), null, new Rect(52, 23, 18, 5), 2.5, 2.5);

            Brush keyFill = new SolidColorBrush(Color.FromRgb(64, 73, 96));
            Brush symBrush = new SolidColorBrush(Color.FromRgb(236, 242, 255));
            Pen symPen = new Pen(symBrush, 3.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

            // '+' key (top-left)
            dc.DrawRoundedRectangle(keyFill, null, new Rect(18, 41, 27, 17), 5.5, 5.5);
            dc.DrawLine(symPen, new Point(31.5, 45.5), new Point(31.5, 53.5));
            dc.DrawLine(symPen, new Point(27.5, 49.5), new Point(35.5, 49.5));

            // '-' key (top-right)
            dc.DrawRoundedRectangle(keyFill, null, new Rect(51, 41, 27, 17), 5.5, 5.5);
            dc.DrawLine(symPen, new Point(60.5, 49.5), new Point(68.5, 49.5));

            // 'x' key (bottom-left)
            dc.DrawRoundedRectangle(keyFill, null, new Rect(18, 63, 27, 17), 5.5, 5.5);
            dc.DrawLine(symPen, new Point(28, 68), new Point(35, 75));
            dc.DrawLine(symPen, new Point(35, 68), new Point(28, 75));

            // Vibrant orange '=' accent key (bottom-right)
            LinearGradientBrush eqFill = new LinearGradientBrush(Color.FromRgb(255, 168, 60), Color.FromRgb(245, 102, 36), 90);
            dc.DrawRoundedRectangle(eqFill, null, new Rect(51, 63, 27, 17), 5.5, 5.5);
            Pen eqPen = new Pen(Brushes.White, 2.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(eqPen, new Point(60, 69), new Point(69, 69));
            dc.DrawLine(eqPen, new Point(60, 74), new Point(69, 74));
        }

        private static void DrawCalendar(DrawingContext dc)
        {
            // White card body
            DrawSquircleBase(dc, Color.FromRgb(248, 250, 255), Color.FromRgb(218, 226, 240), Color.FromArgb(140, 255, 255, 255));

            // Crimson-coral header band clipped neatly inside rounded top
            RectangleGeometry topClip = new RectangleGeometry(new Rect(6, 6, 84, 30), 20, 20);
            dc.PushClip(topClip);
            LinearGradientBrush headerBrush = new LinearGradientBrush(Color.FromRgb(255, 94, 98), Color.FromRgb(220, 48, 66), 90);
            dc.DrawRoundedRectangle(headerBrush, null, new Rect(6, 6, 84, 32), 20, 20);
            dc.DrawRectangle(headerBrush, null, new Rect(6, 22, 84, 14));
            dc.Pop();

            // Silver binder rings
            LinearGradientBrush ring = new LinearGradientBrush(Color.FromRgb(255, 255, 255), Color.FromRgb(180, 194, 214), 90);
            dc.DrawRoundedRectangle(ring, new Pen(new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)), 1), new Rect(26, 12, 8, 13), 4, 4);
            dc.DrawRoundedRectangle(ring, new Pen(new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)), 1), new Rect(62, 12, 8, 13), 4, 4);

            // Clean calendar grid tiles
            Brush cell = new SolidColorBrush(Color.FromRgb(158, 172, 196));
            Brush activeCell = new LinearGradientBrush(Color.FromRgb(255, 94, 98), Color.FromRgb(229, 57, 70), 45);
            for (int row = 0; row < 2; row++)
            {
                for (int col = 0; col < 3; col++)
                {
                    double x = 21 + col * 20;
                    double y = 46 + row * 17;
                    Brush b = (row == 0 && col == 1) ? activeCell : cell;
                    dc.DrawRoundedRectangle(b, null, new Rect(x, y, 14, 11), 3, 3);
                }
            }
        }

        private static void DrawCamera(DrawingContext dc)
        {
            DrawSquircleBase(dc, Color.FromRgb(64, 72, 92), Color.FromRgb(28, 33, 46), Color.FromArgb(145, 160, 185, 235));

            // Top flash / viewfinder bar & red recording dot
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(210, 224, 245)), null, new Rect(20, 17, 16, 6), 3, 3);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(255, 86, 86)), null, new Point(71, 20), 4, 4);

            // Metallic lens outer bezel
            LinearGradientBrush bezel = new LinearGradientBrush(Color.FromRgb(224, 232, 245), Color.FromRgb(94, 108, 136), 45);
            dc.DrawEllipse(bezel, new Pen(new SolidColorBrush(Color.FromArgb(120, 15, 23, 42)), 1.5), new Point(48, 52), 24, 24);

            // Dark lens inner housing
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(14, 19, 32)), null, new Point(48, 52), 18.5, 18.5);

            // Sapphire-cyan optical glass gradient
            LinearGradientBrush glass = new LinearGradientBrush(Color.FromRgb(79, 110, 255), Color.FromRgb(34, 211, 238), 45);
            dc.DrawEllipse(glass, null, new Point(48, 52), 13.5, 13.5);

            // Deep iris center
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(14, 22, 46)), null, new Point(48, 52), 6.5, 6.5);

            // Specular lens glint
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), null, new Point(42, 45), 3.8, 2.5);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(120, 92, 225, 230)), null, new Point(54, 57), 2.2, 2.2);
        }

        private static void DrawClock(DrawingContext dc)
        {
            DrawSquircleBase(dc, Color.FromRgb(42, 74, 148), Color.FromRgb(20, 34, 74), Color.FromArgb(150, 120, 175, 255));

            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(245, 248, 255)), null, new Point(48, 48), 28, 28);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(24, 34, 64)), null, new Point(48, 48), 24, 24);

            Pen tickPen = new Pen(new SolidColorBrush(Color.FromArgb(160, 226, 236, 255)), 2.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(tickPen, new Point(48, 27), new Point(48, 31));
            dc.DrawLine(tickPen, new Point(48, 65), new Point(48, 69));
            dc.DrawLine(tickPen, new Point(27, 48), new Point(31, 48));
            dc.DrawLine(tickPen, new Point(65, 48), new Point(69, 48));

            Pen hourPen = new Pen(Brushes.White, 3.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            Pen minPen = new Pen(new SolidColorBrush(Color.FromRgb(92, 225, 230)), 2.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(hourPen, new Point(48, 48), new Point(36, 39));
            dc.DrawLine(minPen, new Point(48, 48), new Point(61, 35));
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(255, 107, 107)), null, new Point(48, 48), 3.5, 3.5);
        }

        private static void DrawPhotos(DrawingContext dc)
        {
            LinearGradientBrush sky = new LinearGradientBrush(Color.FromRgb(56, 189, 248), Color.FromRgb(129, 140, 248), 45);
            dc.DrawRoundedRectangle(sky, new Pen(new SolidColorBrush(Color.FromArgb(145, 180, 220, 255)), 2.0), new Rect(6, 6, 84, 84), 22, 22);

            // Sun
            RadialGradientBrush sun = new RadialGradientBrush(Color.FromRgb(254, 240, 138), Color.FromRgb(251, 146, 60));
            dc.DrawEllipse(sun, null, new Point(64, 30), 11, 11);

            // Mountains
            StreamGeometry m1 = new StreamGeometry();
            using (StreamGeometryContext g = m1.Open())
            {
                g.BeginFigure(new Point(14, 78), true, true);
                g.LineTo(new Point(42, 42), true, false);
                g.LineTo(new Point(68, 78), true, false);
            }
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(30, 41, 68)), null, m1);

            StreamGeometry m2 = new StreamGeometry();
            using (StreamGeometryContext g = m2.Open())
            {
                g.BeginFigure(new Point(42, 78), true, true);
                g.LineTo(new Point(64, 52), true, false);
                g.LineTo(new Point(84, 78), true, false);
            }
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(51, 65, 98)), null, m2);
        }

        private static void DrawMail(DrawingContext dc)
        {
            DrawSquircleBase(dc, Color.FromRgb(56, 189, 248), Color.FromRgb(37, 99, 235), Color.FromArgb(150, 150, 220, 255));
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(18, 28, 60, 40), 7, 7);
            Pen flap = new Pen(new SolidColorBrush(Color.FromRgb(59, 130, 246)), 3.2)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            dc.DrawLine(flap, new Point(22, 33), new Point(48, 52));
            dc.DrawLine(flap, new Point(48, 52), new Point(74, 33));
        }

        private static void DrawWeather(DrawingContext dc)
        {
            DrawSquircleBase(dc, Color.FromRgb(14, 165, 233), Color.FromRgb(29, 78, 216), Color.FromArgb(150, 140, 220, 255));
            LinearGradientBrush sun = new LinearGradientBrush(Color.FromRgb(253, 224, 71), Color.FromRgb(249, 115, 22), 45);
            dc.DrawEllipse(sun, null, new Point(58, 34), 14, 14);

            LinearGradientBrush cloud = new LinearGradientBrush(Colors.White, Color.FromRgb(219, 234, 254), 90);
            dc.DrawEllipse(cloud, null, new Point(39, 51), 15, 14);
            dc.DrawEllipse(cloud, null, new Point(55, 53), 12, 11);
            dc.DrawRoundedRectangle(cloud, null, new Rect(24, 48, 46, 18), 9, 9);
        }

        private static void DrawStore(DrawingContext dc)
        {
            DrawSquircleBase(dc, Color.FromRgb(49, 94, 215), Color.FromRgb(25, 48, 128), Color.FromArgb(150, 140, 185, 255));
            Pen handle = new Pen(new SolidColorBrush(Color.FromRgb(226, 236, 255)), 4.0);
            DrawArcCompat(dc, handle, new Point(36, 29), new Point(60, 29), 12, true);

            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(240, 246, 255)), null, new Rect(22, 29, 52, 46), 8, 8);
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(242, 80, 34)), null, new Rect(37, 42, 10, 10));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(127, 186, 0)), null, new Rect(49, 42, 10, 10));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0, 164, 239)), null, new Rect(37, 54, 10, 10));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(255, 185, 0)), null, new Rect(49, 54, 10, 10));
        }

        private static void DrawRecorder(DrawingContext dc)
        {
            DrawSquircleBase(dc, Color.FromRgb(244, 63, 94), Color.FromRgb(159, 18, 57), Color.FromArgb(150, 255, 150, 175));
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(40, 21, 16, 30), 8, 8);
            Pen arcPen = new Pen(Brushes.White, 3.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            DrawArcCompat(dc, arcPen, new Point(33, 44), new Point(63, 44), 15, false);
            dc.DrawLine(arcPen, new Point(48, 59), new Point(48, 70));
            dc.DrawLine(arcPen, new Point(38, 70), new Point(58, 70));
        }

        private static void DrawSnip(DrawingContext dc)
        {
            DrawSquircleBase(dc, Color.FromRgb(99, 102, 241), Color.FromRgb(59, 130, 246), Color.FromArgb(150, 165, 190, 255));
            Pen frame = new Pen(new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), 2.5)
            {
                DashStyle = new DashStyle(new double[] { 4, 3 }, 0)
            };
            dc.DrawRoundedRectangle(null, frame, new Rect(22, 22, 46, 42), 6, 6);

            Pen ringPen = new Pen(new SolidColorBrush(Color.FromRgb(92, 225, 230)), 3.2);
            dc.DrawEllipse(null, ringPen, new Point(34, 62), 7, 7);
            dc.DrawEllipse(null, ringPen, new Point(56, 66), 7, 7);
            Pen bladePen = new Pen(Brushes.White, 3.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(bladePen, new Point(39, 57), new Point(68, 30));
            dc.DrawLine(bladePen, new Point(52, 61), new Point(46, 30));
        }

        private static void DrawArcCompat(DrawingContext dc, Pen pen, Point start, Point end, double radius, bool upwardArc)
        {
            StreamGeometry geo = new StreamGeometry();
            using (StreamGeometryContext g = geo.Open())
            {
                g.BeginFigure(start, false, false);
                g.ArcTo(
                    end,
                    new Size(radius, radius),
                    0,
                    false,
                    upwardArc ? SweepDirection.Clockwise : SweepDirection.Counterclockwise,
                    true,
                    false);
            }
            dc.DrawGeometry(null, pen, geo);
        }
    }
}
