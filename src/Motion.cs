using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace HellwormMap
{
    // Only the user-selected minimap crop is sampled. Grayscale patches compare
    // terrain between frames. The center arrow and the fixed frame are excluded.
    internal sealed class MapFrame
    {
        public readonly int Width, Height;
        public readonly float PixelX, PixelY;
        public readonly byte[] Gray;
        public readonly HelltideMask Tide;
        internal readonly byte[] AtlasSymbols;

        public MapFrame(Bitmap crop) : this(crop, 224, true) { }

        internal MapFrame(Bitmap crop, int maxEdge, bool readTint)
        {
            float ratio = Math.Min(1f, (float)maxEdge / Math.Max(crop.Width, crop.Height));
            Width = Math.Max(1, (int)Math.Round(crop.Width * ratio));
            Height = Math.Max(1, (int)Math.Round(crop.Height * ratio));
            PixelX = (float)crop.Width / Width;
            PixelY = (float)crop.Height / Height;
            Gray = new byte[Width * Height];
            var red = readTint ? new byte[Gray.Length] : null;
            if (!readTint) AtlasSymbols = new byte[Gray.Length];
            using (var small = new Bitmap(Width, Height, PixelFormat.Format32bppRgb)) {
                using (Graphics g = Graphics.FromImage(small)) {
                    g.InterpolationMode = InterpolationMode.Bilinear;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(crop, new Rectangle(0, 0, Width, Height), 0, 0, crop.Width, crop.Height, GraphicsUnit.Pixel);
                }
                var bits = small.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, small.PixelFormat);
                try {
                    var row = new byte[Width * 4];
                    for (int y = 0; y < Height; ++y) {
                        Marshal.Copy(IntPtr.Add(bits.Scan0, y * bits.Stride), row, 0, row.Length);
                        for (int x = 0; x < Width; ++x) {
                            int k = x * 4;
                            Gray[y * Width + x] = (byte)((row[k] + 2 * row[k + 1] + row[k + 2]) / 4);
                            if (readTint && HelltideMask.IsRed(row[k + 2], row[k + 1], row[k]))
                                red[y * Width + x] = 1;
                            if (!readTint) {
                                int r = row[k + 2], g2 = row[k + 1], b = row[k];
                                // Baked cyan waypoints and white lettering cover terrain in the reference maps.
                                if ((b > 93 && b > r + 8) || (Math.Min(r, Math.Min(g2, b)) >= 160 &&
                                    Math.Max(r, Math.Max(g2, b)) - Math.Min(r, Math.Min(g2, b)) < 26))
                                    AtlasSymbols[y * Width + x] = 255;
                            }
                        }
                    }
                } finally { small.UnlockBits(bits); }
            }
            if (readTint) Tide = new HelltideMask(red, Width, Height);
        }
    }

    internal sealed class TerrainTracker
    {
        private const int HalfPatch = 6, Samples = 49;
        private sealed class Patch
        {
            public int X, Y, Sector;
            public readonly int[] Values = new int[Samples];
            public double InverseNorm;
        }
        private struct Vote { public float X, Y; public int Sector; }

        private MapFrame keyframe;
        private List<Patch> patches;
        private PointF keyOffset;

        public TerrainTracker(MapFrame initial)
        {
            SetKeyframe(initial, PointF.Empty);
        }

        public bool HasTexture { get { return patches.Count >= 4; } }

        private static double CornerStrength(MapFrame f, int cx, int cy)
        {
            int xx = 0, yy = 0, xy = 0;
            for (int y = -4; y <= 4; y += 2) {
                for (int x = -4; x <= 4; x += 2) {
                    int i = (cy + y) * f.Width + cx + x;
                    int dx = f.Gray[i + 1] - f.Gray[i - 1];
                    int dy = f.Gray[i + f.Width] - f.Gray[i - f.Width];
                    xx += dx * dx; yy += dy * dy; xy += dx * dy;
                }
            }
            return (xx * (double)yy - xy * (double)xy) / Math.Max(1, xx + yy);
        }

        private static List<Patch> FindPatches(MapFrame f)
        {
            var result = new List<Patch>();
            int padX = Math.Max(9, f.Width / 10), padY = Math.Max(9, f.Height / 10);
            for (int row = 0; row < 3; row++) {
                for (int col = 0; col < 4; col++) {
                    double best = 140;
                    var p = new Patch();
                    int left = padX + (f.Width - 2 * padX) * col / 4;
                    int right = padX + (f.Width - 2 * padX) * (col + 1) / 4;
                    int top = padY + (f.Height - 2 * padY) * row / 3;
                    int bottom = padY + (f.Height - 2 * padY) * (row + 1) / 3;
                    for (int y = top; y < bottom; y += 3) {
                        for (int x = left; x < right; x += 3) {
                            if (Math.Abs(x - f.Width / 2) < f.Width * .13 && Math.Abs(y - f.Height / 2) < f.Height * .13) continue;
                            double score = CornerStrength(f, x, y);
                            if (score > best) { best = score; p.X = x; p.Y = y; }
                        }
                    }
                    if (p.X == 0) continue;
                    p.Sector = (p.X >= f.Width / 2 ? 1 : 0) + (p.Y >= f.Height / 2 ? 2 : 0);
                    int n = 0, sum = 0;
                    for (int y = -HalfPatch; y <= HalfPatch; y += 2) {
                        for (int x = -HalfPatch; x <= HalfPatch; x += 2) {
                            int value = f.Gray[(p.Y + y) * f.Width + p.X + x];
                            p.Values[n++] = value; sum += value;
                        }
                    }
                    double norm = 0;
                    for (int i = 0; i < Samples; ++i) {
                        p.Values[i] = p.Values[i] * Samples - sum;
                        norm += (double)p.Values[i] * p.Values[i];
                    }
                    if (norm < Samples * Samples * Samples * 12d) continue;
                    p.InverseNorm = Math.Sqrt(Samples / norm);
                    result.Add(p);
                }
            }
            return result;
        }

        private static double Correlation(Patch p, MapFrame f, int cx, int cy)
        {
            int n = 0, sum = 0, squares = 0, dot = 0;
            for (int y = cy - HalfPatch; y <= cy + HalfPatch; y += 2) {
                int start = y * f.Width + cx - HalfPatch;
                for (int i = start; i <= start + HalfPatch * 2; i += 2) {
                    int v = f.Gray[i];
                    sum += v; squares += v * v; dot += p.Values[n++] * v;
                }
            }
            int variance = Samples * squares - sum * sum;
            return variance <= 0 ? 0 : dot * p.InverseNorm / Math.Sqrt(variance);
        }

        private static float Fraction(double before, double peak, double after)
        {
            double curve = 2 * (before - 2 * peak + after);
            return curve >= -0.0001 ? 0 : (float)Math.Max(-0.5, Math.Min(0.5, (before - after) / curve));
        }

        private static bool Locate(Patch p, MapFrame f, int range, out Vote vote)
        {
            vote = new Vote();
            int left = Math.Max(HalfPatch + 1, p.X - range), right = Math.Min(f.Width - HalfPatch - 2, p.X + range);
            int top = Math.Max(HalfPatch + 1, p.Y - range), bottom = Math.Min(f.Height - HalfPatch - 2, p.Y + range);
            int bx = p.X, by = p.Y;
            double best = Correlation(p, f, bx, by);
            // Preserve the exact zero-displacement solution even on an odd search grid.
            for (int y = top; y <= bottom; y += 2) {
                for (int x = left; x <= right; x += 2) {
                    double score = Correlation(p, f, x, y);
                    if (score > best) { best = score; bx = x; by = y; }
                }
            }
            int coarseX = bx, coarseY = by;
            for (int y = Math.Max(top, coarseY - 2); y <= Math.Min(bottom, coarseY + 2); y++) {
                for (int x = Math.Max(left, coarseX - 2); x <= Math.Min(right, coarseX + 2); x++) {
                    double score = Correlation(p, f, x, y);
                    if (score > best) { best = score; bx = x; by = y; }
                }
            }
            if (best < 0.79) return false;
            vote.X = bx - p.X + Fraction(Correlation(p, f, bx - 1, by), best, Correlation(p, f, bx + 1, by));
            vote.Y = by - p.Y + Fraction(Correlation(p, f, bx, by - 1), best, Correlation(p, f, bx, by + 1));
            vote.Sector = p.Sector;
            return true;
        }

        private void SetKeyframe(MapFrame frame, PointF offset)
        {
            keyframe = frame; keyOffset = offset; patches = FindPatches(frame);
        }

        public bool TryTrack(MapFrame current, out PointF offset)
        {
            offset = PointF.Empty;
            if (!HasTexture || current.Width != keyframe.Width || current.Height != keyframe.Height) return false;
            int range = Math.Min(28, Math.Min(current.Width, current.Height) / 5);
            var votes = new List<Vote>();
            foreach (var p in patches) {
                Vote v;
                if (Locate(p, current, range, out v)) votes.Add(v);
            }
            int required = Math.Max(4, (patches.Count + 1) / 2);
            int bestCount = 0;
            float dx = 0, dy = 0;
            foreach (var v in votes) {
                var xs = new List<float>(); var ys = new List<float>(); int sectors = 0;
                foreach (var n in votes) {
                    if (Math.Abs(n.X - v.X) > 1.6 || Math.Abs(n.Y - v.Y) > 1.6) continue;
                    xs.Add(n.X); ys.Add(n.Y); sectors |= 1 << n.Sector;
                }
                if (xs.Count <= bestCount || xs.Count < required || (sectors & (sectors - 1)) == 0) continue;
                xs.Sort(); ys.Sort();
                int mid = xs.Count / 2, lower = (xs.Count - 1) / 2;
                dx = (xs[mid] + xs[lower]) / 2; dy = (ys[mid] + ys[lower]) / 2; bestCount = xs.Count;
            }
            if (bestCount < required) return false;
            offset = new PointF(keyOffset.X + dx * current.PixelX, keyOffset.Y + dy * current.PixelY);
            // Compare to the same reference for small movements, avoiding per-frame rounding drift.
            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) >= Math.Max(4, range / 3)) {
                var next = FindPatches(current);
                if (next.Count < 4) return false;
                keyframe = current; keyOffset = offset; patches = next;
            }
            return true;
        }
    }
}
