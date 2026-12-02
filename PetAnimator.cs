using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DDtop
{
    // All landmark coordinates use the original 288 x 368 Naiwa canvas.
    internal sealed class PetAnimator : IDisposable
    {
        private readonly Bitmap[] jaws = new Bitmap[9];
        private readonly Bitmap blink;
        private readonly Bitmap surface;
        private readonly Bitmap[] luminousJaws = new Bitmap[9];
        private readonly Bitmap luminousBlink;

        public PetAnimator(Bitmap idle, Bitmap closedEyes, Size size)
        {
            surface = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
            blink = new Bitmap(closedEyes);
            luminousBlink = BellyWindow(blink);
            for (int i = 0; i < jaws.Length; i++)
            {
                jaws[i] = OpenJaw(idle, i / 8f);
                luminousJaws[i] = BellyWindow(jaws[i]);
            }
        }

        // Shift the lower lip and chin using a small local warp. Uncovered rows form the mouth.
        private static Bitmap OpenJaw(Bitmap source, float amount)
        {
            Bitmap sprite = source.Clone(new Rectangle(0, 0, source.Width, source.Height), PixelFormat.Format32bppArgb);
            if (amount == 0) return sprite;
            Rectangle face = new Rectangle(90, 78, 48, 59);
            BitmapData bits = sprite.LockBits(face, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                byte[] original = new byte[face.Width * face.Height * 4];
                for (int y = 0; y < face.Height; y++)
                    Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), original, y * face.Width * 4, face.Width * 4);
                byte[] row = new byte[face.Width * 4];
                for (int y = 0; y < face.Height; y++)
                {
                    int sy = y + face.Y;
                    Buffer.BlockCopy(original, y * row.Length, row, 0, row.Length);
                    for (int x = 0; x < face.Width; x++)
                    {
                        int sx = x + face.X;
                        double hinge = Clamp((128 - sx) / 27.0);
                        double lip = 82.4 - .055 * (sx - 101);
                        if (sy < lip || hinge == 0) continue;
                        double gap = 15 * amount * hinge;
                        int target = x * 4;
                        if (sy < lip + gap)
                        {
                            // The gap is open in front; the back wall and tongue follow the hinge.
                            double inside = (sy - lip) / Math.Max(.01, gap);
                            double left = 101.5 + 4.8 * Math.Sin(inside * Math.PI);
                            if (sx < left) { row[target + 3] = 0; continue; }
                            double tongue = Clamp((inside - .56) * 2.3);
                            row[target] = (byte)(30 + tongue * 45);
                            row[target + 1] = (byte)(30 + tongue * 59);
                            row[target + 2] = (byte)(67 + tongue * 118);
                            row[target + 3] = 255;
                            continue;
                        }
                        double lift = gap * Clamp((137 - sy) / Math.Max(1, 137 - lip - gap));
                        int fromY = Math.Max(0, (int)Math.Round(sy - lift) - face.Y);
                        Buffer.BlockCopy(original, (fromY * face.Width + x) * 4, row, target, 4);
                    }
                    Marshal.Copy(row, 0, IntPtr.Add(bits.Scan0, y * bits.Stride), row.Length);
                }
            }
            finally { sprite.UnlockBits(bits); }
            return sprite;
        }

        private static Bitmap BellyWindow(Bitmap source)
        {
            Bitmap sprite = source.Clone(new Rectangle(Point.Empty, source.Size), PixelFormat.Format32bppArgb);
            for (int y = 198; y < 267; y++)
                for (int x = 88; x < 183; x++)
                {
                    double dx = (x - 135) / 47.0, dy = (y - 232) / 34.0;
                    double mask = Clamp(1 - dx * dx - dy * dy);
                    if (mask <= 0) continue;
                    Color c = sprite.GetPixel(x, y);
                    sprite.SetPixel(x, y, Color.FromArgb((int)(c.A * (1 - .53 * mask)), c));
                }
            return sprite;
        }

        private static double Clamp(double value) { return Math.Max(0, Math.Min(1, value)); }
        internal Bitmap Render(double clock, bool blinking, PointF gaze, double attention,
                               double faceRight, double jaw, bool hasFile, double swallow, double spit)
        {
            int frame = (int)Math.Round(Clamp(jaw) * (jaws.Length - 1));
            bool shut = blinking && frame == 0 && attention < .1;
            Bitmap source = hasFile ? (shut ? luminousBlink : luminousJaws[frame]) : (shut ? blink : jaws[frame]);
            using (Graphics g = Graphics.FromImage(surface))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.ScaleTransform(surface.Width / 288f, surface.Height / 368f);
                double chew = swallow >= 0 && swallow <= 1 ? Math.Sin(swallow * Math.PI * 3) * (1 - swallow) : 0;
                g.TranslateTransform(143, 350);
                float turn = (float)Math.Cos(faceRight * Math.PI);
                // Blend through a short three-quarter pose; avoid flattening the body to a line.
                if (Math.Abs(turn) < .48f) turn = turn < 0 ? -.48f : .48f;
                g.ScaleTransform(turn * (1f + (float)chew * .026f), 1f - (float)chew * .025f);
                g.RotateTransform((float)(-attention * 4.5 + (spit >= 0 ? 4 * Math.Sin(spit * 2 * Math.PI) : 0)));
                g.TranslateTransform(-143, -350);
                g.DrawImage(source, 0, 0, 288, 368);
                if (!shut && attention > .01) DrawGaze(g, gaze, attention, turn < 0);
                if (hasFile)
                {
                    float pulse = (float)(.5 + .5 * Math.Sin(clock * 3.3));
                    using (var halo = new GraphicsPath())
                    {
                        halo.AddEllipse(99, 203, 71, 55);
                        using (var light = new PathGradientBrush(halo))
                        {
                            light.CenterColor = Color.FromArgb((int)(82 + pulse * 32), 255, 249, 183);
                            light.SurroundColors = new[] { Color.Transparent };
                            g.FillPath(light, halo);
                        }
                    }
                    DrawPaper(g, 135, 230 + pulse * 2, .9f, -9, 220);
                    Spark(g, 109, 225, 2 + pulse * 2);
                    Spark(g, 155, 214, 4 - pulse);
                    Spark(g, 153, 244, 1.7f + pulse);
                }
                if (swallow >= 0 && swallow < .68)
                {
                    float t = (float)(swallow / .68);
                    float x = t < .45f ? 62 + 41 * t / .45f : 103 + 32 * (t - .45f) / .55f;
                    float y = t < .45f ? 66 + 18 * t / .45f : 84 + 146 * (t - .45f) / .55f;
                    DrawPaper(g, x, y, 1 - t * .45f, -26 + 48 * t, (int)(255 - 90 * t));
                }
            }
            return surface;
        }

        private static void DrawGaze(Graphics g, PointF gaze, double amount, bool reflected)
        {
            // Keep the photographed iris rim; replace its inner disk and move the pupil.
            using (var iris = new LinearGradientBrush(new Rectangle(117, 61, 13, 13),
                Color.FromArgb(181, 204, 108), Color.FromArgb(104, 144, 75), 68))
                g.FillEllipse(iris, 118.2f, 62.2f, 10.4f, 10.4f);
            float x = 123.2f + (float)(gaze.X * amount * 3.1) * (reflected ? -1 : 1);
            float y = 67.6f + (float)(gaze.Y * amount * 2.7);
            using (var ink = new SolidBrush(Color.FromArgb(23, 31, 21))) g.FillEllipse(ink, x - 3.4f, y - 3.8f, 6.8f, 7.6f);
            using (var shine = new SolidBrush(Color.FromArgb(235, 255, 255, 224))) g.FillEllipse(shine, x - 1.7f, y - 2.6f, 1.7f, 1.7f);
        }
        private static void DrawPaper(Graphics g, float x, float y, float scale, float angle, int alpha)
        {
            var state = g.Save();
            g.TranslateTransform(x, y);
            g.RotateTransform(angle);
            g.ScaleTransform(scale, scale);
            PointF[] leaf = { new PointF(-10,-13), new PointF(4,-13), new PointF(10,-7), new PointF(10,13), new PointF(-10,13) };
            using (var fill = new SolidBrush(Color.FromArgb(alpha, 255, 249, 215)))
            using (var line = new Pen(Color.FromArgb(alpha, 92, 133, 99), 1.5f))
            {
                g.FillPolygon(fill, leaf); g.DrawPolygon(line, leaf);
                g.DrawLines(line, new PointF[]{ new PointF(4,-12), new PointF(4,-7), new PointF(9,-7) });
                g.DrawLine(line, -6,-2,5,-2); g.DrawLine(line,-6,2,4,2); g.DrawLine(line,-6,6,1,6);
            }
            g.Restore(state);
        }
        private static void Spark(Graphics g, float x, float y, float radius)
        {
            using (var gold = new SolidBrush(Color.FromArgb(245, 255, 251, 203)))
                g.FillPolygon(gold, new PointF[] { new PointF(x,y-radius*1.4f),new PointF(x+1,y-1),new PointF(x+radius,y),
                    new PointF(x+1,y+1),new PointF(x,y+radius*1.4f),new PointF(x-1,y+1),new PointF(x-radius,y),new PointF(x-1,y-1) });
        }

        public void Dispose()
        {
            foreach (var b in jaws) b.Dispose();
            foreach (var b in luminousJaws) b.Dispose();
            blink.Dispose(); luminousBlink.Dispose(); surface.Dispose();
        }
    }
}
