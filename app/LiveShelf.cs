// Live Top Shelf data, no API keys needed:
//   - Cinemeta (Stremio's public catalog): top movies and series with IMDb rating, background and poster.
//   - Apple Marketing Tools RSS: most played albums for the TV's country, for music apps.
// Idea from APL Launcher's liveshelf.js: answers are cached on disk for 6 h, an offline TV keeps the last answer,
// anything that fails is skipped and the caller falls back to the plain wallpaper.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

sealed class LiveEntry
{
    public string Title, Sub, Image;
}

static class LiveShelf
{
    static readonly TimeSpan Ttl = TimeSpan.FromHours(6);

    public static string Region(string cultureName)
    {
        var p = (cultureName ?? "").Split('-');
        return p.Length > 1 && p[1].Length == 2 ? p[1].ToLowerInvariant() : "us";
    }

    // Returns up to 'max' entries for a kind ("movie", "series" or "music"); empty when nothing could be read.
    public static async Task<List<LiveEntry>> Get(HttpClient http, string dir, string kind, string cultureName, int max = 12, Action<string, object> log = null)
    {
        string url = kind == "music"
            ? "https://rss.applemarketingtools.com/api/v2/" + Region(cultureName) + "/music/most-played/25/albums.json"
            : "https://v3-cinemeta.strem.io/catalog/" + kind + "/top.json";
        string file = Path.Combine(dir, "live-" + kind + ".json");
        string json = null;
        try
        {
            if (File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < Ttl) json = File.ReadAllText(file);
            if (json == null)
            {
                try
                {
                    json = await http.GetStringAsync(url);
                    LauncherLogic.WriteJsonAtomic(file, json);
                }
                catch (Exception ex)
                {
                    log?.Invoke("liveshelf-fetch-error", new { kind, ex.Message });
                    if (kind == "music" && Region(cultureName) != "us")      // not every country has the feed
                        try { json = await http.GetStringAsync("https://rss.applemarketingtools.com/api/v2/us/music/most-played/25/albums.json"); LauncherLogic.WriteJsonAtomic(file, json); } catch (Exception ex2) { log?.Invoke("liveshelf-fallback-error", new { kind, ex2.Message }); }
                    if (json == null && File.Exists(file)) json = File.ReadAllText(file);      // offline: last answer
                }
            }
            return json == null ? new List<LiveEntry>() : Parse(kind, json, max);
        }
        catch (Exception ex) { log?.Invoke("liveshelf-error", new { kind, ex.Message }); return new List<LiveEntry>(); }
    }

    static List<LiveEntry> Parse(string kind, string json, int max)
    {
        var list = new List<LiveEntry>();
        using (var doc = JsonDocument.Parse(json))
        {
            var r = doc.RootElement;
            if (kind == "music")
            {
                if (!r.TryGetProperty("feed", out var feed) || !feed.TryGetProperty("results", out var res)) return list;
                foreach (var a in res.EnumerateArray())
                {
                    string art = Str(a, "artworkUrl100");
                    if (string.IsNullOrEmpty(art)) continue;
                    list.Add(new LiveEntry { Title = Str(a, "name"), Sub = Str(a, "artistName"), Image = art.Replace("100x100bb", "1200x1200bb") });
                    if (list.Count >= max) break;
                }
                return list;
            }
            if (!r.TryGetProperty("metas", out var metas)) return list;
            foreach (var m in metas.EnumerateArray())
            {
                string id = Str(m, "imdb_id") ?? Str(m, "id");
                string bg = Str(m, "background");
                if (string.IsNullOrEmpty(bg) && !string.IsNullOrEmpty(id)) bg = "https://images.metahub.space/background/medium/" + id + "/img";
                if (string.IsNullOrEmpty(bg)) continue;
                var bits = new List<string>();
                string rating = Str(m, "imdbRating");
                if (!string.IsNullOrEmpty(rating)) bits.Add("★ " + rating);
                string year = Str(m, "year") ?? Str(m, "releaseInfo");
                if (!string.IsNullOrEmpty(year)) bits.Add(year);
                if (m.TryGetProperty("genre", out var g) && g.ValueKind == JsonValueKind.Array)
                    bits.AddRange(g.EnumerateArray().Select(x => x.GetString()).Where(x => !string.IsNullOrEmpty(x)).Take(2));
                list.Add(new LiveEntry { Title = Str(m, "name"), Sub = string.Join("  ·  ", bits), Image = bg });
                if (list.Count >= max) break;
            }
        }
        return list;
    }

    static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // Downloads an image to the cache folder once; returns the local path or null.
    public static async Task<string> Image(HttpClient http, string dir, string url)
    {
        string path = Path.Combine(dir, "live-" + Hash(url) + ".jpg");
        try
        {
            if (File.Exists(path)) return path;
            var bytes = await http.GetByteArrayAsync(url);
            LauncherLogic.WriteBytesAtomic(path, bytes);
            return path;
        }
        catch { return null; }
    }

    static string Hash(string s) { using (var sha = SHA1.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", ""); }
}
