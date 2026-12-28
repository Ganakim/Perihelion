using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Avalonia.Controls;
using Keen.VRage.Core.Plugins;

[assembly: AssemblyVersion("1.0.0.0")]      // players are told when this differs from the host's
// Optional. Another mod or library this one can't do without, and where to look for new releases.
// [assembly: AssemblyMetadata("Needs", "OtherMod 1.2")]
// [assembly: AssemblyMetadata("GitHub", "owner/project")]

/// <summary>
/// The smallest mod that uses everything Perihelion offers. Nothing here refers to Perihelion, so it also
/// runs without it. Perihelion finds the members below by name.
/// </summary>
public class ExampleMod : IPlugin, IDisposable
{
    // Together with Dispose this makes the mod swappable while the game runs, and lets it be synced.
    public static readonly string ModTitle = "Example";

    // Optional. Set to false if players must not copy this mod from a host.
    public static readonly bool AllowSync = true;

    private static readonly string File = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ExampleMod.ini");
    private int _key = 'G' | 0x100;     // Ctrl + G

    public ExampleMod()
    {
        // The game is still starting here, so don't touch its UI yet.
        try { if (System.IO.File.Exists(File) && int.TryParse(System.IO.File.ReadAllText(File), out int k)) _key = k; }
        catch (IOException) { }
    }

    // Undo everything: Harmony patches, timers, event handlers, threads. After this, a new version may start.
    public void Dispose() { }

    // Optional. Called on the UI thread each time the page opens, so return a new control each time.
    public object SettingsPage() => new TextBlock { Text = "Hello from the example mod.", FontSize = 18 };

    // Optional. Shown on the mod's page and in the game's Controls tab. The mod stores the key itself.
    public IEnumerable<(string Name, string Help, Func<int> Get, Action<int> Set)> Keybinds()
    {
        yield return ("Say hello", "Does nothing yet.", () => _key, k => { _key = k; System.IO.File.WriteAllText(File, k.ToString()); });
    }

    // Check this before acting on a key: true while the player is choosing a new key in the settings.
    private static bool PlayerIsPickingAKey => AppDomain.CurrentDomain.GetData("SE2Mods.Asking") != null;
}
