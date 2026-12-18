using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Tizen.Applications;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;
using Path = System.IO.Path;
using Timer = Tizen.NUI.Timer;

public sealed partial class TayroSmartTV
{
    // ---------- App & Deep-Link Launching

    void OpenApp(AppDef a)
    {
        ProbeMove("open-app");
        try
        {
#if TVS_LOCAL
            if (a.Source == 0) { OpenTvFromHome(); return; }
#endif
            if (a.Source >= 0) { LaunchTvViewer(a.Source, a.Label); }
            else { Launch(a.Id); RecordUse(ProviderOfApp(a.Id)); }
        }
        catch (Exception e) { Log("open-error", new { a.Label, e = e.Message }); }
    }

    // One of Vetro's custom tiles: Vetro runs what it does (keys such as an HDMI input, apps, MQTT messages). When Vetro does not take
    // the press, the tile's name under it says so until the focus moves.
    async void PressVetroTile(AppDef a)
    {
        string id = a.Id.Substring("tile:".Length);
        Log("vetro-tile", new { id });
        bool ok = false;
        try { ok = await Vetro.PressTile(id); } catch (Exception ex) { Log("vetro-tile-ex", new { id, ex.Message }); }
        Log("vetro-tile-answer", new { id, ok, err = ok ? null : Vetro.LastError });
        if (!ok && focused != null && focused.Key == a.Id && rowIndex == 0 && appName != null) appName.Text = L.CardUnavailable;
    }

    static string lastLaunched;
    static int lastSource = -1;      // 0 = antenna; HDMI inputs also use tv-viewer with their own source ID
    static bool inViewer;

    // When an app opens cold, the system shows its own splash window; when that closes it briefly resumes us, and
    // we must not take the front back. The last launch is kept so OnResume can hand the front back to it once.
    static int launchedAt = -100000;
    static AppControl lastLaunch;
    static bool handedBack;

    // Samsung's app store keeps running hidden after the user leaves it, and only shows its window again when the launch
    // request carries data: a request without extras left it open but blank until the TV was restarted. "Sub_Menu" is
    // the store's own key ("main" = its home, "setting" = manage / delete apps).
    const string StoreApp = "com.samsung.tv.store", MenuApp = "org.tizen.menu", SamsungHomeApp = "com.samsung.tv.csfs";

    static AppControl LaunchRequest(string id, string key, string value)
    {
        var ac = new AppControl { ApplicationId = id, Operation = "http://tizen.org/appcontrol/operation/default" };
        if (key != null) ac.ExtraData.Add(key, value);
        else if (id == StoreApp) ac.ExtraData.Add("Sub_Menu", "main");
        // Samsung's Home as its own Home key asks for it (as Vetro's launcher sends it); a refusal falls back to a plain launch.
        else if (id == SamsungHomeApp) ac.ExtraData.Add("entry_point", "smarthub_key");
        return ac;
    }

    // Opens Samsung's settings menu on one of its own sections ("type" = MenuID from the menu's data: connection,
    // network, add-bluetooth-keyboard, soundoutput, ...), like Samsung's Home and quick panel do.
    void LaunchMenu(string section) => Launch(MenuApp, "type", section);

    // Apps a Vetro Shard has taken over (app id -> Vetro tile), read at start and after each return to Home, from the same
    // answer of Vetro as its looks, row order and settings (ApplyVetroDock).
    Dictionary<string, string> shardTiles;

    bool shardTilesBusy;

    // Tried up to three times: the first read, right after a cold start, got no answer at all (2026-12-18) and YouTube was
    // then opened directly, with ads.
    async void RefreshShardTiles()
    {
        if (shardTilesBusy) return;
        shardTilesBusy = true;
        try
        {
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                string dock = await Vetro.Dock();
                var map = dock == null ? null : VetroParse.ShardTiles(dock);
                if (map != null)
                {
                    shardTiles = map; Log("shard-tiles", new { n = map.Count, apps = string.Join(",", map.Keys), attempt });
                    if (ApplyVetroDock(dock, "api")) ApplyLooksIfChanged();
                    return;
                }
                Log("shard-tiles-failed", new { attempt, err = Vetro.LastError });
                await Task.Delay(4000);
            }
        }
        catch (Exception ex) { Log("shard-tiles-error", new { ex.Message }); }
        finally { shardTilesBusy = false; }
    }

    string ShardSlug(string id)
    {
        if (shardTiles == null || id == null) return null;
        foreach (var kv in shardTiles) if (SameApp(kv.Key, id)) return kv.Value;
        return null;
    }

    void Launch(string id, string key = null, string value = null)
    {
        // A plain open of an app a Shard took over goes through Vetro, like its own launcher does. Opened directly, YouTube
        // ran without the Ad-free YouTube Shard: Samsung's preloaded copy came to the front, with ads (2026-12-18).
        if (shardTiles == null) { Log("shard-tiles-missing", new { id }); RefreshShardTiles(); }
        string slug = key == null ? ShardSlug(id) : null;
        if (slug != null) LaunchThroughShard(id, slug);
        else LaunchDirect(id, key, value);
    }

    async void LaunchThroughShard(string id, string slug)
    {
        lastLaunched = id;
        launchedAt = Environment.TickCount; handedBack = true;      // no hand-back: Vetro closes and restarts the app itself
        lastLaunch = LaunchRequest(id, null, null);
        inViewer = false;
        int shardYouTubePidBefore = PidOf(YouTubeNative);
        Log("launch-shard", new { id, slug });
        ShowOpeningVeil(id);        // the Shard needs a few seconds; Home must not look stuck meanwhile
        bool ok = false;
        try { ok = await Vetro.OpenShardTile(slug); } catch (Exception ex) { Log("launch-shard-ex", new { id, ex.Message }); }
        launchedAt = Environment.TickCount;
        Log("launch-shard-answer", new { id, ok, err = ok ? null : Vetro.LastError });
        if (!ok) { HideOpeningVeil("shard-refused"); LaunchDirect(id, null, null); return; }
        if (SameApp(id, YouTubeNative)) await RememberProxyYouTube(shardYouTubePidBefore, "shard");
    }

    void LaunchDirect(string id, string key = null, string value = null)
    {
        lastLaunched = id;
        launchedAt = Environment.TickCount; handedBack = false;
        lastLaunch = id == "org.tizen.tv-viewer" ? null : LaunchRequest(id, key, value);
        inViewer = id == "org.tizen.tv-viewer" && lastSource == 0;
        Log("launch", new { id, key, value });
        // The opening screen for every app the user opens. Not for the TV viewer, Samsung's menus (they draw over Home and
        // never take the front, so the screen would sit there for its 12 s), Samsung's Home, nor links into an app's own page.
        if (key == null && RealApp(id) && id != MenuApp && id != StoreApp && id != SamsungHomeApp) ShowOpeningVeilSoon(id);
        try
        {
            AppControl.SendLaunchRequest(LaunchRequest(id, key, value));
            Log("launch-ok", new { id });
        }
        catch (Exception ex)
        {
            Log("launch-ex", new { id, ex.Message });
            try
            {
                AppControl.SendLaunchRequest(new AppControl { ApplicationId = id });
                Log("launch-fallback-ok", new { id });
            }
            catch (Exception ex2)
            {
                Log("launch-fallback-ex", new { id, ex2.Message });
                HideOpeningVeil("launch-failed");
            }
        }
    }

    // Direct launcher for the Samsung TV viewer without the black EDID renegotiation flash or MBR discovery banner.
    // Injects change_source, sourceType, mbrIndex = "-2" (skips universal remote probe), and noChannelBanner = "1".
    void LaunchTvViewer(int sourceId, string sourceName = null, ulong svcId = 0)
    {
        connect_source(sourceId);
        lastSource = sourceId;
        lastLaunched = "org.tizen.tv-viewer";
        launchedAt = Environment.TickCount; handedBack = false;
        lastLaunch = null;
        inViewer = sourceId == 0;
        try
        {
            var ac = new AppControl { ApplicationId = "org.tizen.tv-viewer", Operation = "http://tizen.org/appcontrol/operation/default" };
            ac.ExtraData.Add("change_source", sourceId.ToString());
            ac.ExtraData.Add("sourceType", sourceId.ToString());
            if (sourceId >= 13 && sourceId <= 16)
            {
                string name = !string.IsNullOrEmpty(sourceName) ? sourceName : "HDMI " + (sourceId - 12);
                ac.ExtraData.Add("sourceName", name);
                ac.ExtraData.Add("mbrIndex", "-2");
            }
            if (svcId != 0) ac.ExtraData.Add("change_source_with_svcid", svcId.ToString());
            ac.ExtraData.Add("noChannelBanner", "1");
            AppControl.SendLaunchRequest(ac);
        }
        catch (Exception)
        {
            Launch("org.tizen.tv-viewer");
        }
    }

    const string YouTubeWrapper = "9Ur5IzDKqV.TizenYouTube", YouTubeNative = "com.samsung.tv.cobalt-yt";
    // Where the Ad-free YouTube Shard keeps its copy of YouTube's content folder with its certificate (the Shard's README).
    const string ShardYouTubeContent = "/opt/usr/home/owner/share/vyt";
    int proxyYouTubePid;        // the YouTube process known to run behind the Shard's proxy (0: none known)
    bool cardDirect;            // open the next YouTube card straight away, no proxy check
    string cardProxy;           // the Shard's proxy for the next YouTube card ("host:port")

    static int PidOf(string appId)
    {
        try { using (var ctx = new ApplicationRunningContext(appId)) return ctx.ProcessId; } catch { return 0; }
    }

    // After YouTube was started behind the proxy (by the Shard, or by a video card): remembers its process, so the next
    // card knows the running YouTube is that one. An app cannot read another app's start options, so the process id is
    // the only way to tell it from the copy Samsung preloads.
    async Task<int> RememberProxyYouTube(int oldPid, string why)
    {
        for (int i = 0; i < 50; i++)
        {
            await Task.Delay(500);
            int pid = PidOf(YouTubeNative);
            if (pid != 0 && pid != oldPid) { proxyYouTubePid = pid; Log("proxy-youtube", new { pid, ms = (i + 1) * 500, why }); return pid; }
        }
        Log("proxy-youtube-timeout", new { oldPid, why });
        return 0;
    }

    // A video card with the Ad-free YouTube Shard on, when the running YouTube is not known to be behind the proxy
    // (Samsung's preloaded copy, or none): that copy is closed and YouTube is started here with the Shard's proxy and the
    // video in one go. Sending the video to a YouTube the Shard had just started did not work: it arrived too soon and
    // YouTube stayed on its first page (2026-12-18). If the Shard's proxy is not up, the card opens the plain way.
    async void OpenCardBehindProxy(Item c)
    {
        int homeAtStart = lastHomeAt;
        lastLaunched = YouTubeWrapper;
        launchedAt = Environment.TickCount; handedBack = true;
        inViewer = false;
        ShowOpeningVeil(YouTubeWrapper);
        string proxy = null;
        try { proxy = await Vetro.YouTubeProxy(); } catch { }
        int old = PidOf(YouTubeNative);
        bool stopped = old == 0;
        int waited = 0, now = old;
        if (proxy != null && old != 0)
        {
            // Samsung preloads its own YouTube (no proxy) again about 2 s after it is closed, and a video sent to that one
            // makes the Shard restart YouTube a few seconds later, losing the video (seen twice, 2026-12-18). So the close
            // is not waited for (Vetro answers after ~3 s): YouTube is started the moment its process is gone.
            _ = Vetro.StopApp(YouTubeNative);
            for (; waited < 4000 && !stopped; waited += 50) { await Task.Delay(50); now = PidOf(YouTubeNative); stopped = now == 0; }
        }
        Log("open-card-proxy", new { c.Title, proxy, old, stopped, waited, now, err = proxy == null ? Vetro.LastError : null });
        if (lastHomeAt != homeAtStart) return;      // the user left meanwhile
        launchedAt = Environment.TickCount;
        cardDirect = true; cardProxy = proxy != null && stopped ? proxy : null;
        bool viaProxy = cardProxy != null;
        OpenCard(c);
        if (viaProxy) await RememberProxyYouTube(old, "card");
    }

    void OpenCard(Item c)
    {
        ProbeMove("open-card");
        try
        {
            var request = new AppControl { Operation = "http://tizen.org/appcontrol/operation/default" };
            string caller = Application.Current.ApplicationInfo.ApplicationId;
            if (c.App == "netflix")
            {
                request.ApplicationId = "org.tizen.netflix-app";
                request.ExtraData.Add("--root", "app"); request.ExtraData.Add("--app-js", "netflix");
                request.ExtraData.Add("callerid", caller); request.ExtraData.Add("action_play_url", c.Action);
                request.ExtraData.Add("__K_SPLASH_SCREEN", "LA_UI_DEFAULT"); request.ExtraData.Add("__LEGACY_LAUNCH__", "true");
            }
            else if (c.App == "youtube")
            {
                // With the Ad-free YouTube Shard on, the video must play in a YouTube behind the Shard's proxy.
                bool direct = cardDirect; cardDirect = false;
                string proxy = cardProxy; cardProxy = null;
                if (!direct && ShardSlug(YouTubeWrapper) != null && (proxyYouTubePid == 0 || PidOf(YouTubeNative) != proxyYouTubePid)) { OpenCardBehindProxy(c); return; }
                string wrapper = Installed("xvvl3S1TT1.TizenTubeStandalone") ? "xvvl3S1TT1.TizenTubeStandalone" : "9Ur5IzDKqV.TizenYouTube";
                string native = null, user = null;
                using (var info = ApplicationManager.GetInstalledApplication(wrapper))
                    foreach (var kv in info.Metadata)
                    {
                        if (kv.Key == "http://samsung.com/tv/metadata/nativeID") native = kv.Value;
                        else if (kv.Key == "http://samsung.com/tv/metadata/native.userdata") user = kv.Value;
                    }
                string prefix = ""; IntPtr p = vconf_get_str("rtc/memory/FSWebApp/" + wrapper + "_URL");
                if (p != IntPtr.Zero) { try { prefix = Marshal.PtrToStringAnsi(p) ?? ""; } finally { free(p); } }
                int i = c.Action.IndexOf("v=", StringComparison.Ordinal);
                request.ApplicationId = native; request.Operation = "http://samsung.com/appcontrol/operation/eden_resume";
                if (proxy != null) user = (user ?? "") + " --proxy=" + proxy + ",direct:// --content=" + ShardYouTubeContent;
                request.ExtraData.Add("USERDATA", user); request.ExtraData.Add("callerid", caller);
                request.ExtraData.Add("PAYLOAD", prefix + "#?v=" + (i >= 0 ? c.Action.Substring(i + 2) : c.Action));
            }
            else
            {
                request.ApplicationId = Providers[c.App][1];
                request.ExtraData.Add("PAYLOAD", JsonSerializer.Serialize(new { values = c.Action }));
            }
            AppControl.SendLaunchRequest(request);
            if (openingVeil == null || !openingVeil.Visibility) ShowOpeningVeilSoon(request.ApplicationId);
            launchedAt = Environment.TickCount; handedBack = false; lastLaunch = request;
            RecordUse(c.App);
            RecordRecent(c);
            Log("open", new { c.App, c.Title });
        }
        catch (Exception e) { Log("open-error", new { c.App, e = e.Message }); }
    }

    // While an app is still opening (YouTube goes through a small launcher app, then starts the real one), the platform
    // brings us back for a few seconds in between. Home showing there looked like the app had closed (2026-12-18), so a
    // screen with the app's tile covers that gap. It goes when we are paused (the app took the front), on Home, or after 12 s.
    View openingVeil;
    Timer openingVeilTimer;
    Animation openingVeilAnim;
    Timer openingVeilDelay;

    // Most apps take the front within 100-600 ms (measured on this TV, 2026-12-18); the screen showed for that blink and
    // looked like a flicker. It waits a little and shows only if the app has not taken the front by then.
    const int OpeningVeilDelayMs = 700;
    void ShowOpeningVeilSoon(string appId)
    {
        openingVeilDelay?.Stop();
        openingVeilDelay = new Timer(OpeningVeilDelayMs);
        openingVeilDelay.Tick += (s, e) =>
        {
            openingVeilDelay = null;
            if (paused || overlayOn) { Log("opening-veil-skip", new { app = appId }); return false; }
            ShowOpeningVeil(appId);
            return false;
        };
        openingVeilDelay.Start();
    }

    void ShowOpeningVeil(string appId)
    {
        string name = null;
        try { name = new ApplicationInfo(appId).Label; } catch { }
        if (openingVeil == null)
        {
            openingVeil = new View { Position2D = new Position2D(0, 0), Size2D = new Size2D(ScreenW, ScreenH), BackgroundColor = new Color(0.02f, 0.02f, 0.03f, 1f) };
            Window.Default.Add(openingVeil);
        }
        openingVeilAnim?.Stop(); openingVeilAnim?.Dispose(); openingVeilAnim = null;
        foreach (var c in openingVeil.Children.ToList()) { openingVeil.Remove(c); c.Dispose(); }
        // The user's wallpaper, dimmed, with the app's own tile in the middle and three quiet dots under it: the same face
        // for every app, with its name under the tile.
        string wall = wallImg?.ResourceUrl;
        if (!string.IsNullOrEmpty(wall))
            openingVeil.Add(new ImageView { ResourceUrl = wall, Size2D = new Size2D(ScreenW, ScreenH), FittingMode = FittingModeType.ScaleToFill });
        openingVeil.Add(new View { Size2D = new Size2D(ScreenW, ScreenH), BackgroundColor = new Color(0.02f, 0.02f, 0.03f, 0.72f) });
        var def = rowDefs.Values.FirstOrDefault(d => SameApp(d.Id, appId));
        const int Side = 220;
        int cy = ScreenH / 2 - Side / 2 - 30;
        if (def != null)
        {
            var tile = BarTileView(def);
            tile.PositionUsesPivotPoint = false;
            tile.PivotPoint = new Position(0, 0, 0);
            tile.Scale = new Vector3((float)Side / BarTile, (float)Side / BarTile, 1);
            tile.Position2D = new Position2D((ScreenW - Side) / 2, cy);
            openingVeil.Add(tile);
            string shown = def.Label ?? name;
            if (!string.IsNullOrEmpty(shown))
            {
                var nameLabel = Label(shown, 0, cy + Side + 26, ScreenW, 48, 32, Text, UiFont, "semiBold");
                nameLabel.HorizontalAlignment = HorizontalAlignment.Center;
                openingVeil.Add(nameLabel);
            }
        }
        else
        {
            var label = Label(string.IsNullOrEmpty(name) ? "" : name, 0, cy + Side / 2 - 40, ScreenW, 80, 56, Text, DisplayFont, "bold");
            label.HorizontalAlignment = HorizontalAlignment.Center;
            openingVeil.Add(label);
        }
        var dots = new List<View>();
        for (int i = 0; i < 3; i++)
        {
            var d = new View { Size2D = new Size2D(12, 12), CornerRadius = new Vector4(6, 6, 6, 6), BackgroundColor = new Color(1, 1, 1, 1), Opacity = 0.25f, Position2D = new Position2D(ScreenW / 2 - 30 + i * 24, cy + Side + 104) };
            openingVeil.Add(d); dots.Add(d);
        }
        if (!vetroSet.NoMotion)
        {
            openingVeilAnim = new Animation(1200) { Looping = true };
            for (int i = 0; i < 3; i++)
            {
                openingVeilAnim.AnimateTo(dots[i], "Opacity", 1f, i * 200, i * 200 + 300);
                openingVeilAnim.AnimateTo(dots[i], "Opacity", 0.25f, i * 200 + 300, i * 200 + 700);
            }
            openingVeilAnim.Play();
        }
        openingVeil.Show(); openingVeil.RaiseToTop();
        openingVeilTimer?.Stop();
        openingVeilTimer = new Timer(12000);
        openingVeilTimer.Tick += (s, e) => { HideOpeningVeil("timeout"); return false; };
        openingVeilTimer.Start();
        Log("opening-veil", new { app = appId, name });
    }

    void HideOpeningVeil(string why)
    {
        openingVeilDelay?.Stop(); openingVeilDelay = null;
        openingVeilTimer?.Stop(); openingVeilTimer = null;
        if (openingVeil == null || !openingVeil.Visibility) return;
        openingVeil.Hide();
        openingVeilAnim?.Stop();
        Log("opening-veil-off", new { why });
    }
}
