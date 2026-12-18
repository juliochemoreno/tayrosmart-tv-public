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
    // ---------- Focus & Remote Key Handling

    new Item Current() { return rows.Count > rowIndex && rows[rowIndex].Items.Count > 0 ? rows[rowIndex].Items[Math.Min(itemIndex, rows[rowIndex].Items.Count - 1)] : null; }
    Animation anim;

    bool holding;

    void FocusItem(bool first = false)
    {
        // An animation cut short leaves its views part of the way: then nothing may be skipped below.
        bool moving = anim != null && anim.State == Animation.States.Playing;
        if (anim != null) { anim.Stop(); anim.Dispose(); }
        anim = new Motion(holding ? 180 : 300) { DefaultAlphaFunction = EaseOut() };
        var cur = Current();
        // Only the card losing focus and the one gaining it are updated; zoom animation is suppressed during key repeat.
        if (focused != null && focused != cur && !focused.Dead)
        {
            focused.Card.BorderlineColor = new Color(0, 0, 0, 0);
            appName.Text = "";
            if (holding) focused.Card.Scale = new Vector3(1, 1, 1); else anim.AnimateTo(focused.Card, "Scale", new Vector3(1, 1, 1));
        }
        if (cur != null)
        {
            cur.Card.BorderlineColor = FocusRing;
            if (rowIndex == 0) { appName.Text = !Simple && heroTitle.Text == cur.Title ? "" : cur.Title; appName.PositionX = cur.X - AppNamePad; appName.RaiseToTop(); }
            cur.Card.RaiseToTop();
            var sc = new Vector3(FocusScale, FocusScale, 1);
            if (holding) cur.Card.Scale = sc; else anim.AnimateTo(cur.Card, "Scale", sc);
            var row = rows[rowIndex];
            float tx = row.ScrollX = LauncherLogic.TrackX(row.ScrollX, cur.X, cur.W, ScreenW, Left);
            // Only what actually changes is animated: a move inside a row that does not scroll touches neither the track,
            // the rows layer nor the full-screen dim, so the compositor redraws two cards instead of the whole stage.
            if (moving || Math.Abs(row.Track.PositionX - tx) > 0.5f) anim.AnimateTo(row.Track, "PositionX", tx);
            // Apps and Continue Watching stay anchored; from the third row onward, the focused row aligns at y=570.
            // The focused row always sits at the same height near the bottom; the rows already passed fade out above it
            // and the next one peeks below. The shelf stays on top and shows what is focused (FollowFocus).
            float ty = (Simple || featured.Count == 0 ? ShelfRowsTop - 140 : RowAnchorY) - row.Y;
            if (moving || Math.Abs(rowsLayer.PositionY - (ty - ClipY)) > 0.5f) anim.AnimateTo(rowsLayer, "PositionY", ty - ClipY);
            for (int i = 0; i < rows.Count; i++)
            {
                float target = i < rowIndex ? 0f : 1f;
                if (Math.Abs(rows[i].Holder.Opacity - target) > 0.01f) anim.AnimateTo(rows[i].Holder, "Opacity", target);
            }
            float dim = featured.Count == 0 ? 0f : RowsDimLevel;
            if (moving || Math.Abs(rowsDim.Opacity - dim) > 0.01f) anim.AnimateTo(rowsDim, "Opacity", dim);
            TitleFocus(rowIndex);
        }
        focused = cur;
        anim.Play();
        FollowFocus(cur);
        RequestImages();
        if (!first) ProbeMove("row" + rowIndex);
    }

    bool Simple => prefs.Layout == "sencillo";

    // Subtle dark veil over the wallpaper so typography remains legible while preserving the photo.
    Color TintColor() => new Color(T.TintR, T.TintG, T.TintB, Simple ? 0.30f : 0.45f);

    // Full scrim opacity is used over a hero backdrop or solid background; reduced over standalone wallpapers.
    void UpdateScrim()
    {
        if (scrim == null) return;
        float target = featured.Count > 0 || prefs.Wallpaper == "off" ? 1f : 0.5f;
        if (Math.Abs(scrim.Opacity - target) < 0.01f) return;
        var a = new Animation(250); a.AnimateTo(scrim, "Opacity", target); a.Play();
    }

    // Home modes: the full shelf with content rows, or "Sencillo" (wallpaper and the apps row).
    void ApplyLayout()
    {
        // "Sencillo" builds no content rows, so the shelf has nothing to feature and the wallpaper shows behind the apps row.
        // Home content is shown only on Home: on the Apps and TV pages it would cover the page (and the TV cutout).
        bool home = (appsPage == null || !appsPage.Visibility) && (tvPage == null || !tvPage.Visibility);
        if (home) { foreach (var h in heroImgs) h.Show(); scrim.Show(); heroLogo.Show(); }
        tabs.Show(); chipBar.Hide();
        // There is nothing to discover without content rows, so the first tab is plain "Home" in that mode.
        tabPills[0].text.Text = Simple ? L.TabHome : L.TabDiscover;
        LayoutShelf(!string.IsNullOrEmpty(shelfItem?.Logo));
        wallTint.BackgroundColor = TintColor();
        UpdateScrim();
        BuildFeedRows(lastFeed ?? ReadFeedCache() ?? new List<CachedRow>(), "layout");
    }

    // Top of the first row on Home: it peeks under the shelf, like the Apple TV app.
    // "Sencillo" has no shelf to peek under: its apps row always sits whole on screen (it was cut off at the bottom edge
    // while the focus was elsewhere).
    float RowsTop() { return Simple || featured.Count == 0 ? ShelfRowsTop - 140 : ShelfRowsTop; }

    void PlaceRows()
    {
        if (rowIndex > 0) return;
        var a = new Motion(300) { DefaultAlphaFunction = EaseOut() };
        a.AnimateTo(rowsLayer, "PositionY", RowsTop() - ClipY);
        a.Play();
    }

    string heroShown;

    void ShowBackdrop(Item it)
    {
        string url = it?.Local;
        if (url == heroShown) return;
        heroShown = url;
        var back = heroImgs[1 - heroFront]; var front = heroImgs[heroFront];
        if (url != null)
        {
            back.ResourceUrl = url;
            var reveal = new Animation(280) { DefaultAlphaFunction = EaseOut() };
            reveal.AnimateTo(back, "Opacity", 1f);
            heroFront = 1 - heroFront;
            reveal.Play();
            var delayFade = Keep(new Timer(70));
            delayFade.Tick += (o, e) =>
            {
                Drop(delayFade);
                var fadeOut = new Animation(220);
                fadeOut.AnimateTo(front, "Opacity", 0f);
                fadeOut.Play();
                return false;
            };
            delayFade.Start();
        }
        else
        {
            var fadeOut = new Animation(220);
            fadeOut.AnimateTo(front, "Opacity", 0f);
            fadeOut.Play();
        }
        Mark(url != null ? "hero" : "hero-off");
        UpdateScrim();
    }

    void OnKey(object sender, Window.KeyEventArgs e)
    {
        if (coldBoot && e.Key != null && e.Key.State == Key.StateType.Down && Uptime() < 90) BootLog("key", new { k = e.Key.KeyPressedName });
        if (e.Key == null || splash != null || !uiReady) return;      // keys wait until the start-up screen is gone
        lastInputAt = Environment.TickCount;
        if (overlayOn) { if (e.Key.State == Key.StateType.Down) OverlayKey(e.Key.KeyPressedName); return; }
        if (saverOn) { if (e.Key.State == Key.StateType.Down) HideSaver(); return; }
        string k = e.Key.KeyPressedName;
        bool ok = k == "Return" || k == "KP_Enter";
        // Running apps panel: OK goes to the app on key-up; holding it 800 ms closes the app.
        if (ok && runIndex >= 0)
        {
            if (e.Key.State == Key.StateType.Down)
            {
                if (okDownAt >= 0) return;
                okDownAt = Environment.TickCount; okConsumed = false;
                holdTimer?.Stop();
                holdTimer = Keep(new Timer(800));
                holdTimer.Tick += (o, a) => { Drop(holdTimer); if (okDownAt >= 0 && runIndex >= 0) { okConsumed = true; RunCloseSelected(); } return false; };
                holdTimer.Start();
            }
            else if (e.Key.State == Key.StateType.Up)
            {
                bool open = okDownAt >= 0 && !okConsumed;
                okDownAt = -1; holdTimer?.Stop();
                if (open) RunOpenSelected();
            }
            return;
        }
        // In the apps row, pressing OK launches on key-up; holding OK for 600 ms enters app reorder mode.
        if (ok && rowIndex == 0 && focused != null && !tvPreviewFocus && !tvFull && !shelfFocus && !pillFocus && sideIndex < 0 && headerIndex < 0 && railIndex < 0 && inputIndex < 0 && gridIndex < 0 && setIndex < 0 && kbIndex < 0 && tvIndex < 0 && !weatherOpen && !moving)
        {
            if (e.Key.State == Key.StateType.Down)
            {
                if (okDownAt >= 0) return;    // ignore key auto-repeat while held
                okDownAt = Environment.TickCount; okConsumed = false;
                holdTimer?.Stop();
                holdTimer = Keep(new Timer(600));
                holdTimer.Tick += (o, a) => { Drop(holdTimer); if (okDownAt >= 0) { okConsumed = true; StartMove(); } return false; };
                holdTimer.Start();
            }
            else if (e.Key.State == Key.StateType.Up)
            {
                bool open = okDownAt >= 0 && !okConsumed;
                okDownAt = -1; holdTimer?.Stop();
                if (open) Current()?.Open?.Invoke();
            }
            return;
        }
        // On the All apps page OK opens on key-up; holding it 600 ms adds the app to the Home row or takes it out.
        if (ok && gridIndex >= 0 && gridIndex < gridItems.Count && headerIndex < 0 && railIndex < 0 && sideIndex < 0 && inputIndex < 0 && setIndex < 0 && kbIndex < 0 && !weatherOpen)
        {
            if (e.Key.State == Key.StateType.Down)
            {
                if (okDownAt >= 0) return;
                okDownAt = Environment.TickCount; okConsumed = false;
                int at = gridIndex;
                holdTimer?.Stop();
                holdTimer = Keep(new Timer(600));
                holdTimer.Tick += (o, a) =>
                {
                    Drop(holdTimer);
                    if (okDownAt >= 0 && at == gridIndex && at < gridItems.Count)
                    {
                        okConsumed = true;
                        gridIcons.TryGetValue(gridItems[at].id, out var icon);
                        ToggleRowApp(gridItems[at].id, gridItems[at].label, icon);
                    }
                    return false;
                };
                holdTimer.Start();
            }
            else if (e.Key.State == Key.StateType.Up)
            {
                bool open = okDownAt >= 0 && !okConsumed;
                okDownAt = -1; holdTimer?.Stop();
                if (open) { try { Launch(gridItems[gridIndex].id); } catch (Exception ex) { Log("open-error", new { ex.Message }); } }
            }
            return;
        }
#if TVS_LOCAL
        // In the TV page list OK previews on key-up; holding it 600 ms marks or unmarks the channel as a favorite.
        if (ok && tvIndex >= 0 && !tvFull && !tvPreviewFocus && headerIndex < 0 && setIndex < 0 && inputIndex < 0 && sideIndex < 0)
        {
            if (e.Key.State == Key.StateType.Down)
            {
                if (okDownAt >= 0) return;
                okDownAt = Environment.TickCount; okConsumed = false;
                int at = tvIndex;
                holdTimer?.Stop();
                holdTimer = Keep(new Timer(600));
                holdTimer.Tick += (o, a) => { Drop(holdTimer); if (okDownAt >= 0 && at < tvChannels.Count) { okConsumed = true; ToggleFavorite(tvChannels[at].Id); } return false; };
                holdTimer.Start();
            }
            else if (e.Key.State == Key.StateType.Up)
            {
                bool preview = okDownAt >= 0 && !okConsumed;
                okDownAt = -1; holdTimer?.Stop();
                if (preview) Press(k);
            }
            return;
        }
#endif
        if (ok && e.Key.State == Key.StateType.Up) { okDownAt = -1; return; }
        if (e.Key.State != Key.StateType.Down) return;
        Press(k);
    }

    // Dev only: `aul_test launch TayroSmartTV.Native autopilot 1` replays a deterministic navigation walk
    // across the rows so frame-pacing benchmarks can be reproduced from the host computer.
    // On a cold boot the TV starts the startup app in the BACKGROUND (__K_BG_LAUNCH) and the TV viewer stays in front:
    // the screen is black (no picture) until something brings us forward, which took up to 20 s. Like the web launcher
    // did, ask the platform to bring us to the front, retrying at 1.5, 4 and 8 s until OnResume confirms it.
    bool bootRaised, resumedOnce;

    void SelfRaiseAfterBoot()
    {
        bootRaised = false;
        foreach (var ms in new uint[] { 1500, 4000, 8000 })
        {
            var t = Keep(new Timer(ms));
            t.Tick += (o, e) =>
            {
                Drop(t);
                if (bootRaised) return false;
                try
                {
                    var ac = new AppControl { ApplicationId = Application.Current.ApplicationInfo.ApplicationId, Operation = "http://tizen.org/appcontrol/operation/default" };
                    ac.ExtraData.Add("SkipReload", "Yes");
                    AppControl.SendLaunchRequest(ac);
                    Window.Default.Show(); Window.Default.Raise();
                    Log("boot-raise", new { ms });
                }
                catch (Exception ex) { Log("boot-raise-error", new { ex.Message }); }
                return false;
            };
            t.Start();
        }
    }

    int autopilotAt = -100000;

    void Press(string k)
    {
        if (diagOpen)
        {
            if (k == "Return" || k == "KP_Enter")
            {
                if (diagBtnIndex == 0) PingTelemetry();
                else CloseDiagnosticsDialog();
            }
            else if (k == "Left" || k == "Right") FocusDiagButton(diagBtnIndex == 0 ? 1 : 0);
            else if (k == "XF86Back" || k == "Escape") CloseDiagnosticsDialog();
            return;
        }
        if (k == "HoldReturn") { StartMove(); return; }      // autopilot synthetic event for holding OK
        if (moving)
        {
            if (k == "Left") MoveBy(-1);
            else if (k == "Right") MoveBy(1);
            else if (k == "Down") RemoveMovingFromRow();
            else if (k == "Return" || k == "KP_Enter" || k == "XF86Back" || k == "Escape") EndMove();
            return;
        }
        int now = Environment.TickCount; holding = now - lastKeyAt < 200; lastKeyAt = now;
        if (weatherOpen && setIndex < 0)
        {
            if (k == "Return" || k == "KP_Enter") { OpenSettings(); setDim.Hide(); ShowSetPage(L.WeatherTitle, WeatherOptions, 0); panelFromWeather = true; settingsPage.RaiseToTop(); }
            else if (k == "XF86Back" || k == "Escape" || k == "Up" || k == "Left") CloseWeather();
            return;
        }
        if (kbIndex >= 0)
        {
            int r = KeyRow(kbIndex), c = KeyCol(kbIndex);
            if (k == "Left" && c > 0) FocusKey(r == 5 ? (kbIndex == 34 ? 33 : 32) : kbIndex - 1);
            else if (k == "Right" && r == 5 && kbIndex < 34) FocusKey(kbIndex + 1);
            else if (k == "Right" && r < 5 && c < KbCols - 1 && kbIndex + 1 < 32) FocusKey(kbIndex + 1);
            else if (k == "Down" && r < 5) FocusKey(KeyAt(r + 1, c));
            else if (k == "Up" && r > 0) FocusKey(KeyAt(r - 1, r == 5 ? (kbIndex == 32 ? 1 : kbIndex == 33 ? 3 : 5) : c));
            else if (k == "Return" || k == "KP_Enter") TypeKey();
            else if (k == "XF86Back" || k == "Escape") { CloseCitySearch(); ShowSetPage(setPageTitle, setPageBuild, setIndex); }
            return;
        }
        if (setIndex >= 0 && rowMoving)
        {
            if (k == "Up" || k == "Down") MoveSetRow(k == "Up" ? -1 : 1);
            else if (k == "Return" || k == "KP_Enter" || k == "Left" || k == "XF86Back" || k == "Escape") { rowMoving = false; setHint.Text = setRows[setIndex].Hint; FocusSet(setIndex); }
            return;
        }
        if (setIndex >= 0 && (k == "Left" || k == "Right") && setRows[setIndex].Adjust != null)
        {
            setRows[setIndex].Adjust(k == "Left" ? -1 : 1);
            RefreshSet();
            return;
        }
        if (setIndex >= 0 && k == "Right" && setRows[setIndex].Sub)
        {
            rowMoving = true;
            setViews[setIndex].row.BackgroundColor = Accent;
            setViews[setIndex].label.TextColor = Text;
            setHint.Text = L.MoveRowHint;
            return;
        }
        if (setIndex >= 0)
        {
            if (k == "Up" && setIndex > 0) FocusSet(setIndex - 1);
            else if (k == "Down" && setIndex < setRows.Count - 1) FocusSet(setIndex + 1);
            else if (k == "Return" || k == "KP_Enter" || (k == "Right" && setRows[setIndex].Chevron))
            {
                Log("set-enter", new { title = setPageTitle, index = setIndex, label = setRows[setIndex].Label });
                setRows[setIndex].Run?.Invoke();
                if (setIndex >= 0 && setIndex < setRows.Count) RefreshSet();
            }
            else if (k == "XF86Back" || k == "Escape" || k == "Left")
            {
                if (setPageTitle == L.Wallpaper) ApplyWallpaper();
                if (setStack.Count > 0) { var (t, b, i) = setStack.Pop(); ShowSetPage(t, b, i); }
                else CloseSettings();
            }
            return;
        }
        if (runIndex >= 0) { RunKey(k); return; }
        if (inputIndex >= 0)
        {
            var inputs = Inputs;
            if (k == "Up" && inputIndex > 0) FocusInput(inputIndex - 1);
            else if (k == "Down" && inputIndex < inputs.Length - 1) FocusInput(inputIndex + 1);
            else if (k == "Return" || k == "KP_Enter") { int src = inputs[inputIndex].source; string sname = inputs[inputIndex].name; CloseInputs(); LaunchTvViewer(src, sname); }
            else if (k == "XF86Back" || k == "Escape" || k == "Left" || k == "Right" || k == "Up") CloseInputs();
            return;
        }
#if TVS_LOCAL
        if (tvFull) { FullKey(k); return; }
        // CH+/CH− and the number keys outside the TV page go straight to that channel in full screen.
        if ((tvPage == null || !tvPage.Visibility) && setIndex < 0 && inputIndex < 0 && sideIndex < 0 && IsChannelKey(k)) { HomeChannelKey(k); return; }
#endif
        if (tvPreviewFocus)
        {
            if (k == "Left" || k == "XF86Back" || k == "Escape") { FocusPreview(false); FocusTv(tvLastIndex); }
            else if (k == "Up") { FocusPreview(false); FocusHeader(tabPills.FindIndex(t => t.text.Text == L.TabTv)); }
            else if (k == "Return" || k == "KP_Enter")
            {
                var it = tvItems.FirstOrDefault(t => t.id == tvPreviewId) ?? tvItems[Math.Clamp(tvLastIndex, 0, tvItems.Count - 1)];
#if TVS_LOCAL
                // The preview already plays this channel: grow it to full screen inside our window (no hand-over to the
                // TV viewer, so no black). Otherwise fall back to the viewer.
                if (videoRouted && tvPreviewId == it.id) { EnterFullscreen(); return; }
#endif
                FocusPreview(false);
                TuneChannel(it.id, it.name);
            }
            return;
        }
        if (tvIndex >= 0)
        {
            if (k == "Down" && tvIndex < tvItems.Count - 1) FocusTv(tvIndex + 1);
            else if (k == "Up" && tvIndex > 0) FocusTv(tvIndex - 1);
            else if (k == "Up") { FocusTv(-1); FocusHeader(tabPills.FindIndex(t => t.text.Text == L.TabTv)); }
            else if (k == "Right") FocusPreview(true);
#if TVS_LOCAL
            else if (DigitOf(k) != null) ListDigit(DigitOf(k).Value);
            else if (k == "Return" || k == "KP_Enter") PreviewChannel(tvIndex);
#endif
            else if (k == "XF86Back" || k == "Escape") { FocusTv(-1); ShowHome(); FocusHeader(-1); rowIndex = 0; FocusShelf(true); }
            return;
        }
        if (gridIndex >= 0)
        {
            int n = gridItems.Count;
            if (k == "Left" && gridIndex % GridCols == 0) { }
            else if (k == "Left" && gridIndex % GridCols == 0) { FocusGrid(-1); gridIndex = -1; FocusRail(0); }
            else if (k == "Left") FocusGrid(gridIndex - 1);
            else if (k == "Right" && gridIndex % GridCols < GridCols - 1 && gridIndex + 1 < n) FocusGrid(gridIndex + 1);
            else if (k == "Down" && gridIndex + GridCols < n) FocusGrid(gridIndex + GridCols);
            else if (k == "Down" && gridIndex / GridCols < (n - 1) / GridCols) FocusGrid(n - 1);
            else if (k == "Up" && gridIndex >= GridCols) FocusGrid(gridIndex - GridCols);
            else if (k == "Up") { FocusGrid(-1); gridIndex = -1; FocusHeader(1); }
            else if (k == "XF86Back" || k == "Escape") { FocusGrid(-1); ShowHome(); FocusHeader(-1); rowIndex = 0; FocusShelf(true); }
            return;
        }
        if (sideIndex >= 0)
        {
            if (k == "Up") FocusSide(PrevSide(sideIndex));
            else if (k == "Down") FocusSide(NextSide(sideIndex));
            else if (k == "Return" || k == "KP_Enter" || (k == "Right" && sideItems[sideIndex].sub)) sideItems[sideIndex].run();
            else if (k == "XF86Back" || k == "Escape" || k == "Left") MenuBack();
            return;
        }
        if (pillFocus)
        {
            int at = iconIdx;
            if (k == "Return" || k == "KP_Enter") { if (at == ControlIcon) { OpenRunning(); return; } FocusIcon(-1); if (at == 0) OpenSide(0, () => FocusIcon(0)); else OpenSettings(); }
            else if (k == "Left") { if (at == 1) FocusIcon(0); else if (at == 0) FocusIcon(ControlIcon); else { FocusIcon(-1); FocusHeader(tabPills.Count - 1); } }
            else if (k == "Right" && at == ControlIcon) FocusIcon(0);
            else if (k == "Right" && at == 0) FocusIcon(1);
            else if (k == "Down" || k == "XF86Back" || k == "Escape") { FocusIcon(-1); ReturnFocus(); }
            return;
        }
        if (shelfFocus)
        {
            if (k == "Down" && rows.Count > 0) { FocusShelf(false); rowIndex = 0; itemIndex = Math.Min(itemIndex, rows[0].Items.Count - 1); FocusItem(); }
            else if (k == "Up") { FocusShelf(false, keepPage: true); FocusHeader(0); }
            else if (k == "Left") ShowShelf(shelfIdx - 1);
            else if (k == "Right") ShowShelf(shelfIdx + 1);
            else if (k == "Return" || k == "KP_Enter") ShelfItem()?.Open?.Invoke();
            return;
        }
        if (railIndex >= 0)
        {
            if (k == "Up" && railIndex > 0) FocusRail(railIndex - 1);
            else if (k == "Down" && railIndex < headerItems.Count - 1) FocusRail(railIndex + 1);
            else if (k == "Right" || k == "XF86Back" || k == "Escape") { FocusRail(-1); if (appsPage != null && appsPage.Visibility && gridItems.Count > 0) FocusGrid(0); else if (tvPage != null && tvPage.Visibility && tvItems.Count > 0) FocusTv(Math.Max(0, tvItems.FindIndex(t => t.id == tvCurrentId))); else FocusItem(); }
            else if (k == "Return" || k == "KP_Enter") { int i = railIndex; if (i != 0) FocusRail(-1); OpenHeader(i + tabPills.Count + 1); }
            return;
        }
        if (headerIndex >= 0)
        {
            int count = tabPills.Count + 1, n = tabPills.Count;
            if (k == "Left") { if (headerIndex == 0) FocusHeader(n); else if (headerIndex > 0 && headerIndex < n) FocusHeader(headerIndex - 1); }
            else if (k == "Right") { if (headerIndex == n) FocusHeader(0); else if (headerIndex == n - 1) FocusIcon(ControlIcon); else if (headerIndex < n - 1) FocusHeader(headerIndex + 1); }
            else if (k == "Left" && headerIndex > 0) FocusHeader(headerIndex - 1);
            else if (k == "Right" && headerIndex < count - 1) FocusHeader(headerIndex + 1);
            else if (k == "Down" && appsPage != null && appsPage.Visibility && gridItems.Count > 0) { FocusHeader(-1); FocusGrid(0); }
            else if (k == "Down" && tvPage != null && tvPage.Visibility && tvItems.Count > 0) { FocusHeader(-1); FocusTv(Math.Max(0, tvItems.FindIndex(t => t.id == tvCurrentId))); }
            else if (k == "Down") { FocusHeader(-1); ReturnFocus(); }
            else if (k == "Return" || k == "KP_Enter") OpenHeader(headerIndex);
            return;
        }
        if (k == "Up" && rowIndex == 0)
        {
            if (anim != null) anim.Stop();
            if (focused != null) UnfocusCard();
            if (featured.Count > 0) FocusShelf(true); else FocusHeader(0);
            return;
        }
        var row = rows[rowIndex];
        // The apps row goes round: Left on the first tile lands on the last, Right on the last on the first.
        if (k == "Left" && itemIndex == 0 && rowIndex == 0 && row.Items.Count > 1) itemIndex = row.Items.Count;      // one past: the step below lands on the last
        else if (k == "Right" && itemIndex == row.Items.Count - 1 && rowIndex == 0 && row.Items.Count > 1) itemIndex = -1;
        else if (k == "Left" && itemIndex == 0) return;
        if (k == "Left" && itemIndex == 0)
        {
            if (anim != null) anim.Stop();
            if (focused != null) UnfocusCard();
            FocusRail(0);
            return;
        }
        if (k == "Left") itemIndex = Math.Max(0, itemIndex - 1);
        else if (k == "Right") itemIndex = Math.Min(row.Items.Count - 1, itemIndex + 1);
        else if (k == "Down" && rowIndex < rows.Count - 1) { rowIndex++; itemIndex = Math.Min(itemIndex, rows[rowIndex].Items.Count - 1); }
        else if (k == "Up" && rowIndex > 0) { rowIndex--; itemIndex = Math.Min(itemIndex, rows[rowIndex].Items.Count - 1); }
        else if (k == "Return" || k == "KP_Enter") { Current()?.Open?.Invoke(); return; }
        else return;
        // Apply pending fresh feed rows once the user returns to the apps row so nothing shifts under focus.
        if (rowIndex == 0 && pendingFresh != null) { var f = pendingFresh; pendingFresh = null; BuildFeedRows(f, "fresh"); }
        int k0 = Environment.TickCount;
        try { FocusItem(); }
        catch (Exception ex) { Log("focus-error", new { type = ex.GetType().Name, ex.Message, stack = ex.StackTrace }); }
        finally { Mark("key" + (Environment.TickCount - k0)); }
    }
}
