using System;
using System.Collections.Generic;
using System.Linq;

namespace Perihelion
{
    /// <summary>
    /// What one PerihelionCore.dll leaves for the next when it is replaced while playing. The two may
    /// differ, so only plain values and the game's own objects are passed, by name.
    /// </summary>
    public sealed class Handover
    {
        private const string Key = "Perihelion.Handover";
        public bool SafeMode;
        public string Notice = "";
        public HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Libraries = new();
        public List<Mod> Kept = new();
        /// <summary>The open options screen and the main menu, if any.</summary>
        public object Screen, Menu;

        /// <summary>Set while this loader was started by such a replacement.</summary>
        public static readonly Handover Now = Take();
        /// <summary>This loader is being replaced.</summary>
        public static bool Leaving { get; private set; }

        private static Handover Take()
        {
            if (AppDomain.CurrentDomain.GetData(Key) is not Dictionary<string, object> d) return null;
            AppDomain.CurrentDomain.SetData(Key, null);
            var h = new Handover();
            try
            {
                h.SafeMode = d.GetValueOrDefault("SafeMode") is true;
                h.Notice = d.GetValueOrDefault("Notice") as string ?? "";
                foreach (var s in d.GetValueOrDefault("Skip") as string[] ?? Array.Empty<string>()) h.Skip.Add(s);
                h.Libraries = d.GetValueOrDefault("Libraries") as Dictionary<string, string> ?? h.Libraries;
                h.Screen = d.GetValueOrDefault("Screen");
                h.Menu = d.GetValueOrDefault("Menu");
                foreach (var m in d.GetValueOrDefault("Kept") as Dictionary<string, object>[] ?? Array.Empty<Dictionary<string, object>>())
                {
                    if (m.GetValueOrDefault("Instance") is not { } instance) continue;
                    var code = instance.GetType().Assembly;
                    h.Kept.Add(new Mod
                    {
                        Name = m["Name"] as string, Title = m["Title"] as string, Hash = m["Hash"] as string, Off = m.GetValueOrDefault("Off") is true, Status = m.GetValueOrDefault("Status") as string ?? "",
                        Instance = instance, Main = code, Version = code.GetName().Version?.ToString(3), GitHub = Mods.About(code, "GitHub").FirstOrDefault(Updates.GoodPage),
                    });
                }
            }
            catch (Exception e) { Mods.Log("Taking over from the old Perihelion: " + e.Message); }
            return h;
        }

        public static void Leave(Mods mods, Dictionary<string, string> libraries, HashSet<string> skip)
        {
            Leaving = true;
            AppDomain.CurrentDomain.SetData(Key, new Dictionary<string, object>
            {
                ["SafeMode"] = mods.SafeMode, ["Notice"] = Recovery.Notice, ["Skip"] = skip.ToArray(), ["Libraries"] = new Dictionary<string, string>(libraries),
                ["Kept"] = mods.All.Where(m => m.FromPulsar == null && m.Instance != null && !m.CanSwap && m.Hash != null)
                    .Select(m => new Dictionary<string, object> { ["Name"] = m.Name, ["Title"] = m.Title, ["Hash"] = m.Hash, ["Off"] = m.Off, ["Status"] = m.Status, ["Instance"] = m.Instance }).ToArray(),
            });
        }

        public static void Add(string name, object value) { if (AppDomain.CurrentDomain.GetData(Key) is Dictionary<string, object> d) d[name] = value; }
        public static void Clear() { Leaving = false; AppDomain.CurrentDomain.SetData(Key, null); }
    }
}
