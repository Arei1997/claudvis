using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeBuddy
{
    // A picture of the screen, and where on the screen it came from.
    public class View
    {
        public string Jpeg; // Base64
        public Rectangle Area;
        public double Scale;

        public Point ToScreen(double x, double y)
        {
            return new Point(
                Math.Max(Area.Left, Math.Min(Area.Right - 1, Area.X + (int)Math.Round(x / Scale))),
                Math.Max(Area.Top, Math.Min(Area.Bottom - 1, Area.Y + (int)Math.Round(y / Scale))));
        }
    }

    // Takes a picture of the screen when a request needs one. Pictures stay in memory and are never saved.
    public static class Eyes
    {
        const int Widest = 2000; // Claude Code shrinks anything larger, which would throw off where things are.

        const string Private = "InPrivate|Incognito|Private Browsing|1Password|Bitwarden|KeePass|LastPass|Dashlane|Proton Pass|NordPass|Enpass|RoboForm|\\bbank(ing)?\\b|Windows Security|CredentialUIBroker";

        static readonly Regex AboutScreen = new Regex(
            @"\b(this|that|these|those|here)\b(?! (morning|afternoon|evening|week|weekend|month|year|time))|\b(screen|see|looking at|look at|error|click|button|menu|icon|tab|window|page|stuck|help|translate|summari[sz]e|explain|my code|what does|where('s| is| are| do| can)|(am|should|did) i|how (do|can) i|which one|point (to|at)|show me)\b",
            RegexOptions.IgnoreCase);

        static readonly Regex FollowUp = new Regex(
            @"^\W*(ok|okay|done|next|now|and|then|still|it|what('s| is)? (next|now)|did (it|i)|is (it|that)|i('ve| have)|nothing|no|yes)\b", RegexOptions.IgnoreCase);

        public static bool Wanted(string request, bool helping)
        {
            return AboutScreen.IsMatch(request) || (helping && FollowUp.IsMatch(request));
        }

        // The screen with the window being used on it.
        public static Rectangle Area()
        {
            SetProcessDPIAware();
            var m = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            GetMonitorInfo(MonitorFromWindow(GetForegroundWindow(), 1), ref m);
            return m.Monitor.ToRectangle();
        }

        public static double ScaleFor(Rectangle area) { return Math.Min(1, (double)Widest / Math.Max(area.Width, area.Height)); }

        public static View Look(string alsoPrivate)
        {
            Rectangle area = Area();
            double scale = ScaleFor(area);
            using (var full = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb))
            using (var small = new Bitmap((int)(area.Width * scale), (int)(area.Height * scale), PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(full))
                using (Region hidden = PrivateParts(alsoPrivate))
                {
                    g.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size);
                    hidden.Translate(-area.X, -area.Y);
                    g.FillRegion(Brushes.Black, hidden);
                }
                using (Graphics g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.DrawImage(full, new Rectangle(0, 0, small.Width, small.Height), 0, 0, full.Width, full.Height, GraphicsUnit.Pixel);
                }
                using (var jpeg = new MemoryStream())
                using (var quality = new EncoderParameters(1))
                {
                    quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
                    small.Save(jpeg, ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg"), quality);
                    return new View { Jpeg = Convert.ToBase64String(jpeg.ToArray()), Area = area, Scale = scale };
                }
            }
        }

        // The visible parts of windows that should never leave the PC, going by their title and program.
        static Region PrivateParts(string also)
        {
            string words = Private + string.Concat((also ?? "").Split(',').Select(w => w.Trim()).Where(w => w != "").Select(w => "|" + Regex.Escape(w)));
            var hidden = new Region();
            hidden.MakeEmpty();
            var above = new Region();
            above.MakeEmpty();
            var programs = new Dictionary<int, string>();
            EnumWindows((h, l) => // From the front window to the back.
            {
                int cloaked;
                if (!IsWindowVisible(h) || IsIconic(h) || (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0)) return true;
                Rect r;
                if (DwmGetWindowAttribute(h, 9, out r, 16) != 0 && !GetWindowRect(h, out r)) return true;
                Rectangle place = r.ToRectangle();
                if (place.Width <= 0 || place.Height <= 0) return true;
                var title = new StringBuilder(512);
                GetWindowText(h, title, title.Capacity);
                int pid;
                GetWindowThreadProcessId(h, out pid);
                if (!programs.ContainsKey(pid)) programs[pid] = NameOf(pid);
                if (Regex.IsMatch(title + " " + programs[pid], words, RegexOptions.IgnoreCase))
                    using (var seen = new Region(place))
                    {
                        seen.Exclude(above);
                        hidden.Union(seen);
                    }
                // Windows that may be see-through, such as game overlays, can't be trusted to cover what's behind them.
                if ((GetWindowLong(h, -20) & (0x80000 | 0x20 | 0x200000)) == 0) above.Union(place);
                return true;
            }, IntPtr.Zero);
            above.Dispose();
            return hidden;
        }

        static string NameOf(int pid)
        {
            try { using (Process p = Process.GetProcessById(pid)) return p.ProcessName; }
            catch (ArgumentException) { return ""; }
            catch (InvalidOperationException) { return ""; }
        }

        struct Rect
        {
            public int Left, Top, Right, Bottom;
            public Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); }
        }
        struct MonitorInfo { public int Size; public Rect Monitor, Work; public int Flags; }
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc e, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, int flags);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr m, ref MonitorInfo info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int max);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int what, out int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int what, out Rect value, int size);
    }
}
