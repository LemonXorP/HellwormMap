using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace HellwormMap
{
    internal sealed class MapView : Control
    {
        private Bitmap picture;
        private float zoom = 1;
        private PointF center, dragCenter;
        private Point down;
        private bool pressed, dragged;
        public PointF[] Sites = new PointF[0];
        public readonly List<PointF> Landmarks = new List<PointF>();
        public MapTransform? Preview { get; set; }
        public HelltideMask Tide { get; set; }
        public PointF? Player { get; set; }
        public bool HistoricalPlayer { get; set; }
        public string EmptyText = "";
        public event Action<PointF> Picked;

        public MapView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Color.FromArgb(25, 30, 33);
            ForeColor = Color.FromArgb(186, 194, 194);
            Cursor = Cursors.Cross;
        }
        public void SetImage(Bitmap image)
        {
            if (picture != null) picture.Dispose();
            picture = image; zoom = 1; Landmarks.Clear(); Preview = null; Tide = null; Player = null;
            center = image == null ? PointF.Empty : new PointF(image.Width / 2f, image.Height / 2f);
            Invalidate();
        }
        public Bitmap Picture { get { return picture; } }
        private float ScaleFactor {
            get { return Math.Max(.001f, Math.Min((float)Width / picture.Width, (float)Height / picture.Height) * zoom); }
        }
        public PointF ToImage(PointF p)
        {
            return new PointF(center.X + (p.X - Width / 2f) / ScaleFactor, center.Y + (p.Y - Height / 2f) / ScaleFactor);
        }
        internal PointF ToView(PointF p)
        {
            return new PointF(Width / 2f + (p.X - center.X) * ScaleFactor, Height / 2f + (p.Y - center.Y) * ScaleFactor);
        }
        private void ClampCenter()
        {
            center.X = Math.Max(0, Math.Min(picture.Width, center.X));
            center.Y = Math.Max(0, Math.Min(picture.Height, center.Y));
        }
        public void FitImage()
        {
            if (picture == null) return;
            zoom = 1; center = new PointF(picture.Width / 2f, picture.Height / 2f); Invalidate();
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (picture == null) return;
            PointF before = ToImage(e.Location);
            zoom = Math.Max(1, Math.Min(35, (float)(zoom * Math.Pow(1.3, e.Delta / 120d))));
            var after = ToImage(e.Location);
            center = new PointF(center.X + before.X - after.X, center.Y + before.Y - after.Y);
            if (zoom == 1) FitImage(); else { ClampCenter(); Invalidate(); }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (picture == null || (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right)) return;
            Focus(); pressed = true; dragged = false; down = e.Location; dragCenter = center; Capture = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!pressed || picture == null) return;
            int dx = e.X - down.X, dy = e.Y - down.Y;
            if (!dragged && Math.Abs(dx) + Math.Abs(dy) < 5) return;
            dragged = true; Cursor = Cursors.SizeAll;
            center = new PointF(dragCenter.X - dx / ScaleFactor, dragCenter.Y - dy / ScaleFactor);
            ClampCenter(); Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!pressed || picture == null) return;
            pressed = false; Capture = false; Cursor = Cursors.Cross;
            if (dragged || e.Button != MouseButtons.Left || Picked == null) return;
            var p = ToImage(e.Location);
            if (p.X >= 0 && p.Y >= 0 && p.X < picture.Width && p.Y < picture.Height) Picked(p);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (picture == null) {
                TextRenderer.DrawText(g, EmptyText, Font, Rectangle.Inflate(ClientRectangle, -12, -10),
                    ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            var tl = ToView(PointF.Empty);
            var dest = new RectangleF(tl.X, tl.Y, picture.Width * ScaleFactor, picture.Height * ScaleFactor);
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(picture, dest, new RectangleF(0, 0, picture.Width, picture.Height), GraphicsUnit.Pixel);
            var state = g.Save();
            g.SetClip(dest, CombineMode.Intersect);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Preview.HasValue) {
                g.TranslateTransform(tl.X, tl.Y);
                g.ScaleTransform(ScaleFactor, ScaleFactor);
                Overlay.DrawSites(g, picture.Size, Sites, Preview.Value, Tide);
            } else {
                using (var edge = new Pen(Color.FromArgb(210, 35, 24, 11), 3))
                using (var amber = new Pen(Color.FromArgb(255, 204, 115), 1.4f)) {
                    foreach (var site in Sites) {
                        PointF p = ToView(site);
                        float r = Math.Max(2.5f, Math.Min(7, ScaleFactor * 3.5f));
                        if (p.X + r < 0 || p.Y + r < 0 || p.X - r > Width || p.Y - r > Height) continue;
                        g.DrawEllipse(edge, p.X - r, p.Y - r, 2 * r, 2 * r);
                        g.DrawEllipse(amber, p.X - r, p.Y - r, 2 * r, 2 * r);
                    }
                }
            }
            if (Player.HasValue) {
                var p = ToView(Player.Value);
                using (var fill = new SolidBrush(HistoricalPlayer ? Color.Silver : Color.Turquoise)) {
                    g.FillEllipse(Brushes.Black, p.X - 7, p.Y - 7, 14, 14);
                    g.FillEllipse(fill, p.X - 5, p.Y - 5, 10, 10);
                }
            }
            g.Restore(state);
            using (var fill = new SolidBrush(Color.FromArgb(26, 68, 69)))
            using (var pen = new Pen(Color.FromArgb(126, 244, 225), 2)) {
                for (int i = 0; i < Landmarks.Count; i++) {
                    PointF p = ToView(Landmarks[i]);
                    g.DrawLine(Pens.Black, p.X - 8, p.Y + 1, p.X + 8, p.Y + 1);
                    g.DrawLine(pen, p.X - 8, p.Y, p.X + 8, p.Y); g.DrawLine(pen, p.X, p.Y - 8, p.X, p.Y + 8);
                    var label = new Rectangle((int)p.X + 8, (int)p.Y - 22, 19, 20);
                    g.FillRectangle(fill, label);
                    TextRenderer.DrawText(g, i == 0 ? "A" : "B", Font, label, Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                }
            }
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && picture != null) picture.Dispose();
            base.Dispose(disposing);
        }
    }
}
