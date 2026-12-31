# Perihelion

*Brings your mods closer.*

A small mod loader for Space Engineers 2. One file to install, one settings page for all your mods, and mods that can be updated without restarting the game. Works alone or together with Pulsar. Windows only.

**Early version.** Made against Multiplayer Playtest 4.2.0. A game update can break it.

## Before you use it

- **Mods are programs.** They run on your PC with full access to it. Perihelion doesn't check them. Only use mods from people you trust.
- **By hosting a world with Perihelion, you agree that your Steam friends can copy the mods Perihelion runs for you.** You won't be asked again. You can switch this off under Settings > Mods Settings. Mods whose author opted out, mods that weren't made for Perihelion and mods started by Pulsar are never sent.
- **Syncing puts the host's programs on your PC.** They could contain malicious code. Perihelion always shows you the list and asks first.

## Install without Pulsar

1. Put `Perihelion.dll` in a folder of its own, for example `Plugins` in the game's folder.
2. In Steam, set the game's launch options to `-plugins:` followed by the full path, for example `-plugins:D:\Steam\steamapps\common\SpaceEngineers2\Plugins\Perihelion.dll`
3. Put your mods next to it.

On the first start it creates `PerihelionCore.dll` (the loader itself) and, if missing, `0Harmony.dll`. The game only locks `Perihelion.dll`; every other file can be replaced while playing.

## Install with Pulsar

Add `Perihelion.dll` to Pulsar as a local plugin, and leave `-plugins:` out. Mods for Perihelion then go in `%AppData%\SpaceEngineers2\Perihelion` (`SpaceEngineers2_Playtest` for the playtest). Plugins that Pulsar runs also get their settings in Mods Settings, but Pulsar keeps managing them.

## Use

Everything is under **Settings > Mods Settings**.

- **Reload mods** starts new files and swaps changed ones, including Perihelion itself when `PerihelionCore.dll` has changed.
- **Open mods folder** shows where your mods go.
- **Find mods** searches the public list in `catalog.json` and opens a mod's own page. Being listed doesn't mean a mod was checked for safety.
- Each mod has an **On/Off** switch. Renaming it from `.dll` to `.off` does the same.
- **If the game breaks:** when the last start failed or a mod crashed the game, you're asked whether to start without mods. You can also hold **Esc** while the game starts.
- After a game update you're asked once whether to start with mods that haven't been used with that version yet.
- **Copy report** copies what someone needs to help you: versions, mods and the log. Your Windows user folder is left out.
- When the game starts, Perihelion asks GitHub whether your mods have newer releases, if their authors named a page. It only tells you, and nothing is installed by itself. Perihelion's own new version has an **Update** button that downloads and starts it without a restart. You can switch the check off.
- If a hosting Steam friend has other versions, you're told before you join and can sync, join anyway or cancel. Both of you need Perihelion and must be Steam friends.
- The log is `Perihelion.log`, in the game's folder in `%AppData%`.

## For mod makers

Any normal `IPlugin` works. To get more, add these to your plugin class. Perihelion finds them by name, so you don't reference anything and the mod still runs without Perihelion. See `example`.

| Member | What it gives you |
| --- | --- |
| `public static readonly string ModTitle` and `Dispose()` | Your name in the list, updates without a restart, and syncing |
| `public object SettingsPage()` | A page. Return a new Avalonia control each time |
| `public IEnumerable<(string Name, string Help, Func<int> Get, Action<int> Set)> Keybinds()` | Keys that players can change, also shown in the Controls tab |
| `public static readonly bool AllowSync = false` | Players can't copy your mod from a host |

These go on the assembly, so they can be read before your code runs. In a project file, write `<AssemblyMetadata Include="Needs" Value="OtherMod 1.2" />` inside an `<ItemGroup>`.

| Attribute | What it does |
| --- | --- |
| `[assembly: AssemblyMetadata("Needs", "OtherMod 1.2")]` | Starts after that mod or library, and not without it. The version is optional and is the lowest that works. Repeat it for more. Libraries named here are synced along |
| `[assembly: AssemblyMetadata("GitHub", "owner/project")]` | Tells players when your latest GitHub release has a higher version. Tag releases like `v1.2.0` |

- The class must be `public` and implement `IPlugin` and `IDisposable`.
- `Dispose()` must undo everything: patches, timers, event handlers. The next version starts right after it.
- A key is a Windows virtual key code, plus `0x100` for Ctrl, `0x200` for Shift and `0x400` for Alt. 0 is none. You store it and watch for it.
- The file name and assembly name must be the same, using only letters, digits, `_` and `-`, or syncing refuses it.
- Syncing copies your DLL and the libraries it names under `Needs`. Other files are not sent.
- Raise your `AssemblyVersion` with every release.

Your code can read these with `AppDomain.CurrentDomain.GetData(...)`:

| Name | Value |
| --- | --- |
| `SE2Mods.Loader` | Set when a loader shows settings pages, so you can leave out your own tab |
| `SE2Mods.Asking` | Not null while the player is picking a key. Ignore your keys then |
| `SE2Mods.Start` | `Environment.TickCount64` when the game started loading mods |

A mod that adds its own tab to the settings screen gets that tab moved into Mods Settings.

## Get your mod listed

Open an issue with **Add a mod to the list**, or send a pull request that adds an entry to `catalog.json`. The page has to be a GitHub project or a Space Engineers 2 page on Nexus Mods. `name` is your DLL's name without `.dll`.

## Taking part

Improvements are welcome. Please bring them here rather than publishing a separate copy: see [CONTRIBUTING.md](CONTRIBUTING.md).

## License

Copyright (C) 2026 Ganakim. Perihelion is free software under the [GNU General Public License, version 3](LICENSE). It comes without any warranty. You may use, change and share it, but if you share a changed version you have to share its source under the same license.

Additional permissions and terms under section 7 of that license:

- You may combine Perihelion with Space Engineers 2, its engine and the libraries that come with them, and share the result, even though those aren't under this license.
- Mods that Perihelion loads are separate works. Using the members and attributes described above doesn't put your mod under this license.
- This license doesn't give you the right to use the name Perihelion for a changed version. Please give yours its own name.

## Credits

Contains [Harmony](https://github.com/pardeike/Harmony) 2.3.6 by Andreas Pardeike, MIT license.
