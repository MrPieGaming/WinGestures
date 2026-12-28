using System;
using System.Runtime.InteropServices;
using WinGestures.Core;

namespace WinGestures.Native
{
    /// <summary>
    /// Injects input with SendInput. Everything carries <see cref="Tag"/> in dwExtraInfo so our own
    /// hook ignores it. Every key combination is sent as one atomic batch of presses and releases,
    /// so no modifier can stay down.
    /// </summary>
    internal static class InputSender
    {
        /// <summary>Tag on all injected input ("WG" in the high word).</summary>
        public const long Tag = 0x57470000;
        public const long TagMask = 0x7FFF0000;
        /// <summary>Tag on heartbeat moves.</summary>
        public const long HeartbeatTag = Tag | 1;
        /// <summary>Tag on the zero-movement event that gives WinGestures foreground permission.</summary>
        public const long ForegroundPermissionTag = Tag | 2;

        private static readonly int InputSize = Marshal.SizeOf(typeof(NativeMethods.INPUT));

        public static bool IsOwnTag(IntPtr extraInfo)
        {
            return (extraInfo.ToInt64() & TagMask) == Tag;
        }

        public static bool IsHeartbeat(IntPtr extraInfo)
        {
            return extraInfo.ToInt64() == HeartbeatTag;
        }

        public static bool Click(GestureButton button)
        {
            uint data = button == GestureButton.Forward ? NativeMethods.XBUTTON2 : NativeMethods.XBUTTON1;
            var inputs = new[]
            {
                Mouse(NativeMethods.MOUSEEVENTF_XDOWN, data, 0, Tag),
                Mouse(NativeMethods.MOUSEEVENTF_XUP, data, 0, Tag),
            };
            return Send(inputs);
        }

        public static long WheelTag(ushort holdId) { return Tag | holdId; }

        public static ushort WheelHoldId(IntPtr extraInfo) { return (ushort)(extraInfo.ToInt64() & 0xFFFF); }

        /// <summary>Sends wheel events (each below one notch) in one atomic batch.</summary>
        public static bool Wheel(System.Collections.Generic.IList<int> deltas, ushort holdId)
        {
            if (deltas.Count == 0) return true;
            long tag = WheelTag(holdId);
            var inputs = new NativeMethods.INPUT[deltas.Count];
            for (int i = 0; i < deltas.Count; i++)
                inputs[i] = Mouse(NativeMethods.MOUSEEVENTF_WHEEL, unchecked((uint)deltas[i]), 0, tag);
            return Send(inputs);
        }

        /// <summary>A 1 px move that our hook swallows; proves the hook still sees input.</summary>
        public static bool Heartbeat()
        {
            return Send(new[] { Mouse(NativeMethods.MOUSEEVENTF_MOVE, 0, 1, HeartbeatTag) });
        }

        /// <summary>
        /// A mouse event with no movement, no buttons and no wheel, so WinGestures becomes the
        /// process that sent the last input, which Windows lets change the foreground window. The
        /// pointer does not move; our own hook passes it through untouched (it carries the tag).
        /// No keys: in Parsec or Remote Desktop they would go to the other PC.
        /// </summary>
        public static bool ZeroMove()
        {
            return Send(new[] { Mouse(NativeMethods.MOUSEEVENTF_MOVE, 0, 0, ForegroundPermissionTag) });
        }

        public static bool TaskView()
        {
            return Chord(NativeMethods.VK_LWIN, NativeMethods.VK_TAB);
        }

        public static bool SwitchDesktop(bool right)
        {
            return Chord(NativeMethods.VK_LWIN, NativeMethods.VK_LCONTROL, right ? NativeMethods.VK_RIGHT : NativeMethods.VK_LEFT);
        }

        /// <summary>Presses the keys in order and releases them in reverse, in one SendInput call.</summary>
        private static bool Chord(params ushort[] keys)
        {
            var inputs = new NativeMethods.INPUT[keys.Length * 2];
            for (int i = 0; i < keys.Length; i++)
            {
                inputs[i] = Key(keys[i], false);
                inputs[inputs.Length - 1 - i] = Key(keys[i], true);
            }
            if (Send(inputs)) return true;

            // Partly blocked (for example by an elevated window): make sure nothing stays down.
            var ups = new NativeMethods.INPUT[keys.Length];
            for (int i = 0; i < keys.Length; i++) ups[i] = Key(keys[keys.Length - 1 - i], true);
            Send(ups);
            return false;
        }

        private static bool Send(NativeMethods.INPUT[] inputs)
        {
            uint sent = NativeMethods.SendInput((uint)inputs.Length, inputs, InputSize);
            return sent == inputs.Length;
        }

        private static NativeMethods.INPUT Mouse(uint flags, uint data, int dx, long tag)
        {
            var input = new NativeMethods.INPUT { type = NativeMethods.INPUT_MOUSE };
            input.u.mi.dwFlags = flags;
            input.u.mi.mouseData = data;
            input.u.mi.dx = dx;
            input.u.mi.dwExtraInfo = new IntPtr(tag);
            return input;
        }

        private static NativeMethods.INPUT Key(ushort vk, bool up)
        {
            var input = new NativeMethods.INPUT { type = NativeMethods.INPUT_KEYBOARD };
            input.u.ki.wVk = vk;
            input.u.ki.wScan = (ushort)NativeMethods.MapVirtualKey(vk, 0);
            uint flags = up ? NativeMethods.KEYEVENTF_KEYUP : 0;
            if (vk == NativeMethods.VK_LWIN || vk == NativeMethods.VK_LEFT || vk == NativeMethods.VK_RIGHT)
                flags |= NativeMethods.KEYEVENTF_EXTENDEDKEY;
            input.u.ki.dwFlags = flags;
            input.u.ki.dwExtraInfo = new IntPtr(Tag);
            return input;
        }
    }
}
