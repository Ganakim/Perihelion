using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Perihelion
{
    /// <summary>Keyboard and extra mouse buttons, read from Windows.</summary>
    internal static class Keys
    {
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        public const int Escape = 0x1B;

        private static readonly Dictionary<int, string> Names = Build();

        private static Dictionary<int, string> Build()
        {
            var d = new Dictionary<int, string> { [0x04] = "Middle mouse", [0x05] = "Mouse 4", [0x06] = "Mouse 5" };
            for (int i = 1; i <= 24; i++) d[0x6F + i] = "F" + i;
            for (char c = 'A'; c <= 'Z'; c++) d[c] = c.ToString();
            for (char c = '0'; c <= '9'; c++) d[c] = c.ToString();
            for (int i = 0; i <= 9; i++) d[0x60 + i] = "Num " + i;
            foreach (var (k, n) in new[] { (0x6A, "Num *"), (0x6B, "Num +"), (0x6D, "Num -"), (0x6E, "Num ."), (0x6F, "Num /"), (0x14, "Caps Lock"), (0x21, "Page Up"), (0x22, "Page Down"),
                (0x23, "End"), (0x24, "Home"), (0x2D, "Insert"), (0x2E, "Delete"), (0xBA, ";"), (0xBB, "="), (0xBC, ","), (0xBD, "-"), (0xBE, "."), (0xBF, "/"), (0xC0, "`"), (0xDB, "["), (0xDC, "\\"), (0xDD, "]"), (0xDE, "'") })
                d[k] = n;
            return d;
        }

        public const int Backspace = 0x08;

        // A binding is a Windows key code plus these.
        public const int Ctrl = 0x100, Shift = 0x200, Alt = 0x400, Modifiers = Ctrl | Shift | Alt;

        public static string Name(int binding)
        {
            if (binding == 0) return "None";
            int key = binding & 0xFF;
            return ModifierNames(binding) + (Names.TryGetValue(key, out var n) ? n : "Key " + key);
        }

        public static string ModifierNames(int binding) =>
            ((binding & Ctrl) != 0 ? "Ctrl + " : "") + ((binding & Shift) != 0 ? "Shift + " : "") + ((binding & Alt) != 0 ? "Alt + " : "");

        public static bool Known(int binding) => (binding & ~(0xFF | Modifiers)) == 0 && Names.ContainsKey(binding & 0xFF);
        public static bool Down(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
        public static int HeldModifiers() => (Down(0x11) ? Ctrl : 0) | (Down(0x10) ? Shift : 0) | (Down(0x12) ? Alt : 0);

        /// <summary>Is this binding held, with these modifiers held?</summary>
        public static bool Matches(int binding, int held)
        {
            int want = binding & Modifiers;
            // F must not fire on Ctrl+F. A plain key does ignore Shift, because that is held to sprint.
            return want == 0 ? (held & (Ctrl | Alt)) == 0 : held == want;
        }

        public static bool Pressed(int binding) => binding != 0 && Down(binding & 0xFF) && Matches(binding, HeldModifiers());
        public static int? FirstDown() { foreach (var k in Names.Keys) if (Down(k)) return k; return null; }

        public static bool GameInFront()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            return pid == (uint)Environment.ProcessId;
        }
    }
}
