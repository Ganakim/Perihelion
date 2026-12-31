using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Keen.VRage.Core.Plugins;

[assembly: AssemblyVersion("1.3.2.0")]
[assembly: AssemblyMetadata("GitHub", "Ganakim/Perihelion")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETCoreApp,Version=v9.0")]

namespace Perihelion
{
    // Starts every plugin DLL in its folder. Mods can be switched off in the settings, or by renaming .dll to .off.
    // One broken plugin never stops the others.
    //
    // Plugins run from a temporary copy, so the real files are never locked. A plugin that follows
    // this convention can be swapped while the game runs, and gets a page under Settings, Mods Settings:
    //     public static string ModTitle      its name in the list
    //     public object SettingsPage()       an Avalonia control (called on the UI thread)
    //     public void Dispose()              undoes everything the plugin did to the game
    //     public IEnumerable<(string Name, string Help, Func<int> Get, Action<int> Set)> Keybinds()
    //                                        optional; keys as Windows virtual key codes, 0 = none,
    //                                        plus 0x100 for Ctrl, 0x200 for Shift, 0x400 for Alt. The mod
    //                                        stores them, the loader shows them here and under Controls.
    //     public static bool AllowSync       optional; false keeps players from copying it from a host
    // And, as attributes on the assembly, which are read before any of the mod's code runs:
    //     [assembly: AssemblyMetadata("Needs", "OtherMod 1.2")]     another mod or library, with an optional lowest version
    //     [assembly: AssemblyMetadata("GitHub", "owner/project")]   where to look for a newer release
    // Tabs that other plugins add to the options screen are moved to the same page.
    public class Loader : IDisposable
    {
        private readonly Mods _mods;

        public Loader(string folder, AssemblyLoadContext game, PluginHost host)
        {
            if (Handover.Now == null) AppDomain.CurrentDomain.SetData("SE2Mods.Start", Environment.TickCount64);    // mods can tell whether the game is still starting
            AppDomain.CurrentDomain.SetData("SE2Mods.Loader", "Perihelion " + typeof(Loader).Assembly.GetName().Version?.ToString(3));     // mods then leave their settings page to us
            _mods = new Mods(folder, game, host);
            Mods.Log($"---- Perihelion {typeof(Loader).Assembly.GetName().Version?.ToString(3)}{(PulsarMods.Present ? " under Pulsar" : "")}, folder: {_mods.Folder}");
            _mods.ReadPulsar();
            Recovery.Watch(_mods);
            _mods.FirstStart();
            try { StartScreen(); }
            catch (Exception e) { Mods.Log("No settings page: " + e.Message); }
        }

        private void StartScreen() => ModsScreen.Start(_mods);   // separate method: loads the UI types only here

        public void Dispose()
        {
            try { StopScreen(); }
            catch (Exception e) { Mods.Log("Stopping the settings page: " + e.Message); }
            Recovery.Unwatch();
            _mods.StopAll();
        }

        private void StopScreen() => ModsScreen.Stop();
    }

    public sealed class Mod
    {
        public string Name, Hash, Title, Version, Status = "";
        public object Instance;
        public bool CanSwap, NoSync;
        /// <summary>Pulsar's own entry when Pulsar started this plugin. We show it, but never start or stop it.</summary>
        public object FromPulsar;
        public Action OpenConfig;
        public bool Off;
        public string GitHub, NewVersion;
        public List<(string Name, Version Lowest)> Needs = new();
        /// <summary>Waits for something it needs, so it is tried again at every reload.</summary>
        public bool Blocked;
        public Assembly Main;
        public bool Running => Instance != null || FromPulsar != null;
        public MethodInfo Page;
        public List<Keybind> Keys = new();
        /// <summary>The page this plugin put on the options screen by itself, if it did.</summary>
        public object OwnTab;
    }

    public sealed record Keybind(string Name, string Help, Func<int> Get, Action<int> Set);

    /// <summary>The plugins themselves: copy, start, stop, swap. No UI in here.</summary>
    public sealed class Mods
    {
        /// <summary>A home of its own for each start of a swappable plugin; everything shared comes from the game.</summary>
        private sealed class OneMod : AssemblyLoadContext
        {
            private readonly Mods _mods;
            public OneMod(string name, Mods mods) : base(name) => _mods = mods;
            protected override Assembly Load(AssemblyName name) => _mods.RunningCode(name.Name) ?? _mods._game.LoadFromAssemblyName(name);
        }

        public const string Core = "PerihelionCore";
        public readonly string Folder;
        public readonly List<Mod> All = new();
        private readonly string _copies;
        private string _loaderHash;
        private (DateTime Written, string Version, string Hash) _loaderSeen;
        private readonly AssemblyLoadContext _game;
        private readonly PluginHost _host;
        private int _copyNumber;
        private static readonly HashSet<string> Ours = new(StringComparer.OrdinalIgnoreCase) { "Perihelion", Core, "0Harmony", "Load", "ModLoader" };    // files here that are not mods; the last two are what Perihelion used to be

        public Mods(string folder, AssemblyLoadContext game, PluginHost host)
        {
            Folder = folder; _game = game; _host = host;
            var root = Path.Combine(Path.GetTempPath(), "PerihelionMods");
            _copies = Path.Combine(root, $"{DateTime.Now:MMdd-HHmmss}-{Environment.ProcessId}");
            Directory.CreateDirectory(_copies);
            foreach (var old in Directory.GetDirectories(root))
                if (old != _copies) try { Directory.Delete(old, true); } catch { }     // another running game may still use it

            // Shared libraries such as 0Harmony.dll are found next to the plugins.
            _game.Resolving += Find;
            foreach (var (name, hash) in Handover.Now?.Libraries ?? new()) _inUse[name] = hash;
            foreach (var kept in Handover.Now?.Kept ?? new()) All.Add(kept);
        }

        private Assembly Find(AssemblyLoadContext c, AssemblyName name)
        {
            if (RunningCode(name.Name) is { } mod) return mod;
            var file = Path.Combine(Folder, name.Name + ".dll");
            if (!File.Exists(file)) return null;
            _inUse[name.Name] = HashOf(file);
            return c.LoadFromAssemblyPath(Copy(file));
        }

        // ---- replacing Perihelion itself ------------------------------------------------------------

        /// <summary>Another PerihelionCore.dll is in the folder than the one that runs.</summary>
        private bool CoreChanged => _loaderHash != null && File.Exists(Path.Combine(Folder, Core + ".dll")) && HashOf(Path.Combine(Folder, Core + ".dll")) != _loaderHash;

        /// <summary>Update, or a restart of everything when Perihelion itself has a new version.</summary>
        public string Reload()
        {
            if (!CoreChanged || AppDomain.CurrentDomain.GetData("Perihelion.Restart") is not Action restart) return Update();
            Log("Replacing Perihelion itself.");
            Handover.Leave(this, _inUse, _skip);
            try { restart(); return $"Perihelion {AssemblyName.GetAssemblyName(Path.Combine(Folder, Core + ".dll")).Version?.ToString(3)} is running."; }
            catch (Exception e)
            {
                Handover.Clear();
                var real = (e as TargetInvocationException)?.InnerException ?? e;
                Log("Replacing Perihelion: " + real);
                return "The new Perihelion could not start: " + real.Message + (All.Any(m => m.Running && m.CanSwap) ? " The old one keeps running." : " Restart the game.");
            }
        }

        /// <summary>The code of a mod as it runs now, so that a mod which needs it does not get a second copy.</summary>
        private Assembly RunningCode(string name) => All.FirstOrDefault(m => m.Instance != null && m.Main != null && m.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Main;

        // ---- on and off ---------------------------------------------------------------------------

        /// <summary>No mods at all until the player says so, or the game restarts.</summary>
        public bool SafeMode { get; private set; }
        private HashSet<string> _skip = new(StringComparer.OrdinalIgnoreCase);      // left out this time only
        public bool Skipping => SafeMode || _skip.Count > 0;
        private readonly Dictionary<string, string> _inUse = new(StringComparer.OrdinalIgnoreCase);         // libraries the game has loaded, with their checksum
        private readonly Dictionary<string, string> _libraries = new(StringComparer.OrdinalIgnoreCase);     // files here that are no mods, with their checksum

        private bool Disabled(string name) => SafeMode || _skip.Contains(name) || Settings.List("Off").Contains(name);
        /// <summary>The player's own choice, whatever happens this time.</summary>
        public bool IsOn(string name) => Has(name) && !Settings.List("Off").Contains(name);

        public string SetOn(string name, bool on)
        {
            var off = Settings.List("Off");
            if (on) off.Remove(name); else off.Add(name);
            Settings.SetList("Off", off);
            if (on)
            {
                _skip.Remove(name);
                var file = Path.Combine(Folder, name + ".off");
                if (!Has(name) && File.Exists(file)) File.Move(file, Path.Combine(Folder, name + ".dll"));
            }
            Log($"{name} switched {(on ? "on" : "off")}");
            return Update();
        }

        public string StartSkipped()
        {
            SafeMode = false;
            _skip.Clear();
            Recovery.Notice = "";
            return Update();
        }

        public void FirstStart()
        {
            if (Handover.Now is { } from)       // swapped in while playing: nothing to ask
            {
                SafeMode = from.SafeMode;
                _skip = from.Skip;
                Recovery.Notice = from.Notice;
                Update();
                return;
            }
            var on = new List<(string, string)>();
            foreach (var f in Directory.GetFiles(Folder, "*.dll"))
                if (Path.GetFileNameWithoutExtension(f) is var n && !Ours.Contains(n) && !Disabled(n) && !All.Any(m => m.FromPulsar != null && m.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
                    try { on.Add((n, HashOf(f))); } catch (IOException) { }
            _skip = Recovery.Decide(on, out bool safe);
            SafeMode = safe;
            Update();
        }

        // ---- what a mod says about itself ---------------------------------------------------------

        public static IEnumerable<string> About(Assembly a, string key) =>
            a.GetCustomAttributes<AssemblyMetadataAttribute>().Where(m => m.Key == key && m.Value != null).Select(m => m.Value.Trim());

        /// <summary>"1.2" and "1.2.0.0" are the same version here.</summary>
        public static Version Parse(string text) =>
            Version.TryParse(text, out var v) ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0)) : null;

        private static List<(string, Version)> NeedsOf(Assembly a) => About(a, "Needs")
            .Select(n => n.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(n => n.Length > 0 && Transfer.GoodName(n[0])).Select(n => (n[0], n.Length > 1 ? Parse(n[1]) : null)).ToList();

        /// <summary>What is wrong with something a mod needs, or null when it is there.</summary>
        private string Lacks((string Name, Version Lowest) need)
        {
            string have;
            var mod = All.FirstOrDefault(m => m.Name.Equals(need.Name, StringComparison.OrdinalIgnoreCase));
            if (mod is { Running: true }) have = mod.Version;
            else if (_libraries.ContainsKey(need.Name)) have = AssemblyName.GetAssemblyName(Path.Combine(Folder, need.Name + ".dll")).Version?.ToString();
            else if (Has(need.Name) ? Disabled(need.Name) : SwitchedOff(need.Name)) return $"{need.Name}, which is switched off";
            else return $"{need.Name}, which {(Has(need.Name) ? "didn't start" : "is missing")}";
            return need.Lowest != null && Parse(have) is { } v && v < need.Lowest ? $"{need.Name} {need.Lowest.ToString(3)} or newer, but you have {Parse(have).ToString(3)}" : null;
        }

        private string Copy(string file)
        {
            var dir = Path.Combine(_copies, (++_copyNumber).ToString());
            Directory.CreateDirectory(dir);
            var to = Path.Combine(dir, Path.GetFileName(file));
            using (var from = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var target = File.Create(to)) from.CopyTo(target);
            return to;
        }

        private static string HashOf(string file)
        {
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // Only to notice a changed file, so a simple FNV-1a checksum will do.
            ulong h = 14695981039346656037;
            var block = new byte[65536];
            for (int n; (n = s.Read(block, 0, block.Length)) > 0;)
                for (int i = 0; i < n; i++) h = (h ^ block[i]) * 1099511628211;
            return $"{s.Length}:{h:x}";
        }

        /// <summary>Makes what runs match what is in the folder. Used at start and by the Reload button.</summary>
        public string Update()
        {
            int started = 0, blocked = 0, failed = 0, stopped = 0, waiting = 0;
            var files = Directory.GetFiles(Folder, "*.dll").OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var loaderNote = "";
            if (files.TryGetValue(Core, out var loader))
            {
                var hash = HashOf(loader);
                if (_loaderHash == null) _loaderHash = hash;
                else if (_loaderHash != hash) loaderNote = " A new Perihelion is ready; it starts with the next game start.";
            }

            foreach (var mod in All.ToList())
            {
                if (mod.FromPulsar != null) continue;
                bool off = files.ContainsKey(mod.Name) ? Disabled(mod.Name) : File.Exists(Path.Combine(Folder, mod.Name + ".off"));
                if (!off && ((mod.Running && mod.Hash == null) || files.ContainsKey(mod.Name)))      // no hash: a tab whose mod we do not know
                {
                    if (mod.Off) { mod.Off = false; mod.Status = ""; }
                    continue;
                }
                if (mod is { Running: true, CanSwap: false })
                {
                    if (off && mod.Off) continue;
                    mod.Off = off;
                    mod.Status = off ? "switched off; it stops when the game restarts" : "file removed; still running until the game restarts";
                    waiting++;
                    continue;
                }
                if (mod.Running) { StopWithDependents(mod); stopped++; Log($"stopped {mod.Name}: {(off ? "switched off" : "file removed")}"); }
                if (!off) { All.Remove(mod); continue; }
                mod.Off = true;
                mod.Hash = null;
                mod.Blocked = false;
                mod.Status = "";
            }
            foreach (var name in files.Keys.Where(Disabled).Concat(Directory.GetFiles(Folder, "*.off").Select(Path.GetFileNameWithoutExtension)))
                if (!Ours.Contains(name) && !_libraries.ContainsKey(name) && !All.Any(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    All.Add(new Mod { Name = name, Title = name, Off = true });

            // Which are new or changed? Their code is loaded but not run yet, to see what they need.
            var next = new Dictionary<string, (string File, string Hash, string Copy, Assembly Code)>(StringComparer.OrdinalIgnoreCase);
            void Failed(string name, Exception e)
            {
                var real = (e as TargetInvocationException)?.InnerException ?? e;
                failed++;
                Log($"FAILED {name}: {real}");
                var mod = All.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (mod == null) All.Add(mod = new Mod { Name = name, Title = name });
                mod.Status = (mod.Running ? "new version is broken, the old one keeps running: " : "could not start: ") + real.Message;
            }
            void Load(string name, string hash)
            {
                var copy = Copy(files[name]);
                next[name] = (files[name], hash, copy, new OneMod($"{name} #{_copyNumber}", this).LoadFromAssemblyPath(copy));
            }
            foreach (var (name, file) in files)
            {
                if (Ours.Contains(name) || Disabled(name)) continue;
                var mod = All.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (mod?.FromPulsar != null) { mod.Status = "Pulsar runs this mod, so the copy in Perihelion's folder is not used."; continue; }
                try
                {
                    var hash = HashOf(file);
                    if (_inUse.TryGetValue(name, out var used) && used != hash && mod == null) loaderNote += $" The new {name} is used after the next game start.";
                    if (mod != null && mod.Hash == hash && !mod.Blocked) continue;
                    if (_libraries.TryGetValue(name, out var seen) && seen == hash) continue;
                    if (mod is { Running: true, CanSwap: false }) { mod.Status = "new version found; it starts when the game restarts"; waiting++; continue; }
                    Load(name, hash);
                }
                catch (Exception e) { Failed(name, e); }
            }
            // A mod that uses a changed mod has to start again too.
            for (bool more = true; more;)
            {
                more = false;
                foreach (var mod in All.Where(m => m.Running && m.CanSwap && !next.ContainsKey(m.Name) && files.ContainsKey(m.Name) && m.Needs.Any(n => next.ContainsKey(n.Name) && !_libraries.ContainsKey(n.Name))).ToList())
                    try { Load(mod.Name, HashOf(files[mod.Name])); more = true; } catch (Exception e) { Failed(mod.Name, e); }
            }

            // What others need goes first.
            var order = new List<string>();
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Visit(string name)
            {
                if (!next.TryGetValue(name, out var n) || !visiting.Add(name)) return;
                foreach (var need in NeedsOf(n.Code)) Visit(need.Item1);
                order.Add(name);
            }
            foreach (var name in next.Keys.ToList()) Visit(name);

            foreach (var name in order)
            {
                var (file, hash, copy, code) = next[name];
                var mod = All.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                try
                {
                    var needs = NeedsOf(code);
                    var lacks = needs.Select(Lacks).FirstOrDefault(l => l != null);
                    if (lacks != null)
                    {
                        if (mod == null) All.Add(mod = new Mod { Name = name, Title = name });
                        if (!mod.Blocked) Log($"not started: {name} needs {lacks}");
                        mod.Hash = hash;
                        mod.Blocked = true;
                        mod.Status = mod.Running ? $"The new version needs {lacks}. The old one keeps running." : $"Not started: it needs {lacks}.";
                        if (!mod.Running) mod.Version = code.GetName().Version?.ToString(3);
                        blocked++;
                        continue;
                    }

                    // Prepare the new one completely before touching the old one.
                    var type = PluginType(code);
                    if (type == null)
                    {
                        _libraries[name] = hash;
                        if (mod is { Running: false }) All.Remove(mod);
                        Log($"skipped {name}: not a plugin");
                        continue;
                    }
                    _libraries.Remove(name);
                    bool canSwap = typeof(IDisposable).IsAssignableFrom(type) && type.GetField("ModTitle", BindingFlags.Public | BindingFlags.Static) != null;
                    if (!canSwap) type = PluginType(code = _game.LoadFromAssemblyPath(copy));       // the others live with the game, as they would without us
                    if (mod == null) All.Add(mod = new Mod { Name = name });
                    if (mod.Running) StopWithDependents(mod);
                    mod.Hash = hash;
                    mod.Blocked = false;
                    mod.CanSwap = canSwap;
                    mod.Needs = needs;
                    mod.GitHub = About(code, "GitHub").FirstOrDefault(Updates.GoodPage);
                    mod.NewVersion = null;
                    mod.Main = code;
                    mod.Version = code.GetName().Version?.ToString(3);
                    mod.Title = name;
                    using (Recovery.Starting(name))
                    {
                        mod.Title = type.GetField("ModTitle", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as string ?? name;
                        mod.Page = canSwap ? type.GetMethod("SettingsPage", Type.EmptyTypes) : null;
                        var withHost = type.GetConstructor(new[] { typeof(PluginHost) });
                        mod.Instance = withHost != null ? withHost.Invoke(new object[] { _host }) : Activator.CreateInstance(type);
                        mod.NoSync = type.GetField("AllowSync", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is false;
                    }
                    mod.Status = "";
                    mod.OwnTab = null;
                    mod.Keys = KeysOf(type, mod);
                    started++;
                    Log($"started {name} {mod.Version}");
                }
                catch (Exception e) { Failed(name, e); }
            }
            return (started + blocked + failed + stopped + waiting == 0 ? loaderNote == "" ? "Nothing has changed." : ""
                : string.Join(", ", new[] { (started, "started"), (stopped, "stopped"), (waiting, "waiting for a game restart"), (blocked, "missing something they need"), (failed, "failed") }.Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}")) + ".") + loaderNote;
        }

        /// <summary>
        /// What is compared with, and copied from, the host: mods made for Perihelion, the libraries they need, and Perihelion.
        /// Other plugins did not agree to be handed out, so they are left alone.
        /// </summary>
        public List<(string Name, string Title, string Version, string Hash)> Shared()
        {
            var list = All.Where(m => m.Running && m.CanSwap && !m.NoSync && Transfer.GoodName(m.Name)).Select(m => (m.Name, m.Title, m.Version, m.Hash)).ToList();
            foreach (var need in All.Where(m => list.Any(l => l.Name == m.Name)).SelectMany(m => m.Needs).Select(n => n.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
                if (_libraries.TryGetValue(need, out var library) && Transfer.GoodName(need))
                    list.Add((need, need + " (needed by a mod)", AssemblyName.GetAssemblyName(Path.Combine(Folder, need + ".dll")).Version?.ToString(3), library));
            // The loader counts as the file in the folder: a new one is only started with the next game start.
            var file = Path.Combine(Folder, Core + ".dll");
            if (File.Exists(file))
            {
                var written = File.GetLastWriteTimeUtc(file);
                if (written != _loaderSeen.Written)
                    try { _loaderSeen = (written, AssemblyName.GetAssemblyName(file).Version?.ToString(3), HashOf(file)); } catch (Exception e) when (e is IOException or BadImageFormatException) { }
                if (_loaderSeen.Hash != null) list.Add((Core, "Perihelion itself", _loaderSeen.Version, _loaderSeen.Hash));
            }
            return list;
        }

        public bool Has(string name) => File.Exists(Path.Combine(Folder, name + ".dll"));
        public bool SwitchedOff(string name) => Has(name) ? Disabled(name) : File.Exists(Path.Combine(Folder, name + ".off"));

        /// <summary>The file of a shared mod, or null when it is not one, or not the version that runs.</summary>
        public byte[] FileToShare(string name)
        {
            bool library = name.Equals("0Harmony", StringComparison.OrdinalIgnoreCase);
            var mod = Shared().FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (!library && mod.Name == null) return null;
            var file = Path.Combine(Folder, name + ".dll");
            if (!File.Exists(file)) return null;
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (s.Length > Transfer.MaxFile) return null;
            var data = new byte[s.Length];
            s.ReadExactly(data);
            return library || Transfer.Checksum(data) == mod.Hash ? data : null;
        }

        private static List<Keybind> KeysOf(Type type, Mod mod)
        {
            try
            {
                if (mod.Instance != null && type.GetMethod("Keybinds", Type.EmptyTypes)?.Invoke(mod.Instance, null) is IEnumerable<(string, string, Func<int>, Action<int>)> keys)
                    return keys.Select(k => new Keybind(k.Item1, k.Item2, k.Item3, k.Item4)).ToList();
            }
            catch (Exception e) { Log($"keys of {mod.Name}: {(e as TargetInvocationException)?.InnerException ?? e}"); }
            return new();
        }

        private static Type PluginType(Assembly assembly) =>
            assembly.GetExportedTypes().FirstOrDefault(t => !t.IsAbstract && !t.ContainsGenericParameters && typeof(IPlugin).IsAssignableFrom(t));

        private static void Stop(Mod mod)
        {
            try { (mod.Instance as IDisposable)?.Dispose(); }
            catch (Exception e) { Log($"stopping {mod.Name}: {e}"); }
            mod.Instance = null;
        }

        /// <summary>Everything that works right now, mods and libraries, with checksums.</summary>
        public IEnumerable<(string Name, string Hash)> Working() =>
            All.Where(m => m.Instance != null && m.FromPulsar == null && m.Hash != null && !m.Blocked).Select(m => (m.Name, m.Hash)).Concat(_libraries.Select(l => (l.Key, l.Value)));

        /// <summary>First the mods that use this one, then the mod itself. Update starts them again when it can.</summary>
        private void StopWithDependents(Mod mod)
        {
            foreach (var d in All.Where(d => d != mod && d.Running && d.CanSwap && d.Needs.Any(n => n.Name.Equals(mod.Name, StringComparison.OrdinalIgnoreCase))).ToList())
            {
                StopWithDependents(d);
                d.Hash = null;
            }
            Stop(mod);
        }

        /// <summary>Brings the list of plugins that Pulsar started up to date, so they get their pages and keys here too.</summary>
        public void ReadPulsar()
        {
            if (!PulsarMods.Present) return;
            try
            {
                var now = PulsarMods.Read();
                All.RemoveAll(m => m.FromPulsar != null && now.All(n => n.Entry != m.FromPulsar));
                foreach (var n in now)
                {
                    var name = n.Main.Assembly.GetName();
                    var mod = All.FirstOrDefault(m => m.FromPulsar == n.Entry);
                    if (mod == null) All.Add(mod = new Mod { Name = name.Name, FromPulsar = n.Entry, Version = name.Version?.ToString(3), NoSync = true });
                    if (mod.Instance == n.Plugin) continue;     // null while Pulsar is still starting it
                    mod.Instance = n.Plugin;
                    mod.OpenConfig = n.OpenConfig;
                    mod.Title = n.Main.GetField("ModTitle", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as string ?? n.Title;
                    mod.Page = n.Main.GetMethod("SettingsPage", Type.EmptyTypes);
                    mod.Keys = KeysOf(n.Main, mod);
                }
                foreach (var m in All) m.Title ??= m.Name;
            }
            catch (Exception e) { Log("Pulsar's plugins could not be read: " + e.Message); }
        }

        public void StopAll()
        {
            // When only Perihelion is replaced, a mod that can't be stopped goes on and is passed to the next one.
            foreach (var m in All.ToList()) if (m.FromPulsar == null && m.Running && (m.CanSwap || !Handover.Leaving)) StopWithDependents(m);
            _game.Resolving -= Find;
        }

        /// <summary>The game's own folder for settings and logs. The playtest has a separate one.</summary>
        public static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            typeof(IPlugin).Assembly.Location.Contains("Playtest", StringComparison.OrdinalIgnoreCase) ? "SpaceEngineers2_Playtest" : "SpaceEngineers2");

        public static readonly Store Settings = new(Path.Combine(Data, "Perihelion.ini"));     // after Data, which it uses

        public static void Log(string text)
        {
            try
            {
                Directory.CreateDirectory(Data);
                File.AppendAllText(Path.Combine(Data, "Perihelion.log"), $"[{DateTime.Now:MM-dd HH:mm:ss}] {text}{Environment.NewLine}");
            }
            catch { }
        }
    }
}
