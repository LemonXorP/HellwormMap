using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HellwormMap
{
    internal static class Checks
    {
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr devmode, int flags, uint access, IntPtr security);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int Size; public string Reserved, Desktop, Title;
            public uint X, Y, Width, Height, Columns, Rows, Attributes, Flags;
            public ushort Show, ReservedBytes; public IntPtr Data, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo { public IntPtr Process, Thread; public int Id, ThreadId; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string app, System.Text.StringBuilder command, IntPtr procSecurity,
            IntPtr threadSecurity, bool inherit, uint flags, IntPtr env, string directory, ref StartupInfo startup,
            out ProcessInfo process);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int which);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out int exitCode);

        private static int OnPrivateDesktop(string folder)
        {
            // Launch on a non-input desktop from the outset; STA initialization may already own a window.
            var name = "HellwormMapTest_" + Guid.NewGuid().ToString("N");
            var desktop = CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x01ff, IntPtr.Zero);
            Check(desktop != IntPtr.Zero, "Private test desktop unavailable");
            try {
                var info = new StartupInfo { Size = Marshal.SizeOf(typeof(StartupInfo)), Desktop = name,
                    Flags = 0x100, Input = GetStdHandle(-10), Output = GetStdHandle(-11), Error = GetStdHandle(-12) };
                string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
                var command = new System.Text.StringBuilder("\"" + exe + "\" \"" + folder + "\" --isolated");
                ProcessInfo child;
                if (!CreateProcess(exe, command, IntPtr.Zero, IntPtr.Zero, true, 0, IntPtr.Zero, null, ref info, out child))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                try {
                    if (WaitForSingleObject(child.Process, 30000) != 0) {
                        using (var process = Process.GetProcessById(child.Id)) process.Kill();
                        throw new TimeoutException("UI check timed out");
                    }
                    int code;
                    Check(GetExitCodeProcess(child.Process, out code), "Failed to read UI check result");
                    return code;
                } finally { CloseHandle(child.Thread); CloseHandle(child.Process); }
            } finally { CloseDesktop(desktop); }
        }

        private static void Check(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException(what);
        }
        private static double Distance(PointF a, PointF b)
        {
            return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        }
        private static MapTransform CheckProjection()
        {
            var a = new PointF(500, 400); var b = new PointF(550, 422);
            var ma = new PointF(60, 71); var mb = new PointF(172, 122);
            var size = new Size(235, 197); MapTransform fit, invalid;
            Check(!MapTransform.Fit(a, a, ma, mb, size, out invalid), "Repeated source landmark accepted");
            Check(!MapTransform.Fit(a, b, ma, ma, size, out invalid), "Repeated minimap landmark accepted");
            Check(MapTransform.Fit(a, b, ma, mb, size, out fit), "Two-landmark fit failed");
            Check(Distance(fit.Project(a), ma) < .001 && Distance(fit.Project(b), mb) < .001, "Landmark mapping");
            Check(Distance(fit.Shift(-15, 12).Project(a), new PointF(45, 83)) < .001, "Shift direction");
            return fit;
        }
        private static Bitmap Crop(Bitmap source, RectangleF sourceArea, Size size, bool icons)
        {
            var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(bmp)) {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(source, new Rectangle(0, 0, size.Width, size.Height), sourceArea.X, sourceArea.Y,
                    sourceArea.Width, sourceArea.Height, GraphicsUnit.Pixel);
                if (icons) {
                    using (var tint = new SolidBrush(Color.FromArgb(22, 115, 38, 23))) g.FillRectangle(tint, 0, 0, size.Width, size.Height);
                    g.FillPolygon(Brushes.White, new[] { new Point(size.Width / 2, size.Height / 2 - 7),
                        new Point(size.Width / 2 - 5, size.Height / 2 + 5), new Point(size.Width / 2 + 5, size.Height / 2 + 5) });
                    g.DrawRectangle(Pens.Gold, 1, 1, size.Width - 3, size.Height - 3);
                }
            }
            return bmp;
        }
        private static void CheckMotion(Bitmap terrain, Size size)
        {
            var area = new RectangleF(625, 410, 212, 170);
            Func<float, float, MapFrame> frame = (dx, dy) => {
                var shifted = area; shifted.Offset(dx, dy);
                using (var img = Crop(terrain, shifted, size, true)) return new MapFrame(img);
            };
            var initial = frame(0, 0); var tracker = new TerrainTracker(initial);
            Check(tracker.HasTexture, "Terrain not recognized");
            PointF offset;
            Check(tracker.TryTrack(initial, out offset) && Distance(offset, PointF.Empty) < .3, "Stationary drift");
            var clock = Stopwatch.StartNew();
            double worst = 0;
            for (int i = 1; i <= 38; i++) {
                float dx = (float)(i <= 24 ? 2.72 * i : 2.72 * (48 - i));
                float dy = (float)(9 * Math.Sin(i / 4.0));
                Check(tracker.TryTrack(frame(dx, dy), out offset), "Lost continuous terrain at frame " + i);
                var expected = new PointF(-dx * size.Width / area.Width, -dy * size.Height / area.Height);
                worst = Math.Max(worst, Distance(offset, expected));
            }
            Check(worst < 3.2, "Motion drift (" + worst + " px)");
            using (var black = new Bitmap(size.Width, size.Height)) {
                Check(!tracker.TryTrack(new MapFrame(black), out offset), "Black loading screen accepted");
                Check(!new TerrainTracker(new MapFrame(black)).HasTexture, "Blank calibration accepted");
            }
            using (var distant = Crop(terrain, new RectangleF(1030, 645, 212, 170), size, true))
                Check(!tracker.TryTrack(new MapFrame(distant), out offset), "Teleport accepted");
            using (var zoomed = Crop(terrain, new RectangleF(655, 433, 126, 100), size, true))
                Check(!tracker.TryTrack(new MapFrame(zoomed), out offset), "Changed zoom accepted");
            Console.WriteLine("{0}x{1} replay: max error {2:F2} px, {3:F1} ms/frame incl. render",
                              size.Width, size.Height, worst, clock.Elapsed.TotalMilliseconds / 38);
        }
        private static void CheckOverlay(MapTransform fit)
        {
            var size = new Size(235, 197); var site = new PointF(500, 400);
            var tide = new HelltideMask(Enumerable.Repeat((byte)1, 80 * 60).ToArray(), 80, 60);
            using (var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp)) {
                Check(Overlay.DrawSites(g, size, new[] { site }, fit, tide) == 1, "Visible projection omitted");
                Check(bmp.GetPixel(0, 0).A == 0 && bmp.GetPixel(60, 71).A > 0, "Alpha mask");
            }
            var desktop = SystemInformation.VirtualScreen;
            var box = new Rectangle(desktop.Left - 512, desktop.Top - 384, size.Width, size.Height);
            using (var layer = new Overlay())
            using (var cover = new Form { TopMost = true, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None,
                       StartPosition = FormStartPosition.Manual, Bounds = box }) {
                var previousFocus = GetForegroundWindow();
                Check(layer.PaintSites(box, new[] { site }, fit, tide) == 1 && layer.Visible && layer.Bounds == box, "Native overlay placement");
                uint affinity;
                if (GetWindowDisplayAffinity(layer.Handle, out affinity))
                    Check(affinity == 0, "Visible marker window was excluded from desktop capture");
                Check(GetForegroundWindow() == previousFocus, "Overlay took focus");
                int styles = GetWindowLong(layer.Handle, -20);
                Check((styles & 0x08080020) == 0x08080020, "Missing passive window styles");
                Check(SendMessage(layer.Handle, 0x84, IntPtr.Zero, IntPtr.Zero).ToInt32() == -1, "Hit test intercepted input");
                // A second topmost window can overtake the game overlay after it is shown.
                cover.Show(); cover.Activate();
                Check(IsAbove(cover.Handle, layer.Handle), "The competing window did not cover the rings");
                var foreground = GetForegroundWindow(); var active = GetActiveWindow();
                Check(active == cover.Handle, "Focus control did not activate on the private desktop");
                Check(layer.PaintSites(box, new[] { site }, fit, tide) == 1 && IsAbove(layer.Handle, cover.Handle),
                    "Rings stayed behind another topmost window after a redraw");
                Check(GetActiveWindow() == active && GetForegroundWindow() == foreground, "Restacking took input focus");
                Check(layer.Bounds == box && SendMessage(layer.Handle, 0x84, IntPtr.Zero, IntPtr.Zero).ToInt32() == -1,
                    "Restacking changed bounds or intercepted clicks");
                Check(layer.PaintSites(box, new[] { site }, fit.Shift(5000, 5000), tide) == 0 && !layer.Visible,
                    "Offscreen markers left a visible overlay");
                Check(layer.PaintSites(box, new[] { site }, fit, tide) == 1 && layer.Visible && IsAbove(layer.Handle, cover.Handle),
                    "Reappearing overlay did not return to the top");
            }
        }
        private static bool IsAbove(IntPtr upper, IntPtr lower)
        {
            const uint previousInZOrder = 3;
            for (var w = GetWindow(lower, previousInZOrder); w != IntPtr.Zero; w = GetWindow(w, previousInZOrder))
                if (w == upper) return true;
            return false;
        }
        private static int LargestColorDifference(Bitmap a, Bitmap b)
        {
            int largest = 0;
            for (int y = 0; y < a.Height; y++) for (int x = 0; x < a.Width; x++) {
                var p = a.GetPixel(x, y); var q = b.GetPixel(x, y);
                largest = Math.Max(largest, Math.Max(Math.Abs(p.R - q.R),
                    Math.Max(Math.Abs(p.G - q.G), Math.Abs(p.B - q.B))));
            }
            return largest;
        }
        private static void CheckMarkerCapture()
        {
            var size = new Size(140, 96); var screen = new Rectangle(400, 50, size.Width, size.Height);
            var sites = new[] { new PointF(76, 38), new PointF(81, 41), new PointF(1, 63) };
            var identity = MapTransform.FromCenter(size.Width / 2, size.Height / 2, size.Width, size);
            var tide = new HelltideMask(Enumerable.Repeat((byte)1, 80 * 60).ToArray(), 80, 60);
            using (var layer = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
            using (var opacity = new ImageAttributes()) {
                using (var g = Graphics.FromImage(layer))
                    Check(Overlay.DrawSites(g, size, sites, identity, tide) == sites.Length, "Missing test rings");
                var ink = new MarkerInk(); ink.Remember(layer, screen);
                var blend = new ColorMatrix(); blend.Matrix33 = MarkerInk.DisplayOpacity / 255f;
                opacity.SetColorMatrix(blend);
                foreach (int dx in new[] { 0, 11 }) using (var terrain = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb)) {
                    using (var g = Graphics.FromImage(terrain)) {
                        g.Clear(Color.FromArgb(102, 40, 25));
                        // Move a bright shoreline beneath two overlapping rings.
                        g.FillEllipse(Brushes.Wheat, 18 + dx, 10, 64, 72);
                        g.FillRectangle(Brushes.DarkGoldenrod, 0, 55, 9, 30);
                    }
                    var frame = new Rectangle(Point.Empty, size);
                    using (var captured = terrain.Clone(frame, terrain.PixelFormat)) {
                        ink.RemoveFrom(captured, screen);
                        Check(LargestColorDifference(terrain, captured) == 0, "A clean capture was altered");
                        using (var g = Graphics.FromImage(captured))
                            g.DrawImage(layer, frame, 0, 0, size.Width, size.Height, GraphicsUnit.Pixel, opacity);
                        var elsewhere = screen; elsewhere.Offset(0, 12);
                        ink.RemoveFrom(captured, elsewhere);
                        Check(LargestColorDifference(terrain, captured) > 65, "Shown marker was lost from the desktop image");
                        ink.RemoveFrom(captured, screen);
                        var expected = new MapFrame(terrain); var recovered = new MapFrame(captured);
                        // Different compositors round 8-bit alpha differently. Check
                        // the actual grayscale input to the terrain matcher.
                        for (int i = 0; i < expected.Gray.Length; i++)
                            Check(Math.Abs(expected.Gray[i] - recovered.Gray[i]) <= 13, "Old ring contaminated the terrain texture");
                        foreach (var site in sites)
                            Check(expected.Tide.Contains(site, size) == recovered.Tide.Contains(site, size),
                                "Old ring changed the Helltide mask at a candidate");
                    }
                }
            }
        }
        private static void CheckBoundary()
        {
            var size = new Size(240, 180);
            using (var frame = new Bitmap(size.Width, size.Height))
            using (var canvas = Graphics.FromImage(frame))
            using (var red = new SolidBrush(Color.FromArgb(127, 70, 64)))
            using (var neutral = new SolidBrush(Color.FromArgb(125, 105, 83))) {
                canvas.Clear(neutral.Color);
                canvas.FillRectangle(red, 0, 0, 120, size.Height);
                canvas.FillRectangle(neutral, 56, 0, 8, size.Height);
                var tide = new MapFrame(frame).Tide;
                Check(tide.Contains(new PointF(60, 90), size), "Pale road inside red terrain was cut out");
                var identity = MapTransform.FromCenter(120, 90, 240, size);
                using (var overlay = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb))
                using (var g = Graphics.FromImage(overlay)) {
                    Check(Overlay.DrawSites(g, size, new[] { new PointF(117, 90), new PointF(122, 90) }, identity, tide) == 1,
                        "Wrong side of Helltide boundary");
                    Check(overlay.GetPixel(116, 90).A > 0, "In-zone portion missing");
                    for (int y = 75; y <= 105; y++)
                        for (int x = 121; x < size.Width; x++)
                            Check(overlay.GetPixel(x, y).A == 0, "Ring crossed into neutral terrain");
                }
                canvas.Clear(neutral.Color);
                for (int i = 0; i < 6; i++) canvas.FillEllipse(Brushes.Red, 20 + i * 34, 65 + i % 3 * 21, 5, 5);
                Check(!new MapFrame(frame).Tide.Any, "Enemy pips activated an ordinary minimap");
            }
        }
        private static void CheckBroadRoad()
        {
            var size = new Size(402, 286);
            var candidate = new PointF(316, 251);
            var outside = new PointF(383, 250);
            using (var frame = new Bitmap(size.Width, size.Height))
            using (var g = Graphics.FromImage(frame))
            using (var road = new Pen(Color.FromArgb(161, 142, 120), 70))
            using (var red = new SolidBrush(Color.FromArgb(100, 28, 19))) {
                g.Clear(Color.FromArgb(125, 105, 83));
                g.FillRectangle(red, 0, 0, 372, size.Height);
                // A pale road opens into a junction beside the bottom of the minimap.
                g.DrawLine(road, 246, 93, 332, 302);
                g.DrawLine(road, 291, 208, 379, 191);
                var tide = new MapFrame(frame).Tide;
                var identity = MapTransform.FromCenter(201, 143, 402, size);
                using (var overlay = new Bitmap(size.Width, size.Height))
                using (var graphics = Graphics.FromImage(overlay)) {
                    Check(Overlay.DrawSites(graphics, size, new[] { candidate, outside }, identity, tide) == 1 &&
                        overlay.GetPixel((int)candidate.X, (int)candidate.Y).A > 0,
                        "Wide pale road suppressed the in-zone ambush");
                    Check(!tide.Contains(outside, size), "Road fill leaked across the Helltide boundary");
                }
            }
        }
        private static void CheckCroppedRoad()
        {
            var size = new Size(320, 244);
            using (var terrain = new Bitmap(size.Width + 16, size.Height + 12))
            using (var g = Graphics.FromImage(terrain))
            using (var red = new SolidBrush(Color.FromArgb(100, 28, 19))) {
                g.Clear(Color.FromArgb(161, 142, 120));
                g.ScaleTransform(4, 4);
                // Only the tips of two slanted roadsides and a patch to the
                // northwest are visible around the candidate near the crop edge.
                g.FillPolygon(red, new[] { new Point(72, 34), new Point(84, 34),
                    new Point(84, 50), new Point(78, 50), new Point(77, 44) });
                g.FillPolygon(red, new[] { new Point(35, 50), new Point(48, 50),
                    new Point(61, 59), new Point(62, 65), new Point(35, 65) });
                g.FillRectangle(red, 54, 45, 7, 6);
                for (int step = 0; step <= 12; step++) {
                    var view = new Rectangle(step, step / 3, size.Width, size.Height);
                    using (var frame = terrain.Clone(view, PixelFormat.Format32bppRgb)) {
                        var tide = new MapFrame(frame).Tide;
                        Check(tide.Contains(new PointF(266 - view.X, 226 - view.Y), size),
                            "Panning near the crop edge lost the wide-road candidate at step " + step);
                        Check(!tide.Contains(new PointF(298 - view.X, 234 - view.Y), size),
                            "Panning extended the tint past the visible roadsides");
                    }
                }
            }
        }
        private static void CheckLocator(string folder, AtlasRegion[] regions)
        {
            var locator = new AtlasLocator(folder, regions);
            var none = System.Threading.CancellationToken.None;
            int index = 0;
            foreach (var region in regions) {
                var size = new Size(241, 181);
                var site = region.Sites[region.Sites.Length / 2];
                float span = 81 + 17 * index++, height = span * size.Height / size.Width;
                var rect = new RectangleF(site.X - span / 2, site.Y - height / 2, span, height);
                using (var src = new Bitmap(Path.Combine(folder, region.Id + ".png")))
                using (var crop = Crop(src, rect, size, true)) {
                    var found = locator.Find(new MapFrame(crop), size, none);
                    Check(found != null && found.Region == region, "Wrong automatic region for " + region.Id);
                    Check(Distance(found.Transform.Project(site), new PointF(size.Width * .5f, size.Height * .5f)) < 4,
                        "Absolute projection offset for " + region.Id);
                }
            }
            using (var scene = new Bitmap(200, 150))
            using (var g = Graphics.FromImage(scene)) {
                g.Clear(Color.FromArgb(110, 48, 40));
                for (int x = 0; x < 200; x += 18) g.FillRectangle(Brushes.Tan, x, 0, 7, 150);
                Check(locator.Find(new MapFrame(scene), scene.Size, none) == null, "Repetitive, unidentified red terrain accepted");
            }
            var first = regions[0];
            var sameRoadsElsewhere = new AtlasRegion { Id = first.Id, Name = first.Name, Size = first.Size,
                Sites = first.Sites, WorldToMap = MapTransform.Similarity(1, 0, 8000, 8000) };
            var ambiguous = new AtlasLocator(folder, new[] { first, sameRoadsElsewhere });
            var sameLocation = new AtlasLocator(folder, new[] { first, first });
            using (var map = new Bitmap(Path.Combine(folder, regions[0].Id + ".png")))
            using (var crop = Crop(map, new RectangleF(625, 410, 160, 120), new Size(208, 156), true)) {
                var frame = new MapFrame(crop);
                Check(locator.Find(frame, crop.Size, none) != null, "Ambiguity control could not locate its reference");
                Check(ambiguous.Find(frame, crop.Size, none) == null, "Equally plausible locations accepted");
                Check(sameLocation.Find(frame, crop.Size, none) != null, "Two pictures of one location suppressed a valid fix");
            }
            // A recording of the Kotama crossroads disagreed with the atlas waypoint
            // artwork. Its two reference images cover the same physical ground.
            using (var crop = new Bitmap(Path.Combine(folder, "..", "tests", "kotama-roads.png"))) {
                var frame = new MapFrame(crop);
                var found = locator.Find(frame, crop.Size, none);
                Check(found != null && found.Region.Id == "dry_steppes", "Kotama waypoint hid the Dry Steppes road");
                var screen = found.Transform.Project(new PointF(535.53f, 693.96f));
                Check(Distance(screen, new PointF(crop.Width * .45f, crop.Height * .50f)) < 6,
                    "Cross-map registration offset the central ambush site");
                using (var layer = new Bitmap(crop.Width, crop.Height))
                using (var g = Graphics.FromImage(layer))
                    Check(Overlay.DrawSites(g, crop.Size, found.Region.LiveSites, found.Transform, frame.Tide) == 2,
                        "Missing candidate markers in the actual Kotama view");
            }
        }
        private static IEnumerable<Control> Descendants(Control parent)
        {
            foreach (Control child in parent.Controls) {
                yield return child;
                foreach (var grandchild in Descendants(child)) yield return grandchild;
            }
        }
        private static void ClickLandmark(MapView view, PointF imagePoint)
        {
            Point p = Point.Round(view.ToView(imagePoint));
            var pos = new IntPtr((p.Y << 16) | (p.X & 0xffff));
            SendMessage(view.Handle, 0x201, new IntPtr(1), pos);
            SendMessage(view.Handle, 0x202, IntPtr.Zero, pos);
        }
        private static void CheckSelection()
        {
            using (var selector = new CropSelector(new Rectangle(50, 30, 800, 500))) {
                selector.Show(); Application.DoEvents();
                var first = new IntPtr((210 << 16) | 722); var last = new IntPtr((52 << 16) | 511);
                SendMessage(selector.Handle, 0x201, new IntPtr(1), first);
                SendMessage(selector.Handle, 0x200, new IntPtr(1), last);
                SendMessage(selector.Handle, 0x202, IntPtr.Zero, last);
                Check(selector.Selection == new Rectangle(511, 52, 211, 158) &&
                    selector.DialogResult == DialogResult.OK, "Reverse-drag minimap selection");
            }
        }
        private static void CheckWorkflow(string folder, AtlasRegion[] regions)
        {
            var prefs = Preferences.Load(Path.Combine(Path.GetTempPath(), "HellwormMapUi_" + Guid.NewGuid().ToString("N")));
            using (var form = new MainWindow(folder, prefs)) {
                form.Show(); Application.DoEvents();
                var controls = Descendants(form).ToList();
                var choice = controls.OfType<ComboBox>().Single();
                choice.SelectedIndex = 1; choice.SelectedIndex = 0;
                var atlas = controls.OfType<MapView>().Single(v => v.Picture != null);
                var mini = controls.OfType<MapView>().Single(v => v.Picture == null);
                var buttons = controls.OfType<Button>().ToList();
                var play = buttons.Single(button => button.Text == "开始提示");
                var undo = buttons.Single(button => button.Text == "撤回地标");
                Check(!play.Enabled, "Uncalibrated overlay can start");
                var size = new Size(212, 170);
                var site = regions[0].Sites[0];
                var rect = new RectangleF((int)site.X - 106, (int)site.Y - 85, size.Width, size.Height);
                form.UseSnapshot(Crop(atlas.Picture, rect, size, true), IntPtr.Zero);
                var a = new PointF(51, 44); var b = new PointF(161, 128);
                ClickLandmark(atlas, new PointF(rect.X + a.X, rect.Y + a.Y)); ClickLandmark(mini, a);
                ClickLandmark(atlas, new PointF(rect.X + b.X, rect.Y + b.Y)); ClickLandmark(mini, b);
                Check(mini.Preview.HasValue && play.Enabled, "Four-click calibration did not reach preview");
                undo.PerformClick();
                Check(!play.Enabled && mini.Landmarks.Count == 1, "Undo did not invalidate fit");
                ClickLandmark(mini, b);
                string preview = Environment.GetEnvironmentVariable("HELLWORM_TEST_PREVIEW");
                if (!String.IsNullOrEmpty(preview)) {
                    using (var image = new Bitmap(form.Width, form.Height)) {
                        form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                        image.Save(preview, ImageFormat.Png);
                    }
                }
                play.PerformClick();
                Check(form.WindowState == FormWindowState.Minimized && play.Text == "暂停提示", "Play action failed");
                var target = new Rectangle(-650, -425, size.Width, size.Height);
                var now = DateTime.UtcNow;
                form.TrackVisibleFrame(mini.Picture, target, now);
                var live = Application.OpenForms.OfType<Overlay>().Single();
                Check(live.Visible && live.Bounds == target, "Calibrated marker missing");
                // Real foreground gate must hide the overlay when the game does not have focus.
                var wait = Stopwatch.StartNew();
                while (wait.ElapsedMilliseconds < 270) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                Check(!live.Visible, "Lost-focus overlay stayed visible");
                using (var cut = new Bitmap(size.Width, size.Height)) {
                    form.TrackVisibleFrame(cut, target, now);
                    Check(!live.Visible, "Stale location drawn after cut");
                    form.TrackVisibleFrame(cut, target, now.AddSeconds(3));
                    Check(mini.Picture == null && !play.Enabled, "Lost scene did not request fresh calibration");
                }
                form.BeginAutomatic(IntPtr.Zero);
                using (var view = Crop(atlas.Picture, rect, size, true)) {
                    AwaitLive(form, view, target);
                    var autoLayer = Application.OpenForms.OfType<Overlay>().Single();
                    Check(autoLayer.Visible && mini.Landmarks.Count == 0 && atlas.Landmarks.Count == 0,
                        "Automatic overlay required manual registration");
                    using (var neutral = Greyscale(view)) {
                        form.TrackVisibleFrame(neutral, target, DateTime.UtcNow);
                        Check(!autoLayer.Visible, "Rings survived Helltide end on unchanged terrain");
                    }
                    form.TrackVisibleFrame(view, target, DateTime.UtcNow);
                    Check(autoLayer.Visible, "Returning Helltide did not restore eligible markers");
                    // Replacing the entire view invalidates the old pose and starts a new seven-region search.
                    using (var other = new Bitmap(Path.Combine(folder, regions[2].Id + ".png"))) {
                        var center = regions[2].Sites[regions[2].Sites.Length / 2];
                        using (var moved = Crop(other, new RectangleF(center.X - 66, center.Y - 53, 132, 106), size, true)) {
                            form.TrackVisibleFrame(moved, target, DateTime.UtcNow);
                            Check(!autoLayer.Visible, "Teleport kept old rings");
                            form.TrackVisibleFrame(moved, target, DateTime.UtcNow.AddSeconds(1));
                            AwaitLive(form, moved, target);
                            Check(controls.OfType<Label>().Any(l => l.Text.StartsWith(regions[2].Name + " ·")),
                                "New active region was not reacquired");
                            var selected = (AtlasRegion)choice.SelectedItem;
                            Check(selected.Id == regions[2].Id && atlas.Sites == selected.Sites,
                                "Region selector and atlas stayed on the previous region");
                        }
                    }
                }
            }
        }
        private static Bitmap Greyscale(Bitmap source)
        {
            var target = new Bitmap(source.Width, source.Height);
            using (var g = Graphics.FromImage(target))
            using (var attrs = new ImageAttributes()) {
                attrs.SetColorMatrix(new ColorMatrix(new[] {
                    new[] { .25f,.25f,.25f,0,0 }, new[] { .5f,.5f,.5f,0,0 },
                    new[] { .25f,.25f,.25f,0,0 }, new[] { 0f,0,0,1,0 }, new[] { 0f,0,0,0,1 }
                }));
                g.DrawImage(source, new Rectangle(Point.Empty, source.Size), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attrs);
            }
            return target;
        }
        private static void AwaitLive(MainWindow form, Bitmap frame, Rectangle target)
        {
            var clock = Stopwatch.StartNew();
            do {
                form.TrackVisibleFrame(frame, target, DateTime.UtcNow);
                if (Application.OpenForms.OfType<Overlay>().Any(o => o.Visible)) return;
                System.Threading.Thread.Sleep(25);
            } while (clock.ElapsedMilliseconds < 3500);
            throw new InvalidOperationException("Auto search did not produce a visible candidate");
        }
        [STAThread]
        private static int Main(string[] args)
        {
            try {
                if (args.Length == 1) return OnPrivateDesktop(args[0]);
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                var regions = AtlasRegion.Load(args[0]);
                Check(regions.Length == 7 && regions.Sum(r => r.Sites.Length) == 756, "Atlas counts for pinned build");
                foreach (var r in regions) {
                    using (var map = new Bitmap(Path.Combine(args[0], r.Id + ".png")))
                        Check(map.Size == r.Size && r.Sites.Distinct().Count() == r.Sites.Length, "Invalid map " + r.Id);
                }
                using (var src = new Bitmap(Path.Combine(args[0], "fractured_peaks.png"))) {
                    CheckMotion(src, new Size(212, 170)); CheckMotion(src, new Size(345, 277));
                }
                CheckOverlay(CheckProjection());
                CheckMarkerCapture();
                CheckBoundary();
                CheckBroadRoad();
                CheckCroppedRoad();
                CheckLocator(args[0], regions);
                CheckSelection();
                CheckWorkflow(args[0], regions);
                Console.WriteLine("PASS: seven-region auto-location, ambiguity rejection, Helltide clipping, automatic reacquisition, manual controls and native overlay.");
                return 0;
            } catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
