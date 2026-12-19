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
    // ---------- Apps page: all installed consumer apps on the TV in a 5-column grid

    static readonly System.Text.RegularExpressions.Regex StoreId = new System.Text.RegularExpressions.Regex(@"^[A-Za-z0-9]{10}\.[A-Za-z0-9_-]+$");
    static readonly System.Text.RegularExpressions.Regex NumericId = new System.Text.RegularExpressions.Regex(@"^\d{9,13}$");
    static readonly System.Text.RegularExpressions.Regex Noise = new System.Text.RegularExpressions.Regex(@"service|worker|preview|promotion|plugin|launcher|test|sdk|^ep[ -]|factory|daemon|dummy|agent|e-?manual|account|adplayer|privacy|security|smarttv|\bkant\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static readonly string[] Preloaded = { "org.tizen.netflix-app", "org.tizen.primevideo", "org.tizen.apple.apple-music", "org.tizen.browser", "com.samsung.tv.aria-video", "com.samsung.tv.cobalt-yt" };
    static readonly string[] Internal = { "adplatform.ADPlayer", "WykOS4t4F0.cmsWebApp", "25emanual3.emanual", "ZODRT12q2l.WebAccountExtension", "ByJlgt0XeD.CastSettingsApp", "tv6pbVMQFF.PrivacyChoices", "2022ePop01.SmartTV", "2025.SmartTV.Kant", "w2VwCK465D.OTApp", "J9fZJDMi1v.SecurityCenter", "InicioTV01.Inicio", "com.samsung.tv.cobalt-gpm", "com.samsung.tv.cobalt-yttv", "com.samsung.tv.cobalt-ytkids" };

    static bool IsStreamingApp(string id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        if (id == "com.samsung.tv.cobalt-yt" || id == "com.samsung.tv.cobalt-yttv" || id == "com.samsung.tv.cobalt-gpm") return true;
        if (id == "com.samsung.tv.aria-video" || id == "org.tizen.netflix-app" || id == "org.tizen.primevideo") return true;
        if (id == "MCmYXNxgcu.DisneyPlus" || id == "5b8c3eb16b.BeamCTVDev" || id == "Ni8qUzRCU5.WinPlay") return true;
        if (id == "org.tizen.apple.apple-music" || id == "rJeHak5zRg.Spotify") return true;
        if (id.IndexOf("cobalt", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        if (id.IndexOf("youtube", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    // Closes the video/music streaming apps left in the background when Live TV opens, so they do not hold the hardware
    // audio/video decoders or leak through the preview cutout. Not on the way back to Home any more: the window is declared
    // opaque there (SetOpaque), so the app under Home goes to the background and the TV pauses it, as under Samsung's Home,
    // and it resumes where it was.
    async void TerminateBackgroundMediaApps()
    {
        try
        {
            var term = typeof(ApplicationManager).GetMethod("TerminateBackgroundApplication", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (term == null) return;
            var running = await ApplicationManager.GetRunningApplicationsAsync();
            foreach (var r in running)
            {
                if (r.State.ToString() != "Background" || IsSelf(r.ApplicationId)) continue;
                if (Internal.Contains(r.ApplicationId)) continue;
                if (IsStreamingApp(r.ApplicationId))
                {
                    try
                    {
                        term.Invoke(null, new object[] { r });
                        Log("term-bg-media", new { appId = r.ApplicationId });
                    }
                    catch (Exception ex)
                    {
                        Log("term-bg-media-err", new { appId = r.ApplicationId, err = (ex.InnerException ?? ex).Message });
                    }
                }
            }
        }
        catch (Exception ex) { Log("term-bg-media-ex", new { ex.Message }); }
    }

    // Closes the user's apps left running in the background (only apps from the Apps list; never system services
    // or this launcher). Uses ApplicationManager.TerminateBackgroundApplication from the TV's runtime (the reference
    // assemblies in sdk/ predate it) and needs the appmanager.kill.bgapp privilege, granted when the package is installed.
    string closeAppsResult;

    async void CloseBackgroundApps()
    {
        closeAppsResult = L.ClosingApps; RefreshSet();
        int closed = 0, denied = 0;
        string err = null;
        try
        {
            var term = typeof(ApplicationManager).GetMethod("TerminateBackgroundApplication", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            var running = await ApplicationManager.GetRunningApplicationsAsync();
            foreach (var r in running)
            {
                if (r.State.ToString() != "Background" || IsSelf(r.ApplicationId)) continue;
                if (Internal.Contains(r.ApplicationId)) continue;
                bool user = false;
                try { using (var info = ApplicationManager.GetInstalledApplication(r.ApplicationId)) user = IsConsumer(info); } catch { }
                if (!user) continue;
                try
                {
                    term.Invoke(null, new object[] { r });
                    closed++;
                }
                catch (Exception ex)
                {
                    denied++;
                    Log("close-bg-app-denied", new { appId = r.ApplicationId, err = (ex.InnerException ?? ex).Message });
                }
            }
        }
        catch (Exception ex) { err = ex.GetType().Name + ": " + ex.Message; }
        Log("close-bg-apps", new { closed, denied, err });
        closeAppsResult = err != null ? L.CloseAppsNotAllowed : (closed == 0 && denied > 0 ? L.CloseAppsNotAllowed : L.ClosedApps(closed));
        if (setIndex >= 0) RefreshSet();
    }

    static bool IsConsumer(ApplicationInfo a)
    {
        if (Preloaded.Contains(a.ApplicationId)) return true;
        if (a.IsNoDisplay || Internal.Contains(a.ApplicationId)) return false;
        if (Noise.IsMatch((a.Label ?? "") + " " + a.ApplicationId)) return false;
        return StoreId.IsMatch(a.ApplicationId) || NumericId.IsMatch(a.ApplicationId);
    }

    // Automatic version (idea from APL Launcher's IdleApps.cs): an app of the Apps list that has stayed in the background
    // for Prefs.IdleAppsMin minutes is closed with the same rules and privilege as the manual button. The clock restarts
    // whenever the app is seen in front or gone. Runs once a minute; never touches the foreground app or this launcher.
    // It cannot tell whether an app is playing sound, so music left on in the background was cut after ten minutes.
    // Vetro's extra performance mode does the same job and skips any app playing sound (it reads the TV's audio streams
    // as root), so while that mode is on this one stands aside; it runs only when Vetro does not answer or the mode is off.
    readonly Dictionary<string, int> idleSince = new Dictionary<string, int>();
    bool? idleByVetro;

    void StartIdleAppWatch()
    {
        var t = Keep(new Timer(60000));
        t.Tick += (o, e) => { if (prefs.IdleAppsMin > 0 && !paused) IdleAppTick(); return true; };
        t.Start();
    }

    async void IdleAppTick()
    {
        try
        {
            var perf = await Vetro.Performance();
            bool byVetro = perf?.On == true;
            if (idleByVetro != byVetro) { idleByVetro = byVetro; Log("idle-apps-owner", new { vetro = byVetro, vetroMin = perf?.IdleMinutes, reachable = perf != null }); }
            if (byVetro) { idleSince.Clear(); return; }
            var term = typeof(ApplicationManager).GetMethod("TerminateBackgroundApplication", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (term == null) return;
            var running = await ApplicationManager.GetRunningApplicationsAsync();
            var seen = new HashSet<string>();
            int now = Environment.TickCount;
            foreach (var r in running)
            {
                if (r.State.ToString() != "Background" || IsSelf(r.ApplicationId)) continue;
                if (Internal.Contains(r.ApplicationId)) continue;
                bool user = false;
                try { using (var info = ApplicationManager.GetInstalledApplication(r.ApplicationId)) user = IsConsumer(info); } catch { }
                if (!user) continue;
                seen.Add(r.ApplicationId);
                if (!idleSince.TryGetValue(r.ApplicationId, out int since)) { idleSince[r.ApplicationId] = now; continue; }
                if (now - since < prefs.IdleAppsMin * 60000) continue;
                try { term.Invoke(null, new object[] { r }); idleSince.Remove(r.ApplicationId); Log("idle-app-closed", new { appId = r.ApplicationId, min = prefs.IdleAppsMin }); }
                catch (Exception ex) { Log("idle-app-denied", new { appId = r.ApplicationId, err = (ex.InnerException ?? ex).Message }); idleSince[r.ApplicationId] = now; }
            }
            foreach (var k in idleSince.Keys.Where(k => !seen.Contains(k)).ToList()) idleSince.Remove(k);
        }
        catch (Exception ex) { Log("idle-app-error", new { ex.Message }); }
    }

    View appsPage, gridLayer;
    TextLabel appsCount;
    readonly List<(View tile, string id, string label)> gridItems = new List<(View, string, string)>();
    int gridIndex = -1;
    const int GTW = 300, GTH = 170, GridStepY = 254, GridTop = 280;
    // Square tiles (icon bar look) leave room for a sixth column.
    int GridCols => prefs.AppsBar ? 6 : 5;
    int GridStepX => prefs.AppsBar ? 287 : 345;
    int GridCellW => prefs.AppsBar ? 250 : GTW;

    async void ShowAppsPage()
    {
        StopHeroVideo();
        ProbeMove("page-apps");
        SetTab(1);
        tvPage?.Hide(); tvIndex = -1; LeaveTvBackdrop(); StopLiveVideo();
        FocusHeader(1);
        bool built = appsBuild != null && appsBuild.IsCompleted;
        await EnsureAppsPage();
        appsPage.Show();
        if (built) RefreshAppsIfChanged(60000);
        SetHomeContent(false);
        ApplyWallpaper();
    }

    // The All apps page is built once. It is also built hidden a few seconds after start-up, so the first visit only
    // shows it instead of reading the installed apps and creating ~100 views at that moment.
    Task appsBuild;
    Task EnsureAppsPage() => appsBuild ??= BuildAppsPage();

    void PreloadPages()
    {
        var t = Keep(new Timer(9000));
        t.Tick += (o, e) => { Drop(t); if (!paused && splash == null) _ = EnsureAppsPage(); return false; };
        t.Start();
    }

    async Task BuildAppsPage()
    {
        {
            appsPage = new View { Position2D = new Position2D(0, 140), Size2D = new Size2D(ScreenW, ScreenH - 140) };
            appsPage.Hide();
            appsPage.Add(Label(L.AllAppsTitle, Left, 10, 900, 70, 56, Text, DisplayFont, "bold"));
            appsCount = Label("", Left, 78, 900, 32, 24, Muted);
            appsPage.Add(appsCount);
            var rowHint = Label(L.AppsRowHint, ScreenW - Left - 1000, 78, 1000, 32, 22, Muted);
            rowHint.HorizontalAlignment = HorizontalAlignment.End;
            appsPage.Add(rowHint);
            var clip = new View { Position2D = new Position2D(0, GridTop - 140 - 20), Size2D = new Size2D(ScreenW, ScreenH - GridTop + 20), ClippingMode = ClippingModeType.ClipChildren };
            gridLayer = new View { Position2D = new Position2D(0, 20), Size2D = new Size2D(ScreenW, 4000) };
            clip.Add(gridLayer);
            appsPage.Add(clip);
            stage.Add(appsPage);
            var list = await ConsumerApps();
            if (list != null) FillAppsGrid(list);
        }
    }

    // One installed app as plain data, so the UI thread never touches ApplicationInfo (each property is a slow native
    // package-manager call on this TV).
    sealed class AppEntry { public string ApplicationId, Label, IconPath; }

    // Installed apps shown in the grid; null when the list cannot be read. The TV has ~440 packages: the whole read and
    // filter runs on a worker thread and is timed in the log ("apps-read").
    async Task<List<AppEntry>> ConsumerApps()
    {
        var sw = Stopwatch.StartNew();
        int total = 0;
        List<AppEntry> list;
        try
        {
            list = await Task.Run(async () =>
            {
                var res = new List<AppEntry>();
                var seen = new HashSet<string>();
                foreach (var a in await ApplicationManager.GetInstalledApplicationsAsync())
                {
                    total++;
                    try
                    {
                        if (IsConsumer(a) && seen.Add(a.ApplicationId))
                        {
                            string icon = a.IconPath;
                            res.Add(new AppEntry { ApplicationId = a.ApplicationId, Label = a.Label, IconPath = !string.IsNullOrEmpty(icon) && File.Exists(icon) ? icon : null });
                        }
                    }
                    catch { }
                    finally { a.Dispose(); }
                }
                return res;
            });
        }
        catch (Exception ex) { Log("apps-error", new { ex.Message }); return null; }
        if (list.Any(a => a.ApplicationId == "9Ur5IzDKqV.TizenYouTube"))
            list.RemoveAll(a => a.ApplicationId == "com.samsung.tv.cobalt-yt");
        appsReadAt = Environment.TickCount;
        Log("apps-read", new { ms = sw.ElapsedMilliseconds, total, shown = list.Count });
        return list.OrderBy(a => (knownApps.TryGetValue(a.ApplicationId, out var kd) && !string.IsNullOrEmpty(kd.Label)) ? kd.Label : (a.Label ?? a.ApplicationId)).ToList();
    }

    int appsReadAt = -10000000;

    // Apps installed or removed while we are running (store, sdb) must show up without restarting us: re-read the list
    // when the All apps page opens (at most once a minute) and when we come back from an app store or after 10 minutes,
    // and rebuild the grid only if it changed. Re-reading on every return to the front made the UI slow to respond.
    string appsSignature;
    bool appsRefreshing;

    async void RefreshAppsIfChanged(int minAgeMs = 0)
    {
        if (appsBuild == null || !appsBuild.IsCompleted || appsRefreshing) return;
        if (Environment.TickCount - appsReadAt < minAgeMs) return;
        appsRefreshing = true;
        try
        {
            var list = await ConsumerApps();
            if (list == null || string.Join("|", list.Select(a => a.ApplicationId)) == appsSignature) return;
            int keep = gridIndex;
            if (keep >= 0) FocusGrid(-1);
            while (gridLayer.ChildCount > 0) { var c = gridLayer.GetChildAt(0); gridLayer.Remove(c); c.Dispose(); }
            gridItems.Clear(); gridTicks.Clear(); gridTickAt.Clear(); gridIcons.Clear();
            FillAppsGrid(list);
            if (keep >= 0 && appsPage.Visibility && gridItems.Count > 0) FocusGrid(Math.Min(keep, gridItems.Count - 1));
        }
        finally { appsRefreshing = false; }
    }

    void FillAppsGrid(List<AppEntry> list)
    {
        // With the icon bar look the tiles are squares here too, each centred in its cell; an app's own icon fills its square.
        bool sq = prefs.AppsBar;
        // Apps the owner hid from All apps in Vetro are hidden here too.
        Looks();
        if (vetroSet.AllAppsHidden.Count > 0) list = list.Where(a => !vetroSet.AllAppsHidden.Contains(a.ApplicationId)).ToList();
        int tw = sq ? GTH : GTW, side = sq ? GTH : 110;
        {
            appsSignature = string.Join("|", list.Select(a => a.ApplicationId));
            appsCount.Text = list.Count + L.AppsCountSuffix;
            for (int i = 0; i < list.Count; i++)
            {
                var a = list[i];
                int gx = Left + 24 + (i % GridCols) * GridStepX, gy = (i / GridCols) * GridStepY;
                var tile = new View { Size2D = new Size2D(tw, GTH), CornerRadius = new Vector4(22, 22, 22, 22), BackgroundColor = T.Panel };
                tile.PivotPoint = new Position(.5f, .5f, .5f); tile.PositionUsesPivotPoint = true; tile.Position = new Position(gx + GridCellW / 2, gy + GTH / 2, 0);
                // Square tiles: a logo drawn for a wide card gives way to the app's own square icon where that one is better.
                // A picture the owner chose in Vetro wins over everything.
                string picked = LookIcon(a.ApplicationId);
                if (picked != null) a.IconPath = picked;
                if (picked == null && knownApps.TryGetValue(a.ApplicationId, out var k) && k.Logo != null && !(sq && k.OwnIconSquare && a.IconPath != null))
                {
                    tile.BackgroundColor = Hex(k.From);
                    tile.Add(new View { Size2D = new Size2D(tw, GTH), Background = Gradient(k.From, k.To, 22) });
                    float py = k.Pad != null ? k.Pad[0] : 26f, px = k.Pad != null ? k.Pad[1] : 22f;
                    int mx = sq ? 20 : (int)(GTW * px / 100), my = sq ? 20 : (int)(GTH * py / 100);
                    tile.Add(new ImageView { ResourceUrl = root + "tiles/" + (k.Logo.Contains(".") ? k.Logo : k.Logo + ".svg"), Position2D = new Position2D(mx, my), Size2D = new Size2D(tw - 2 * mx, GTH - 2 * my), FittingMode = FittingModeType.ShrinkToFit });
                }
                else if (a.IconPath != null)
                {
                    // A library glyph from Vetro is a white shape: inset, on the app's own colour when we know it.
                    bool glyph = picked != null && LookGlyph("app:" + a.ApplicationId);
                    if (glyph && knownApps.TryGetValue(a.ApplicationId, out var kg)) tile.Add(new View { Size2D = new Size2D(tw, GTH), Background = Gradient(kg.From, kg.To, 22) });
                    int s2 = glyph ? 104 : side; bool fill = sq && !glyph;
                    tile.Add(new ImageView { ResourceUrl = a.IconPath, Position2D = new Position2D((tw - s2) / 2, (GTH - s2) / 2), Size2D = new Size2D(s2, s2), FittingMode = fill ? FittingModeType.ScaleToFill : FittingModeType.ShrinkToFit, DesiredWidth = s2, DesiredHeight = s2, CornerRadius = fill ? new Vector4(22, 22, 22, 22) : new Vector4(0, 0, 0, 0) });
                }
                gridLayer.Add(tile);
                string displayLabel = LookName(a.ApplicationId) ?? ((knownApps.TryGetValue(a.ApplicationId, out var kd) && !string.IsNullOrEmpty(kd.Label)) ? kd.Label : (a.Label ?? a.ApplicationId));
                var name = Label(displayLabel, gx - 10, gy + GTH + 14, GridCellW + 20, 34, 24, Text, UiFont, "medium");
                name.HorizontalAlignment = HorizontalAlignment.Center;
                gridLayer.Add(name);
                gridItems.Add((tile, a.ApplicationId, displayLabel));
                // A small, dim house next to the name of the apps the Home row holds.
                var tick = new ImageView { ResourceUrl = root + "icons/home-light.svg", Size2D = new Size2D(22, 22), Opacity = 0.55f };
                tick.Hide();
                gridLayer.Add(tick);
                gridTicks[a.ApplicationId] = tick;
                gridTickAt[a.ApplicationId] = (name, gx + GridCellW / 2, gy + GTH + 20);
                gridIcons[a.ApplicationId] = a.IconPath;
            }
            RefreshGridTicks();
            // Samsung system screens as extra cards at the end of the grid. Smart Hub is skipped when we are hosted
            // inside csfs (it would only reopen ourselves); the store (install apps, Developer Mode with 1-2-3-4-5) and
            // the TV settings menu (Samsung account) replace what Smart Hub gave access to.
            var system = new List<(string id, string label, string icon)>();
            if (!IsSelf(SamsungHomeApp)) system.Add((SamsungHomeApp, L.SamsungHomeTitle, "hub-light.svg"));
            system.Add((StoreAppId(), L.IsSpanish ? "Tienda de apps" : "App store", "apps-light.svg"));
            system.Add(("org.tizen.menu", L.IsSpanish ? "Ajustes del TV" : "TV settings", "gear-light.svg"));
            for (int s = 0; s < system.Count; s++)
            {
                int i = list.Count + s, gx = Left + 24 + (i % GridCols) * GridStepX, gy = (i / GridCols) * GridStepY;
                var tile = new View { Size2D = new Size2D(tw, GTH), CornerRadius = new Vector4(22, 22, 22, 22), BackgroundColor = new Color(1, 1, 1, 0.12f) };
                tile.PivotPoint = new Position(.5f, .5f, .5f); tile.PositionUsesPivotPoint = true; tile.Position = new Position(gx + GridCellW / 2, gy + GTH / 2, 0);
                tile.Add(new ImageView { ResourceUrl = root + "icons/" + system[s].icon, Position2D = new Position2D((tw - 64) / 2, (GTH - 64) / 2), Size2D = new Size2D(64, 64) });
                gridLayer.Add(tile);
                var name = Label(system[s].label, gx - 10, gy + GTH + 14, GridCellW + 20, 34, 24, Text, UiFont, "medium");
                name.HorizontalAlignment = HorizontalAlignment.Center;
                gridLayer.Add(name);
                gridItems.Add((tile, system[s].id, system[s].label));
            }
            Log("apps-page", new { count = list.Count });
        }
    }

    void ShowHome()
    {
        ProbeMove("page-home");
        SetTab(0);
        if ((appsPage != null && appsPage.Visibility) || (tvPage != null && tvPage.Visibility)) SetHomeContent(true);
        appsPage?.Hide(); tvPage?.Hide(); gridIndex = -1; tvIndex = -1;
        LeaveTvBackdrop();
        StopLiveVideo();
        ApplyWallpaper();
    }

    // ---------- Apps row (installed apps with brand gradients and vector/bitmap logos from res/)

    public sealed class RecentCard { public string Title { get; set; } public string Sub { get; set; } public string ImageUrl { get; set; } public string App { get; set; } public string ActionType { get; set; } public string Action { get; set; } }
    sealed class Prefs { public bool Content { get; set; } = true; public List<string> HiddenRows { get; set; } = new List<string>(); public List<string> RowOrder { get; set; } = new List<string>(); public bool Clock12 { get; set; } public string Wallpaper { get; set; } = "rotate"; public string Layout { get; set; } = "cartelera"; public string Theme { get; set; } = "purple"; public List<string> FavChannels { get; set; } = new List<string>(); public bool TvOpenFull { get; set; } public bool AppsBar { get; set; } public bool HomeBar { get; set; } public string VetroOrderSeen { get; set; } public string VetroClockSeen { get; set; } public int FullScreenVisits { get; set; } public string ChannelFilter { get; set; } = "all"; public bool HomeTvVideo { get; set; } public int RadioSleepMin { get; set; } public int SaverMin { get; set; } = 10; public int SaverSec { get; set; } = -1; public bool SaverVideo { get; set; } = true; public string SaverShow { get; set; } public string SaverFrame { get; set; } public int SaverArtMin { get; set; } = 5; public bool SaverPlaque { get; set; } = true; public string NightDim { get; set; } public string NightDimLevel { get; set; } public int IdleAppsMin { get; set; } = 10; public bool LiveShelf { get; set; } = true; public List<RecentCard> Recent { get; set; } = new List<RecentCard>();
        public string City { get; set; } = "Santa Marta"; public double Lat { get; set; } = 11.24; public double Lon { get; set; } = -74.2; public bool AutoCity { get; set; } = true; public bool Fahrenheit { get; set; } }
    Prefs prefs = new Prefs();
    string PrefsFile => Path.Combine(Application.Current.DirectoryInfo.Data, "prefs.json");
    void LoadPrefs() { try { if (File.Exists(PrefsFile)) prefs = JsonSerializer.Deserialize<Prefs>(File.ReadAllText(PrefsFile)) ?? new Prefs(); } catch (Exception ex) { Log("prefs-load-error", new { ex.Message }); } if (prefs.Theme == "apple") prefs.Theme = "graphite";      // earlier name of the same palette
        // "Portada" without series and movies looked the same as "Sencillo", so that combination is now Sencillo.
        if (!prefs.Content) { prefs.Layout = "sencillo"; prefs.Content = true; }
        prefs.RadioSleepMin = 0;      // the radio timer left Settings (2026-12-18): one set before must not keep acting unseen
        T = prefs.Theme == "graphite" ? Graphite : Purple; }
    // Exponentially decayed usage score per streaming provider to rank rows by recency and frequency.
    sealed class Usage { public Dictionary<string, double> Score { get; set; } = new Dictionary<string, double>(); }
    Usage usage = new Usage();
    string UsageFile => Path.Combine(Application.Current.DirectoryInfo.Data, "usage.json");
    void LoadUsage() { try { if (File.Exists(UsageFile)) usage = JsonSerializer.Deserialize<Usage>(File.ReadAllText(UsageFile)) ?? new Usage(); } catch (Exception ex) { Log("usage-load-error", new { ex.Message }); } }
    void RecordUse(string app)
    {
        if (app == null) return;
        LauncherLogic.RecordUse(usage.Score, app);
        try { LauncherLogic.WriteJsonAtomic(UsageFile, JsonSerializer.Serialize(usage)); } catch (Exception ex) { Log("usage-save-error", new { ex.Message }); }
    }
    static string ProviderOfApp(string appId)
    {
        if (appId == "xvvl3S1TT1.TizenTubeStandalone" || appId == "9Ur5IzDKqV.TizenYouTube") return "youtube";
        return Providers.FirstOrDefault(kv => kv.Value[1] == appId).Key;
    }
    static string ProviderOfRow(string title) =>
        Providers.FirstOrDefault(kv =>
            title == kv.Value[2] ||
            title == L.FeaturedOnPrefix + kv.Value[2] ||
            title == "Destacado en " + kv.Value[2] ||
            title == "Featured on " + kv.Value[2]).Key;

    static bool IsContinueRowTitle(string title) =>
        title == L.ContinueWatching || title == "Seguir viendo" || title == "Continue Watching";

    static string LocalizeRowTitle(string title)
    {
        if (IsContinueRowTitle(title)) return L.ContinueWatching;
        foreach (var kv in Providers)
        {
            string name = kv.Value[2];
            if (title == "Destacado en " + name || title == "Featured on " + name)
                return L.FeaturedOnPrefix + name;
        }
        return title;
    }

    void SavePrefs() { try { LauncherLogic.WriteJsonAtomic(PrefsFile, JsonSerializer.Serialize(prefs)); } catch (Exception ex) { Log("prefs-save-error", new { ex.Message }); } }
    string ClockText()
    {
        return LauncherLogic.FormatClock(DateTime.Now, prefs.Clock12, L.IsSpanish);
    }

    string continueId;

    // Reads the last full-screen application ID from vconf; ignores our own process, Samsung Home, and system menus.
    static string PreviousApp()
    {
        IntPtr p = vconf_get_str("memory/appfw/previous_fullscreen_appid");
        if (p == IntPtr.Zero) return null;
        string id;
        try { id = Marshal.PtrToStringAnsi(p); } finally { free(p); }
        if (string.IsNullOrEmpty(id) || IsSelf(id) || id == "com.samsung.tv.csfs" || id.StartsWith("org.tizen.menu")) return null;
        if (id != "org.tizen.tv-viewer" && !InstalledQuick(id)) return null;
        return id;
    }

    static bool RealApp(string id) => !string.IsNullOrEmpty(id) && id != "org.tizen.tv-viewer" && !IsSelf(id) && !Internal.Contains(id);

    static string AppLabel(string id) { try { using (var i = ApplicationManager.GetInstalledApplication(id)) return i.Label; } catch { return id; } }

    static string KeyOf(AppDef a) { return a.Id != "" ? a.Id : "input:" + a.Source; }

    string OrderFile => Path.Combine(Application.Current.DirectoryInfo.Data, "apps-order.json");

    List<string> ReadOrder()
    {
        try { return File.Exists(OrderFile) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(OrderFile)) : new List<string>(); }
        catch { return new List<string>(); }
    }

    // ---------- Move mode: hold OK on an app tile for 600 ms, reorder with Left/Right, press OK or Back to save

    bool moving;
    int okDownAt = -1;
    bool okConsumed;
    Timer holdTimer;

    void StartMove()
    {
        if (rowIndex != 0 || focused == null || focused.Key == "continue" || focused.Key == "all" || focused.Key == "running") return;
        moving = true;
        RefreshRunningDots();
        focused.Card.BorderlineColor = Accent;
        focused.Card.BorderlineWidth = 4;
        var a = new Motion(180) { DefaultAlphaFunction = EaseOut() };
        a.AnimateTo(focused.Card, "Scale", new Vector3(1.18f, 1.18f, 1));
        a.Play();
        appName.Text = FromVetroRow(focused.Key) ? L.MoveTileHint : L.MoveAppHint;
        appName.PositionX = focused.X - AppNamePad;
        Log("move-start", new { focused.Key });
    }

    void MoveBy(int d)
    {
        var items = rows[0].Items;
        int to = itemIndex + d;
        if (to < 0 || to >= items.Count || items[to].Key == "continue" || items[itemIndex].Key == "continue" || items[to].Key == "all" || items[itemIndex].Key == "all") return;
        var it = items[itemIndex]; items[itemIndex] = items[to]; items[to] = it;
        // Swap the two slots and animate both cards to their new horizontal positions.
        int xa = items[itemIndex].X; items[itemIndex].X = it.X; it.X = xa;
        var a = new Motion(200) { DefaultAlphaFunction = EaseOut() };
        foreach (var m in new[] { items[itemIndex], it }) a.AnimateTo(m.Card, "PositionX", (float)(m.X + m.W / 2));
        float tx = rows[0].ScrollX = LauncherLogic.TrackX(rows[0].ScrollX, it.X, it.W, ScreenW, Left);
        a.AnimateTo(rows[0].Track, "PositionX", tx);
        a.Play();
        itemIndex = to;
        appName.PositionX = it.X - AppNamePad;
    }

    void EndMove()
    {
        moving = false;
        try { LauncherLogic.WriteJsonAtomic(OrderFile, JsonSerializer.Serialize(rows[0].Items.Where(i => i.Key != "continue" && i.Key != "all" && i.Key != "running").Select(i => i.Key).ToList())); } catch (Exception ex) { Log("order-save-error", new { ex.Message }); }
        Log("move-end", new { order = string.Join(",", rows[0].Items.Select(i => i.Title)) });
        focused.Card.BorderlineColor = FocusRing; focused.Card.BorderlineWidth = RingW;
        var a = new Motion(180) { DefaultAlphaFunction = EaseOut() };
        a.AnimateTo(focused.Card, "Scale", new Vector3(FocusScale, FocusScale, 1));
        a.Play();
        appName.Text = focused.Title;
        RefreshRunningDots();
    }

    // ---------- Row edit: apps added to the Home row and apps taken out of it, after Vetro's launcher (hold OK on All apps adds
    // or removes; a tick marks what the row holds).
    sealed class RowExtra { public string Id { get; set; } public string Label { get; set; } public string Icon { get; set; } }
    sealed class RowEdit { public List<RowExtra> Added { get; set; } = new List<RowExtra>(); public List<string> Hidden { get; set; } = new List<string>(); }
    static readonly HashSet<string> GridSystemIds = new HashSet<string> { "com.samsung.tv.csfs", "com.samsung.tv.store", "org.tizen.menu", TvStoreId };
    HashSet<string> rowDefaultIds = new HashSet<string>();
    readonly Dictionary<string, View> gridTicks = new Dictionary<string, View>();
    readonly Dictionary<string, (TextLabel name, int centerX, int y)> gridTickAt = new Dictionary<string, (TextLabel, int, int)>();
    readonly Dictionary<string, string> gridIcons = new Dictionary<string, string>();

    string RowEditFile => Path.Combine(Application.Current.DirectoryInfo.Data, "apps-row.json");

    RowEdit ReadRowEdit()
    {
        try { if (File.Exists(RowEditFile)) { var e = JsonSerializer.Deserialize<RowEdit>(File.ReadAllText(RowEditFile)); if (e != null) { e.Added ??= new List<RowExtra>(); e.Hidden ??= new List<string>(); return e; } } }
        catch (Exception ex) { Log("row-edit-read-error", new { ex.Message }); }
        return new RowEdit();
    }

    bool AppInRow(string id) => rows.Count > 0 && rows[0].Items.Any(i => i.Key == id);

    void ToggleRowApp(string id, string label, string icon)
    {
        if (string.IsNullOrEmpty(id) || id == TvTileId || GridSystemIds.Contains(id)) return;
        var edit = ReadRowEdit();
        var (added, hidden) = LauncherLogic.ToggleRowApp(id, rowDefaultIds.Contains(id), edit.Added.Select(a => a.Id), edit.Hidden);
        edit.Added = added.Select(k => edit.Added.FirstOrDefault(a => a.Id == k) ?? new RowExtra { Id = k, Label = label, Icon = icon }).ToList();
        edit.Hidden = hidden;
        try { LauncherLogic.WriteJsonAtomic(RowEditFile, JsonSerializer.Serialize(edit)); } catch (Exception ex) { Log("row-edit-save-error", new { ex.Message }); }
        RebuildAppsRow();
        Log("row-edit", new { id, inRow = AppInRow(id) });
    }

    void RefreshGridTicks()
    {
        foreach (var t in gridTicks)
        {
            if (!AppInRow(t.Key)) { t.Value.Hide(); continue; }
            // Just left of the (centred) name: the name's own width decides where.
            var (name, centerX, y) = gridTickAt[t.Key];
            int textW = (int)Math.Min(name.NaturalSize2D.Width, GridCellW + 20);
            t.Value.Position2D = new Position2D(Math.Max(centerX - (GridCellW + 20) / 2 - 26, centerX - textW / 2 - 30), y);
            t.Value.Show();
        }
    }

    // Down while moving a tile takes it out of the row.
    void RemoveMovingFromRow()
    {
        if (!moving || focused == null || focused.Key == TvTileId || FromVetroRow(focused.Key)) return;      // Vetro's tiles and inputs are taken out in Vetro
        string key = focused.Key, title = focused.Title;
        EndMove();
        ToggleRowApp(key, title, null);
        itemIndex = Math.Max(0, Math.Min(itemIndex, rows[0].Items.Count - 1));
        FocusItem();
    }

    // The installed app's own icon file, or null.
    static string OwnIcon(string id)
    {
        try { using (var info = ApplicationManager.GetInstalledApplication(id)) return !string.IsNullOrEmpty(info.IconPath) && File.Exists(info.IconPath) ? info.IconPath : null; }
        catch { return null; }
    }

    // Width of a Home row tile and the space between two: square and closer in the bar look.
    int AppTileW => prefs.AppsBar ? 110 : 196;
    int AppNamePad => prefs.AppsBar ? 110 : 40;      // how far the focused tile's name may reach past the tile on each side
    int AppTileGap => prefs.AppsBar ? 30 : 44;

    readonly Dictionary<string, AppDef> rowDefs = new Dictionary<string, AppDef>();

    void BuildAppsRow()
    {
        var apps = new[]
        {
            new AppDef { Id = "", Label = L.TelevisionInput, Word = "TV", From = "#2b313c", To = "#4a5262", Source = 0 },
            new AppDef { Id = "xvvl3S1TT1.TizenTubeStandalone", Label = "TizenTube", Logo = "youtube", From = "#e62117", To = "#e62117" },
            new AppDef { Id = "9Ur5IzDKqV.TizenYouTube", Label = "YouTube", Logo = "youtube", From = "#e62117", To = "#e62117" },
            new AppDef { Id = "com.samsung.tv.cobalt-yt", Label = "YouTube", Logo = "youtube", From = "#e62117", To = "#e62117" },
            new AppDef { Id = "5b8c3eb16b.BeamCTVDev", Label = "HBO Max", Logo = "max", From = "#002be7", To = "#002be7", Pad = new[] { 8f, 10f } },
            new AppDef { Id = "com.samsung.tv.aria-video", Label = "Apple TV", Logo = "appletv", From = "#1c1c1e", To = "#1c1c1e" },
            new AppDef { Id = "org.tizen.apple.apple-music", Label = "Apple Music", Logo = "applemusic", From = "#fa233b", To = "#fb5c74" },
            new AppDef { Id = "Ni8qUzRCU5.WinPlay", Label = "Win Play", Logo = "winplay", From = "#ff5a00", To = "#ff8a1f", Pad = new[] { 24f, 18f } },
            new AppDef { Id = "xPhIoKNVP9.ditu", Label = "ditu", Logo = "ditu.png", From = "#2a0f6b", To = "#4a1fb0", Pad = new[] { 30f, 14f }, OwnIconSquare = true },
            new AppDef { Id = "TayroLive1.Native", Label = "TayroLive TV", Logo = "tayrolive.png", From = "#2a0f6b", To = "#4a1fb0", Pad = new[] { 30f, 12f } },
            new AppDef { Id = "aWmkoMb0mM.RCNTV", Label = "Canal RCN", Logo = "rcn", From = "#0c7a74", To = "#1fb3aa", Pad = new[] { 24f, 22f } },
            new AppDef { Id = "org.tizen.netflix-app", Label = "Netflix", Logo = "netflix", From = "#141414", To = "#141414" },
            new AppDef { Id = "MCmYXNxgcu.DisneyPlus", Label = "Disney+", Logo = "disneyplus", From = "#091550", To = "#1f5bd8" },
            new AppDef { Id = "rJeHak5zRg.Spotify", Label = "Spotify", Logo = "spotify", From = "#121212", To = "#121212" },
            new AppDef { Id = "WSRedi0001.WorkspaceRedi", Label = "Workspace", Logo = "workspace", From = "#0c7f86", To = "#15b3a6", Pad = new[] { 16f, 30f } },
            new AppDef { Id = "org.tizen.browser", Label = "Internet", Logo = "browser", From = "#1f3a8a", To = "#2563eb", Pad = new[] { 24f, 36f } }
        };
        foreach (var a in apps) if (a.Id != "") knownApps[a.Id] = a;
        if (knownApps.TryGetValue("9Ur5IzDKqV.TizenYouTube", out var ytDef))
        {
            knownApps["com.samsung.tv.cobalt-yt"] = ytDef;
        }
        // Aliases for Samsung Workspace / Remote PC.
        if (knownApps.TryGetValue("WSRedi0001.WorkspaceRedi", out var wsDef))
        {
            knownApps["6261015084701"] = wsDef;
            knownApps["org.tizen.remotepc"] = wsDef;
            knownApps["com.samsung.tv.coba.pconscreen"] = wsDef;
        }
        rowDots.Clear(); rowDefs.Clear();
        var row = NewRow(L.DownloadedAppsRow);
        int x = Left;
        // Bar look (optional, after Vetro's launcher): square icons, closer together (no bar behind them: the squares are enough, 2026-12-18).
        bool bar = prefs.AppsBar;
        int TW = AppTileW, Gap = AppTileGap, R = bar ? 26 : 20;
        const int TH = 110;
        // Apps sorted alphabetically; custom saved order takes precedence.
        var cmp = L.Culture.CompareInfo;
        // Inputs (Fire TV, antenna) live under the Inputs icon at the top; the ones the owner pinned to Vetro's row also join it below.
        var shown = apps.Where(a => a.Id != "" && InstalledFast(a.Id)).ToList();
        if (shown.Any(a => a.Id == "9Ur5IzDKqV.TizenYouTube"))
            shown.RemoveAll(a => a.Id == "com.samsung.tv.cobalt-yt");
        // The user's own changes (hold OK on All apps, or Down while moving a tile): apps added to the row and apps taken out.
        var edit = ReadRowEdit();
        rowDefaultIds = new HashSet<string>(shown.Select(a => a.Id));
        foreach (var ex in edit.Added)
        {
            if (rowDefaultIds.Contains(ex.Id) || shown.Any(a => a.Id == ex.Id) || !InstalledQuick(ex.Id)) continue;      // not InstalledFast: its cache only knows the built-in apps
            knownApps.TryGetValue(ex.Id, out var kx);
            shown.Add(new AppDef { Id = ex.Id, Label = kx?.Label ?? ex.Label ?? ex.Id, Logo = kx?.Logo, Pad = kx?.Pad, From = kx?.From ?? "#232a36", To = kx?.To ?? "#2f3847",
                Icon = kx?.Logo == null ? ex.Icon : null, Word = (ex.Label ?? ex.Id).Substring(0, Math.Min(2, (ex.Label ?? ex.Id).Length)).ToUpperInvariant() });
        }
        shown.RemoveAll(a => edit.Hidden.Contains(a.Id));
#if TVS_LOCAL
        shown.Add(new AppDef { Id = TvTileId, Label = L.TabTv, From = "#1b1430", To = "#1b1430" });      // live TV tile, ordered like any app
#endif
        var abc = shown.OrderBy(a => a.Label, Comparer<string>.Create((p, q) => cmp.Compare(p, q, System.Globalization.CompareOptions.IgnoreCase))).ToList();
        // Vetro's row order is the base. The last change wins: a new order in Vetro replaces the one made here (hold OK), and
        // moving a tile here holds until Vetro's order changes again.
        Looks();
        vetroLooksDrawn = vetroLooksVersion;
        string vetroSig = string.Join("|", vetroOrder);
        if (vetroOrder.Count > 0 && vetroSig != (prefs.VetroOrderSeen ?? ""))
        {
            prefs.VetroOrderSeen = vetroSig; SavePrefs();
            try { File.Delete(OrderFile); } catch { }
            Log("vetro-order", new { n = vetroOrder.Count });
        }
        // Vetro's custom tiles (dashboard > Launcher > Tiles) that are in its row: OK hands the press to Vetro, which runs what the tile
        // does. They join at the end, as in Vetro, until its order places them; they are made, renamed and taken out in Vetro.
        abc.AddRange(vetroTiles.Select(t => new AppDef { Id = "tile:" + t.id, Label = t.label, From = "#2b313c", To = "#4a5262",
            Word = t.label.Substring(0, Math.Min(2, t.label.Length)).ToUpperInvariant() }));
        // The inputs the owner pinned to Vetro's row (its Sources page): OK switches to them, as in the Inputs menu.
        abc.AddRange(vetroRowInputs.Select(i => new AppDef { Id = "source:" + i.source, Label = i.label, Source = i.source, From = "#2b313c", To = "#4a5262" }));
        abc = LauncherLogic.OrderLike(abc, vetroOrder, KeyOf);
        var saved = ReadOrder();
        var ordered = saved.Count == 0 ? abc : abc.Where(a => saved.Contains(KeyOf(a))).OrderBy(a => saved.IndexOf(KeyOf(a))).Concat(abc.Where(a => !saved.Contains(KeyOf(a)))).ToList();
        // "Playing now" card first in the row, like Samsung Home: the last full-screen app, or the external input the TV
        // is on (after a cold boot there is no previous app yet). Running in the background => "playing now", else "continue".
        continueId = PreviousApp();
        var curInput = CurrentInput();
        if (continueId == null && curInput != null) continueId = "org.tizen.tv-viewer";
        BootLog("continue-card", new { continueId, input = curInput?.name, source = CurrentSystemSource() });
        if (LauncherLogic.ShowContinueCard(continueId, curInput != null))
        {
            bool tv = continueId == "org.tizen.tv-viewer";
            bool running = false;
            try { running = tv ? curInput != null : ApplicationManager.IsRunning(continueId); } catch { }
            knownApps.TryGetValue(continueId, out var k);
            string raw = AppLabel(continueId);
            if (k == null) k = knownApps.Values.FirstOrDefault(d => string.Equals(d.Label, raw, StringComparison.OrdinalIgnoreCase));
            string label = tv ? (curInput?.name ?? L.ContinueTvLabel) : k?.Label ?? raw;
            string sub = running ? (L.IsSpanish ? "Reproduciendo ahora" : "Playing now") : L.WhereYouLeftOff;
            var card = new View { Size2D = new Size2D(TW, TH), CornerRadius = new Vector4(R, R, R, R), BackgroundColor = Hex(k?.From ?? (tv ? "#2b313c" : "#1C1335")), BorderlineWidth = RingW, BorderlineColor = new Color(0, 0, 0, 0), BorderlineOffset = 2 };
            card.PivotPoint = new Position(.5f, .5f, .5f); card.PositionUsesPivotPoint = true; card.Position = new Position(x + TW / 2, TH / 2, 0);
            if (k != null) card.Add(new View { Size2D = new Size2D(TW, TH), Background = Gradient(k.From, k.To, R) });
            if (k?.Logo != null)
            {
                float py = k.Pad != null ? k.Pad[0] : 26f, px = k.Pad != null ? k.Pad[1] : 22f;
                int mx = bar ? 12 : (int)(TW * px / 100), my = bar ? 12 : (int)(TH * py / 100);
                card.Add(new ImageView { ResourceUrl = root + "tiles/" + (k.Logo.Contains(".") ? k.Logo : k.Logo + ".svg"), Position2D = new Position2D(mx, my), Size2D = new Size2D(TW - 2 * mx, TH - 2 * my), FittingMode = FittingModeType.ShrinkToFit });
            }
            else { var w = Label(tv ? "TV" : label, 0, 0, TW, TH, tv ? 34 : 24, Text, tv ? DisplayFont : UiFont, tv ? "extraBold" : "semiBold"); w.HorizontalAlignment = HorizontalAlignment.Center; card.Add(w); }
            var mark = new View { Position2D = new Position2D(TW - 38, TH - 38), Size2D = new Size2D(30, 30), CornerRadius = new Vector4(15, 15, 15, 15), BackgroundColor = new Color(0, 0, 0, 0.45f) };
            mark.Add(new ImageView { ResourceUrl = root + "icons/resume.svg", Position2D = new Position2D(3, 3), Size2D = new Size2D(24, 24) });
            card.Add(mark);
            row.Track.Add(card);
            row.Track.Add(new View { Position2D = new Position2D(x + TW + 21, 20), Size2D = new Size2D(2, TH - 40), BackgroundColor = new Color(1, 1, 1, 0.18f) });
            string target = continueId; var inp = curInput;
            row.Items.Add(new Item { Key = "continue", Card = card, Title = tv ? (inp != null ? (inp.Value.port == inp.Value.name ? inp.Value.name : inp.Value.name + "  ·  " + inp.Value.port) : L.TelevisionInput) : label, Sub = sub, X = x, W = TW,
                Open = () => { try { if (tv && inp != null) LaunchTvViewer(inp.Value.source, inp.Value.name); else Launch(target); RecordUse(ProviderOfApp(target)); } catch (Exception ex) { Log("continue-error", new { ex.Message }); } } });
            x += TW + Gap;
        }
        foreach (var a in ordered)
        {
            // Card draws rounded corners and focus ring; gradient sits in a child view. Avoids per-frame Gaussian blur shadows.
            var card = new View { Size2D = new Size2D(TW, TH), CornerRadius = new Vector4(R, R, R, R), BackgroundColor = Hex(a.From), BorderlineWidth = RingW, BorderlineColor = new Color(0, 0, 0, 0), BorderlineOffset = 2 };
            var fill = new View { Size2D = new Size2D(TW, TH), Background = Gradient(a.From, a.To, R) };
            gradients.Add(fill);
            card.Add(fill);
            card.PivotPoint = new Position(.5f, .5f, .5f); card.PositionUsesPivotPoint = true; card.Position = new Position(x + TW / 2, TH / 2, 0);
            string ownIcon = LookIcon(a.Id) ?? (bar && a.OwnIconSquare ? OwnIcon(a.Id) : null);      // see FillAppsGrid
            if (a.Id == TvTileId) { tvTile = card; RefreshTvTile(); }
            else if (IsVetroInput(a.Id) && ownIcon == null)
            {
                // A pinned input without a picture of its own: the Inputs icon over its name, like the All apps tile.
                card.Add(new ImageView { ResourceUrl = root + "icons/inputs-light.svg", Position2D = new Position2D((TW - 40) / 2, 18), Size2D = new Size2D(40, 40) });
                var il = Label(a.Label, 6, 64, TW - 12, 32, bar ? 17 : 21, Text, UiFont, "semiBold"); il.HorizontalAlignment = HorizontalAlignment.Center;
                card.Add(il);
            }
            else if (a.Logo != null && ownIcon == null)
            {
                float py = a.Pad != null ? a.Pad[0] : 26f, px = a.Pad != null ? a.Pad[1] : 22f;
                int mx = bar ? 12 : (int)(TW * px / 100), my = bar ? 12 : (int)(TH * py / 100);
                string file = a.Logo.Contains(".") ? a.Logo : a.Logo + ".svg";
                card.Add(new ImageView { ResourceUrl = root + "tiles/" + file, Position2D = new Position2D(mx, my), Size2D = new Size2D(TW - 2 * mx, TH - 2 * my), FittingMode = FittingModeType.ShrinkToFit });
            }
            else if ((ownIcon ?? a.Icon) != null && File.Exists(ownIcon ?? a.Icon))
            {
                // In the bar the app's own icon is the whole tile, like Vetro's; on a card it sits in the middle.
                bool glyph = LookGlyph(LookKey(a.Id)) && LookIcon(a.Id) != null;      // a white shape from Vetro's library: inset on the tile's colour
                bool whole = bar && !glyph;
                int side = glyph ? 68 : bar ? TH : 84;
                card.Add(new ImageView { ResourceUrl = ownIcon ?? a.Icon, Position2D = new Position2D((TW - side) / 2, (TH - side) / 2), Size2D = new Size2D(side, side), FittingMode = whole ? FittingModeType.ScaleToFill : FittingModeType.ShrinkToFit, DesiredWidth = side, DesiredHeight = side, CornerRadius = whole ? new Vector4(R, R, R, R) : new Vector4(0, 0, 0, 0) });
            }
            else
            {
                var w = Label(a.Word, 0, 0, TW, TH, 34, Text, DisplayFont, "extraBold");
                w.HorizontalAlignment = HorizontalAlignment.Center;
                card.Add(w);
                card.Add(new View { Position2D = new Position2D(TW - 24, 12), Size2D = new Size2D(12, 12), CornerRadius = new Vector4(6, 6, 6, 6), BackgroundColor = new Color(1, 1, 1, 0.45f) });
            }
            row.Track.Add(card);
            if (a.Id != TvTileId && !FromVetroRow(a.Id))
            {
                // Shown while the app is open (see RefreshRunningDots).
                var dot = new View { Size2D = new Size2D(24, 4), CornerRadius = new Vector4(2, 2, 2, 2), BackgroundColor = new Color(1, 1, 1, 0.75f) };
                dot.Hide();
                row.Track.Add(dot);
                rowDots[a.Id] = dot;
            }
            var def = a;
            // The Home bar over an app draws the same apps (TayroSmartTV.Overlay.cs). Not Vetro's tiles: opening from the bar closes the
            // app behind, and a tile may only turn the volume up or the lights off.
            if (!IsVetroTile(a.Id)) rowDefs[KeyOf(a)] = a;
            row.Items.Add(new Item { Key = KeyOf(a), Card = card, Title = LookName(a.Id) ?? a.Label, Sub = a.Source >= 0 && !IsVetroInput(a.Id) ? (a.Source == 0 ? L.AntennaSub : L.Hdmi1Sub) : "", X = x, W = TW, Open = a.Id == TvTileId ? (Action)OpenTvFromTile : IsVetroTile(a.Id) ? () => PressVetroTile(def) : () => OpenApp(def) });
            x += TW + Gap;
        }
        // Last tile opens the full Apps page.
        var allTile = new View { Size2D = new Size2D(TW, TH), CornerRadius = new Vector4(R, R, R, R), BackgroundColor = new Color(1, 1, 1, 0.12f), BorderlineWidth = RingW, BorderlineColor = new Color(0, 0, 0, 0), BorderlineOffset = 2 };
        allTile.PivotPoint = new Position(.5f, .5f, .5f); allTile.PositionUsesPivotPoint = true; allTile.Position = new Position(x + TW / 2, TH / 2, 0);
        allTile.Add(new ImageView { ResourceUrl = root + "icons/apps-light.svg", Position2D = new Position2D((TW - 40) / 2, 18), Size2D = new Size2D(40, 40) });
        var allLbl = Label(L.SeeAllApps, 0, 64, TW, 32, bar ? 17 : 21, Text, UiFont, "semiBold"); allLbl.HorizontalAlignment = HorizontalAlignment.Center;
        allTile.Add(allLbl);
        row.Track.Add(allTile);
        row.Items.Add(new Item { Key = "all", Card = allTile, Title = L.AllAppsTitle, Sub = "", X = x, W = TW, Open = OpenAllApps });
        x += TW + Gap;
        // Focused app label centered beneath the active tile in the apps row.
        appName = Label("", 0, bar ? 134 : 126, TW + 2 * AppNamePad, 32, 24, Text, UiFont, "semiBold");
        appName.HorizontalAlignment = HorizontalAlignment.Center;
        row.Track.Add(appName);
        row.H = 275;
        Layout();
        RefreshRunning();
    }

}
