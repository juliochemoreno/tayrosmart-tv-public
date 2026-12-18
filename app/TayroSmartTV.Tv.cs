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
    // ---------- Live TV page (local-only module): channel list on the left, live broadcast preview & EPG on the right

    sealed class TvRowItem
    {
        public View Card, Badge, LiveDot;
        public TextLabel Num, Name, Sub;
        public ImageView RadioIcon;
        public ulong id;
        public string name;
        public bool HasLogo;
        public TextLabel Star;
    }

    // Broadcast logos are not sent over the air here, so the app ships its own, matched by channel name.
    static readonly (System.Text.RegularExpressions.Regex match, string file)[] ChannelLogos =
    {
        (new System.Text.RegularExpressions.Regex(@"caracol\s*radio", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "caracolradio"),
        (new System.Text.RegularExpressions.Regex(@"caracol", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "caracol"),
        (new System.Text.RegularExpressions.Regex(@"rcn\s*radio|alerta", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "rcnradio"),
        (new System.Text.RegularExpressions.Regex(@"rcn", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "rcn"),
        (new System.Text.RegularExpressions.Regex(@"\bblu\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "blu"),
        (new System.Text.RegularExpressions.Regex(@"la\s*fm", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "lafm"),
        (new System.Text.RegularExpressions.Regex(@"kalle", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "lakalle"),
        (new System.Text.RegularExpressions.Regex(@"mega", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "lamega"),
        (new System.Text.RegularExpressions.Regex(@"canal\s*(1|uno)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "canal1"),
        (new System.Text.RegularExpressions.Regex(@"se.al\s*col", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "senal"),
        (new System.Text.RegularExpressions.Regex(@"institucional", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "institucional"),
        (new System.Text.RegularExpressions.Regex(@"capital", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "capital"),
        (new System.Text.RegularExpressions.Regex(@"city", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "city"),
        (new System.Text.RegularExpressions.Regex(@"trece|canal\s*13", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "trece"),
        (new System.Text.RegularExpressions.Regex(@"teleantioquia", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "teleantioquia"),
        (new System.Text.RegularExpressions.Regex(@"telecaribe", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "telecaribe"),
        (new System.Text.RegularExpressions.Regex(@"telepac", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "telepacifico"),
        (new System.Text.RegularExpressions.Regex(@"\btro\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "tro"),
        (new System.Text.RegularExpressions.Regex(@"telecaf", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "telecafe"),
        (new System.Text.RegularExpressions.Regex(@"teleisla", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "teleislas"),
        (new System.Text.RegularExpressions.Regex(@"telemedell", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "telemedellin"),
        (new System.Text.RegularExpressions.Regex(@"radio\s*nacional", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "radionacional"),
        (new System.Text.RegularExpressions.Regex(@"radi.nica", System.Text.RegularExpressions.RegexOptions.IgnoreCase), "radionica"),
    };

    string ChannelLogo(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        foreach (var (m, f) in ChannelLogos) if (m.IsMatch(name)) return root + "channels/" + f + ".png";
        return null;
    }

    // Number badge, or the channel's logo with no tile (logos are white or full colour, made to read on dark).
    // A focused row is white, so there the logo gets a dark tile (LogoTile) behind it.
    static readonly Color NoTile = new Color(0, 0, 0, 0);
    Color LogoTile => new Color(T.Bg.R, T.Bg.G, T.Bg.B, 0.92f);

    static void FillChannelBadge(View badge, TextLabel num, string logo, int w, int h)
    {
        if (logo == null) return;
        badge.BackgroundColor = NoTile;
        num.Hide();
        badge.Add(new ImageView { ResourceUrl = logo, Position2D = new Position2D(6, 5), Size2D = new Size2D(w - 12, h - 10), FittingMode = FittingModeType.ShrinkToFit });
    }

    View tvPage, tvLayer, tvPanel, tvPreviewFrame;
    TextLabel tvCounter;
    Animation tvScrollAnim;
    readonly List<TvRowItem> tvItems = new List<TvRowItem>();
    int tvIndex = -1;
#if TVS_LOCAL
    ulong tvCurrentId => tvCurrent;
#else
    ulong tvCurrentId => 0;
#endif

    // Two-column guide layout: 9-row channel list on the left (656 px), 16:9 live video (960x540) + EPG card (960x260) on the right.
    const int TvListW = 656, TvRowH = 84, TvGap = 8, TvVisibleRows = 9;
    const int TvContentTop = 64, TvRightX = Left + TvListW + 32, TvPreviewW = 960, TvPreviewH = 540, TvCardH = 260;
    int tvLoad;
    Timer tuneHideTimer;
#if TVS_LOCAL
    readonly List<TayroPrivate.TvsLocal.Channel> tvChannels = new List<TayroPrivate.TvsLocal.Channel>();
#endif
    ulong tvCurrent, tvPreviewId, lastTunedId;
#if TVS_LOCAL
    int lastTunedAt = -100000;
#endif

    bool tvFocusList;
    bool tvAwaitRead;       // the list is drawn from cache; the preview waits for the fresh read of the current channel
    TextLabel tvSub;

    async void ShowTvPage(bool focusList = true)
    {
        TerminateBackgroundMediaApps();
        SetNewHome(false, "tv-page");    // the live preview needs the input's picture and sound
        StopHeroVideo();
        tvFocusList = focusList;
        ProbeMove("page-tv");
        int load = ++tvLoad;        // a newer open wins; an older one still waiting for channels stops
        openedTvPageAt = Environment.TickCount;
        chPressAt = openedTvPageAt; chKind = "entry";
        tuneHideTimer?.Stop();
        stage.Opacity = 1f; SetOpaque(true);
#if TVS_LOCAL
        ulong prevCurrent = lastTunedId != 0 ? lastTunedId : tvCurrent;
#endif
        int tab = tabPills.FindIndex(t => t.text.Text == L.TabTv);
        SetTab(tab); if (!focusList) FocusHeader(tab);
        appsPage?.Hide(); gridIndex = -1;
        SetHomeContent(false);
        // The page is built once and reused: rebuilding its labels on every visit stalled the first frame ~300 ms.
        bool reuse = tvPage != null && tvItems.Count > 0 && tvSub != null;
        if (reuse)
        {
            tvPage.Show(); tvPage.RaiseToTop();
            FocusTv(-1);
        }
        else
        {
            if (tvPage != null) { stage.Remove(tvPage); tvPage.Dispose(); }
            tvItems.Clear(); tvIndex = -1;
#if TVS_LOCAL
            tvClip = null;
#endif
            tvPage = new View { Position2D = new Position2D(0, 140), Size2D = new Size2D(ScreenW, ScreenH - 140) };
            stage.Add(tvPage);
            tvPage.Add(Label(L.LiveTvTitle, Left, 8, 480, 44, 34, Text, DisplayFont, "bold"));
            tvCounter = Label("", Left + TvListW - 140, 14, 140, 32, 22, Muted, UiFont, "semiBold");
            tvCounter.HorizontalAlignment = HorizontalAlignment.End;
            tvPage.Add(tvCounter);
            tvSub = Label(L.ReadingChannels, TvRightX, 14, TvPreviewW, 32, 22, Muted, UiFont, "medium");
            tvPage.Add(tvSub);
#if TVS_LOCAL
            tvPreviewFrame = new View { Position2D = new Position2D(TvRightX, TvContentTop), Size2D = new Size2D(TvPreviewW, TvPreviewH), BackgroundColor = new Color(0, 0, 0, 0), BorderlineWidth = 2, BorderlineColor = new Color(1, 1, 1, 0.22f) };
            // Black cover over the cutout so nothing stale shows through before the live video arrives (RevealPreview).
            tvCover = new View { Position2D = new Position2D(TvRightX, TvContentTop), Size2D = new Size2D(TvPreviewW, TvPreviewH), BackgroundColor = new Color(0, 0, 0, 1) };
            tvPage.Add(tvCover);
            tvPage.Add(tvPreviewFrame);
            // EPG and channel metadata card below the 16:9 preview cutout (sits on the opaque bottom band).
            tvPanel = new View { Position2D = new Position2D(TvRightX, TvContentTop + TvPreviewH + 20), Size2D = new Size2D(TvPreviewW, TvCardH), CornerRadius = new Vector4(24, 24, 24, 24), BackgroundColor = new Color(1, 1, 1, 0.06f), BorderlineWidth = 1, BorderlineColor = new Color(1, 1, 1, 0.14f) };
            tvPage.Add(tvPanel);
#endif
        }
        var sub = tvSub;
#if TVS_LOCAL
        // Draw at once from the last known channel list (previous visit or the startup prefetch), so the page and
        // its live-preview cutout appear in their final style immediately; the fresh read then updates in place.
        ApplyWallpaperView();      // the TV page shows the chosen wallpaper around the video
        EnterTvBackdrop(TvRightX, 140 + TvContentTop, TvPreviewW, TvPreviewH);
        // ApplyWallpaperView just showed the full-stage wallpaper again; with the bands already in place (re-entry) nothing
        // rebuilds them, so it would sit over the video hole. The bands carry the wallpaper while the TV page is open.
        if (tvBands.Count > 0) { wallImg.Hide(); wallTint.Hide(); scrim.Hide(); }
        // Clicking the TV tab again while the preview already plays must not bring the black cover back: nothing would
        // start the video again to fade it out (the guard in FocusTv sees it playing), leaving the preview black.
        if (!videoRouted) tvCover.Opacity = 1;
        tvPage.Opacity = 0;
        var fadeIn = new Animation(160) { DefaultAlphaFunction = EaseOut() };
        fadeIn.AnimateTo(tvPage, "Opacity", 1f);
        fadeIn.Play();
        tvAwaitRead = true;
        var cached = tvChannels.Count > 0 ? tvChannels.ToList() : tvPrefetch;
        if (cached != null) cached = SortForDisplay(cached);
        if (cached != null && cached.Count > 0)
        {
            if (prevCurrent == 0) prevCurrent = tvPrefetchCurrent;
            if (prevCurrent != 0 && cached.Any(c => c.Id == prevCurrent)) tvCurrent = prevCurrent;
            tvChannels.Clear(); tvChannels.AddRange(cached); RefreshSchedule();
            if (reuse && tvItems.Count == cached.Count) { UpdateTvLiveDots(); var cur = tvItems.FirstOrDefault(t => t.id == tvCurrent); if (cur != null) AnimateEq(cur.LiveDot, tvEqAnims); SelectTvStart(Math.Max(0, cached.FindIndex(c => c.Id == tvCurrent))); }
            else
            {
                if (tvClip != null) { tvPage.Remove(tvClip); tvClip.Dispose(); tvClip = null; }
                tvItems.Clear(); tvIndex = -1;
                BuildTvList(cached, sub, tvCurrent);
            }
        }
        var sw = Stopwatch.StartNew();
        var (channels, current, error) = await Task.Run(ReadChannels);
        if (error != null) Log("tv-read-error", new { error });
        if (tvPage == null || load != tvLoad) return;
        tvAwaitRead = false;
        Log("tv-read", new { ms = sw.ElapsedMilliseconds, n = channels.Count, cached = cached?.Count ?? 0 });
        if (error == null && channels.Count > 0) SaveChannelCache(channels);
        channels = SortForDisplay(channels);
        ulong focusedId = tvIndex >= 0 && tvIndex < tvChannels.Count ? tvChannels[tvIndex].Id : 0, shownCurrent = tvCurrent;
        if (prevCurrent != 0 && channels.Any(c => c.Id == prevCurrent) && (current == 0 || !channels.Any(c => c.Id == current) || Environment.TickCount - lastTunedAt < 15000))
            tvCurrent = prevCurrent;
        else if (current != 0 && channels.Any(c => c.Id == current))
            tvCurrent = current;
        else if (prevCurrent != 0)
            tvCurrent = prevCurrent;
        bool same = cached != null && tvItems.Count == channels.Count && cached.Select(c => c.Id).SequenceEqual(channels.Select(c => c.Id));
        tvChannels.Clear(); tvChannels.AddRange(channels); RefreshSchedule();
        if (same)
        {
            for (int i = 0; i < channels.Count; i++) { var t = TvSubText(channels[i]); if (tvItems[i].Sub.Text != t) tvItems[i].Sub.Text = t; }
            var summary = TvSummary(channels);
            if (sub.Text != summary) sub.Text = summary;
            if (tvCurrent != shownCurrent)
            {
                UpdateTvLiveDots();
                int ci = channels.FindIndex(c => c.Id == tvCurrent);
                if (ci >= 0 && tvIndex >= 0 && tvIndex == channels.FindIndex(c => c.Id == shownCurrent)) FocusTv(ci);     // follow the real channel if the user has not moved yet
            }
            else if (tvIndex >= 0 && (cached[tvIndex].Program != channels[tvIndex].Program || cached[tvIndex].Start != channels[tvIndex].Start)) ShowTvPanel(tvIndex);
            if (!videoRouted && !videoStarting) StartLiveVideo(tvCurrent);
            return;
        }
        if (tvClip != null) { tvPage.Remove(tvClip); tvClip.Dispose(); tvClip = null; }
        tvItems.Clear(); tvIndex = -1;
        BuildTvList(channels, sub, focusedId != 0 && channels.Any(c => c.Id == focusedId) ? focusedId : tvCurrent);
#else
        await Task.CompletedTask;
#endif
    }

#if TVS_LOCAL
    View tvClip;
    List<TayroPrivate.TvsLocal.Channel> tvPrefetch;
    ulong tvPrefetchCurrent;
    static readonly object tvsLock = new object();

    // TVService reads are serialized: the startup prefetch and a page open must not talk to it at the same time.
    static (List<TayroPrivate.TvsLocal.Channel>, ulong, string) ReadChannels() { lock (tvsLock) return TayroPrivate.TvsLocal.Read(); }

    static string TvSubText(TayroPrivate.TvsLocal.Channel c) => !string.IsNullOrWhiteSpace(c.Program) ? c.Program : (c.Radio ? L.RadioAudioOnly : L.AntennaSub);

    static string TvSummary(List<TayroPrivate.TvsLocal.Channel> list)
    {
        int radios = list.Count(c => c.Radio);
        return list.Count == 0 ? L.NoAntennaChannels : L.AntennaChannelSummary(list.Count - radios, radios);
    }

    // Reads the channel list once, a few seconds after startup, so the first TV page open has it ready.
    // The channel list and what each one was airing, kept on disk so the TV page and the number keys have them at once
    // after a restart; programs that have already ended are dropped when read back.
    string ChannelCacheFile => Path.Combine(Application.Current.DirectoryInfo.Data, "channels.json");
    static readonly JsonSerializerOptions FieldsJson = new JsonSerializerOptions { IncludeFields = true };

    void SaveChannelCache(List<TayroPrivate.TvsLocal.Channel> list)
    {
        try { LauncherLogic.WriteJsonAtomic(ChannelCacheFile, JsonSerializer.Serialize(list, FieldsJson)); } catch (Exception ex) { Log("channel-cache-save-error", new { ex.Message }); }
    }

    void LoadChannelCache()
    {
        try
        {
            if (tvPrefetch != null || !File.Exists(ChannelCacheFile)) return;
            var list = JsonSerializer.Deserialize<List<TayroPrivate.TvsLocal.Channel>>(File.ReadAllText(ChannelCacheFile), FieldsJson);
            if (list == null || list.Count == 0) return;
            foreach (var c in list)
                if (c.End == null || c.Start == null || EpgToday(c.Start.Value, c.End.Value).end < DateTime.Now) { c.Program = null; c.Start = null; c.End = null; }
            tvPrefetch = list;
        }
        catch (Exception ex) { Log("channel-cache-load-error", new { ex.Message }); }
    }

    void PrefetchChannels(uint delayMs = 5000)
    {
        LoadChannelCache();
        var t = Keep(new Timer(Math.Max(1u, delayMs)));
        t.Tick += (o, e) =>
        {
            Drop(t);
            var job = Task.Run(() =>
            {
                if (tvChannels.Count > 0) return;
                var (ch, cur, err) = ReadChannels();
                if (err == null && ch.Count > 0) { tvPrefetch = ch; tvPrefetchCurrent = cur; SaveChannelCache(ch); }
                Log("tv-prefetch", new { n = ch.Count, err });
            });
            // The TV tile shows the channel once the read is in (UI thread).
            var done = Keep(new Timer(200));
            done.Tick += (o2, e2) => { if (!job.IsCompleted) return true; Drop(done); RefreshTvTile(); return false; };
            done.Start();
            return false;
        };
        t.Start();
    }

    void BuildTvList(List<TayroPrivate.TvsLocal.Channel> list, TextLabel sub, ulong focusId)
    {
        sub.Text = TvSummary(list);
        int listH = TvVisibleRows * TvRowH + (TvVisibleRows - 1) * TvGap;
        tvClip = new View { Position2D = new Position2D(0, TvContentTop), Size2D = new Size2D(Left + TvListW + 20, listH), ClippingMode = ClippingModeType.ClipChildren };
        tvLayer = new View { Position2D = new Position2D(0, 0), Size2D = new Size2D(Left + TvListW + 20, Math.Max(listH, list.Count * (TvRowH + TvGap))) };
        tvClip.Add(tvLayer); tvPage.Add(tvClip);
        for (int i = 0; i < list.Count; i++)
        {
            var c = list[i];
            var row = new View { Position2D = new Position2D(Left, i * (TvRowH + TvGap)), Size2D = new Size2D(TvListW, TvRowH), CornerRadius = new Vector4(18, 18, 18, 18), BackgroundColor = new Color(1, 1, 1, 0.06f) };
            var badge = new View { Position2D = new Position2D(14, 14), Size2D = new Size2D(76, 56), CornerRadius = new Vector4(12, 12, 12, 12), BackgroundColor = new Color(1, 1, 1, 0.08f) };
            var numLbl = Label(c.Major.ToString(), 0, 0, 76, 56, 26, Text, DisplayFont, "bold");
            numLbl.HorizontalAlignment = HorizontalAlignment.Center;
            badge.Add(numLbl);
            row.Add(badge);
            string logo = ChannelLogo(c.Name);
            FillChannelBadge(badge, numLbl, logo, 76, 56);
            bool fav = IsFavorite(c.Id);
            var nameLbl = Label(logo != null ? c.Major + "   " + c.Name : c.Name, fav ? 136 : 106, 12, TvListW - 106 - 176 - (fav ? 30 : 0), 32, 24, Text, UiFont, "semiBold");
            row.Add(nameLbl);
            string subText = TvSubText(c);
            var subLbl = Label(subText, 106, 46, TvListW - 106 - 176, 26, 19, Muted, UiFont, "medium");
            row.Add(subLbl);
            ImageView radioIcon = null;
            if (c.Radio)
            {
                radioIcon = new ImageView { ResourceUrl = root + "icons/radio-light.svg", Position2D = new Position2D(TvListW - 76, (TvRowH - 28) / 2), Size2D = new Size2D(28, 28) };
                row.Add(radioIcon);
            }
            var liveTag = MakeEq();
            liveTag.Position2D = new Position2D(TvListW - 20 - EqW, (TvRowH - EqH) / 2);
            if (c.Id != tvCurrent) liveTag.Hide(); else AnimateEq(liveTag, tvEqAnims);
            row.Add(liveTag);
            var liveDot = liveTag;
            tvLayer.Add(row);
            // Favorites carry a star just before the name.
            var star = Label("★", 106, 12, 28, 32, 22, Hex("#FFD60A"), UiFont, "bold");
            if (!fav) star.Hide();
            row.Add(star);
            var item = new TvRowItem { Card = row, Badge = badge, LiveDot = liveDot, Num = numLbl, Name = nameLbl, Sub = subLbl, RadioIcon = radioIcon, id = c.Id, name = c.Name, HasLogo = logo != null, Star = star };
            PlaceRadioIcon(item, c.Id == tvCurrent);
            tvItems.Add(item);
        }
        if (list.Count > 0) SelectTvStart(Math.Max(0, list.FindIndex(c => c.Id == focusId)));
    }

    // Focuses the start channel, or — when the TV tab keeps focus — only selects it and starts its preview.
    void SelectTvStart(int start)
    {
        if (tvFocusList || headerIndex < 0) { FocusHeader(-1); FocusTv(start); return; }
        // Focus stays on the tabs: show the channel's card and preview; Down moves into the list.
        int maxTop = Math.Max(0, tvItems.Count - TvVisibleRows);
        tvLayer.PositionY = -Math.Clamp(start - TvVisibleRows / 2, 0, maxTop) * (TvRowH + TvGap);
        if (tvCounter != null) tvCounter.Text = (start + 1) + " / " + tvItems.Count;
        ShowTvPanel(start);
        if (!tvAwaitRead) StartLiveVideo(tvChannels[start].Id);
    }
#endif

    // Transparent cutout: makes the window alpha-transparent and frames the cutout with four opaque bands
    // so the broadcast video surface underneath is visible inside the preview rectangle.
    readonly List<View> tvBands = new List<View>();
    int tvCutX = TvRightX, tvCutY = 140 + TvContentTop, tvCutW = TvPreviewW, tvCutH = TvPreviewH;

    void EnterTvBackdrop(int hx, int hy, int hw, int hh)
    {
        if (tvBands.Count > 0 && tvCutX == hx && tvCutY == hy && tvCutW == hw && tvCutH == hh) return;
        tvCutX = hx; tvCutY = hy; tvCutW = hw; tvCutH = hh;
        LeaveTvBackdrop();
        stage.BackgroundColor = new Color(0, 0, 0, 0);
        BuildTvBands();
    }

    // The bands around the cutout keep the same wallpaper and tint as the rest of the app, so entering the TV page
    // does not switch the background. Rebuilt after a theme change so nothing new ends up covering the video.
    void BuildTvBands()
    {
        int hx = tvCutX, hy = tvCutY, hw = tvCutW, hh = tvCutH;
        foreach (var old in tvBands) { stage.Remove(old); old.Dispose(); }
        tvBands.Clear();
        bool wall = wallImg.Visibility && !string.IsNullOrEmpty(wallImg.ResourceUrl), tint = wallTint.Visibility;
        wallImg.Hide(); wallTint.Hide(); scrim.Hide();
        foreach (var (x, y, w, h) in new[] { (0, 0, ScreenW, hy), (0, hy + hh, ScreenW, ScreenH - hy - hh), (0, hy, hx, hh), (hx + hw, hy, ScreenW - hx - hw, hh) })
        {
            var b = new View { Position2D = new Position2D(x, y), Size2D = new Size2D(w, h), BackgroundColor = Bg, ClippingMode = ClippingModeType.ClipChildren };
            if (wall)
            {
                // Synchronous: the wallpaper texture is already cached, so all four bands appear in the same frame.
                b.Add(new ImageView { ResourceUrl = wallImg.ResourceUrl, Position2D = new Position2D(-x, -y), Size2D = new Size2D(ScreenW, ScreenH), DesiredWidth = ScreenW, DesiredHeight = ScreenH, SynchronousLoading = true });
                if (tint) b.Add(new View { Position2D = new Position2D(-x, -y), Size2D = new Size2D(ScreenW, ScreenH), BackgroundColor = wallTint.BackgroundColor });
            }
            stage.Add(b); b.LowerToBottom(); tvBands.Add(b);
        }
    }

    void LeaveTvBackdrop()
    {
        revealTimer?.Stop(); revealTimer = null;
        coverFadeAnim?.Stop(); coverFadeAnim = null;
        StopEq(tvEqAnims);      // the page is going away: no bars moving behind Home
        StopEq(radioPreviewAnims); radioPreview?.Hide();
        if (tvBands.Count == 0) return;
        foreach (var b in tvBands) { stage.Remove(b); b.Dispose(); }
        tvBands.Clear();
        try { if (animHintId != 0) Window.Default.SetAuxiliaryHintValue(animHintId, "0 0 0 0 0"); } catch { }
        stage.BackgroundColor = Bg;
        ApplyWallpaper();
        UpdateScrim();
    }

#if TVS_LOCAL
    void ShowTvPanel(int index)
    {
        if (tvPanel == null || index < 0 || index >= tvChannels.Count) return;
        foreach (var ch in tvPanel.Children.ToList()) { tvPanel.Remove(ch); ch.Dispose(); }
        var c = tvChannels[index];
        int w = TvPreviewW;
        bool onAir = c.Id == tvCurrent;

        // Top row: Channel number badge + Channel name on the left, On-Air / Radio status + Fullscreen action pill on the right.
        var chBadge = new View { Position2D = new Position2D(28, 22), Size2D = new Size2D(84, 52), CornerRadius = new Vector4(14, 14, 14, 14), BackgroundColor = Brand };
        var chNum = Label(c.Major.ToString(), 0, 0, 84, 52, 28, Text, DisplayFont, "bold");
        chNum.HorizontalAlignment = HorizontalAlignment.Center;
        chBadge.Add(chNum);
        tvPanel.Add(chBadge);
        // No logo here: the focused row in the list already shows it right next to this card.
        tvPanel.Add(Label(c.Name, 128, 22, 470, 52, 34, Text, DisplayFont, "bold"));

        // What OK / Right does here, sized to its text: "OK · Ver aquí", or "→ Pantalla completa" once it is playing.
        var actLbl = Label(TvActText(c.Id), 0, 0, 400, 38, 19, Text, UiFont, "semiBold");
        actLbl.HorizontalAlignment = HorizontalAlignment.Center;
        int actW = (int)actLbl.NaturalSize.Width + 40;
        actLbl.Size2D = new Size2D(actW, 38);
        var actPill = new View { Position2D = new Position2D(w - 28 - actW, 29), Size2D = new Size2D(actW, 38), CornerRadius = new Vector4(19, 19, 19, 19), BackgroundColor = new Color(1, 1, 1, 0.10f) };
        actPill.Add(actLbl);
        tvPanel.Add(actPill);
        tvActLbl = actLbl; tvActPill = actPill; tvActRight = w - 28;


        // Subtle divider between channel identity and EPG program details.
        tvPanel.Add(new View { Position2D = new Position2D(28, 92), Size2D = new Size2D(w - 56, 1), BackgroundColor = new Color(1, 1, 1, 0.10f) });

        if (!string.IsNullOrWhiteSpace(c.Program))
        {
            tvPanel.Add(Label(c.Program, 28, 108, w - 56, 40, 27, Text, UiFont, "semiBold"));
            if (c.Start.HasValue && c.End.HasValue && c.End > c.Start)
            {
                string hm(DateTime d) => prefs.Clock12 ? d.ToString("h:mm tt", L.Culture) : d.ToString("HH:mm");
                var (start, end) = EpgToday(c.Start.Value, c.End.Value);
                tvPanel.Add(Label(hm(start) + " – " + hm(end), 28, 160, 500, 30, 21, Muted, UiFont, "medium"));
                int rem = Math.Max(1, (int)Math.Ceiling((end - DateTime.Now).TotalMinutes));
                var remLbl = Label(L.RemainingMinutes(rem), w - 28 - 320, 160, 320, 30, 21, T.AccentSoft, UiFont, "semiBold");
                remLbl.HorizontalAlignment = HorizontalAlignment.End;
                tvPanel.Add(remLbl);
                double f = Math.Clamp((DateTime.Now - start).TotalSeconds / (end - start).TotalSeconds, 0, 1);
                tvPanel.Add(new View { Position2D = new Position2D(28, 206), Size2D = new Size2D(w - 56, 10), CornerRadius = new Vector4(5, 5, 5, 5), BackgroundColor = new Color(1, 1, 1, 0.14f) });
                tvPanel.Add(new View { Position2D = new Position2D(28, 206), Size2D = new Size2D(Math.Max(10, (int)((w - 56) * f)), 10), CornerRadius = new Vector4(5, 5, 5, 5), BackgroundColor = Accent });
            }
            else
            {
                tvPanel.Add(Label(L.DigitalBroadcastHint(c.Radio), 28, 162, w - 56, 30, 20, new Color(1, 1, 1, 0.55f), UiFont, "regular"));
                tvPanel.Add(new View { Position2D = new Position2D(28, 208), Size2D = new Size2D(w - 56, 8), CornerRadius = new Vector4(4, 4, 4, 4), BackgroundColor = new Color(1, 1, 1, 0.10f) });
                tvPanel.Add(new View { Position2D = new Position2D(28, 208), Size2D = new Size2D(180, 8), CornerRadius = new Vector4(4, 4, 4, 4), BackgroundColor = Accent });
            }
        }
        else
        {
            tvPanel.Add(Label(c.Radio ? L.RadioAudioOnly : L.NoProgramInfo, 28, 108, w - 56, 40, 25, Muted, UiFont, "medium"));
            tvPanel.Add(Label(L.DigitalBroadcastHint(c.Radio), 28, 162, w - 56, 30, 20, new Color(1, 1, 1, 0.55f), UiFont, "regular"));
            tvPanel.Add(new View { Position2D = new Position2D(28, 208), Size2D = new Size2D(w - 56, 8), CornerRadius = new Vector4(4, 4, 4, 4), BackgroundColor = new Color(1, 1, 1, 0.10f) });
            tvPanel.Add(new View { Position2D = new Position2D(28, 208), Size2D = new Size2D(180, 8), CornerRadius = new Vector4(4, 4, 4, 4), BackgroundColor = Accent });
        }
        // How to mark this channel, always visible under the card's content.
        tvPanel.Add(Label(IsFavorite(c.Id) ? L.HoldOkUnfavorite : L.HoldOkFavorite, 28, 226, w - 56, 28, 18, new Color(1, 1, 1, 0.6f), UiFont, "medium"));
    }

    const int LiveTagW = 104;

#endif

    // "On air" mark: three small red bars that move, like the radio screen's equalizer. Only the playing channel's
    // bars animate (one set per list), so the cost stays at a handful of animations.
    const int EqW = 23, EqH = 24;

    static View MakeEq()
    {
        var eq = new View { Size2D = new Size2D(EqW, EqH) };
        for (int i = 0; i < 3; i++)
            eq.Add(new View { Size2D = new Size2D(5, EqH), Position = new Position(i * 9 + 2.5f, EqH, 0), PivotPoint = new Position(0.5f, 1f, 0.5f), PositionUsesPivotPoint = true, CornerRadius = new Vector4(2.5f, 2.5f, 2.5f, 2.5f), BackgroundColor = LiveRed, Scale = new Vector3(1, 0.4f, 1) });
        return eq;
    }

    static void StopEq(List<Animation> store) { foreach (var a in store) a.Stop(); store.Clear(); }

    static void SetEqColor(View eq, Color c) { foreach (var b in eq.Children) b.BackgroundColor = c; }

    static void AnimateEq(View eq, List<Animation> store)
    {
        foreach (var a in store) a.Stop();
        store.Clear();
        int[] ms = { 520, 680, 600 };
        int i = 0;
        foreach (var b in eq.Children)
        {
            var a = new Animation(ms[i % 3]) { Looping = true, LoopingMode = Animation.LoopingModes.AutoReverse };
            a.AnimateTo(b, "Scale", new Vector3(1, i == 1 ? 1f : 0.85f, 1));
            a.Play(); store.Add(a); i++;
        }
    }

    readonly List<Animation> tvEqAnims = new List<Animation>(), fullEqAnims = new List<Animation>(), bannerEqAnims = new List<Animation>();

    // Radio icon: right edge when the row has no live tag, left of the tag otherwise.
    static void PlaceRadioIcon(TvRowItem it, bool live)
    {
        if (it.RadioIcon != null) it.RadioIcon.PositionX = live ? TvListW - 20 - EqW - 14 - 28 : TvListW - 20 - 28;
    }

#if TVS_LOCAL
    void UpdateTvLiveDots()
    {
        for (int i = 0; i < tvItems.Count; i++)
        {
            var it = tvItems[i];
            bool f = i == tvIndex;
            if (it.id == tvCurrent)
            {
                SetEqColor(it.LiveDot, f ? LiveRedDark : LiveRed);
                if (!it.LiveDot.Visibility) { it.LiveDot.Show(); AnimateEq(it.LiveDot, tvEqAnims); }
                PlaceRadioIcon(it, true);
            }
            else { it.LiveDot.Hide(); PlaceRadioIcon(it, false); }
        }
    }
#endif

    void OpenTvFromHome()
    {
        ShowTvPage(true);
    }

    void FocusTv(int index)
    {
        bool initial = tvIndex < 0 && index >= 0;
        for (int i = 0; i < tvItems.Count; i++)
        {
            var it = tvItems[i];
            bool f = i == index;
            it.Card.BackgroundColor = f ? new Color(1, 1, 1, 0.94f) : new Color(1, 1, 1, 0.06f);
            it.Badge.BackgroundColor = it.HasLogo ? (f ? LogoTile : NoTile) : f ? new Color(Brand.R, Brand.G, Brand.B, 0.16f) : new Color(1, 1, 1, 0.08f);
            it.Num.TextColor = f ? Brand : Text;
            it.Name.TextColor = f ? Bg : Text;
            it.Sub.TextColor = f ? new Color(0.24f, 0.18f, 0.38f, 0.88f) : Muted;
            if (it.RadioIcon != null) it.RadioIcon.ResourceUrl = root + "icons/radio-" + (f ? "dark" : "light") + ".svg";
            if (it.id == tvCurrentId)
            {
                SetEqColor(it.LiveDot, f ? LiveRedDark : LiveRed);
                if (!it.LiveDot.Visibility) { it.LiveDot.Show(); AnimateEq(it.LiveDot, tvEqAnims); }
                PlaceRadioIcon(it, true);
            }
            else { it.LiveDot.Hide(); PlaceRadioIcon(it, false); }
        }
        tvIndex = index;
        if (index < 0) return;
        if (tvCounter != null) tvCounter.Text = (index + 1) + " / " + tvItems.Count;
        int maxTop = Math.Max(0, tvItems.Count - TvVisibleRows);
        int topRow = Math.Clamp(index - TvVisibleRows / 2, 0, maxTop);
        float targetY = -topRow * (TvRowH + TvGap);
        tvScrollAnim?.Stop();
        if (initial || holding)
        {
            tvLayer.PositionY = targetY;
        }
        else
        {
            tvScrollAnim = new Motion(180) { DefaultAlphaFunction = EaseOut() };
            tvScrollAnim.AnimateTo(tvLayer, "PositionY", targetY);
            tvScrollAnim.Play();
        }
#if TVS_LOCAL
        ShowTvPanel(index);
        tvLastIndex = index;
        // Moving through the list only updates the info card; the preview keeps playing until OK is pressed.
        if (!videoRouted && !videoStarting && !tvAwaitRead) StartLiveVideo(tvCurrent != 0 ? tvCurrent : tvChannels[index].Id);
#endif
    }

    bool playingBehind, videoRouted;
    bool tvPreviewFocus;
    int tvLastIndex;
    TextLabel tvActLbl;
    View tvActPill;
    int tvActRight;

    string TvActText(ulong channelId) => tvPreviewFocus ? L.OkFullscreen : channelId == tvPreviewId && videoRouted ? L.RightFullscreen : L.OkToPreview;

    void UpdateTvAction(ulong channelId)
    {
        if (tvActLbl == null) return;
        tvActLbl.Text = TvActText(channelId);
        int actW = (int)tvActLbl.NaturalSize.Width + 40;
        tvActLbl.Size2D = new Size2D(actW, 38);
        tvActPill.Size2D = new Size2D(actW, 38);
        tvActPill.PositionX = tvActRight - actW;
    }

#if TVS_LOCAL
    // OK on a channel: play it in the preview (or, if it is already playing there, move focus to the preview).
    void PreviewChannel(int index)
    {
        if (index < 0 || index >= tvChannels.Count) return;
        ulong id = tvChannels[index].Id;
        if (id == tvPreviewId && videoRouted) { FocusPreview(true); return; }
        chPressAt = Environment.TickCount; chKind = "preview";
        tvCurrent = id;
        UpdateTvLiveDots();
        ShowTvPanel(index);
        tvPreviewId = id; UpdateRadioPreview();
        StartLiveVideo(id);
    }
#endif

    // Some broadcasters send the current program with a wrong date (e.g. ten years off) but the right time of day.
    // The present program is on now, so its times are moved to today (or yesterday, across midnight).
    static (DateTime start, DateTime end) EpgToday(DateTime start, DateTime end)
    {
        var now = DateTime.Now;
        if (start <= now && end > now) return (start, end);
        var len = end - start;
        var s = now.Date + start.TimeOfDay;
        if (s > now) s = s.AddDays(-1);
        return (s, s + len);
    }

    // The preview is focusable: OK there opens the channel full screen.
    void FocusPreview(bool on)
    {
        tvPreviewFocus = on;
        if (on) { tvLastIndex = Math.Max(0, tvIndex); FocusTv(-1); }
        if (tvPreviewFrame != null)
        {
            tvPreviewFrame.BorderlineWidth = on ? 6 : 2;
            tvPreviewFrame.BorderlineColor = on ? new Color(1, 1, 1, 1) : new Color(1, 1, 1, 0.22f);
        }
        UpdateTvAction(tvPreviewId);
    }

    // Connects the antenna source and routes broadcast video into our own window surface (see TvsLocal.RouteVideo).
    View tvCover;
    int openedTvPageAt;
    // Waits before attaching the preview video; the attach steps themselves are paced by TvsLocal.PaceMs.
    // How fast the TV preview attaches: wait before attaching, pause between attach steps, pause before unmuting.
    // Tried on the TV: these values show no flash (video in ~1.2 s); with no pauses at all the screen flashes.
    static readonly (int delay, int pace, int unmute) Pace = (150, 150, 400);
    static int TvVideoDelayMs => Pace.delay;
    bool videoStarting;
    ulong videoPending;

    // Fades the black cover out once the broadcast has had time to draw its first frames in the cutout.
    Timer revealTimer;
    Animation coverFadeAnim;

    // Stage 1 timing log (TV-PLAN): press (or page open) -> attach start -> attach done -> cover reveal start. The fade adds 220 ms.
    int chPressAt, chStartAt, chDoneAt; string chKind; bool chChanging;
    void LogChangeTime()
    {
        if (chPressAt == 0) return;
        int now = Environment.TickCount;
        Log("ch-time", new { kind = chKind, changing = chChanging, pressToStart = chStartAt - chPressAt, startToDone = chDoneAt - chStartAt, doneToReveal = now - chDoneAt, total = now - chPressAt });
        chPressAt = 0;
    }

    void RevealPreview()
    {
        var cover = tvCover;
        if (cover == null || cover.Opacity < 0.01f) return;
        revealTimer?.Stop();
        revealTimer = Keep(new Timer(220));
        revealTimer.Tick += (o, e) =>
        {
            Drop(revealTimer);
            revealTimer = null;
            if (cover != tvCover) return false;
            LogChangeTime();
            coverFadeAnim?.Stop();
            coverFadeAnim = new Animation(220) { DefaultAlphaFunction = EaseOut() };
            coverFadeAnim.AnimateTo(cover, "Opacity", 0f);
            coverFadeAnim.Play();
            return false;
        };
        revealTimer.Start();
    }

    View fullCover;
    Animation fullCoverFadeAnim;
    Timer fullRevealTimer;

    void RevealFullscreen()
    {
        var cover = fullCover;
        if (cover == null || cover.Opacity < 0.01f) return;
        fullRevealTimer?.Stop();
        fullRevealTimer = Keep(new Timer(200));
        fullRevealTimer.Tick += (o, e) =>
        {
            Drop(fullRevealTimer);
            fullRevealTimer = null;
            if (cover != fullCover || !tvFull) return false;
            LogChangeTime();
            fullCoverFadeAnim?.Stop();
            fullCoverFadeAnim = new Animation(220) { DefaultAlphaFunction = EaseOut() };
            fullCoverFadeAnim.AnimateTo(cover, "Opacity", 0f);
            fullCoverFadeAnim.Finished += (s, ev) => { if (cover.Opacity < 0.01f) cover.Hide(); };
            fullCoverFadeAnim.Play();
            return false;
        };
        fullRevealTimer.Start();
    }

    // NUI keeps GetNativeWindowHandler internal; it returns the Ecore window handle for surface lookup.
    IntPtr NativeWindow()
    {
        try
        {
            var m = typeof(Window).GetMethod("GetNativeWindowHandler", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            var h = m.Invoke(Window.Default, null);
            return h is IntPtr p ? p : h is System.Runtime.InteropServices.HandleRef hr ? hr.Handle : IntPtr.Zero;
        }
        catch (Exception ex) { Log("live-error", new { step = "window", ex.Message }); return IntPtr.Zero; }
    }

    Task prepareTask;
    int prepareRetries;

    // Coming back from the full-screen viewer, the viewer releases the video plane while it goes to the background.
    // Attaching before that finishes sometimes leaves our preview black, so the attach waits for it.
    int backFromViewerAt = -100000;
    const int ViewerReleaseMs = 900;

    // Attaches the muted video plane ahead of time (splash screen, or when Home comes back), so opening the TV page
    // later only tunes and unmutes, which does not flash.

    Task PrepareVideo(string why)
    {
#if TVS_LOCAL
        if (Environment.TickCount - backFromViewerAt < ViewerReleaseMs) return Task.CompletedTask;     // the page's own start attaches later
        if (videoRouted || videoParked || videoStarting || prepareTask != null) return prepareTask ?? Task.CompletedTask;
        IntPtr win = NativeWindow();
        if (win == IntPtr.Zero) return Task.CompletedTask;
        int cx = TvRightX, cy = 140 + TvContentTop, cw = TvPreviewW, ch = TvPreviewH;
        var typed = Task.Run(() => TayroPrivate.TvsLocal.Prepare(win, cx, cy, cw, ch)).ContinueWith(t =>
        {
            BootLog("live-prepare", new { why, r = t.Result });
            return t.Result;
        });
        prepareTask = typed;
        var done = prepareTask;
        var poll = Keep(new Timer(50));
        poll.Tick += (o, e) =>
        {
            if (!done.IsCompleted) return true;
            Drop(poll);
            if (prepareTask != done) return false;
            prepareTask = null;
            // The mutes did not take (seen on a cold start of the process with the TV viewer playing in front): the channel
            // would keep sounding behind Home. Try again shortly, a few times, instead of calling it parked.
            bool failed = typed.Status == TaskStatus.RanToCompletion && LauncherLogic.LiveMuteFailed(typed.Result);
            if (!failed || prepareRetries >= 4) { prepareRetries = 0; videoParked = true; return false; }
            prepareRetries++;
            var again = Keep(new Timer(1200));
            again.Tick += (o2, e2) =>
            {
                Drop(again);
                if (paused || videoRouted || videoStarting) return false;
                // Two failed tries: the video session itself is stale (the retries reuse it), so it is released and started anew.
                if (prepareRetries >= 2) Log("live-reset", new { r = TayroPrivate.TvsLocal.RouteVideo(IntPtr.Zero, false) });
                PrepareVideo(why + "-retry" + prepareRetries);
                return false;
            };
            again.Start();
            return false;
        };
        poll.Start();
        return done;
#else
        return Task.CompletedTask;
#endif
    }

    async void StartLiveVideo(ulong svcId = 0)
    {
#if TVS_LOCAL
        if (videoStarting) { videoPending = svcId != 0 ? svcId : tvCurrent; return; }
        videoStarting = true;
        lastSource = 0;
        if (prepareTask != null) await prepareTask;      // a warm-up still running finishes first
        IntPtr win = NativeWindow();
        if (win == IntPtr.Zero) { videoStarting = false; return; }
        int cx = tvCutX, cy = tvCutY, cw = tvCutW, ch = tvCutH;
        if (tvFull) { cx = 0; cy = 0; cw = ScreenW; ch = ScreenH; }
        ulong svc = svcId != 0 ? svcId : tvCurrent;
        tvPreviewId = svc;
        if (svc != 0) { tvCurrent = svc; lastTunedId = svc; lastTunedAt = Environment.TickCount; }
        bool changing = videoRouted;     // already playing: a channel change, which needs none of the page-entry pauses
        chStartAt = Environment.TickCount; chChanging = changing;
        if (changing)
        {
            if (tvFull)
            {
                if (fullCover != null)
                {
                    fullRevealTimer?.Stop();
                    fullRevealTimer = null;
                    fullCoverFadeAnim?.Stop();
                    fullCoverFadeAnim = null;
                    fullCover.Opacity = 1f;
                    fullCover.Show();
                    fullCover.RaiseToTop();
                    fullBanner?.RaiseToTop();
                }
            }
            else if (tvCover != null)
            {
                revealTimer?.Stop();
                revealTimer = null;
                coverFadeAnim?.Stop();
                coverFadeAnim = null;
                tvCover.Opacity = 1f;
            }
            try { if (animHintId != 0) Window.Default.SetAuxiliaryHintValue(animHintId, $"1 {cx} {cy} {cw} {ch}"); } catch { }
            TayroPrivate.TvsLocal.UnmutePaceMs = Pace.unmute;
            if (tvFull)
            {
                // Full screen: the plane is already in place, so only the service is changed. Anything unexpected falls back to Switch.
                var zap = await Task.Run(() => FastZap(svc, FastZapUnmuteMs));
                if (zap != null) { FinishLiveStart(zap); return; }
                Log("zap-fallback", new { svc });
            }
            var fast = await Task.Run(() => TayroPrivate.TvsLocal.Switch(cx, cy, cw, ch, svc));
            if (fast != null) { FinishLiveStart(fast); return; }
        }
        if (!tvFull && tvCover != null) tvCover.Opacity = 1f;
        // The page settles first, then the video-rectangle hint is set (like Samsung's Home; with "0 0 0 0 0" the
        // unmute is treated as a full-screen switch and flashes black) and given a moment before the attach.
        int sinceOpen = Environment.TickCount - openedTvPageAt;
        if (sinceOpen < TvVideoDelayMs) await Task.Delay(TvVideoDelayMs - sinceOpen);
        int sinceViewer = Environment.TickCount - backFromViewerAt;
        if (sinceViewer < ViewerReleaseMs) { Log("live-wait-viewer", new { ms = ViewerReleaseMs - sinceViewer }); await Task.Delay(ViewerReleaseMs - sinceViewer); }
        if (tvPage == null || !tvPage.Visibility) { videoStarting = false; return; }
        try { if (animHintId != 0) Window.Default.SetAuxiliaryHintValue(animHintId, $"1 {cx} {cy} {cw} {ch}"); } catch { }
        await Task.Delay(TvVideoDelayMs);
        if (tvPage == null || !tvPage.Visibility) { videoStarting = false; return; }
        TayroPrivate.TvsLocal.PaceMs = Pace.pace; TayroPrivate.TvsLocal.UnmutePaceMs = Pace.unmute;
        // Prepared or parked (attached, muted): unmute the channel instead of attaching again.
        string r = await Task.Run(() => TayroPrivate.TvsLocal.RouteVideo(win, true, cx, cy, cw, ch, svc));
        FinishLiveStart(r);
#else
        await Task.CompletedTask;
#endif
    }

    // Radio stations have no picture: the preview shows the station's logo, name and moving bars instead of black.
    View radioPreview;
    readonly List<Animation> radioPreviewAnims = new List<Animation>();
#if TVS_LOCAL

    void UpdateRadioPreview()
    {
        var ch = tvChannels.FirstOrDefault(c => c.Id == (tvPreviewId != 0 ? tvPreviewId : tvCurrent));
        bool show = tvPage != null && tvPage.Visibility && !tvFull && ch != null && ch.Radio;
        if (!show) { StopEq(radioPreviewAnims); radioPreview?.Hide(); return; }
        if (radioPreview == null)
        {
            radioPreview = new View { Position2D = new Position2D(TvRightX, TvContentTop), Size2D = new Size2D(TvPreviewW, TvPreviewH) };
            tvPage.Add(radioPreview);
        }
        StopEq(radioPreviewAnims);
        foreach (var v in radioPreview.Children.ToList()) { radioPreview.Remove(v); v.Dispose(); }
        radioPreview.BackgroundColor = new Color(T.Bg.R, T.Bg.G, T.Bg.B, 1f);
        string logo = ChannelLogo(ch.Name);
        if (logo != null) radioPreview.Add(new ImageView { ResourceUrl = logo, Position2D = new Position2D((TvPreviewW - 320) / 2, 110), Size2D = new Size2D(320, 180), FittingMode = FittingModeType.ShrinkToFit });
        var name = Label(ch.Name, 0, logo != null ? 316 : 220, TvPreviewW, 52, 36, Text, DisplayFont, "bold");
        name.HorizontalAlignment = HorizontalAlignment.Center;
        radioPreview.Add(name);
        var eq = MakeEq();
        SetEqColor(eq, Accent);
        eq.Position2D = new Position2D((TvPreviewW - EqW) / 2, (logo != null ? 316 : 220) + 72);
        radioPreview.Add(eq);
        AnimateEq(eq, radioPreviewAnims);
        radioPreview.Show();
        radioPreview.RaiseToTop();
        tvPreviewFrame?.RaiseToTop();
    }

    // A channel change with one call, as Vetro's tuner does: IServiceNavigation.SetService. TvsLocal.Switch also sets the preview
    // source and the plane size on every change. Uses the live connection of TvsLocal by reflection; null when it cannot be done
    // (no session, the call refused), and the caller then switches the long way.
    const int FastZapUnmuteMs = 200;

    static string FastZap(ulong id, int unmuteMs)
    {
        try
        {
            var tl = typeof(TayroPrivate.TvsLocal);
            object F(string n) => tl.GetField(n, AnyMember)?.GetValue(null);
            var sync = F("Sync");
            if (sync == null || id == 0) return null;
            lock (sync)
            {
                object av = F("liveAv"), conn = F("liveConn");
                if (av == null || conn == null || !(F("avSession") is bool session && session) || !(F("sourceOn") is bool on && on)) return null;
                var mute = new[] { typeof(int) };
                var muteAudio = av.GetType().GetMethod("MuteAudio", AnyMember, null, mute, null);
                var muteVideo = av.GetType().GetMethod("MuteVideo", AnyMember, null, mute, null);
                var active = tl.GetField("activeServiceId", AnyMember);
                if (muteAudio == null || muteVideo == null || active == null) return null;
                int t0 = Environment.TickCount;
                muteAudio.Invoke(av, new object[] { 1 });
                var nav = tl.GetMethod("CreateBridge", AnyMember).Invoke(null, new object[] { av.GetType().Assembly, conn, F("liveConnT"), "ServiceNavigation", "com.samsung.IServiceNavigation", true });
                var set = nav.GetType().GetMethods(AnyMember).First(m => m.Name == "SetService" && m.GetParameters().Length == 4);
                int rc = (int)set.Invoke(nav, new object[] { id, Enum.Parse(set.GetParameters()[1].ParameterType, "None"), false, "com.samsung.tv.csfs" });
                int t1 = Environment.TickCount;
                if (rc != 1) return null;      // audio stays muted; Switch unmutes it
                active.SetValue(null, id);
                if (unmuteMs > 0) System.Threading.Thread.Sleep(unmuteMs);
                int mv = (int)muteVideo.Invoke(av, new object[] { 0 }), ma = (int)muteAudio.Invoke(av, new object[] { 0 });
                return "zap nav=" + rc + " set=" + (t1 - t0) + "ms mv=" + mv + " ma=" + ma;
            }
        }
        catch (Exception) { return null; }
    }

    void FinishLiveStart(string r)
    {
        chDoneAt = Environment.TickCount;
        RefreshTvTile();
        videoRouted = true; videoParked = false;
        videoStarting = false;
        Log("live", new { r });
        // The page was left (Apps, Home) while the attach was running: park at once so the channel does not play behind.
        if (tvPage == null || !tvPage.Visibility) { videoPending = 0; StopLiveVideo(); return; }
        if (tvIndex >= 0 && tvIndex < tvChannels.Count) UpdateTvAction(tvChannels[tvIndex].Id);
        UpdateRadioPreview();
        if (tvFull) RevealFullscreen(); else RevealPreview();
        if (!tvFull) ScheduleProbeInfo("preview");
        ulong next = videoPending; videoPending = 0;
        if (next != 0 && next != tvPreviewId && tvPage != null && tvPage.Visibility) { tvCurrent = next; UpdateTvLiveDots(); StartLiveVideo(next); }
        if (fullAfterLive && tvPage != null && tvPage.Visibility && !tvFull) { fullAfterLive = false; EnterFullscreen(); }
    }
#endif

    [DllImport("libvconf.so.0")] static extern int vconf_set_int(string key, int value);
    [DllImport("libvconf.so.0")] static extern int vconf_set_str(string key, string value);

    // Hosted inside Samsung Home (csfs): emit the same "first screen is ready" signals csfs does
    // (CsfsShowController.CreateFirstscreenFile / NUIApp._OnResume), which the boot splash and tvctx-manager rely on.
    void SignalFirstScreen()
    {
        if (!IsSelf("com.samsung.tv.csfs")) return;
        try
        {
            int shared = vconf_set_int("memory/eden/share_firstscreen_done", 1);
            int active = vconf_set_int("memory/eden/activate_status", 1);
            if (!File.Exists("/tmp/firstscreen_done")) File.WriteAllBytes("/tmp/firstscreen_done", new byte[0]);
            // The boot splash exits when this key names the home app; tvctx-manager never set it for us on a cold boot.
            int fullscreen = -1;
            string current = null;
            IntPtr p = vconf_get_str("memory/appfw/current_fullscreen_appid");
            if (p != IntPtr.Zero) { try { current = Marshal.PtrToStringAnsi(p); } finally { free(p); } }
            // When already set, writing the same value back only checks whether we are allowed to write the key.
            fullscreen = vconf_set_str("memory/appfw/current_fullscreen_appid", string.IsNullOrEmpty(current) ? "com.samsung.tv.csfs" : current);
            BootLog("firstscreen-done", new { up = Uptime(), shared, active, file = File.Exists("/tmp/firstscreen_done"), current, fullscreen });
        }
        catch (Exception ex) { Log("firstscreen-error", new { ex.Message }); }
    }

    // Cold boot: the source (e.g. HDMI) starts playing behind Home when the audio system comes up, the moment Samsung
    // Home plays its "home open" sound (csfs AvocReady: /run/.volume_init_ready, not in standby). Mute it again then.
    // Samsung's Home (csfs FSAVMuteControl) tells the AV output daemon that a full-screen Home is showing: on cold boot
    // avoc_set_new_home(1) keeps the input the TV restores (HDMI, tuner) silent and hidden behind Home; leaving Home sets 0.
    [DllImport("/usr/lib/libavoc.so", CallingConvention = CallingConvention.Cdecl)] static extern int avoc_set_new_home(int value);
    bool newHome;

    void SetNewHome(bool on, string why)
    {
        if (newHome == on) return;
        newHome = on;
        Task.Run(() =>
        {
            int rc;
            try { rc = avoc_set_new_home(on ? 1 : 0); } catch (Exception ex) { rc = int.MinValue; Log("new-home-error", new { ex.Message }); }
            BootLog("new-home", new { on, why, rc });
        });
    }

    void MuteSourceDuringBoot()
    {
        // No manual mute at boot (verified on the TV 2026-11-11, two cold boots, HDMI and antenna: total silence with
        // only avoc_set_new_home, like Samsung's Home). The rounds below only log and refresh the "playing now" card.
        BootLog("source-mute", new { round = 0, r = "none" });
        int round = 1;
        int[] atUptime = { 15, 20, 25, 30, 40, 50, 60 };
        var t = Keep(new Timer(500));
        t.Tick += (o, e) =>
        {
            if (Uptime() < atUptime[round - 1]) return true;
            bool onTv = tvPage != null && tvPage.Visibility;
            BootLog("source-mute", new { round, onTv, paused, r = "none" });
            // The TV reports its input a while after we built Home: refresh the "playing now" card when it changes.
            string want = PreviousApp() ?? (CurrentInput() != null ? "org.tizen.tv-viewer" : null);
            if (want != continueId && !onTv && uiReady) { BootLog("continue-refresh", new { from = continueId, to = want }); RebuildAppsRow(); }
            if (++round <= atUptime.Length) return true;
            Drop(t);
            return false;
        };
        t.Start();
    }

    // Cold boot: logs every change of the TV's source and of the full-screen app during the first 90 s (flicker hunt).
    void WatchBootSource()
    {
        int lastSrc = -2; string lastFs = null;
        var t = Keep(new Timer(250));
        t.Tick += (o, e) =>
        {
            int src = CurrentSystemSource();
            string fs = null; IntPtr p = vconf_get_str("memory/appfw/current_fullscreen_appid");
            if (p != IntPtr.Zero) { try { fs = Marshal.PtrToStringAnsi(p); } finally { free(p); } }
            if (src != lastSrc || fs != lastFs)
            {
                BootLog("tv-state", new { src, fs });
                // The system's TV viewer takes the front a couple of seconds after our start-up screen (black screen /
                // flicker). We are Home and not on the TV page: come back to the front and claim full screen again.
                bool onTv = tvPage != null && tvPage.Visibility;
                if (fs == "org.tizen.tv-viewer" && !onTv && !paused && uiReady)
                {
                    try { Window.Default.Show(); Window.Default.Raise(); } catch { }
                    int rc = vconf_set_str("memory/appfw/current_fullscreen_appid", "com.samsung.tv.csfs");
                    BootLog("viewer-reclaim", new { rc });
                    newHome = false; SetNewHome(true, "viewer-reclaim");   // re-apply in case the viewer's start reset it

                }
                lastSrc = src; lastFs = fs;
            }
            if (Uptime() > 90) { Drop(t); return false; }
            return true;
        };
        t.Start();
    }

    // Cold-boot events also go to data/boot-log.jsonl: what happens before the network is up never reaches the receiver.
    void BootLog(string message, object data = null)
    {
        Log(message, data);
        try
        {
            var line = JsonSerializer.Serialize(new { up = Uptime(), message, data });
            File.AppendAllText(Path.Combine(Application.Current.DirectoryInfo.Data, "boot-log.jsonl"), line + "\n");
        }
        catch { }
    }

    // Registers the navigation keys for our window the way Samsung Home does (KeyRegistrant: TV key grab mode Registered).
    // Tizen.TV.NUI is Samsung's own library on the TV; it is reached by reflection so the app builds without it.
    void GrabNavigationKeys()
    {
        try
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Tizen.TV.NUI")
                ?? System.Reflection.Assembly.Load(new System.Reflection.AssemblyName("Tizen.TV.NUI"));
            var grab = asm.GetType("Tizen.TV.NUI.TVWindow", true).GetMethods()
                .First(m => m.Name == "GrabKeyList" && m.IsStatic && m.GetParameters().Length == 2);
            var modeT = asm.GetType("Tizen.TV.NUI.TVKeyGrabModes", true);
            var pairT = typeof(KeyValuePair<,>).MakeGenericType(typeof(string), modeT);
            var keys = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(pairT));
            foreach (var k in new[] { "Up", "Left", "Right", "Down", "Return", "KP_Enter", "XF86Back" })
                keys.Add(Activator.CreateInstance(pairT, k, Enum.Parse(modeT, "Registered")));
            grab.Invoke(null, new object[] { Window.Default, keys });
            Log("key-grab", new { n = keys.Count });
        }
        catch (Exception ex) { Log("key-grab-error", new { (ex.InnerException ?? ex).Message }); }
    }

    void SetVideoWindowMode(bool on)
    {
        try
        {
            if (tvsHintId != 0) Window.Default.SetAuxiliaryHintValue(tvsHintId, on ? "1" : "0");
            if (aspectHintId != 0) Window.Default.SetAuxiliaryHintValue(aspectHintId, on ? "1" : "0");
        }
        catch { }
    }

    // Leaving the TV page only parks the video (muted, still attached); it is fully released when another app comes
    // to the front (OnPause), so that the next visit does not repeat the first-attach flash.
    bool videoParked;

    void StopLiveVideo(bool release = false)
    {
#if TVS_LOCAL
        tvPreviewId = 0; videoPending = 0;
        if (!release)
        {
            if (!videoRouted) return;
            videoRouted = false; videoParked = true;
            Log("live-park", new { r = TayroPrivate.TvsLocal.Park() });
            return;
        }
        if (!videoRouted && !videoParked) return;
        videoRouted = false; videoParked = false;
        var r = TayroPrivate.TvsLocal.RouteVideo(IntPtr.Zero, false);
        Log("live-off", new { r });
#endif
    }

    // Starts the TV viewer on the antenna channel below our window so it plays behind the guide.
    void PlayBehind(ulong id)
    {
        try
        {
            connect_source(0); lastSource = 0;
            var ac = new AppControl { ApplicationId = "org.tizen.tv-viewer", Operation = "http://tizen.org/appcontrol/operation/default" };
            ac.ExtraData.Add("change_source", "0");
            if (id != 0) ac.ExtraData.Add("change_source_with_svcid", id.ToString());
            ac.ExtraData.Add("noChannelBanner", "1");
            AppControl.SendLaunchRequest(ac);
            Log("play-behind", new { id });
            // Since __K_RELOCATE_BELOW requires platform privilege, we re-raise our transparent window 1.5 s later.
            playingBehind = true;
            var back = Keep(new Timer(1500));
            back.Tick += (o, e) =>
            {
                Drop(back);
                try { AppControl.SendLaunchRequest(new AppControl { ApplicationId = Application.Current.ApplicationInfo.ApplicationId, Operation = "http://tizen.org/appcontrol/operation/default" }); } catch (Exception ex) { Log("raise-error", new { ex.Message }); }
                return false;
            };
            back.Start();
        }
        catch (Exception ex) { Log("play-behind-error", new { ex.Message }); }
    }

    // Tunes the selected broadcast service via TVService IPC and brings the native TV viewer to full screen seamlessly.
    void TuneChannel(ulong id, string name)
    {
        try
        {
#if TVS_LOCAL
            bool alreadyOnChannel = videoRouted && tvPreviewId == id;
            tvCurrent = id;
            lastTunedId = id;      // no lastTunedAt here: after full screen the viewer may change channel, and the TV's own value must win
            tvPreviewId = 0;
            videoRouted = false; videoParked = false;
#else
            bool alreadyOnChannel = false;
#endif
            // Hide our stage over the transparent window so the expanding hardware video fills 1920x1080 immediately without flashing the Home screen.
            Window.Default.BackgroundColor = new Color(0, 0, 0, 0);
            stage.BackgroundColor = new Color(0, 0, 0, 0);
            stage.Opacity = 0f; SetOpaque(false);
            tvIndex = -1;
#if TVS_LOCAL
            var r = TayroPrivate.TvsLocal.Tune(id, alreadyOnChannel);
#else
            string r = "disabled";
            connect_source(0);
#endif
            LaunchTvViewer(0, "TV", id);
            tuneHideTimer?.Stop();
            tuneHideTimer = Keep(new Timer(650));
            tuneHideTimer.Tick += (o, e) =>
            {
                Drop(tuneHideTimer);
                if (inViewer)
                {
                    LeaveTvBackdrop();
                    if (tvPage != null && tvPage.Visibility)
                    {
                        tvPage.Hide();
                        SetHomeContent(true);
                        SetTab(0);
                    }
                    stage.Opacity = 1f; SetOpaque(true);
                }
                return false;
            };
            tuneHideTimer.Start();
            Log("tune", new { id, name, alreadyOnChannel, r });
        }
        catch (Exception ex) { stage.Opacity = 1f; SetOpaque(true); Log("tune-error", new { ex.Message }); }
    }

}
