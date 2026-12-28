using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Perihelion
{
    /// <summary>
    /// The public list of mods: catalog.json in Perihelion's GitHub project. It holds only names,
    /// descriptions and links. Perihelion never downloads a mod; it opens the mod's own page.
    /// </summary>
    public static class Catalog
    {
        private const string Address = "https://raw.githubusercontent.com/Ganakim/Perihelion/main/catalog.json";
        private static readonly Regex Page = new(@"^https://(github\.com/[A-Za-z0-9-]{1,39}/[A-Za-z0-9_-][A-Za-z0-9_.-]{0,99}|www\.nexusmods\.com/spaceengineers2/mods/[0-9]{1,9})/?$");
        public sealed record Entry(string Name, string Title, string Author, string About, string Page, string Tags);

        public static async Task<List<Entry>> Get()
        {
            using var web = new HttpClient { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 4 << 20 };
            web.DefaultRequestHeaders.UserAgent.ParseAdd("Perihelion");
            return Read(await web.GetStringAsync(Address));
        }

        public static bool GoodPage(string page) => page != null && Page.IsMatch(page);

        /// <summary>Entries that are incomplete or link anywhere else are left out.</summary>
        public static List<Entry> Read(string text)
        {
            var result = new List<Entry>();
            using var json = JsonDocument.Parse(text);
            foreach (var m in json.RootElement.GetProperty("mods").EnumerateArray().Take(5000))
            {
                if (m.ValueKind != JsonValueKind.Object) continue;
                string Get(string key, int most) => m.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? Clean(v.GetString(), most) : "";
                var tags = m.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array
                    ? string.Join(" ", t.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Take(10).Select(x => Clean(x.GetString(), 30))) : "";
                var e = new Entry(Get("name", 60), Get("title", 80), Get("author", 60), Get("about", 300), Get("page", 200), tags);
                if (Transfer.GoodName(e.Name) && e.Title != "" && GoodPage(e.Page)) result.Add(e);
            }
            return result;
        }

        private static string Clean(string s, int most) => new(s.Where(c => !char.IsControl(c)).Take(most).ToArray());

        /// <summary>Every word has to appear somewhere; matches in the title come first.</summary>
        public static List<Entry> Search(IEnumerable<Entry> all, string words)
        {
            var w = (words ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            bool In(string text, string word) => text.Contains(word, StringComparison.OrdinalIgnoreCase);
            return all.Where(e => w.All(x => In(e.Title, x) || In(e.Name, x) || In(e.Author, x) || In(e.About, x) || In(e.Tags, x)))
                .OrderByDescending(e => w.Count(x => In(e.Title, x) || In(e.Name, x))).ThenBy(e => e.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static void Open(Entry e)
        {
            if (GoodPage(e.Page)) Process.Start(new ProcessStartInfo(e.Page) { UseShellExecute = true })?.Dispose();
        }
    }
}
