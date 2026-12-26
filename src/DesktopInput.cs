using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LanGlass
{
    // An instance only lives inside an approved control session. The wire protocol
    // accepts a small set of named actions, never arbitrary virtual keys or commands.
    internal sealed class DesktopInput : IDisposable
    {
        private static readonly int OwnerPid = Process.GetCurrentProcess().Id;
        private static readonly Dictionary<string, ushort> Keys = new Dictionary<string, ushort> {
            {"backspace",8}, {"tab",9}, {"enter",13}, {"escape",27}, {"space",32},
            {"left",37}, {"up",38}, {"right",39}, {"down",40}, {"delete",46},
            {"home",36}, {"end",35}, {"pageup",33}, {"pagedown",34}
        };
        private static readonly Dictionary<string, ushort[]> Shortcuts = new Dictionary<string, ushort[]> {
            {"copy",new ushort[]{17,67}}, {"paste",new ushort[]{17,86}}, {"cut",new ushort[]{17,88}},
            {"select",new ushort[]{17,65}}, {"undo",new ushort[]{17,90}}, {"redo",new ushort[]{17,89}},
            {"find",new ushort[]{17,70}}, {"save",new ushort[]{17,83}}, {"switch",new ushort[]{18,9}},
            {"back",new ushort[]{18,37}}, {"forward",new ushort[]{18,39}}, {"previous",new ushort[]{16,9}}
        };
        private const uint Move = 1, Down = 2, Up = 4, RightDown = 8, RightUp = 16;
        private const uint Wheel = 0x800, VirtualDesktop = 0x4000, Absolute = 0x8000;
        private bool dragging;
        private readonly Stopwatch lastDrag = new Stopwatch();

        // Coordinates refer to the entire virtual screen, including any monitors
        // left of the primary one. Determine the target from the pixel center.
        internal static Point Pixel(Rectangle bounds, int x, int y)
        {
            return new Point(bounds.Left + (int)Math.Round(x * (bounds.Width - 1) / 65535.0),
                             bounds.Top + (int)Math.Round(y * (bounds.Height - 1) / 65535.0));
        }

        private static bool IsLocalUi(IntPtr handle)
        {
            uint pid;
            return handle == IntPtr.Zero || GetWindowThreadProcessId(handle, out pid) == 0 || pid == OwnerPid;
        }

        private static NativeInput Mouse(uint flags, int x = 0, int y = 0, int delta = 0)
        {
            return new NativeInput { Kind = 0, Mouse = new MouseData { X=x, Y=y, Flags=flags, Data=delta } };
        }

        private static NativeInput Key(ushort value, bool unicode, bool release)
        {
            uint flags = unicode ? 4u : (value >= 33 && value <= 46 ? 1u : 0u);
            return new NativeInput { Kind = 1, Key = new KeyboardData {
                KeyCode = unicode ? (ushort)0 : value, ScanCode = unicode ? value : (ushort)0,
                Flags = flags | (release ? 2u : 0u)
            } };
        }

        private static bool Send(params NativeInput[] inputs)
        {
            return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(NativeInput))) == inputs.Length;
        }

        private bool Type(string command)
        {
            if (dragging || IsLocalUi(GetForegroundWindow())) return false;
            if (command.StartsWith("key ", StringComparison.Ordinal))
            {
                string name = command.Substring(4);
                ushort[] shortcut;
                if (Shortcuts.TryGetValue(name, out shortcut))
                {
                    // Send the whole shortcut in one batch, including modifier release.
                    return Send(Key(shortcut[0],false,false), Key(shortcut[1],false,false),
                        Key(shortcut[1],false,true), Key(shortcut[0],false,true));
                }
                ushort value;
                return Keys.TryGetValue(name, out value) && Send(Key(value, false, false), Key(value, false, true));
            }
            string text = command.Substring(5);
            if (text.Length == 0 || text.Length > 512) return false;
            var inputs = new List<NativeInput>(text.Length * 2);
            foreach (char c in text)
            {
                // An explicit Enter action is required. Never read or replace the clipboard.
                if (char.IsControl(c)) return false;
                inputs.Add(Key(c, true, false));
                inputs.Add(Key(c, true, true));
            }
            return Send(inputs.ToArray());
        }

        public bool Apply(string command)
        {
            if (command == "release") { Release(); return true; }
            if (command.StartsWith("text ", StringComparison.Ordinal) || command.StartsWith("key ", StringComparison.Ordinal))
                return Type(command);

            string[] parts = command.Split(' ');
            ushort x,y;
            if (parts.Length != (parts[0] == "wheel" ? 4 : 3) ||
                !ushort.TryParse(parts[1], out x) || !ushort.TryParse(parts[2], out y)) return false;
            Rectangle bounds = SystemInformation.VirtualScreen;
            Point point = Pixel(bounds, x, y);
            // Do not let remote input operate our consent UI, including save dialogs.
            if (IsLocalUi(WindowFromPoint(point))) { Release(); return false; }
            int ax = Math.Min(65535, (int)((point.X - bounds.Left + .5) * 65536.0 / bounds.Width));
            int ay = Math.Min(65535, (int)((point.Y - bounds.Top + .5) * 65536.0 / bounds.Height));
            NativeInput move = Mouse(Move | Absolute | VirtualDesktop, ax, ay);
            if (parts[0] == "drag" || parts[0] == "drop")
            {
                if (!dragging) return true;
                lastDrag.Restart();
                bool moved = Send(move);
                if (!moved || parts[0] == "drop") Release();
                return moved;
            }
            Release();
            switch (parts[0])
            {
                case "tap": return Send(move, Mouse(Down), Mouse(Up));
                case "right": return Send(move, Mouse(RightDown), Mouse(RightUp));
                case "start":
                    dragging = Send(move, Mouse(Down));
                    lastDrag.Restart();
                    return dragging;
                case "wheel":
                    int delta;
                    return int.TryParse(parts[3], out delta) && delta >= -1200 && delta <= 1200 &&
                           Send(move, Mouse(Wheel, 0, 0, delta));
                default: return false;
            }
        }

        public void ExpireDrag()
        {
            if (dragging && lastDrag.ElapsedMilliseconds > 2000) Release();
        }

        private void Release()
        {
            if (dragging) Send(Mouse(Up));
            dragging = false;
        }

        public void Dispose() { Release(); }

        // Win64 INPUT has an 8-byte aligned union.
        [StructLayout(LayoutKind.Explicit, Size = 40)]
        private struct NativeInput
        {
            [FieldOffset(0)] public uint Kind;
            [FieldOffset(8)] public MouseData Mouse;
            [FieldOffset(8)] public KeyboardData Key;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct MouseData { public int X, Y, Data; public uint Flags, Time; public UIntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)]
        private struct KeyboardData { public ushort KeyCode, ScanCode; public uint Flags, Time; public UIntPtr Extra; }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint count, NativeInput[] input, int size);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    }
}
