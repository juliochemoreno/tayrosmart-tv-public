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
    // ---------- Live shelf (Phase 3): trending titles / albums for apps that publish nothing themselves (LiveShelf.cs)
    readonly HashSet<string> liveFailed = new HashSet<string>();

    static string LiveKind(string appId, string provider)
    {
        if (provider == "netflix" || provider == "max" || provider == "disneyplus" || provider == "appletv") return "video";
        if (appId == "org.tizen.netflix-app" || appId == "org.tizen.primevideo" || appId == "com.samsung.tv.aria-video") return "video";
        if (provider == "spotify" || (appId ?? "").Contains("apple-music")) return "music";
        return null;
    }

    async void LoadLiveShelf(Item tile, string provider, string kind)
    {
        string tag = tile.Key + "/" + kind;
        try
        {
            var all = new List<LiveEntry>();
            foreach (var k in kind == "music" ? new[] { "music" } : new[] { "movie", "series" })
                all.AddRange(await LiveShelf.Get(http, cacheDir, k, L.Culture.Name, log: Log));
            if (all.Count == 0) { if (liveFailed.Add(tag)) Log("live-shelf-empty", new { tile = tile.Key, kind }); return; }
            var e = all[aerialRng.Next(all.Count)];
            var path = await LiveShelf.Image(http, cacheDir, e.Image);
            if (path == null) return;                                        // image failed: keep the plain app screen
            if (focused?.Key != tile.Key || shelfFocus || shelfItem != null) return;      // focus moved on meanwhile
            ShowShelfItem(new Item { Title = e.Title, Sub = e.Sub, Local = path, App = provider, Key = "live:" + tile.Key }, kind == "music" ? L.TrendingMusic : L.Trending);
        }
        catch (Exception ex) { Log("live-shelf-error", new { ex.Message }); }
    }

    // Bottom-up layout of the shelf text: the button keeps a fixed gap above the rows; description, service logo,
    // title (largest size that fits in two lines) and badge stack upward from it.
    const int ShelfBottom = 690, TitleW = 1100;

    void LayoutShelf(bool hasLogo)
    {
        int y = ShelfBottom - 72;
        shelfBtn.PositionY = y + 36;
        y -= 26;
        if (!string.IsNullOrEmpty(shelfDesc.Text)) { y -= 38; shelfDesc.PositionY = y; y -= 10; }
        if (hasLogo) { y -= 34; heroLogo.PositionY = y; y -= 12; }
        heroTitle.MultiLine = true;
        heroTitle.Ellipsis = true;
        float h = 0;
        foreach (var size in new[] { 104f, 84f, 68f, 56f })
        {
            heroTitle.PixelSize = size;
            h = heroTitle.GetHeightForWidth(TitleW);
            if (h <= size * 2.6f) break;
        }
        h = Math.Min(h, heroTitle.PixelSize * 2.6f);
        heroTitle.Size2D = new Size2D(TitleW, (int)Math.Ceiling(h));
        y -= (int)Math.Ceiling(h);
        heroTitle.PositionY = y;
        y -= 14;
        shelfBadge.PositionY = y - 40;
    }

    void UpdateDots()
    {
        foreach (var c in shelfDots.Children.ToList()) { shelfDots.Remove(c); c.Dispose(); }
        int x = 16;
        for (int i = 0; i < featured.Count; i++)
        {
            int w = i == shelfIdx ? 34 : 11;
            shelfDots.Add(new View { Position2D = new Position2D(x, 10), Size2D = new Size2D(w, 11), CornerRadius = new Vector4(5.5f, 5.5f, 5.5f, 5.5f), BackgroundColor = i == shelfIdx ? new Color(1, 1, 1, 1) : new Color(1, 1, 1, 0.4f) });
            x += w + 10;
        }
        int total = x - 10 + 16;
        shelfDots.Size2D = new Size2D(total, 32);
        shelfDots.Position2D = new Position2D((ScreenW - total) / 2, 858);
    }

    void OnShelfImage(Item it)
    {
        if (ShelfItem() == it) ShowBackdrop(it);
    }

    void UnfocusCard()
    {
        if (focused == null) return;
        focused.Card.BorderlineColor = new Color(0, 0, 0, 0); focused.Card.Scale = new Vector3(1, 1, 1);
        appName.Text = ""; focused = null;
    }

    // Home back at rest (shelf on top, first row peeking) without moving focus, e.g. when a tab switches to it.
    void ResetHomeScroll()
    {
        if (focused != null) UnfocusCard();
        rowIndex = 0;
        if (anim != null) anim.Stop();
        rowsLayer.PositionY = RowsTop() - ClipY;
        shelf.PositionY = 0;
        rowsDim.Opacity = 0;
        foreach (var r in rows) { r.Track.PositionX = 0; r.ScrollX = 0; r.Holder.Opacity = 1; }
        TitleFocus(-1);
    }

    void FocusShelf(bool on, bool keepPage = false)
    {
        if (on && featured.Count == 0 && rows.Count > 0) { shelfFocus = false; shelfTimer?.Stop(); rowIndex = 0; FocusItem(); return; }
        shelfFocus = on;
        if (on)
        {
            if (focused != null) UnfocusCard();
            if (!keepPage)
            {
                if (anim != null) anim.Stop();
                anim = new Motion(300) { DefaultAlphaFunction = EaseOut() };
                anim.AnimateTo(rowsLayer, "PositionY", RowsTop() - ClipY);
                anim.AnimateTo(shelf, "PositionY", 0f);
                anim.AnimateTo(rowsDim, "Opacity", 0f);
                foreach (var r in rows)
                {
                    if (r.Track.PositionX != 0) anim.AnimateTo(r.Track, "PositionX", 0f);     // rows back to their start
                    r.ScrollX = 0;
                    if (r.Holder.Opacity < 0.99f) anim.AnimateTo(r.Holder, "Opacity", 1f);
                }
                anim.Play();
            }
            TitleFocus(-1);
            followTimer?.Stop();
            if (featured.Count == 0) RefreshFeatured(); else ShowShelf(shelfIdx);      // back to the carousel item
            shelfTimer.Stop(); shelfTimer.Start();
        }
        else shelfTimer?.Stop();
        shelfBtn.BackgroundColor = on ? new Color(1, 1, 1, 1) : ShelfBtnIdle;
        shelfBtnLbl.TextColor = on ? Bg : Text;
        shelfBtnIcon.ResourceUrl = root + "icons/play-" + (on ? "dark" : "light") + ".svg";
        var a = new Motion(160) { DefaultAlphaFunction = EaseOut() };
        a.AnimateTo(shelfBtn, "Scale", on ? new Vector3(1.08f, 1.08f, 1) : new Vector3(1, 1, 1));
        a.Play();
    }

    void OpenAllApps()
    {
        if (focused != null) UnfocusCard();
        ShowAppsPage();
    }

    // Floating menu under the left icon (Apple TV style popover). Inputs open inside it; Settings open as the same
    // floating card. Back walks up one level, then closes.
    readonly List<(string label, string icon, Action run, bool sub)> sideItems = new List<(string, string, Action, bool)>();
    readonly List<(View row, ImageView icon, TextLabel lbl)> sideViews = new List<(View, ImageView, TextLabel)>();
    int sideIndex = -1;
    string menuTitle;
    Action menuBack;
    const int MenuW = 460, MenuRowH = 68;
    static Color MenuFill => T.Menu;

    void BuildSide()
    {
        menu = new View { Size2D = new Size2D(MenuW, 200), CornerRadius = new Vector4(32, 32, 32, 32), BackgroundColor = MenuFill };
        menu.PivotPoint = new Position(1, 0, .5f); menu.PositionUsesPivotPoint = true; menu.Position = new Position(ScreenW - Left + 24, 132, 0);
        menu.Hide();
        stage.Add(menu);
    }

    List<(string, string, Action, bool)> MenuInputs() => Inputs.Select(i =>
        (i.port == i.name ? i.name : i.name + "  ·  " + i.port, i.source == 0 ? "tv" : "inputs", (Action)(() => { CloseSide(false); LaunchTvViewer(i.source, i.name); }), false))
        // USB drives plugged in now, after the inputs (as Samsung's Source list puts them).
        .Concat(UsbDrivesNow().Select(u => (u.label == UsbSources.DefaultLabel ? u.label : u.label + "  ·  USB", "inputs",
            (Action)(() => { CloseSide(false); OpenUsbDrive(u.label, u.path); }), false))).ToList();

    void ShowMenuPage(string title, List<(string, string, Action, bool)> items, int focus)
    {
        menuTitle = title;
        foreach (var c in menu.Children.ToList()) { menu.Remove(c); c.Dispose(); }
        sideItems.Clear(); sideViews.Clear(); sideIndex = -1;
        int y = 16;
        if (title != null)
        {
            menu.Add(Label(title, 32, y, MenuW - 64, 52, 24, Muted, UiFont, "semiBold"));
            y += 56;
        }
        foreach (var (label, icon, run, sub) in items)
        {
            var row = new View { Position2D = new Position2D(12, y), Size2D = new Size2D(MenuW - 24, MenuRowH), CornerRadius = new Vector4(20, 20, 20, 20), BackgroundColor = new Color(0, 0, 0, 0) };
            var ic = new ImageView { ResourceUrl = root + "icons/" + icon + "-light.svg", Position2D = new Position2D(20, 17), Size2D = new Size2D(34, 34) };
            var lbl = Label(label, 72, 0, MenuW - 150, MenuRowH, 27, Text, UiFont, "medium");
            row.Add(ic); row.Add(lbl);
            if (sub) row.Add(Label("›", MenuW - 24 - 52, 0, 32, MenuRowH, 34, Muted));
            menu.Add(row);
            sideItems.Add((label, icon, run, sub));
            sideViews.Add((row, ic, lbl));
            y += MenuRowH;
        }
        menu.Size2D = new Size2D(MenuW, y + 16);
        FocusSide(Math.Clamp(focus, 0, sideItems.Count - 1));
    }

    int PrevSide(int i) => Math.Max(0, i - 1);
    int NextSide(int i) => Math.Min(sideItems.Count - 1, i + 1);

    void OpenSide(int focusIdx = -1, Action back = null)
    {
        if (menu == null) return;
        menuBack = back;
        menu.Show(); menu.RaiseToTop();
        menu.Opacity = 0; menu.Scale = new Vector3(0.96f, 0.96f, 1);
        var a = new Motion(160) { DefaultAlphaFunction = EaseOut() };
        a.AnimateTo(menu, "Opacity", 1f); a.AnimateTo(menu, "Scale", new Vector3(1, 1, 1));
        a.Play();
        ShowMenuPage(L.RailInputs, MenuInputs(), Math.Max(0, focusIdx));
    }

    void MenuBack() => CloseSide(true);

    void FocusSide(int i)
    {
        if (sideIndex >= 0 && sideIndex < sideViews.Count)
        {
            var (r0, ic0, l0) = sideViews[sideIndex];
            r0.BackgroundColor = new Color(0, 0, 0, 0); l0.TextColor = Text; ic0.ResourceUrl = root + "icons/" + sideItems[sideIndex].icon + "-light.svg";
        }
        sideIndex = i;
        var (r, ic, l) = sideViews[i];
        r.BackgroundColor = new Color(1, 1, 1, 1); l.TextColor = Bg; ic.ResourceUrl = root + "icons/" + sideItems[i].icon + "-dark.svg";
    }

    void CloseSide(bool restore)
    {
        if (sideIndex >= 0 && sideIndex < sideViews.Count)
        {
            var (r0, ic0, l0) = sideViews[sideIndex];
            r0.BackgroundColor = new Color(0, 0, 0, 0); l0.TextColor = Text; ic0.ResourceUrl = root + "icons/" + sideItems[sideIndex].icon + "-light.svg";
        }
        sideIndex = -1;
        menu.Hide();
        if (restore) { var back = menuBack; menuBack = null; if (back != null) back(); else ReturnFocus(); }
    }

    int TabOfPage() => appsPage != null && appsPage.Visibility ? 1 : tvPage != null && tvPage.Visibility ? tabPills.FindIndex(t => t.text.Text == L.TabTv) : 0;

    // Where focus goes after the pill or the menu: the open page's content, otherwise the Home shelf or rows.
    void ReturnFocus()
    {
        if (appsPage != null && appsPage.Visibility && gridItems.Count > 0) FocusGrid(0);
        else if (tvPage != null && tvPage.Visibility && tvItems.Count > 0) FocusTv(Math.Max(0, tvItems.FindIndex(t => t.id == tvCurrentId)));
        else if (focused == null && rowIndex == 0) FocusShelf(true);
        else FocusItem();
    }

    // Walks the live view tree and swaps every color that matches a token of the old theme for the same token of
    // the new one, so already-built views follow the theme without rebuilding the whole UI.
    static void RecolorTree(Layer layer, Theme from, Theme to)
    {
        var a = from.Tokens; var b = to.Tokens;
        Color Map(Color c)
        {
            if (c == null) return null;
            for (int i = 0; i < a.Length; i++)
                if (Math.Abs(c.R - a[i].R) < 0.006f && Math.Abs(c.G - a[i].G) < 0.006f && Math.Abs(c.B - a[i].B) < 0.006f && Math.Abs(c.A - a[i].A) < 0.006f) return b[i];
            return null;
        }
        void Walk(View v)
        {
            var bg = Map(v.BackgroundColor); if (bg != null) v.BackgroundColor = bg;
            if (v is TextLabel t) { var tc = Map(t.TextColor); if (tc != null) t.TextColor = tc; }
            for (uint i = 0; i < v.ChildCount; i++) Walk(v.GetChildAt(i));
        }
        for (uint i = 0; i < layer.ChildCount; i++) Walk(layer.GetChildAt(i));
    }

    List<SetRow> WallpaperSettings()
    {
        void Pick(string v) { prefs.Wallpaper = v; SavePrefs(); ApplyWallpaper(); RefreshSet(); }
        var list = new List<SetRow>
        {
            new SetRow { Label = L.SolidColor, Check = () => prefs.Wallpaper == "off", Hint = L.SolidColorHint, Run = () => Pick("off"), OnFocus = ApplyWallpaper },
            new SetRow { Label = L.Rotate15MinOption, Check = () => prefs.Wallpaper == "rotate", Hint = L.Rotate15MinHint, Run = () => Pick("rotate"), OnFocus = ApplyWallpaper }
        };
        foreach (var pt in Patterns)
        {
            var key = pt.key;
            list.Add(new SetRow { Label = pt.title, Sub = true, Thumb = root + "wallpapers/thumbs/" + key + ".jpg", Check = () => prefs.Wallpaper == key, Hint = L.PatternHint, Run = () => Pick(key), OnFocus = () => PreviewWallpaper(key) });
        }
        foreach (var w in Wallpapers)
        {
            var key = w.key;
            list.Add(new SetRow { Label = w.title, Sub = true, Thumb = root + "wallpapers/thumbs/" + key + ".jpg", Check = () => prefs.Wallpaper == key, Hint = L.PhotoCreditHint(w.credit), Run = () => Pick(key), OnFocus = () => PreviewWallpaper(key) });
        }
        return list;
    }

    // ---------- Preview feeds (read in-process via libcontent-db-api.so.0)

    static string Str(JsonElement e, string n, int max = 512)
    {
        if (!e.TryGetProperty(n, out var v) || v.ValueKind != JsonValueKind.String) return "";
        var s = v.GetString() ?? ""; return s.Length > max ? s.Substring(0, max) : s;
    }

    static string Raw(string package)
    {
        IntPtr p = IntPtr.Zero;
        try
        {
            p = get_preview_metadata(package);
            if (p == IntPtr.Zero) return "";
            int len = 0; while (len < 2 * 1024 * 1024 && Marshal.ReadByte(p, len) != 0) len++;
            var b = new byte[len]; Marshal.Copy(p, b, 0, len); return Encoding.UTF8.GetString(b);
        }
        finally { if (p != IntPtr.Zero) finalize_json_bytes(p); }
    }

    sealed class CachedRow { public string Title { get; set; } public List<CachedItem> Items { get; set; } }
    sealed class CachedItem { public string Title { get; set; } public string Sub { get; set; } public string ImageUrl { get; set; } public string App { get; set; } public string ActionType { get; set; } public string Action { get; set; } }

    List<CachedRow> lastFeed;

    // Respects user row ordering first; otherwise Continue Watching leads, followed by most-used providers, then alphabetical.
    List<CachedRow> Ordered(List<CachedRow> d)
    {
        foreach (var r in d) r.Title = LocalizeRowTitle(r.Title);
        var o = (prefs.RowOrder ?? new List<string>()).Select(LocalizeRowTitle).ToList();
        var cmp = L.Culture.CompareInfo;
        double Used(CachedRow r) { var k = ProviderOfRow(r.Title); return k != null && usage.Score.TryGetValue(k, out var v) ? v : 0; }
        var rest = d.Where(r => !o.Contains(r.Title)).OrderBy(r => IsContinueRowTitle(r.Title) ? 0 : r.Title == L.RecentRow ? 1 : 2)
            .ThenByDescending(Used)
            .ThenBy(r => Providers.Values.FirstOrDefault(p => r.Title.EndsWith(p[2]))?[2] ?? r.Title, Comparer<string>.Create((p, q) => cmp.Compare(p, q, System.Globalization.CompareOptions.IgnoreCase)));
        return d.Where(r => o.Contains(r.Title)).OrderBy(r => o.IndexOf(r.Title)).Concat(rest).ToList();
    }

    // "Reciente": the content cards opened from Home, newest first. Only HBO Max publishes a real "continue watching",
    // so this gives every app a way back to what was opened last (the app, not the exact minute).
    const int RecentMax = 12;

    void RecordRecent(Item c)
    {
        if (string.IsNullOrEmpty(c?.Action) || string.IsNullOrEmpty(c.App)) return;
        prefs.Recent.RemoveAll(r => r.App == c.App && r.Title == c.Title);
        prefs.Recent.Insert(0, new RecentCard { Title = c.Title, Sub = c.Sub, ImageUrl = c.ImageUrl, App = c.App, ActionType = c.ActionType, Action = c.Action });
        if (prefs.Recent.Count > RecentMax) prefs.Recent.RemoveRange(RecentMax, prefs.Recent.Count - RecentMax);
        SavePrefs();
        recentDirty = true;
    }

    bool recentDirty;      // a card was opened since the rows were last built

    // The feed rows in the user's order, with "Reciente" right after any real "continue watching" row (it is not part of
    // the custom row order, which would otherwise push it to the very end).
    List<CachedRow> OrderedWithRecent(List<CachedRow> data)
    {
        var list = Ordered(data.Where(r => r.Title != L.RecentRow).ToList());
        if (prefs.Recent.Count == 0) return list;
        int at = 0; while (at < list.Count && IsContinueRowTitle(LocalizeRowTitle(list[at].Title))) at++;
        list.Insert(at, new CachedRow { Title = L.RecentRow, Items = prefs.Recent.Select(r => new CachedItem { Title = r.Title, Sub = r.Sub, ImageUrl = r.ImageUrl, App = r.App, ActionType = r.ActionType, Action = r.Action }).ToList() });
        return list;
    }

    List<CachedRow> ReadFeedCache()
    {
        try { return File.Exists(feedCache) ? JsonSerializer.Deserialize<List<CachedRow>>(File.ReadAllText(feedCache)) : null; }
        catch (Exception ex) { Log("feed-cache-load-error", new { ex.Message }); return null; }
    }

    // Feed rows sit below the apps row. Painted immediately from disk cache on startup and refreshed
    // only while focus is in the apps row so nothing shifts underneath the user's active selection.
    void BuildFeedRows(List<CachedRow> data, string source)
    {
        if (data == null) return;
        lastFeed = data;
        var hidden = prefs.HiddenRows.Select(LocalizeRowTitle).ToHashSet();
        recentDirty = false;
        data = !Simple ? OrderedWithRecent(data).Where(r => !hidden.Contains(r.Title)).ToList() : new List<CachedRow>();
        foreach (var r in rows.Skip(1).ToList()) { r.Items.ForEach(i => { i.Dead = true; imageQueue.Remove(i); }); rowsLayer.Remove(r.Holder); r.Holder.Dispose(); rows.Remove(r); }
        foreach (var r in data)
            AddFeedRow(r.Title, r.Items.Select(c => new Item { Title = c.Title, Sub = c.Sub, ImageUrl = c.ImageUrl, App = c.App, ActionType = c.ActionType, Action = c.Action }).ToList());
        Layout();
        // The shelf is worked out before the rows are placed: placed first, the apps row slid to where the old shelf wanted
        // it (cut off at the bottom after every row was hidden) and the slide overrode the correction.
        RefreshFeatured();
        PlaceRows();
        RequestImages();
        Log("rows-built", new { source, rows = data.Count, featured = featured.Count, ms = clock.ElapsedMilliseconds });
        TitleFocus(shelfFocus || focused == null ? -1 : rowIndex, true);
        // Prefetch remaining off-screen row images after 1.5 s of idle time so first visits are already cached.
        var idle = Keep(new Timer(1500));
        idle.Tick += (o, e) =>
        {
            Drop(idle);
            foreach (var r in rows.Skip(1))
                foreach (var it in r.Items)
                    if (!it.Dead && !it.Loading && it.Local == null && !imageQueue.Contains(it) && !RecentlyFailed(it.ImageUrl)) imageQueue.AddLast(it);
            PumpImages();
            return false;
        };
        idle.Start();
    }

    async void LoadFeeds()
    {
        var sw = Stopwatch.StartNew();
        var cont = new List<Item>();
        var byApp = new List<KeyValuePair<string, List<Item>>>();
        await Task.Run(() =>
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var kv in Providers)
            {
                var items = new List<Item>();
                bool personal = false;
                try
                {
                    string raw = Raw(kv.Value[0]);
                    // On this TV YouTube's recommendations are filed under its wrapper package (9Ur5IzDKqV), not under the
                    // Cobalt app: 25 tiles sat there unread while the row was missing (2026-12-18).
                    if (raw.Length == 0 && kv.Key == "youtube") raw = Raw("9Ur5IzDKqV");
                    if (raw.Length == 0) continue;
                    using var doc = JsonDocument.Parse(raw);
                    if (!doc.RootElement.TryGetProperty("sections", out var secs)) continue;
                    Log("sections", new { app = kv.Key, titles = string.Join(" | ", secs.EnumerateArray().Select(x => Str(x, "title", 80) + " (" + (x.TryGetProperty("tiles", out var tt) ? tt.GetArrayLength() : 0) + ")")) });
                    foreach (var s in secs.EnumerateArray())
                    {
                        string st = Str(s, "title", 160);
                        bool isCont = System.Text.RegularExpressions.Regex.IsMatch(st, "continuar|seguir|continue|resume", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        // Sections named like storefront promotions are flagged; everything else is treated as personalized.
                        bool promo = System.Text.RegularExpressions.Regex.IsMatch(st, "^ver en|featured|destacad|imperdible|popular|novedad|trending|top ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        if (!promo && !isCont) personal = true;
                        if (!s.TryGetProperty("tiles", out var tiles)) continue;
                        foreach (var t in tiles.EnumerateArray())
                        {
                            long from = t.TryGetProperty("display_from", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetInt64() : 0;
                            long until = t.TryGetProperty("display_until", out var u) && u.ValueKind == JsonValueKind.Number ? u.GetInt64() : 0;
                            if ((from > 0 && now < from) || (until > 0 && now > until)) continue;
                            var it = new Item { Title = Str(t, "title"), Sub = Str(t, "subtitle"), ImageUrl = Str(t, "image_url", 2048), App = kv.Key, ActionType = Str(t, "action_type", 64), Action = Str(t, "action_play_url", 32768) };
                            if (it.Action.Length == 0 || it.ImageUrl.Length == 0) continue;
                            if (isCont && kv.Key != "spotify") cont.Add(it); else items.Add(it);
                        }
                    }
                }
                catch (Exception e) { Log("feed-error", new { app = kv.Key, e = e.GetType().Name }); }
                if (items.Count > 0) { byApp.Add(new KeyValuePair<string, List<Item>>(kv.Key, items)); if (!personal) promoOnly.Add(kv.Key); }
            }
        });
        Log("feeds-read", new { ms = sw.ElapsedMilliseconds, cont = cont.Count, rows = byApp.Count, uptime = Uptime() });
        CachedItem C(Item i) => new CachedItem { Title = i.Title, Sub = i.Sub, ImageUrl = i.ImageUrl, App = i.App, ActionType = i.ActionType, Action = i.Action };
        var fresh = new List<CachedRow>();
        if (cont.Count > 0) fresh.Add(new CachedRow { Title = L.ContinueWatching, Items = cont.Take(16).Select(C).ToList() });
        foreach (var kv in byApp) fresh.Add(new CachedRow { Title = (promoOnly.Contains(kv.Key) ? L.FeaturedOnPrefix : "") + Providers[kv.Key][2], Items = kv.Value.Take(12).Select(C).ToList() });
        string json = JsonSerializer.Serialize(fresh);
        // Rebuild rows only when titles/actions actually change (image URLs contain rotating query tokens).
        static string Shape(List<CachedRow> d) => d == null ? "" : string.Join("|", d.Select(r => LocalizeRowTitle(r.Title) + ":" + string.Join(",", r.Items.Select(i => i.Title + "#" + i.Action))));
        var old = ReadFeedCache();
        // Nothing read while we had rows (network still down after a cold boot): not a change. Rebuilding Home with
        // zero rows and writing an empty cache flickered the whole UI ~10 s after boot. Retry a little later instead.
        if (fresh.Count == 0 && old != null && old.Count > 0)
        {
            BootLog("feeds-empty", new { retries = feedRetries });
            if (feedRetries++ < 6) { var again = Keep(new Timer(15000)); again.Tick += (o, e) => { Drop(again); LoadFeeds(); return false; }; again.Start(); }
            return;
        }
        feedRetries = 0;
        bool changed = Shape(old) != Shape(fresh);
        Log("feeds-compare", new { changed, sameJson = old != null && JsonSerializer.Serialize(old) == json });
        if (changed) try { LauncherLogic.WriteJsonAtomic(feedCache, json); } catch (Exception ex) { Log("feed-cache-save-error", new { ex.Message }); }
        if (changed && rowIndex == 0) BuildFeedRows(fresh, "fresh");
        else if (changed) pendingFresh = fresh;
    }

    List<CachedRow> pendingFresh;
    int feedRetries;
    readonly HashSet<string> promoOnly = new HashSet<string>();

    void AddFeedRow(string title, List<Item> items)
    {
        var row = NewRow(title);
        int x = Left;
        foreach (var it in items)
        {
            it.Card = new View { Position2D = new Position2D(x, 0), Size2D = new Size2D(CardW, CardH), BackgroundColor = new Color(T.Rail.R, T.Rail.G, T.Rail.B, 1), CornerRadius = new Vector4(14, 14, 14, 14), BorderlineWidth = RingW, BorderlineColor = new Color(0, 0, 0, 0), BorderlineOffset = 2 };
            it.Logo = it.App == "max" ? "max" : it.App;
            it.Card.PivotPoint = new Position(.5f, .5f, .5f); it.Card.PositionUsesPivotPoint = true; it.Card.Position = new Position(x + CardW / 2, CardH / 2, 0);
            // Decoded at exact card dimensions (never full 1280x720 JPEG) and uploaded directly to the GPU.
            it.Img = new ImageView { Size2D = new Size2D(CardW, CardH), FittingMode = FittingModeType.ScaleToFill, CornerRadius = new Vector4(14, 14, 14, 14), Opacity = 0, DesiredWidth = CardW, DesiredHeight = CardH, FastTrackUploading = true, SynchronousLoading = false };
            it.Card.Add(it.Img);
            row.Track.Add(it.Card);
            it.X = x; it.W = CardW; var copy = it; it.Open = () => OpenCard(copy);
            row.Items.Add(it);
            x += CardW + 36;
        }
        row.H = 310;
    }

    // LIFO priority image queue: newest visible requests are processed first, max 2 concurrent downloads,
    // up to 3 retries, and persistent disk caching in cacheDir.
    readonly LinkedList<Item> imageQueue = new LinkedList<Item>();
    readonly Dictionary<string, TimeSpan> failed = new Dictionary<string, TimeSpan>();      // url -> when its downloads failed (monotonic)
    static readonly TimeSpan FailCoolDown = TimeSpan.FromMinutes(5);
    static TimeSpan MonoNow() => TimeSpan.FromMilliseconds(Environment.TickCount64);
    bool RecentlyFailed(string url) => failed.TryGetValue(url, out var at) && !LauncherLogic.MayRetry(at, MonoNow(), FailCoolDown);
    int activeDownloads;

    // Prioritizes visible cards of the focused row (focus -2 .. +5) and the first cards of the next two rows below.
    void RequestImages()
    {
        var wanted = new List<Item>();
        void Take(int r, int from, int to)
        {
            if (r < 0 || r >= rows.Count) return;
            var items = rows[r].Items;
            for (int i = Math.Max(0, from); i <= Math.Min(items.Count - 1, to); i++) wanted.Add(items[i]);
        }
        Take(rowIndex + 2, 0, 5); Take(rowIndex + 1, 0, 5); Take(rowIndex, itemIndex - 2, itemIndex + 5);
        foreach (var it in wanted)    // focused row items end up at the front of the queue
        {
            if (it.Img == null || it.Loading || it.Local != null || RecentlyFailed(it.ImageUrl)) continue;
            imageQueue.Remove(it);
            imageQueue.AddFirst(it);
        }
        PumpImages();
    }

    void PumpImages()
    {
        while (activeDownloads < 2 && imageQueue.Count > 0) { var next = imageQueue.First.Value; imageQueue.RemoveFirst(); FetchImage(next); }
    }

    async void FetchImage(Item it)
    {
        activeDownloads++; it.Loading = true;
        string path = Path.Combine(cacheDir, Hash(it.ImageUrl) + ".jpg");
        try
        {
            for (int attempt = 0; !File.Exists(path) && attempt < 3; attempt++)
            {
                try { var bytes = await http.GetByteArrayAsync(it.ImageUrl); await Task.Run(() => LauncherLogic.WriteBytesAtomic(path, bytes)); }
                catch (Exception ex) { if (attempt == 2) Log("image-download-error", new { ex.Message }); await Task.Delay(400); }
            }
            if (File.Exists(path)) { it.Local = path; if (!it.Dead) { it.Img.ResourceUrl = path; it.Img.Opacity = 1; Mark("img"); OnShelfImage(it); } }
            else failed[it.ImageUrl] = MonoNow();
        }
        catch (Exception ex) { Log("image-fetch-error", new { ex.Message }); }
        finally { activeDownloads--; it.Loading = false; PumpImages(); }
    }

    static string Hash(string s) => LauncherLogic.Hash(s);

}
