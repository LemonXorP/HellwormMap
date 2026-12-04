using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace HellwormMap
{
    internal sealed class Waypoint
    {
        public AtlasRegion Region;
        public string Name;
        public PointF World;
    }

    internal sealed class Navigation
    {
        private sealed class Border
        {
            public AtlasRegion Region;
            public PointF[] Points;
            public RectangleF Bounds;

            public bool Contains(PointF p)
            {
                if (p.X < Bounds.Left || p.X > Bounds.Right || p.Y < Bounds.Top || p.Y > Bounds.Bottom) return false;
                bool inside = false;
                var a = Points[Points.Length - 1];
                foreach (var b in Points) {
                    if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X)
                        inside = !inside;
                    a = b;
                }
                return inside;
            }
        }

        private readonly List<Border> borders = new List<Border>();
        private readonly Dictionary<string, AtlasRegion> prefixes = new Dictionary<string, AtlasRegion>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Waypoint> waypoints = new Dictionary<string, Waypoint>(StringComparer.Ordinal);
        public readonly string OutdoorWorld;

        public Navigation(string maps, AtlasRegion[] regions)
        {
            var doc = XElement.Load(Path.Combine(maps, "navigation.xml"));
            OutdoorWorld = (string)doc.Attribute("world");
            foreach (var item in doc.Elements("region")) {
                var region = regions.Single(r => r.Id == (string)item.Attribute("id"));
                if (!region.WorldToMap.HasValue) throw new InvalidDataException(region.Name + "缺少世界坐标投影。");
                prefixes.Add((string)item.Attribute("prefix"), region);
                foreach (var w in item.Elements("waypoint")) {
                    var wp = new Waypoint { Region = region, Name = (string)w.Attribute("name"),
                        World = new PointF((float)w.Attribute("x"), (float)w.Attribute("y")) };
                    waypoints.Add(wp.Name, wp); waypoints.Add((string)w.Attribute("area"), wp);
                }
                foreach (var b in item.Elements("border")) {
                    var points = b.Value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Select(pair => {
                        var xy = pair.Split(',');
                        return new PointF(float.Parse(xy[0], CultureInfo.InvariantCulture), float.Parse(xy[1], CultureInfo.InvariantCulture));
                    }).ToArray();
                    borders.Add(new Border { Region = region, Points = points, Bounds = RectangleF.FromLTRB(
                        points.Min(v => v.X), points.Min(v => v.Y), points.Max(v => v.X), points.Max(v => v.Y)) });
                }
            }
        }
        public Waypoint FindWaypoint(string name)
        {
            Waypoint point;
            return waypoints.TryGetValue(name, out point) ? point : null;
        }
        public AtlasRegion FromSubzone(string name)
        {
            AtlasRegion region;
            return name.Length >= 4 && prefixes.TryGetValue(name.Substring(0, 4), out region) ? region : null;
        }
        public AtlasRegion RegionAt(PointF world, AtlasRegion preferred)
        {
            AtlasRegion found = null;
            bool ambiguous = false;
            foreach (var b in borders) {
                if (!b.Contains(world)) continue;
                if (b.Region == preferred) return preferred;
                if (found != null && found != b.Region) ambiguous = true;
                found = b.Region;
            }
            return ambiguous ? null : found;
        }
    }

    internal sealed class PlayerFix
    {
        public readonly AtlasRegion Region;
        public readonly PointF World;
        public readonly DateTime Time;
        public readonly string Source;
        public PlayerFix(AtlasRegion region, PointF world, DateTime time, string source)
        {
            Region = region; World = world; Time = time; Source = source;
        }
    }

    internal sealed class PlayerTrack
    {
        private readonly Navigation nav;
        public PlayerFix Anchor { get; private set; }
        public PointF World { get; private set; }
        public AtlasRegion Region { get; private set; }
        public double Travel { get; private set; }
        public bool Current { get; private set; }

        public PlayerTrack(Navigation navigation) { nav = navigation; }
        public void Set(PlayerFix fix, bool current)
        {
            Anchor = fix; Region = fix.Region; World = fix.World; Current = current; Travel = 0;
        }
        public void Invalidate() { Current = false; }
        public void Clear() { Anchor = null; Region = null; Current = false; Travel = 0; }
        public void ConfirmRegion(AtlasRegion reported)
        {
            if (Anchor == null || Region == reported) return;
            if (nav.RegionAt(World, reported) == reported) Region = reported;
            else Clear();
        }
        public void Move(PointF direction, double seconds, double speed)
        {
            if (!Current || seconds <= 0 || speed <= 0) return;
            if (seconds > .5) { Invalidate(); return; }
            double length = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
            if (length < .001) return;
            double distance = speed * seconds;
            double step = distance / (Math.Max(1, length) * Math.Sqrt(2));
            World = new PointF((float)(World.X + (direction.Y - direction.X) * step),
                               (float)(World.Y + (direction.Y + direction.X) * step));
            Travel += distance * Math.Min(1, length);
            Region = nav.RegionAt(World, Region);
        }
    }
}
