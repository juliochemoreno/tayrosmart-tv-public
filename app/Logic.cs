using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// Pure launcher logic with no Tizen/NUI dependency. The app calls these functions (single implementation) and
// tests/TayroSmartTV.Tests compiles this file by link, so it can be tested on the Mac without the Tizen SDK.
internal static class LauncherLogic
{
    public const string ViewerId = "org.tizen.tv-viewer";

    // ---------- Channel list movement (after Vetro's tuner: wrap, speed up while held, page jumps)

    // Rows moved by one arrow press, from how many presses in a row came close together (a held key that auto-repeats).
    public static int HoldStep(int repeats) => repeats < 6 ? 1 : repeats < 14 ? 3 : 8;

    // The row an arrow lands on. A single step wraps from the last row to the first and back; a faster run or a page jump stops at
    // the ends, so a held key never flies past them. -1 when the list is empty.
    public static int ListMove(int idx, int count, int delta)
    {
        if (count <= 0) return -1;
        idx = Math.Clamp(idx, 0, count - 1);
        if (delta == 1 || delta == -1) return ((idx + delta) % count + count) % count;
        return Math.Clamp(idx + delta, 0, count - 1);
    }

    // ---------- Audio track switch

    // The track after the current one, back to the first after the last. -1 when there is nothing to switch to.
    public static int NextAudioIndex(int current, int count) => count < 2 ? -1 : ((current < 0 ? 0 : current) + 1) % count;

    // "Audio 2 de 2". The language is not shown: the TV reported the same one for both tracks of a channel.
    public static string AudioText(int index, int count, bool es) =>
        count < 2 ? (es ? "Este canal solo tiene una pista de audio" : "This channel has a single audio track") : "Audio " + (index + 1) + (es ? " de " : " of ") + count;

    // ---------- Programme schedule

    // The programme on air at a moment and the one after it, from a channel's schedule (ordered or not). Either can be null.
    public static (GuideEvent now, GuideEvent next) NowNext(IReadOnlyList<GuideEvent> events, long at)
    {
        GuideEvent now = null, next = null;
        if (events == null) return (null, null);
        foreach (var e in events)
        {
            if (e.Start <= at && at < e.End) { if (now == null || e.Start > now.Start) now = e; }
            else if (e.Start > at && (next == null || e.Start < next.Start)) next = e;
        }
        return (now, next);
    }

    // How long a channel step waits before tuning: the first press of a run goes at once, the ones that follow quickly wait for
    // the run to end (each one would otherwise start a tune that is thrown away).
    public static uint StepSettleMs(int msSincePreviousStep) => msSincePreviousStep < 0 || msSincePreviousStep > 1200 ? 20u : 450u;

    // ---------- Apps row: which apps it holds

    // The row holds its default apps (the known ones that are installed) and the ones the user added, minus the ones taken out.
    // Returns the lists after adding the app to the row or taking it out, whichever applies.
    public static (List<string> added, List<string> hidden) ToggleRowApp(string key, bool isDefault, IEnumerable<string> added, IEnumerable<string> hidden)
    {
        var a = added.ToList(); var h = hidden.ToList();
        bool inRow = InRow(key, isDefault, a, h);
        if (inRow) { if (isDefault) h.Add(key); else a.Remove(key); }
        else { h.Remove(key); if (!isDefault && !a.Contains(key)) a.Add(key); }
        return (a, h);
    }

    public static bool InRow(string key, bool isDefault, IEnumerable<string> added, IEnumerable<string> hidden) =>
        !hidden.Contains(key) && (isDefault || added.Contains(key));

    // Items in the order `wanted` gives their keys; the ones it does not name keep their own order, after the rest.
    public static List<T> OrderLike<T>(IEnumerable<T> items, IList<string> wanted, Func<T, string> key)
    {
        var list = items.ToList();
        if (wanted == null || wanted.Count == 0) return list;
        return list.Where(i => wanted.Contains(key(i))).OrderBy(i => wanted.IndexOf(key(i))).Concat(list.Where(i => !wanted.Contains(key(i)))).ToList();
    }

    // ---------- Running apps

    // Open apps for the panel: the ones using most memory first (unknown memory counts as 0), then by name.
    public static List<(string id, string label, long mb)> SortRunning(IEnumerable<(string id, string label)> apps, IReadOnlyDictionary<string, long> mb) =>
        apps.Select(a => (a.id, a.label, mb != null && mb.TryGetValue(a.id, out long m) ? m : 0L))
            .OrderByDescending(a => a.Item3).ThenBy(a => a.label, StringComparer.OrdinalIgnoreCase).ToList();

    // ---------- Guide grid

    // Which programme of a row (ordered by start) has the focus for a moment in time: the one on then, else the next one,
    // else the last. -1 for a row without programmes.
    public static int GuideFocusIndex(IReadOnlyList<GuideEvent> events, long at)
    {
        if (events == null || events.Count == 0) return -1;
        for (int i = 0; i < events.Count; i++) if (at < events[i].End) return i;
        return events.Count - 1;
    }

    // Where the visible time window starts so that the focused moment is in it: it only moves when the focus leaves it, to the
    // half hour at or before the focus, and never starts before the half hour of "now".
    public static long GuideWindow(long window, long span, long focus, long now)
    {
        long floor(long t) => t - t % 1800;
        if (focus < window || focus >= window + span) window = floor(focus);
        return Math.Max(window, floor(now));
    }

    // A programme's place on a timeline of the given width: x and width in pixels, clipped to the window; width 0 when outside.
    public static (int x, int w) GuideCell(long start, long end, long window, long span, int width)
    {
        long s = Math.Max(start, window), e = Math.Min(end, window + span);
        if (e <= s) return (0, 0);
        int x = (int)((s - window) * width / span), x2 = (int)((e - window) * width / span);
        return (x, Math.Max(1, x2 - x));
    }

    // First visible row of a list of `rows` visible rows so that `index` is in view, moving as little as possible.
    // "match-alerts" as a title when Vetro gives no name for it: "Match alerts".
    public static string PrettyId(string id)
    {
        string t = (id ?? "").Replace('-', ' ').Replace('_', ' ').Trim();
        return t.Length == 0 ? "" : char.ToUpperInvariant(t[0]) + t.Substring(1);
    }

    public static int ScrollTop(int top, int index, int rows, int count)
    {
        if (index < top) top = index;
        else if (index >= top + rows) top = index - rows + 1;
        return Math.Max(0, Math.Min(top, Math.Max(0, count - rows)));
    }

    // The continue card for Samsung's own TV viewer is only drawn for an external input (HDMI...): live TV is TayroSmart's TV page.
    public static bool ShowContinueCard(string continueId, bool onExternalInput) => continueId != null && (continueId != ViewerId || onExternalInput);

    // ---------- Number pad: which channel a typed number means

    // Index of the channel a typed number goes to: the major number first, then major+minor written together ("51" = 5.1). -1: none.
    public static int ChannelForNumber(IReadOnlyList<(int major, int minor)> channels, string typed)
    {
        if (channels == null || !int.TryParse(typed, out int n) || n <= 0) return -1;
        for (int i = 0; i < channels.Count; i++) if (channels[i].major == n) return i;
        for (int i = 0; i < channels.Count; i++) if (channels[i].major * 10 + channels[i].minor == n) return i;
        return -1;
    }

    // ---------- Live video warm-up: did the mutes take?

    // TvsLocal.Prepare reports "... mv=1 ma=1 ..." (1 = done). Right after a cold start of the process, with the TV viewer
    // playing in front, both came back 0 and the channel kept sounding behind Home until the next resume. A result with no
    // mute fields (no surface yet, an exception text) is not a failed mute: nothing was attached, so there is nothing to retry.
    public static bool LiveMuteFailed(string prepareResult)
    {
        if (string.IsNullOrEmpty(prepareResult)) return false;
        var parts = prepareResult.Split(' ');
        return parts.Contains("mv=0") || parts.Contains("ma=0");
    }

    // ---------- Home return: did the user come back to Home from the TV viewer we sit on top of?

    internal readonly struct HomeReturn
    {
        public readonly bool Basis, Legacy, Certain, FromViewer;
        public readonly string Sign;
        public HomeReturn(bool basis, bool legacy, bool certain, bool fromViewer, string sign)
        { Basis = basis; Legacy = legacy; Certain = certain; FromViewer = fromViewer; Sign = sign; }
    }

    // Only two signs are certain: we opened live TV ourselves and have not come back (wasInViewer), or the last thing we
    // launched was the viewer on the antenna. The platform's "previous app" and the "playing now" card are guesses (legacy).
    public static HomeReturn DecideHomeReturn(bool splashPresent, bool powerOnPending, bool tvPageWasOpen, bool otherApp,
        int lastSource, bool wasPaused, bool wasInViewer, string acPrevApp, string continueId, string lastLaunched, bool useLegacy)
    {
        const string V = ViewerId;
        bool basis = !splashPresent && !powerOnPending && !tvPageWasOpen && !otherApp && lastSource != 13 && (wasPaused || wasInViewer);
        bool legacy = basis && (wasInViewer || acPrevApp == V || continueId == V || (wasPaused && lastLaunched == V));
        bool certain = basis && (wasInViewer || (wasPaused && lastLaunched == V && lastSource == 0));
        bool fromViewer = useLegacy ? legacy : certain;
        string sign = !legacy ? null : wasInViewer ? "wasInViewer" : acPrevApp == V ? "acPrevApp" : continueId == V ? "continueCard" : "lastLaunched";
        return new HomeReturn(basis, legacy, certain, fromViewer, sign);
    }

    // ---------- Image cache pruning: names of the files to delete, oldest first

    // Drops files not written within maxAge, then keeps dropping the oldest until the total is within sizeCap.
    // Optional staleTmpAge: leftover "*.tmp" files (an interrupted atomic write) older than that go first and do not count toward the cap.
    public static List<string> SelectPrune(IEnumerable<(string name, DateTime lastWriteUtc, long length)> files, DateTime nowUtc, TimeSpan maxAge, long sizeCap, TimeSpan? staleTmpAge = null)
    {
        var cutoff = nowUtc - maxAge;
        var all = files.ToList();
        var result = new List<string>();
        if (staleTmpAge.HasValue)
        {
            var tmpCutoff = nowUtc - staleTmpAge.Value;
            bool IsStaleTmp((string name, DateTime lastWriteUtc, long length) f) => f.name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && f.lastWriteUtc < tmpCutoff;
            result.AddRange(all.Where(IsStaleTmp).OrderBy(f => f.lastWriteUtc).Select(f => f.name));
            all = all.Where(f => !IsStaleTmp(f)).ToList();
        }
        var sorted = all.OrderBy(f => f.lastWriteUtc).ToList();
        long total = sorted.Sum(f => f.length);
        foreach (var f in sorted)
        {
            if (f.lastWriteUtc >= cutoff && total <= sizeCap) break;
            result.Add(f.name);
            total -= f.length;
        }
        return result;
    }

    // ---------- Persistence

    // Write to a temp file then move over the target, so a power cut mid-write cannot leave a truncated JSON file.
    public static void WriteJsonAtomic(string path, string content)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, true);
    }

    public static void WriteBytesAtomic(string path, byte[] bytes)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, true);
    }

    // A URL whose download failed may be tried again once the cool-down has passed. Times are monotonic (ms since boot as TimeSpan),
    // so a wrong clock cannot block it; a "now" earlier than the failure (should not happen) counts as eligible.
    public static bool MayRetry(TimeSpan failedAt, TimeSpan now, TimeSpan coolDown) => now < failedAt || now - failedAt >= coolDown;

    // ---------- Usage ranking, clock text, weather words, bars

    // Every app open decays all older scores a little, then adds one point to the app that was opened.
    public static void RecordUse(Dictionary<string, double> score, string app)
    {
        foreach (var k in score.Keys.ToList()) score[k] *= 0.97;     // older opens gradually decay
        score[app] = (score.TryGetValue(app, out var v) ? v : 0) + 1;
    }

    public static string FormatClock(DateTime n, bool clock12, bool spanish)
    {
        if (!clock12) return n.ToString("HH:mm");
        return spanish
            ? n.ToString("h:mm") + (n.Hour < 12 ? " a. m." : " p. m.")
            : n.ToString("h:mm") + (n.Hour < 12 ? " AM" : " PM");
    }

    // Open-Meteo WMO weather code to a short word.
    public static string WeatherWord(int code, bool spanish)
    {
        if (spanish)
            return code <= 1 ? "despejado" : code <= 3 ? "nublado" : code <= 48 ? "niebla" : code <= 57 ? "llovizna" : code <= 67 ? "lluvia" : code <= 77 ? "nieve" : code <= 84 ? "chubascos" : code <= 86 ? "nieve" : "tormenta";
        return code <= 1 ? "clear" : code <= 3 ? "cloudy" : code <= 48 ? "fog" : code <= 57 ? "drizzle" : code <= 67 ? "rain" : code <= 77 ? "snow" : code <= 84 ? "showers" : code <= 86 ? "snow" : "thunderstorm";
    }

    public static string RenderBar(int val, int max, int width = 10)
    {
        if (max <= 0) max = 100;
        int filled = Math.Clamp((int)Math.Round((double)val / max * width), 0, width);
        return new string('■', filled) + new string('□', width - filled);
    }

    // ---------- Small parsers and rules

    public static string Hash(string s) { using (var sha = SHA1.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", ""); }

    public static string ParseManifestVersion(string manifestXml)
    {
        var m = Regex.Match(manifestXml, "<manifest[^>]*?\\sversion=\"([^\"]+)\"");
        return m.Success ? m.Groups[1].Value : "";
    }

    // Dev telemetry flag: null content (no flag file) = disabled; empty content = default URL; otherwise the content is the URL.
    public static string ResolveDevLogUrl(string flagContent, string defaultUrl)
    {
        if (flagContent == null) return null;
        var c = flagContent.Trim();
        return c.Length > 0 ? c : defaultUrl;
    }

    // ipwho.is response; false when the service reports failure. Throws on malformed or incomplete JSON.
    public static bool TryParseGeo(string json, out string city, out double lat, out double lon)
    {
        city = null; lat = 0; lon = 0;
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (!r.GetProperty("success").GetBoolean()) return false;
        city = r.GetProperty("city").GetString(); lat = r.GetProperty("latitude").GetDouble(); lon = r.GetProperty("longitude").GetDouble();
        return true;
    }
}

/// <summary>A Bluetooth device the TV is paired with, as the system reports it.</summary>
internal sealed class AudioDevice
{
    public string Address, Name;
    public bool Connected;
    public int MajorClass;      // Bluetooth major device class: 4 audio / video, 0 unknown
}

/// <summary>
/// The Audio output card's rows, after Vetro's (dock/src/Core/OutputModel.cs): the TV's speakers, the external output in use, then the
/// paired devices that can play sound, connected first. Row ids say what choosing does: "tv", "ext:N" (a speaker selection), "bt:ADDRESS".
/// </summary>
internal static class AudioOutLogic
{
    public const int Tv = 0, Bluetooth = 5;

    public static bool IsBluetooth(int selection) => selection == 5 || selection == 6;

    /// <summary>The name of an output that is neither the TV's speakers nor Bluetooth (Samsung's route list); null for those and unknown values.</summary>
    public static string ExternalName(int selection, bool spanish)
    {
        switch (selection)
        {
            case 1: case 11: return spanish ? "Óptica" : "Optical";
            case 2: case 12: return spanish ? "Receptor (HDMI)" : "Receiver (HDMI)";
            case 3: return "Sound Share";
            case 4: return spanish ? "Altavoz Wi-Fi" : "Wi-Fi speaker";
            case 8: case 17: return spanish ? "TV + receptor" : "TV + receiver";
            case 9: case 18: return spanish ? "TV + óptica" : "TV + optical";
            case 10: case 16: return spanish ? "TV + altavoz Wi-Fi" : "TV + Wi-Fi speaker";
            case 13: return spanish ? "Auriculares" : "Headphones";
            case 14: return spanish ? "Salida de línea" : "Line out";
            case 15: return spanish ? "Auriculares USB" : "USB headset";
            case 19: return "Auracast";
            default: return null;
        }
    }

    public static bool IsAudio(AudioDevice d) => d != null && !string.IsNullOrEmpty(d.Address) && (d.MajorClass == 4 || d.MajorClass == 0);

    /// <param name="selection">The output in use, -1 when unknown (a connected device is then taken to be playing).</param>
    public static List<VetroCardRow> Rows(IEnumerable<AudioDevice> paired, int selection, string tvLabel, string connectedLabel, bool spanish)
    {
        var devices = (paired ?? Enumerable.Empty<AudioDevice>()).Where(IsAudio)
            .OrderBy(d => d.Connected ? 0 : 1).ThenBy(d => d.Name ?? "", StringComparer.OrdinalIgnoreCase).ToList();
        bool onBluetooth = devices.Any(d => d.Connected) && (selection < 0 || IsBluetooth(selection));
        string external = ExternalName(selection, spanish);
        var rows = new List<VetroCardRow> { new VetroCardRow { Id = "tv", Label = tvLabel, State = "", Active = !onBluetooth && external == null } };
        if (external != null) rows.Add(new VetroCardRow { Id = "ext:" + selection, Label = external, State = "", Active = true });
        bool first = true;
        foreach (var d in devices)
        {
            // Only one device plays: the first connected one.
            bool plays = onBluetooth && d.Connected && first;
            if (d.Connected) first = false;
            rows.Add(new VetroCardRow { Id = "bt:" + d.Address, Label = string.IsNullOrEmpty(d.Name) ? d.Address : d.Name, State = d.Connected && !plays ? connectedLabel : "", Active = plays });
        }
        return rows;
    }

    /// <summary>What a row asks for: "none" (already playing), "tv", "bluetooth" (a connected device), "connect" (a paired one), "external".</summary>
    public static string ActionFor(VetroCardRow row, string connectedLabel)
    {
        if (row == null || row.Active || row.Id == null) return "none";
        if (row.Id == "tv") return "tv";
        if (row.Id.StartsWith("ext:", StringComparison.Ordinal)) return "external";
        if (row.Id.StartsWith("bt:", StringComparison.Ordinal)) return row.State == connectedLabel && connectedLabel.Length > 0 ? "bluetooth" : "connect";
        return "none";
    }
}

