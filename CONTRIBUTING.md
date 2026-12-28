# Helping with Perihelion

Fixes, ideas and features are welcome here. Please bring them to this project rather than publishing a separate copy, so players have one loader and one place to look.

- **Found a bug?** Open an issue and paste the text from **Settings > Mods Settings > Copy report**. Read it first: it includes your log.
- **Want to change something bigger?** Open an issue before you write it, so we can agree on the approach.
- **Sending a change?** Fork, make a branch and open a pull request. Say what you tested, and whether it was in the game.
- **Want your mod listed?** See the README.

By sending a change you agree that it's published under this project's license, including the additional permissions in the README.

## Building

You need the game and the .NET 9 SDK or newer.

```
dotnet build src/Perihelion -c Release -p:Game="C:\...\SpaceEngineers2\Game2"
```

`src/Perihelion/bin/Release/Perihelion.dll` is the finished file.

## How it's put together

- `src/Perihelion` is the small part the game opens and locks. It rarely changes. It carries the core inside it.
- `src/PerihelionCore` does everything else and can be replaced while the game runs. Anything it adds to the game has to be undone in a `Stop` or `Dispose`, or it will be there twice after a reload.
- `catalog.json` is the list behind **Find mods**.
