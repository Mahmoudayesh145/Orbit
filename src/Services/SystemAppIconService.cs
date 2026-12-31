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
            new KeyValuePair<string, string>("bluetooth", "Bluetooth"),
            new KeyValuePair<string, string>("screenrecord", "Screen Recorder"),
            new KeyValuePair<string, string>("gamebar", "Game Bar (Win+G)"),
            new KeyValuePair<string, string>("recyclebin", "Recycle Bin"),
            new KeyValuePair<string, string>("calculator", "Calculator"),
            new KeyValuePair<string, string>("calendar", "Calendar"),
            new KeyValuePair<string, string>("camera", "Camera"),
            new KeyValuePair<string, string>("clock", "Clock & Alarms"),
            new KeyValuePair<string, string>("photos", "Photos"),
            new KeyValuePair<string, string>("mail", "Mail"),
            new KeyValuePair<string, string>("outlook", "Outlook"),
            new KeyValuePair<string, string>("weather", "Weather"),
            new KeyValuePair<string, string>("store", "Microsoft Store"),
            new KeyValuePair<string, string>("recorder", "Voice Recorder"),
            new KeyValuePair<string, string>("snip", "Snip & Sketch"),
            new KeyValuePair<string, string>("whatsapp", "WhatsApp"),
            new KeyValuePair<string, string>("drive", "Google Drive"),
            new KeyValuePair<string, string>("classroom", "Google Classroom"),
            new KeyValuePair<string, string>("clipchamp", "Clipchamp"),
            new KeyValuePair<string, string>("elzah", "ELZAH")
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

            if (ContainsIgnoreCase(s, "orbit://bluetooth") || ContainsIgnoreCase(s, "ms-settings:bluetooth")) return "bluetooth";
            if (ContainsIgnoreCase(s, "orbit://recorder")) return "screenrecord";
            if (ContainsIgnoreCase(s, "orbit://gamebar") || ContainsIgnoreCase(s, "XboxGamingOverlay") || ContainsIgnoreCase(s, "ms-gamebar")) return "gamebar";
            if (ContainsIgnoreCase(s, "orbit://recyclebin") || ContainsIgnoreCase(s, "RecycleBinFolder")) return "recyclebin";
            if (ContainsIgnoreCase(s, "immersivecontrolpanel")) return "settings";
            if (ContainsIgnoreCase(s, "WindowsCalculator")) return "calculator";
            if (ContainsIgnoreCase(s, "windowslive.calendar")) return "calendar";
            if (ContainsIgnoreCase(s, "WindowsCamera")) return "camera";
            if (ContainsIgnoreCase(s, "WindowsAlarms")) return "clock";
            if (ContainsIgnoreCase(s, "Windows.Photos")) return "photos";
            if (ContainsIgnoreCase(s, "windowslive.mail")) return "mail";
            if (ContainsIgnoreCase(s, "OutlookForWindows") ||
                ContainsIgnoreCase(s, "olk.exe") ||
                ContainsIgnoreCase(s, "OUTLOOK.EXE")) return "outlook";
            if (ContainsIgnoreCase(s, "BingWeather")) return "weather";
            if (ContainsIgnoreCase(s, "WindowsStore")) return "store";
            if (ContainsIgnoreCase(s, "WindowsSoundRecorder")) return "recorder";
            if (ContainsIgnoreCase(s, "ScreenSketch")) return "snip";
            if (ContainsIgnoreCase(s, "web.whatsapp.com")) return "whatsapp";
            if (ContainsIgnoreCase(s, "drive.google.com")) return "drive";
            if (ContainsIgnoreCase(s, "classroom.google.com")) return "classroom";
            if (ContainsIgnoreCase(s, "Clipchamp.Clipchamp")) return "clipchamp";
            if (ContainsIgnoreCase(s, "hostel.cu.edu.eg")) return "elzah";

            // Fallback name match for known shell:AppsFolder UWP / Edge PWA / Orbit built-in apps
            if (ShellLinkResolver.IsShellAppPath(s) || ShellLinkResolver.IsWebUrl(s) || s.StartsWith("orbit://", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(n, "Bluetooth", StringComparison.OrdinalIgnoreCase)) return "bluetooth";
                if (ContainsIgnoreCase(n, "Screen Recorder") || ContainsIgnoreCase(n, "Screen Share")) return "screenrecord";
                if (ContainsIgnoreCase(n, "Game Bar") || ContainsIgnoreCase(n, "Win+G")) return "gamebar";
                if (ContainsIgnoreCase(n, "Recycle Bin")) return "recyclebin";
                if (string.Equals(n, "Settings", StringComparison.OrdinalIgnoreCase)) return "settings";
                if (string.Equals(n, "Calculator", StringComparison.OrdinalIgnoreCase)) return "calculator";
                if (string.Equals(n, "Calendar", StringComparison.OrdinalIgnoreCase)) return "calendar";
                if (string.Equals(n, "Camera", StringComparison.OrdinalIgnoreCase)) return "camera";
                if (string.Equals(n, "Clock", StringComparison.OrdinalIgnoreCase)) return "clock";
                if (string.Equals(n, "Photos", StringComparison.OrdinalIgnoreCase)) return "photos";
                if (string.Equals(n, "Mail", StringComparison.OrdinalIgnoreCase)) return "mail";
                if (ContainsIgnoreCase(n, "Outlook")) return "outlook";
                if (string.Equals(n, "Weather", StringComparison.OrdinalIgnoreCase)) return "weather";
                if (string.Equals(n, "Microsoft Store", StringComparison.OrdinalIgnoreCase)) return "store";
                if (string.Equals(n, "Voice Recorder", StringComparison.OrdinalIgnoreCase)) return "recorder";
                if (string.Equals(n, "Snip & Sketch", StringComparison.OrdinalIgnoreCase)) return "snip";
                if (ContainsIgnoreCase(n, "WhatsApp")) return "whatsapp";
                if (ContainsIgnoreCase(n, "Google Drive") || string.Equals(n, "Drive", StringComparison.OrdinalIgnoreCase)) return "drive";
                if (ContainsIgnoreCase(n, "Classroom")) return "classroom";
                if (ContainsIgnoreCase(n, "Clipchamp")) return "clipchamp";
                if (string.Equals(n, "ELZAH", StringComparison.OrdinalIgnoreCase)) return "elzah";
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
                else if (key == "bluetooth") DrawBluetooth(dc);
                else if (key == "screenrecord") DrawScreenRecord(dc);
                else if (key == "gamebar") DrawGameBar(dc);
                else if (key == "recyclebin") DrawRecycleBin(dc);
                else if (key == "calculator") DrawCalculator(dc);
                else if (key == "calendar") DrawCalendar(dc);
                else if (key == "camera") DrawCamera(dc);
                else if (key == "clock") DrawClock(dc);
                else if (key == "photos") DrawPhotos(dc);
                else if (key == "mail") DrawMail(dc);
                else if (key == "outlook") DrawOutlook(dc);
                else if (key == "weather") DrawWeather(dc);
                else if (key == "store") DrawStore(dc);
                else if (key == "recorder") DrawRecorder(dc);
                else if (key == "snip") DrawSnip(dc);
                else if (key == "whatsapp") DrawWhatsApp(dc);
                else if (key == "drive") DrawDrive(dc);
                else if (key == "classroom") DrawClassroom(dc);
                else if (key == "clipchamp") DrawClipchamp(dc);
                else if (key == "elzah") DrawElzah(dc);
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

        private static void DrawWhatsApp(DrawingContext dc)
        {
            // Pure transparent background: crisp emerald speech bubble with white outer ring + phone silhouette
            LinearGradientBrush greenFill = new LinearGradientBrush(
                Color.FromRgb(56, 232, 122),
                Color.FromRgb(18, 168, 108),
                135);

            // Speech bubble body + crisp bottom-left tail
            StreamGeometry bubble = new StreamGeometry();
            using (StreamGeometryContext g = bubble.Open())
            {
                g.BeginFigure(new Point(48, 11), true, true);
                g.ArcTo(new Point(85, 48), new Size(37, 37), 0, false, SweepDirection.Clockwise, true, false);
                g.ArcTo(new Point(48, 85), new Size(37, 37), 0, false, SweepDirection.Clockwise, true, false);
                g.ArcTo(new Point(29, 80), new Size(37, 37), 0, false, SweepDirection.Clockwise, true, false);
                g.LineTo(new Point(13, 84), true, false);
                g.LineTo(new Point(18, 68), true, false);
                g.ArcTo(new Point(11, 48), new Size(37, 37), 0, false, SweepDirection.Clockwise, true, false);
                g.ArcTo(new Point(48, 11), new Size(37, 37), 0, false, SweepDirection.Clockwise, true, false);
            }
            Pen whiteEdge = new Pen(new SolidColorBrush(Color.FromArgb(245, 255, 255, 255)), 4.0)
            {
                LineJoin = PenLineJoin.Round
            };
            dc.DrawGeometry(greenFill, whiteEdge, bubble);

            // Phone handset icon inside bubble
            StreamGeometry phone = new StreamGeometry();
            using (StreamGeometryContext g = phone.Open())
            {
                g.BeginFigure(new Point(36, 30), true, true);
                g.LineTo(new Point(42, 30), true, false);
                g.LineTo(new Point(45, 39), true, false);
                g.LineTo(new Point(40, 44), true, false);
                g.QuadraticBezierTo(new Point(44, 52), new Point(52, 56), true, false);
                g.LineTo(new Point(57, 51), true, false);
                g.LineTo(new Point(66, 54), true, false);
                g.LineTo(new Point(66, 61), true, false);
                g.QuadraticBezierTo(new Point(56, 68), new Point(40, 56), true, false);
                g.QuadraticBezierTo(new Point(28, 42), new Point(36, 30), true, false);
            }
            dc.DrawGeometry(Brushes.White, null, phone);
        }

        private static void DrawDrive(DrawingContext dc)
        {
            // Pure transparent background: crisp Google Drive tri-ribbon triangle (no blue square)
            // Left green ribbon
            StreamGeometry greenBand = new StreamGeometry();
            using (StreamGeometryContext g = greenBand.Open())
            {
                g.BeginFigure(new Point(37, 15), true, true);
                g.LineTo(new Point(48, 34), true, false);
                g.LineTo(new Point(24, 76), true, false);
                g.LineTo(new Point(11, 57), true, false);
            }
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(15, 157, 88)), null, greenBand);

            // Right vibrant blue ribbon
            StreamGeometry blueBand = new StreamGeometry();
            using (StreamGeometryContext g = blueBand.Open())
            {
                g.BeginFigure(new Point(37, 15), true, true);
                g.LineTo(new Point(59, 15), true, false);
                g.LineTo(new Point(85, 57), true, false);
                g.LineTo(new Point(62, 57), true, false);
            }
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(66, 133, 244)), null, blueBand);

            // Bottom amber-gold ribbon
            StreamGeometry yellowBand = new StreamGeometry();
            using (StreamGeometryContext g = yellowBand.Open())
            {
                g.BeginFigure(new Point(35, 57), true, true);
                g.LineTo(new Point(85, 57), true, false);
                g.LineTo(new Point(73, 78), true, false);
                g.LineTo(new Point(24, 78), true, false);
            }
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(251, 188, 5)), null, yellowBand);

            // Red / deep-blue accent corner facets for crisp modern Google Drive styling
            StreamGeometry redFacet = new StreamGeometry();
            using (StreamGeometryContext g = redFacet.Open())
            {
                g.BeginFigure(new Point(62, 57), true, true);
                g.LineTo(new Point(85, 57), true, false);
                g.LineTo(new Point(73, 78), true, false);
            }
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(234, 67, 53)), null, redFacet);

            StreamGeometry darkGreenFacet = new StreamGeometry();
            using (StreamGeometryContext g = darkGreenFacet.Open())
            {
                g.BeginFigure(new Point(24, 78), true, true);
                g.LineTo(new Point(35, 57), true, false);
                g.LineTo(new Point(11, 57), true, false);
            }
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0, 131, 72)), null, darkGreenFacet);

            StreamGeometry darkBlueFacet = new StreamGeometry();
            using (StreamGeometryContext g = darkBlueFacet.Open())
            {
                g.BeginFigure(new Point(37, 15), true, true);
                g.LineTo(new Point(59, 15), true, false);
                g.LineTo(new Point(48, 34), true, false);
            }
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(25, 103, 210)), null, darkBlueFacet);
        }

        private static void DrawClipchamp(DrawingContext dc)
        {
            // Pure transparent background: sleek tilted/stacked violet-magenta video badge (no white square)
            LinearGradientBrush purpleGrad = new LinearGradientBrush(
                Color.FromRgb(168, 85, 247),
                Color.FromRgb(99, 102, 241),
                45);
            LinearGradientBrush pinkTop = new LinearGradientBrush(
                Color.FromRgb(236, 72, 153),
                Color.FromRgb(168, 85, 247),
                0);

            // Top angled clapper bar
            dc.PushTransform(new RotateTransform(-9, 48, 25));
            dc.DrawRoundedRectangle(pinkTop, new Pen(new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), 1.2), new Rect(15, 17, 66, 15), 6, 6);
            Pen stripePen = new Pen(new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), 4.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(stripePen, new Point(26, 29), new Point(32, 20));
            dc.DrawLine(stripePen, new Point(44, 29), new Point(50, 20));
            dc.DrawLine(stripePen, new Point(62, 29), new Point(68, 20));
            dc.Pop();

            // Main rounded video body
            dc.DrawRoundedRectangle(purpleGrad, new Pen(new SolidColorBrush(Color.FromArgb(150, 232, 121, 249)), 1.8), new Rect(14, 32, 68, 49), 14, 14);

            // Crisp play triangle in center
            StreamGeometry play = new StreamGeometry();
            using (StreamGeometryContext g = play.Open())
            {
                g.BeginFigure(new Point(40, 44), true, true);
                g.LineTo(new Point(62, 56.5), true, false);
                g.LineTo(new Point(40, 69), true, false);
            }
            dc.DrawGeometry(Brushes.White, null, play);
        }

        private static void DrawElzah(DrawingContext dc)
        {
            // Pure transparent background: crisp emerald, gold & royal navy university hostel shield crest
            LinearGradientBrush shieldGrad = new LinearGradientBrush(
                Color.FromRgb(16, 185, 129),
                Color.FromRgb(15, 118, 110),
                90);
            LinearGradientBrush goldRim = new LinearGradientBrush(
                Color.FromRgb(253, 224, 71),
                Color.FromRgb(245, 158, 11),
                45);

            // Outer shield silhouette
            StreamGeometry shield = new StreamGeometry();
            using (StreamGeometryContext g = shield.Open())
            {
                g.BeginFigure(new Point(48, 10), true, true);
                g.LineTo(new Point(80, 22), true, false);
                g.QuadraticBezierTo(new Point(80, 64), new Point(48, 86), true, false);
                g.QuadraticBezierTo(new Point(16, 64), new Point(16, 22), true, false);
            }
            dc.DrawGeometry(shieldGrad, new Pen(goldRim, 3.2) { LineJoin = PenLineJoin.Round }, shield);

            // Navy inner crest medallion
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(15, 23, 42)), new Pen(goldRim, 2.0), new Point(48, 47), 21, 21);

            // Stylized architectural campus arch / book emblem in gold & white
            Pen archPen = new Pen(goldRim, 3.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            DrawArcCompat(dc, archPen, new Point(36, 46), new Point(60, 46), 12, true);
            dc.DrawLine(archPen, new Point(36, 46), new Point(36, 56));
            dc.DrawLine(archPen, new Point(60, 46), new Point(60, 56));

            // Glowing golden dome dot & clean base line
            dc.DrawEllipse(Brushes.White, null, new Point(48, 46), 4.5, 4.5);
            Pen basePen = new Pen(Brushes.White, 2.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawLine(basePen, new Point(33, 57), new Point(63, 57));
        }

        private static void DrawOutlook(DrawingContext dc)
        {
            // Pure transparent background: modern Fluent open-envelope + bold cobalt "O" badge (no blue box)
            // 1. Open upper envelope flap
            LinearGradientBrush topFlapBrush = new LinearGradientBrush(
                Color.FromRgb(86, 204, 249),
                Color.FromRgb(26, 134, 224),
                90);
            StreamGeometry topFlap = new StreamGeometry();
            using (StreamGeometryContext g = topFlap.Open())
            {
                g.BeginFigure(new Point(24, 38), true, true);
                g.LineTo(new Point(53, 14), true, false);
                g.LineTo(new Point(82, 38), true, false);
                g.LineTo(new Point(82, 56), true, false);
                g.LineTo(new Point(24, 56), true, false);
            }
            dc.DrawGeometry(topFlapBrush, new Pen(new SolidColorBrush(Color.FromArgb(120, 189, 232, 255)), 1.4) { LineJoin = PenLineJoin.Round }, topFlap);

            // 2. Crisp light message card tucked inside envelope
            LinearGradientBrush letterBrush = new LinearGradientBrush(
                Color.FromRgb(255, 255, 255),
                Color.FromRgb(218, 238, 255),
                90);
            dc.DrawRoundedRectangle(letterBrush, new Pen(new SolidColorBrush(Color.FromRgb(126, 198, 250)), 1.2), new Rect(32, 24, 42, 34), 4.5, 4.5);
            Brush lineBrush = new SolidColorBrush(Color.FromRgb(118, 188, 246));
            dc.DrawRoundedRectangle(lineBrush, null, new Rect(39, 31, 24, 3.2), 1.6, 1.6);
            dc.DrawRoundedRectangle(lineBrush, null, new Rect(39, 38, 17, 3.2), 1.6, 1.6);

            // 3. Clipped diagonal-fold envelope pocket
            RectangleGeometry pocketClip = new RectangleGeometry(new Rect(24, 37, 58, 44), 10, 10);
            dc.PushClip(pocketClip);

            dc.DrawRectangle(
                new LinearGradientBrush(Color.FromRgb(20, 104, 192), Color.FromRgb(11, 66, 134), 90),
                null,
                new Rect(24, 37, 58, 44));

            StreamGeometry leftFold = new StreamGeometry();
            using (StreamGeometryContext g = leftFold.Open())
            {
                g.BeginFigure(new Point(24, 37), true, true);
                g.LineTo(new Point(53, 57), true, false);
                g.LineTo(new Point(24, 81), true, false);
            }
            dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(54, 182, 246), Color.FromRgb(20, 120, 212), 45), null, leftFold);

            StreamGeometry rightFold = new StreamGeometry();
            using (StreamGeometryContext g = rightFold.Open())
            {
                g.BeginFigure(new Point(82, 37), true, true);
                g.LineTo(new Point(53, 57), true, false);
                g.LineTo(new Point(82, 81), true, false);
            }
            dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(30, 146, 232), Color.FromRgb(14, 92, 182), 135), null, rightFold);

            StreamGeometry bottomFold = new StreamGeometry();
            using (StreamGeometryContext g = bottomFold.Open())
            {
                g.BeginFigure(new Point(24, 81), true, true);
                g.LineTo(new Point(53, 53), true, false);
                g.LineTo(new Point(82, 81), true, false);
            }
            dc.DrawGeometry(new LinearGradientBrush(Color.FromRgb(116, 224, 255), Color.FromRgb(42, 174, 242), 90), null, bottomFold);

            Pen creaseRim = new Pen(new SolidColorBrush(Color.FromArgb(145, 194, 236, 255)), 1.3)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            dc.DrawLine(creaseRim, new Point(24, 37), new Point(53, 57));
            dc.DrawLine(creaseRim, new Point(53, 57), new Point(82, 37));
            dc.Pop();

            // Subtle outer border around pocket
            dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(110, 148, 214, 255)), 1.4), new Rect(24, 37, 58, 44), 10, 10);

            // 4. Signature front-left cobalt "O" badge with soft shadow behind overlap
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(80, 6, 18, 38)), null, new Rect(12, 37, 38, 38), 9.5, 9.5);
            LinearGradientBrush badgeGrad = new LinearGradientBrush(
                Color.FromRgb(32, 138, 242),
                Color.FromRgb(12, 74, 152),
                45);
            dc.DrawRoundedRectangle(
                badgeGrad,
                new Pen(new SolidColorBrush(Color.FromArgb(170, 168, 222, 255)), 1.4),
                new Rect(10, 35, 38, 38),
                9,
                9);

            // Crisp bold white "O" ring
            dc.DrawEllipse(null, new Pen(Brushes.White, 4.4), new Point(29, 54), 8.6, 10.2);
        }

        private static void DrawClassroom(DrawingContext dc)
        {
            // Pure transparent background: warm golden chalkboard bezel + emerald board + trio silhouettes & chalk (no blue square)
            LinearGradientBrush frameGrad = new LinearGradientBrush(
                Color.FromRgb(253, 214, 72),
                Color.FromRgb(234, 154, 12),
                125);
            dc.DrawRoundedRectangle(
                frameGrad,
                new Pen(new SolidColorBrush(Color.FromArgb(145, 255, 240, 175)), 1.5),
                new Rect(9, 14, 78, 68),
                11,
                11);

            // Rich emerald chalkboard inner surface
            Rect boardRect = new Rect(16.5, 21.5, 63, 53);
            LinearGradientBrush boardGrad = new LinearGradientBrush(
                Color.FromRgb(28, 172, 92),
                Color.FromRgb(12, 118, 62),
                135);
            dc.DrawRoundedRectangle(
                boardGrad,
                new Pen(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), 1.2),
                boardRect,
                5,
                5);

            // Subtle board specular top sheen
            dc.DrawRoundedRectangle(
                new LinearGradientBrush(Color.FromArgb(34, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90),
                null,
                new Rect(17.5, 22.5, 61, 20),
                4,
                4);

            // Side student silhouettes (soft sage green-white)
            Brush sideBrush = new SolidColorBrush(Color.FromArgb(170, 168, 240, 200));
            dc.DrawEllipse(sideBrush, null, new Point(32, 41), 5.2, 5.2);
            dc.DrawEllipse(sideBrush, null, new Point(64, 41), 5.2, 5.2);

            StreamGeometry leftShoulder = new StreamGeometry();
            using (StreamGeometryContext g = leftShoulder.Open())
            {
                g.BeginFigure(new Point(22, 58.5), true, true);
                g.QuadraticBezierTo(new Point(32, 47), new Point(42, 58.5), true, false);
            }
            dc.DrawGeometry(sideBrush, null, leftShoulder);

            StreamGeometry rightShoulder = new StreamGeometry();
            using (StreamGeometryContext g = rightShoulder.Open())
            {
                g.BeginFigure(new Point(54, 58.5), true, true);
                g.QuadraticBezierTo(new Point(64, 47), new Point(74, 58.5), true, false);
            }
            dc.DrawGeometry(sideBrush, null, rightShoulder);

            // Front center silhouette in crisp white
            dc.DrawEllipse(Brushes.White, null, new Point(48, 37), 6.8, 6.8);
            StreamGeometry centerShoulder = new StreamGeometry();
            using (StreamGeometryContext g = centerShoulder.Open())
            {
                g.BeginFigure(new Point(33.5, 60), true, true);
                g.QuadraticBezierTo(new Point(48, 44), new Point(62.5, 60), true, false);
            }
            dc.DrawGeometry(Brushes.White, null, centerShoulder);

            // Crisp white chalk piece resting at bottom-right of board
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(55, 0, 0, 0)), null, new Rect(55, 69.5, 17, 5), 2, 2);
            dc.DrawRoundedRectangle(Brushes.White, null, new Rect(55, 68, 17, 4.8), 1.8, 1.8);
        }

        private static void DrawBluetooth(DrawingContext dc)
        {
            DrawSquircleBase(dc, Color.FromRgb(56, 190, 252), Color.FromRgb(16, 98, 218), Color.FromArgb(170, 175, 232, 255));

            // Soft luminous halo behind Bluetooth rune
            RadialGradientBrush aura = new RadialGradientBrush(
                Color.FromArgb(85, 224, 246, 255),
                Color.FromArgb(0, 56, 190, 252));
            dc.DrawEllipse(aura, null, new Point(48, 48), 24, 24);

            // Symmetric geometric Bluetooth rune
            StreamGeometry rune = new StreamGeometry();
            using (StreamGeometryContext g = rune.Open())
            {
                g.BeginFigure(new Point(35, 36), false, false);
                g.LineTo(new Point(61, 59), true, false);
                g.LineTo(new Point(48, 72), true, false);
                g.LineTo(new Point(48, 24), true, false);
                g.LineTo(new Point(61, 37), true, false);
                g.LineTo(new Point(35, 60), true, false);
            }
            Pen runePen = new Pen(Brushes.White, 4.4)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            dc.DrawGeometry(null, runePen, rune);
        }

        private static void DrawScreenRecord(DrawingContext dc)
        {
            // Obsidian midnight base with subtle baby-blue rim (zero white/solid clutter)
            DrawSquircleBase(dc, Color.FromRgb(26, 39, 58), Color.FromRgb(12, 18, 28), Color.FromArgb(175, 137, 207, 240));

            // Soft baby-blue inner monitor glow
            RadialGradientBrush aura = new RadialGradientBrush(
                Color.FromArgb(65, 137, 207, 240),
                Color.FromArgb(0, 18, 28, 42));
            dc.DrawEllipse(aura, null, new Point(48, 48), 32, 28);

            // Clean screen capture frame with crisp rounded corners
            LinearGradientBrush screenGrad = new LinearGradientBrush(
                Color.FromRgb(52, 128, 196),
                Color.FromRgb(22, 62, 114),
                135);
            dc.DrawRoundedRectangle(
                screenGrad,
                new Pen(new SolidColorBrush(Color.FromArgb(220, 189, 230, 252)), 2.2),
                new Rect(18, 23, 60, 42),
                8,
                8);

            // Stand base bar under monitor frame
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromArgb(215, 189, 230, 252)),
                null,
                new Rect(35, 70, 26, 4.5),
                2.2,
                2.2);

            // Crisp app-lock viewfinder corner brackets inside the screen
            Pen bracketPen = new Pen(new SolidColorBrush(Color.FromArgb(220, 235, 248, 255)), 2.4)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            // Top-left bracket
            dc.DrawLine(bracketPen, new Point(25, 36), new Point(25, 30));
            dc.DrawLine(bracketPen, new Point(25, 30), new Point(32, 30));
            // Bottom-right bracket
            dc.DrawLine(bracketPen, new Point(71, 52), new Point(71, 58));
            dc.DrawLine(bracketPen, new Point(71, 58), new Point(64, 58));

            // Glowing red/coral REC circle + bright core in center
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(90, 255, 92, 108)), null, new Point(48, 44), 13.5, 13.5);
            dc.DrawEllipse(
                new LinearGradientBrush(Color.FromRgb(255, 112, 128), Color.FromRgb(222, 46, 72), 135),
                new Pen(Brushes.White, 2.0),
                new Point(48, 44),
                9.5,
                9.5);
        }

        private static void DrawGameBar(DrawingContext dc)
        {
            // Vibrant electric emerald-cyan gaming overlay badge
            DrawSquircleBase(dc, Color.FromRgb(22, 168, 120), Color.FromRgb(10, 88, 72), Color.FromArgb(175, 152, 245, 212));

            RadialGradientBrush aura = new RadialGradientBrush(
                Color.FromArgb(80, 175, 255, 225),
                Color.FromArgb(0, 16, 120, 90));
            dc.DrawEllipse(aura, null, new Point(48, 48), 28, 28);

            // Stylized modern gamepad silhouette
            StreamGeometry pad = new StreamGeometry();
            using (StreamGeometryContext g = pad.Open())
            {
                g.BeginFigure(new Point(29, 34), true, true);
                g.LineTo(new Point(67, 34), true, false);
                g.BezierTo(new Point(77, 34), new Point(80, 56), new Point(72, 65), true, false);
                g.BezierTo(new Point(67, 70), new Point(61, 61), new Point(57, 56), true, false);
                g.LineTo(new Point(39, 56), true, false);
                g.BezierTo(new Point(35, 61), new Point(29, 70), new Point(24, 65), true, false);
                g.BezierTo(new Point(16, 56), new Point(19, 34), new Point(29, 34), true, false);
            }
            dc.DrawGeometry(
                new LinearGradientBrush(Color.FromRgb(250, 255, 253), Color.FromRgb(208, 242, 232), 90),
                new Pen(new SolidColorBrush(Color.FromArgb(140, 8, 56, 44)), 1.5),
                pad);

            // D-pad on left grip
            Pen dpadPen = new Pen(new SolidColorBrush(Color.FromRgb(14, 108, 82)), 3.2)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            dc.DrawLine(dpadPen, new Point(31, 45), new Point(39, 45));
            dc.DrawLine(dpadPen, new Point(35, 41), new Point(35, 49));

            // Face buttons on right grip (4 crisp glowing dots)
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(245, 196, 62)), null, new Point(61, 40.5), 2.3, 2.3);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(54, 152, 248)), null, new Point(56.5, 45), 2.3, 2.3);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(236, 76, 86)), null, new Point(65.5, 45), 2.3, 2.3);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(42, 186, 118)), null, new Point(61, 49.5), 2.3, 2.3);

            // Top glowing overlay pill ("G" / guide indicator)
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(16, 152, 112)), null, new Point(48, 41), 3.2, 3.2);
        }

        private static void DrawRecycleBin(DrawingContext dc)
        {
            // Translucent frosted glass Recycle Bin directly on transparent icon canvas (zero white/solid box)
            // Outer bin body silhouette (tapered trapezoid)
            StreamGeometry binBody = new StreamGeometry();
            using (StreamGeometryContext g = binBody.Open())
            {
                g.BeginFigure(new Point(25, 29), true, true);
                g.LineTo(new Point(71, 29), true, false);
                g.LineTo(new Point(65, 81), true, false);
                g.BezierTo(new Point(64.5, 85), new Point(61.5, 87), new Point(57.5, 87), true, false);
                g.LineTo(new Point(38.5, 87), true, false);
                g.BezierTo(new Point(34.5, 87), new Point(31.5, 85), new Point(31, 81), true, false);
                g.Close();
            }

            LinearGradientBrush bodyGrad = new LinearGradientBrush(
                Color.FromArgb(245, 226, 240, 250),
                Color.FromArgb(235, 134, 174, 204),
                125);
            dc.DrawGeometry(
                bodyGrad,
                new Pen(new SolidColorBrush(Color.FromArgb(200, 189, 230, 252)), 2.0),
                binBody);

            // Subtle inner dark glass depth & vertical ribbing
            StreamGeometry innerGlass = new StreamGeometry();
            using (StreamGeometryContext g = innerGlass.Open())
            {
                g.BeginFigure(new Point(29.5, 33), true, true);
                g.LineTo(new Point(66.5, 33), true, false);
                g.LineTo(new Point(61.5, 79), true, false);
                g.LineTo(new Point(34.5, 79), true, false);
                g.Close();
            }
            dc.DrawGeometry(
                new LinearGradientBrush(Color.FromArgb(115, 24, 42, 66), Color.FromArgb(65, 12, 24, 42), 90),
                null,
                innerGlass);

            // Clean lid handle & metallic rim
            dc.DrawRoundedRectangle(
                null,
                new Pen(new SolidColorBrush(Color.FromRgb(220, 240, 252)), 3.2),
                new Rect(39, 13, 18, 9),
                3.5,
                3.5);
            LinearGradientBrush lidGrad = new LinearGradientBrush(
                Color.FromRgb(242, 248, 255),
                Color.FromRgb(160, 198, 224),
                90);
            dc.DrawRoundedRectangle(
                lidGrad,
                new Pen(new SolidColorBrush(Color.FromArgb(180, 96, 136, 168)), 1.6),
                new Rect(20, 20, 56, 9),
                4.5,
                4.5);

            // Vibrant baby-blue / aqua recycle triangle emblem in center of glass bin
            Pen recyclePen = new Pen(new SolidColorBrush(Color.FromRgb(118, 214, 255)), 3.6)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            // Top-right curved chevron arrow
            DrawArcCompat(dc, recyclePen, new Point(41, 46), new Point(57, 50), 12, true);
            dc.DrawLine(recyclePen, new Point(53, 50.5), new Point(57.5, 50.5));
            dc.DrawLine(recyclePen, new Point(57.5, 45.5), new Point(57.5, 50.5));

            // Bottom-right chevron arrow
            DrawArcCompat(dc, recyclePen, new Point(58, 56), new Point(47, 68), 12, true);
            dc.DrawLine(recyclePen, new Point(50, 64.5), new Point(46.5, 68));
            dc.DrawLine(recyclePen, new Point(50.5, 70), new Point(46.5, 68));

            // Left chevron arrow
            DrawArcCompat(dc, recyclePen, new Point(41, 67), new Point(37.5, 52), 12, true);
            dc.DrawLine(recyclePen, new Point(35.5, 55.5), new Point(37.5, 51.5));
            dc.DrawLine(recyclePen, new Point(41.5, 54.5), new Point(37.5, 51.5));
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
