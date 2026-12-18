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
    // ---------- Header: brand on the left, Discover/Apps/TV tabs in the center, clock + weather on the right, and left navigation rail

    TextLabel brand;
    static string BrandMarkup() => "TayroSmart <color value='" + (T == Graphite ? "#9E9EA6" : "#8B5CF6") + "'>TV</color>";

    void BuildHeader()
    {
        brand = Label(BrandMarkup(), Left, 52, 520, 60, 38, Text, DisplayFont, "extraBold");
        brand.EnableMarkup = true;
        stage.Add(brand);
        headerViews.Add(brand);

#if TVS_LOCAL
        const int TabsW = 410;
#else
        const int TabsW = 304;
#endif
        tabs = new View { Position2D = new Position2D((ScreenW - TabsW) / 2, 48), Size2D = new Size2D(TabsW, 68), BackgroundColor = new Color(1, 1, 1, 0.06f), CornerRadius = new Vector4(34, 34, 34, 34) };
        AddTab(Simple ? L.TabHome : L.TabDiscover, 6, 166, true);
        AddTab(L.TabApps, 182, 116, false);
#if TVS_LOCAL
        AddTab(L.TabTv, 308, 96, false);
#endif
        stage.Add(tabs);
        headerViews.Add(tabs);

        clockLabel = Label(ClockText(), ScreenW - Left - 400, 38, 400, 44, 36, Text, UiFont, "semiBold");
        clockLabel.HorizontalAlignment = HorizontalAlignment.End;
        weatherLabel = Label("", ScreenW - Left - 400, 86, 400, 30, 22, new Color(Text.R, Text.G, Text.B, 0.85f), UiFont, "medium");
        weatherLabel.HorizontalAlignment = HorizontalAlignment.End;
        // Focus highlight behind clock + weather (pressing OK opens the full-screen Weather view).
        weatherFocus = new View { Position2D = new Position2D(ScreenW - Left - 300, 30), Size2D = new Size2D(320, 98), CornerRadius = new Vector4(16, 16, 16, 16), BackgroundColor = new Color(1, 1, 1, 0.08f), BorderlineWidth = 3, BorderlineColor = Ring, BorderlineOffset = 0 };
        weatherFocus.Hide();
        stage.Add(weatherFocus);
        stage.Add(clockLabel); stage.Add(weatherLabel);

        // Left rail: Inputs, Smart Hub, Settings. Expands into a labeled drawer when focused.
        railPanel = new View { Size2D = new Size2D(RailOpenW, ScreenH), BackgroundColor = T.Rail };
        railPanel.Hide();
        stage.Add(railPanel);
        int y = RailTop;
        foreach (var (name, title) in new[] { ("inputs", L.RailInputs), ("apps", L.RailSmartHub), ("gear", L.RailSettings) })
        {
            int x = 18;
            var disc = new View { Position2D = new Position2D(x, y), Size2D = new Size2D(60, 60), BackgroundColor = T.Disc, CornerRadius = new Vector4(30, 30, 30, 30), BorderlineWidth = 1, BorderlineColor = new Color(1, 1, 1, 0.22f) };
            disc.PivotPoint = new Position(.5f, .5f, .5f); disc.PositionUsesPivotPoint = true; disc.Position = new Position(x + 30, y + 30, 0);
            var icon = new ImageView { ResourceUrl = root + "icons/" + name + "-light.svg", Position2D = new Position2D(14, 14), Size2D = new Size2D(32, 32) };
            disc.Add(icon);
            stage.Add(disc);
            headerViews.Add(disc);
            headerItems.Add((disc, icon, name));
            var t = Label(title, 100, y, RailOpenW - 120, 60, 28, Text, UiFont, "medium");
            t.Hide();
            stage.Add(t);
            railLabels.Add(t);
            y += 84;
        }
    }

    const int RailTop = 420, RailOpenW = 340;
    View rowsClip;

    // The Apps and TV pages share the Home wallpaper; only Home's own stage views hide.
    void SetHomeContent(bool show)
    {
        foreach (var v in new View[] { rowsClip, heroTitle, chipBar, heroLogo, scrim }) { if (show) v.Show(); else v.Hide(); }
        foreach (var h in heroImgs) { if (show) h.Show(); else h.Hide(); }
        if (show) rowsDim.Show(); else rowsDim.Hide();
        shelf.PositionY = 0;
        foreach (var v in ShelfOnly) { if (show && featured.Count > 0) v.Show(); else v.Hide(); }
    }
    View railPanel;
    readonly List<TextLabel> railLabels = new List<TextLabel>();
    int railIndex = -1;

    // The old left rail is gone: its entry points (Inputs, Settings) open the floating menu.
    void FocusRail(int index)
    {
        railIndex = -1;
        if (index >= 0) FocusIcon(index == 2 ? 1 : 0);
    }

    readonly Dictionary<string, AppDef> knownApps = new Dictionary<string, AppDef>();
    readonly List<(View pill, TextLabel text, bool on)> tabPills = new List<(View, TextLabel, bool)>();

    void AddTab(string text, int x, int w, bool on)
    {
        var pill = new View { Position2D = new Position2D(x, 6), Size2D = new Size2D(w, 56), CornerRadius = new Vector4(28, 28, 28, 28), BackgroundColor = on ? Brand : new Color(0, 0, 0, 0) };
        var t = Label(text, 0, 0, w, 56, 26, on ? new Color(1, 1, 1, 1) : Muted, UiFont, on ? "semiBold" : "normal");
        t.HorizontalAlignment = HorizontalAlignment.Center;
        pill.Add(t);
        tabs.Add(pill);
        tabPills.Add((pill, t, on));
    }

    // Header focus: 0 Discover, 1 Apps, (optional 2 TV), then clock + weather. Rail discs are styled from railIndex.
    int headerIndex = -1;
    View weatherFocus;

    void FocusHeader(int index)
    {
        if (index >= 0) StopHeroVideo();
        if (index >= 0 && pillFocus) FocusIcon(-1);
        for (int i = 0; i < tabPills.Count; i++)
        {
            var (pill, t, on) = tabPills[i];
            bool f = i == index;
            pill.BorderlineWidth = 0;
            pill.BackgroundColor = f ? new Color(1, 1, 1, 1) : on ? Brand : new Color(0, 0, 0, 0);
            t.TextColor = f ? Bg : on ? new Color(1, 1, 1, 1) : Muted;
        }
        for (int i = 0; i < headerItems.Count; i++)
        {
            var (disc, icon, name) = headerItems[i];
            bool f = i == railIndex;
            disc.BackgroundColor = f ? Text : T.Disc;
            icon.ResourceUrl = root + "icons/" + name + (f ? "-dark.svg" : "-light.svg");
            disc.Scale = f ? new Vector3(1.1f, 1.1f, 1) : new Vector3(1, 1, 1);
        }
        {
            // Clock + weather: white pill only while focused (OK opens the Weather view).
            bool cf = index == tabPills.Count;
            weatherFocus.Hide();
            if (cf) { UpdateClockPill(); clockPill.Show(); } else clockPill.Hide();
            clockPill.BackgroundColor = new Color(1, 1, 1, 1);
            clockLabel.TextColor = cf ? Bg : Text;
            weatherLabel.TextColor = cf ? new Color(Bg.R, Bg.G, Bg.B, 0.8f) : new Color(Text.R, Text.G, Text.B, 0.85f);
        }
        headerIndex = index;
    }

    // Header activation: tabs first, then clock + weather, followed by rail actions (Inputs, Smart Hub, Settings).
    void OpenHeader(int index)
    {
        int n = tabPills.Count;
        if (index < n)
        {
            string tabText = tabPills[index].text.Text;
            if (tabText == L.TabApps || index == 1) ShowAppsPage();
            else if (tabText == L.TabTv || index == 2) { fullAfterLive = prefs.TvOpenFull; ShowTvPage(false); }
            else { ShowHome(); ResetHomeScroll(); FocusHeader(index); }
        }
        else if (index == n) OpenWeather();
    }

    void SetTab(int on)
    {
        for (int i = 0; i < tabPills.Count; i++)
        {
            var (pill, t, _) = tabPills[i];
            tabPills[i] = (pill, t, i == on);
            pill.BackgroundColor = i == on ? Brand : new Color(0, 0, 0, 0);
            t.FontStyle = Weight(i == on ? "semiBold" : "normal");
        }
    }

    // ---------- Wallpaper: off, static photo/pattern, or 15-minute rotation

    static (string key, string title, string credit)[] Wallpapers => new[]
    {
        ("coast", L.WallCoast, "Anders Jilden"), ("valley-snow", L.WallValleySnow, "Jms"), ("forest", L.WallForest, "Johannes Plenio"),
        ("aurora", L.WallAurora, "Jonatan Pie"), ("night-sky", L.WallNightSky, "Jonatan Pie"), ("earth", L.WallEarth, "NASA"),
        ("milky-way", L.WallMilkyWay, "Stefan Stefancik"), ("kyoto", L.WallKyoto, "Su San Lee"), ("hills", L.WallHills, "Urban Vintage"),
        ("waterfall", L.WallWaterfall, "Wil Stewart")
    };
    ImageView wallImg; View wallTint;
    int wallIndex = DateTime.Now.Hour * 4 + DateTime.Now.Minute / 15;

    // With the TV page open the wallpaper lives inside the bands around the video cutout; a full-screen wallpaper
    // view would cover the video, so any change rebuilds the bands instead.
    void ApplyWallpaper()
    {
        ApplyWallpaperView();
        if (tvBands.Count > 0) BuildTvBands();
    }

    void ApplyWallpaperView()
    {
        string w = prefs.Wallpaper ?? "off";
        UpdateScrim();
        // Only Home has the shelf artwork covering the wallpaper; the Apps and TV pages always show the chosen one.
        bool homeVisible = (appsPage == null || !appsPage.Visibility) && (tvPage == null || !tvPage.Visibility);
        if (w == "off" || (featured.Count > 0 && homeVisible && !shelfShowsWallpaper)) { wallImg.Hide(); wallTint.Hide(); return; }
        var walls = Wallpapers;
        var key = w == "rotate" ? walls[wallIndex % walls.Length].key : w;
        SetWallImage(root + "wallpapers/" + key + ".jpg");
        // Patterns are already dark brand art; only photos need the readability tint.
        wallImg.Show();
        if (key.StartsWith("pattern-")) wallTint.Hide(); else wallTint.Show();
    }

    // Previews a wallpaper behind the settings panel without saving; leaving the page restores the chosen one.
    void PreviewWallpaper(string key)
    {
        SetWallImage(root + "wallpapers/" + key + ".jpg");
        wallImg.Show();
        if (key.StartsWith("pattern-")) wallTint.Hide(); else wallTint.Show();
        if (tvBands.Count > 0) BuildTvBands();
    }

    static (string key, string title)[] Patterns => new[] { ("pattern-circuit", L.PatternCircuit), ("pattern-grid", L.PatternGrid), ("pattern-dots", L.PatternDots) };

    // A new image file fades in once loaded; if the same file is already loaded, show it immediately.
    void SetWallImage(string url)
    {
        if (wallImg.ResourceUrl == url) { wallImg.Opacity = 1; return; }
        wallImg.Opacity = 0;
        wallImg.ResourceUrl = url;
    }

    string WallpaperName() => prefs.Wallpaper == "off" ? L.SolidColor : Patterns.Any(x => x.key == prefs.Wallpaper) ? Patterns.First(x => x.key == prefs.Wallpaper).title : prefs.Wallpaper == "rotate" ? L.Rotate15MinStatus : Wallpapers.FirstOrDefault(x => x.key == prefs.Wallpaper).title ?? "";

    List<SetRow> ThemeSettings() => new List<SetRow>
    {
        new SetRow { Label = L.ThemePurple, Check = () => T == Purple, Hint = L.ThemePurpleHint, Run = () => SetTheme(Purple) },
        new SetRow { Label = L.ThemeGraphite, Check = () => T == Graphite, Hint = L.ThemeGraphiteHint, Run = () => SetTheme(Graphite) }
    };

    void SetTheme(Theme next)
    {
        if (next == T) return;
        var from = T;
        T = next; prefs.Theme = next.Key; SavePrefs();
        RecolorTree(Window.Default.GetDefaultLayer(), from, next);
        ApplyThemeLook();
        ApplyWallpaper();
        ApplyLayout();          // rebuilds the rows and the tint with the new palette
        if (tvBands.Count > 0) BuildTvBands();
        SetTab(tabPills.FindIndex(p => p.on));
        FocusHeader(headerIndex);
        RefreshSet();
        Log("theme", new { next.Key });
    }

    // ---------- Home layout: top shelf (featured carousel), header icons and their floating card
    // The shelf holds the artwork, scrim, hero text, pill and clock. On Home it scrolls up together with the rows,
    // like the Apple TV app. Card focus never touches the shelf, so moving across rows does no text or image work.

    View shelf, shelfBadge, shelfBtn, shelfDots, menu, clockPill;
    ImageView shelfBtnIcon;
    View rowsDim;       // darkens the fixed artwork while the rows are scrolled up over it
    // Right-hand icon buttons: 0 Inputs, 1 Settings, 2 Control center. On screen, left to right: Control, Inputs, Settings.
    // iconIdx is the focused one (-1 none).
    readonly string[] iconNames = { "inputs", "gear", "control" };
    readonly View[] iconBtns = new View[3];
    readonly ImageView[] iconImgs = new ImageView[3];
    const int ControlIcon = 2;
    int iconIdx = -1;
    bool pillFocus => iconIdx >= 0;
    TextLabel pillLabel, shelfBadgeLbl, shelfDesc, shelfBtnLbl;
    bool shelfFocus;
    int shelfIdx, lastTitleRow = -2;
    readonly List<(Item it, string row)> featured = new List<(Item, string)>();
    Timer shelfTimer;
    const int ShelfRowsTop = 930, ShelfH = 1080;
    // Top of the focused row's title while browsing the rows (the shelf text above stays visible).
    const int RowAnchorY = 748;
    const float RowsDimLevel = 0.35f;
    static Color GlassFill => T.Glass;
    static Color ShelfBtnIdle => new Color(T.Bg.R, T.Bg.G, T.Bg.B, 0.82f);
    View[] ShelfOnly => new View[] { shelfBadge, shelfDesc, shelfBtn, shelfDots };

    void BuildShelfChrome()
    {
        for (int i = 0; i < 3; i++)
        {
            // Settings sits at the right edge, Inputs just left of it, the Control center left of that.
            var b = new View { Size2D = new Size2D(64, 64), CornerRadius = new Vector4(32, 32, 32, 32), BackgroundColor = GlassFill };
            b.PivotPoint = new Position(.5f, .5f, .5f); b.PositionUsesPivotPoint = true;
            b.Position = new Position(ScreenW - Left + 24 - 32 - (i == ControlIcon ? 2 : 1 - i) * 80, 84, 0);
            iconImgs[i] = new ImageView { ResourceUrl = root + "icons/" + iconNames[i] + "-light.svg", Position2D = new Position2D(14, 14), Size2D = new Size2D(36, 36) };
            b.Add(iconImgs[i]);
            shelf.Add(b);
            iconBtns[i] = b;
        }
        // How many apps are open, as a small badge on the Control icon (hidden at none).
        runTileSub = Label("", 42, -4, 26, 26, 16, new Color(1, 1, 1, 1), UiFont, "bold");
        runTileSub.HorizontalAlignment = HorizontalAlignment.Center; runTileSub.VerticalAlignment = VerticalAlignment.Center;
        runTileSub.BackgroundColor = Accent; runTileSub.CornerRadius = new Vector4(13, 13, 13, 13);
        runTileSub.Hide();
        iconBtns[ControlIcon].Add(runTileSub);
        pillLabel = Label("", 0, 0, 0, 0, 1, Text);

        shelfBadge = new View { Position2D = new Position2D(Left, 362), Size2D = new Size2D(200, 40), CornerRadius = new Vector4(12, 12, 12, 12), BackgroundColor = new Color(0.47f, 0.47f, 0.5f, 0.55f) };
        shelfBadgeLbl = Label("", 16, 0, 600, 40, 21, Text, UiFont, "semiBold");
        shelfBadge.Add(shelfBadgeLbl);
        shelf.Add(shelfBadge);

        shelfDesc = Label("", Left, 612, 1000, 40, 26, new Color(1, 1, 1, 0.72f), UiFont, "medium");
        shelf.Add(shelfDesc);

        shelfBtn = new View { Size2D = new Size2D(320, 72), CornerRadius = new Vector4(36, 36, 36, 36), BackgroundColor = ShelfBtnIdle, BorderlineWidth = 1.5f, BorderlineColor = new Color(1, 1, 1, 0.35f) };
        shelfBtn.PivotPoint = new Position(0, .5f, .5f); shelfBtn.PositionUsesPivotPoint = true; shelfBtn.Position = new Position(Left, 686, 0);
        shelfBtnIcon = new ImageView { ResourceUrl = root + "icons/play-light.svg", Position2D = new Position2D(30, 22), Size2D = new Size2D(28, 28) };
        shelfBtnLbl = Label("", 72, 0, 600, 72, 27, Text, UiFont, "semiBold");
        shelfBtn.Add(shelfBtnIcon); shelfBtn.Add(shelfBtnLbl);
        shelf.Add(shelfBtn);

        shelfDots = new View { Size2D = new Size2D(100, 32), CornerRadius = new Vector4(16, 16, 16, 16), BackgroundColor = new Color(0.24f, 0.24f, 0.26f, 0.6f) };
        shelf.Add(shelfDots);

        clockPill = new View { Position2D = new Position2D(ScreenW - Left - 300, 30), Size2D = new Size2D(320, 98), CornerRadius = new Vector4(26, 26, 26, 26), BackgroundColor = GlassFill };
        clockPill.Hide();

        shelfTimer = Keep(new Timer(9000));
        // Not while the remote is in use: the crossfade of two large images would compete with the focus animation.
        shelfTimer.Tick += (o, e) => { if (shelfFocus && Environment.TickCount - lastKeyAt > 2000) ShowShelf(shelfIdx + 1); return true; };
    }

    // Sizes the focus pill to the clock and weather text (right-aligned with them).
    void UpdateClockPill()
    {
        if (clockPill == null) return;
        int w = (int)Math.Max(clockLabel.NaturalSize.Width, weatherLabel.NaturalSize.Width) + 56;
        clockPill.Position2D = new Position2D(Left - 28, 30);
        clockPill.Size2D = new Size2D(w, 98);
    }

    void FocusIcon(int idx)
    {
        if (idx >= 0) FocusHeader(-1);
        var pa = new Motion(160) { DefaultAlphaFunction = EaseOut() };
        for (int i = 0; i < 3; i++)
        {
            bool on = i == idx, was = i == iconIdx;
            if (!on && !was) continue;
            iconBtns[i].BackgroundColor = on ? new Color(1, 1, 1, 1) : GlassFill;
            iconImgs[i].ResourceUrl = root + "icons/" + iconNames[i] + (on ? "-dark" : "-light") + ".svg";
            pa.AnimateTo(iconBtns[i], "Scale", on ? new Vector3(1.08f, 1.08f, 1) : new Vector3(1, 1, 1));
        }
        iconIdx = idx;
        pa.Play();
    }


    void ApplyThemeLook()
    {
        bool apple = true;
        foreach (var h in heroImgs)
        {
            h.Position2D = apple ? new Position2D(0, 0) : new Position2D(580, 0);
            h.Size2D = apple ? new Size2D(ScreenW, ShelfH) : new Size2D(HeroW, HeroH);
            // Decode with the view's aspect ratio so ScaleToFill crops instead of stretching.
            h.DesiredHeight = apple ? HeroW * ShelfH / ScreenW : HeroH;
        }
        scrim.ResourceUrl = root + "scrim-" + T.Key + ".png";
        scrim.Size2D = new Size2D(ScreenW, apple ? ShelfH : ScreenH);
        rowsDim.BackgroundColor = new Color(Bg.R, Bg.G, Bg.B, 0.78f);
        brand.Text = BrandMarkup();
        if (apple) brand.Hide(); else brand.Show();
        tabs.Show();
        foreach (var (disc, _, _) in headerItems) { if (apple) disc.Hide(); else disc.Show(); }
        foreach (var b in iconBtns) b.Show();
        // Clock, weather and tabs scroll away with the shelf on Home.
        foreach (var v in new View[] { clockPill, weatherFocus, clockLabel, weatherLabel, tabs })
        {
            var target = apple ? shelf : stage;
            if (v.GetParent() != target) { if (v.GetParent() is View pv) pv.Remove(v); target.Add(v); }
        }
        // Header pieces get a shadow / glass so they stay legible over bright artwork.
        clockPill.Hide();
        tabs.BackgroundColor = apple ? GlassFill : new Color(1, 1, 1, 0.06f);
        var shadow = apple ? new TextShadow(new Color(0, 0, 0, 0.55f), new Vector2(0, 2), 4) : null;
        clockLabel.TextShadow = shadow; weatherLabel.TextShadow = shadow;
        foreach (var l in new[] { clockLabel, weatherLabel })
        {
            l.PositionX = apple ? Left : ScreenW - Left - 400;
            l.HorizontalAlignment = apple ? HorizontalAlignment.Begin : HorizontalAlignment.End;
        }
        UpdateClockPill();
        heroLogo.PositionX = Left;
        LayoutShelf(!string.IsNullOrEmpty(shelfItem?.Logo));
        shelfBtn.BackgroundColor = shelfFocus ? new Color(1, 1, 1, 1) : ShelfBtnIdle;
        heroTitle.Opacity = 1;
        if (apple) chipBar.Hide(); else chipBar.Show();
        bool home = (appsPage == null || !appsPage.Visibility) && (tvPage == null || !tvPage.Visibility);
        foreach (var v in ShelfOnly) { if (apple && home) v.Show(); else v.Hide(); }
        shelf.PositionY = 0;
        if (rowsClip != null)
        {
            rowsClip.Position2D = new Position2D(0, ClipY);
            rowsClip.Size2D = new Size2D(ScreenW, ScreenH - ClipY);
            rowsLayer.PositionY = RowsTop() - ClipY;
        }
        RefreshFeatured(); TitleFocus(-1, true);
    }

    // Only the previous and the new focused row titles change color, so a focus move re-renders at most two labels.
    void TitleFocus(int r, bool all = false)
    {
        if (!all && r == lastTitleRow) return;
        for (int i = 0; i < rows.Count; i++)
        {
            if (!all && i != r && i != lastTitleRow) continue;
            if (rows[i].TitleLbl != null) rows[i].TitleLbl.TextColor = i == r ? Text : Muted;
        }
        lastTitleRow = r;
    }

    // Featured items: the first two cards of each content row, in row order.
    void RefreshFeatured()
    {
        var old = ShelfItem();
        bool wasEmpty = featured.Count == 0;
        featured.Clear();
        // "Reciente" repeats cards of the other rows, so it feeds the shelf only when it is the one row left: with no
        // shelf at all the apps row moved up and "Reciente" was cut off under it.
        var others = rows.Skip(1).Where(r => r.Title != L.RecentRow).ToList();
        foreach (var r in others.Count > 0 ? others : rows.Skip(1).ToList())
            foreach (var it in r.Items.Where(i => !string.IsNullOrEmpty(i.ImageUrl)).Take(2))
                if (featured.Count < 7) featured.Add((it, r.Title));
        if (wasEmpty != (featured.Count == 0))
        {
            ApplyWallpaper(); UpdateScrim();
            // The rest position depends on the shelf. Also while Settings is open (rows shown or hidden from there): the
            // apps row used to stay where the old layout had it, cut off at the bottom.
            if ((focused == null || setIndex >= 0) && rowIndex == 0 && rowsLayer != null) rowsLayer.PositionY = RowsTop() - ClipY;
        }
        int keep = featured.FindIndex(f => f.it == old);
        if (keep < 0 || old == null) ShowShelf(0); else if (keep >= 0) { shelfIdx = keep; UpdateDots(); }
    }

    Item ShelfItem() => featured.Count > 0 && shelfIdx < featured.Count ? featured[shelfIdx].it : null;

    string ServiceName(Item it) => it?.App != null && Providers.TryGetValue(it.App, out var p) ? p[2] : "";

    void ShowShelf(int i)
    {
        if (featured.Count == 0)
        {
            heroTitle.Text = ""; shelfDesc.Text = ""; heroLogo.Opacity = 0;
            ShowBackdrop(null);
            foreach (var v in new View[] { shelfBadge, shelfBtn, shelfDots }) v.Hide();
            return;
        }
        shelfIdx = ((i % featured.Count) + featured.Count) % featured.Count;
        var (it, rowTitle) = featured[shelfIdx];
        ShowShelfItem(it, rowTitle);
        UpdateDots();
        if (shelfFocus) { shelfTimer.Stop(); shelfTimer.Start(); }
    }

    // Fills the shelf (backdrop, badge, title, service, description, button) for one content item.
    void ShowShelfItem(Item it, string rowTitle)
    {
        shelfItem = it;
        if (it.Local != null) ShowBackdrop(it);
        if (shelfShowsWallpaper)
        {
            // Hide the wallpaper again once the artwork has faded in over it (no flash of the plain background).
            shelfShowsWallpaper = false;
            var t = Keep(new Timer(320));
            t.Tick += (o, e) => { Drop(t); if (!shelfShowsWallpaper) ApplyWallpaper(); return false; };
            t.Start();
        }
        shelfBadgeLbl.Text = rowTitle;
        shelfBadge.Size2D = new Size2D((int)shelfBadgeLbl.NaturalSize.Width + 32, 40);
        heroTitle.Text = it.Title;
        SyncAppName();
        heroLogo.Opacity = 0;
        bool hasLogo = !string.IsNullOrEmpty(it.Logo);
        if (hasLogo) heroLogo.ResourceUrl = root + "tiles/" + it.Logo + ".svg";
        shelfDesc.Text = it.Sub ?? "";
        string svc = ServiceName(it);
        shelfBtnLbl.Text = svc.Length > 0 ? L.OpenIn(svc) : L.Open;
        shelfBtn.Size2D = new Size2D(72 + (int)shelfBtnLbl.NaturalSize.Width + 36, 72);
        LayoutShelf(hasLogo);
        bool home = (appsPage == null || !appsPage.Visibility) && (tvPage == null || !tvPage.Visibility);
        if (home) { shelfBadge.Show(); shelfBtn.Show(); if (shelfFocus) shelfDots.Show(); else shelfDots.Hide(); }
    }

    Item shelfItem;
    Timer followTimer;
    bool shelfShowsWallpaper;     // an app with nothing published is shown over the wallpaper instead of artwork

    // While browsing the rows the shelf shows the focused element: the card itself, or for an app tile the first
    // item that app publishes (its own top shelf), or just the app's name when it publishes nothing. Updated only
    // once focus rests for a moment, so fast moves do no text or image work.
    void FollowFocus(Item cur)
    {
        if (cur?.Key != TvTileId) StopHeroVideo();
        followTimer?.Stop();
        if (cur == null || featured.Count == 0 || shelfFocus) return;
        followItem = cur; followRow = rowIndex;
        // One timer for the life of the app, restarted on each press: a new native timer and closure per key press
        // cost time on the UI thread, and the ones stopped before they fired were never released.
        if (followTimer == null)
        {
            followTimer = Keep(new Timer(220));
            followTimer.Tick += (o, e) =>
            {
                var item = followItem; int r = followRow;
                if (item == null || focused != item || shelfFocus || r >= rows.Count) return false;
                if (r > 0) { if (item != shelfItem) ShowShelfItem(item, rows[r].Title); }
                else ShowAppShelf(item);
                shelfDots.Hide();
                return false;
            };
        }
        followTimer.Interval = holding ? 400u : 220u;
        followTimer.Start();
    }
    Item followItem;
    int followRow;

    // ----- Live TV tile in the apps row: the channel that is on (logo, name, program, still bars). No video here: the
    // video plane only shows through a fixed hole, and a hole following a moving, scaling tile would bring back the
    // flashes. Optionally (Settings) the shelf above plays the channel full screen, muted, while the tile has focus.
    const string TvTileId = "tayro.tv";
    View tvTile;

#if TVS_LOCAL
    TayroPrivate.TvsLocal.Channel TileChannel()
    {
        var list = KnownChannels();
        ulong id = lastTunedId != 0 ? lastTunedId : tvCurrent != 0 ? tvCurrent : tvPrefetchCurrent;
        return list.FirstOrDefault(c => c.Id == id) ?? list.FirstOrDefault();
    }
#endif

    // The input the TV is currently on, when it is one of the known external inputs (Samsung Home shows it as the
    // "playing now" card); null while the TV is on the tuner.
    (string name, string port, int source)? CurrentInput()
    {
        int src = CurrentSystemSource();
        foreach (var i in Inputs) if (i.source == src) return i;
        return null;
    }

#if TVS_LOCAL
    void RefreshTvTile()
    {
        if (tvTile == null) return;
        foreach (var v in tvTile.Children.ToList()) { tvTile.Remove(v); v.Dispose(); }
        int TW = AppTileW; const int TH = 110;
        tvTile.BackgroundColor = T.Panel;
        var ch = TileChannel();
        string logo = ChannelLogo(ch?.Name);
        if (prefs.AppsBar)
        {
            logo = logo ?? LookLivePicture();      // no logo for this channel: the picture the owner gave Live TV in Vetro
            // Square tile: no room for the programme, just the channel's logo (or "TV") and its number.
            if (logo != null) tvTile.Add(new ImageView { ResourceUrl = logo, Position2D = new Position2D(18, 16), Size2D = new Size2D(TW - 36, 48), FittingMode = FittingModeType.ShrinkToFit });
            else { var t = Label(L.TabTv, 0, 14, TW, 48, 32, Text, DisplayFont, "extraBold"); t.HorizontalAlignment = HorizontalAlignment.Center; tvTile.Add(t); }
            var n = Label(ch != null ? ch.Major.ToString() : "", 0, 66, TW, 30, 22, Muted, UiFont, "semiBold"); n.HorizontalAlignment = HorizontalAlignment.Center;
            tvTile.Add(n);
            return;
        }
        if (logo != null) tvTile.Add(new ImageView { ResourceUrl = logo, Position2D = new Position2D(14, 8), Size2D = new Size2D(64, 36), FittingMode = FittingModeType.ShrinkToFit });
        else tvTile.Add(Label(L.TabTv, 14, 6, 100, 40, 28, Text, DisplayFont, "extraBold"));
        // Still bars (no animation on Home) and the channel number, right-aligned on the first line.
        var eq = MakeEq();
        eq.Position2D = new Position2D(TW - 14 - EqW, 14);
        int i = 0; foreach (var b in eq.Children) b.Scale = new Vector3(1, new[] { 0.55f, 1f, 0.75f }[i++], 1);
        tvTile.Add(eq);
        if (ch != null)
        {
            var num = Label(ch.Major.ToString(), TW - 14 - EqW - 10 - 70, 6, 70, 40, 30, Text, DisplayFont, "bold");
            num.HorizontalAlignment = HorizontalAlignment.End;
            tvTile.Add(num);
        }
        tvTile.Add(Label(ch?.Name ?? L.LiveTvTitle, 14, 46, TW - 28, 24, 18, Text, UiFont, "semiBold"));
        tvTile.Add(Label(ch == null ? "" : TvSubText(ch), 14, 70, TW - 28, 20, 14, Muted, UiFont, "medium"));
        // Progress of the program on air.
        if (ch?.Start != null && ch.End != null && ch.End > ch.Start)
        {
            var (start, end) = EpgToday(ch.Start.Value, ch.End.Value);
            double f = Math.Clamp((DateTime.Now - start).TotalSeconds / (end - start).TotalSeconds, 0, 1);
            tvTile.Add(new View { Position2D = new Position2D(14, TH - 16), Size2D = new Size2D(TW - 28, 4), CornerRadius = new Vector4(2, 2, 2, 2), BackgroundColor = new Color(1, 1, 1, 0.16f) });
            tvTile.Add(new View { Position2D = new Position2D(14, TH - 16), Size2D = new Size2D(Math.Max(4, (int)((TW - 28) * f)), 4), CornerRadius = new Vector4(2, 2, 2, 2), BackgroundColor = Accent });
        }
    }

    void OpenTvFromTile()
    {
        StopHeroVideo();
        fullAfterLive = prefs.TvOpenFull;
        if (headerIndex >= 0) FocusHeader(-1);
        if (focused != null) UnfocusCard();
        ShowTvPage(true);
    }

    // Shelf for the TV tile: the channel and what is on, over the wallpaper (or the live channel, muted).
    void ShowTvShelf()
    {
        var ch = TileChannel();
        shelfItem = null;
        shelfShowsWallpaper = true;
        ApplyWallpaper();
        ShowBackdrop(null);
        shelfBadgeLbl.Text = L.OnAirBadge;
        shelfBadge.Size2D = new Size2D((int)shelfBadgeLbl.NaturalSize.Width + 32, 40);
        heroTitle.Text = ch?.Name ?? L.LiveTvTitle;
        heroLogo.Opacity = 0;
        shelfDesc.Text = ch == null ? "" : TvSubText(ch);
        shelfBtnLbl.Text = L.Watch;
        shelfBtn.Size2D = new Size2D(72 + (int)shelfBtnLbl.NaturalSize.Width + 36, 72);
        LayoutShelf(false);
        if (!prefs.HomeTvVideo) return;
        var t = Keep(new Timer(500));
        var tile = focused;
        t.Tick += (o, e) => { Drop(t); if (focused == tile && tile?.Key == TvTileId && rowIndex == 0) StartHeroVideo(); return false; };
        t.Start();
    }
#endif

    bool heroVideo;

    // The prepared (muted, attached) video is shown full screen without sound; the wallpaper fades out once it plays.
    void StartHeroVideo()
    {
#if TVS_LOCAL
        if (heroVideo || !videoParked || videoRouted || videoStarting || paused) return;
        var ch = TileChannel();
        if (ch == null || ch.Radio) return;      // radio has no picture
        heroVideo = true;
        try { if (animHintId != 0) Window.Default.SetAuxiliaryHintValue(animHintId, $"1 0 0 {ScreenW} {ScreenH}"); } catch { }
        ulong id = ch.Id;
        var task = Task.Run(() => TayroPrivate.TvsLocal.Switch(0, 0, ScreenW, ScreenH, id, audio: false, force: true));
        var poll = Keep(new Timer(50));
        poll.Tick += (o, e) =>
        {
            if (!task.IsCompleted) return true;
            Drop(poll);
            Log("hero-video", new { r = task.Result });
            if (!heroVideo || task.Result == null) { heroVideo = false; return false; }
            stage.BackgroundColor = new Color(0, 0, 0, 0);
            var a = new Animation(400);
            a.AnimateTo(wallImg, "Opacity", 0f);
            a.AnimateTo(wallTint, "Opacity", 0f);
            foreach (var h in heroImgs) a.AnimateTo(h, "Opacity", 0f);
            a.Play();
            return false;
        };
        poll.Start();
#endif
    }

    // Back to the wallpaper and a muted, parked video. park=false when the platform already released the video (pause).
    void StopHeroVideo(bool park = true)
    {
        if (!heroVideo) return;
        heroVideo = false;
        wallImg.Opacity = 1f; wallTint.Opacity = 1f;
        stage.BackgroundColor = Bg;
        ApplyWallpaper();
        try { if (animHintId != 0) Window.Default.SetAuxiliaryHintValue(animHintId, "0 0 0 0 0"); } catch { }
#if TVS_LOCAL
        if (park) Task.Run(() => TayroPrivate.TvsLocal.Park());
#endif
    }

    void ShowAppShelf(Item tile)
    {
        if (tile.Key == "all" || tile.Key == "running") return;
        if (tile.Key == TvTileId) { ShowTvShelf(); return; }
        knownApps.TryGetValue(tile.Key, out var def);
        string provider = def?.Logo == "max" ? "max" : def?.Logo;
        foreach (var r in rows.Skip(1))
            foreach (var it in r.Items)
                if (provider != null && it.App == provider && !string.IsNullOrEmpty(it.ImageUrl))
                {
                    if (it != shelfItem) ShowShelfItem(it, r.Title);
                    return;
                }
        // Nothing published by this app: a live "trending" pick for streaming and music apps, else its name over the wallpaper.
        if (shelfItem?.Key == "live:" + tile.Key) return;      // already showing this app's pick
        string liveKind = prefs.LiveShelf ? LiveKind(tile.Key, provider) : null;
        if (liveKind != null) LoadLiveShelf(tile, provider, liveKind);
        shelfItem = null;
        shelfShowsWallpaper = true;
        ApplyWallpaper();
        ShowBackdrop(null);
        shelfBadgeLbl.Text = L.AppBadge;
        shelfBadge.Size2D = new Size2D((int)shelfBadgeLbl.NaturalSize.Width + 32, 40);
        heroTitle.Text = tile.Title;
        SyncAppName();
        heroLogo.Opacity = 0;
        shelfDesc.Text = "";
        shelfBtnLbl.Text = L.Open;
        shelfBtn.Size2D = new Size2D(72 + (int)shelfBtnLbl.NaturalSize.Width + 36, 72);
        LayoutShelf(false);
    }

    // The name under the focused app tile is dropped while the shelf above already shows that same name in large type
    // ("Portada" with an app that publishes nothing): it read twice.
    void SyncAppName()
    {
        if (appName == null || rowIndex != 0 || focused == null || focused.Dead) return;
        appName.Text = !Simple && heroTitle.Text == focused.Title ? "" : focused.Title;
    }

}
