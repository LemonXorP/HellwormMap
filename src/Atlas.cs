using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace HellwormMap
{
    internal sealed class AtlasRegion
    {
        public string Id, Name;
        public Size Size;
        public PointF[] Sites;
        public PointF[] LiveSites;
        public MapTransform? WorldToMap;
        public override string ToString() { return Name; }

        public PointF MapPoint(PointF world)
        {
            return WorldToMap.Value.Project(new PointF(world.Y - world.X, world.Y + world.X));
        }
        public PointF WorldPoint(PointF map)
        {
            var plane = WorldToMap.Value.Inverse().Project(map);
            return new PointF((plane.Y - plane.X) / 2, (plane.Y + plane.X) / 2);
        }
        public MapTransform Minimap(PointF world, double planeWidth, Size viewport)
        {
            return WorldToMap.Value.Inverse().Then(MapTransform.FromCenter(
                world.Y - world.X, world.Y + world.X, planeWidth, viewport));
        }

        public static AtlasRegion[] Load(string folder)
        {
            var doc = XDocument.Load(Path.Combine(folder, "atlas.xml"));
            var regions = doc.Root.Elements("region").Select(e => {
                var r = new AtlasRegion {
                    Id = (string)e.Attribute("id"), Name = (string)e.Attribute("name"),
                    Size = new Size((int)e.Attribute("width"), (int)e.Attribute("height"))
                };
                r.Sites = e.Value.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
                    .Select(pair => {
                        var xy = pair.Split(',');
                        return new PointF(float.Parse(xy[0], CultureInfo.InvariantCulture),
                                          float.Parse(xy[1], CultureInfo.InvariantCulture));
                    }).ToArray();
                if (e.Attribute("planeA") != null)
                    r.WorldToMap = MapTransform.Similarity((double)e.Attribute("planeA"), (double)e.Attribute("planeB"),
                        (double)e.Attribute("originX"), (double)e.Attribute("originY"));
                if (r.Sites.Length == 0 || r.Sites.Any(p => !(p.X >= 0 && p.X <= r.Size.Width && p.Y >= 0 && p.Y <= r.Size.Height)))
                    throw new InvalidDataException(r.Name + "的地图坐标有误。");
                return r;
            }).ToArray();
            // Regional pictures overlap. Project independently sourced points from
            // both sides of the border into each reference used by the live overlay.
            foreach (var r in regions) {
                var sites = new List<PointF>(r.Sites);
                foreach (var other in regions) {
                    MapTransform toMap;
                    if (other == r || !other.TryMapTo(r, out toMap)) continue;
                    foreach (var site in other.Sites) {
                        var p = toMap.Project(site);
                        if (p.X >= 0 && p.X < r.Size.Width && p.Y >= 0 && p.Y < r.Size.Height) sites.Add(p);
                    }
                }
                r.LiveSites = sites.ToArray();
            }
            return regions;
        }
        public bool TryMapTo(AtlasRegion target, out MapTransform projection)
        {
            projection = MapTransform.Similarity(1, 0, 0, 0);
            if (target == this) return true;
            if (!WorldToMap.HasValue || !target.WorldToMap.HasValue) return false;
            projection = WorldToMap.Value.Inverse().Then(target.WorldToMap.Value);
            return true;
        }
    }

    // A north-up map may be captured at any fixed zoom. Two corresponding landmarks
    // determine scale, rotation and translation in the user's own minimap pixels.
    internal struct MapTransform
    {
        private double a, b, tx, ty;

        public static MapTransform Similarity(double real, double imaginary, double originX, double originY)
        {
            return new MapTransform { a = real, b = imaginary, tx = originX, ty = originY };
        }
        public double Scale { get { return Math.Sqrt(a * a + b * b); } }
        public MapTransform Inverse()
        {
            double norm = a * a + b * b;
            return Similarity(a / norm, -b / norm, -(a * tx + b * ty) / norm, (b * tx - a * ty) / norm);
        }
        public MapTransform Then(MapTransform next)
        {
            return Similarity(next.a * a - next.b * b, next.b * a + next.a * b,
                next.a * tx - next.b * ty + next.tx, next.b * tx + next.a * ty + next.ty);
        }
        public static MapTransform FromCenter(double worldX, double worldY, double worldWidth, Size viewport)
        {
            double scale = viewport.Width / worldWidth;
            return new MapTransform { a = scale, tx = viewport.Width * .5 - worldX * scale,
                                      ty = viewport.Height * .5 - worldY * scale };
        }

        public static bool Fit(PointF worldA, PointF worldB, PointF miniA, PointF miniB,
                               Size miniSize, out MapTransform result)
        {
            result = new MapTransform();
            double wx = worldB.X - worldA.X, wy = worldB.Y - worldA.Y;
            double mx = miniB.X - miniA.X, my = miniB.Y - miniA.Y;
            double ww = wx * wx + wy * wy;
            double minDistance = Math.Max(14, Math.Min(miniSize.Width, miniSize.Height) * 0.18);
            if (ww < 4 || mx * mx + my * my < minDistance * minDistance) return false;
            result.a = (wx * mx + wy * my) / ww;
            result.b = (wx * my - wy * mx) / ww;
            result.tx = miniA.X - result.a * worldA.X + result.b * worldA.Y;
            result.ty = miniA.Y - result.b * worldA.X - result.a * worldA.Y;
            return true;
        }

        public PointF Project(PointF p)
        {
            return new PointF((float)(a * p.X - b * p.Y + tx), (float)(b * p.X + a * p.Y + ty));
        }

        public MapTransform Shift(float dx, float dy)
        {
            var moved = this;
            moved.tx += dx;
            moved.ty += dy;
            return moved;
        }
    }

    internal sealed class Preferences
    {
        private readonly string folder, fileName;
        public string RegionId;
        public bool AutoStart = true;
        public Rectangle Crop;
        public Size Client;

        private Preferences(string directory)
        {
            folder = directory; fileName = Path.Combine(directory, "settings.xml");
        }
        public static Preferences Load()
        {
            return Load(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HellwormMap"));
        }
        public static Preferences Load(string directory)
        {
            var p = new Preferences(directory);
            try {
                if (!File.Exists(p.fileName)) return p;
                var e = XDocument.Load(p.fileName).Root;
                p.RegionId = (string)e.Attribute("region");
                p.AutoStart = (bool?)e.Attribute("auto") ?? true;
                p.Client = new Size((int)e.Attribute("cw"), (int)e.Attribute("ch"));
                p.Crop = new Rectangle((int)e.Attribute("x"), (int)e.Attribute("y"),
                                       (int)e.Attribute("w"), (int)e.Attribute("h"));
            } catch (Exception ex) {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException ||
                      ex is FormatException || ex is OverflowException || ex is ArgumentException)) throw;
            }
            return p;
        }

        public bool HasCrop(Size client)
        {
            return Client == client && Crop.Width >= 80 && Crop.Height >= 80 &&
                   new Rectangle(Point.Empty, client).Contains(Crop);
        }

        public void Save()
        {
            Directory.CreateDirectory(folder);
            var doc = new XElement("settings", new XAttribute("region", RegionId ?? ""), new XAttribute("auto", AutoStart),
                new XAttribute("cw", Client.Width), new XAttribute("ch", Client.Height),
                new XAttribute("x", Crop.X), new XAttribute("y", Crop.Y),
                new XAttribute("w", Crop.Width), new XAttribute("h", Crop.Height));
            string next = fileName + ".new";
            doc.Save(next);
            if (File.Exists(fileName)) File.Replace(next, fileName, null);
            else File.Move(next, fileName);
        }
    }
}
