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
    // Seconds since the sample before this one (Vetro's, whoever asked): the CPU figures cover that time. Null on the first.
    public double? IntervalSeconds;
    public List<VetroApp> Apps = new List<VetroApp>();
}

internal sealed class VetroApp
{
    public string AppId;
    public long RssMb;
    // Its processes' CPU since the previous sample, in percent of one core as Vetro and top count it (a busy app on two
    // cores reads 150). Null when Vetro had no earlier sample of them.
    public double? CpuPercent;
}

// What the TV shares, for a read-only summary (GET /privacy and GET /debloat). Null fields: the TV did not say.
internal sealed class VetroTvPrivacy
{
    public bool? HbbtvOff, AdIdPresent, TvPlusConsent;
    // Services Vetro's Debloater lists: the ones that recognise what is on screen, and the other ad and data services.
    public int RecognitionTotal, RecognitionOff, OtherTotal, OtherOff;
    public bool ServicesKnown;
}

internal sealed class VetroPrivacy
{
    public bool Enabled, Applied;
    public int Domains;
    // On and actually in force on the TV.
    public bool Active => Enabled && Applied;
}

// Vetro's extra performance mode (GET /performance): while on, Vetro closes apps left in the background for IdleMinutes,
// and never one that is playing sound.
internal sealed class VetroPerformance
{
    public bool On;
    public int IdleMinutes;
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
            if (root.TryGetProperty("intervalSeconds", out var iv) && iv.ValueKind == JsonValueKind.Number) s.IntervalSeconds = iv.GetDouble();
            if (root.TryGetProperty("processes", out var procs) && procs.ValueKind == JsonValueKind.Array)
            {
                var byApp = new Dictionary<string, long>();
                var cpuByApp = new Dictionary<string, double>();
                foreach (var p in procs.EnumerateArray())
                {
                    if (p.ValueKind != JsonValueKind.Object) continue;
                    if (p.TryGetProperty("kernel", out var k) && k.ValueKind == JsonValueKind.True) continue;
                    var id = Str(p, "appId");
                    if (string.IsNullOrEmpty(id)) continue;
                    byApp[id] = (byApp.TryGetValue(id, out var sum) ? sum : 0) + Long(p, "rssBytes");
                    if (p.TryGetProperty("cpuPercent", out var c) && c.ValueKind == JsonValueKind.Number)
                        cpuByApp[id] = (cpuByApp.TryGetValue(id, out var cs) ? cs : 0) + c.GetDouble();
                }
                s.Apps = byApp.Select(kv => new VetroApp { AppId = kv.Key, RssMb = kv.Value / Mb, CpuPercent = cpuByApp.TryGetValue(kv.Key, out var cpu) ? cpu : (double?)null })
                    .OrderByDescending(a => a.RssMb).ThenBy(a => a.AppId, StringComparer.Ordinal).ToList();
            }
            return s;
        }
        catch (JsonException) { return null; }
    }

    // The services that recognise what is on screen (ACR), by the names Vetro's Debloater and Quiet Tizen use for them.
    static readonly Regex RecognitionRe = new Regex(@"acr-service|^com\.samsung\.tv\.i?acr$|canalysis|contents-recognition|vision-data-recognition|nvision-analysis|screen-analysis");

    // GET /privacy: what the TV's settings say about HbbTV, the advertising id and TV Plus. Null when the answer is not
    // Vetro's privacy read.
    public static VetroTvPrivacy TvPrivacy(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("hbbtv", out var h) || h.ValueKind != JsonValueKind.Object) return null;
            return new VetroTvPrivacy
            {
                HbbtvOff = NullableBool(h, "off"),
                AdIdPresent = root.TryGetProperty("adId", out var ad) && ad.ValueKind == JsonValueKind.Object ? NullableBool(ad, "psidPresent") : null,
                TvPlusConsent = NullableBool(root, "tvPlusConsent"),
            };
        }
        catch (JsonException) { return null; }
    }

    // GET /debloat: the ad, recognition and data services Vetro can switch off, and whether each one is off. Adds the counts
    // to `into`; false when the answer is not that list.
    public static bool DebloatServices(string json, VetroTvPrivacy into)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("services", out var list) || list.ValueKind != JsonValueKind.Array) return false;
            foreach (var x in list.EnumerateArray())
            {
                if (x.ValueKind != JsonValueKind.Object) continue;
                string pkg = Str(x, "package") ?? "", app = Str(x, "app_id") ?? "";
                if (pkg.Length == 0 && app.Length == 0) continue;
                bool off = Bool(x, "disabled");
                if (RecognitionRe.IsMatch(pkg) || RecognitionRe.IsMatch(app)) { into.RecognitionTotal++; if (off) into.RecognitionOff++; }
                else { into.OtherTotal++; if (off) into.OtherOff++; }
            }
            into.ServicesKnown = true;
            return true;
        }
        catch (JsonException) { return false; }
    }

    // GET /dns: the local DNS filter.
    public static VetroPerformance Performance(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("on", out var on) || (on.ValueKind != JsonValueKind.True && on.ValueKind != JsonValueKind.False)) return null;
            int idle = root.TryGetProperty("idleMinutes", out var m) && m.ValueKind == JsonValueKind.Number && m.TryGetInt32(out int v) ? v : 0;
            return new VetroPerformance { On = on.GetBoolean(), IdleMinutes = idle };
        }
        catch (JsonException) { return null; }
    }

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
    // "entries" in order, each with its "key"): an app's id, liveKey for the Live TV tile, and an input's or a custom tile's own
    // key ("source:<n>", "tile:<id>").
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
                string key = k.StartsWith("app:", StringComparison.Ordinal) ? k.Substring(4) : k.StartsWith("live:", StringComparison.Ordinal) ? liveKey
                    : k.StartsWith("tile:", StringComparison.Ordinal) && TileIdRe.IsMatch(k.Substring(5)) ? k
                    : SourceKey(k) != null ? k : null;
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
                // Of the custom tiles only their ids and names: what they do (keys, apps, MQTT messages) stays in Vetro.
                if (root.TryGetProperty("tiles", out var tiles) && tiles.ValueKind == JsonValueKind.Array)
                {
                    w.WriteStartArray("tiles");
                    foreach (var t in tiles.EnumerateArray())
                    {
                        if (t.ValueKind != JsonValueKind.Object || !(Str(t, "id") is string id) || !(Str(t, "label") is string label)) continue;
                        w.WriteStartObject(); w.WriteString("id", id); w.WriteString("label", label); w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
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
                        // An input pinned to the row keeps its name: the tile shows it.
                        string label = name == "entries" && e.ValueKind == JsonValueKind.Object && SourceKey(key) != null ? Str(e, "label") : null;
                        if (label != null) w.WriteString("label", label);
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

    // A custom tile's id as Vetro makes it (dock-catalog.js TILE_ID): its name as a slug, numbered when two share it.
    public static readonly System.Text.RegularExpressions.Regex TileIdRe = new System.Text.RegularExpressions.Regex("^[a-z0-9-]{1,24}$");

    // GET /dock: Vetro's custom tiles (dashboard > Launcher > Tiles) that are in its row, in the row's order, with their names. A tile
    // taken out of Vetro's row stays in its All apps, so it is not one of these; one without a name or a valid id is never a tile.
    public static List<(string id, string label)> Tiles(string json)
    {
        var list = new List<(string id, string label)>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tiles", out var tiles) || tiles.ValueKind != JsonValueKind.Array
                || !root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array) return list;
            var names = new Dictionary<string, string>();
            foreach (var t in tiles.EnumerateArray())
            {
                if (t.ValueKind != JsonValueKind.Object) continue;
                string id = Str(t, "id"), label = Str(t, "label")?.Trim();
                if (id != null && TileIdRe.IsMatch(id) && !string.IsNullOrEmpty(label) && !names.ContainsKey(id)) names[id] = label;
            }
            foreach (var e in entries.EnumerateArray())
            {
                string key = e.ValueKind == JsonValueKind.Object ? Str(e, "key") : null;
                if (key == null || !key.StartsWith("tile:", StringComparison.Ordinal)) continue;
                string id = key.Substring(5);
                if (names.TryGetValue(id, out var label) && !list.Exists(t => t.id == id)) list.Add((id, label));
            }
        }
        catch (JsonException) { }
        return list;
    }

    // The TV's source number in an input's row key ("source:14" is 14), or null for any other key.
    static int? SourceKey(string key)
    {
        if (key == null || !key.StartsWith("source:", StringComparison.Ordinal) || key.Length > 12) return null;
        return int.TryParse(key.Substring(7), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : (int?)null;
    }

    // GET /dock: the inputs the owner pinned to Vetro's row (from its Sources page), in the row's order, with the names they have
    // there ("HDMI 2 - PC"). One without a name is left out.
    public static List<(int source, string label)> RowInputs(string json)
    {
        var list = new List<(int source, string label)>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array) return list;
            foreach (var e in entries.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object || !(SourceKey(Str(e, "key")) is int n)) continue;
                string label = Str(e, "label")?.Trim();
                if (!string.IsNullOrEmpty(label) && !list.Exists(i => i.source == n)) list.Add((n, label));
            }
        }
        catch (JsonException) { }
        return list;
    }

    // Vetro lists one "usb:<app>" line among its inputs when the app that opens USB drives (My Contents) is installed and not
    // turned off; null when it does not.
    public static string UsbApp(List<VetroInput> inputs)
    {
        var line = (inputs ?? new List<VetroInput>()).Find(i => i.AppId != null && i.AppId.StartsWith("usb:", StringComparison.Ordinal));
        string app = line?.AppId.Substring(4);
        return app != null && System.Text.RegularExpressions.Regex.IsMatch(app, "^[A-Za-z0-9_.-]{1,120}$") ? app : null;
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

    // "Off" when every recognition service Vetro lists is switched off, else how many are on; null when unknown.
    public static string RecognitionText(VetroTvPrivacy p, bool es)
    {
        if (p == null || !p.ServicesKnown) return null;
        if (p.RecognitionTotal == 0) return es ? "No hay en esta TV" : "None on this TV";
        int on = p.RecognitionTotal - p.RecognitionOff;
        if (on == 0) return es ? "Apagado" : "Off";
        return es ? $"{on} de {p.RecognitionTotal} encendidos" : $"{on} of {p.RecognitionTotal} on";
    }

    // The other ad and data services: how many of them are off.
    public static string OtherServicesText(VetroTvPrivacy p, bool es)
    {
        if (p == null || !p.ServicesKnown) return null;
        if (p.OtherTotal == 0) return es ? "No hay en esta TV" : "None on this TV";
        return es ? $"{p.OtherOff} de {p.OtherTotal} apagados" : $"{p.OtherOff} of {p.OtherTotal} off";
    }

    // A yes/no the TV may not have said: one of two words, or null.
    public static string YesNo(bool? v, string yes, string no) => v == null ? null : v.Value ? yes : no;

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
    // Vetro's api/home-wait answer: {"home": true, "id": "<press>"} hands us a Home press; {"home": false} is the time running out.
    public static readonly Regex HomeIdRe = new Regex("^[0-9]{1,9}$");
    public static (HomeWaitResult result, string id) HomeWait(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("home", out var home)) return (HomeWaitResult.Failed, null);
            if (home.ValueKind == JsonValueKind.False) return (HomeWaitResult.None, null);
            string id = Str(root, "id");
            return home.ValueKind == JsonValueKind.True && id != null && HomeIdRe.IsMatch(id) ? (HomeWaitResult.Home, id) : (HomeWaitResult.Failed, null);
        }
        catch (JsonException) { return (HomeWaitResult.Failed, null); }
    }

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
    static bool? NullableBool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : (bool?)null;
    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

// Home over an app: what a wait at Vetro's api/home-wait ended with.
public enum HomeWaitResult { None, Home, Unsupported, Failed }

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

    // What the TV shares: its own privacy settings (GET /privacy) and the services in Vetro's Debloater (GET /debloat).
    // Null when Vetro answers neither.
    public async Task<VetroTvPrivacy> TvPrivacy()
    {
        var p = await Get("/privacy", VetroParse.TvPrivacy).ConfigureAwait(false);
        var services = await Get("/debloat", json => { var t = new VetroTvPrivacy(); return VetroParse.DebloatServices(json, t) ? t : null; }).ConfigureAwait(false);
        if (p == null && services == null) return null;
        p ??= new VetroTvPrivacy();
        if (services != null)
        {
            p.ServicesKnown = true;
            p.RecognitionTotal = services.RecognitionTotal; p.RecognitionOff = services.RecognitionOff;
            p.OtherTotal = services.OtherTotal; p.OtherOff = services.OtherOff;
        }
        return p;
    }

    public Task<VetroPerformance> Performance() => Get("/performance", VetroParse.Performance);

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

    // A press of one of Vetro's custom tiles: Vetro runs its actions (keys, apps, MQTT messages) and answers at once, before they run.
    // Vetro takes it only from the TV itself, which is where this launcher runs.
    public async Task<bool> PressTile(string id)
    {
        if (id == null || !VetroParse.TileIdRe.IsMatch(id)) return false;
        return await Send(HttpMethod.Post, "/plugins/launcher/api/tile?id=" + id, "", VetroParse.Accepted).ConfigureAwait(false) != null;
    }

    // Home over an app (api/home-wait in Vetro's custom launcher mode): with another app in front we wait here for the next Home
    // press instead of being launched by it, which would make the TV pause that app. Home: the press is ours to answer (HomeAck).
    // None: the time ran out, or a newer wait replaced this one. Unsupported: this Vetro has no such route, so Home launches us as
    // before. Failed: Vetro did not answer. Needs an HttpClient without its own short timeout (the wait lasts ms).
    public async Task<(HomeWaitResult result, string id)> HomeWait(int ms, CancellationToken token)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(ms + 5000);
        try
        {
            using var res = await http.GetAsync(baseUrl + "/plugins/launcher/api/home-wait?ms=" + ms, cts.Token).ConfigureAwait(false);
            int code = (int)res.StatusCode;
            if (code >= 400 && code < 500) { LastError = "home-wait answered " + code; return (HomeWaitResult.Unsupported, null); }
            if (!res.IsSuccessStatusCode) { LastError = "home-wait answered " + code; return (HomeWaitResult.Failed, null); }
            return VetroParse.HomeWait(await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
        }
        catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException || e is TimeoutException)
        {
            LastError = "home-wait: " + (e is HttpRequestException ? e.Message : "no answer in time");
            return (HomeWaitResult.Failed, null);
        }
    }

    // Our answer to a Home press Vetro handed us: take it (we show the bar over the app) or decline it (Vetro launches us, the full Home).
    // Vetro launches us anyway when no answer comes within about a second.
    public async Task<bool> HomeAck(string id, bool take)
    {
        if (id == null || !VetroParse.HomeIdRe.IsMatch(id)) return false;
        return await Send(HttpMethod.Post, "/plugins/launcher/api/home-ack?id=" + id + "&take=" + (take ? "1" : "0"), "", text => text).ConfigureAwait(false) != null;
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
