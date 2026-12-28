using System;
using System.Collections.Generic;
using System.Linq;

namespace Perihelion
{
    /// <summary>The note a host leaves on Steam for the players in the world, as plain text. No game code.</summary>
    public static class Note
    {
        public const int MaxValue = 255, MaxParts = 6;      // Steam: 256 bytes per value

        public static string Safe(string s) => new((s ?? "").Where(c => c >= ' ' && c < 127 && c != '|' && c != ';' && c != ':').ToArray());
        public static string Short(string hash) => hash == null ? "" : hash[(hash.IndexOf(':') + 1)..].PadLeft(6, '0')[^6..];

        /// <summary>"Name:1.2.3:abc123;Name:..." cut into values that Steam accepts.</summary>
        public static List<string> Write(IEnumerable<(string Name, string Version, string Hash)> mods)
        {
            var parts = new List<string>();
            var now = "";
            foreach (var m in mods)
            {
                var one = $"{Safe(m.Name)}:{Safe(m.Version)}:{Short(m.Hash)};";
                if (one.Length > MaxValue) continue;
                if (now.Length + one.Length > MaxValue) { parts.Add(now); now = ""; }
                now += one;
            }
            if (now != "") parts.Add(now);
            return parts.Take(MaxParts).ToList();
        }

        public static List<(string Name, string Version, string Hash)> Read(IEnumerable<string> parts) =>
            string.Concat(parts).Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':')).Where(x => x.Length == 3).Select(x => (x[0], x[1], x[2])).ToList();

        /// <summary>Perihelion itself only ever goes forward: Perihelion.dll would put a newer one back anyway.</summary>
        private static bool NotNewer(string name, string host, string mine) =>
            name.Equals(Mods.Core, StringComparison.OrdinalIgnoreCase) && Version.TryParse(host, out var h) && Version.TryParse(mine, out var m) && h <= m;

        /// <summary>What "Sync mods" would do here: newer, older and missing mods. Switched-off ones stay off.</summary>
        public static List<(string Name, string Text)> Plan(IEnumerable<(string Name, string Version, string Hash)> host, IReadOnlyCollection<(string Name, string Title, string Version, string Hash)> mine, Func<string, bool> switchedOff)
        {
            var result = new List<(string, string)>();
            foreach (var h in host)
            {
                if (!Transfer.GoodName(h.Name) || switchedOff(h.Name)) continue;
                var m = mine.FirstOrDefault(x => x.Name.Equals(h.Name, StringComparison.OrdinalIgnoreCase));
                if (m.Name == null) result.Add((h.Name, $"{h.Name} {h.Version}: new"));
                else if (Short(m.Hash) != h.Hash && !NotNewer(h.Name, h.Version, m.Version)) result.Add((h.Name, $"{m.Title}: {m.Version} to {h.Version}"));
            }
            return result;
        }

        /// <summary>Mods that both have, but not the same file.</summary>
        public static List<string> Differences(IEnumerable<(string Name, string Version, string Hash)> host, IEnumerable<(string Name, string Title, string Version, string Hash)> mine)
        {
            var result = new List<string>();
            var theirs = host.GroupBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var m in mine)
            {
                if (!theirs.TryGetValue(Safe(m.Name), out var h) || h.Hash == Short(m.Hash) || NotNewer(m.Name, h.Version, m.Version)) continue;
                result.Add(h.Version == Safe(m.Version) ? $"{m.Title}: both {h.Version}, but not the same file" : $"{m.Title}: host has {h.Version}, you have {m.Version}");
            }
            return result;
        }
    }
}
