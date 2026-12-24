using System;

namespace ClaudeBuddy
{
    public enum Mood { Idle, Working, Waiting, Done, Sleep, Held }

    // Draws one frame of the robot into a small ARGB pixel grid. The window scales it up without smoothing.
    public class Robot
    {
        public const int W = 64, H = 70;
        public readonly int[] Px = new int[W * H];

        const int Outline = unchecked((int)0xFF4A1D13);
        const int Deep = unchecked((int)0xFFA84C32);
        const int Shade = unchecked((int)0xFFC4623F);
        const int Base = unchecked((int)0xFFD97757);
        const int Light = unchecked((int)0xFFEB9777);
        const int Shine = unchecked((int)0xFFF8BCA0);
        const int Screen = unchecked((int)0xFF2B1714);
        const int ScreenTop = unchecked((int)0xFF40231C);
        const int Glow = unchecked((int)0xFFFFE8C7);
        const int Amber = unchecked((int)0xFFFFC46B);
        const int LidA = unchecked((int)0xFFEDE6DA);
        const int LidB = unchecked((int)0xFFCFC5B6);
        const int Shadow = 0x50000000;

        const double Cx = 30;

        void Set(int x, int y, int c)
        {
            if (x >= 0 && y >= 0 && x < W && y < H) Px[y * W + x] = c;
        }

        void Shape(double x0, double y0, double x1, double y1, Func<double, double, bool> inside, Func<double, double, int> color)
        {
            for (int y = (int)y0 - 2; y <= (int)y1 + 2; y++)
                for (int x = (int)x0 - 2; x <= (int)x1 + 2; x++)
                {
                    double px = x + 0.5, py = y + 0.5;
                    if (inside(px, py)) Set(x, y, color(px, py));
                    else if (inside(px - 1, py) || inside(px + 1, py) || inside(px, py - 1) || inside(px, py + 1)) Set(x, y, Outline);
                }
        }

        static bool InRound(double x, double y, double cx, double cy, double hw, double hh, double r)
        {
            double dx = Math.Max(Math.Abs(x - cx) - (hw - r), 0), dy = Math.Max(Math.Abs(y - cy) - (hh - r), 0);
            return dx * dx + dy * dy <= r * r;
        }

        static int Tone(double v)
        {
            return v > 0.80 ? Shine : v > 0.42 ? Light : v > -0.30 ? Base : v > -0.68 ? Shade : Deep;
        }

        void Box(double cx, double cy, double hw, double hh, double r)
        {
            Shape(cx - hw, cy - hh, cx + hw, cy + hh,
                (x, y) => InRound(x, y, cx, cy, hw, hh, r),
                (x, y) => Tone(-0.45 * (x - cx) / hw - 0.75 * (y - cy) / hh));
        }

        void Arm(double ax, double ay, double bx, double by)
        {
            const double r = 2.7;
            double vx = bx - ax, vy = by - ay, len = vx * vx + vy * vy;
            Shape(Math.Min(ax, bx) - r, Math.Min(ay, by) - r, Math.Max(ax, bx) + r, Math.Max(ay, by) + r,
                (x, y) =>
                {
                    double t = Math.Max(0, Math.Min(1, ((x - ax) * vx + (y - ay) * vy) / len));
                    double dx = x - ax - t * vx, dy = y - ay - t * vy;
                    return dx * dx + dy * dy <= r * r;
                },
                (x, y) =>
                {
                    // Distance from the arm's centre line, lit from the upper left.
                    double n = Math.Sqrt(len), side = ((x - ax) * vy - (y - ay) * vx) / n;
                    double lit = side * (-0.6 * vy + 0.8 * vx) / n;
                    return lit > 0.8 ? Light : lit < -1.2 ? Shade : Base;
                });
        }

        // The head is a soft sunburst.
        void Head(double hy, double turn)
        {
            Shape(Cx - 22, hy - 22, Cx + 22, hy + 22,
                (x, y) =>
                {
                    double dx = x - Cx, dy = (y - hy) * 1.06;
                    double a = Math.Atan2(dy, dx) + turn;
                    double ray = Math.Pow(0.5 + 0.5 * Math.Cos(12 * a), 0.8);
                    // Rays fade out toward the chin so they don't read as a beard.
                    double chin = Math.Max(0, Math.Min(1, (0.80 - dy / Math.Sqrt(dx * dx + dy * dy + 0.01)) / 0.25));
                    return Math.Sqrt(dx * dx + dy * dy) <= 17.2 + 4.2 * ray * chin;
                },
                (x, y) =>
                {
                    double dx = (x - Cx) / 20, dy = (y - hy) / 20;
                    return Tone(-0.5 * dx - 0.95 * dy);
                });
        }

        void Glyph(string[] rows, int x, int y, int c)
        {
            for (int j = 0; j < rows.Length; j++)
                for (int i = 0; i < rows[j].Length; i++)
                    if (rows[j][i] == '#') Set(x + i, y + j, c);
        }

        void OutlinedGlyph(string[] rows, int x, int y, int c)
        {
            for (int d = 0; d < 9; d++) Glyph(rows, x + d % 3 - 1, y + d / 3 - 1, Outline);
            Glyph(rows, x, y, c);
        }

        static readonly string[] EyeOpen = { ".##.", "####", "####", "####", "####", ".##." };
        static readonly string[] EyeWide = { ".###.", "#####", "#####", "#####", "#####", "#####", ".###." };
        static readonly string[] EyeFocus = { "####", "####", "####" };
        static readonly string[] EyeBlink = { "####" };
        static readonly string[] EyeSleep = { "#.....#", "##...##", ".#####.", "..###.." };
        static readonly string[] EyeHappy = { "..###..", ".#####.", "##...##", "#.....#" };
        static readonly string[] EyeRing = { ".####.", "##..##", "#....#", "#....#", "##..##", ".####." };
        static readonly string[] Spark = { "...#...", ".#.#.#.", "..###..", "#######", "..###..", ".#.#.#.", "...#..." };
        static readonly string[] Bang = { "###", "###", "###", "###", "###", ".#.", "...", "###", "###" };
        static readonly string[] Twinkle = { "..#..", "..#..", "##.##", "..#..", "..#.." };
        static readonly string[][] Zs =
        {
            new[] { "###", ".#.", "###" },
            new[] { "####", "..#.", ".#..", "####" },
            new[] { "#####", "...#.", "..#..", ".#...", "#####" }
        };

        void Eyes(string[] g, double x, double y)
        {
            int w = g[0].Length, h = g.Length;
            int top = (int)Math.Round(y - h / 2.0);
            Glyph(g, (int)Math.Round(Cx - 6 + x - w / 2.0), top, Glow);
            Glyph(g, (int)Math.Round(Cx + 6 + x - w / 2.0), top, Glow);
        }

        // t: seconds since launch, m: seconds since this mood began, gaze: -1..1 toward the cursor.
        public void Draw(Mood mood, double t, double m, double gazeX, double gazeY, bool listening = false)
        {
            Array.Clear(Px, 0, Px.Length);

            double lift = 0, breathe = Math.Sin(t * 2.2) > 0 ? 1 : 0, nod = 0, turn = 0;
            if (mood == Mood.Sleep) { breathe = Math.Sin(t * 1.3) > 0 ? 1 : 0; nod = 2; }
            if (mood == Mood.Working) { breathe = Math.Sin(t * 6) > 0 ? 1 : 0; turn = Math.Floor(t * 3) * 0.095; }
            if (mood == Mood.Done && m < 2.4) lift = Math.Round(7 * Math.Abs(Math.Sin(m * Math.PI / 0.6)));
            if (mood == Mood.Waiting) { double c = m % 3; if (c < 0.7) lift = Math.Round(4 * Math.Abs(Math.Sin(c * Math.PI / 0.35))); }
            if (mood == Mood.Held) { lift = 3; breathe = 0; }

            double by = 54.5 - lift, hy = 29.5 - lift + breathe + nod;

            double sw = 13 - lift * 0.6;
            for (int y = 64; y < 69; y++)
                for (int x = 0; x < W; x++)
                {
                    double dx = (x + 0.5 - Cx) / sw, dy = (y + 0.5 - 66.5) / 2.2;
                    if (dx * dx + dy * dy <= 1) Set(x, y, Shadow);
                }

            double kick = mood == Mood.Held ? Math.Sin(t * 9) * 1.5 : 0;
            Box(Cx - 5 + kick, 62.5 - lift, 3, 3.5, 2);
            Box(Cx + 5 + kick, 62.5 - lift, 3, 3.5, 2);

            double lx = -12, ly = 5, rx = 12, ry = 5;
            if (mood == Mood.Working)
            {
                bool tap = ((int)(t * 9)) % 2 == 0;
                lx = -12; rx = 12; ly = tap ? 2 : 4; ry = tap ? 4 : 2;
            }
            if (mood == Mood.Waiting) { rx = 20 + Math.Round(1.5 * Math.Sin(t * 11)); ry = -7; }
            if (mood == Mood.Done && m < 2.4) { lx = -20; rx = 20; ly = ry = -6 - (lift > 3 ? 2 : 0); }
            if (mood == Mood.Held) { lx = -20; rx = 20; ly = -6 + kick; ry = -6 - kick; }
            Arm(Cx - 9, by - 2, Cx + lx, by + ly);
            Arm(Cx + 9, by - 2, Cx + rx, by + ry);

            Box(Cx, by, 9.5, 7.5, 4);
            if (mood != Mood.Working) Glyph(Spark, (int)Cx - 3, (int)by - 2, Glow);

            Head(hy, turn);
            double sy = hy + 1;
            Shape(Cx - 14, sy - 9, Cx + 14, sy + 9,
                (x, y) => InRound(x, y, Cx, sy, 14, 9, 5),
                (x, y) => y < sy - 6.5 ? ScreenTop : Screen);

            if (listening)
            {
                // A small light on the face shows the microphone is live.
                int lit = Math.Sin(t * 2) > 0 ? Amber : Base;
                Set((int)Cx + 9, (int)sy - 6, lit); Set((int)Cx + 10, (int)sy - 6, lit);
                Set((int)Cx + 9, (int)sy - 5, lit); Set((int)Cx + 10, (int)sy - 5, lit);
            }

            bool blink = (t % 4.3) < 0.14 || (t % 11) > 10.86;
            switch (mood)
            {
                case Mood.Sleep: Eyes(EyeSleep, 0, sy + 1); break;
                case Mood.Done: Eyes(EyeHappy, 0, sy); break;
                case Mood.Held: Eyes(EyeRing, 0, sy); break;
                case Mood.Waiting: Eyes(blink ? EyeBlink : EyeWide, 0, sy); break;
                case Mood.Working: Eyes(blink ? EyeBlink : EyeFocus, Math.Round(2.4 * Math.Sin(t * 2.6)), sy + 2); break;
                default: Eyes(blink ? EyeBlink : EyeOpen, Math.Round(gazeX * 3), sy + Math.Round(gazeY * 2)); break;
            }

            if (mood == Mood.Working)
            {
                Shape(Cx - 11, 53, Cx + 11, 65,
                    (x, y) => InRound(x, y, Cx, 59, 11, 6, 1.5),
                    (x, y) => y > 63 ? LidB : LidA);
                Glyph(Spark, (int)Cx - 3, 55, Base);
            }

            if (mood == Mood.Sleep)
                for (int i = 0; i < 3; i++)
                {
                    double p = (t * 0.28 + i / 3.0) % 1;
                    if (p > 0.94) continue;
                    string[] z = Zs[Math.Min(2, (int)(p * 3))];
                    OutlinedGlyph(z, (int)(48 + p * 9 + Math.Sin(p * 9)), (int)(17 - p * 15), Glow);
                }
            if (mood == Mood.Waiting) OutlinedGlyph(Bang, 54, 6 - (int)(lift / 2) + 2, Amber);
            if (mood == Mood.Done)
            {
                int s = (int)(t * 5);
                if (s % 3 != 0) OutlinedGlyph(Twinkle, 54, 12, Amber);
                if (s % 3 != 1) OutlinedGlyph(Twinkle, 2, 7, Glow);
                if (s % 3 != 2) OutlinedGlyph(Twinkle, 56, 34, Glow);
            }
        }
    }
}
