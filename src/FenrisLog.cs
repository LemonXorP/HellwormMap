using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace HellwormMap
{
    internal sealed class FenrisLocations
    {
        private readonly Navigation nav;
        private Waypoint destination;
        private string world;
        public bool InTransit { get; private set; }
        public bool OutsidePlayableWorld { get { return world != null && world != nav.OutdoorWorld; } }
        public AtlasRegion Region { get; private set; }
        public event Action Cleared;
        public event Action<AtlasRegion> RegionChanged;
        public event Action<PlayerFix> Located;
        private static readonly Regex adjustment = new Regex(
            @"^\[Game\] Adjusting world (\w+) \(\d+\) subzone from .+? to (\w+) \(\d+\)", RegexOptions.CultureInvariant);
        private static readonly Regex snap = new Regex(
            @"^\[Game\] Local player long distance snap \(([-+0-9.]+),\s*([-+0-9.]+),\s*[-+0-9.]+ vs ", RegexOptions.CultureInvariant);

        public FenrisLocations(Navigation navigation) { nav = navigation; }
        public static List<PlayerFix> ReadFixes(string fileName, Navigation navigation)
        {
            var result = new List<PlayerFix>();
            var reader = new FenrisLocations(navigation);
            reader.Located += result.Add;
            using (var file = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var lines = new StreamReader(file)) {
                string line;
                while ((line = lines.ReadLine()) != null) reader.Accept(line);
            }
            return result;
        }
        public void Reset()
        {
            world = null; InTransit = false; destination = null; SetRegion(null); Clear();
        }
        private void Clear() { if (Cleared != null) Cleared(); }
        private void SetRegion(AtlasRegion region)
        {
            if (Region == region) return;
            Region = region; if (RegionChanged != null) RegionChanged(region);
        }
        private void BeginWarp(Waypoint point)
        {
            InTransit = true; destination = point; SetRegion(null); Clear();
        }
        private void Emit(string line, AtlasRegion region, PointF point, string source)
        {
            // Fenris prefixes records with a UTC date/time followed by the frame number.
            int end = line.IndexOf(' ', 13);
            DateTime time;
            if (end < 0 || !DateTime.TryParseExact(line.Substring(2, end - 2), "yyyy.MM.dd HH:mm:ss.FFFFFFF",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out time)) return;
            SetRegion(region);
            if (Located != null) Located(new PlayerFix(region, point, time, source));
        }
        public void Accept(string line)
        {
            int tag = line.IndexOf('\t');
            if (tag < 0 || line.Length < 24) return;
            string msg = line.Substring(tag + 1).TrimEnd('\r');
            const string numeric = "[Game] Teleporting to waypoint ";
            const string named = "[WarpManager] Intro waypoint to LevelArea '";
            const string entered = "[Game] Client entered world | world: ";
            if (msg.StartsWith(numeric, StringComparison.Ordinal)) {
                BeginWarp(nav.FindWaypoint(msg.Substring(numeric.Length).Trim()));
            } else if (msg.StartsWith(named, StringComparison.Ordinal)) {
                BeginWarp(nav.FindWaypoint(msg.Substring(named.Length).TrimEnd('\'')));
            } else if (msg.StartsWith("[WarpManager] Intro ", StringComparison.Ordinal) ||
                       msg == "[WarpManager] After Login") {
                BeginWarp(null);
            } else if (msg == "[WarpManager] Waiting for limbo warp..." && !InTransit) {
                BeginWarp(null);
            } else if (msg.StartsWith(entered, StringComparison.Ordinal)) {
                int end = msg.IndexOf(" |", entered.Length, StringComparison.Ordinal);
                world = msg.Substring(entered.Length, (end < 0 ? msg.Length : end) - entered.Length);
                Clear();
                if (world != nav.OutdoorWorld) {
                    SetRegion(null);
                    if (world != "Limbo") destination = null;
                }
            } else if (msg.StartsWith("[Game] Adjusting world ", StringComparison.Ordinal)) {
                var m = adjustment.Match(msg);
                if (!m.Success) return;
                var next = m.Groups[1].Value == nav.OutdoorWorld ? nav.FromSubzone(m.Groups[2].Value) : null;
                if (next == null) Clear();
                SetRegion(next);
            } else if (msg == "[WarpManager] Waypoint completed" || msg == "[WarpManager] Portal completed") {
                var arrived = destination;
                destination = null;
                if (InTransit && msg == "[WarpManager] Waypoint completed" && world == nav.OutdoorWorld && arrived != null)
                    Emit(line, arrived.Region, arrived.World, "传送点");
                InTransit = false;
            } else if (!InTransit && world == nav.OutdoorWorld &&
                       msg.StartsWith("[Game] Local player long distance snap (", StringComparison.Ordinal)) {
                // During a transfer this vector can be the departure point in the previous world.
                var m = snap.Match(msg);
                float x, y;
                if (!m.Success || !float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out x) ||
                    !float.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out y)) return;
                var point = new PointF(x, y);
                var region = nav.RegionAt(point, Region);
                if (region != null && (Region == null || region == Region)) Emit(line, region, point, "游戏日志");
                else Clear();
            }
        }
    }

    // Open by name on each poll so a rotated file remains owned by the game. The
    // first record identifies the session even when Windows reuses creation time.
    internal sealed class FenrisTail
    {
        private readonly string path;
        private long offset;
        private string signature, partial = "";
        private readonly byte[] buffer = new byte[65536];
        public bool Ready { get; private set; }
        public string Error { get; private set; }
        public FenrisTail(string logPath) { path = logPath; }
        public void Read(FenrisLocations events)
        {
            try {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                    int headerSize = stream.Read(buffer, 0, 32);
                    string header = Encoding.ASCII.GetString(buffer, 0, headerSize);
                    if (header != signature || stream.Length < offset) {
                        events.Reset(); offset = 0; partial = ""; signature = header;
                    }
                    stream.Position = offset;
                    for (int batch = 0; batch < 4; batch++) {
                        int n = stream.Read(buffer, 0, buffer.Length);
                        if (n == 0) break;
                        offset += n;
                        string chunk = partial + Encoding.ASCII.GetString(buffer, 0, n);
                        int start = 0, end;
                        while ((end = chunk.IndexOf('\n', start)) >= 0) {
                            events.Accept(chunk.Substring(start, end - start)); start = end + 1;
                        }
                        partial = chunk.Length - start <= buffer.Length ? chunk.Substring(start) : "";
                    }
                    Ready = offset == stream.Length; Error = null;
                }
            } catch (IOException) { Lost(events, "等待 FenrisDebug.txt"); }
            catch (UnauthorizedAccessException) { Lost(events, "当前游戏日志无法读取"); }
        }
        private void Lost(FenrisLocations events, string message)
        {
            if (signature != null) events.Reset();
            offset = 0; signature = null; partial = ""; Ready = false; Error = message;
        }
    }
}
