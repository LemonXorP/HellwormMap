using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace HellwormMap
{
    internal sealed class MainWindow : Form
    {
        private enum CaptureStep { None, UseSaved, Choose, AfterSelection }
        private static readonly Color Ink = Color.FromArgb(227, 231, 228);
        private static readonly Color Muted = Color.FromArgb(176, 188, 187);
        private static readonly Color Surface = Color.FromArgb(40, 49, 51);
        private readonly string maps;
        private readonly Preferences prefs;
        private readonly AutoAlignment automatic;
        private readonly ComboBox regionList = new ComboBox();
        private readonly Label summary = new Label(), instructions = new Label(), status = new Label();
        private readonly MapView atlas = new MapView(), mini = new MapView();
        private readonly Button undo, start, reframe, capture;
        private readonly Overlay layer = new Overlay();
        private readonly Timer tick = new Timer { Interval = 125 };
        private readonly NotifyIcon notice = new NotifyIcon();
        private AtlasRegion region;
        private AtlasRegion liveRegion;
        private TerrainTracker tracker;
        private MapTransform calibration;
        private CaptureStep pending;
        private IntPtr sampleWindow;
        private DateTime earliestCapture, firstMiss, nextAnchor;
        private bool busy, paused, captureKey, toggleKey, gameFocused, settingsChanged;
        private bool wantAutomatic, autoEnabled;

        public MainWindow(string mapsFolder) : this(mapsFolder, Preferences.Load()) { }

        internal MainWindow(string mapsFolder, Preferences preferences)
        {
            maps = mapsFolder; prefs = preferences;
            Text = "地狱蠕虫地图";
            Icon = SystemIcons.Application;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            BackColor = Color.FromArgb(21, 27, 30); ForeColor = Ink;
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen; ClientSize = new Size(998, 598);
            MinimumSize = new Size(780, 475);

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(16) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
            Controls.Add(layout);

            var top = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            var title = Caption("地狱蠕虫", Ink); title.Font = new Font(Font.FontFamily, 15, FontStyle.Bold);
            title.Margin = new Padding(0, 3, 18, 0); top.Controls.Add(title);
            regionList.DropDownStyle = ComboBoxStyle.DropDownList; regionList.FlatStyle = FlatStyle.Flat;
            regionList.BackColor = Surface; regionList.ForeColor = Ink; regionList.Width = 126;
            regionList.Margin = new Padding(0, 7, 12, 0); top.Controls.Add(regionList);
            summary.AutoSize = true; summary.ForeColor = Color.FromArgb(255, 206, 128);
            summary.Margin = new Padding(0, 10, 0, 0); top.Controls.Add(summary); layout.Controls.Add(top, 0, 0);

            instructions.Dock = DockStyle.Fill; instructions.ForeColor = Ink;
            instructions.TextAlign = ContentAlignment.MiddleLeft; instructions.Margin = Padding.Empty;
            layout.Controls.Add(instructions, 0, 1);
            var views = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            views.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64)); views.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
            views.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(views, 0, 2);
            views.Controls.Add(ViewGroup("区域底图", "滚轮缩放 · 拖动平移", atlas), 0, 0);
            views.Controls.Add(ViewGroup("小地图取景", "手动对齐时显示", mini), 1, 0);
            mini.EmptyText = "在游戏中按 Ctrl + Alt + M 开启自动标记。\n首次拖框选中小地图内的地形。";
            atlas.Picked += p => Pick(true, p);
            mini.Picked += p => Pick(false, p);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
            capture = ActionButton("自动标记", () => Arm(false, true)); buttons.Controls.Add(capture);
            capture.BackColor = Color.FromArgb(248, 201, 126); capture.ForeColor = Color.FromArgb(35, 29, 20);
            buttons.Controls.Add(ActionButton("手动对齐", () => Arm(false, false)));
            reframe = ActionButton("重选边框", () => Arm(true, true)); buttons.Controls.Add(reframe);
            undo = ActionButton("撤回地标", Undo); buttons.Controls.Add(undo);
            buttons.Controls.Add(ActionButton("底图全览", atlas.FitImage));
            start = ActionButton("开始提示", StartOrToggle);
            buttons.Controls.Add(start); layout.Controls.Add(buttons, 0, 3);
            status.ForeColor = Muted; status.TextAlign = ContentAlignment.MiddleLeft; status.Dock = DockStyle.Fill;
            status.Margin = Padding.Empty; layout.Controls.Add(status, 0, 4);

            var regions = AtlasRegion.Load(maps);
            automatic = new AutoAlignment(maps, regions);
            regionList.Items.AddRange(regions);
            regionList.SelectedIndexChanged += (s, e) => SelectRegion();
            regionList.SelectedItem = regions.FirstOrDefault(r => r.Id == prefs.RegionId) ?? regions.First();
            notice.Icon = Icon; notice.Text = Text;
            notice.DoubleClick += (s, e) => RestorePanel();
            tick.Tick += (s, e) => Poll();
            if (prefs.AutoStart && prefs.HasCrop(prefs.Client)) {
                wantAutomatic = true; pending = CaptureStep.UseSaved;
            }
        }
        private static Label Caption(string text, Color color)
        {
            return new Label { Text = text, AutoSize = true, ForeColor = color, TextAlign = ContentAlignment.MiddleLeft };
        }
        private static Control ViewGroup(string title, string tip, MapView view)
        {
            var panel = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1,
                Padding = new Padding(1), BackColor = Surface, Margin = new Padding(0, 0, 6, 0) };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30)); panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            var label = Caption(title, Ink); label.Margin = new Padding(8, 5, 6, 0);
            var hint = Caption(tip, Muted); hint.Margin = new Padding(3, 5, 0, 0);
            bar.Controls.Add(label); bar.Controls.Add(hint); panel.Controls.Add(bar, 0, 0);
            view.Dock = DockStyle.Fill; view.Margin = Padding.Empty; panel.Controls.Add(view, 0, 1);
            return panel;
        }
        private Button ActionButton(string text, Action action)
        {
            var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(9, 2, 9, 2), FlatStyle = FlatStyle.Flat, BackColor = Surface, ForeColor = Ink,
                UseVisualStyleBackColor = false, Margin = new Padding(0, 0, 7, 0), Cursor = Cursors.Hand };
            button.FlatAppearance.BorderSize = 0; button.Click += (s, e) => action(); return button;
        }
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            status.Text = "游戏内快捷键     Ctrl + Alt + M 自动标记     ·     Ctrl + Alt + H 暂停或继续";
            tick.Start();
        }
        private void SetGameFocus(bool focused)
        {
            if (gameFocused == focused) return;
            gameFocused = focused;
            if (focused) {
                captureKey = Desktop.RegisterHotKey(Handle, 1, 0x4003, (uint)Keys.M);
                toggleKey = Desktop.RegisterHotKey(Handle, 2, 0x4003, (uint)Keys.H);
                if (!captureKey || !toggleKey)
                    status.Text = "部分快捷键已被占用。可用窗口底部的按钮开启或暂停提示。";
                mini.EmptyText = captureKey ? "在游戏中按 Ctrl + Alt + M 开启自动标记。\n首次拖框选中小地图内的地形。"
                    : "点下方的「自动标记」，然后切回游戏。\n首次拖框选中小地图内的地形。";
            } else {
                if (captureKey) Desktop.UnregisterHotKey(Handle, 1);
                if (toggleKey) Desktop.UnregisterHotKey(Handle, 2);
                captureKey = toggleKey = false;
            }
        }
        private void SelectRegion()
        {
            var selected = (AtlasRegion)regionList.SelectedItem;
            if (region != null && region != selected) settingsChanged = true;
            region = selected;
            if (!autoEnabled && !(pending != CaptureStep.None && wantAutomatic)) {
                if (tracker != null) mini.SetImage(null);
                StopLive();
            }
            using (var original = new Bitmap(Path.Combine(maps, region.Id + ".png"))) {
                if (original.Size != region.Size) throw new InvalidDataException(region.Name + "的底图尺寸不符。");
                atlas.SetImage(new Bitmap(original));
            }
            atlas.Sites = region.Sites; mini.Landmarks.Clear(); mini.Sites = new PointF[0];
            mini.Preview = null; prefs.RegionId = region.Id;
            summary.Text = region.Sites.Length + " 处候选位置";
            Describe();
        }
        private int PickCount { get { return atlas.Landmarks.Count + mini.Landmarks.Count; } }
        private void Describe()
        {
            undo.Enabled = PickCount > 0;
            reframe.Enabled = prefs.Crop.Width > 0;
            bool live = autoEnabled || tracker != null;
            start.Enabled = live || mini.Preview.HasValue;
            start.Text = !live ? "开始提示" : paused ? "继续提示" : "暂停提示";
            if (autoEnabled) instructions.Text = paused ? "自动标记已暂停。" : "自动标记已开启。小地图出现狂潮红色地形时，金圈会贴在对应的伏击位置上。";
            else if (tracker != null) instructions.Text = paused ? "提示已暂停。角色仍在原地时可以继续。" : "已按手选地标对齐，金圈只显示在小地图的狂潮地形上。";
            else if (mini.Picture == null) instructions.Text = "点「自动标记」或在游戏内按 Ctrl + Alt + M。工具会从七个地区中匹配当前地形。";
            else {
                string[] steps = {
                    "在左侧底图点一个小地图上也看得见的路口或地标，作为 A 点。",
                    "在右侧小地图点同一个 A 点。",
                    "在左侧底图选择第二个地标 B。与 A 点相隔越远，对齐越准。",
                    "在右侧小地图点同一个 B 点。",
                    "两处地标已对齐。确认右图的预览后，点「开始提示」并切回游戏。"
                };
                instructions.Text = steps[PickCount];
            }
            mini.Invalidate(); atlas.Invalidate();
        }
        private void Pick(bool onAtlas, PointF p)
        {
            if (mini.Picture == null || autoEnabled || tracker != null || PickCount >= 4) return;
            if (onAtlas != (PickCount % 2 == 0)) { status.Text = instructions.Text; return; }
            var picks = onAtlas ? atlas.Landmarks : mini.Landmarks; picks.Add(p);
            if (PickCount == 4) {
                MapTransform fit;
                if (!MapTransform.Fit(atlas.Landmarks[0], atlas.Landmarks[1], mini.Landmarks[0], mini.Landmarks[1], mini.Picture.Size, out fit)) {
                    atlas.Landmarks.RemoveAt(1); mini.Landmarks.RemoveAt(1);
                    status.Text = "两个地标太近。请重新选一个离 A 更远的 B 点。";
                    Describe(); return;
                }
                calibration = fit; mini.Preview = fit; mini.Sites = region.Sites;
            }
            Describe(); status.Text = "金圈表示数据中的伏击候选位置。圈的大小仅供辨认。";
        }
        private void Undo()
        {
            if (PickCount == 0) return;
            StopLive();
            var picks = PickCount % 2 == 0 ? mini.Landmarks : atlas.Landmarks;
            picks.RemoveAt(picks.Count - 1); mini.Sites = new PointF[0]; mini.Preview = null; Describe();
        }
        private void Arm(bool force, bool auto)
        {
            StopLive();
            wantAutomatic = auto;
            pending = force ? CaptureStep.Choose : CaptureStep.UseSaved;
            earliestCapture = DateTime.UtcNow.AddMilliseconds(240);
            status.Text = "等待切回《暗黑破坏神 IV》。还未进游戏时，可以先查看区域底图。";
            IntPtr hwnd; Rectangle client;
            if (!Desktop.ForegroundGame(out hwnd, out client)) {
                var games = System.Diagnostics.Process.GetProcessesByName("Diablo IV");
                bool open = games.Length > 0;
                foreach (var game in games) game.Dispose();
                if (!open) {
                    Describe();
                    status.Text = "等待游戏进入前台。首次使用时，会提示你拖框选中小地图。"; return;
                }
            }
            WindowState = FormWindowState.Minimized;
        }
        private void StopLive()
        {
            automatic.Reset(); pending = CaptureStep.None;
            tracker = null; liveRegion = null; paused = false; autoEnabled = false; firstMiss = DateTime.MinValue;
            layer.Hide(); notice.Visible = false;
        }
        private void RememberAutomatic(bool value)
        {
            if (prefs.AutoStart != value) { prefs.AutoStart = value; settingsChanged = true; }
        }
        private void StartOrToggle()
        {
            if (autoEnabled || tracker != null) {
                paused = !paused; firstMiss = DateTime.MinValue; layer.Hide(); Describe();
                if (autoEnabled) {
                    automatic.Reset(); tracker = null; RememberAutomatic(!paused); SavePreferences();
                }
                if (!paused) WindowState = FormWindowState.Minimized;
                return;
            }
            if (!mini.Preview.HasValue || mini.Picture == null) return;
            pending = CaptureStep.None;
            var next = new TerrainTracker(new MapFrame(mini.Picture));
            if (!next.HasTexture) {
                status.Text = "取景内可辨认的地形太少。移到路口附近，再取一次小地图。"; return;
            }
            tracker = next; liveRegion = region; paused = false; firstMiss = DateTime.MinValue;
            notice.Visible = true; Describe(); WindowState = FormWindowState.Minimized;
        }
        private void RestorePanel()
        {
            WindowState = FormWindowState.Normal; Show(); Activate();
        }
        private void LoseLocation(string message)
        {
            StopLive(); mini.SetImage(null); atlas.Landmarks.Clear(); Describe(); status.Text = message;
            notice.Visible = true;
            if (WindowState == FormWindowState.Minimized)
                notice.ShowBalloonTip(1800, Text, message, ToolTipIcon.Info);
        }
        private void HideOnFocusLoss()
        {
            layer.Hide(); firstMiss = DateTime.MinValue;
            if (autoEnabled) { automatic.Reset(); tracker = null; }
        }
        private void Poll()
        {
            if (busy) return;
            busy = true;
            try {
                IntPtr hwnd; Rectangle client;
                bool focused = Desktop.ForegroundGame(out hwnd, out client);
                SetGameFocus(focused);
                if (!focused) { HideOnFocusLoss(); return; }
                if (pending == CaptureStep.None && ((!autoEnabled && tracker == null) || paused)) return;
                if (pending != CaptureStep.None) {
                    if (DateTime.UtcNow >= earliestCapture) TakeSample(hwnd, client);
                    return;
                }
                if (!prefs.HasCrop(client.Size) || (!autoEnabled && hwnd != sampleWindow)) {
                    LoseLocation("窗口尺寸已变更，请按 Ctrl + Alt + M 重新框选小地图。"); return;
                }
                if (autoEnabled && hwnd != sampleWindow) {
                    layer.Hide(); automatic.Reset(); tracker = null; sampleWindow = hwnd;
                }
                Rectangle rect = prefs.Crop; rect.Offset(client.Location);
                using (var frame = layer.CaptureTerrain(rect)) {
                    IntPtr after; Rectangle bounds;
                    if (!Desktop.ForegroundGame(out after, out bounds) || after != hwnd || bounds != client) {
                        HideOnFocusLoss(); return;
                    }
                    TrackVisibleFrame(frame, rect, DateTime.UtcNow);
                }
            } catch (Exception ex) {
                if (ex is IOException || ex is UnauthorizedAccessException) {
                    LoseLocation("无法打开区域底图。请检查程序旁的 maps 文件夹。"); return;
                }
                if (!(ex is Win32Exception || ex is System.Runtime.InteropServices.ExternalException ||
                      ex is ArgumentException || ex is InvalidOperationException)) throw;
                pending = CaptureStep.None;
                LoseLocation("无法读取或绘制小地图。请使用窗口化或无边框模式，重新取图。");
            } finally { busy = false; }
        }
        internal void TrackVisibleFrame(Bitmap frame, Rectangle rect, DateTime now)
        {
            var visible = new MapFrame(frame);
            PointF shift;
            if (tracker == null) {
                layer.Hide();
                if (!autoEnabled || !TryAutoLock(visible, rect.Size, now, out shift)) {
                    status.Text = visible.Tide.Any ? "正在比对七区地形。地形难以辨认时，可在窗口中选择「手动对齐」。"
                        : "等待小地图出现地狱狂潮的红色地形。";
                    return;
                }
            } else if (!tracker.TryTrack(visible, out shift)) {
                layer.Hide();
                if (firstMiss == DateTime.MinValue) firstMiss = now;
                if (autoEnabled && (now - firstMiss).TotalSeconds >= .5) {
                    automatic.Reset(); tracker = null; firstMiss = DateTime.MinValue;
                    status.Text = "地形已改变，正在重新定位。";
                } else if (!autoEnabled && (now - firstMiss).TotalSeconds > 2) {
                    LoseLocation("小地图地形已变化。按 Ctrl + Alt + M 自动定位，或在窗口中手动对齐。");
                }
                return;
            } else if (autoEnabled && now >= nextAnchor) {
                // Periodic absolute fixes limit drift on long rides.
                PointF renewed;
                if (TryAutoLock(visible, rect.Size, now, out renewed)) shift = renewed;
            }
            firstMiss = DateTime.MinValue;
            if (sampleWindow != IntPtr.Zero && Desktop.GetForegroundWindow() != sampleWindow) {
                HideOnFocusLoss(); return;
            }
            var sites = autoEnabled ? liveRegion.LiveSites : liveRegion.Sites;
            int count = layer.PaintSites(rect, sites, calibration.Shift(shift.X, shift.Y), visible.Tide);
            status.Text = visible.Tide.Any ? liveRegion.Name + " · 当前小地图红区内有 " + count + " 处候选位置。"
                : "小地图内未识别到狂潮红区，提示已隐藏。";
        }
        private bool TryAutoLock(MapFrame frame, Size size, DateTime now, out PointF shift)
        {
            AtlasMatch match; TerrainTracker aligned;
            if (!automatic.TryLocate(frame, size, now, out match, out aligned, out shift)) return false;
            calibration = match.Transform; liveRegion = match.Region; tracker = aligned;
            if (region != liveRegion) regionList.SelectedItem = liveRegion;
            nextAnchor = now.AddSeconds(20); return true;
        }
        internal void BeginAutomatic(IntPtr hwnd)
        {
            StopLive(); sampleWindow = hwnd; autoEnabled = true; notice.Visible = true;
            mini.SetImage(null); atlas.Landmarks.Clear(); RememberAutomatic(true); Describe();
            status.Text = "等待游戏小地图的狂潮地形。";
        }
        private void TakeSample(IntPtr hwnd, Rectangle client)
        {
            if (pending == CaptureStep.Choose || !prefs.HasCrop(client.Size) ||
                (pending == CaptureStep.AfterSelection && hwnd != sampleWindow)) {
                pending = CaptureStep.None;
                using (var selector = new CropSelector(client)) {
                    if (selector.ShowDialog() != DialogResult.OK) { RestorePanel(); Describe(); return; }
                    prefs.Client = client.Size; prefs.Crop = selector.Selection; sampleWindow = hwnd;
                    settingsChanged = true;
                }
                pending = CaptureStep.AfterSelection; earliestCapture = DateTime.UtcNow.AddMilliseconds(220);
                return;
            }
            pending = CaptureStep.None;
            if (wantAutomatic) {
                BeginAutomatic(hwnd); SavePreferences(); return;
            }
            var rect = prefs.Crop; rect.Offset(client.Location);
            UseSnapshot(layer.CaptureTerrain(rect), hwnd);
            RememberAutomatic(false);
            RestorePanel(); SavePreferences();
        }
        internal void UseSnapshot(Bitmap image, IntPtr hwnd)
        {
            sampleWindow = hwnd;
            mini.SetImage(image); mini.Sites = new PointF[0]; atlas.Landmarks.Clear();
            mini.Tide = new MapFrame(image).Tide;
            Describe();
            status.Text = "角色站定时，用地图上形状清楚的路口或建筑转角来对齐。";
        }
        private void SavePreferences()
        {
            if (!settingsChanged) return;
            try { prefs.Save(); settingsChanged = false; }
            catch (IOException) { status.Text = "设置未能写入磁盘，本次取景仍可使用。"; }
            catch (UnauthorizedAccessException) { status.Text = "当前目录无法保存设置，本次取景仍可使用。"; }
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x312 && !busy) {
                IntPtr hwnd; Rectangle rect;
                if (Desktop.ForegroundGame(out hwnd, out rect)) {
                    if (m.WParam.ToInt32() == 1) Arm(false, true);
                    if (m.WParam.ToInt32() == 2 && (autoEnabled || tracker != null)) StartOrToggle();
                }
            }
            base.WndProc(ref m);
        }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            tick.Stop(); tick.Dispose();
            automatic.Reset();
            if (captureKey) Desktop.UnregisterHotKey(Handle, 1);
            if (toggleKey) Desktop.UnregisterHotKey(Handle, 2);
            SavePreferences(); notice.Visible = false; notice.Dispose(); layer.Dispose();
            base.OnFormClosed(e);
        }
    }
}
