using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace HellwormMap
{
    // A summed-area table lets both the atlas search and the colour mask sample
    // rectangular neighbourhoods without repeatedly traversing their pixels.
    internal sealed class PixelSums
    {
        private readonly int stride;
        private readonly int[] sums;
        public PixelSums(byte[] pixels, int width, int height)
        {
            stride = width + 1; sums = new int[stride * (height + 1)];
            for (int y = 0; y < height; y++) {
                int row = 0;
                for (int x = 0; x < width; x++) {
                    row += pixels[y * width + x];
                    sums[(y + 1) * stride + x + 1] = sums[y * stride + x + 1] + row;
                }
            }
        }
        public int Total(int left, int top, int right, int bottom)
        {
            return sums[bottom * stride + right] - sums[top * stride + right]
                 - sums[bottom * stride + left] + sums[top * stride + left];
        }
    }

    internal sealed class HelltideMask
    {
        private readonly int width, height;
        private readonly byte[] cells;
        public readonly bool Any;

        // Helltide background is red-brown. Neutral parchment is ochre, with
        // comparable red-green and green-blue differences.
        public static bool IsRed(int r, int g, int b)
        {
            int rg = r - g;
            return r >= 36 && g > 6 && r < 250 && rg >= 14 && 100 * rg >= 16 * r &&
                   100 * (r - b) > 18 * r && 100 * rg > 145 * Math.Max(0, g - b) + 400;
        }

        public HelltideMask(byte[] red, int sourceWidth, int sourceHeight)
        {
            double scale = Math.Min(1, 80.0 / Math.Max(sourceWidth, sourceHeight));
            width = Math.Max(1, (int)Math.Round(sourceWidth * scale));
            height = Math.Max(1, (int)Math.Round(sourceHeight * scale));
            var evidence = new byte[width * height];
            var pixels = new PixelSums(red, sourceWidth, sourceHeight);
            for (int y = 0; y < height; y++) {
                int y0 = y * sourceHeight / height, y1 = (y + 1) * sourceHeight / height;
                for (int x = 0; x < width; x++) {
                    int x0 = x * sourceWidth / width, x1 = (x + 1) * sourceWidth / width;
                    int count = pixels.Total(x0, y0, x1, y1);
                    evidence[y * width + x] = (byte)(100 * count / ((x1 - x0) * (y1 - y0)));
                }
            }
            // Red text and enemy pips have too little continuous background. Fill
            // short gaps surrounded by red so that pale walkable paths are included.
            var sums = new PixelSums(evidence, width, height);
            var seeds = new byte[evidence.Length];
            int reach = Math.Max(4, Math.Min(width, height) / 9);
            int countSeeds = 0;
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    int i = y * width + x;
                    if (evidence[i] < 18 || Average(sums, x, y, 1) < 22 ||
                        Average(sums, x, y, reach) < 12) continue;
                    seeds[i] = 1; countSeeds++;
                }
            }
            cells = new byte[seeds.Length];
            if (countSeeds < 12) return;
            // Discard isolated marks before closing holes in the terrain tint.
            var queue = new int[seeds.Length];
            int minArea = Math.Max(8, (int)Math.Ceiling(width * height * .005));
            for (int i = 0; i < seeds.Length; i++) {
                if (seeds[i] != 1) continue;
                int head = 0, tail = 1; queue[0] = i; seeds[i] = 2;
                while (head < tail) {
                    int v = queue[head++], x = v % width;
                    if (x > 0) Enqueue(v - 1, seeds, queue, ref tail);
                    if (x + 1 < width) Enqueue(v + 1, seeds, queue, ref tail);
                    if (v >= width) Enqueue(v - width, seeds, queue, ref tail);
                    if (v + width < seeds.Length) Enqueue(v + width, seeds, queue, ref tail);
                }
                if (tail >= minArea) for (int j = 0; j < tail; j++) cells[queue[j]] = 1;
            }
            if (Array.IndexOf(cells, (byte)1) < 0) return;
            int gap = Math.Max(2, Math.Min(width, height) / 14);
            var observed = cells;
            cells = Morph(Morph(observed, gap, true), gap, false);
            FillWideRoads(observed);
            Any = true;
        }

        private void FillWideRoads(byte[] observed)
        {
            // A pale junction can interrupt the tint even when both roadsides
            // are visible. Fill only inside the convex hull of nearby observed
            // tint. A single tinted side at a zone or crop boundary cannot fill it.
            int reach = (int)Math.Ceiling(Math.Min(width, height) * .25);
            var left = new int[height];
            var right = new int[height];
            for (int x = 0; x < width; x++) {
                int first = Math.Max(0, x - reach), last = Math.Min(width - 1, x + reach);
                for (int row = 0; row < height; row++) {
                    left[row] = width; right[row] = -1;
                    for (int col = first; col <= last; col++) {
                        if (observed[row * width + col] == 0) continue;
                        left[row] = Math.Min(left[row], col); right[row] = col;
                    }
                }
                for (int y = 0; y < height; y++) {
                    if (cells[y * width + x] != 0) continue;
                    double upperLeft, upperRight, lowerLeft, lowerRight;
                    Slopes(left, right, x, y, Math.Max(0, y - reach), y - 1, out upperLeft, out upperRight);
                    Slopes(left, right, x, y, y + 1, Math.Min(height - 1, y + reach), out lowerLeft, out lowerRight);
                    if (Double.IsNegativeInfinity(upperRight) || Double.IsNegativeInfinity(lowerRight)) continue;
                    // A segment linking an upper and a lower sample crosses this
                    // row to the left/right according to the sign of their slope sum.
                    if ((left[y] < x || upperLeft + lowerLeft < 0) &&
                        (right[y] > x || upperRight + lowerRight > 0)) cells[y * width + x] = 1;
                }
            }
        }
        private static void Slopes(int[] left, int[] right, int x, int y, int first, int last,
                                   out double minimum, out double maximum)
        {
            minimum = Double.PositiveInfinity; maximum = Double.NegativeInfinity;
            for (int row = first; row <= last; row++) {
                if (right[row] < 0) continue;
                double distance = Math.Abs(row - y);
                minimum = Math.Min(minimum, (left[row] - x) / distance);
                maximum = Math.Max(maximum, (right[row] - x) / distance);
            }
        }
        private static void Enqueue(int i, byte[] seeds, int[] queue, ref int tail)
        {
            if (seeds[i] != 1) return;
            seeds[i] = 2; queue[tail++] = i;
        }
        private double Average(PixelSums sums, int x, int y, int r)
        {
            int l = Math.Max(0, x - r), t = Math.Max(0, y - r);
            int h = Math.Min(height, y + r + 1), w = Math.Min(width, x + r + 1);
            return (double)sums.Total(l, t, w, h) / ((w - l) * (h - t));
        }
        private byte[] Morph(byte[] input, int radius, bool dilate)
        {
            var sums = new PixelSums(input, width, height);
            var result = new byte[input.Length];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++) {
                    double level = Average(sums, x, y, radius);
                    if (dilate ? level > 0 : level == 1) result[y * width + x] = 1;
                }
            return result;
        }
        public bool Contains(PointF p, Size size)
        {
            if (!Any || p.X < 0 || p.Y < 0 || p.X >= size.Width || p.Y >= size.Height) return false;
            int x = Math.Min(width - 1, (int)(p.X * width / size.Width));
            int y = Math.Min(height - 1, (int)(p.Y * height / size.Height));
            return cells[y * width + x] != 0;
        }
        public void Clip(Graphics g, Size size)
        {
            float dx = (float)size.Width / width, dy = (float)size.Height / height;
            using (var path = new GraphicsPath(FillMode.Winding)) {
                for (int y = 0; y < height; y++) {
                    for (int x = 0; x < width;) {
                        if (cells[y * width + x] == 0) { x++; continue; }
                        int start = x++;
                        while (x < width && cells[y * width + x] != 0) x++;
                        path.AddRectangle(RectangleF.FromLTRB(start * dx, y * dy, x * dx, (y + 1) * dy));
                    }
                }
                g.SetClip(path, CombineMode.Intersect);
            }
        }
    }
}
