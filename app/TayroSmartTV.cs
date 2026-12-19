/*
 * TayroSmart TV (native) — Native .NET 6 / Tizen NUI Home Launcher (Billboard layout).
 *
 * Purpose: Provide a fast, ad-free native NUI Home screen on Samsung Tizen TVs.
 * Single-stage architecture: header, hero (focused item + crossfading backdrop), apps row,
 * "Continue Watching" row, and per-service streaming rows read directly from Samsung's
 * local preview metadata feeds (libcontent-db-api.so.0) without any external companion service.
 *
 * Milestones (uptime at create, first frame, feeds loaded) and per-key frame gaps are posted to
 * the development log receiver on the local network (LogUrl). The network send is opt-in: it only happens when a
 * flag file named "devlog" exists in the app data dir (its content, if non-empty, overrides LogUrl).
 *
 * Rendering techniques derived from studying Samsung's official Home:
 * images decoded at the exact card dimensions and uploaded directly to the GPU, a LIFO priority
 * image queue for visible cards, focus updates touching only the two affected cards, Samsung's
 * ease-out curve and 1.1x zoom, zoom suppression while a directional key is held, a debounced
 * hero backdrop, and immediate startup rendering from disk-cached feeds before background refresh.
 */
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

public sealed partial class TayroSmartTV : NUIApplication
{
    const string LogUrl = "http://192.168.0.10:8099/log";   // dev only: telemetry log receiver on the host machine
    // 132 px on the left leaves clear breathing room between the navigation rail icons and the stage content.
    const int Left = 132, ScreenW = 1920, ScreenH = 1080;
    // Color themes: "purple" (default) and "apple" (neutral graphite). Themes only change colors; the layout and the
    // focus style are the same for both. Colors are read through T, so switching recolors live views (RecolorTree).
    sealed class Theme
    {
        public string Key; public Color Bg, Text, Muted, Brand, Ring, Accent, AccentSoft, Panel, Rail, Disc, Glass, Menu;
        public float TintR, TintG, TintB;
        public Color[] Tokens => new[] { Bg, Text, Muted, Brand, Accent, AccentSoft, Panel, Rail, Disc, Glass, Menu };
    }
    static readonly Theme Purple = new Theme
    {
        Key = "purple", Bg = new Color(0.059f, 0.039f, 0.122f, 1), Text = new Color(0.957f, 0.945f, 0.984f, 1), Muted = new Color(0.671f, 0.635f, 0.776f, 1),
        Brand = new Color(0.357f, 0.169f, 0.839f, 1), Ring = new Color(1, 1, 1, 0.9f), Accent = Hex("#8B5CF6"), AccentSoft = Hex("#C4B5FD"),
        Panel = Hex("#1C1335"), Rail = new Color(0.11f, 0.075f, 0.21f, 0.97f), Disc = new Color(0.059f, 0.039f, 0.122f, 0.62f),
        Glass = new Color(0.17f, 0.11f, 0.33f, 0.78f), Menu = new Color(0.13f, 0.09f, 0.25f, 0.96f),
        TintR = 0.05f, TintG = 0.04f, TintB = 0.08f
    };
    // Neutral graphite like the Apple TV app; translucent "glass" fills without real-time blur (blur costs GPU per frame).
    static readonly Theme Graphite = new Theme
    {
        Key = "graphite", Bg = new Color(0.137f, 0.137f, 0.145f, 1), Text = new Color(1, 1, 1, 1), Muted = new Color(0.62f, 0.62f, 0.65f, 1),
        Brand = new Color(0.27f, 0.27f, 0.29f, 1), Ring = new Color(1, 1, 1, 0.35f), Accent = Hex("#0A84FF"), AccentSoft = Hex("#64D2FF"),
        Panel = new Color(0.2f, 0.2f, 0.21f, 0.96f), Rail = new Color(0.16f, 0.16f, 0.17f, 0.94f), Disc = new Color(0.3f, 0.3f, 0.31f, 0.55f),
        Glass = new Color(0.24f, 0.24f, 0.26f, 0.78f), Menu = new Color(0.2f, 0.2f, 0.21f, 0.96f),
        TintR = 0.0f, TintG = 0.0f, TintB = 0.0f
    };
    // Focus is a lift without an outline ring, for every theme.
    // Focus: a lift and a thin white outline (no shadow: even a pre-rendered one costs fill on every move).
    const float FocusLift = 1.16f;
    const int RingW = 3;
    static readonly Color FocusRing = new Color(1, 1, 1, 0.95f);
    static Theme T = Purple;
    static Color Bg => T.Bg;
    static Color Text => T.Text;
    static Color Muted => T.Muted;
    static Color Brand => T.Brand;
    static Color Ring => T.Ring;
    static Color Accent => T.Accent;
    // "Live" indicator color (on-air dot and pill), the common red used for live broadcasts.
    static readonly Color LiveRed = Hex("#FF3B30"), LiveRedDark = Hex("#D70015");
    // Inter for UI body text; Inter Display for hero titles and brand typography.
    const string UiFont = "Inter", DisplayFont = "Inter Display";

    [DllImport("libcontent-db-api.so.0", CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr get_preview_metadata([MarshalAs(UnmanagedType.LPUTF8Str)] string package);
    [DllImport("libcontent-db-api.so.0", CallingConvention = CallingConvention.Cdecl)]
    static extern void finalize_json_bytes(IntPtr pointer);
    [DllImport("libvconf.so.0")] static extern IntPtr vconf_get_str(string key);
    [DllImport("libvconf.so.0")] static extern int vconf_get_int(string key, out int value);
    [DllImport("libc.so.6")] static extern void free(IntPtr p);
    [DllImport("libsource-api.so")] static extern int connect_source(int sourceType);

    static int CurrentSystemSource() => vconf_get_int("memory/system/source_type", out int v) == 0 ? v : -1;

    sealed class AppDef { public string Id, Label, Logo, Word, From, To, Icon; public int Source = -1; public float[] Pad; public bool OwnIconSquare; }
    sealed class Item
    {
        public View Card; public ImageView Img; public string Title, Sub, ImageUrl, App, ActionType, Action;
        public Action Open; public int X, W; public bool Loading, Dead; public string Local, Logo, Key;
    }
    sealed class Row { public string Title; public TextLabel TitleLbl; public List<Item> Items = new List<Item>(); public View Holder, Track; public int Y, H; public float ScrollX; }

    static readonly Dictionary<string, string[]> Providers = new Dictionary<string, string[]>
    {
        { "netflix",    new[] { "org.tizen.netflix-app", "org.tizen.netflix-app", "Netflix" } },
        { "max",        new[] { "5b8c3eb16b", "5b8c3eb16b.BeamCTVDev", "HBO Max" } },
        { "disneyplus", new[] { "MCmYXNxgcu", "MCmYXNxgcu.DisneyPlus", "Disney+" } },
        { "appletv",    new[] { "com.samsung.tv.aria-video", "com.samsung.tv.aria-video", "Apple TV" } },
        { "youtube",    new[] { "com.samsung.tv.cobalt-yt", "com.samsung.tv.cobalt-yt", "YouTube" } },
        { "spotify",    new[] { "rJeHak5zRg", "rJeHak5zRg.Spotify", "Spotify" } }
    };

    string root;
    readonly List<Row> rows = new List<Row>();
    readonly HttpClient http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    // Vetro, the root service on the same TV (optional): RAM, temperature, privacy and input names. See VetroClient.cs.
    VetroClient vetro;
    VetroClient Vetro => vetro ??= new VetroClient(http);
    readonly Stopwatch clock = Stopwatch.StartNew();
    View stage, rowsLayer;
    TextLabel heroTitle, clockLabel, weatherLabel, appName;
    ImageView heroLogo;
    View chipBar;
    readonly List<(View disc, ImageView icon, string name)> headerItems = new List<(View, ImageView, string)>();
    View tabs;
    readonly ImageView[] heroImgs = new ImageView[2];
    int heroFront;
    int rowIndex, itemIndex;
    string cacheDir, feedCache;
    int lastKeyAt;
    Item focused;

    const int CardW = 296, CardH = 166, HeroW = 1340, HeroH = 760;
    static float FocusScale => FocusLift;
    const int ClipTop = 470;
    const int ClipY = 0;
    // Samsung's scroll curve: a strong ease-out.
    static AlphaFunction EaseOut() { return new AlphaFunction(new Vector2(0.14f, 1f), new Vector2(0.34f, 1f)); }

    [DllImport("libc.so.6")] static extern int setenv(string name, string value, int overwrite);

    // Cold-boot timing: uptime at process Main, before and after the NUI constructor, and at OnCreate.
    static double mainUp, ctorStartUp, ctorEndUp;
    static int boostResult = int.MinValue;

    // CPU boost for this process, the same request Samsung Home (csfs) makes in its constructor on cold boot
    // (Tizen.TV.System.Boost: framework 7, generic event 3, cgroup 5, sched RR).
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct BoostGenericInfo { public int frameworkType, genericEvent, group, sched; public uint boostingTimeMs; }
    [DllImport("/usr/lib/libcapi-boost-tv.so.0.0.1", EntryPoint = "boost_request_by_pid")]
    static extern int boost_request_by_pid(int pid, ref BoostGenericInfo info);

    static void BoostStartup(uint ms)
    {
        try
        {
            var info = new BoostGenericInfo { frameworkType = 7, genericEvent = 3, group = 5, sched = 1, boostingTimeMs = ms };
            boostResult = boost_request_by_pid(Environment.ProcessId, ref info);
        }
        catch { boostResult = -9999; }
    }

    public TayroSmartTV() : base("", WindowMode.Transparent) { ctorEndUp = Uptime(); }

    uint tvsHintId, aspectHintId, animHintId;

    static void Main(string[] args)
    {
        mainUp = Uptime();
        AppDomain.CurrentDomain.UnhandledException += (s, e) => CrashLog("unhandled", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (s, e) => { CrashLog("unobserved-task", e.Exception); e.SetObserved(); };
        if (mainUp > 0 && mainUp < 180) BoostStartup(15000);
        ctorStartUp = Uptime();
        using (var app = new TayroSmartTV()) app.Run(args);
    }

    // Appends unhandled exceptions to <data dir>/crash.log (truncated above 256 KB). The data dir is resolved lazily
    // because it is not available before the application is constructed; any failure is swallowed.
    static void CrashLog(string kind, Exception ex)
    {
        try
        {
            var path = Path.Combine(Application.Current.DirectoryInfo.Data, "crash.log");
            lock (recentLogs)
            {
                if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024) File.Delete(path);
                File.AppendAllText(path, DateTime.UtcNow.ToString("o") + " " + kind + ": " + (ex?.ToString() ?? "null") + "\n");
            }
        }
        catch { }
    }

    // Image cache housekeeping, run once at startup off the UI thread: drop files older than 30 days, then oldest-first
    // until the folder is under ~200 MB. LiveShelf.Image writes into the same folder, so it is covered too.
    void PruneImageCache()
    {
        var dir = cacheDir;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(15000);      // after first frame
                const long Cap = 200L * 1024 * 1024;
                int removed = 0; long freed = 0;
                var files = new System.IO.DirectoryInfo(dir).GetFiles();
                long total = files.Sum(f => f.Length);
                var doomed = new HashSet<string>(LauncherLogic.SelectPrune(files.Select(f => (f.Name, f.LastWriteTimeUtc, f.Length)), DateTime.UtcNow, TimeSpan.FromDays(30), Cap, TimeSpan.FromHours(1)));
                foreach (var f in files.Where(f => doomed.Contains(f.Name)))
                {
                    try { var len = f.Length; f.Delete(); removed++; freed += len; total -= len; } catch { }
                }
                Log("img-prune", new { removed, freed, remaining = total });
            }
            catch (Exception ex) { Log("img-prune-error", new { ex.Message }); }
        });
    }

    // ---------- Lifecycle & Stage Initialization

    // Start-up timing marks (ms since OnCreate began), logged once with the first frame.
    readonly List<string> createMarks = new List<string>();
    readonly Stopwatch createClock = Stopwatch.StartNew();
    void Mk(string what) { createMarks.Add(what + "=" + createClock.ElapsedMilliseconds); }

    protected override void OnCreate()
    {
        createClock.Restart();
        base.OnCreate();
        // Cold boot: fonts, prefs and window hints took ~9 s before the brand cover could paint, and nothing renders
        // until OnCreate returns. Show the brand image (res/splash.png, no fonts needed) first and finish on the next tick.
        coldBoot = Uptime() is double up && up > 0 && up < 180;
        if (coldBoot)
        {
            bootCover = new ImageView
            {
                ResourceUrl = Application.Current.DirectoryInfo.Resource + "splash.png",
                Size2D = new Size2D(ScreenW, ScreenH), SynchronousLoading = true
            };
            Window.Default.Add(bootCover);
            try { Window.Default.Show(); Window.Default.Raise(); } catch { }
            try { File.Delete(Path.Combine(Application.Current.DirectoryInfo.Data, "boot-log.jsonl")); } catch { }
            Mk("cover");
            BootLog("cover-on", new { mainUp, ctorEndUp, procStartTicks = ProcessStartUptime() });
            SetNewHome(true, "cold-boot");
            MuteSourceDuringBoot();
            WatchBootSource();
            var next = Keep(new Timer(50));
            next.Tick += (o, e) => { Drop(next); FinishCreate(); return false; };
            next.Start();
            return;
        }
        FinishCreate();
    }

    void FinishCreate()
    {
        try { VisualFactory.Instance.UsePreCompiledShader(); Mk("shaders"); } catch (Exception ex) { Log("shaders-error", new { ex.Message }); }
        L.Init(); Mk("init");
        BootLog("created", new { uptime = Uptime(), mainUp, ctorStartUp, ctorEndUp,
            procStartTicks = ProcessStartUptime(), boostResult, lang = L.DetectedCode, es = L.IsSpanish });
        root = Application.Current.DirectoryInfo.Resource;
        cacheDir = Path.Combine(Application.Current.DirectoryInfo.Data, "img");
        feedCache = Path.Combine(Application.Current.DirectoryInfo.Data, "feeds.json");
        Directory.CreateDirectory(cacheDir);
        FontClient.Instance.AddCustomFontDirectory(root + "fonts"); Mk("fonts");
        LoadPrefs();
        LoadUsage(); Mk("prefs");
        PruneImageCache();
        try
        {
            Window.Default.SetTransparency(true);
            Window.Default.AddAuxiliaryHint("wm.hwc.window", "1");
            Window.Default.AddAuxiliaryHint("wm.hwc.dynamic_opaque_window", "0");
            animHintId = Window.Default.AddAuxiliaryHint("wm.video.animation.mode", "0 0 0 0 0");
            // Video-window mode for the whole time the app is in front: switching it when the TV page opens changed the
            // UI colors and flashed the screen (step 3 of the attach). Released in OnPause, restored in OnResume.
            tvsHintId = Window.Default.AddAuxiliaryHint("wm.tvs.win.use.tvs", "1");
            aspectHintId = Window.Default.AddAuxiliaryHint("wm.video.ignore.regular.aspect.ratio", "1");
        }
        catch (Exception ex) { Log("wm-hints-error", new { ex.Message }); }
        SetOpaque(true);
        Mk("hints");
        // The window stays transparent; the opaque stage paints the UI, and only the TV cutout lets the video through.
        Window.Default.BackgroundColor = new Color(0, 0, 0, 0);
        Window.Default.KeyEvent += OnKey;

        stage = new View { Size2D = new Size2D(ScreenW, ScreenH), BackgroundColor = Bg };
        Window.Default.Add(stage);
        try { Window.Default.Show(); Window.Default.Raise(); } catch { }

        // Cold boot (TV just powered on): the TV is saturated for a minute and building Home took 8 s of black screen.
        // Paint a plain cover with the brand first (it renders as soon as OnCreate returns), ask to come to the front
        // now, and build the rest a moment later. Weather and the content feeds wait until the boot has settled.
        if (coldBoot)
        {
            bootCover.RaiseToTop();     // painted in OnCreate; keep it above the empty stage until BuildUi is done
            if (!IsSelf("com.samsung.tv.csfs"))     // inside csfs we set current_fullscreen_appid ourselves (SignalFirstScreen)
            SelfRaiseAfterBoot();
            if (!IsSelf("com.samsung.tv.csfs"))
            {
            // Ask once right now too: the timers above only fire after BuildUi, which keeps the UI thread busy ~8 s.
            try
            {
                var ac = new AppControl { ApplicationId = Application.Current.ApplicationInfo.ApplicationId, Operation = "http://tizen.org/appcontrol/operation/default" };
                ac.ExtraData.Add("SkipReload", "Yes");
                AppControl.SendLaunchRequest(ac);
            }
            catch { }
            }
            Log("boot-cover", new { up = Uptime() });
            var later = Keep(new Timer(400));      // give the cover a frame and the raise request a moment first
            later.Tick += (o2, e2) => { Drop(later); BuildUi(); return false; };
            later.Start();
            return;
        }
        BuildUi();
    }

    bool coldBoot, uiReady;
    View bootCover;

    void BuildUi()
    {
        // Background wallpaper with readability tint underneath the stage layers.
        wallImg = new ImageView { Size2D = new Size2D(ScreenW, ScreenH), DesiredWidth = ScreenW, DesiredHeight = ScreenH, SynchronousLoading = false, Opacity = 0 };
        wallImg.ResourceReady += (o, e) => { var a = new Animation(400); a.AnimateTo(wallImg, "Opacity", 1f); a.Play(); };
        wallTint = new View { Size2D = new Size2D(ScreenW, ScreenH), BackgroundColor = TintColor() };
        stage.Add(wallImg); stage.Add(wallTint);
        ApplyWallpaper(); Mk("wallpaper");
        var rotate = Keep(new Timer(15 * 60 * 1000));
        rotate.Tick += (o, e) => { if (prefs.Wallpaper == "rotate") { wallIndex++; ApplyWallpaper(); } return true; };
        rotate.Start();

        // Two stacked hero image views so incoming backdrops crossfade smoothly over the previous one. The artwork stays
        // fixed as the page background (dimmed while browsing the rows); only the shelf's text scrolls away.
        for (int i = 0; i < 2; i++)
        {
            heroImgs[i] = new ImageView { Position2D = new Position2D(580, 0), Size2D = new Size2D(HeroW, HeroH), FittingMode = FittingModeType.ScaleToFill, Opacity = 0, DesiredWidth = HeroW, DesiredHeight = HeroH, FastTrackUploading = true, SynchronousLoading = false };
            stage.Add(heroImgs[i]);
        }
        scrim = new ImageView { ResourceUrl = root + "scrim.png", Size2D = new Size2D(ScreenW, ScreenH) };
        stage.Add(scrim);
        rowsDim = new View { Size2D = new Size2D(ScreenW, ScreenH), BackgroundColor = new Color(Bg.R, Bg.G, Bg.B, 0.78f), Opacity = 0 };
        stage.Add(rowsDim);
        shelf = new View { Size2D = new Size2D(ScreenW, ScreenH) };
        stage.Add(shelf);

        BuildHeader(); Mk("header");

        // Hero metadata layout: service logo at y=150, main title at y=180, metadata chips at y=333.
        heroLogo = new ImageView { Position2D = new Position2D(Left, 150), Size2D = new Size2D(160, 34), Opacity = 0 };
        heroLogo.ResourceReady += (o, e) =>
        {
            var n = heroLogo.NaturalSize2D;
            if (n.Height > 0) heroLogo.Size2D = new Size2D(Math.Min(240, n.Width * 34 / n.Height), 34);
            heroLogo.Opacity = 1;
        };
        shelf.Add(heroLogo);
        heroTitle = Label("", Left, 180, 1500, 150, 112, Text, DisplayFont, "bold");
        heroTitle.Ellipsis = false;
        heroTitle.TextShadow = new TextShadow(new Color(0, 0, 0, 0.35f), new Vector2(0, 2), 0);
        shelf.Add(heroTitle);
        chipBar = new View { Position2D = new Position2D(Left, 333), Size2D = new Size2D(1400, 40) };
        shelf.Add(chipBar);
        BuildShelfChrome(); Mk("shelf");
        ApplyThemeLook(); Mk("theme");

        // Rows live in a clipped viewport under the hero so vertical scrolling never overlaps the hero or header.
        // 30 px of top headroom preserves the focused card's 1.1x zoom and focus ring.
        rowsClip = new View { Position2D = new Position2D(0, ClipY), Size2D = new Size2D(ScreenW, ScreenH - ClipY), ClippingMode = ClippingModeType.ClipChildren };
        stage.Add(rowsClip);
        rowsLayer = new View { Position2D = new Position2D(0, ShelfRowsTop), Size2D = new Size2D(ScreenW, 2400) };
        rowsClip.Add(rowsLayer);

        BuildAppsRow(); Mk("apps");
        BuildFeedRows(ReadFeedCache(), "cache"); Mk("feed");
        if (Simple) ApplyLayout();
        FocusItem(true); Mk("focus");
        var tick = Keep(new Timer(30000));
        tick.Tick += (s, e) => { clockLabel.Text = ClockText(); UpdateClockPill(); UpdateNightDim(); if (radioView != null && radioView.Visibility) { radioClock.Text = ClockText(); radioDate.Text = RadioDateText(); } RefreshTvTile(); return true; };
        tick.Start();
        UpdateNightDim();
        if (coldBoot) { var w = Keep(new Timer(15000)); w.Tick += (o3, e3) => { Drop(w); LoadWeather(); return false; }; w.Start(); }
        else LoadWeather();
        Mk("weather");
        // Vetro's input names, read once Vetro has had time to start after a cold boot (it is optional and fails quietly).
        { var vi = Keep(new Timer(coldBoot ? 30000u : 2000u)); vi.Tick += (o4, e4) => { Drop(vi); RefreshVetroInputs(); return false; }; vi.Start(); }

        fullCover = new View
        {
            Position2D = new Position2D(0, 0),
            Size2D = new Size2D(ScreenW, ScreenH),
            BackgroundColor = new Color(0, 0, 0, 1),
            Opacity = 0f
        };
        fullCover.Hide();
        Window.Default.Add(fullCover);

        Window.Default.AddFrameUpdateCallback(probe, stage);
        Window.Default.Show(); Mk("show");
        BootLog("first-frame", new { ms = clock.ElapsedMilliseconds, marks = string.Join(" ", createMarks) });
        SignalFirstScreen();
        BuildSide();
        FocusShelf(true);
        if (coldBoot) { var f = Keep(new Timer(10000)); f.Tick += (o3, e3) => { Drop(f); LoadFeeds(); return false; }; f.Start(); }
        else LoadFeeds();
        RefreshInstalledInBackground();
        PreloadPages();
        // The background-launch notice (__K_BG_LAUNCH) arrives up to 13 s after the first frame on a loaded boot; if we are
        // still not in front 1.5 s after it, start the self-raise right away instead of waiting for that notice.
        var early = Keep(new Timer(1500));
        early.Tick += (o, e) => { Drop(early); if (!bootRaised && !resumedOnce && !IsSelf("com.samsung.tv.csfs")) { Log("boot-raise-early"); SelfRaiseAfterBoot(); } return false; };
        early.Start();
        StartSaverWatch();
        StartIdleAppWatch();
        RefreshShardTiles();
        ShowSplash();
        WatchPower();
        uiReady = true;
        PrepareFloatBarSoon();       // FloatBar.cs: the first Home over an app then shows its bar at once
        // The start-up screen (same background and brand, logo already in place) is now on top: the plain cover can go.
        if (bootCover != null) { Window.Default.Remove(bootCover); bootCover.Dispose(); bootCover = null; BootLog("cover-off"); }
    }

    bool paused;
    int lastHomeAt = -100000, openedTvAt = -100000;
    bool resumeWhileOpening;     // OnResume stood aside for an app still opening: the Home key then does the work it skipped

    protected override void OnPause()
    {
        base.OnPause();
        paused = true; overlayArmed = true; resumeWhileOpening = false; weAreInFront = false;
        HideOpeningVeil("pause");
        SetNewHome(false, "pause");      // another app or input takes the screen: let its sound and picture through
        HideSaver();
        StopHeroVideo(park: false);      // the release below takes the video
        shelfTimer?.Stop();      // no artwork swaps while another app is in front
#if TVS_LOCAL
        if (tvFull) ExitFullscreen(false);
#endif
        StopLiveVideo(release: true);
        SetVideoWindowMode(false);
        if (IsSelf("com.samsung.tv.csfs")) vconf_set_int("memory/eden/activate_status", 0);
        Log("pause");
        StartHomeWait();                 // the next Home may be handed to us instead of launching us (FloatBar.cs)
    }

    // Pressing the remote's Home button relaunches us: close any open overlay and return to the Home apps row.
    protected override void OnResume()
    {
        base.OnResume();
        // Showing the floating bar resumes us about 50 ms later (2026-12-18): not a return, the app stays in front and playing.
        if (barInFloat && Environment.TickCount - overlayAt < 3000) { Log("resume-while-float", new { ms = Environment.TickCount - overlayAt }); return; }
        if (barInFloat) LeaveOverlay("resume");
        StopHomeWait();
        PrepareFloatBarSoon();
        bootRaised = true; resumedOnce = true;
        if (OverlayHandles("resume")) return;      // experiment, off unless <data>/overlaytest exists
        // Resumed within 12 s of opening an app, without the Home key: the app is still opening, not leaving. YouTube goes
        // through a small launcher app; when that one closes we come back for a moment while YouTube starts in the background,
        // and treating that as Home closed YouTube before it showed (Home closed apps then):
        // it had to be opened several times (2026-12-18). Stay out of the way; the app takes the front when it is ready.
        if (uiReady && Environment.TickCount - launchedAt < 12000 && Environment.TickCount - lastHomeAt > 1500)
        {
            int ms = Environment.TickCount - launchedAt;
            if (lastLaunch != null && !handedBack && ms < 3000)
            {
                // Within 3 s: that app's splash just closed. Give it the front back (once).
                handedBack = true;
                Log("hand-back", new { app = lastLaunch.ApplicationId, ms });
                try { AppControl.SendLaunchRequest(lastLaunch); } catch { }
                return;
            }
            resumeWhileOpening = true;
            Log("resume-while-opening", new { ms, app = lastLaunched });
            if (lastLaunched != null) ShowOpeningVeil(lastLaunched);
            return;
        }
        if (IsSelf("com.samsung.tv.csfs")) vconf_set_int("memory/eden/activate_status", 1);
        weAreInFront = true;      // a real return to Home (an app was left with Back, or closed)
        RefreshShardTiles();
        SetNewHome(true, "resume");
        RefreshRunning();
        if (!uiReady) return;
        ApplyLooksIfChanged();
        SetVideoWindowMode(true);
        // Coming back from a store an app may have been installed or removed; otherwise the list is re-read rarely.
        bool fromStore = lastLaunched != null && lastLaunched.IndexOf("store", StringComparison.OrdinalIgnoreCase) >= 0;
        RefreshAppsIfChanged(fromStore ? 0 : 600000);
        if (powerOnPending) { paused = false; PowerOn("resume after power-on"); }
        PrepareVideo("resume");     // Home is back: re-attach the muted video plane released in OnPause
        if (!inViewer && !playingBehind)
        {
            stage.Opacity = 1f; SetOpaque(true);
            try { Window.Default.Show(); Window.Default.Raise(); } catch { }
        }
        var prev = PreviousApp();
        int sysSrc = CurrentSystemSource();
        Log("resume", new { previous = prev, paused, inViewer, sysSrc });
#if TVS_LOCAL
        if (Environment.TickCount - lastHomeAt > 800 && (prev == "org.tizen.tv-viewer" || inViewer || (paused && sysSrc == 0 && lastSource != 13)) && !playingBehind) BackToHome(prev);
#endif
        paused = false;
    }

    // Process is going away: stop our timers and give the video plane back, like OnPause. http is not disposed: background tasks may still use it.
    protected override void OnTerminate()
    {
        try
        {
            foreach (var t in liveTimers.ToList()) { try { t.Stop(); } catch { } }
            StopLiveVideo(release: true);
            SetVideoWindowMode(false);
        }
        catch { }
        base.OnTerminate();
    }

    protected override void OnAppControlReceived(AppControlReceivedEventArgs e)
    {
        base.OnAppControlReceived(e);
        string v = null, prevApp = null;
        try
        {
            var keys = e.ReceivedAppControl.ExtraData.GetKeys().ToList();
            if (keys.Contains("autopilot")) v = e.ReceivedAppControl.ExtraData.Get<string>("autopilot");
            if (keys.Contains("__TVCONTEXT_PREV_APP__")) prevApp = e.ReceivedAppControl.ExtraData.Get<string>("__TVCONTEXT_PREV_APP__");
            Log("appcontrol", new { op = e.ReceivedAppControl.Operation, keys = string.Join(",", keys), prevApp,
                caller = e.ReceivedAppControl.CallerApplicationId, uptime = Uptime() });
            if (keys.Contains("__K_BG_LAUNCH")) SelfRaiseAfterBoot();
            // Samsung's sidebar and home.media connect to csfs' RPC port every 25 s; that is not the Home key.
            if (keys.Contains("__K_RPC_PORT")) return;
            // Our own raise request (SelfRaiseAfterBoot) is not the Home key either: rebuilding Home on it flickered the UI.
            if (keys.Count == 1 && keys[0] == "SkipReload") return;
        }
        catch (Exception ex) { Log("appcontrol-error", new { ex.Message }); }
        if (v != "1") { if (Environment.TickCount - autopilotAt > 15000) BackToHome(prevApp, homeKey: true); return; }
        autopilotAt = Environment.TickCount;
        string strip = "";
        try { if (e.ReceivedAppControl.ExtraData.GetKeys().Contains("strip")) strip = e.ReceivedAppControl.ExtraData.Get<string>("strip"); } catch { }
        // Strip flags: s=scrim, h=hero backdrops, g=tile gradients, t=header, x=hero text, c=content images
        if (strip.Contains('s')) scrim.Hide();
        if (strip.Contains('h')) foreach (var h in heroImgs) h.Hide();
        if (strip.Contains('g')) gradients.ForEach(g => g.Hide());
        if (strip.Contains('t')) headerViews.ForEach(g => g.Hide());
        if (strip.Contains('x')) { heroTitle.Hide(); chipBar.Hide(); heroLogo.Hide(); }
        if (strip.Contains('c')) foreach (var r in rows.Skip(1)) foreach (var it in r.Items) it.Img?.Hide();
        Log("strip", new { strip });
        var steps = new List<string>();
        steps.AddRange(Enumerable.Repeat("Down", 6)); steps.AddRange(Enumerable.Repeat("Up", 6));
        steps.Add("Down"); steps.AddRange(Enumerable.Repeat("Right", 8)); steps.AddRange(Enumerable.Repeat("Left", 8));
        steps.AddRange(Enumerable.Repeat("Down", 5)); steps.AddRange(Enumerable.Repeat("Up", 6));
        // Optional custom walk sequence ("Up,Right,Right,Return").
        int delay = 12000;
        try { if (e.ReceivedAppControl.ExtraData.GetKeys().Contains("walk")) { steps = e.ReceivedAppControl.ExtraData.Get<string>("walk").Split(',').ToList(); delay = 6000; } } catch { }
        int i = 0;
        var walk = Keep(new Timer(450));
        var wait = Keep(new Timer((uint)delay));
        wait.Tick += (o, a) => { Drop(wait); Log("autopilot start", new { steps = steps.Count }); walk.Start(); return false; };
        walk.Tick += (o, a) => { if (i >= steps.Count) { Drop(walk); Log("autopilot done"); return false; } Press(steps[i++]); return true; };
        wait.Start();
    }
}
