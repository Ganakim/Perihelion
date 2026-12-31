using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using HarmonyLib;
using Keen.VRage.Core.Plugins;

namespace Perihelion
{
    /// <summary>
    /// Gets a player back into the game when a mod breaks it. Keeps a note of how far the game got;
    /// when the last start ended too early, or a mod caused a crash, it asks before starting mods.
    /// It also asks once after a game update, because that is what usually breaks mods.
    /// </summary>
    public static class Recovery
    {
        // Phase: "loading", "starting:Name", or absent when all is well.
        private static readonly Store State = new(Path.Combine(Mods.Data, "Perihelion.state"));
        private static Mods _mods;
        public static readonly string GameVersion = ReadGameVersion();
        /// <summary>Why mods are not running, for the settings page.</summary>
        public static string Notice = "";

        // Answers as Windows gives them.
        public const int Cancel = 2, Yes = 6, No = 7;
        public static Func<string, bool, int> Ask = (text, three) => MessageBoxW(IntPtr.Zero, text, "Perihelion", (three ? 3u : 4u) | 0x30 | 0x10000 | 0x40000);
        public static Func<bool> EscapeHeld = () => (GetAsyncKeyState(0x1B) & 0x8000) != 0;
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBoxW(IntPtr window, string text, string title, uint kind);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

        private static string ReadGameVersion()
        {
            try { return FileVersionInfo.GetVersionInfo(Path.Combine(Path.GetDirectoryName(typeof(IPlugin).Assembly.Location), "SpaceEngineers2.dll")).FileVersion?.Trim() ?? ""; }
            catch (Exception) { return ""; }
        }

        /// <summary>Called once, before any mod starts. Returns the mods to leave out this time; safe means all of them.</summary>
        public static HashSet<string> Decide(IReadOnlyCollection<(string Name, string Hash)> mods, out bool safe)
        {
            safe = false;
            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string phase = State["Phase"], crash = State["Crash"];
            State["Phase"] = null;
            State["Crash"] = null;
            if (mods.Count == 0) return skip;
            try
            {
                if (EscapeHeld()) { safe = true; Notice = "Mods are off this time, because Esc was held while the game started."; }
                else if (crash != null || phase != null)
                {
                    var suspect = crash ?? (phase.StartsWith("starting:") ? phase[9..] : null);
                    if (!mods.Any(m => m.Name.Equals(suspect, StringComparison.OrdinalIgnoreCase))) suspect = null;
                    var why = crash != null ? "The game crashed last time." : "The game didn't finish starting last time.";
                    Mods.Log($"{why} Suspect: {suspect ?? "unknown"}");
                    if (suspect != null)
                    {
                        int answer = Ask($"{why} The likely cause is the mod {suspect}.\n\nStart without {suspect} this time?\n\nYes: start without {suspect}\nNo: start with all mods\nCancel: start without any mods", true);
                        if (answer == Yes) { skip.Add(suspect); Notice = $"{suspect} is off this time, because the game crashed."; }
                        safe = answer == Cancel;
                    }
                    else
                    {
                        var changed = mods.Where(m => Good(m.Name).Hash != m.Hash).Select(m => m.Name).ToList();
                        var hint = changed.Count > 0 && changed.Count < mods.Count ? $"\n\nNew or changed since they last worked: {string.Join(", ", changed)}" : "";
                        safe = Ask($"{why} A mod may be the cause.{hint}\n\nStart without mods this time?", false) == Yes;
                    }
                    if (safe) Notice = "Mods are off this time, because the game didn't run well last time.";
                }
                else if (GameVersion != "" && State["AskedFor"] != GameVersion)
                {
                    var old = mods.Where(m => Good(m.Name) is var g && g.Hash == m.Hash && g.Game != GameVersion).ToList();
                    if (old.Count > 0)
                    {
                        safe = Ask($"The game was updated to {GameVersion}. These mods last worked with {Good(old[0].Name).Game}, and may not work now:\n\n{string.Join("\n", old.Select(m => m.Name))}\n\nStart with mods?", false) == No;
                        if (safe) Notice = "Mods are off this time, because the game was updated.";
                        else State["AskedFor"] = GameVersion;
                    }
                }
            }
            catch (Exception e) { Mods.Log("Could not ask about starting mods: " + e.Message); }      // then start as normal
            if (safe) Mods.Log("Safe mode: no mods are started.");
            else State["Phase"] = "loading";
            return skip;
        }

        /// <summary>A note of the mod being started, so that a crash right there can be blamed on it.</summary>
        public static IDisposable Starting(string name)
        {
            var before = State["Phase"];
            State["Phase"] = "starting:" + name;
            return new Done(() => State["Phase"] = before);
        }
        private sealed class Done : IDisposable { private readonly Action _a; public Done(Action a) => _a = a; public void Dispose() => _a(); }

        /// <summary>The game has been in its menu for a while: what runs now, works with this version.</summary>
        public static void Settled(Mods mods)
        {
            State["Phase"] = null;
            if (GameVersion == "") return;
            foreach (var (name, hash) in mods.Working()) State["Good." + name] = hash + "@" + GameVersion;
        }

        public static (string Hash, string Game) Good(string name) => State["Good." + name]?.Split('@') is { Length: 2 } g ? (g[0], g[1]) : ("", "");
        private const string NoCrash = "FirstLogMessageException";
        public static string LastCrash => State["LastCrash"] is { } c && !c.Contains(NoCrash) ? c : null;

        // ---- noticing a crash and a normal exit --------------------------------------------------

        public static void Watch(Mods mods)
        {
            _mods = mods;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandled;
            try { Patch(); }
            catch (Exception e) { Mods.Log("Crashes are only partly noticed: " + e.Message); }
        }

        private static void OnUnhandled(object _, UnhandledExceptionEventArgs e) => Crashed(e.ExceptionObject as Exception);

        public static void Unwatch()
        {
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandled;
            if (!Handover.Leaving) State["Phase"] = null;       // a normal end
            try { Unpatch(); } catch (Exception e) { Mods.Log("Crash watch: " + e.Message); }
        }
        private static void Unpatch() => new Harmony("perihelion.recovery").UnpatchAll("perihelion.recovery");

        private static void Patch()     // apart, because it needs the Harmony library
        {
            var harmony = new Harmony("perihelion.recovery");
            var crash = Type.GetType("Keen.VRage.Core.Platform.CrashReporting.CrashHandler, VRage.Core")?.GetMethod("HandlePrimaryException", BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            var exit = Type.GetType("Keen.VRage.Core.VRageCore, VRage.Core")?.GetMethod("Exit", Type.EmptyTypes);
            if (crash != null) harmony.Patch(crash, prefix: new HarmonyMethod(typeof(Recovery), nameof(OnCrash)) { priority = Priority.First });
            if (exit != null) harmony.Patch(exit, prefix: new HarmonyMethod(typeof(Recovery), nameof(OnExit)) { priority = Priority.First });
        }

        private static void OnCrash(Exception __0) => Crashed(__0);
        private static void OnExit() => State["Phase"] = null;      // closed by the player, however early

        public static void Crashed(Exception e)
        {
            try
            {
                // When it closes, the game reports the first warning of the session the same way as a crash.
                if (e == null || e.GetType().Name == NoCrash) return;
                var culprit = Culprit(e);
                Mods.Log($"CRASH{(culprit == null ? "" : ", probably " + culprit)}: {e}");
                State["LastCrash"] = $"{DateTime.Now:yyyy-MM-dd HH:mm}, {(culprit == null ? "no mod in the trace" : "probably " + culprit)}: {e.GetType().Name}: {e.Message}";
                // The game can crash by itself too. Only ask about mods when one was involved.
                if (culprit != null) State["Crash"] = culprit;
            }
            catch { }
        }

        /// <summary>The first mod in the crash's trace.</summary>
        private static string Culprit(Exception e)
        {
            var running = _mods.All.Where(m => m.Instance != null && m.FromPulsar == null).ToList();
            for (var x = e; x != null; x = x.InnerException)
                foreach (var frame in new StackTrace(x, false).GetFrames())
                    if (frame.GetMethod()?.DeclaringType?.Assembly.GetName().Name is { } a && running.FirstOrDefault(m => a.Equals(m.Name, StringComparison.OrdinalIgnoreCase)) is { } mod) return mod.Name;
            return null;
        }
    }
}
