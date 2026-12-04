using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace HellwormMap
{
    internal sealed class CoordinateWindow : Form
    {
        private readonly string maps;
        private readonly AtlasRegion[] regions;
        private readonly Navigation nav;
        private readonly PlayerTrack live;
        private readonly FenrisLocations events;
        private readonly CoordinateOptions options;
        private FenrisTail tail;
        private readonly MapView atlas = new MapView();
        private readonly CoordinatePreview preview = new CoordinatePreview();
        private readonly Overlay overlay = new Overlay();
        private readonly ComboBox area = new ComboBox(), movement = new ComboBox();
        private readonly NumericUpDown speed = new NumericUpDown(), span = new NumericUpDown(), groundWidth = new NumericUpDown();
        private readonly Label location = new Label(), status = new Label();
        private readonly Button enable = new Button(), replay = new Button(), pin = new Button();
        private readonly Timer timer = new Timer { Interval = 100 };
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private List<PlayerFix> playback;
        private readonly MouseWalk mouse = new MouseWalk(), practiceMouse = new MouseWalk();
        private PlayerTrack practice;
        private IntPtr mouseGame;
        private bool rawMouse;
        private double playStart, previous, nextRead, mouseTime;
        private bool demo, armed, picking, browsing, resizing, busy, hotkey, pauseKey, following, selectingArea;
        private AtlasRegion displayed;

        public CoordinateWindow(string folder) : this(folder, CoordinateOptions.Load(folder)) { }
        internal CoordinateWindow(string folder, CoordinateOptions settings)
        {
            maps = folder; regions = AtlasRegion.Load(maps); nav = new Navigation(maps, regions);
            options = settings; live = new PlayerTrack(nav);
            events = new FenrisLocations(nav); tail = new FenrisTail(options.Log);
            events.Cleared += () => { live.Clear(); mouse.Stop(); };
            events.RegionChanged += r => {
                if (r != null && !events.InTransit) live.ConfirmRegion(r);
                if (playback == null && !picking && !browsing && r != null) SelectArea(r);
            };
            events.Located += fix => {
                double age = (DateTime.UtcNow - fix.Time).TotalSeconds;
                live.Set(fix, age >= -1 && age <= 3);
                mouse.Stop(); mouseTime = clock.Elapsed.TotalSeconds;
            };
            Text = "地狱蠕虫地图 · 本地坐标"; Font = new Font("Microsoft YaHei UI", 9.5f);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1020, 620); MinimumSize = new Size(860, 520);
            BackColor = Color.FromArgb(24, 30, 33); ForeColor = Color.Gainsboro;

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), RowCount = 3, ColumnCount = 1 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize)); grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize)); Controls.Add(grid);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            area.DropDownStyle = ComboBoxStyle.DropDownList; area.Width = 104; area.Items.AddRange(regions); bar.Controls.Add(area);
            ButtonTo(bar, pin, "校正位置", () => {
                EndReplay(); picking = !picking; overlay.Hide();
                if (picking) { live.Invalidate(); status.Text = "角色站定后，在所选地区的底图上单击你所在的位置。"; }
                else status.Text = "已取消校正。";
                pin.Text = picking ? "取消校正" : "校正位置";
            });
            ButtonTo(bar, enable, "开启游戏图层", Toggle);
            ButtonTo(bar, new Button(), "重选边框", () => {
                EndReplay(); resizing = true; Arm(); status.Text = "切回游戏，以角色箭头为中心框选小地图。";
            });
            ButtonTo(bar, replay, "示例回放", () => { if (playback == null) BeginDemo(); else EndReplay(); });
            ButtonTo(bar, new Button(), "回放日志…", () => ChooseLog(true));
            ButtonTo(bar, new Button(), "旧版识图", OpenLegacy);
            grid.Controls.Add(bar, 0, 0);

            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 6, 0, 6) };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65)); body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); grid.Controls.Add(body, 0, 1);
            atlas.Dock = DockStyle.Fill; body.Controls.Add(atlas, 0, 0);
            var side = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 9, ColumnCount = 1, Padding = new Padding(6, 0, 0, 0) };
            side.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 9; i++) side.RowStyles.Add(i == 1 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            body.Controls.Add(side, 1, 0); side.Controls.Add(Caption("小地图预览"), 0, 0);
            preview.Dock = DockStyle.Fill; side.Controls.Add(preview, 0, 1);
            location.Dock = DockStyle.Fill; location.AutoSize = true; location.MinimumSize = new Size(0, 48);
            location.ForeColor = Color.PaleTurquoise; side.Controls.Add(location, 0, 2);
            movement.DropDownStyle = ComboBoxStyle.DropDownList; movement.Width = 158;
            movement.Items.AddRange(new object[] { "仅定位事件", "鼠标点地或按住" });
            movement.SelectedIndex = (int)options.Movement;
            Field(side, 3, "移动方式", movement);
            Number(speed, 1, 100, options.Speed, 1); Field(side, 4, "移速（世界单位/秒）", speed);
            Number(groundWidth, 5, 250, options.GroundWidth, 0); Field(side, 5, "点地范围（整屏宽）", groundWidth);
            Number(span, 20, 1000, options.Span, 0); Field(side, 6, "小地图横向跨度", span);
            var commands = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
            ButtonTo(commands, new Button(), "选择游戏日志…", () => ChooseLog(false));
            ButtonTo(commands, new Button(), "底图全览", atlas.FitImage); side.Controls.Add(commands, 0, 7);
            side.Controls.Add(Caption("金圈为伏击候选点。狂潮范围以游戏为准。"), 0, 8);
            status.Dock = DockStyle.Fill; status.AutoSize = true; status.Padding = new Padding(2, 3, 0, 0);
            status.Text = "在游戏中传送至传送点，或用「校正位置」指定起点。可用「示例回放」测试图层。";
            grid.Controls.Add(status, 0, 2);
            movement.SelectedIndexChanged += (s, e) => {
                options.Movement = (MovementMode)movement.SelectedIndex; live.Invalidate(); Save();
                status.Text = "已切换移动方式。请重新校正位置或使用一次传送点。";
            };
            speed.ValueChanged += (s, e) => { options.Speed = speed.Value; Save(); };
            groundWidth.ValueChanged += (s, e) => { options.GroundWidth = groundWidth.Value; Save(); };
            span.ValueChanged += (s, e) => { options.Span = span.Value; preview.PlaneWidth = (double)span.Value; preview.Invalidate(); Save(); };
            preview.PlaneWidth = (double)options.Span;
            area.SelectedIndexChanged += (s, e) => {
                var chosen = area.SelectedItem as AtlasRegion;
                if (!selectingArea && chosen != displayed) { EndReplay(); browsing = true; }
                Display(chosen);
            };
            atlas.Picked += ManualPosition;
            preview.MouseDown += (s, e) => {
                if (!demo || e.Button != MouseButtons.Left || !preview.World.HasValue) return;
                if (practice == null) {
                    practice = new PlayerTrack(nav);
                    practice.Set(new PlayerFix(preview.MapRegion, preview.World.Value, DateTime.UtcNow, "鼠标试走"), true);
                    previous = clock.Elapsed.TotalSeconds;
                }
                preview.Capture = true;
                AimPractice(e.Location);
                status.Text = "鼠标试走中。点地设定终点，按住可以转向。「结束回放」返回游戏日志。";
            };
            preview.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) preview.Capture = false; };
            SelectArea(regions[0]); timer.Tick += (s, e) => Poll(); timer.Start();
        }

        private static Label Caption(string text) { return new Label { Text = text, AutoSize = true, Margin = new Padding(3, 5, 3, 5) }; }
        private static void Number(NumericUpDown box, int min, int max, decimal value, int digits)
        {
            box.Minimum = min; box.Maximum = max; box.DecimalPlaces = digits;
            box.Increment = digits == 0 ? 5 : .5m; box.Value = value; box.Width = 68;
        }
        private static void Field(TableLayoutPanel parent, int row, string label, Control input)
        {
            var line = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
            line.Controls.Add(Caption(label)); line.Controls.Add(input); parent.Controls.Add(line, 0, row);
        }
        private static void ButtonTo(Control parent, Button b, string text, Action action)
        {
            b.Text = text; b.AutoSize = true; b.AutoSizeMode = AutoSizeMode.GrowAndShrink; b.FlatStyle = FlatStyle.Flat;
            b.BackColor = Color.FromArgb(47, 56, 58); b.ForeColor = Color.WhiteSmoke; b.Padding = new Padding(4, 1, 4, 1);
            b.FlatAppearance.BorderSize = 0; b.Click += (s, e) => action(); parent.Controls.Add(b);
        }
        private void SelectArea(AtlasRegion region)
        {
            if (area.SelectedItem == region) return;
            selectingArea = true;
            try { area.SelectedItem = region; } finally { selectingArea = false; }
        }
        private void Display(AtlasRegion region)
        {
            if (region == null || displayed == region) return;
            using (var image = new Bitmap(Path.Combine(maps, region.Id + ".png"))) atlas.SetImage(new Bitmap(image));
            displayed = region; atlas.Sites = region.Sites; preview.World = null;
            preview.MapRegion = region; preview.Terrain = atlas.Picture; preview.Invalidate();
        }
        private void ManualPosition(PointF mapPoint)
        {
            if (!picking) return;
            if (events.InTransit || events.OutsidePlayableWorld) {
                status.Text = "游戏正在切图或位于副本，返回大世界后可以校正。"; return;
            }
            var world = displayed.WorldPoint(mapPoint);
            var region = nav.RegionAt(world, displayed);
            if (region == null) { status.Text = "该点位于已知大世界边界以外，请重新选择。"; return; }
            string correction = "已设定起点。开启游戏图层后切回游戏。";
            if (live.Region == region && live.Travel > 0) {
                double dx = world.X - live.World.X, dy = world.Y - live.World.Y;
                correction = String.Format("已校正。刚才的推算位置距你选定的位置 {0:F1} 个世界单位。", Math.Sqrt(dx*dx + dy*dy));
            }
            live.Set(new PlayerFix(region, world, DateTime.UtcNow, "手动校正"), true);
            picking = browsing = false; pin.Text = "校正位置"; status.Text = correction;
            ShowPosition(region, world, "手动校正");
        }
        private void Arm()
        {
            EndReplay(); picking = browsing = false; pin.Text = "校正位置"; armed = true;
            enable.Text = "暂停游戏图层"; status.Text = "等待游戏前台。Ctrl + Alt + H 可暂停或继续。";
        }
        private void Stop()
        {
            armed = false; following = false; resizing = false; overlay.Hide(); enable.Text = "开启游戏图层";
            SetMouseGame(IntPtr.Zero); live.Invalidate();
        }
        private void Toggle()
        {
            if (!armed) Arm(); else { Stop(); status.Text = "游戏图层已暂停。"; }
        }
        private void KeysForGame(bool focused)
        {
            if (focused && !lastFocus) {
                hotkey = Desktop.RegisterHotKey(Handle, 11, 0x4003, (uint)Keys.M);
                pauseKey = Desktop.RegisterHotKey(Handle, 12, 0x4003, (uint)Keys.H);
            } else if (!focused && lastFocus) {
                if (hotkey) Desktop.UnregisterHotKey(Handle, 11);
                if (pauseKey) Desktop.UnregisterHotKey(Handle, 12);
                hotkey = pauseKey = false;
            }
            lastFocus = focused;
        }
        private bool lastFocus;
        private void SetMouseGame(IntPtr game)
        {
            if (mouseGame == game) return;
            if (rawMouse) GameMouse.Listen(IntPtr.Zero);
            mouseGame = game; mouse.Stop(); mouseTime = clock.Elapsed.TotalSeconds;
            rawMouse = game != IntPtr.Zero && GameMouse.Listen(Handle);
            if (game != IntPtr.Zero && !rawMouse) status.Text = "短点击监听未能开启，按住鼠标仍可推算。";
        }
        private void AimGame(Rectangle client)
        {
            var cursor = Cursor.Position;
            var hud = options.Crop; hud.Offset(client.Location);
            if (GameMouse.StandingStill || hud.Contains(cursor)) { mouse.Stop(); return; }
            // The camera foreshortens the vertical direction on level ground.
            mouse.Aim(cursor, client, (double)options.GroundWidth, .70);
        }
        private void AdvanceMouse(double now)
        {
            mouse.Advance(live, now - mouseTime, (double)options.Speed); mouseTime = now;
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x00ff && rawMouse && !busy && live.Current && GameMouse.IsPress(m.LParam)) {
                IntPtr hwnd; Rectangle client;
                if (Desktop.ForegroundGame(out hwnd, out client) && hwnd == mouseGame) {
                    AdvanceMouse(clock.Elapsed.TotalSeconds); AimGame(client);
                }
            }
            if (m.Msg == 0x312 && !busy && (m.WParam.ToInt32() == 11 || m.WParam.ToInt32() == 12)) Toggle();
            base.WndProc(ref m);
        }
        private void Poll()
        {
            if (busy) return;
            busy = true;
            try {
                double now = clock.Elapsed.TotalSeconds, dt = now - previous; previous = now;
                if (now >= nextRead) { tail.Read(events); nextRead = now + .25; }
                IntPtr hwnd; Rectangle client;
                bool focused = Desktop.ForegroundGame(out hwnd, out client);
                KeysForGame(focused && playback == null);
                if (playback != null) { PaintReplay(now, dt); return; }
                if (focused && armed && (resizing || !options.Fits(client.Size))) {
                    SetMouseGame(IntPtr.Zero); overlay.Hide(); following = false;
                    using (var selector = new CropSelector(client, "以角色箭头为中心，框选小地图内部。松开确认，Esc 取消。")) {
                        if (selector.ShowDialog() == DialogResult.OK) {
                            options.Client = client.Size; options.Crop = selector.Selection; resizing = false; Save();
                        } else Stop();
                    }
                    previous = clock.Elapsed.TotalSeconds; return;
                }
                bool canFollow = focused && armed && !picking && (tail.Ready || tail.Error != null) &&
                    !events.InTransit && !events.OutsidePlayableWorld;
                if (canFollow) browsing = false;
                if (following && !canFollow) live.Invalidate();
                if (live.Current && (!canFollow || options.Movement == MovementMode.Anchors)) {
                    bool waitingForGame = !focused && !following && live.Anchor.Source == "手动校正" &&
                        options.Movement != MovementMode.Anchors;
                    if ((DateTime.UtcNow - live.Anchor.Time).TotalSeconds > (waitingForGame ? 30 : 3)) live.Invalidate();
                }
                SetMouseGame(canFollow && live.Current && options.Movement == MovementMode.Mouse ? hwnd : IntPtr.Zero);
                if (mouseGame != IntPtr.Zero) {
                    if (GameMouse.StandingStill) mouse.Stop();
                    AdvanceMouse(clock.Elapsed.TotalSeconds);
                    if (GameMouse.LeftHeld) AimGame(client);
                }
                following = canFollow;
                if (live.Anchor == null || live.Region == null) {
                    ShowPosition(null, PointF.Empty, tail.Error ?? (events.InTransit ? "正在传送" :
                        events.OutsidePlayableWorld ? "大世界以外" : "等待传送点或手动校正"));
                    overlay.Hide(); return;
                }
                string source = live.Travel > 0 ? "移动推算" : live.Anchor.Source;
                if (!live.Current) source = "上次定位 · " + source;
                ShowPosition(live.Region, live.World, source + "  " + live.Anchor.Time.ToLocalTime().ToString("HH:mm:ss"),
                    live.Travel > 0, !live.Current);
                if (!canFollow || !live.Current || Desktop.GetForegroundWindow() != hwnd) { overlay.Hide(); return; }
                var bounds = options.Crop; bounds.Offset(client.Location);
                var pose = live.Region.Minimap(live.World, (double)options.Span, bounds.Size);
                overlay.PaintSites(bounds, live.Region.Sites, pose, null, live.Travel > 0);
            } catch (System.ComponentModel.Win32Exception) { Stop(); status.Text = "游戏图层暂时无法绘制。可重新开启。"; }
            finally { busy = false; }
        }
        private void ShowPosition(AtlasRegion region, PointF world, string source, bool estimated = false, bool historical = false)
        {
            if (region != null && !picking && !browsing) SelectArea(region);
            PointF? player = region == displayed && region != null ? (PointF?)region.MapPoint(world) : null;
            if (atlas.Player != player || atlas.HistoricalPlayer != historical) {
                atlas.Player = player; atlas.HistoricalPlayer = historical; atlas.Invalidate();
            }
            PointF? center = player.HasValue ? (PointF?)world : null;
            if (preview.World != center || preview.Estimated != estimated || preview.Historical != historical) {
                preview.World = center; preview.Estimated = estimated; preview.Historical = historical; preview.Invalidate();
            }
            location.Text = region == null ? source : String.Format("{0}  ·  {1}\nX  {2:F2}     Y  {3:F2}", region.Name, source, world.X, world.Y);
        }
        private void BeginDemo()
        {
            Stop(); picking = browsing = false; pin.Text = "校正位置"; demo = true;
            playback = regions.Select(r => new PlayerFix(r, r.WorldPoint(r.Sites[0]), DateTime.MinValue, "示例")).ToList();
            playStart = clock.Elapsed.TotalSeconds; replay.Text = "结束回放";
            status.Text = "示例每三秒换区。点击或按住右侧小地图，可以接管角色试走。";
            PaintReplay(playStart, 0);
        }
        private void AimPractice(Point cursor)
        {
            // The preview is a north-up map. One map-plane unit spans 1/sqrt(2) world units.
            practiceMouse.Aim(cursor, preview.ClientRectangle, (double)options.Span / Math.Sqrt(2), 1);
        }
        private void PaintReplay(double now, double dt)
        {
            if (practice != null) {
                if (preview.Capture) AimPractice(preview.PointToClient(Cursor.Position));
                practiceMouse.Advance(practice, dt, (double)options.Speed);
                ShowPosition(practice.Region, practice.World, "鼠标试走", practice.Travel > 0); return;
            }
            double step = (now - playStart) / 3;
            var fix = playback[(int)step % playback.Count]; var point = fix.World;
            if (demo) {
                float offset = (float)((step - Math.Floor(step) - .5) * 42);
                point.X -= offset; point.Y += offset;
            }
            ShowPosition(fix.Region, point, demo ? "示例回放" : "日志回放  " + fix.Time.ToLocalTime().ToString("HH:mm:ss"));
        }
        private void EndReplay()
        {
            if (playback == null) return;
            playback = null; demo = false; practice = null; practiceMouse.Stop(); preview.Capture = false; replay.Text = "示例回放";
            status.Text = "已回到游戏日志。"; preview.World = null; atlas.Player = null; atlas.Invalidate(); preview.Invalidate();
        }
        private void ChooseLog(bool forReplay)
        {
            using (var dlg = new OpenFileDialog { Filter = "游戏日志|*FenrisDebug*.txt|文本文件|*.txt", CheckFileExists = true,
                InitialDirectory = Path.GetDirectoryName(options.Log), Title = forReplay ? "选择要回放的游戏日志" : "选择当前游戏的 FenrisDebug.txt" }) {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                if (!forReplay) {
                    EndReplay(); Stop(); events.Reset(); options.Log = dlg.FileName; tail = new FenrisTail(options.Log); Save();
                    status.Text = "已连接 " + Path.GetFileName(options.Log); return;
                }
                List<PlayerFix> fixes;
                try { fixes = FenrisLocations.ReadFixes(dlg.FileName, nav); }
                catch (IOException) { status.Text = "无法读取选中的日志。"; return; }
                catch (UnauthorizedAccessException) { status.Text = "无法读取选中的日志。"; return; }
                if (fixes.Count == 0) { status.Text = "这份日志没有可确认的室外落点。"; return; }
                EndReplay(); Stop(); picking = browsing = false; pin.Text = "校正位置"; demo = false; playback = fixes;
                playStart = clock.Elapsed.TotalSeconds; replay.Text = "结束回放";
                status.Text = "日志中有 " + fixes.Count + " 次可确认定位。每三秒切换一条记录。"; PaintReplay(playStart, 0);
            }
        }
        private void Save()
        {
            try { options.Save(); }
            catch (IOException) { status.Text = "设置本次生效，写入磁盘失败。"; }
            catch (UnauthorizedAccessException) { status.Text = "设置本次生效，当前目录无法写入。"; }
        }
        private void OpenLegacy()
        {
            Stop(); EndReplay(); timer.Stop(); KeysForGame(false); Hide();
            try { using (var old = new MainWindow(maps)) old.ShowDialog(); }
            finally { Show(); previous = clock.Elapsed.TotalSeconds; timer.Start(); }
        }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            timer.Stop(); timer.Dispose(); SetMouseGame(IntPtr.Zero); KeysForGame(false); overlay.Dispose(); base.OnFormClosed(e);
        }
    }
}
