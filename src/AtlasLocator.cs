using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;

namespace HellwormMap
{
    internal sealed class AtlasMatch
    {
        public AtlasRegion Region;
        public MapTransform Transform;
    }

    // Search north-up road shapes at several zoom levels. A binary comparison
    // narrows the search; independent quadrants of the grayscale terrain verify it.
    internal sealed class AtlasLocator
    {
        private const int CoarseWidth = 16;
        private static readonly byte[] BitCounts = MakeBitCounts();
        private readonly List<Reference> maps = new List<Reference>();

        private static byte[] MakeBitCounts()
        {
            var table = new byte[65536];
            for (int i = 1; i < table.Length; i++) table[i] = (byte)(table[i >> 1] + (i & 1));
            return table;
        }
        private sealed class Reference
        {
            public AtlasRegion Region;
            public PixelSums Original, Symbols;
            public readonly List<Level> Levels = new List<Level>();
        }
        private sealed class Level
        {
            public int Width, Height;
            public double Step;
            public byte[] Gray;
            public ushort[] Signs;
        }
        private struct Candidate
        {
            public Reference Map;
            public double X, Y, Span, Score;
        }
        private struct Correlation
        {
            private int n, x, y, xx, yy, xy;
            public void Add(int a, int b)
            {
                n++; x += a; y += b; xx += a * a; yy += b * b; xy += a * b;
            }
            public double Value()
            {
                if (n < 4) return 0;
                double vx = n * (double)xx - (double)x * x, vy = n * (double)yy - (double)y * y;
                if (vx < n * (double)n * 3 || vy < n * (double)n * 3) return 0;
                return (n * (double)xy - (double)x * y) / Math.Sqrt(vx * vy);
            }
        }
        private sealed class Template
        {
            public readonly int Width, Height;
            public readonly byte[] Gray;
            public readonly ushort[] Signs, Care;
            public readonly int Reliable, Light;
            public readonly double Aspect;

            public Template(MapFrame frame, int width)
            {
                Width = width; Aspect = (double)frame.Height / frame.Width;
                Height = Math.Max(1, (int)Math.Round(width * Aspect));
                Gray = new byte[Width * Height]; Signs = new ushort[Height]; Care = new ushort[Height];
                var input = new PixelSums(frame.Gray, frame.Width, frame.Height);
                Sample(input, Gray, Width, Height, 0, 0, frame.Width, frame.Height);
                if (Width != CoarseWidth) return;
                var means = new PixelSums(Gray, Width, Height);
                for (int y = 1; y < Height - 1; y++) {
                    for (int x = 1; x < Width - 1; x++) {
                        if (IsArrow(x, y)) continue;
                        int contrast = Contrast(Gray, means, Width, Height, x, y);
                        if (Math.Abs(contrast) < 3) continue;
                        Care[y] |= (ushort)(1 << x); Reliable++;
                        if (contrast > 0) { Signs[y] |= (ushort)(1 << x); Light++; }
                    }
                }
            }
            public bool IsArrow(int x, int y)
            {
                return Math.Abs((x + .5) / Width - .5) < .105 && Math.Abs((y + .5) / Height - .5) < .115;
            }
        }

        public AtlasLocator(string folder, IEnumerable<AtlasRegion> regions)
        {
            foreach (var region in regions) {
                var reference = new Reference { Region = region };
                using (var image = new Bitmap(Path.Combine(folder, region.Id + ".png"))) {
                    var frame = new MapFrame(image, Math.Max(image.Width, image.Height), false);
                    reference.Symbols = PrepareReference(frame);
                    reference.Original = new PixelSums(frame.Gray, frame.Width, frame.Height);
                }
                // The span is expressed in regional atlas pixels, independent of desktop DPI.
                for (double span = 32; span <= 550; span *= 1.16)
                    reference.Levels.Add(BuildLevel(reference, span / CoarseWidth));
                maps.Add(reference);
            }
        }
        private static PixelSums PrepareReference(MapFrame frame)
        {
            int w = frame.Width, h = frame.Height;
            var symbols = new PixelSums(frame.AtlasSymbols, w, h);
            var terrain = new byte[w * h];
            for (int i = 0; i < terrain.Length; i++)
                if (frame.AtlasSymbols[i] == 0) terrain[i] = frame.Gray[i];
            var sums = new PixelSums(terrain, w, h);
            // Replace reference-only ink for the coarse search. Fine verification
            // ignores those cells altogether because the covered terrain is unknown.
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) {
                int i = y * w + x;
                if (frame.AtlasSymbols[i] == 0) continue;
                for (int radius = 3; radius <= 48; radius *= 2) {
                    int l = Math.Max(0, x - radius), t = Math.Max(0, y - radius);
                    int r = Math.Min(w, x + radius + 1), b = Math.Min(h, y + radius + 1);
                    int area = (r - l) * (b - t), count = area - symbols.Total(l, t, r, b) / 255;
                    if (count < Math.Max(3, area / 8)) continue;
                    frame.Gray[i] = (byte)(sums.Total(l, t, r, b) / count); break;
                }
            }
            return symbols;
        }
        private static int Contrast(byte[] gray, PixelSums sums, int w, int h, int x, int y)
        {
            int l = Math.Max(0, x - 2), t = Math.Max(0, y - 2);
            int r = Math.Min(w, x + 3), b = Math.Min(h, y + 3);
            return gray[y * w + x] - sums.Total(l, t, r, b) / ((r - l) * (b - t));
        }
        private static void Sample(PixelSums source, byte[] output, int w, int h,
                                   double left, double top, double fieldW, double fieldH,
                                   PixelSums symbols = null, byte[] ink = null)
        {
            var edges = new int[w + 1];
            for (int x = 0; x <= w; x++) edges[x] = (int)(left + fieldW * x / w + .5);
            for (int y = 0; y < h; y++) {
                int t = (int)(top + fieldH * y / h + .5), b = (int)(top + fieldH * (y + 1) / h + .5);
                b = Math.Max(b, t + 1);
                for (int x = 0; x < w; x++) {
                    int l = edges[x], r = Math.Max(l + 1, edges[x + 1]);
                    int area = (r - l) * (b - t), i = y * w + x;
                    output[i] = (byte)(source.Total(l, t, r, b) / area);
                    if (ink != null) ink[i] = (byte)(symbols.Total(l, t, r, b) / area);
                }
            }
        }
        private static Level BuildLevel(Reference map, double step)
        {
            int w = (int)(map.Region.Size.Width / step), h = (int)(map.Region.Size.Height / step);
            var level = new Level { Step = step, Width = w, Height = h, Gray = new byte[w * h], Signs = new ushort[w * h] };
            Sample(map.Original, level.Gray, w, h, 0, 0, w * step, h * step);
            var sums = new PixelSums(level.Gray, w, h);
            for (int y = 0; y < h; y++) {
                int bits = 0;
                for (int x = w - 1; x >= 0; x--) {
                    bits = (bits << 1) | (Contrast(level.Gray, sums, w, h, x, y) > 0 ? 1 : 0);
                    level.Signs[y * w + x] = (ushort)bits;
                }
            }
            return level;
        }
        private static bool SamePlace(Candidate a, Candidate b)
        {
            double small = Math.Min(a.Span, b.Span);
            return a.Map == b.Map && Math.Abs(a.X - b.X) < small * .34 && Math.Abs(a.Y - b.Y) < small * .34 &&
                   Math.Max(a.Span, b.Span) < small * 1.35;
        }
        private static bool SameWorldPlace(Candidate a, Candidate b)
        {
            if (a.Map != b.Map) {
                MapTransform toA;
                if (!b.Map.Region.TryMapTo(a.Map.Region, out toA)) return false;
                var center = toA.Project(new PointF((float)b.X, (float)b.Y));
                b.Map = a.Map; b.X = center.X; b.Y = center.Y; b.Span *= toA.Scale;
            }
            return SamePlace(a, b);
        }
        private static void Keep(List<Candidate> best, Candidate candidate, int limit)
        {
            if (best.Count == limit && candidate.Score <= best[limit - 1].Score) return;
            for (int i = 0; i < best.Count; i++) {
                if (!SamePlace(best[i], candidate)) continue;
                if (best[i].Score >= candidate.Score) return;
                best.RemoveAt(i); break;
            }
            int place = 0;
            while (place < best.Count && best[place].Score > candidate.Score) place++;
            best.Insert(place, candidate);
            if (best.Count > limit) best.RemoveAt(limit);
        }
        private static void Scan(Reference map, Level level, Template q, List<Candidate> shortlist, CancellationToken cancel)
        {
            var local = new List<Candidate>();
            int allowed = (int)(q.Reliable * .32);
            for (int y = 0; y <= level.Height - q.Height; y++) {
                if ((y & 31) == 0) cancel.ThrowIfCancellationRequested();
                for (int x = 0; x <= level.Width - q.Width; x++) {
                    int baseIndex = y * level.Width + x, bad = 0;
                    for (int j = 1; j < q.Height - 1 && bad <= allowed; j++)
                        bad += BitCounts[(level.Signs[baseIndex + j * level.Width] ^ q.Signs[j]) & q.Care[j]];
                    if (bad > allowed) continue;
                    var corr = new Correlation();
                    for (int j = 1; j < q.Height - 1; j++) {
                        int src = baseIndex + j * level.Width, query = j * q.Width;
                        for (int i = 1; i < q.Width - 1; i++)
                            if ((q.Care[j] & (1 << i)) != 0) corr.Add(q.Gray[query + i], level.Gray[src + i]);
                    }
                    double score = .7 * corr.Value() + .3 * (1 - 2d * bad / q.Reliable);
                    if (score <= .40) continue;
                    var hit = new Candidate { Map = map, Span = level.Step * q.Width, Score = score,
                        X = (x + q.Width * .5) * level.Step, Y = (y + q.Height * .5) * level.Step };
                    Keep(local, hit, 3);
                }
            }
            foreach (var hit in local) Keep(shortlist, hit, 32);
        }
        private static double Verify(Template q, Candidate hit, byte[] patch, byte[] ink)
        {
            double w = hit.Span, h = w * q.Aspect, l = hit.X - w / 2, t = hit.Y - h / 2;
            if (w < q.Width || h < q.Height || l < 0 || t < 0 ||
                l + w > hit.Map.Region.Size.Width || t + h > hit.Map.Region.Size.Height) return -1;
            Sample(hit.Map.Original, patch, q.Width, q.Height, l, t, w, h, hit.Map.Symbols, ink);
            var quadrant = new Correlation[4]; var total = new Correlation();
            int used = 0;
            for (int y = 1; y < q.Height - 1; y++)
                for (int x = 1; x < q.Width - 1; x++) {
                    if (q.IsArrow(x, y) || ink[y * q.Width + x] > 40) continue;
                    int i = y * q.Width + x, k = (x < q.Width / 2 ? 0 : 1) + (y < q.Height / 2 ? 0 : 2);
                    total.Add(q.Gray[i], patch[i]); quadrant[k].Add(q.Gray[i], patch[i]); used++;
                }
            if (used < (q.Width - 2) * (q.Height - 2) * .55) return -1;
            double sum = 0; int support = 0;
            foreach (var part in quadrant) {
                double r = part.Value(); sum += r; if (r >= .43) support++;
            }
            return .45 * total.Value() + .55 * sum / 4 - (support < 3 ? .18 : 0);
        }
        private static Candidate Refine(Template q, Candidate seed, CancellationToken cancel)
        {
            var pixel = new byte[q.Gray.Length]; var ink = new byte[q.Gray.Length];
            var best = seed; best.Score = Verify(q, best, pixel, ink);
            double step = seed.Span / 26, zoom = .056;
            for (int pass = 0; pass < 3; pass++) {
                cancel.ThrowIfCancellationRequested();
                var center = best;
                for (int scale = -1; scale <= 1; scale++)
                    for (int y = -1; y <= 1; y++)
                        for (int x = -1; x <= 1; x++) {
                            var next = center; next.X += x * step; next.Y += y * step;
                            next.Span *= 1 + scale * zoom;
                            next.Score = Verify(q, next, pixel, ink);
                            if (next.Score > best.Score) best = next;
                        }
                step *= .5; zoom *= .5;
            }
            return best;
        }
        public AtlasMatch Find(MapFrame frame, Size viewport, CancellationToken cancel)
        {
            double aspect = (double)frame.Height / frame.Width;
            if (!frame.Tide.Any || aspect < .4 || aspect > 1.65 || frame.Width < 32 || frame.Height < 24) return null;
            var q = new Template(frame, CoarseWidth);
            if (q.Reliable < q.Width * q.Height * .27 || q.Light < 10 || q.Reliable - q.Light < 10) return null;
            var list = new List<Candidate>();
            foreach (var map in maps)
                foreach (var level in map.Levels) Scan(map, level, q, list, cancel);
            var fine = new Template(frame, 30); var ranked = new List<Candidate>();
            foreach (var hit in list) Keep(ranked, Refine(fine, hit, cancel), 32);
            if (ranked.Count == 0 || ranked[0].Score < .67) return null;
            var winner = ranked[0];
            // Neighbouring regional images can contain the same border roads. When the
            // fit is nearly exact, compare the residuals while keeping an absolute gap.
            double minGap = Math.Max(.03, Math.Min(.07, (1 - winner.Score) * .5));
            for (int i = 1; i < ranked.Count && winner.Score - ranked[i].Score < minGap; i++)
                if (!SameWorldPlace(winner, ranked[i])) return null;
            return MatchViewport(winner, viewport);
        }
        private AtlasMatch MatchViewport(Candidate winner, Size viewport)
        {
            var basis = winner.Map.Region;
            var pose = MapTransform.FromCenter(winner.X, winner.Y, winner.Span, viewport);
            var match = new AtlasMatch { Region = basis, Transform = pose };
            double nearest = Double.PositiveInfinity;
            foreach (var map in maps) {
                MapTransform registration;
                if (!map.Region.TryMapTo(basis, out registration)) continue;
                var onScreen = registration.Then(pose);
                foreach (var site in map.Region.Sites) {
                    var p = onScreen.Project(site);
                    if (p.X < 0 || p.Y < 0 || p.X >= viewport.Width || p.Y >= viewport.Height) continue;
                    double dx = p.X - viewport.Width * .5, dy = p.Y - viewport.Height * .5;
                    double distance = dx * dx + dy * dy;
                    if (distance >= nearest) continue;
                    nearest = distance; match.Region = map.Region; match.Transform = onScreen;
                }
            }
            return match;
        }
    }
}
