using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Xml.Linq;

namespace HellwormMap
{
    internal enum MovementMode { Anchors, Mouse }

    internal sealed class CoordinateOptions
    {
        private readonly string file;
        public string Log;
        public Rectangle Crop;
        public Size Client;
        public decimal Speed = 6, Span = 120, GroundWidth = 40;
        public MovementMode Movement = MovementMode.Mouse;
        private CoordinateOptions(string path) { file = path; }

        public static CoordinateOptions Load(string maps, string settingsDirectory = null)
        {
            var dir = settingsDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HellwormMap");
            var o = new CoordinateOptions(Path.Combine(dir, "coordinates.xml"));
            o.Log = Path.GetFullPath(Path.Combine(maps, "..", "..", "FenrisDebug.txt"));
            try {
                if (!File.Exists(o.file)) return o;
                var e = XElement.Load(o.file);
                o.Log = (string)e.Attribute("log") ?? o.Log;
                o.Speed = Math.Max(1, Math.Min(100, (decimal?)e.Attribute("speed") ?? o.Speed));
                o.Span = Math.Max(20, Math.Min(1000, (decimal?)e.Attribute("span") ?? o.Span));
                o.GroundWidth = Math.Max(5, Math.Min(250, (decimal?)e.Attribute("ground") ?? o.GroundWidth));
                MovementMode mode;
                if (Enum.TryParse((string)e.Attribute("movement"), out mode) && Enum.IsDefined(typeof(MovementMode), mode))
                    o.Movement = mode;
                o.Client = new Size((int?)e.Attribute("width") ?? 0, (int?)e.Attribute("height") ?? 0);
                o.Crop = new Rectangle((int?)e.Attribute("x") ?? 0, (int?)e.Attribute("y") ?? 0,
                    (int?)e.Attribute("w") ?? 0, (int?)e.Attribute("h") ?? 0);
            } catch (Exception ex) {
                if (!(ex is IOException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException ||
                      ex is FormatException || ex is OverflowException || ex is ArgumentException)) throw;
            }
            return o;
        }
        public bool Fits(Size client)
        {
            return Client == client && Crop.Width >= 80 && Crop.Height >= 80 && new Rectangle(Point.Empty, client).Contains(Crop);
        }
        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var e = new XElement("coordinates", new XAttribute("log", Log), new XAttribute("movement", Movement),
                new XAttribute("speed", Speed), new XAttribute("span", Span), new XAttribute("ground", GroundWidth), new XAttribute("width", Client.Width),
                new XAttribute("height", Client.Height), new XAttribute("x", Crop.X), new XAttribute("y", Crop.Y),
                new XAttribute("w", Crop.Width), new XAttribute("h", Crop.Height));
            string next = file + ".new"; e.Save(next);
            if (File.Exists(file)) File.Replace(next, file, null); else File.Move(next, file);
        }
    }

    internal sealed class CoordinatePreview : Control
    {
        public AtlasRegion MapRegion { get; set; }
        public Bitmap Terrain { get; set; }
        public PointF? World { get; set; }
        public bool Estimated { get; set; }
        public bool Historical { get; set; }
        public double PlaneWidth = 120;
        public CoordinatePreview()
        {
            DoubleBuffered = true; ResizeRedraw = true;
            BackColor = Color.FromArgb(23, 30, 32); ForeColor = Color.Silver;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (MapRegion == null || Terrain == null || !World.HasValue || Width < 1 || Height < 1) {
                TextRenderer.DrawText(e.Graphics, "等待角色坐标", Font, ClientRectangle, ForeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            var view = MapRegion.Minimap(World.Value, PlaneWidth, ClientSize);
            var dest = new[] { view.Project(PointF.Empty), view.Project(new PointF(Terrain.Width, 0)),
                              view.Project(new PointF(0, Terrain.Height)) };
            e.Graphics.DrawImage(Terrain, dest, new Rectangle(Point.Empty, Terrain.Size), GraphicsUnit.Pixel);
            Overlay.DrawSites(e.Graphics, ClientSize, MapRegion.Sites, view, null, Estimated);
            var p = new Point(Width / 2, Height / 2);
            e.Graphics.FillEllipse(Brushes.Black, p.X - 5, p.Y - 5, 10, 10);
            e.Graphics.FillEllipse(Historical ? Brushes.Silver : Brushes.Turquoise, p.X - 3, p.Y - 3, 6, 6);
        }
    }
}
