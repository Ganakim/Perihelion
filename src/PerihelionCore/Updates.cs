using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Perihelion
{
    /// <summary>
    /// Asks GitHub for the latest release of each mod that names its page. It only tells; nothing is
    /// downloaded or installed.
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

        public static void Open(string page)
        {
            if (GoodPage(page)) Process.Start(new ProcessStartInfo($"https://github.com/{page}/releases/latest") { UseShellExecute = true })?.Dispose();
        }
    }
}
