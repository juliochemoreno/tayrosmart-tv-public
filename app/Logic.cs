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

    // The right side of a running app's row: its memory and, when Vetro measured it, its CPU ("245 MB · 41 %"). The CPU is
    // Vetro's own figure: percent of one core, as top shows it.
    public static string RunningSide(long mb, double? cpu, bool es)
    {
        string mem = mb > 0 ? mb + " MB" : "";
        if (cpu == null) return mem;
        string c = Math.Round(cpu.Value).ToString(System.Globalization.CultureInfo.InvariantCulture) + (es ? " %" : "%");
        return mem.Length > 0 ? mem + " · " + c : c;
    }

    // Vetro's CPU figures cover the time since its previous sample, which may be minutes old: shown only when that is short.
    public const double CpuFreshSeconds = 10;
    public static bool CpuIsRecent(double? intervalSeconds) => intervalSeconds is double s && s > 0 && s <= CpuFreshSeconds;

    // Where the selection goes when the list is read again: the same app while it is still there, else the same place.
    public static int KeepSelection(IReadOnlyList<string> before, int index, IReadOnlyList<string> after)
    {
        if (after == null || after.Count == 0) return 0;
        if (before != null && index >= 0 && index < before.Count)
        {
            int at = -1;
            for (int i = 0; i < after.Count; i++) if (after[i] == before[index]) { at = i; break; }
            if (at >= 0) return at;
        }
        return Math.Max(0, Math.Min(index, after.Count - 1));
    }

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

    /// <summary>Where a row's track goes for the focused card, as a window: it stays put while the card is in view and moves just
    /// enough to bring a card past either edge back inside the margins, never past the row's start. (It used to put the focused
    /// card at the right edge on every move, so going back left dragged the whole row with the focus pinned at the right.)</summary>
    public static float TrackX(float tx, int x, int w, int screenW, int margin)
    {
        if (tx + x + w > screenW - margin) tx = screenW - margin - (x + w);
        if (tx + x < margin) tx = margin - x;
        return Math.Min(0f, tx);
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


/// <summary>One painting of the screen saver's art gallery: a line of app/res/art.tsv (tools/make-art-list.py).</summary>
internal sealed class ArtWork
{
    public string Museum, Title, Artist, Date, Image, Page;
    public int Width, Height;
}

/// <summary>Screen saver rules: how long to wait, what to show, and the art gallery's list and order.</summary>
internal static class SaverLogic
{
    // Idle time before the saver, in seconds, in the order Settings cycles through them; 0 is off. 15 and 30 seconds
    // are there to try it without waiting.
    public static readonly int[] Delays = { 0, 15, 30, 60, 300, 600, 1200 };

    // SaverSec is -1 in prefs saved before it existed: those keep their minutes.
    public static int DelaySec(int saverSec, int saverMin) => saverSec >= 0 ? saverSec : Math.Max(0, saverMin) * 60;

    public static int NextDelay(int sec)
    {
        int i = Array.IndexOf(Delays, sec);
        return i < 0 ? Delays[1] : Delays[(i + 1) % Delays.Length];
    }

    public static string DelayText(int sec) => sec < 60 ? sec + " s" : sec / 60 + " min";

    // What the saver shows: "wallpaper", "aerials" or "art". Prefs saved before the choice existed only had the
    // aerial videos switch.
    public static string Show(string saverShow, bool saverVideo) =>
        saverShow == "wallpaper" || saverShow == "aerials" || saverShow == "art" ? saverShow : saverVideo ? "aerials" : "wallpaper";

    // Aerial clips, lines of app/res/aerials.tsv (tools/make-aerials-list.py): place, kind, time of day, clip URL.
    public static List<string[]> ParseAerials(IEnumerable<string> lines) =>
        lines.Select(l => (l ?? "").Split('\t')).Where(f => f.Length >= 4 && f[3].StartsWith("http", StringComparison.Ordinal)).ToList();

    // Columns: museum, title, artist, date, width, height, image URL, page URL. Lines that do not fit are skipped.
    /// <summary>A header an image server wants before it answers: the Art Institute of Chicago's IIIF server refuses clients that do
    /// not name themselves (AIC-User-Agent, as its API asks); null for the others.</summary>
    public static (string name, string value)? ArtHeader(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        bool aic = u.Host == "artic.edu" || u.Host.EndsWith(".artic.edu", StringComparison.Ordinal);
        return aic ? ("AIC-User-Agent", "TayroSmartTV (screen saver)") : ((string, string)?)null;
    }

    public static List<ArtWork> ParseArt(IEnumerable<string> lines)
    {
        var list = new List<ArtWork>();
        foreach (var line in lines)
        {
            var f = (line ?? "").Split('\t');
            if (f.Length < 7 || !f[6].StartsWith("https://", StringComparison.Ordinal)) continue;
            if (!int.TryParse(f[4], out int w) || !int.TryParse(f[5], out int h) || w <= 0 || h <= 0) continue;
            list.Add(new ArtWork { Museum = f[0], Title = f[1], Artist = f[2], Date = f[3], Width = w, Height = h, Image = f[6], Page = f.Length > 7 ? f[7] : "" });
        }
        return list;
    }

    // The smallest size with the picture's proportions that covers the box: the picture fills the screen and the
    // overflow (centred) is cut off.
    public static (int w, int h) Cover(int w, int h, int boxW, int boxH)
    {
        if (w <= 0 || h <= 0) return (boxW, boxH);
        double s = Math.Max((double)boxW / w, (double)boxH / h);
        return (Math.Max(boxW, (int)Math.Ceiling(w * s)), Math.Max(boxH, (int)Math.Ceiling(h * s)));
    }

    // The largest size with the picture's proportions that fits in the box: the whole work shows.
    public static (int w, int h) Fit(int w, int h, int boxW, int boxH)
    {
        if (w <= 0 || h <= 0) return (boxW, boxH);
        if ((long)w * boxH >= (long)h * boxW) return (boxW, (int)Math.Round((double)h * boxW / w));
        return ((int)Math.Round((double)w * boxH / h), boxH);
    }

    /// <summary>How the art gallery shows a work: "wall" (in a slim dark-wood frame on a lit gallery wall, the default), "mat" (a light
    /// mat round it), "darkmat" (a charcoal one), "none" (filling the screen, cropped).</summary>
    public static readonly string[] Frames = { "wall", "mat", "darkmat", "none" };
    public static string Frame(string pref) => Array.IndexOf(Frames, pref) >= 0 ? pref : "wall";
    public static string NextFrame(string pref) => Frames[(Array.IndexOf(Frames, Frame(pref)) + 1) % Frames.Length];

    /// <summary>Minutes a work stays up, in the order Settings cycles through them; five is the default.</summary>
    public static readonly int[] ArtEvery = { 1, 5, 15, 30, 60 };
    public static int ArtMinutes(int pref) => Array.IndexOf(ArtEvery, pref) >= 0 ? pref : 5;
    public static int NextArtMinutes(int pref) => ArtEvery[(Array.IndexOf(ArtEvery, ArtMinutes(pref)) + 1) % ArtEvery.Length];

    /// <summary>The works a frame style shows. An upright work hangs whole in a frame or a mat; filling the screen would cut
    /// most of it away, so "none" leaves the upright ones out.</summary>
    public static List<ArtWork> ArtFor(string frame, List<ArtWork> all) =>
        Frame(frame) == "none" ? all.Where(a => a.Width >= a.Height).ToList() : all;

    /// <summary>Where a work goes for a frame style: the picture's box, centred, and the width of what borders it (the wood, or the
    /// mat's bevel). The margins are the ones chosen on a preview page: 9 % and 6 % of the screen's width round the frame on
    /// the wall, 6 % and 4.2 % round a mat's opening. "none" covers the screen.</summary>
    public static (int x, int y, int w, int h, int edge) ArtPlace(string frame, int w, int h, int screenW, int screenH)
    {
        frame = Frame(frame);
        if (frame == "none") { var (cw, ch) = Cover(w, h, screenW, screenH); return ((screenW - cw) / 2, (screenH - ch) / 2, cw, ch, 0); }
        bool wall = frame == "wall";
        int edge = wall ? (int)Math.Round(screenH * 0.013) : 3;
        int padX = (int)Math.Round(screenW * (wall ? 0.09 : 0.06)), padY = (int)Math.Round(screenW * (wall ? 0.06 : 0.042));
        var (fw, fh) = Fit(w, h, screenW - 2 * (padX + edge), screenH - 2 * (padY + edge));
        return ((screenW - fw) / 2, (screenH - fh) / 2, fw, fh, edge);
    }

    /// <summary>The museum label under a work on the gallery wall: its title, then the artist and the date, then the museum.
    /// A part the list does not have is left out.</summary>
    public static (string title, string byline, string museum) Plaque(ArtWork a)
    {
        string artist = (a.Artist ?? "").Trim(), date = (a.Date ?? "").Trim();
        return ((a.Title ?? "").Trim(), artist.Length > 0 && date.Length > 0 ? artist + ", " + date : artist + date, (a.Museum ?? "").Trim());
    }

    public const int PlaqueW = 460, PlaqueH = 78, PlaqueGap = 16;

    /// <summary>Where the label goes: centred under the frame, a little below it. Null when the wall under the frame is too short
    /// for it (the label is never put over the work).</summary>
    public static (int x, int y, int w, int h)? PlaquePlace(int frameBottom, int screenW, int screenH)
    {
        int y = frameBottom + PlaqueGap;
        if (y + PlaqueH + 10 > screenH) return null;
        return ((screenW - PlaqueW) / 2, y, PlaqueW, PlaqueH);
    }

    // The gallery's pictures are a few MB each: the cache keeps the newest `keep` of them, never one in use.
    public static List<string> ArtToDrop(IEnumerable<(string name, DateTime written)> files, int keep, ICollection<string> inUse)
    {
        return files.Where(f => f.name.StartsWith("art-", StringComparison.Ordinal))
            .OrderByDescending(f => f.written).ThenBy(f => f.name, StringComparer.Ordinal)
            .Skip(keep).Select(f => f.name).Where(n => inUse == null || !inUse.Contains(n)).ToList();
    }

    // The order of the gallery: every work once in a shuffled round, then another round. A new round never starts with
    // the work that ended the last one.
    public static void ExtendDeck(List<int> deck, int count, Random rng)
    {
        if (count <= 0) return;
        var more = Enumerable.Range(0, count).ToList();
        for (int i = count - 1; i > 0; i--) { int j = rng.Next(i + 1); (more[i], more[j]) = (more[j], more[i]); }
        if (deck.Count > 0 && count > 1 && more[0] == deck[deck.Count - 1]) (more[0], more[1]) = (more[1], more[0]);
        deck.AddRange(more);
    }
}

/// <summary>Night dimming: the launcher's own screens go darker in the evening (an idea from Free My TV and Glass Home). It is a
/// dark veil over Home, the menus, the guide and the screen saver; live TV in full screen and other apps are never under it.</summary>
internal static class NightDim
{
    // When it is on, in the order Settings cycles through them: never, two evening-to-morning windows, or all day.
    public static readonly string[] Schedules = { "off", "22-7", "20-6", "always" };
    public static string Schedule(string pref) => Array.IndexOf(Schedules, pref) >= 0 ? pref : "off";
    public static string NextSchedule(string pref) => Schedules[(Array.IndexOf(Schedules, Schedule(pref)) + 1) % Schedules.Length];

    public static readonly string[] Levels = { "low", "medium", "high" };
    public static string Level(string pref) => Array.IndexOf(Levels, pref) >= 0 ? pref : "medium";
    public static string NextLevel(string pref) => Levels[(Array.IndexOf(Levels, Level(pref)) + 1) % Levels.Length];

    /// <summary>How dark the veil is: the share of the picture's light it takes away.</summary>
    public static float Opacity(string level)
    {
        level = Level(level);
        return level == "low" ? 0.25f : level == "high" ? 0.55f : 0.4f;
    }

    /// <summary>Whether the schedule covers this hour of the day (0 to 23, local time). A window runs past midnight.</summary>
    public static bool Active(string schedule, int hour)
    {
        schedule = Schedule(schedule);
        if (schedule == "always") return true;
        if (schedule == "22-7") return hour >= 22 || hour < 7;
        if (schedule == "20-6") return hour >= 20 || hour < 6;
        return false;
    }

    /// <summary>Whether the veil shows now. Live TV in full screen stays as it is broadcast, unless the screen saver is over it.</summary>
    public static bool Shows(string schedule, int hour, bool tvFull, bool saverOn) => Active(schedule, hour) && (!tvFull || saverOn);
}
