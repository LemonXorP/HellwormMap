using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HellwormMap
{
    internal static class Desktop
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct Blend { public byte Op, Flags, Alpha, Format; }
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mod, uint vk);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("user32.dll")] internal static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr bitmap);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr bitmap);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr screen, ref Point dest, ref Size size,
            IntPtr source, ref Point origin, int key, ref Blend blend, uint flags);
        private static uint previousPid;
        private static bool previousWasGame;

        public static bool ForegroundGame(out IntPtr hwnd, out Rectangle client)
        {
            hwnd = GetForegroundWindow(); client = Rectangle.Empty;
            if (hwnd == IntPtr.Zero || IsIconic(hwnd)) return false;
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid != previousPid) {
                previousPid = pid;
                previousWasGame = false;
                // Use the Windows process list only to identify the foreground window.
                foreach (Process process in Process.GetProcessesByName("Diablo IV")) {
                    using (process) { if (process.Id == pid) previousWasGame = true; }
                }
            }
            if (!previousWasGame) return false;
            Rect rect; var origin = Point.Empty;
            if (!GetClientRect(hwnd, out rect) || !ClientToScreen(hwnd, ref origin)) return false;
            client = new Rectangle(origin, new Size(rect.Right - rect.Left, rect.Bottom - rect.Top));
            return client.Width >= 80 && client.Height >= 80;
        }

        public static Bitmap Capture(Rectangle screen)
        {
            var image = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppRgb);
            try {
                using (var g = Graphics.FromImage(image))
                    g.CopyFromScreen(screen.Location, Point.Empty, screen.Size, CopyPixelOperation.SourceCopy);
                return image;
            } catch { image.Dispose(); throw; }
        }

        internal static void RaiseOverlay(IntPtr hwnd)
        {
            const uint noSize = 0x0001, noMove = 0x0002, noActivate = 0x0010, noOwnerZOrder = 0x0200;
            var topmost = new IntPtr(-1);
            if (!SetWindowPos(hwnd, topmost, 0, 0, 0, 0, noSize | noMove | noActivate | noOwnerZOrder))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public static void Present(IntPtr hwnd, Point destination, Bitmap image)
        {
            var screen = GetDC(IntPtr.Zero);
            var memory = CreateCompatibleDC(screen);
            IntPtr bitmap = IntPtr.Zero, original = IntPtr.Zero;
            try {
                bitmap = image.GetHbitmap(Color.FromArgb(0));
                original = SelectObject(memory, bitmap);
                var size = image.Size; var origin = Point.Empty;
                var blend = new Blend { Alpha = 255, Format = 1 };
                if (!UpdateLayeredWindow(hwnd, screen, ref destination, ref size, memory, ref origin, 0, ref blend, 2))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            } finally {
                if (original != IntPtr.Zero) SelectObject(memory, original);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                DeleteDC(memory); ReleaseDC(IntPtr.Zero, screen);
            }
        }
    }

    internal sealed class Overlay : Form
    {
        public Overlay()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual;
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams {
            get {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x20 | 0x08000000 | 0x80; // layered, click-through, no activate, tool window
                return cp;
            }
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Desktop.SetWindowDisplayAffinity(Handle, 0x11); // Keep our own drawings out of desktop capture.
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { m.Result = new IntPtr(-1); return; }
            base.WndProc(ref m);
        }
        internal static int DrawSites(Graphics g, Size size, PointF[] sites, MapTransform transform, HelltideMask tide, bool estimated = false)
        {
            if (tide != null && !tide.Any) return 0;
            float r = Math.Max(6, Math.Min(18, Math.Min(size.Width, size.Height) * .043f));
            var previous = g.Save();
            if (tide != null) tide.Clip(g, size);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int count = 0;
            using (var tint = new SolidBrush(Color.FromArgb(38, 255, 184, 68)))
            using (var border = new Pen(Color.FromArgb(210, 40, 24, 14), 3.5f))
            using (var amber = new Pen(Color.FromArgb(245, 255, 202, 104), 1.8f)) {
                if (estimated) { border.DashStyle = DashStyle.Dash; amber.DashStyle = DashStyle.Dash; }
                foreach (var site in sites) {
                    var p = transform.Project(site);
                    if (p.X < 0 || p.Y < 0 || p.X >= size.Width || p.Y >= size.Height ||
                        (tide != null && !tide.Contains(p, size))) continue;
                    var circle = new RectangleF(p.X - r, p.Y - r, r * 2, r * 2);
                    g.FillEllipse(tint, circle); g.DrawEllipse(border, circle); g.DrawEllipse(amber, circle);
                    count++;
                }
            }
            g.Restore(previous);
            return count;
        }
        public int PaintSites(Rectangle screen, PointF[] sites, MapTransform transform, HelltideMask tide, bool estimated = false)
        {
            if (tide != null && !tide.Any) { Hide(); return 0; }
            using (var bitmap = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bitmap)) {
                int count = DrawSites(g, bitmap.Size, sites, transform, tide, estimated);
                if (count == 0) { Hide(); return 0; }
                Desktop.Present(Handle, screen.Location, bitmap);
                if (!Visible) Show();
                // A topmost game or popup can move ahead of an already visible layered window.
                Desktop.RaiseOverlay(Handle);
                return count;
            }
        }
    }

    internal sealed class CropSelector : Form
    {
        private Point start;
        private bool dragging;
        public Rectangle Selection { get; private set; }
        private readonly string prompt;
        public CropSelector(Rectangle screen, string instruction = null)
        {
            prompt = instruction ?? "拖框选取小地图内的地形，略去边框和地名。\n松开鼠标截取  ·  Esc 取消";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            StartPosition = FormStartPosition.Manual; Bounds = screen; BackColor = Color.Black;
            Opacity = .58; Cursor = Cursors.Cross; DoubleBuffered = true; KeyPreview = true;
            Font = new Font("Microsoft YaHei UI", 13);
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            start = e.Location; dragging = true; Capture = true; Selection = Rectangle.Empty;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!dragging) return;
            Selection = Rectangle.Intersect(ClientRectangle, Rectangle.FromLTRB(Math.Min(start.X, e.X),
                Math.Min(start.Y, e.Y), Math.Max(start.X, e.X), Math.Max(start.Y, e.Y)));
            Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging || e.Button != MouseButtons.Left) return;
            OnMouseMove(e); dragging = false; Capture = false;
            if (Selection.Width >= 80 && Selection.Height >= 80) { DialogResult = DialogResult.OK; Close(); }
            else { Selection = Rectangle.Empty; Invalidate(); }
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
            else base.OnKeyDown(e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var banner = new Rectangle(12, Height / 2 - 32, Width - 24, 65);
            TextRenderer.DrawText(e.Graphics, prompt,
                Font, banner, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (!Selection.IsEmpty) {
                using (var fill = new SolidBrush(Color.FromArgb(100, 98, 190, 186)))
                using (var pen = new Pen(Color.White, 2)) {
                    e.Graphics.FillRectangle(fill, Selection); e.Graphics.DrawRectangle(pen, Selection);
                }
            }
        }
    }
}
