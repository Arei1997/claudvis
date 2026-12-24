using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ClaudeBuddy
{
    // Dev tool: renders every mood at a few moments into one PNG.
    static class Sheet
    {
        static void Main(string[] args)
        {
            const int S = 4;
            double[] times = { 0.5, 1.15, 2.05 };
            var moods = (Mood[])Enum.GetValues(typeof(Mood));
            var robot = new Robot();
            using (var sheet = new Bitmap(moods.Length * Robot.W * S, times.Length * Robot.H * S))
            using (var g = Graphics.FromImage(sheet))
            {
                g.Clear(Color.FromArgb(28, 28, 30));
                g.FillRectangle(Brushes.Gainsboro, 0, 2 * Robot.H * S, sheet.Width, Robot.H * S);
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                for (int i = 0; i < moods.Length; i++)
                    for (int j = 0; j < times.Length; j++)
                    {
                        robot.Draw(moods[i], times[j], times[j], j - 1, 0);
                        using (var b = new Bitmap(Robot.W, Robot.H, PixelFormat.Format32bppArgb))
                        {
                            var d = b.LockBits(new Rectangle(0, 0, Robot.W, Robot.H), ImageLockMode.WriteOnly, b.PixelFormat);
                            Marshal.Copy(robot.Px, 0, d.Scan0, robot.Px.Length);
                            b.UnlockBits(d);
                            g.DrawImage(b, i * Robot.W * S, j * Robot.H * S, Robot.W * S, Robot.H * S);
                        }
                    }
                sheet.Save(args[0], ImageFormat.Png);
            }
        }
    }
}
