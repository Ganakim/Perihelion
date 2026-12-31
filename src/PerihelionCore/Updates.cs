using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Perihelion
{
    /// <summary>
    /// Asks GitHub for the latest release of each mod that names its page, and tells. Only Perihelion
    /// itself can also be downloaded from here, from its own page and when the player presses the button.
    /// </summary>
    public static class Updates
    {
        private static readonly Regex Page = new(@"^[A-Za-z0-9-]{1,39}/[A-Za-z0-9_-][A-Za-z0-9_.-]{0,99}$");
        public static bool GoodPage(string page) => page != null && Page.IsMatch(page);

        /// <summary>Set when there is a newer Perihelion.</summary>
        public static string Own;
        public static readonly string OwnPage = Mods.About(typeof(Updates).Assembly, "GitHub").FirstOrDefault(GoodPage);

        public static async Task<int> Check(Mods mods)
        {
            using var web = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 1 << 20 };
            web.DefaultRequestHeaders.UserAgent.ParseAdd("Perihelion");
            int found = 0;
            foreach (var mod in mods.All.Where(m => m.GitHub != null && m.FromPulsar == null).ToList())
            {
                mod.NewVersion = await Latest(web, mod.GitHub, mod.Version);
                if (mod.NewVersion != null) found++;
            }
            if (OwnPage != null) Own = await Latest(web, OwnPage, typeof(Updates).Assembly.GetName().Version?.ToString(3));
            return found;
        }

        private static async Task<string> Latest(HttpClient web, string page, string mine)
        {
            try
            {
                using var answer = await web.GetAsync($"https://api.github.com/repos/{page}/releases/latest");
                if (!answer.IsSuccessStatusCode) { Mods.Log($"Update check for {page}: {(int)answer.StatusCode}"); return null; }
                using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
                return Newer(json.RootElement.GetProperty("tag_name").GetString(), mine);
            }
            catch (Exception e) { Mods.Log($"Update check for {page}: {e.Message}"); return null; }
        }

        /// <summary>The version in a release tag such as "v1.2" when it is higher than mine, or null.</summary>
        public static string Newer(string tag, string mine)
        {
            var m = Regex.Match(tag ?? "", @"\d+(\.\d+){1,3}");
            return m.Success && Mods.Parse(m.Value) is { } there && Mods.Parse(mine) is { } here && there > here ? m.Value : null;
        }

        /// <summary>The core's file in a release: its address, and its SHA-256 as GitHub worked it out.</summary>
        public static (string Url, string Sum, long Size)? CoreIn(JsonElement release)
        {
            if (!release.TryGetProperty("assets", out var assets)) return null;
            foreach (var a in assets.EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != Mods.Core + ".dll") continue;
                var sum = a.TryGetProperty("digest", out var d) ? d.GetString() : null;
                var url = a.GetProperty("browser_download_url").GetString();
                if (sum?.StartsWith("sha256:") != true || url?.StartsWith($"https://github.com/{OwnPage}/releases/download/", StringComparison.OrdinalIgnoreCase) != true) return null;
                return (url, sum[7..], a.GetProperty("size").GetInt64());
            }
            return null;
        }

        /// <summary>Is this the file GitHub described, and a newer core than mine? Returns what is wrong, or null.</summary>
        public static string Wrong(byte[] data, string sum, string mine)
        {
            if (!Convert.ToHexString(SHA256.HashData(data)).Equals(sum, StringComparison.OrdinalIgnoreCase)) return "The download arrived damaged.";
            var temp = Path.GetTempFileName();
            try
            {
                File.WriteAllBytes(temp, data);
                var name = AssemblyName.GetAssemblyName(temp);
                if (name.Name != Mods.Core) return "The file on the page isn't Perihelion's.";
                return Newer(name.Version?.ToString(3), mine) == null ? "The file on the page isn't newer than yours." : null;
            }
            catch (BadImageFormatException) { return "The file on the page isn't a mod file."; }
            finally { try { File.Delete(temp); } catch { } }
        }

        /// <summary>Downloads the newest core and puts it in the mods folder. The caller reloads. Throws with a readable reason.</summary>
        public static async Task Download(string folder)
        {
            var mine = typeof(Updates).Assembly.GetName().Version?.ToString(3);
            using var web = new HttpClient { Timeout = TimeSpan.FromSeconds(60), MaxResponseContentBufferSize = Transfer.MaxFile };
            web.DefaultRequestHeaders.UserAgent.ParseAdd("Perihelion");
            using var json = JsonDocument.Parse(await web.GetStringAsync($"https://api.github.com/repos/{OwnPage}/releases/latest"));
            var file = CoreIn(json.RootElement) ?? throw new InvalidDataException("The release doesn't have the file yet.");
            if (file.Size > Transfer.MaxFile) throw new InvalidDataException("The file is too big.");
            var data = await web.GetByteArrayAsync(file.Url);
            if (Wrong(data, file.Sum, mine) is { } wrong) throw new InvalidDataException(wrong);
            Transfer.Install(folder, new Dictionary<string, byte[]> { [Mods.Core] = data }, _ => mine);
        }

        public static void Open(string page)
        {
            if (GoodPage(page)) Process.Start(new ProcessStartInfo($"https://github.com/{page}/releases/latest") { UseShellExecute = true })?.Dispose();
        }
    }
}
