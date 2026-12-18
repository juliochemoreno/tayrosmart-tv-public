using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

// Optional link to Vetro (github.com/andrearicci93/vetro), the root service that runs on the same TV. Vetro answers
// http://127.0.0.1:8099 without pairing for a request made from the TV itself that carries no Origin header
// (service/auth.js, tvApp/selfTv); HttpClient sends none. Every call is optional: when Vetro is not installed, not
// running or slow, the call returns null/false within its timeout and the launcher keeps working without it.
// No Tizen dependency: tests/TayroSmartTV.Tests compiles this file by link.

internal sealed class VetroStatus
{
    public long AvailableMb, TotalMb, SwapUsedMb;
    public int? TempC;
    public double UptimeSeconds;
    public List<VetroApp> Apps = new List<VetroApp>();
}

internal sealed class VetroApp
{
    public string AppId;
    public long RssMb;
}

internal sealed class VetroPrivacy
{
    public bool Enabled, Applied;
    public int Domains;
    // On and actually in force on the TV.
    public bool Active => Enabled && Applied;
}

// A tile's own name and/or picture, set by the owner in Vetro.
internal sealed class VetroLook
{
    public string Name, Picture;   // Picture: the file's path on the TV
    public bool Glyph;             // the picture is one of Vetro's library icons: a white shape on nothing, to be drawn inset on a colour
}

// A Control center card of a Vetro plugin (Shard), as the service answers it.
internal sealed class VetroCardRow { public string Id, Label, State; public bool Active; }
internal sealed class VetroCard
{
    public string Status, Note, Result;
    public bool Choosable;
    public List<VetroCardRow> Rows = new List<VetroCardRow>();
    public bool Ok => Status == "ok";
}

// The launcher settings of Vetro that this launcher follows too.
internal sealed class VetroSettings
{
    public bool NoMotion;                                         // "Reduce motion"
    public string Clock;                                          // "12", "24" or null (off / not set)
    public string AppStore = "tvstore";                           // "tvstore" or "samsung"
    public HashSet<string> AllAppsHidden = new HashSet<string>(); // app ids hidden from All apps
    // The Control center's cards, in order: "tasks", "audio", "picture", "sleep" or "shard:<id>", each with the name to show (a Shard's own).
    public List<(string key, string label)> Cards = new List<(string, string)>();
}

internal sealed class VetroInput
{
    public string Label, AppId;
    public int? Source;   // the TV's source number (0 antenna/cable, 14 an HDMI port...); null for USB and the like
}

internal static class VetroParse
{
    const long Mb = 1024 * 1024;

    // GET /monitor. Apps: processes with an app id (kernel threads have none), summed per app because one app can
    // run several processes, largest first.
    public static VetroStatus Monitor(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("memory", out var mem) || mem.ValueKind != JsonValueKind.Object) return null;
            var s = new VetroStatus
            {
                AvailableMb = Long(mem, "availableBytes") / Mb,
                TotalMb = Long(mem, "totalBytes") / Mb,
                SwapUsedMb = Math.Max(0, Long(mem, "swapTotalBytes") - Long(mem, "swapFreeBytes")) / Mb,
            };
            if (root.TryGetProperty("telemetry", out var tel) && tel.ValueKind == JsonValueKind.Object)
            {
                if (tel.TryGetProperty("soctemp_c", out var t) && t.ValueKind == JsonValueKind.Number) s.TempC = (int)Math.Round(t.GetDouble());
                if (tel.TryGetProperty("uptime_s", out var u) && u.ValueKind == JsonValueKind.Number) s.UptimeSeconds = u.GetDouble();
            }
            if (root.TryGetProperty("processes", out var procs) && procs.ValueKind == JsonValueKind.Array)
            {
                var byApp = new Dictionary<string, long>();
                foreach (var p in procs.EnumerateArray())
                {
                    if (p.ValueKind != JsonValueKind.Object) continue;
                    if (p.TryGetProperty("kernel", out var k) && k.ValueKind == JsonValueKind.True) continue;
                    var id = Str(p, "appId");
                    if (string.IsNullOrEmpty(id)) continue;
                    byApp[id] = (byApp.TryGetValue(id, out var sum) ? sum : 0) + Long(p, "rssBytes");
                }
                s.Apps = byApp.Select(kv => new VetroApp { AppId = kv.Key, RssMb = kv.Value / Mb })
                    .OrderByDescending(a => a.RssMb).ThenBy(a => a.AppId, StringComparer.Ordinal).ToList();
            }
            return s;
        }
        catch (JsonException) { return null; }
    }

    // GET /dns: the local DNS filter.
    public static VetroPrivacy Privacy(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("domains", out var d) || d.ValueKind != JsonValueKind.Array) return null;
            return new VetroPrivacy { Enabled = Bool(root, "enabled"), Applied = Bool(root, "applied"), Domains = d.GetArrayLength() };
        }
        catch (JsonException) { return null; }
    }

    // Vetro's launcher state file: "looks" maps a row key ("app:<id>", "source:<n>", "live:<x>", "tile:<id>") to {name} and/or
    // {picture: <12 hex>}. The picture's file is named after the key and that hash (Vetro's dock-catalog.js, pictureName).
    public const string LookPictureDir = "/opt/usr/home/owner/share/";
    static readonly System.Text.RegularExpressions.Regex LookKeyRe = new System.Text.RegularExpressions.Regex("^[a-z]+:[A-Za-z0-9_.-]{1,120}$");
    static readonly System.Text.RegularExpressions.Regex LookHashRe = new System.Text.RegularExpressions.Regex("^[0-9a-f]{12}$");

    public static Dictionary<string, VetroLook> Looks(string json)
    {
        var looks = new Dictionary<string, VetroLook>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("looks", out var obj) || obj.ValueKind != JsonValueKind.Object) return looks;
            var icons = Icons(root);
            foreach (var p in obj.EnumerateObject())
            {
                if (!LookKeyRe.IsMatch(p.Name) || p.Value.ValueKind != JsonValueKind.Object) continue;
                var name = Str(p.Value, "name")?.Trim(); var hash = Str(p.Value, "picture");
                var look = new VetroLook
                {
                    Name = string.IsNullOrEmpty(name) ? null : name,
                    Picture = hash == null || !LookHashRe.IsMatch(hash) ? null
                        : icons.TryGetValue(p.Name, out var icon) && icon.StartsWith(LookPictureDir, StringComparison.Ordinal) && icon.EndsWith("-" + hash + ".png", StringComparison.Ordinal) ? icon
                        : LookPictureDir + "vetro-icon-" + p.Name.Replace(':', '_') + "-" + hash + ".png"
                };
                look.Glyph = look.Picture != null && !string.IsNullOrEmpty(Str(p.Value, "library"));
                if (look.Name != null || look.Picture != null) looks[p.Name] = look;
            }
        }
        catch (JsonException) { }
        return looks;
    }

    // The picture each tile shows, as Vetro gives it in GET /dock ("entries" and "allApps": {"key":"app:<id>","icon":"/path"}).
    static Dictionary<string, string> Icons(JsonElement root)
    {
        var icons = new Dictionary<string, string>();
        foreach (var name in new[] { "entries", "allApps" })
            if (root.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var e in arr.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object) continue;
                    var key = Str(e, "key"); var icon = Str(e, "icon");
                    if (key != null && icon != null && !icons.ContainsKey(key)) icons[key] = icon;
                }
        return icons;
    }

    // The settings. Anything missing or odd reads as "not set".
    public static VetroSettings Settings(string json)
    {
        var s = new VetroSettings();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return s;
            s.NoMotion = root.TryGetProperty("noMotion", out var nm) && nm.ValueKind == JsonValueKind.True;
            var clock = Str(root, "clock"); s.Clock = clock == "12" || clock == "24" ? clock : null;
            s.AppStore = Str(root, "appStore") == "samsung" ? "samsung" : "tvstore";
            s.Cards = Cards(root);
            if (root.TryGetProperty("allAppsHidden", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var e in arr.EnumerateArray())
                {
                    // A key ("app:<id>", Vetro's state file) or a tile with its key (GET /dock).
                    string k = e.ValueKind == JsonValueKind.String ? e.GetString() : e.ValueKind == JsonValueKind.Object ? Str(e, "key") : null;
                    if (k != null && LookKeyRe.IsMatch(k) && k.StartsWith("app:", StringComparison.Ordinal)) s.AllAppsHidden.Add(k.Substring(4));
                }
        }
        catch (JsonException) { }
        return s;
    }

    static readonly System.Text.RegularExpressions.Regex CardKeyRe = new System.Text.RegularExpressions.Regex("^(?:[a-z]{2,12}|shard:[a-z][a-z0-9-]{1,31})$");

    // The cards chosen in Vetro, in order: "cards" (an array of keys) is the choice. "shownCards" is what Vetro's own launcher was last
    // started with, so it goes stale while a custom launcher is on (seen 2026-12-17: "picture" chosen, not in it); it is the only place
    // with a Shard's name, and the whole answer for a state without "cards".
    public static List<(string key, string label)> Cards(JsonElement root)
    {
        var shown = ShownCards(Str(root, "shownCards"));
        if (!root.TryGetProperty("cards", out var arr) || arr.ValueKind != JsonValueKind.Array) return shown;
        // GET /dock names each Shard card in "cardShards" ({"shard:<id>":"<name>"}).
        var names = new Dictionary<string, string>();
        if (root.TryGetProperty("cardShards", out var cs) && cs.ValueKind == JsonValueKind.Object)
            foreach (var p in cs.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String) names[p.Name] = p.Value.GetString();
        var list = new List<(string, string)>();
        foreach (var e in arr.EnumerateArray())
        {
            string key = e.ValueKind == JsonValueKind.String ? e.GetString() : null;
            if (key == null || !CardKeyRe.IsMatch(key) || list.Any(c => c.Item1 == key)) continue;
            list.Add((key, names.TryGetValue(key, out var n) ? n : shown.FirstOrDefault(c => c.key == key).label));
        }
        return list;
    }

    // "shownCards":"tasks,audio,shard:match-alerts:Desporto": the cards in effect, a Shard's with its name, whose bytes outside
    // [A-Za-z0-9.-] are written =HH (Vetro's dock.js, hexLabel).
    public static List<(string key, string label)> ShownCards(string shown)
    {
        var list = new List<(string, string)>();
        foreach (var part in (shown ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string key = part, label = null;
            if (part.StartsWith("shard:", StringComparison.Ordinal))
            {
                int colon = part.IndexOf(':', 6);
                if (colon > 0) { key = part.Substring(0, colon); label = UnHex(part.Substring(colon + 1)); }
            }
            if (!CardKeyRe.IsMatch(key) || list.Any(c => c.Item1 == key)) continue;
            list.Add((key, string.IsNullOrWhiteSpace(label) ? null : label.Trim()));
        }
        return list;
    }

    static string UnHex(string s)
    {
        var bytes = new List<byte>();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '=' && i + 2 < s.Length + 0 && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2])) { bytes.Add(Convert.ToByte(s.Substring(i + 1, 2), 16)); i += 2; }
            else if (s[i] < 128) bytes.Add((byte)s[i]);
        }
        return System.Text.Encoding.UTF8.GetString(bytes.ToArray());
    }

    // GET /plugins/launcher/api/card: tab-separated lines (status, note, choosable, result, row <id> <label> <state> <active>).
    public static VetroCard Card(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var card = new VetroCard();
        foreach (var line in text.Split('\n'))
        {
            var f = line.TrimEnd('\r').Split('\t');
            if (f.Length < 2) continue;
            switch (f[0])
            {
                case "status": card.Status = f[1]; break;
                case "note": card.Note = f[1]; break;
                case "result": card.Result = f[1]; break;
                case "choosable": card.Choosable = f[1] == "1"; break;
                case "row":
                    if (f.Length >= 3 && RowIdRe.IsMatch(f[1]) && f[2].Length > 0 && card.Rows.Count < 12)
                        card.Rows.Add(new VetroCardRow { Id = f[1], Label = f[2], State = f.Length > 3 ? f[3] : "", Active = f.Length > 4 && f[4] == "1" });
                    break;
            }
        }
        return card.Status == null ? null : card;
    }
    public static readonly System.Text.RegularExpressions.Regex RowIdRe = new System.Text.RegularExpressions.Regex("^[A-Za-z0-9._-]{1,40}$");
    // Where Vetro serves a card (null: not one of its cards); select adds "&row=".
    public static string CardPath(string key, bool select)
    {
        if (key == "picture") return "/plugins/launcher/api/tv-card" + (select ? "-select" : "") + "?card=picture";
        if (key != null && key.StartsWith("shard:", StringComparison.Ordinal) && ShardIdRe.IsMatch(key.Substring(6)))
            return "/plugins/launcher/api/card" + (select ? "-select" : "") + "?plugin=" + key.Substring(6);
        return null;
    }

    public static readonly System.Text.RegularExpressions.Regex ShardIdRe = new System.Text.RegularExpressions.Regex("^[a-z][a-z0-9-]{1,31}$");

    // Vetro's row order as launcher keys (Vetro's state file: "row":{"order":["live:RF","app:<id>","source:14",...]}; GET /dock:
    // "entries" in order, each with its "key"): an app's id, liveKey
    // for the Live TV tile; inputs and custom tiles have no tile in this launcher's row and are left out.
    public static List<string> RowOrder(string json, string liveKey)
    {
        var order = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return order;
            var keys = new List<string>();
            if (root.TryGetProperty("row", out var row) && row.ValueKind == JsonValueKind.Object
                && row.TryGetProperty("order", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in arr.EnumerateArray()) if (e.ValueKind == JsonValueKind.String) keys.Add(e.GetString());
            }
            // GET /dock: the row as Vetro shows it. Only an order the owner made counts; Samsung's own one is not a choice.
            else if (root.TryGetProperty("rowCustomised", out var rc) && rc.ValueKind == JsonValueKind.True
                && root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in entries.EnumerateArray()) if (e.ValueKind == JsonValueKind.Object && Str(e, "key") is string k) keys.Add(k);
            }
            foreach (var k in keys)
            {
                if (!LookKeyRe.IsMatch(k)) continue;
                string key = k.StartsWith("app:", StringComparison.Ordinal) ? k.Substring(4) : k.StartsWith("live:", StringComparison.Ordinal) ? liveKey : null;
                if (key != null && !order.Contains(key)) order.Add(key);
            }
        }
        catch (JsonException) { }
        return order;
    }

    // The parts of GET /dock this launcher uses, kept on the TV so they hold while Vetro is stopped or starting: looks, cards,
    // the few settings, and of each tile only its key and picture. Null for anything but a JSON object. Reading its own output
    // gives the same text, so a fresh answer can be compared with the copy.
    public static string DockSubset(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                foreach (var name in new[] { "looks", "cards", "cardShards", "noMotion", "clock", "appStore", "rowCustomised" })
                    if (root.TryGetProperty(name, out var v)) { w.WritePropertyName(name); v.WriteTo(w); }
                foreach (var name in new[] { "entries", "allApps", "allAppsHidden" })
                {
                    if (!root.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
                    w.WriteStartArray(name);
                    foreach (var e in arr.EnumerateArray())
                    {
                        string key = e.ValueKind == JsonValueKind.Object ? Str(e, "key") : e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                        if (key == null) continue;
                        w.WriteStartObject();
                        w.WriteString("key", key);
                        string icon = e.ValueKind == JsonValueKind.Object && name != "allAppsHidden" ? Str(e, "icon") : null;
                        if (icon != null) w.WriteString("icon", icon);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }
        catch (JsonException) { return null; }
    }

    // GET /dock: the inputs Vetro found (only the connected ones when the owner chose so in Vetro), with the owner's names.
    public static List<VetroInput> Inputs(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("inputs", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
            var list = new List<VetroInput>();
            foreach (var e in arr.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                var label = Str(e, "label"); var appId = Str(e, "appId");
                if (string.IsNullOrEmpty(label) || string.IsNullOrEmpty(appId)) continue;
                int? source = e.TryGetProperty("source", out var src) && src.ValueKind == JsonValueKind.Number ? src.GetInt32() : (int?)null;
                list.Add(new VetroInput { Label = label, AppId = appId, Source = source });
            }
            return list;
        }
        catch (JsonException) { return null; }
    }

    // The launcher's Inputs popover lists external sources only: the antenna (source 0) has its own TV tab, and USB and
    // other non-source entries are not inputs. Names are the owner's own from Vetro ("HDMI 2 - PC").
    public static (string name, string port, int source)[] HdmiInputs(List<VetroInput> inputs) =>
        (inputs ?? new List<VetroInput>())
            .Where(i => i.Source is int n && n > 0 && i.AppId != null && i.AppId.StartsWith("source:", StringComparison.Ordinal))
            .Select(i => (i.Label, "", i.Source.Value)).ToArray();

    // Short texts for the Settings rows; the caller picks the language.
    public static string MemoryText(VetroStatus s, bool es) =>
        s == null ? null : es ? $"{s.AvailableMb} MB libres de {s.TotalMb} MB" : $"{s.AvailableMb} MB free of {s.TotalMb} MB";

    public static string AppsText(VetroStatus s, ISet<string> skip, int max, bool es)
    {
        if (s == null) return null;
        var apps = s.Apps.Where(a => skip == null || !skip.Contains(a.AppId)).Take(max).Select(a => ShortName(a.AppId) + " " + a.RssMb + " MB").ToList();
        return apps.Count == 0 ? (es ? "Ninguna" : "None") : string.Join(" · ", apps);
    }

    // "org.tizen.netflix-app" -> "netflix-app", "com.samsung.tv.cobalt-yt" -> "cobalt-yt": the last part of the id.
    public static string ShortName(string appId)
    {
        if (string.IsNullOrEmpty(appId)) return "";
        int dot = appId.LastIndexOf('.');
        return dot >= 0 && dot < appId.Length - 1 ? appId.Substring(dot + 1) : appId;
    }

    public static string PrivacyText(VetroPrivacy p, bool es) =>
        p == null ? null : !p.Active ? (es ? "Desactivada" : "Off")
        : es ? $"Activa · {p.Domains} dominios bloqueados" : $"On · {p.Domains} domains blocked";

    // POST /components/action: ok and verified by Vetro on the TV.
    // The apps a Shard has taken over (Vetro's /dock: "entries" and "allApps" with "shard": true), app id -> tile slug.
    // Vetro's own launcher opens those through POST api/open?slug=, so the Shard starts the app its way (Ad-free YouTube
    // starts Samsung's YouTube behind its proxy); opened directly, the app runs without the Shard.
    public static readonly Regex SlugRe = new Regex("^[a-z0-9][a-z0-9-]{0,63}$");
    public static Dictionary<string, string> ShardTiles(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var map = new Dictionary<string, string>();
            foreach (var name in new[] { "entries", "allApps" })
            {
                if (!root.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
                foreach (var e in arr.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("shard", out var sh) || sh.ValueKind != JsonValueKind.True) continue;
                    var slug = Str(e, "slug"); var appId = Str(e, "appId");
                    if (string.IsNullOrEmpty(appId) || slug == null || !SlugRe.IsMatch(slug)) continue;
                    map[appId] = slug;
                }
            }
            return map;
        }
        catch (JsonException) { return null; }
    }

    // The Ad-free YouTube Shard's status: its proxy address ("host:port") when the proxy is up and its set-up is ready.
    static readonly Regex ProxyRe = new Regex(@"^[0-9A-Za-z.\-]{1,64}:[0-9]{2,5}$");
    public static string YouTubeProxy(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Str(root, "proxy") != "up" || Str(root, "setup") != "ready") return null;
            var addr = Str(root, "proxyAddress");
            return addr != null && ProxyRe.IsMatch(addr) ? addr : null;
        }
        catch (JsonException) { return null; }
    }

    // The answer to api/open: {"ok":true} when Vetro took the launch.
    public static string Accepted(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True ? "ok" : null;
        }
        catch (JsonException) { return null; }
    }

    public static bool ActionDone(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return root.ValueKind == JsonValueKind.Object && Bool(root, "ok") && !(root.TryGetProperty("verified", out var v) && v.ValueKind == JsonValueKind.False);
        }
        catch (JsonException) { return false; }
    }

    static long Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
    static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

internal sealed class VetroClient
{
    public const string DefaultBase = "http://127.0.0.1:8099";
    static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(12);
    static readonly Regex AppIdRe = new Regex("^[A-Za-z0-9_.-]{1,120}$");

    readonly HttpClient http;
    readonly string baseUrl;
    readonly TimeSpan timeout;
    readonly TimeSpan monitorTtl;
    readonly Func<DateTime> now;
    VetroStatus lastMonitor;
    DateTime lastMonitorAt;

    // The launcher's own HttpClient is shared; each call has its own short timeout on top of the client's.
    public VetroClient(HttpClient http, string baseUrl = DefaultBase, TimeSpan? timeout = null, TimeSpan? monitorTtl = null, Func<DateTime> now = null)
    {
        this.http = http ?? throw new ArgumentNullException(nameof(http));
        this.baseUrl = (baseUrl ?? DefaultBase).TrimEnd('/');
        this.timeout = timeout ?? TimeSpan.FromSeconds(3);
        this.monitorTtl = monitorTtl ?? TimeSpan.FromSeconds(10);
        this.now = now ?? (() => DateTime.UtcNow);
    }

    // The last call reached Vetro (null before the first call). Lets the UI hide what needs Vetro.
    public bool? Available { get; private set; }
    public string LastError { get; private set; }

    // RAM, temperature and the apps in memory. Cached for monitorTtl: Vetro reads /proc for every call.
    public async Task<VetroStatus> Monitor(bool fresh = false)
    {
        if (!fresh && lastMonitor != null && now() - lastMonitorAt < monitorTtl) return lastMonitor;
        var s = await Get("/monitor", VetroParse.Monitor).ConfigureAwait(false);
        if (s != null) { lastMonitor = s; lastMonitorAt = now(); }
        return s;
    }

    public Task<VetroPrivacy> Privacy() => Get("/dns", VetroParse.Privacy);

    public Task<List<VetroInput>> Inputs() => Get("/dock", VetroParse.Inputs);

    // /dock is a large answer and slow while the TV is busy (right after our own cold start): a longer wait than usual.
    // GET /dock as it came: the Shards' tiles, the looks, the row order and the settings are all read from one answer.
    public Task<string> Dock() => Send(HttpMethod.Get, "/dock", null, text => text, TimeSpan.FromSeconds(8));

    public Task<string> YouTubeProxy() => Get("/plugins/youtube/api/status", VetroParse.YouTubeProxy);

    // Opens an app through the Shard that took its tile over. True: Vetro starts it (a moment later); false: open it directly.
    public async Task<bool> OpenShardTile(string slug)
    {
        if (slug == null || !VetroParse.SlugRe.IsMatch(slug)) return false;
        return await Send(HttpMethod.Post, "/plugins/launcher/api/open?slug=" + slug, "", VetroParse.Accepted).ConfigureAwait(false) != null;
    }

    // Closes an app that is running (Vetro's Stop now). The next Monitor() reads afresh.
    public async Task<bool> StopApp(string appId)
    {
        if (appId == null || !AppIdRe.IsMatch(appId)) return false;
        var body = JsonSerializer.Serialize(new Dictionary<string, string> { ["action"] = "stop", ["appId"] = appId });
        // Vetro closes the app and then checks that it is gone before it answers: seen taking more than 3 s on the TV.
        var done = await Send(HttpMethod.Post, "/components/action", body, VetroParse.ActionDone, StopTimeout).ConfigureAwait(false);
        lastMonitor = null;
        return done;
    }

    // A plugin's Control center card, and choosing one of its rows (the answer is the card as it is afterwards).
    // A card by its key in Vetro's list: "shard:<id>" is a Shard's, "picture" the TV's own, which Vetro's service reads and sets for us.
    public Task<VetroCard> Card(string key)
    {
        string path = VetroParse.CardPath(key, false);
        return path != null ? Send(HttpMethod.Get, path, null, VetroParse.Card) : Task.FromResult<VetroCard>(null);
    }
    public Task<VetroCard> CardSelect(string key, string rowId)
    {
        string path = VetroParse.CardPath(key, true);
        return path != null && rowId != null && VetroParse.RowIdRe.IsMatch(rowId)
            ? Send(HttpMethod.Post, path + "&row=" + Uri.EscapeDataString(rowId), "", VetroParse.Card, StopTimeout) : Task.FromResult<VetroCard>(null);
    }

    Task<T> Get<T>(string path, Func<string, T> parse) where T : class => Send(HttpMethod.Get, path, null, parse);

    async Task<T> Send<T>(HttpMethod method, string path, string jsonBody, Func<string, T> parse, TimeSpan? wait = null)
    {
        var timeout = wait ?? this.timeout;
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            using var req = new HttpRequestMessage(method, baseUrl + path);
            if (jsonBody != null) req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
            // WaitAsync as well as the token: a stuck connection that ignores the token still gives up on time.
            using var res = await http.SendAsync(req, cts.Token).WaitAsync(timeout).ConfigureAwait(false);
            var text = await res.Content.ReadAsStringAsync(cts.Token).WaitAsync(timeout).ConfigureAwait(false);
            Available = true;
            if (!res.IsSuccessStatusCode) { LastError = path + " answered " + (int)res.StatusCode; return default; }
            var value = parse(text);
            LastError = value == null ? path + ": unexpected answer" : null;
            return value;
        }
        catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException || e is TimeoutException)
        {
            Available = false;
            LastError = path + ": " + (e is HttpRequestException ? e.Message : "no answer in time");
            return default;
        }
    }
}
