using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace HellwormMap
{
    internal static partial class Checks
    {
        private const string RecordPrefix = "I 2025.01.10 01:11:36.000123 42\t";
        private const string Outdoors = "[Game] Client entered world | world: Sanctuary_Eastern_Continent | CWorldID: 524289";
        private const string BeginWaypoint = "[WarpManager] Intro waypoint to LevelArea 'Step_Farobru'";
        private const string FinishWaypoint = "[WarpManager] Waypoint completed";

        private static void CheckCoordinates(string folder, AtlasRegion[] regions)
        {
            var nav = new Navigation(folder, regions);
            var size = new Size(256, 180);
            int projected = 0;
            var points = Path.Combine(folder, "..", "data", "spawns.tsv");
            foreach (string line in File.ReadLines(points).Skip(1)) {
                var row = line.Split('\t');
                var region = regions.Single(r => r.Id == row[0]);
                var world = new PointF(float.Parse(row[3], CultureInfo.InvariantCulture), float.Parse(row[4], CultureInfo.InvariantCulture));
                var expected = new PointF(float.Parse(row[5], CultureInfo.InvariantCulture), float.Parse(row[6], CultureInfo.InvariantCulture));
                Check(nav.RegionAt(world, region) == region, "Wrong territory for " + row[0]);
                Check(Distance(region.MapPoint(world), expected) < .012 && Distance(region.WorldPoint(expected), world) < .02, "World/map projection");
                var view = region.Minimap(world, 120, size);
                Check(Distance(view.Project(expected), new PointF(128, 90)) < .04, "Minimap anchor is not centered");
                projected++;
            }
            Check(projected == 756 && nav.RegionAt(new PointF(9000, 9000), null) == null, "Coordinate coverage");
            var wp = nav.FindWaypoint("185234");
            Check(wp != null && wp == nav.FindWaypoint("Step_Farobru") && wp.Region.Id == "dry_steppes" &&
                Distance(wp.World, new PointF(-1185.28f, -883.886f)) < .001, "Farobru waypoint");
            CheckLogSequence(nav, wp);
            CheckLogRotation(nav);
            var track = new PlayerTrack(nav);
            var fix = new PlayerFix(wp.Region, wp.World, DateTime.UtcNow, "test");
            track.Set(fix, true);
            track.Move(new PointF(1, 1), .25, 8);
            Check(Distance(track.World, new PointF(wp.World.X, wp.World.Y + 2)) < .001, "Diagonal movement or world axes");
            track.Move(PointF.Empty, .1, 8);
            Check(Math.Abs(track.Travel - 2) < .001, "Zero input moved player");
            track.Move(new PointF(0, -1), 4, 8);
            Check(!track.Current && Math.Abs(track.Travel - 2) < .001, "Estimated through a missed interval");
            track.Set(fix, false); track.Move(new PointF(1, 0), .1, 8);
            Check(track.World == wp.World && !track.Current, "Historical anchor used for movement");
            CheckMouseWalk(track, fix);
            track.Set(fix, true);
            var second = nav.FindWaypoint("Frac_Menestad");
            double dx = second.World.X - wp.World.X, dy = second.World.Y - wp.World.Y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            var course = new PointF((float)((dy-dx) / (distance*Math.Sqrt(2))), (float)((dy+dx) / (distance*Math.Sqrt(2))));
            for (int step = 0; step < 200; step++) track.Move(course, .1, distance / 20);
            Check(track.Region == second.Region && Distance(track.World, second.World) < .1, "Movement did not switch territory");
            CheckCoordinateWindow(folder);
            string logs = Environment.GetEnvironmentVariable("HELLWORM_TEST_LOG_DIR");
            if (!String.IsNullOrEmpty(logs)) {
                var files = Directory.GetFiles(logs, "*FenrisDebug*.txt");
                var real = files.SelectMany(f => FenrisLocations.ReadFixes(f, nav)).ToList();
                Check(real.Count > 0, "No real position anchors to replay");
                Console.WriteLine("Fenris replay: {0} logs, {1} outdoor fixes, {2} regions, {3} waypoint arrivals.",
                    files.Length, real.Count, real.Select(f => f.Region.Id).Distinct().Count(), real.Count(f => f.Source == "传送点"));
            }
            Console.WriteLine("PASS: {0} world-coordinate projections, waypoint transfers, log rotation, movement estimates and coordinate UI.", projected);
        }
        private static void CheckMouseWalk(PlayerTrack track, PlayerFix origin)
        {
            var walk = new MouseWalk(); track.Set(origin, true);
            var client = new Rectangle(100, 30, 1000, 600);
            var east = new Point(850, 330); // A quarter screen to the right, ten ground units.
            walk.Aim(east, client, 40, .70);
            walk.Advance(track, 0, 8);
            for (int i = 0; i < 20; i++) walk.Advance(track, .1, 8);
            var endpoint = track.World;
            Check(Math.Abs(track.Travel - 10) < .01 && Distance(origin.World, endpoint) > 9.99,
                "Tap released between ticks did not stop at its estimated target");
            walk.Advance(track, .2, 8);
            Check(track.World == endpoint, "Overshot released click");
            for (int i = 0; i < 20; i++) {
                walk.Aim(east, client, 40, .70); walk.Advance(track, .1, 8);
            }
            Check(Math.Abs(track.Travel - 26) < .01, "Held pointer did not continue moving");
            var beforeTurn = track.World;
            walk.Aim(new Point(350, 330), client, 40, .70); walk.Advance(track, .25, 8);
            Check(track.World.X > beforeTurn.X && track.World.Y < beforeTurn.Y, "Retargeted click used old direction");
            walk.Aim(new Point(600, 155), client, 40, .70);
            var beforeNorth = track.World;
            for (int i = 0; i < 18; i++) walk.Advance(track, .1, 8);
            Check(Math.Abs(Distance(track.World, beforeNorth) - 10) < .01 && track.World.X < beforeNorth.X &&
                track.World.Y < beforeNorth.Y, "Ground-plane projection or vertical scale");
            var stopped = track.World; walk.Aim(east, client, 40, .70); walk.Stop(); walk.Advance(track, .1, 8);
            Check(track.World == stopped, "Mouse movement survived cancellation");
        }
        private static void CheckLogSequence(Navigation nav, Waypoint wp)
        {
            var parser = new FenrisLocations(nav);
            var fixes = new List<PlayerFix>(); parser.Located += fixes.Add;
            Action<string> line = text => parser.Accept(RecordPrefix + text);
            line(Outdoors); line("[Game] Teleporting to waypoint 185234"); line(BeginWaypoint);
            line("[Game] Local player long distance snap (2580.00, -483.00, 31.00 vs 0.00, 0.00, 0.00)");
            line("[Game] Client entered world | world: Limbo | CWorldID: 524288");
            line("[Game] Adjusting world Sanctuary_Eastern_Continent (69068) subzone from Skov_Temis (1891585) to Step_Grassland (207634)");
            Check(fixes.Count == 0 && parser.Region == wp.Region && parser.InTransit, "Departure leaked during warp");
            line(Outdoors); line(FinishWaypoint); line(FinishWaypoint);
            Check(fixes.Count == 1 && fixes[0].World == wp.World && fixes[0].Region == wp.Region &&
                fixes[0].Time.Kind == DateTimeKind.Utc && fixes[0].Time.Hour == 1 && !parser.InTransit, "Confirmed destination/time");
            line("[WarpManager] Intro waypoint to LevelArea 'Unknown'"); line(Outdoors); line(FinishWaypoint);
            line(BeginWaypoint); line("[Game] Client entered world | world: Dungeon | CWorldID: 123456"); line(FinishWaypoint);
            line("[Game] Local player long distance snap (-1185.28, -883.886, 10.00 vs 0.00, 0.00, 0.00)");
            Check(fixes.Count == 1 && parser.OutsidePlayableWorld, "Dungeon or unknown destination became an anchor");
            line(Outdoors); line("[Game] Local player long distance snap (-1185.28, -883.886, 10.00 vs 0.00, 0.00, 0.00)");
            Check(fixes.Count == 2 && fixes[1].Region == wp.Region && fixes[1].Source == "游戏日志", "Outdoor snap missing");
        }
        private static void CheckLogRotation(Navigation nav)
        {
            string file = Path.Combine(Path.GetTempPath(), "Hellworm-position-" + Guid.NewGuid().ToString("N") + ".txt");
            try {
                var tail = new FenrisTail(file); var parser = new FenrisLocations(nav);
                var fixes = new List<PlayerFix>(); parser.Located += fixes.Add;
                string sequence = RecordPrefix + Outdoors + "\n" + RecordPrefix + BeginWaypoint + "\n" + RecordPrefix + FinishWaypoint;
                File.WriteAllText(file, sequence); tail.Read(parser); tail.Read(parser);
                Check(fixes.Count == 0, "Processed partial log line");
                File.AppendAllText(file, "\r\n"); tail.Read(parser); tail.Read(parser);
                Check(tail.Ready && fixes.Count == 1, "Lost or duplicated appended event");
                File.WriteAllText(file, sequence.Replace("01:11:36", "02:22:22") + "\n"); tail.Read(parser);
                Check(fixes.Count == 2 && fixes[1].Time.Hour == 2, "Missed log replacement");
                File.WriteAllText(file, RecordPrefix + Outdoors + "\n"); tail.Read(parser);
                Check(fixes.Count == 2 && !parser.InTransit, "Truncated log kept previous warp");
                File.Delete(file); tail.Read(parser);
                Check(!tail.Ready && tail.Error != null, "Missing log treated as live");
            } finally { if (File.Exists(file)) File.Delete(file); }
        }
        private static void CheckCoordinateWindow(string folder)
        {
            var options = CoordinateOptions.Load(folder, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
            options.Log = Path.GetTempFileName();
            File.WriteAllText(options.Log, RecordPrefix + Outdoors + "\n" + RecordPrefix + BeginWaypoint + "\n" + RecordPrefix + FinishWaypoint + "\n");
            try { CheckCoordinateControls(folder, options); } finally { File.Delete(options.Log); }
        }
        private static void CheckCoordinateControls(string folder, CoordinateOptions options)
        {
            using (var form = new CoordinateWindow(folder, options)) {
                form.Show(); Application.DoEvents();
                var controls = Descendants(form).ToList();
                var replay = controls.OfType<Button>().Single(b => b.Text == "示例回放");
                var preview = controls.OfType<CoordinatePreview>().Single();
                var history = System.Diagnostics.Stopwatch.StartNew();
                while (!preview.Historical && history.ElapsedMilliseconds < 1500) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                Check(preview.Historical && preview.World.HasValue, "Old log record represented as a live position");
                Check(GameMouse.Listen(form.Handle), "Native mouse registration failed");
                Check(GameMouse.Listen(IntPtr.Zero), "Native mouse unregistration failed");
                replay.PerformClick(); Application.DoEvents();
                Check(preview.World.HasValue && preview.MapRegion != null && !Application.OpenForms.OfType<Overlay>().Any(o => o.Visible),
                    "Replay did not run independently of the game");
                using (var layer = new Overlay()) {
                    var region = preview.MapRegion;
                    var area = new Rectangle(20, 40, 220, 150);
                    var center = region.WorldPoint(region.Sites[0]);
                    Check(layer.PaintSites(area, region.Sites, region.Minimap(center, 120, area.Size), null) >= 1 &&
                        layer.Visible, "Coordinate projection did not reach the native overlay");
                }
                string imagePath = Environment.GetEnvironmentVariable("HELLWORM_POSITION_PREVIEW");
                if (!String.IsNullOrEmpty(imagePath)) {
                    using (var image = new Bitmap(form.Width, form.Height)) {
                        form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size)); image.Save(imagePath);
                    }
                }
                var before = preview.World.Value;
                int dx = Math.Max(2, preview.Width / 70);
                var click = new IntPtr(((preview.Height / 2) << 16) | ((preview.Width / 2 + dx) & 0xffff));
                SendMessage(preview.Handle, 0x201, new IntPtr(1), click);
                SendMessage(preview.Handle, 0x202, IntPtr.Zero, click);
                var wait = System.Diagnostics.Stopwatch.StartNew();
                while (wait.ElapsedMilliseconds < 600) { Application.DoEvents(); System.Threading.Thread.Sleep(10); }
                Check(preview.Estimated && preview.World.HasValue && Distance(preview.World.Value, before) > .2,
                    "Quick click in the coordinate preview did not start a movement estimate");
                replay.PerformClick();
                Check(!preview.World.HasValue, "Replay pose survived exiting replay");
                form.Close();
            }
        }
    }
}
