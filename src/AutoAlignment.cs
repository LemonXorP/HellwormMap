using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;

namespace HellwormMap
{
    internal sealed class AutoAlignment
    {
        private readonly Lazy<AtlasLocator> locator;
        private Task<AtlasMatch> search;
        private CancellationTokenSource cancellation;
        private TerrainTracker duringSearch;
        private bool continuous;
        private DateTime retry;

        public AutoAlignment(string folder, AtlasRegion[] regions)
        {
            locator = new Lazy<AtlasLocator>(() => new AtlasLocator(folder, regions));
        }
        public void Reset()
        {
            retry = DateTime.MinValue;
            if (search == null) return;
            var old = cancellation;
            old.Cancel();
            search.ContinueWith(t => {
                // An abandoned search still owns its token and any loading exception.
                if (t.IsFaulted) t.Exception.Handle(error => true);
                old.Dispose();
            }, TaskScheduler.Default);
            search = null; duringSearch = null; cancellation = null;
        }
        public bool TryLocate(MapFrame frame, Size size, DateTime now, out AtlasMatch match,
                              out TerrainTracker tracking, out PointF shift)
        {
            match = null; tracking = null; shift = PointF.Empty;
            if (!frame.Tide.Any) { Reset(); return false; }
            if (search == null) {
                if (now < retry) return false;
                var motion = new TerrainTracker(frame);
                if (!motion.HasTexture) { retry = now.AddSeconds(1); return false; }
                duringSearch = motion; continuous = true;
                cancellation = new CancellationTokenSource();
                var token = cancellation.Token;
                search = Task.Run(() => locator.Value.Find(frame, size, token), token);
                return false;
            }
            // The player can move while the atlas is being searched. Only attach a
            // result if the current view can still be related to that exact sample.
            if (continuous) continuous = duringSearch.TryTrack(frame, out shift);
            if (!search.IsCompleted) return false;
            var completed = search; search = null;
            cancellation.Dispose(); cancellation = null;
            var candidate = completed.GetAwaiter().GetResult();
            if (!continuous || candidate == null) {
                retry = now.AddSeconds(continuous ? 2.5 : .25);
                duringSearch = null; return false;
            }
            match = candidate; tracking = duringSearch; duringSearch = null; return true;
        }
    }
}
