using System;
using System.Collections.Generic;
using System.Linq;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;
using Timer = Tizen.NUI.Timer;

// Live TV only: compiled when the local TV module is present (TVS_LOCAL).
#if TVS_LOCAL
// The programme guide in full screen: channels in rows, time in columns, over the picture (Up with the banner showing, or the
// remote's guide key). The idea and the keys follow Vetro's tuner; the schedule is the one TayroSmartTV.Guide.cs reads.
public partial class TayroSmartTV
{
    const int GgRows = 6, GgRowH = 78, GgGap = 8, GgChanW = 330, GgPad = 36, GgHead = 204, GgRuler = 44;
    const long GgSpan = 2 * 3600;
    static int GgW => ScreenW - 128;
    static int GgH => GgHead + GgRuler + GgRows * (GgRowH + GgGap) + 58;
    static int GgTimeW => GgW - 2 * GgPad - GgChanW;

    View guideCard, guideBody;
    bool guideOpen;
    int guideRow, guideTop;
    long guideTime, guideWindow;
    Timer guideIdleTimer;
    List<TayroPrivate.TvsLocal.Channel> guideChannels = new List<TayroPrivate.TvsLocal.Channel>();

    List<GuideEvent> GuideEvents(ulong id) => tvSchedule.TryGetValue(id, out var ev) ? ev.OrderBy(e => e.Start).ToList() : new List<GuideEvent>();

    static long UnixNow() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    void OpenGuide()
    {
        if (tvChannels.Count == 0) return;
        RefreshSchedule();
        guideChannels = tvChannels.ToList();
        if (guideCard == null)
        {
            guideCard = new View { Position2D = new Position2D(64, ScreenH - GgH - 48), Size2D = new Size2D(GgW, GgH), CornerRadius = new Vector4(28, 28, 28, 28), BorderlineWidth = 1, BorderlineColor = new Color(1, 1, 1, 0.12f) };
            guideBody = new View { Size2D = new Size2D(GgW, GgH) };
            guideCard.Add(guideBody);
            Window.Default.Add(guideCard);
        }
        guideCard.BackgroundColor = new Color(T.Menu.R, T.Menu.G, T.Menu.B, 0.95f);
        guideRow = Math.Max(0, guideChannels.FindIndex(c => c.Id == tvCurrent));
        guideTime = UnixNow();
        guideWindow = LauncherLogic.GuideWindow(0, GgSpan, guideTime, guideTime);
        guideOpen = true;
        fullBannerTimer?.Stop(); fullBanner?.Hide();
        DrawGuide();
        guideCard.Show(); guideCard.RaiseToTop();
        KeepGuideOpen();
        Log("guide-open", new { rows = guideChannels.Count, withData = guideChannels.Count(c => tvSchedule.ContainsKey(c.Id)) });
    }

    void CloseGuide()
    {
        if (!guideOpen) return;
        guideOpen = false;
        guideIdleTimer?.Stop();
        guideCard?.Hide();
    }

    void KeepGuideOpen()
    {
        guideIdleTimer?.Stop();
        guideIdleTimer = Keep(new Timer(60000));
        guideIdleTimer.Tick += (o, e) => { Drop(guideIdleTimer); CloseGuide(); return false; };
        guideIdleTimer.Start();
    }

    void GuideKey(string k)
    {
        KeepGuideOpen();
        bool ok = k == "Return" || k == "KP_Enter", back = k == "XF86Back" || k == "Escape";
        int n = guideChannels.Count;
        if (back || k == "XF86ChannelGuide" || k == "Guide") { CloseGuide(); return; }
        if (ok)
        {
            var id = guideChannels[guideRow].Id;
            CloseGuide();
            if (id != tvCurrent) FullTune(id); else ShowFullBanner();
            return;
        }
        if (k == "Up" || k == "Down") guideRow = LauncherLogic.ListMove(guideRow, n, k == "Down" ? 1 : -1);
        else if (k == "XF86RaiseChannel" || k == "ChannelUp") guideRow = LauncherLogic.ListMove(guideRow, n, -GgRows);
        else if (k == "XF86LowerChannel" || k == "ChannelDown") guideRow = LauncherLogic.ListMove(guideRow, n, GgRows);
        else if (k == "Left" || k == "Right")
        {
            var ev = GuideEvents(guideChannels[guideRow].Id);
            long now = UnixNow();
            int i = LauncherLogic.GuideFocusIndex(ev, guideTime);
            if (i < 0) return;
            int j = Math.Clamp(i + (k == "Right" ? 1 : -1), 0, ev.Count - 1);
            if (ev[j].End <= now) return;                      // nothing before what is on air
            guideTime = Math.Max(now, ev[j].Start);
        }
        else { Log("guide-key", new { k }); return; }
        DrawGuide();
    }

    void DrawGuide()
    {
        foreach (var v in guideBody.Children.ToList()) { guideBody.Remove(v); v.Dispose(); }
        long now = UnixNow();
        if (guideTime < now) guideTime = now;
        var rowEvents = GuideEvents(guideChannels[guideRow].Id);
        int fi = LauncherLogic.GuideFocusIndex(rowEvents, guideTime);
        var focus = fi >= 0 ? rowEvents[fi] : null;
        guideWindow = LauncherLogic.GuideWindow(guideWindow, GgSpan, focus != null ? Math.Max(now, focus.Start) : guideTime, now);
        guideTop = LauncherLogic.ScrollTop(guideTop, guideRow, GgRows, guideChannels.Count);
        string hm(long t) { var d = DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime; return prefs.Clock12 ? d.ToString("h:mm tt", L.Culture) : d.ToString("HH:mm"); }

        // Head: the focused programme.
        var fc = guideChannels[guideRow];
        guideBody.Add(Label(focus != null && focus.Title.Length > 0 ? focus.Title : L.GuideNoInfo, GgPad, 26, GgW - 2 * GgPad - 220, 54, 36, Text, DisplayFont, "bold"));
        guideBody.Add(Label((focus != null ? hm(focus.Start) + " – " + hm(focus.End) + "      " : "") + fc.Major + "  " + fc.Name, GgPad, 86, GgW - 2 * GgPad, 34, 23, Muted, UiFont, "medium"));
        if (focus != null && focus.Description.Length > 0)
        {
            var about = Label(focus.Description, GgPad, 126, GgW - 2 * GgPad, 62, 21, new Color(1, 1, 1, 0.72f), UiFont, "normal");
            about.MultiLine = true; about.Ellipsis = true;
            guideBody.Add(about);
        }
        var clock = Label(ClockText(), GgW - GgPad - 200, 28, 200, 50, 30, Muted, DisplayFont, "semiBold");
        clock.HorizontalAlignment = HorizontalAlignment.End;
        guideBody.Add(clock);

        // Ruler: a mark every half hour.
        int x0 = GgPad + GgChanW, y0 = GgHead;
        for (long t = guideWindow; t < guideWindow + GgSpan; t += 1800)
            guideBody.Add(Label(hm(t), x0 + (int)((t - guideWindow) * GgTimeW / GgSpan) + 6, y0, 200, 30, 20, Muted, UiFont, "medium"));

        int yRows = y0 + GgRuler;
        for (int r = guideTop; r < Math.Min(guideChannels.Count, guideTop + GgRows); r++)
        {
            var c = guideChannels[r];
            int y = yRows + (r - guideTop) * (GgRowH + GgGap);
            bool rowFocus = r == guideRow, playing = c.Id == tvCurrent;
            var num = Label(c.Major.ToString(), GgPad, y, 56, GgRowH, 26, playing ? T.AccentSoft : Muted, DisplayFont, "bold");
            num.VerticalAlignment = VerticalAlignment.Center;
            guideBody.Add(num);
            var name = Label(c.Name, GgPad + 62, y, GgChanW - 78, GgRowH, 24, rowFocus ? Text : Muted, UiFont, rowFocus ? "bold" : "medium");
            name.VerticalAlignment = VerticalAlignment.Center; name.Ellipsis = true;
            guideBody.Add(name);

            var events = rowFocus ? rowEvents : GuideEvents(c.Id);
            bool any = false;
            for (int i = 0; i < events.Count; i++)
            {
                var (cx, cw) = LauncherLogic.GuideCell(events[i].Start, events[i].End, guideWindow, GgSpan, GgTimeW);
                if (cw <= 0) continue;
                any = true;
                AddGuideCell(x0 + cx, y, cw, events[i].Title, rowFocus && i == fi, events[i].Start <= now && now < events[i].End);
            }
            if (!any) AddGuideCell(x0, y, GgTimeW, c.Radio ? L.RadioAudioOnly : L.GuideNoInfo, rowFocus && focus == null, false, true);
        }
        // Now line.
        var (nx, nw) = LauncherLogic.GuideCell(now, now + 1, guideWindow, GgSpan, GgTimeW);
        if (nw > 0) guideBody.Add(new View { Position2D = new Position2D(x0 + nx, yRows - 6), Size2D = new Size2D(2, GgRows * (GgRowH + GgGap)), BackgroundColor = T.AccentSoft });
        guideBody.Add(Label(L.GuideHint, GgPad, GgH - 44, GgW - 2 * GgPad, 28, 19, new Color(1, 1, 1, 0.55f), UiFont, "medium"));
    }

    void AddGuideCell(int x, int y, int w, string title, bool focused, bool onAir, bool empty = false)
    {
        w = Math.Max(6, w - 4);
        var cell = new View { Position2D = new Position2D(x + 2, y), Size2D = new Size2D(w, GgRowH), CornerRadius = new Vector4(12, 12, 12, 12),
            BackgroundColor = focused ? Accent : new Color(1, 1, 1, empty ? 0.04f : onAir ? 0.16f : 0.09f) };
        if (w > 70)
        {
            var l = Label(title, 14, 0, w - 24, GgRowH, 22, focused ? Text : empty ? Muted : Text, UiFont, focused ? "bold" : "medium");
            l.VerticalAlignment = VerticalAlignment.Center; l.Ellipsis = true;
            cell.Add(l);
        }
        guideBody.Add(cell);
    }
}
#endif
