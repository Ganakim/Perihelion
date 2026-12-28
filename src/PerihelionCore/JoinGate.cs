using System;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HarmonyLib;
using Keen.Game2.Client.UI.Menu.MainMenu;
using Keen.Game2.Simulation.RuntimeSystems;
using Keen.VRage.Core.Services.GameSessions;

namespace Perihelion
{
    /// <summary>
    /// Asks before joining a host whose mods differ. The game has one step that every join goes
    /// through, before anything is connected; the question is put there. Whenever something is
    /// unclear or fails, the join simply goes on as normal.
    /// </summary>
    internal static class JoinGate
    {
        private static MethodInfo _join;
        private static bool _letThrough, _asking;
        private static readonly WeakReference<MainMenuScreen> Menu = new(null);

        public static void Start()
        {
            _join = AccessTools.Method(AccessTools.TypeByName("Keen.Game2.GameAppComponent"), "TransitionToNetworkGame");
            if (_join == null) { Mods.Log("No question before joining: the game's join step was not found."); return; }
            if (Handover.Now?.Menu is MainMenuScreen now) Menu.SetTarget(now);
            _menus = Control.LoadedEvent.AddClassHandler<MainMenuScreen>((m, _) => Menu.SetTarget(m));
            new Harmony("perihelion.join").Patch(_join, prefix: new HarmonyMethod(typeof(JoinGate), nameof(Before)));
        }

        private static IDisposable _menus;
        public static void Stop()
        {
            _menus?.Dispose();
            if (Menu.TryGetTarget(out var m)) Handover.Add("Menu", m);
            if (_join != null) new Harmony("perihelion.join").UnpatchAll("perihelion.join");
        }

        private static bool Before(object __instance, GameSessionID __0)
        {
            if (_letThrough) return true;
            if (_asking) return false;      // the question is already open
            try
            {
                if (!Dispatcher.UIThread.CheckAccess()) return true;
                var offer = HostCheck.OfferFor(__0);
                if (offer == null) return true;
                var layer = Layer();
                if (layer == null) return true;
                Mods.Log($"Before joining: {string.Join("; ", offer.Plan.Select(p => p.Text))}");
                Ask(layer, offer, () => Go(__instance, __0), () => BackToMenu(__instance));
                return false;
            }
            catch (Exception e)
            {
                _asking = false;
                Mods.Log("Question before joining: " + e);
                return true;
            }
        }

        private static void Go(object app, GameSessionID session)
        {
            _letThrough = true;
            try { _join.Invoke(app, new object[] { session }); }
            finally { _letThrough = false; }
        }

        /// <summary>After Cancel: if the game had already put its menu away for the join, bring it back.</summary>
        private static void BackToMenu(object app) => DispatcherTimer.RunOnce(() => ModsScreen.Try("back to menu", () =>
        {
            if (Menu.TryGetTarget(out var m) && m.IsLoaded && m.IsEffectivelyVisible) return;
            (app as IGameStateChanger)?.TransitionToMainMenu();
        }), TimeSpan.FromMilliseconds(500));

        private static OverlayLayer Layer()
        {
            var top = Menu.TryGetTarget(out var m) && m.IsLoaded ? TopLevel.GetTopLevel(m) : null;
            top ??= (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            return top == null ? null : OverlayLayer.GetOverlayLayer(top);
        }

        private static void Ask(OverlayLayer layer, HostCheck.Offer offer, Action join, Action cancelled)
        {
            var box = new StackPanel { Spacing = 14, Width = 640 };
            var card = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#F2021824")), BorderBrush = new SolidColorBrush(Color.Parse("#F28C1E")), BorderThickness = new Thickness(1.5),
                Padding = new Thickness(30, 24), Child = box, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            var shade = new Border { Background = new SolidColorBrush(Color.Parse("#B0000000")), Child = card, Width = layer.Bounds.Width, Height = layer.Bounds.Height };
            EventHandler<SizeChangedEventArgs> resize = (_, e) => { shade.Width = e.NewSize.Width; shade.Height = e.NewSize.Height; };
            layer.SizeChanged += resize;
            _asking = true;

            void Close(Action then)
            {
                if (!_asking) return;
                _asking = false;
                layer.SizeChanged -= resize;
                layer.Children.Remove(shade);
                then();
            }

            void Show(string message, bool canSync)
            {
                box.Children.Clear();
                box.Children.Add(ModsScreen.Text(offer.Sure ? $"Your mods differ from {offer.Name}'s" : $"If you're joining {offer.Name}: your mods differ", 22, "#F28C1E"));
                box.Children.Add(ModsScreen.Text(string.Join("\n", offer.Plan.Select(p => p.Text)), 17, "#FFFFFF"));
                if (message != null) box.Children.Add(ModsScreen.Text(message, 16, "#F28C1E"));
                if (canSync) box.Children.Add(ModsScreen.Text(HostCheck.Warning, 16, "#F28C1E"));
                else if (!offer.Shares) box.Children.Add(ModsScreen.Text($"To copy them from here, {offer.Name} has to switch sharing back on in Settings, Mods Settings.", 15, "#A8C4D0"));
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
                if (canSync) buttons.Children.Add(ModsScreen.Button("Sync and join", true, () =>
                {
                    var progress = ModsScreen.Text("Asking the host…", 17, "#FFFFFF");
                    box.Children.Clear();
                    box.Children.Add(ModsScreen.Text($"Copying mods from {offer.Name}", 22, "#F28C1E"));
                    box.Children.Add(progress);
                    HostCheck.Sync(offer, text => progress.Text = text, (ok, text) => { if (ok) Close(join); else Show(text, true); });
                }));
                buttons.Children.Add(ModsScreen.Button("Join anyway", false, () => Close(join)));
                buttons.Children.Add(ModsScreen.Button("Cancel", false, () => Close(cancelled)));
                box.Children.Add(buttons);
            }

            Show(null, offer.Shares);
            layer.Children.Add(shade);
        }
    }
}
