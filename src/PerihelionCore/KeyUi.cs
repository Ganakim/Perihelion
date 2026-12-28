using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Perihelion
{
    /// <summary>
    /// One row per mod key, shown both on the mod's page and in the game's Controls tab. The mod itself
    /// keeps the key; every row only displays it, so there is one setting in two places.
    /// </summary>
    internal static class KeyUi
    {
        private const string BarName = "Perihelion_Keys", ControlsType = "Keen.Game2.Client.UI.Menu.Options.Controls.ControlsView";
        private static readonly List<WeakReference<Button>> Shown = new();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Button, Keybind> KeyOf = new();
        private static Mods _mods;
        private static DispatcherTimer _timer;
        private static Button _asking;
        public static bool Asking => _asking != null;
        private static int _held, _heldModifiers;
        private static bool _waitForRelease;

        public static void Start(Mods mods)
        {
            _mods = mods;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            _timer.Tick += (_, _) => ModsScreen.Try("key", Poll);
            _views = Control.LoadedEvent.AddClassHandler<UserControl>((view, _) =>
            {
                if (view.GetType().FullName == ControlsType) Dispatcher.UIThread.Post(() => ModsScreen.Try("controls", () => AddToControls(view)));
            });
        }

        private static IDisposable _views;
        public static void Stop()
        {
            _views?.Dispose();
            _timer?.Stop();
            if (Asking) Done(null);
        }

        /// <summary>A strip above the game's own list of keys.</summary>
        private static void AddToControls(UserControl view)
        {
            Control inside;
            if (view.Content is DockPanel { Name: BarName } old)
            {
                inside = old.Children[^1];          // shown again: the mods may have changed
                old.Children.Clear();
            }
            else inside = view.Content as Control;
            if (inside == null) { Mods.Log("The Controls tab has unexpected content; mod keys are only under Mods Settings."); return; }

            _mods.ReadPulsar();
            var rows = new StackPanel { Spacing = 6, Margin = new Thickness(20, 10) };
            foreach (var mod in _mods.All.Where(m => m.Running && m.Keys.Count > 0).OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase))
                foreach (var k in mod.Keys) rows.Children.Add(Row(k, $"{mod.Title}: {k.Name}", false));
            view.Content = null;
            if (rows.Children.Count == 0) { view.Content = inside; return; }
            rows.Children.Insert(0, ModsScreen.Text("Mods", 20, "#F28C1E"));
            var top = new ScrollViewer { Content = rows, MaxHeight = 260 };
            DockPanel.SetDock(top, Dock.Top);
            view.Content = new DockPanel { Name = BarName, LastChildFill = true, Children = { top, inside } };
        }

        public static Control Row(Keybind key, string title, bool help)
        {
            Button b = null;
            b = ModsScreen.Button(Keys.Name(key.Get()), false, () => Ask(b));
            b.MinWidth = 170;
            b.VerticalAlignment = VerticalAlignment.Center;
            KeyOf.Add(b, key);
            Shown.RemoveAll(w => !w.TryGetTarget(out _));
            Shown.Add(new WeakReference<Button>(b));
            var words = new StackPanel { Spacing = 2, Width = 620, VerticalAlignment = VerticalAlignment.Center, Children = { ModsScreen.Text(title, help ? 20 : 17, "#FFFFFF") } };
            if (help) words.Children.Add(ModsScreen.Text(key.Help + " Click, then press a key or a side mouse button, with Ctrl, Shift or Alt if you like. Esc cancels, Backspace clears.", 15, "#A8C4D0"));
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, Children = { words, b } };
        }

        private static void Ask(Button b)
        {
            _asking = b;
            AppDomain.CurrentDomain.SetData("SE2Mods.Asking", true);    // mods ignore their keys meanwhile
            _held = 0;
            _waitForRelease = true;
            Refresh();
            _timer.Start();
        }

        private static void Poll()
        {
            if (_asking == null || !Keys.GameInFront()) return;
            if (Keys.Down(Keys.Escape)) { Done(null); return; }
            if (Keys.Down(Keys.Backspace)) { Done(0); return; }
            int? down = Keys.FirstDown();
            if (_waitForRelease) { if (down == null) _waitForRelease = false; return; }
            // Take the key when it is let go, so the mod does not see it as a press right away.
            if (_held == 0) { if (down is int k) { _held = k; _heldModifiers = Keys.HeldModifiers(); } else ShowAsking(); return; }
            if (!Keys.Down(_held)) Done(_held | _heldModifiers);
        }

        private static void Done(int? key)
        {
            var b = _asking;
            _asking = null;
            AppDomain.CurrentDomain.SetData("SE2Mods.Asking", null);
            _timer.Stop();
            if (key is int k && KeyOf.TryGetValue(b, out var bind)) { bind.Set(k); Mods.Log($"{bind.Name}: {Keys.Name(k)}"); }
            Refresh();
        }

        private static void Refresh()
        {
            foreach (var w in Shown)
                if (w.TryGetTarget(out var b) && KeyOf.TryGetValue(b, out var key))
                    b.Content = ReferenceEquals(b, _asking) ? "Press a key…" : Keys.Name(key.Get());
        }

        private static void ShowAsking()
        {
            int held = Keys.HeldModifiers();
            var text = held == 0 ? "Press a key…" : Keys.ModifierNames(held) + "…";
            if (_asking.Content as string != text) _asking.Content = text;
        }
    }
}
