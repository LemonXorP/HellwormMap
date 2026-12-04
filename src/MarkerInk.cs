using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace HellwormMap
{
    // The desktop and the player see the same rings. Leave some of the game
    // visible through even their strongest pixels so the next sample can undo
    // the blend using the current terrain, including while the player moves.
    internal sealed class MarkerInk
    {
        internal const byte DisplayOpacity = 224;
        private struct Pixel
        {
            public int X, Y;
            public byte R, G, B, Remaining;
            public bool Gold, Border;
        }
        private readonly List<Pixel> pixels = new List<Pixel>();
        private Rectangle screen;
        private byte[] row = new byte[0];
        private int goldCount, borderCount;

        private static byte DisplayValue(int premultiplied)
        {
            return (byte)((premultiplied * DisplayOpacity + 127) / 255);
        }
        public void Remember(Bitmap layer, Rectangle location)
        {
            screen = location; pixels.Clear(); goldCount = borderCount = 0;
            int length = layer.Width * 4;
            if (row.Length < length) row = new byte[length];
            var data = layer.LockBits(new Rectangle(Point.Empty, layer.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try {
                for (int y = 0; y < layer.Height; y++) {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, length);
                    for (int i = 0; i < length; i += 4) {
                        int a = row[i + 3];
                        if (a == 0) continue;
                        int b = row[i], g = row[i + 1], r = row[i + 2];
                        var p = new Pixel { X = i / 4, Y = y, B = DisplayValue(b), G = DisplayValue(g),
                            R = DisplayValue(r), Remaining = (byte)(255 - DisplayValue(a)),
                            Gold = a >= 220 && r > 185 && g - b > 45,
                            Border = a >= 160 && r < 68 && g < 58 && b < 48 };
                        if (p.Gold) goldCount++;
                        if (p.Border) borderCount++;
                        pixels.Add(p);
                    }
                }
            } finally { layer.UnlockBits(data); }
        }

        private static bool WithinBlend(int value, int foreground, int remaining)
        {
            return value >= foreground - 3 && value <= foreground + remaining + 3;
        }
        private static bool Matches(int rgb, Pixel p)
        {
            return WithinBlend((rgb >> 16) & 255, p.R, p.Remaining) &&
                   WithinBlend((rgb >> 8) & 255, p.G, p.Remaining) &&
                   WithinBlend(rgb & 255, p.B, p.Remaining);
        }
        private bool AppearsIn(BitmapData frame)
        {
            // Some capture paths omit layered windows. Check for both the gold
            // stroke and its dark outline before correcting any terrain pixels.
            int gold = 0, border = 0;
            foreach (var p in pixels) {
                if (!p.Gold && !p.Border) continue;
                int rgb = Marshal.ReadInt32(frame.Scan0, p.Y * frame.Stride + p.X * 4);
                if (!Matches(rgb, p)) continue;
                if (p.Gold) gold++;
                if (p.Border) border++;
            }
            return gold > 0 && border > 0 && gold * 3 >= goldCount * 2 && border * 3 >= borderCount * 2;
        }
        private static int Background(int value, int foreground, int remaining)
        {
            return Math.Max(0, Math.Min(255, ((value - foreground) * 255 + remaining / 2) / remaining));
        }
        public void RemoveFrom(Bitmap capture, Rectangle location)
        {
            if (location != screen || capture.Size != screen.Size || goldCount == 0 || borderCount == 0) return;
            var data = capture.LockBits(new Rectangle(Point.Empty, capture.Size), ImageLockMode.ReadWrite, PixelFormat.Format32bppRgb);
            try {
                if (!AppearsIn(data)) return;
                foreach (var p in pixels) {
                    int offset = p.Y * data.Stride + p.X * 4;
                    int rgb = Marshal.ReadInt32(data.Scan0, offset);
                    if (!Matches(rgb, p)) continue;
                    int r = Background((rgb >> 16) & 255, p.R, p.Remaining);
                    int g = Background((rgb >> 8) & 255, p.G, p.Remaining);
                    int b = Background(rgb & 255, p.B, p.Remaining);
                    Marshal.WriteInt32(data.Scan0, offset, (rgb & unchecked((int)0xff000000)) | (r << 16) | (g << 8) | b);
                }
            } finally { capture.UnlockBits(data); }
        }
    }
}
