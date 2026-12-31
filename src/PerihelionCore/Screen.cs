using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keen.Game2.Client.UI.Menu.Options;
using Keen.VRage.Core;

namespace Perihelion
{
    /// <summary>The "Mods Settings" tab in the game's options: every mod's settings, and the Reload button.</summary>
    internal static class ModsScreen
    {
        private const string TabName = "Perihelion_Tab";
        private static Mods _mods;
        private static Timer _boot;
        private static int _seen, _started;
        private static string _open;    // name of the mod whose page is showing

        public static void Start(Mods mods)
        {
            _mods = mods;
            if (Handover.Now != null) { Begin(); return; }       // the game has long been up
            _boot = new Timer(_ => Boot(), null, 2000, 1000);
        }

        // The game is still starting when plugins load. Touching its UI too early can hang startup.
        private static void Boot()
        {
            try
            {
                if (_started != 0 || !VRageCore.HasValue || Application.Current == null) return;
                if (++_seen < 5 || Interlocked.Exchange(ref _started, 1) != 0) return;
                _boot.Change(Timeout.Infinite, Timeout.Infinite);
                Dispatcher.UIThread.Post(Begin);
            }
            catch (Exception e) { Mods.Log("Mods page start check: " + e.Message); }
        }

        private static void Begin() => Try("start", () =>
                {
                    _screens = Control.LoadedEvent.AddClassHandler<OptionsScreen>((screen, _) => Dispatcher.UIThread.Post(() => Try("tab", () => Add(screen))));
                    KeyUi.Start(_mods);
                    try { HostCheck.Start(_mods); }
                    catch (Exception e) { Mods.Log("No comparison with the host's mods: " + e.Message); }
                    try { JoinGate.Start(); }
                    catch (Exception e) { Mods.Log("No question before joining: " + e.Message); }
                    _settle = DispatcherTimer.RunOnce(() => Try("settled", () => Recovery.Settled(_mods)), TimeSpan.FromSeconds(30));
                    if (CheckUpdates) _ = LookForUpdates();
                    if (Handover.Now?.Screen is OptionsScreen open) Dispatcher.UIThread.Post(() => Try("tab", () => Add(open, $"Perihelion {typeof(Mods).Assembly.GetName().Version?.ToString(3)} is running.")));
                });

        private static IDisposable _screens, _settle;
        private static bool _stopped;
        private static readonly WeakReference<OptionsScreen> Open = new(null);
        private static readonly System.Collections.Generic.List<(TabItem Tab, Control Content)> Moved = new();

        /// <summary>Takes everything of ours out of the game's screens. Tabs of other plugins go back where they were.</summary>
        public static void Stop()
        {
            _stopped = true;
            _boot?.Dispose();
            _screens?.Dispose();
            _settle?.Dispose();
            Try("stop keys", KeyUi.Stop);
            Try("stop comparing", HostCheck.Stop);
            Try("stop asking", JoinGate.Stop);
            Try("stop", () =>
            {
                if (!Open.TryGetTarget(out var screen) || !screen.IsLoaded || !Tab.TryGetTarget(out var ours) || ours.Parent is not TabControl tabs) return;
                Handover.Add("Screen", screen);
                tabs.Items.Remove(ours);
                foreach (var (tab, content) in Moved)
                {
                    Release(content);
                    tab.Content = content;
                    tabs.Items.Add(tab);
                }
                Moved.Clear();
            });
        }

        private static bool CheckUpdates
        {
            get => Mods.Settings["CheckUpdates"] != "off";
            set => Mods.Settings["CheckUpdates"] = value ? "on" : "off";
        }

        private static async System.Threading.Tasks.Task LookForUpdates()
        {
            try
            {
                int found = await System.Threading.Tasks.Task.Run(() => Updates.Check(_mods));
                if (found > 0 || Updates.Own != null) Dispatcher.UIThread.Post(() => Refresh(null));
            }
            catch (Exception e) { Mods.Log("Update check: " + e.Message); }
        }

        /// <summary>The player pressed Update: download the new core and let it take over. No restart.</summary>
        private static async System.Threading.Tasks.Task UpdateOwn()
        {
            Refresh("Downloading Perihelion " + Updates.Own + "…");
            string result;
            try
            {
                await System.Threading.Tasks.Task.Run(() => Updates.Download(_mods.Folder));
                if (_stopped) return;
                Updates.Own = null;
                Mods.Log("Downloaded a new Perihelion from GitHub.");
                result = _mods.Reload();
            }
            catch (Exception e) { result = "Perihelion could not be updated: " + e.Message; }
            Mods.Log(result);
            if (!_stopped) Refresh(result);
        }

        internal static void Try(string what, Action action)
        {
            try { action(); }
            catch (Exception e) { Mods.Log($"Mods page, {what}: {e}"); }
        }

        private static void Add(OptionsScreen screen, string message = null)
        {
            if (_stopped) return;
            Open.SetTarget(screen);
            Moved.Clear();
            var tabs = screen.GetVisualDescendants().OfType<TabControl>().FirstOrDefault();
            if (tabs == null || tabs.ItemsSource != null) { Mods.Log("The options screen has no tab strip to add to."); return; }
            if (tabs.Items.OfType<TabItem>().Any(t => t.Name == TabName)) return;
            var tab = new TabItem { Name = TabName, Header = "Mods Settings" };
            Fill(tab, message ?? "");
            tabs.Items.Add(tab);
            if (message != null) tabs.SelectedItem = tab;
            // Other plugins may add their tabs before or after us.
            Adopt(tabs, tab);
            tabs.Items.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(() => Try("other tab", () => Adopt(tabs, tab)));
        }

        /// <summary>Moves tabs that plugins added by themselves into our page, each under its own mod.</summary>
        private static void Adopt(TabControl tabs, TabItem ours)
        {
            if (_stopped) return;
            int own = Enum.GetValues<OptionsScreenMode>().Length;      // the game's tabs come first
            var foreign = tabs.Items.OfType<TabItem>().Skip(own).Where(t => t.Name != TabName && t.Name?.StartsWith("PART_") != true && t.Content is Control).ToList();
            if (foreign.Count == 0) return;
            foreach (var t in foreign)
            {
                var title = (t.Header as string ?? (t.Header as TextBlock)?.Text ?? "").Trim();
                var content = (Control)t.Content;
                // Whose is it? "HOTAS" belongs to SE2-HOTAS.
                var mod = _mods.All.FirstOrDefault(m => m.Running && title != "" && (m.Name.Contains(title, StringComparison.OrdinalIgnoreCase) || title.Contains(m.Title, StringComparison.OrdinalIgnoreCase)));
                if (mod == null)
                {
                    if (title == "") continue;
                    _mods.All.Add(mod = new Mod { Name = title, Title = title, Version = "", Instance = t });
                }
                t.Content = null;
                tabs.Items.Remove(t);
                mod.OwnTab = content;
                Moved.Add((t, content));
                if (title != "") mod.Title = title;
                Mods.Log($"moved the '{title}' tab into Mods Settings");
            }
            Fill(ours, "");
        }

        private static void Release(Control c)
        {
            switch (c.Parent)
            {
                case Panel p: p.Children.Remove(c); break;
                case ContentControl cc: cc.Content = null; break;
                case Decorator d: d.Child = null; break;
            }
        }

        private static readonly WeakReference<TabItem> Tab = new(null);
        private static readonly WeakReference<TextBlock> SyncText = new(null);
        private static bool _confirming;

        /// <summary>Something about the host changed. A message of null keeps the page's own line empty.</summary>
        public static void Refresh(string message)
        {
            if (!_stopped && Tab.TryGetTarget(out var tab) && !KeyUi.Asking) Try("refresh", () => Fill(tab, message ?? ""));
        }

        public static void ShowProgress(string text)
        {
            if (SyncText.TryGetTarget(out var t)) t.Text = text;
        }

        /// <summary>Copying mods between host and player: the offer, the question, and the host's switch.</summary>
        private static Control SyncBox(Action again)
        {
            var box = new StackPanel { Spacing = 10, MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
            if (HostCheck.Copying)
            {
                var t = Text(HostCheck.Progress, 17, "#FFFFFF");
                SyncText.SetTarget(t);
                box.Children.Add(t);
            }
            else if (HostCheck.HostName != "" && HostCheck.Plan.Count > 0)
            {
                box.Children.Add(Text($"Your mods differ from {HostCheck.HostName}'s:", 17, "#F28C1E"));
                box.Children.Add(Text(string.Join("\n", HostCheck.Plan.Select(p => p.Text)), 16, "#FFFFFF"));
                if (!HostCheck.HostShares) box.Children.Add(Text($"To copy them from here, {HostCheck.HostName} has to switch sharing back on, on this same page.", 16, "#A8C4D0"));
                else if (!_confirming) box.Children.Add(Left(Button("Sync mods", false, () => { _confirming = true; again(); })));
                else
                {
                    box.Children.Add(Text($"Copy these from {HostCheck.HostName} and start them now?", 17, "#FFFFFF"));
                    box.Children.Add(Text(HostCheck.Warning, 16, "#F28C1E"));
                    box.Children.Add(new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Left,
                        Children =
                        {
                            Button("Copy and start", true, () => { _confirming = false; HostCheck.Sync(); }),
                            Button("Cancel", false, () => { _confirming = false; again(); }),
                        },
                    });
                }
            }
            else _confirming = false;

            Button share = null;
            void Show() => share.Content = HostCheck.Share ? "On" : "Off";
            share = Button("", false, () => { HostCheck.Share = !HostCheck.Share; Show(); });
            share.Width = 90;
            Show();
            var words = Text("Hosting with Perihelion lets your Steam friends copy the mods it runs. Switch this off if you don't want that.", 16, "#A8C4D0");
            words.MaxWidth = 760;
            words.VerticalAlignment = VerticalAlignment.Center;
            box.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { share, words } });
            return box;
        }

        private static Control Left(Control c) { c.HorizontalAlignment = HorizontalAlignment.Left; return c; }

        private static void Fill(TabItem tab, string message)
        {
            Tab.SetTarget(tab);
            _mods.ReadPulsar();
            var status = Text(message, 16, "#A8C4D0");
            status.VerticalAlignment = VerticalAlignment.Center;
            Button reload = null;
            reload = Button("Reload mods", false, () =>
            {
                reload.IsEnabled = false;
                status.Text = "Reloading…";
                // Let the text show first, and leave the button's own click handling before pages are replaced.
                DispatcherTimer.RunOnce(() => Try("reload", () =>
                {
                    Mods.Log("Reload pressed.");
                    string result;
                    try { result = _mods.Reload(); }
                    catch (Exception e) { result = "Reload failed: " + e.Message; Mods.Log(result + " " + e); }
                    Mods.Log(result);
                    if (!_stopped) Fill(tab, result);       // otherwise the new Perihelion has its own page
                }), TimeSpan.FromMilliseconds(100));
            });
            var find = Button(_finding ? "Back to my mods" : "Find mods", false, () => { _finding = !_finding; Fill(tab, ""); });
            var folder = Button("Open mods folder", false, () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_mods.Folder) { UseShellExecute = true })?.Dispose());
            var report = Button("Copy report", false, () => _ = CopyReport(tab, status));
            var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { reload, find, folder, report } };

            if (_finding)
            {
                tab.Content = new ScrollViewer { Content = new StackPanel { Spacing = 24, Margin = new Thickness(30, 24), Children = { top, status, Finder() } } };
                return;
            }

            var page = new ContentControl();
            var list = new StackPanel { Spacing = 8, Width = 270 };
            void Show(string name)
            {
                _open = name;
                list.Children.Clear();
                foreach (var m in _mods.All.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase))
                {
                    var mod = m;
                    var b = Button(mod.Title, mod.Name == name, () => Show(mod.Name));
                    b.HorizontalAlignment = HorizontalAlignment.Stretch;
                    if (!mod.Running) b.Opacity = 0.55;
                    list.Children.Add(b);
                }
                page.Content = _mods.All.FirstOrDefault(m => m.Name == name) is { } shown ? PageOf(shown, (n, on) =>
                {
                    string result;
                    try { result = _mods.SetOn(n, on); }
                    catch (Exception e) { result = "That didn't work: " + e.Message; Mods.Log($"Switching {n}: {e}"); }
                    Fill(tab, result);
                }) : Text("No mods found.", 16, "#A8C4D0");
            }
            Show(_mods.All.Any(m => m.Name == _open) ? _open : _mods.All.OrderByDescending(m => m.Page != null || m.OwnTab != null).ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase).FirstOrDefault()?.Name);

            var body = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 30, Children = { list, page } };
            var all = new StackPanel { Spacing = 24, Margin = new Thickness(30, 24), Children = { top } };
            all.Children.Add(status);
            if (Recovery.Notice != "" && _mods.Skipping)
                all.Children.Add(new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 18,
                    Children = { Button("Start them now", true, () => { var r = _mods.StartSkipped(); Mods.Log(r); Fill(tab, r); }), Middle(Text(Recovery.Notice, 17, "#F28C1E")) },
                });
            if (Updates.Own != null)
            {
                Button update = null;
                update = Button("Update", true, () => { update.IsEnabled = false; _ = UpdateOwn(); });
                all.Children.Add(new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 18,
                    Children = { update, NewVersion("Perihelion", Updates.Own, Updates.OwnPage) },
                });
            }
            try { AddSync(all, () => Fill(tab, "")); }
            catch (Exception e) { Mods.Log("No syncing: " + e.Message); }
            all.Children.Add(body);
            Button check = null;
            check = Button(CheckUpdates ? "On" : "Off", false, () => { CheckUpdates = !CheckUpdates; check.Content = CheckUpdates ? "On" : "Off"; if (CheckUpdates) _ = LookForUpdates(); });
            check.Width = 90;
            all.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Children = { check, Middle(Text("Ask GitHub for new versions of my mods when the game starts. Nothing is installed until you say so.", 16, "#A8C4D0")) } });
            all.Children.Add(Text($"Perihelion {typeof(Mods).Assembly.GetName().Version?.ToString(3)}. Mods folder: {_mods.Folder}", 14, "#7F98A3"));
            tab.Content = new ScrollViewer { Content = all };
        }

        private static void AddSync(StackPanel page, Action again) => page.Children.Add(SyncBox(again));     // apart, so a missing Steam library costs only this

        private static bool _finding;
        private static string _words = "";
        private static System.Collections.Generic.List<Catalog.Entry> _catalog;

        /// <summary>Search in the public list of mods. It only leads to each mod's own page.</summary>
        private static Control Finder()
        {
            var results = new StackPanel { Spacing = 18 };
            var box = new TextBox { Text = _words, Watermark = "Search by name, author or what it does", Width = 520, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Left };
            void Show()
            {
                results.Children.Clear();
                var found = Catalog.Search(_catalog, _words);
                if (found.Count == 0) results.Children.Add(Text("No mods found.", 17, "#A8C4D0"));
                foreach (var f in found.Take(50))
                {
                    var e = f;
                    var here = _mods.Has(e.Name) || _mods.SwitchedOff(e.Name) || _mods.All.Any(m => m.Name.Equals(e.Name, StringComparison.OrdinalIgnoreCase));
                    var words = new StackPanel { Spacing = 2, Width = 700, Children = { Text(e.Title + (here ? " (you have it)" : ""), 20, "#FFFFFF"), Text("by " + e.Author, 14, "#7F98A3"), Text(e.About, 16, "#A8C4D0") } };
                    results.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24, Children = { words, Middle(Button("Open page", false, () => Catalog.Open(e))) } });
                }
                if (found.Count > 50) results.Children.Add(Text($"And {found.Count - 50} more. Add a word to narrow it down.", 16, "#A8C4D0"));
            }
            async System.Threading.Tasks.Task Load()
            {
                results.Children.Add(Text("Getting the list…", 17, "#A8C4D0"));
                try { _catalog = await System.Threading.Tasks.Task.Run(Catalog.Get); }
                catch (Exception e) { Mods.Log("List of mods: " + e.Message); }
                Dispatcher.UIThread.Post(() => Try("find mods", () =>
                {
                    if (_catalog != null) { Show(); return; }
                    results.Children.Clear();
                    results.Children.Add(Text("The list of mods can't be reached right now.", 17, "#F28C1E"));
                }));
            }
            box.TextChanged += (_, _) => { _words = box.Text ?? ""; if (_catalog != null) Try("find mods", Show); };
            if (_catalog != null) Show(); else _ = Load();
            return new StackPanel
            {
                Spacing = 18,
                Children = { box, Text($"This opens the mod's page in your browser. Put the DLL in {_mods.Folder}, then press Reload mods. A mod in this list hasn't been checked for safety.", 15, "#A8C4D0"), results },
            };
        }

        private static Control Middle(Control c) { c.VerticalAlignment = VerticalAlignment.Center; return c; }

        private static Control NewVersion(string name, string version, string page) => new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 18,
            Children = { Button("Open page", false, () => Updates.Open(page)), Middle(Text($"{name} {version} is available.", 17, "#F28C1E")) },
        };

        private static async System.Threading.Tasks.Task CopyReport(Control near, TextBlock status)
        {
            try
            {
                await TopLevel.GetTopLevel(near).Clipboard.SetTextAsync(Report.Write(_mods));
                status.Text = "Copied. Paste it where you ask for help.";
            }
            catch (Exception e) { status.Text = "Copying failed. The log is Perihelion.log in the game's AppData folder."; Mods.Log("Copy report: " + e.Message); }
        }

        private static Control PageOf(Mod mod, Action<string, bool> switchMod)
        {
            var box = new StackPanel { Spacing = 14 };
            box.Children.Add(Text($"{mod.Name} {mod.Version}" + (mod.Running ? "" : mod.Off ? ", switched off" : ", not running"), 14, "#7F98A3"));
            if (mod.FromPulsar == null && (_mods.Has(mod.Name) || _mods.SwitchedOff(mod.Name)))
            {
                bool on = _mods.IsOn(mod.Name);
                var b = Button(on ? "On" : "Off", on, () => switchMod(mod.Name, !on));
                b.Width = 90;
                box.Children.Add(Left(b));
            }
            if (mod.NewVersion != null) box.Children.Add(NewVersion(mod.Title, mod.NewVersion, mod.GitHub));
            if (mod.Running && mod.FromPulsar == null && mod.Hash != null && Recovery.Good(mod.Name) is { Game: not "" } g && g.Hash == mod.Hash && g.Game != Recovery.GameVersion && Recovery.GameVersion != "")
                box.Children.Add(Text($"Last known to work with game version {g.Game}. This is {Recovery.GameVersion}.", 16, "#F28C1E"));
            if (mod.Needs.Count > 0) box.Children.Add(Text("Needs " + string.Join(", ", mod.Needs.Select(n => n.Name + (n.Lowest == null ? "" : " " + n.Lowest.ToString(3)))), 14, "#7F98A3"));
            if (mod.Status != "") box.Children.Add(Text(mod.Status, 16, "#F28C1E"));
            if (mod.Instance != null && mod.Page != null)
            {
                try { if (mod.Page.Invoke(mod.Instance, null) is Control c) box.Children.Add(c); }
                catch (Exception e)
                {
                    var real = (e as TargetInvocationException)?.InnerException ?? e;
                    Mods.Log($"Page of {mod.Name}: {real}");
                    box.Children.Add(Text("This mod's page could not be shown: " + real.Message, 16, "#F28C1E"));
                }
            }
            if (mod.OpenConfig != null) box.Children.Add(Left(Button("Open settings", false, mod.OpenConfig)));
            foreach (var k in mod.Keys) box.Children.Add(KeyUi.Row(k, k.Name, true));
            if (mod.OwnTab is Control page)
            {
                Release(page);
                box.Children.Add(page);
            }
            else if (mod.FromPulsar != null) box.Children.Add(Text("Started by Pulsar, so it is updated and switched off there.", 16, "#A8C4D0"));
            else if (mod.Running && mod.Page == null)
                box.Children.Add(Text("This mod has no settings here. A new version of it needs a game restart.", 16, "#A8C4D0"));
            foreach (var t in box.Children.OfType<TextBlock>()) t.MaxWidth = 800;
            return box;
        }

        internal static TextBlock Text(string text, double size, string color) =>
            new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse(color)) };

        internal static Button Button(string text, bool chosen, Action click)
        {
            var b = new Button
            {
                Content = text, Focusable = false, FontSize = 18, Padding = new Thickness(18, 6),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.Parse(chosen ? "#0F4A6B" : "#04263A")), Foreground = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.Parse(chosen ? "#F28C1E" : "#35586A")), BorderThickness = new Thickness(1.5),
            };
            b.Click += (_, _) => Dispatcher.UIThread.Post(() => Try("click", click));
            return b;
        }
    }
}
