using System;
using System.IO;
using System.Linq;
using System.Text;

namespace Perihelion
{
    /// <summary>What someone helping with a problem needs to see, without the player's Windows name.</summary>
    public static class Report
    {
        public static string Write(Mods mods)
        {
            var s = new StringBuilder();
            s.AppendLine($"Perihelion {typeof(Report).Assembly.GetName().Version?.ToString(3)}{(PulsarMods.Present ? " under Pulsar" : "")}, game {(Recovery.GameVersion == "" ? "unknown" : Recovery.GameVersion)}, {Environment.OSVersion.VersionString}");
            if (Recovery.Notice != "") s.AppendLine(Recovery.Notice);
            s.AppendLine($"Last crash: {Recovery.LastCrash ?? "none noticed"}").AppendLine().AppendLine("Mods:");
            foreach (var m in mods.All.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
                s.AppendLine($"- {m.Name} {m.Version} {(m.FromPulsar != null ? "(Pulsar)" : m.Off ? "off" : m.Running ? "running" : "NOT RUNNING")}{(m.Status == "" ? "" : ": " + m.Status)}");
            s.AppendLine().AppendLine("Log:");
            try
            {
                using var f = new FileStream(Path.Combine(Mods.Data, "Perihelion.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                foreach (var line in new StreamReader(f).ReadToEnd().Split('\n').TakeLast(150)) s.AppendLine(line.TrimEnd('\r'));
            }
            catch (IOException e) { s.AppendLine(e.Message); }
            return Clean(s.ToString(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }

        public static string Clean(string text, string home) => string.IsNullOrEmpty(home) ? text : text.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }
}
