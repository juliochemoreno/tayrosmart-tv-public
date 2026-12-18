// Home bar over an app (2026-12-18, after Vetro's launcher): with the option on (Settings > Home look), the Home key over a
// running app shows a bar at the bottom while the app keeps playing behind. It holds only the apps row (no icons).
// Home again goes to the full Home, Back (or a few seconds without keys) returns
// to the app. The file <data>/overlaytest also turns it on (kept from the first experiment, for testing).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Tizen.Applications;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;
using Timer = Tizen.NUI.Timer;

public sealed partial class TayroSmartTV
{
    // Video apps pause under the bar, and YouTube's picture goes black (checked on the TV with enlightenment_info,
    // 2026-12-18). Home reaches us as a launch from Vetro's custom launcher, so the TV treats it as an app switch and
    // iconifies the app in front as fully obscured, even with our window declared see-through. Vetro's own dock avoids it
    // with a separate notification-level window the size of the bar that never switches apps. A Vetro that hands Home over
    // lets us do the same (FloatBar.cs); this path stays for one that launches us.
    bool overlayOn, overlayArmed;       // armed by a pause: only a return from another app can open the bar
    // The window is transparent (the TV picture shows through it), and a transparent window does not cover the app under
    // it: the TV kept that app "visible", so it went on playing behind Home and had to be closed (2026-12-18). Declared
    // opaque while our own screens fill the display, the app under goes to the background like under Samsung's Home. It
    // is see-through only when another app's window behind must show: the bar over an app, and the hand-over to the TV
    // viewer. Our own full-screen TV and the screen saver clips stay opaque: their picture is a hardware layer under every
    // window, not a window, and see-through there brought the app left in the background (YouTube) up over the channel.
    bool? windowOpaque;
    void SetOpaque(bool on)
    {
        if (windowOpaque == on) return;
        windowOpaque = on;
        try { Window.Default.SetOpaqueState(on); Log("window-opaque", new { on }); }
        catch (Exception ex) { Log("window-opaque-error", new { on, ex.Message }); }
    }

    bool weAreInFront = true;           // our own Home is what the user sees (false while an app is in front, or the bar is up or hidden)
    int overlayAt;
    string overlayApp;
    View overlayBar, overlayTrack;
    Window overlayBarWin;
    TextLabel overlayName;
    Timer overlayHideTimer;

    // One entry per app in the bar.
    sealed class BarSlot { public View Card; public string Name; public int X, W; public bool Icon; public Action Open; }
    readonly List<BarSlot> barSlots = new List<BarSlot>();
    int barIndex;

    const int BarTile = 110, BarGap = 30, BarH = 330, BarTileY = 150;
    const int BarHideMs = 10000;

    bool HomeBarOn
    {
        get
        {
            if (prefs.HomeBar) return true;
            try { return File.Exists(System.IO.Path.Combine(Application.Current.DirectoryInfo.Data, "overlaytest")); } catch { return false; }
        }
    }

    // Called first thing when we come to the front (resume) and when Home is pressed (app control). True: the caller does nothing more.
    bool OverlayHandles(string why)
    {
        if (overlayOn)
        {
            // The floating bar opens without a launch, so a launch request now is Vetro launching us: the full Home.
            if (barInFloat && why == "home") { LeaveOverlay("home"); return false; }
            // The same Home press arrives twice (resume, then the launch request): only a later one is "Home again".
            if (why == "resume" || Environment.TickCount - overlayAt < 1500) return true;
            LeaveOverlay("home");
            return false;       // go on to the full Home
        }
        // Only the Home key opens the bar (it arrives as a launch request). A plain resume is not Home: an app's splash closing
        // resumes us too, and opening the bar there sent Back into a loop (2026-12-18: back, relaunch, resume, bar again).
        // Not while our own Home or Settings is on screen (weAreInFront): there Home means "back to the start of Home".
        if (why != "home" || !overlayArmed || weAreInFront || !uiReady || !HomeBarOn) return false;
        // Home again over the floating bar: Vetro launches us for the full Home (FloatBar.cs).
        if (Environment.TickCount - fullHomeAskedAt < 5000) { fullHomeAskedAt = -100000; return false; }
        overlayArmed = false;
        string behind = AppBehind(out string fs, out string prev);
        if (!RealApp(behind)) { Log("overlay-skip", new { why, fs, prev }); return false; }
        overlayOn = true; overlayAt = Environment.TickCount; overlayApp = behind;
        Window.Default.BackgroundColor = new Color(0, 0, 0, 0);
        stage.Opacity = 0f; SetOpaque(false);
        // The Home's TV preview cuts a hole in our window: it showed as a black box over the app (2026-12-18).
        StopHeroVideo(park: false);
        StopLiveVideo(release: true);
        SetVideoWindowMode(false);
        BuildBar();
        overlayBar.Show(); overlayBar.RaiseToTop();
        weAreInFront = false;
        barIndex = -1;
        FocusBar(0);
        try { Window.Default.Show(); Window.Default.Raise(); } catch { }      // Back hides the window
        RestartBarTimer();
        Log("overlay-enter", new { why, app = behind, fs, slots = barSlots.Count });
        return true;
    }

    // The app the bar goes over: the full-screen app (launched by Home we start over it and it stays "full screen", seen
    // 2026-12-18; the "previous app" named the one before it, so choosing that app's tile only hid the bar), else the previous app.
    string AppBehind() => AppBehind(out _, out _);
    string AppBehind(out string fs, out string prev)
    {
        fs = null; IntPtr p = vconf_get_str("memory/appfw/current_fullscreen_appid");
        if (p != IntPtr.Zero) { try { fs = Marshal.PtrToStringAnsi(p); } finally { free(p); } }
        prev = PreviousApp();
        return RealApp(fs) ? fs : prev;
    }

    void LeaveOverlay(string how)
    {
        overlayOn = false;
        overlayHideTimer?.Stop();
        overlayBar?.Hide();
        Log("overlay-leave", new { how, app = overlayApp, ms = Environment.TickCount - overlayAt });
        overlayArmed = false;
        if (barInFloat)
        {
            // The bar was in its own window over the app (FloatBar.cs): our main window never moved, so there is nothing to undo.
            // Back and the time running out leave the app in front; the next Home is handed to us again.
            HideFloatBar();
            if (how == "back") overlayArmed = true;
            return;
        }
        // Back: the app is still there under us, so our window just steps aside. (Launching the app again restarted its splash
        // and brought us back to the front.) The Home key shows and raises the window again (BackToHome).
        if (how == "back") { overlayArmed = true; try { Window.Default.Hide(); } catch (Exception ex) { Log("overlay-back-error", new { ex.Message }); } return; }
        // Another app was opened from the bar: it takes the front and pauses us; the next Home starts from there.
        if (how == "launch") return;
        // To the full Home: what a normal return does.
        weAreInFront = true;
        stage.Opacity = 1f; SetOpaque(true);
        SetNewHome(true, "overlay-home");
        HomeVideoAfterBar();
    }

    void HomeVideoAfterBar()
    {
        SetVideoWindowMode(true);
        PrepareVideo("overlay-home");
    }

    // The apps of the Home row and the three header icons, built afresh each time (the row may have changed).
    void BuildBar()
    {
        if (overlayBar == null)
        {
            overlayBar = new View { Position2D = new Position2D(0, ScreenH - BarH), Size2D = new Size2D(ScreenW, BarH) };
            // Dark fade from the bottom up, so the bar reads over any picture.
            var fade = new GradientVisual { StartPosition = new Vector2(0, -0.5f), EndPosition = new Vector2(0, 0.5f),
                StopColor = new PropertyArray().Add(new PropertyValue(new Color(0, 0, 0, 0))).Add(new PropertyValue(new Color(0, 0, 0, 0.62f))).Add(new PropertyValue(new Color(0, 0, 0, 0.88f))),
                StopOffset = new PropertyArray().Add(new PropertyValue(0f)).Add(new PropertyValue(0.45f)).Add(new PropertyValue(1f)) };
            overlayBar.Add(new View { Size2D = new Size2D(ScreenW, BarH), Background = fade.OutputVisualMap });
            overlayName = Label("", Left, BarTileY - 66, 900, 44, 28, Text, DisplayFont, "bold");
            overlayBar.Add(overlayName);
            // Apps scroll inside a clip that stops before the icons.
            var clip = new View { Position2D = new Position2D(0, BarTileY - 20), Size2D = new Size2D(AppsClipW, BarTile + 40), ClippingMode = ClippingModeType.ClipChildren };
            overlayTrack = new View { Position2D = new Position2D(0, 0), Size2D = new Size2D(AppsClipW, BarTile + 40) };
            clip.Add(overlayTrack);
            overlayBar.Add(clip);
        }
        // The same bar goes in the floating window (its own coordinates start at the bar) or at the bottom of ours.
        var win = barInFloat ? floatWin : Window.Default;
        if (overlayBarWin != win)
        {
            overlayBar.Unparent();
            win.Add(overlayBar);
            overlayBarWin = win;
        }
        overlayBar.Position2D = new Position2D(0, barInFloat ? 0 : ScreenH - BarH);
        foreach (var s in barSlots) { s.Card.Unparent(); s.Card.Dispose(); }
        barSlots.Clear();
        overlayTrack.Position2D = new Position2D(0, 0);
        int x = Left;
        var items = rows.Count > 0 ? rows[0].Items : new List<Item>();
        foreach (var it in items)
        {
            if (it.Key == "continue" || it.Open == null || !rowDefs.TryGetValue(it.Key, out var def)) continue;
            var card = BarTileView(def);
            card.Position2D = new Position2D(x, 20);
            if (SameApp(def.Id, overlayApp))
            {
                // The app behind: a small dot under it, like running apps on the Home row.
                card.Add(new View { Position2D = new Position2D(BarTile / 2 - 12, BarTile + 6), Size2D = new Size2D(24, 4), CornerRadius = new Vector4(2, 2, 2, 2), BackgroundColor = new Color(1, 1, 1, 0.75f) });
            }
            overlayTrack.Add(card);
            var open = it.Open; string id = def.Id;
            barSlots.Add(new BarSlot { Card = card, Name = it.Title, X = x, W = BarTile, Open = () => OpenFromBar(id, open) });
            x += BarTile + BarGap;
        }
    }

    int AppsClipW => ScreenW;

    // A square tile like the Home row's bar look: the app's own icon over the whole tile, or its logo on its colours.
    View BarTileView(AppDef a)
    {
        const int S = BarTile, R = 26;
        var card = new View { Size2D = new Size2D(S, S), CornerRadius = new Vector4(R, R, R, R), BackgroundColor = Hex(a.From ?? "#232a36"), BorderlineWidth = RingW, BorderlineColor = new Color(0, 0, 0, 0), BorderlineOffset = 2 };
        card.PivotPoint = new Position(.5f, .5f, .5f); card.PositionUsesPivotPoint = false;
        card.Add(new View { Size2D = new Size2D(S, S), Background = Gradient(a.From ?? "#232a36", a.To ?? "#2f3847", R) });
        string ownIcon = LookIcon(a.Id) ?? (a.OwnIconSquare ? OwnIcon(a.Id) : null);
        if (IsVetroInput(a.Id) && ownIcon == null)
        {
            card.Add(new ImageView { ResourceUrl = root + "icons/inputs-light.svg", Position2D = new Position2D((S - 40) / 2, 18), Size2D = new Size2D(40, 40) });
            var il = Label(a.Label, 6, 64, S - 12, 32, 17, Text, UiFont, "semiBold"); il.HorizontalAlignment = HorizontalAlignment.Center;
            card.Add(il);
        }
        else if (a.Logo != null && ownIcon == null)
        {
            string file = a.Logo.Contains(".") ? a.Logo : a.Logo + ".svg";
            card.Add(new ImageView { ResourceUrl = root + "tiles/" + file, Position2D = new Position2D(12, 12), Size2D = new Size2D(S - 24, S - 24), FittingMode = FittingModeType.ShrinkToFit });
        }
        else if ((ownIcon ?? a.Icon) != null && File.Exists(ownIcon ?? a.Icon))
        {
            bool glyph = LookGlyph(LookKey(a.Id)) && LookIcon(a.Id) != null;
            int side = glyph ? 68 : S;
            card.Add(new ImageView { ResourceUrl = ownIcon ?? a.Icon, Position2D = new Position2D((S - side) / 2, (S - side) / 2), Size2D = new Size2D(side, side), FittingMode = glyph ? FittingModeType.ShrinkToFit : FittingModeType.ScaleToFill, CornerRadius = new Vector4(R, R, R, R) });
        }
        else
        {
            string word = a.Word ?? (a.Label ?? "?").Substring(0, Math.Min(2, (a.Label ?? "?").Length)).ToUpperInvariant();
            var w = Label(word, 0, 0, S, S, 34, Text, DisplayFont, "extraBold");
            w.HorizontalAlignment = HorizontalAlignment.Center;
            card.Add(w);
        }
        return card;
    }

    // YouTube runs as com.samsung.tv.cobalt-yt but is opened through 9Ur5IzDKqV.TizenYouTube: the same app for the bar.
    static bool SameApp(string a, string b)
    {
        if (a == null || b == null) return false;
        if (a == b) return true;
        var yt = new[] { "9Ur5IzDKqV.TizenYouTube", "com.samsung.tv.cobalt-yt" };
        return yt.Contains(a) && yt.Contains(b);
    }

    void OpenFromBar(string id, Action open)
    {
        if (SameApp(id, overlayApp)) { LeaveOverlay("back"); return; }
        // Another app: the one behind is closed (only a streaming app, so nothing keeps playing unseen), then the new one opens.
        string behind = overlayApp;
        LeaveOverlay("launch");
        if (behind != null && IsStreamingApp(behind) && !IsSelf(behind))
        {
            var stop = Vetro.StopApp(behind);
            stop.ContinueWith(t => Log("overlay-stop-behind", new { app = behind, ok = t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion && t.Result }));
        }
        try { open(); } catch (Exception ex) { Log("overlay-open-error", new { id, ex.Message }); }
    }

    void FocusBar(int i)
    {
        if (barSlots.Count == 0) return;
        i = Math.Max(0, Math.Min(barSlots.Count - 1, i));
        if (barIndex >= 0 && barIndex < barSlots.Count)
        {
            var old = barSlots[barIndex];
            old.Card.BorderlineColor = new Color(0, 0, 0, 0);
            old.Card.Scale = new Vector3(1, 1, 1);
            if (old.Icon) old.Card.BackgroundColor = new Color(1, 1, 1, 0.12f);
        }
        barIndex = i;
        var s = barSlots[i];
        s.Card.BorderlineColor = FocusRing;
        if (s.Icon) s.Card.BackgroundColor = new Color(1, 1, 1, 0.24f);
        else s.Card.Scale = new Vector3(1.08f, 1.08f, 1);
        if (!s.Icon)
        {
            // Keep the focused app inside the clip.
            int shift = -overlayTrack.Position2D.X;
            if (s.X + s.W + Left - shift > AppsClipW) shift = s.X + s.W + Left - AppsClipW;
            if (s.X - Left - shift < 0) shift = Math.Max(0, s.X - Left);
            overlayTrack.Position2D = new Position2D(-shift, 0);
            overlayName.HorizontalAlignment = HorizontalAlignment.Begin;
            overlayName.Position2D = new Position2D(Math.Max(Left, s.X - shift), BarTileY - 66);
        }
        else
        {
            overlayName.HorizontalAlignment = HorizontalAlignment.End;
            overlayName.Position2D = new Position2D(ScreenW - Left - 900, BarTileY - 66);
        }
        overlayName.Text = s.Name ?? "";
    }

    void RestartBarTimer()
    {
        overlayHideTimer?.Stop();
        overlayHideTimer = new Timer(BarHideMs);
        overlayHideTimer.Tick += (o, e) => { if (overlayOn) LeaveOverlay("back"); return false; };
        overlayHideTimer.Start();
    }

    // Keys while the bar is up: Left and Right move, OK opens, Back returns to the app.
    bool OverlayKey(string k)
    {
        if (!overlayOn) return false;
        RestartBarTimer();
        switch (k)
        {
            case "XF86Back": case "Escape": LeaveOverlay("back"); break;
            // The bar goes round, as the Home's apps row: Left on the first app lands on the last, Right on the last on the first.
            case "Left": if (barSlots.Count > 1) FocusBar(barIndex <= 0 ? barSlots.Count - 1 : barIndex - 1); break;
            case "Right": if (barSlots.Count > 1) FocusBar(barIndex >= barSlots.Count - 1 ? 0 : barIndex + 1); break;
            case "Return": case "KP_Enter":
                if (barIndex >= 0 && barIndex < barSlots.Count) barSlots[barIndex].Open?.Invoke();
                break;
        }
        return true;
    }
}
