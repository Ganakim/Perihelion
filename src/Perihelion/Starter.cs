using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Keen.VRage.Core.Plugins;

[assembly: AssemblyVersion("1.3.2.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETCoreApp,Version=v9.0")]

namespace Perihelion
{
    /// <summary>
    /// Perihelion.dll: the only file to install, and the only one the game locks. It carries the real
    /// loader, PerihelionCore.dll, and the Harmony library, puts them in the mods folder when they are
    /// missing or older, and starts the loader from a temporary copy so that it can be replaced while
    /// the game runs.
    ///
    /// Mods folder: where this file is. Under Pulsar that place belongs to Pulsar, so there it is
    /// the Perihelion folder next to the game's settings.
    /// </summary>
    public class Starter : IPlugin, IDisposable
    {
        private const string Core = "PerihelionCore.dll", Harmony = "0Harmony.dll";
        private static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            typeof(IPlugin).Assembly.Location.Contains("Playtest", StringComparison.OrdinalIgnoreCase) ? "SpaceEngineers2_Playtest" : "SpaceEngineers2");
        private IDisposable _loader;
        private readonly string _folder, _copies;
        private readonly AssemblyLoadContext _game;
        private readonly PluginHost _host;
        private int _number;

        /// <summary>A home for one PerihelionCore.dll, so that the next one can be loaded beside it. Everything else comes from the game.</summary>
        private sealed class Home : AssemblyLoadContext
        {
            private readonly AssemblyLoadContext _game;
            public Home(string name, AssemblyLoadContext game) : base(name) => _game = game;
            protected override Assembly Load(AssemblyName name) => _game.LoadFromAssemblyName(name);
        }

        public Starter(PluginHost host)
        {
            bool starting = false;
            try
            {
                var loaded = AppDomain.CurrentDomain.GetAssemblies();
                if (AppDomain.CurrentDomain.GetData("SE2Mods.Loader") is string other) { Log($"Not started: {other} already runs. If that is an older loader, point the launch option at Perihelion.dll instead."); return; }
                if (loaded.Any(a => a.GetType("FolderLoader.Loader") != null)) { Log("Not started: the old loader still runs. Point the launch option at Perihelion.dll instead of Load.dll."); return; }

                var me = typeof(Starter).Assembly;
                bool pulsar = loaded.Any(a => a.GetType("Pulsar.Modern.Loader.PluginLoader") != null);
                var folder = _folder = pulsar ? Path.Combine(Data, "Perihelion") : Path.GetDirectoryName(me.Location);
                Directory.CreateDirectory(folder);
                Unpack(Core, folder);
                Unpack(Harmony, folder);

                var root = Path.Combine(Path.GetTempPath(), "PerihelionCore");
                var mine = _copies = Path.Combine(root, $"{DateTime.Now:MMdd-HHmmss}-{Environment.ProcessId}");
                Directory.CreateDirectory(mine);
                foreach (var old in Directory.GetDirectories(root))
                    if (old != mine) try { Directory.Delete(old, true); } catch { }     // another running game may still use it
                _game = AssemblyLoadContext.GetLoadContext(me) ?? AssemblyLoadContext.Default;
                _host = host;
                starting = true;
                _loader = Create(Load());
                AppDomain.CurrentDomain.SetData("Perihelion.Restart", new Action(Restart));
            }
            catch (Exception e)
            {
                Log($"NO MODS: Perihelion could not start: {(e as TargetInvocationException)?.InnerException ?? e}");
                // A bad PerihelionCore.dll must not keep it broken: the next start unpacks a good one.
                if (starting) PutAside();
            }
        }

        private void PutAside() { try { File.Move(Path.Combine(_folder, Core), Path.Combine(_folder, "PerihelionCore.broken"), true); } catch { } }

        private Type Load()
        {
            var dir = Path.Combine(_copies, (++_number).ToString());
            Directory.CreateDirectory(dir);
            var copy = Path.Combine(dir, Core);
            File.Copy(Path.Combine(_folder, Core), copy);
            return new Home($"Perihelion #{_number}", _game).LoadFromAssemblyPath(copy).GetType("Perihelion.Loader", true);
        }

        private IDisposable Create(Type type) => (IDisposable)Activator.CreateInstance(type, _folder, _game, _host);

        /// <summary>
        /// Called by the running loader when its file has changed. The new one is loaded before the old
        /// one stops, so a damaged file changes nothing. What must survive is passed on by the loaders
        /// themselves.
        /// </summary>
        private void Restart()
        {
            var next = Load();
            _loader?.Dispose();
            _loader = null;
            try { _loader = Create(next); }
            catch (Exception e)
            {
                Log($"NO MODS: the new Perihelion could not start: {(e as TargetInvocationException)?.InnerException ?? e}");
                PutAside();
                throw;
            }
        }

        /// <summary>Writes a carried file unless the same or a newer one is there.</summary>
        private static void Unpack(string name, string folder)
        {
            using var carried = typeof(Starter).Assembly.GetManifestResourceStream(name);
            if (carried == null) return;
            var file = Path.Combine(folder, name);
            var temp = Path.Combine(folder, name + ".new");
            try
            {
                using (var to = File.Create(temp)) carried.CopyTo(to);
                if (File.Exists(file) && Newness(file) is { } there && there >= Newness(temp)) return;
                File.Move(temp, file, true);
                Log($"Unpacked {name} {Newness(file)}");
            }
            finally { File.Delete(temp); }
        }

        private static Version Newness(string file)
        {
            try { return AssemblyName.GetAssemblyName(file).Version; }
            catch (BadImageFormatException) { return null; }
        }

        private static void Log(string text)
        {
            try
            {
                Directory.CreateDirectory(Data);
                File.AppendAllText(Path.Combine(Data, "Perihelion.log"), $"[{DateTime.Now:MM-dd HH:mm:ss}] {text}{Environment.NewLine}");
            }
            catch { }
        }

        public void Dispose() => _loader?.Dispose();
    }
}
