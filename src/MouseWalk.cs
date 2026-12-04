using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace HellwormMap
{
    // The destination is measured on the ground plane, east/right and south/down.
    // A click replaces the outstanding movement. Holding refreshes that destination.
    internal sealed class MouseWalk
    {
        private PointF remaining;
        public void Stop() { remaining = PointF.Empty; }
        public void Aim(Point pointer, Rectangle viewport, double groundWidth, double verticalProjection)
        {
            if (!viewport.Contains(pointer) || viewport.Width < 1) { Stop(); return; }
            double x = pointer.X - (viewport.Left + viewport.Width * .5);
            double y = pointer.Y - (viewport.Top + viewport.Height * .5);
            double units = groundWidth / viewport.Width;
            remaining = new PointF((float)(x * units), (float)(y * units / verticalProjection));
        }
        public void Advance(PlayerTrack track, double seconds, double speed)
        {
            if (!track.Current || speed <= 0) { Stop(); return; }
            if (seconds <= 0) return;
            if (seconds > .5) { Stop(); track.Invalidate(); return; }
            double left = Math.Sqrt(remaining.X * remaining.X + remaining.Y * remaining.Y);
            if (left < .001) { Stop(); return; }
            var direction = new PointF((float)(remaining.X / left), (float)(remaining.Y / left));
            double step = Math.Min(left, speed * seconds);
            track.Move(direction, step / speed, speed);
            double fraction = 1 - step / left;
            remaining = new PointF((float)(remaining.X * fraction), (float)(remaining.Y * fraction));
        }
    }

    // Raw button-down messages preserve taps shorter than one drawing interval.
    // We register only while tracking in the foreground game. No input is sent.
    internal static class GameMouse
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Device { public ushort Page, Usage; public uint Flags; public IntPtr Window; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Header { public uint Type, Size; public IntPtr Device, Parameter; }
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct RawMouse { [FieldOffset(4)] public ushort Buttons; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Packet { public Header Header; public RawMouse Mouse; }
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterRawInputDevices(ref Device device, uint count, uint size);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(IntPtr input, uint command, out Packet packet, ref uint size, uint headerSize);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        private static readonly uint headerSize = (uint)Marshal.SizeOf(typeof(Header));
        private static readonly uint packetSize = (uint)Marshal.SizeOf(typeof(Packet));
        public static bool Listen(IntPtr target)
        {
            var device = new Device { Page = 1, Usage = 2, Flags = target == IntPtr.Zero ? 1u : 0x100u, Window = target };
            return RegisterRawInputDevices(ref device, 1, (uint)Marshal.SizeOf(typeof(Device)));
        }
        public static bool IsPress(IntPtr input)
        {
            uint size = packetSize; Packet packet;
            return GetRawInputData(input, 0x10000003, out packet, ref size, headerSize) == packetSize &&
                   packet.Header.Type == 0 && (packet.Mouse.Buttons & 1) != 0;
        }
        public static bool LeftHeld { get { return (GetAsyncKeyState(1) & 0x8000) != 0; } }
        public static bool StandingStill { get { return (GetAsyncKeyState(0x10) & 0x8000) != 0; } }
    }
}
