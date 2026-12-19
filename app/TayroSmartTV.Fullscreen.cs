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
#if TVS_LOCAL
    // ---------- Full screen inside our own window: the video attached for the preview is resized to 1920x1080 and the
    // UI is hidden, so nothing changes hands and there is no black. CH+/CH−, Up/Down and the number keys change channel.
    bool tvFull;
    View fullBanner;
    Timer fullBannerTimer, digitTimer;
    string digits = "";

    // Temporary diagnostic (see TvsLocal.ProbeInfo): logs what the TV reports about the picture playing, once a few seconds
    // after the preview or full screen starts. Remove once the TV plan's first batch is decided.
    int probeInfoAt = -100000;

    // ----- Audio track switch (Left), after Vetro's tuner. Probed on this TV on 2026-12-17: IServiceDataAux.SizeOfAudio(serviceId,
    // out count) answers for any channel (two tracks on CARACOL TV HD and RCN HD, one elsewhere); the track is changed with
    // IAVControl.SetCurrentAudioByIndex and read back with GetCurrentAudioInfo. Reached by reflection on the TV service bridges.
    static readonly System.Reflection.BindingFlags AnyMember = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
    static object audioAux;

    // Switches the playing channel to its next audio track. Returns (index now, track count, language); count 0 when it cannot be read.
    static (int index, int count, string lang) NextAudioTrack(ulong id)
    {
        var tl = typeof(TayroPrivate.TvsLocal);
        var av = tl.GetField("liveAv", AnyMember)?.GetValue(null);
        var conn = tl.GetField("liveConn", AnyMember)?.GetValue(null);
        var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Tizen.TV.Broadcast.TVService");
        if (av == null || conn == null || asm == null) return (-1, 0, null);
        if (audioAux == null) audioAux = tl.GetMethod("CreateBridge", AnyMember).Invoke(null, new object[] { asm, conn, tl.GetField("liveConnT", AnyMember).GetValue(null), "ServiceDataAux", "com.samsung.IServiceDataAux", true });
        var sizeArgs = new object[] { id, 0u };
        audioAux.GetType().GetMethods(AnyMember).First(m => m.Name == "SizeOfAudio").Invoke(audioAux, sizeArgs);
        int count = (int)(uint)sizeArgs[1];
        var read = av.GetType().GetMethods(AnyMember).First(m => m.Name == "GetCurrentAudioInfo" && m.GetParameters().Length == 2);
        var langT = read.GetParameters()[0].ParameterType.GetElementType();
        (int, string) Current()
        {
            var a = new object[] { Activator.CreateInstance(langT), -1 };
            read.Invoke(av, a);
            return ((int)a[1], a[0]?.ToString());
        }
        var (cur, lang) = Current();
        int next = LauncherLogic.NextAudioIndex(cur, count);
        if (next < 0) return (cur, count, lang);
        av.GetType().GetMethods(AnyMember).First(m => m.Name == "SetCurrentAudioByIndex" && m.GetParameters().Length == 1).Invoke(av, new object[] { next });
        var (now, lang2) = Current();
        return (now, count, lang2);
    }

    bool audioBusy;

    void CycleAudio()
    {
        if (audioBusy || tvCurrent == 0) return;
        audioBusy = true;
        ulong id = tvCurrent;
        // The TV service bridges are used one call at a time (TvsLocal.Sync), also by a tune that may be running.
        var sync = typeof(TayroPrivate.TvsLocal).GetField("Sync", AnyMember)?.GetValue(null) ?? new object();
        var job = Task.Run(() => { lock (sync) return NextAudioTrack(id); });
        var poll = Keep(new Timer(60));
        poll.Tick += (o, e) =>
        {
            if (!job.IsCompleted) return true;
            Drop(poll); audioBusy = false;
            if (job.IsFaulted) { Log("audio-ex", new { (job.Exception?.GetBaseException()).Message }); return false; }
            var (index, count, lang) = job.Result;
            Log("audio", new { id, index, count, lang });
            if (tvFull) ShowFullBanner(LauncherLogic.AudioText(index, count, L.IsSpanish));
            return false;
        };
        poll.Start();
    }

    void ScheduleProbeInfo(string where)
    {
        if (Environment.TickCount - probeInfoAt < 8000) return;
        probeInfoAt = Environment.TickCount;
        var t = Keep(new Timer(3500));
        t.Tick += (o, e) =>
        {
            Drop(t);
            ulong id = tvCurrent;
            var job = Task.Run(() => TayroPrivate.TvsLocal.ProbeInfo());
            var poll = Keep(new Timer(200));
            poll.Tick += (o2, e2) =>
            {
                if (!job.IsCompleted) return true;
                Drop(poll);
                if (job.IsFaulted) return false;
                var ch = tvChannels.FirstOrDefault(c => c.Id == id);
                Log("probe-info", new { where, channel = ch?.Name, radio = ch?.Radio, items = string.Join(" ## ", job.Result) });
                return false;
            };
            poll.Start();
            return false;
        };
        t.Start();
    }

    void EnterFullscreen()
    {
        ScheduleProbeInfo("full");
        tvFull = true;
        UpdateNightDim();
        StopEq(tvEqAnims);      // the TV page is hidden under the video
        StopEq(radioPreviewAnims); radioPreview?.Hide();
        if (prefs.FullScreenVisits <= 3) { prefs.FullScreenVisits++; SavePrefs(); }
        FocusPreview(false);
        tuneHideTimer?.Stop();
        try { if (animHintId != 0) Window.Default.SetAuxiliaryHintValue(animHintId, $"1 0 0 {ScreenW} {ScreenH}"); } catch { }
        var r = TayroPrivate.TvsLocal.Resize(0, 0, ScreenW, ScreenH);
        Log("full-enter", new { id = tvPreviewId, r });
        // The UI still covers everything outside the old cutout while the video grows; hide it right after.
        var hide = Keep(new Timer(120));
        hide.Tick += (o, e) => { Drop(hide); if (tvFull) { stage.Opacity = 0f; UpdateRadioScreen(); ShowFullBanner(); } return false; };
        hide.Start();
    }

    void ExitFullscreen(bool showPreview = true)
    {
        if (!tvFull) return;
        tvFull = false;
        UpdateNightDim();
        fullRevealTimer?.Stop(); fullRevealTimer = null;
        fullCoverFadeAnim?.Stop(); fullCoverFadeAnim = null;
        if (fullCover != null) { fullCover.Opacity = 0f; fullCover.Hide(); }
        digits = ""; digitTimer?.Stop(); browseId = 0; stepId = 0; stepTimer?.Stop(); fullAfterLive = false;
        fullBannerTimer?.Stop();
        fullBanner?.Hide();
        fullListOpen = false; fullListTimer?.Stop(); fullList?.Hide();
        ClosePad(); CloseGuide();
        StopEq(fullEqAnims); StopEq(bannerEqAnims);
        HideRadioScreen();
        try { if (animHintId != 0) Window.Default.SetAuxiliaryHintValue(animHintId, $"1 {tvCutX} {tvCutY} {tvCutW} {tvCutH}"); } catch { }
        var r = TayroPrivate.TvsLocal.Resize(tvCutX, tvCutY, tvCutW, tvCutH);
        Log("full-exit", new { r });
        stage.Opacity = 1f; SetOpaque(true);
        if (showPreview && tvPage != null && tvPage.Visibility)
        {
            var cur = tvItems.FirstOrDefault(t => t.id == tvCurrent);
            if (cur != null && cur.LiveDot.Visibility) AnimateEq(cur.LiveDot, tvEqAnims);
            UpdateRadioPreview();
            int idx = tvItems.FindIndex(t => t.id == tvCurrent);
            if (idx >= 0) { FocusTv(idx); tvLastIndex = idx; }
            FocusPreview(true);
        }
    }

    // Keys in full screen. The channel list, when open, takes the arrows, OK and Back; otherwise Up/Down and CH+/CH− change
    // channel, Left/Right browse other channels in the banner without tuning, OK opens the list and PRE-CH goes back.
    string listLastKey; int listLastKeyAt, listRepeats;

    // ----- On-screen number pad (Right), after Vetro's tuner: a 4x3 grid 1-9, Delete, 0, Go. The arrows move (wrapping), OK presses
    // the key; the line on top shows the number and the channel it would go to. A typed number tunes after 2 s without a key
    // (Go at once); the pad closes after 20 s. Real digit keys type into it while it is open.
    readonly NumberEntry pad = new NumberEntry();
    View padCard; TextLabel padNumber, padTarget;
    readonly List<(View key, TextLabel lbl)> padKeys = new List<(View, TextLabel)>();
    bool padOpen; Timer padGoTimer, padIdleTimer;
    const int PadKeyW = 116, PadKeyH = 84, PadGap = 12, PadPad = 28, PadHead = 150;
    static int PadW => NumberEntry.Cols * PadKeyW + (NumberEntry.Cols - 1) * PadGap + 2 * PadPad;
    static int PadH => PadHead + NumberEntry.Rows * PadKeyH + (NumberEntry.Rows - 1) * PadGap + PadPad;

    void OpenPad()
    {
        if (tvChannels.Count == 0) return;
        if (padCard == null)
        {
            padCard = new View { Position2D = new Position2D(ScreenW - 64 - PadW, (ScreenH - PadH) / 2), Size2D = new Size2D(PadW, PadH), CornerRadius = new Vector4(28, 28, 28, 28), BorderlineWidth = 1, BorderlineColor = new Color(1, 1, 1, 0.14f) };
            padCard.Add(Label(L.PadTitle, PadPad, 22, PadW - 2 * PadPad, 34, 22, new Color(1, 1, 1, 0.6f), UiFont, "medium"));
            padNumber = Label("", PadPad, 54, PadW - 2 * PadPad, 56, 44, Text, DisplayFont, "bold");
            padTarget = Label("", PadPad, 108, PadW - 2 * PadPad, 30, 20, Muted, UiFont, "medium");
            padCard.Add(padNumber); padCard.Add(padTarget);
            for (int r = 0; r < NumberEntry.Rows; r++)
                for (int c = 0; c < NumberEntry.Cols; c++)
                {
                    string lbl = NumberEntry.Label(r, c);
                    string text = lbl == "Delete" ? L.PadDelete : lbl == "Go" ? L.PadGo : lbl;
                    var key = new View { Position2D = new Position2D(PadPad + c * (PadKeyW + PadGap), PadHead + r * (PadKeyH + PadGap)), Size2D = new Size2D(PadKeyW, PadKeyH), CornerRadius = new Vector4(18, 18, 18, 18) };
                    var tl = Label(text, 0, 0, PadKeyW, PadKeyH, text.Length > 1 ? 22 : 34, Text, UiFont, "bold");
                    tl.HorizontalAlignment = HorizontalAlignment.Center; tl.VerticalAlignment = VerticalAlignment.Center;
                    key.Add(tl); padCard.Add(key); padKeys.Add((key, tl));
                }
            Window.Default.Add(padCard);
        }
        padCard.BackgroundColor = new Color(T.Menu.R, T.Menu.G, T.Menu.B, 0.94f);
        if (fullListOpen) CloseFullList();
        digits = ""; digitTimer?.Stop(); browseId = 0; stepId = 0; stepTimer?.Stop();
        fullBannerTimer?.Stop(); fullBanner?.Hide();
        pad.Reset();
        padOpen = true;
        padCard.Show(); padCard.RaiseToTop();
        RefreshPad(); KeepPadOpen();
    }

    void ClosePad()
    {
        padOpen = false;
        padGoTimer?.Stop(); padIdleTimer?.Stop();
        padCard?.Hide();
    }

    TayroPrivate.TvsLocal.Channel PadChannel()
    {
        int i = LauncherLogic.ChannelForNumber(tvChannels.Select(c => ((int)c.Major, (int)c.Minor)).ToList(), pad.Text);
        return i < 0 ? null : tvChannels[i];
    }

    void RefreshPad()
    {
        for (int i = 0; i < padKeys.Count; i++)
        {
            bool f = i == pad.Row * NumberEntry.Cols + pad.Col;
            padKeys[i].key.BackgroundColor = f ? new Color(1, 1, 1, 0.94f) : new Color(1, 1, 1, 0.08f);
            padKeys[i].lbl.TextColor = f ? Bg : Text;
        }
        padNumber.Text = pad.Text.Length > 0 ? pad.Text : "–";
        var ch = PadChannel();
        padTarget.Text = pad.Text.Length == 0 ? L.PadHint : ch != null ? ch.Name : string.Format(L.ChannelNotFound, pad.Text);
    }

    void KeepPadOpen()
    {
        padIdleTimer?.Stop();
        padIdleTimer = Keep(new Timer(20000));
        padIdleTimer.Tick += (o, e) => { Drop(padIdleTimer); if (padOpen) ClosePad(); return false; };
        padIdleTimer.Start();
        // A number on screen is taken after two seconds without a key.
        padGoTimer?.Stop();
        if (pad.Text.Length == 0) return;
        padGoTimer = Keep(new Timer(2000));
        padGoTimer.Tick += (o, e) => { Drop(padGoTimer); if (padOpen) PadGo(); return false; };
        padGoTimer.Start();
    }

    void PadGo()
    {
        var ch = PadChannel();
        string typed = pad.Text;
        ClosePad();
        if (typed.Length == 0) return;
        if (ch != null) FullTune(ch.Id); else ShowFullBanner(string.Format(L.ChannelNotFound, typed));
    }

    void PadKey(string k)
    {
        var digit = DigitOf(k);
        bool ok = k == "Return" || k == "KP_Enter", back = k == "XF86Back" || k == "Escape";
        if (back) { ClosePad(); return; }
        if (digit != null) pad.TypeDigit(digit.Value - '0');
        else if (k == "Up") pad.Move(-1, 0);
        else if (k == "Down") pad.Move(1, 0);
        else if (k == "Left") pad.Move(0, -1);
        else if (k == "Right") pad.Move(0, 1);
        else if (ok)
        {
            // OK right after real digit keys means "go"; otherwise it presses the selected key.
            if (pad.Typed || pad.Press() == PadAction.Go) { PadGo(); return; }
        }
        else return;
        RefreshPad(); KeepPadOpen();
    }

    // Favourite in the list: Play/Pause or a colour key, since Left/Right now jump a page. The names are the usual Tizen ones and
    // are not confirmed on this remote: "full-list-key" in the dev log shows what really arrives.
    static bool IsFavoriteKey(string k) => k == "XF86PlayBack" || k == "XF86AudioPlay" || k == "XF86AudioPause" || k == "XF86Red" || k == "XF86Green" || k == "XF86Yellow" || k == "XF86Blue";

    void FullKey(string k)
    {
        if (padOpen) { PadKey(k); return; }
        if (guideOpen) { GuideKey(k); return; }
        string d = k.StartsWith("KP_") ? k.Substring(3) : k;
        if (d.Length == 1 && char.IsDigit(d[0])) { FullDigit(d[0]); return; }
        bool ok = k == "Return" || k == "KP_Enter", back = k == "XF86Back" || k == "Escape";
        if (fullListOpen)
        {
            KeepFullListOpen();
            if (filterFocus)
            {
                // The filter tabs at the top: Left/Right pick a filter (applied at once), Down goes back to the rows.
                if (k == "Left" || k == "Right") { SetChannelFilter(Math.Clamp(FilterIndex() + (k == "Right" ? 1 : -1), 0, ChannelFilters.Length - 1)); }
                else if ((k == "Down" || ok) && fullListItems.Count > 0) { filterFocus = false; FocusFullList(0); }
                else if (k == "Up" && fullListItems.Count > 0) { filterFocus = false; FocusFullList(fullListItems.Count - 1); }      // wraps to the last row
                else if (back) CloseFullList();
                return;
            }
            // Up/Down move one row and wrap; presses that come close together (a held key) speed up to 3, then 8 rows and stop at
            // the ends. Up on the first row still reaches the filter tabs. Left/Right jump a page.
            bool vertical = k == "Up" || k == "Down";
            int now = Environment.TickCount;
            listRepeats = vertical && k == listLastKey && now - listLastKeyAt < 260 ? listRepeats + 1 : 0;
            listLastKey = k; listLastKeyAt = now;
            int step = LauncherLogic.HoldStep(listRepeats);
            if (k == "Up" && step == 1 && (fullListIdx == 0 || fullListItems.Count == 0)) { filterFocus = true; FocusFullList(-1); }
            else if (vertical) FocusFullList(LauncherLogic.ListMove(fullListIdx, fullListItems.Count, k == "Down" ? step : -step));
            else if ((k == "Left" || k == "Right") && fullListItems.Count > 0) FocusFullList(LauncherLogic.ListMove(fullListIdx, fullListItems.Count, k == "Right" ? FlRows : -FlRows));
            else if (ok && fullListItems.Count > 0)
            {
                // OK tunes and keeps the list for trying channels; OK on the one already playing closes it.
                var id = flChannels[fullListIdx].Id;
                if (id == tvCurrent && videoRouted) CloseFullList(); else { FullTune(id); RefreshFullList(); }
            }
            else if (IsFavoriteKey(k) && fullListItems.Count > 0) ToggleFavorite(flChannels[fullListIdx].Id);
            else if (back) CloseFullList();
            else Log("full-list-key", new { k });      // which other keys reach the list (to learn the remote's key names)
            return;
        }
        // Back first clears whatever is on screen (banner, browsing, typed digits); with nothing shown it leaves full screen.
        if (back)
        {
            if (digits.Length > 0 || browseId != 0 || FullBannerShown()) { digits = ""; digitTimer?.Stop(); browseId = 0; stepId = 0; stepTimer?.Stop(); HideFullBanner(); }
            else ExitFullscreen();
            return;
        }
        if (k == "XF86RaiseChannel" || k == "ChannelUp") { FullStep(1); return; }
        if (k == "XF86LowerChannel" || k == "ChannelDown") { FullStep(-1); return; }
        // As in Vetro's tuner the arrows do not change channel (CH+/CH- do). Up shows the banner and, with it showing, the guide;
        // Right opens the number pad, Left moves to the next audio track.
        if (k == "Up") { if (FullBannerShown() && digits.Length == 0) OpenGuide(); else ShowFullBanner(); return; }
        if (k == "XF86ChannelGuide" || k == "Guide") { OpenGuide(); return; }
        if (k == "Down") { if (FullBannerShown()) HideFullBanner(); return; }
        if (k == "Right") { OpenPad(); return; }
        if (k == "Left") { CycleAudio(); return; }
        if (k == "XF86PreviousChannel" || k == "PreviousChannel" || k == "XF86PreCh") { if (prevChannelId != 0) FullTune(prevChannelId); return; }
        if (ok)
        {
            if (digits.Length > 0) FullCommitDigits();
            else if (browseId != 0) { var id = browseId; browseId = 0; FullTune(id); }
            else OpenFullList();      // OK goes straight to the list, as in Vetro's tuner; the banner comes with a channel change or Info
            return;
        }
        if (k == "XF86Info" || k == "Info") { if (FullBannerShown()) HideFullBanner(); else ShowFullBanner(); return; }
        Log("full-key", new { k });      // which other keys reach us in full screen (e.g. the PRE-CH key name)
    }

    static char? DigitOf(string k)
    {
        string d = k.StartsWith("KP_") ? k.Substring(3) : k;
        return d.Length == 1 && char.IsDigit(d[0]) ? d[0] : (char?)null;
    }

    static bool IsChannelKey(string k) => k == "XF86RaiseChannel" || k == "ChannelUp" || k == "XF86LowerChannel" || k == "ChannelDown" || DigitOf(k) != null;

    // Opens the TV page on a channel and goes full screen as soon as its picture is up.
    bool fullAfterLive;

    List<TayroPrivate.TvsLocal.Channel> KnownChannels() => tvChannels.Count > 0 ? tvChannels : tvPrefetch ?? new List<TayroPrivate.TvsLocal.Channel>();

    void HomeChannelKey(string k)
    {
        var list = KnownChannels();
        if (list.Count == 0) return;
        var digit = DigitOf(k);
        if (digit != null)
        {
            if (digits.Length >= 4) digits = "";
            digits += digit.Value;
            ShowFullBanner();
            digitTimer?.Stop();
            digitTimer = Keep(new Timer(1500));
            digitTimer.Tick += (o, e) =>
            {
                Drop(digitTimer);
                string typed = digits; digits = "";
                var ch = int.TryParse(typed, out int n) ? list.FirstOrDefault(c => c.Major == n) ?? list.FirstOrDefault(c => c.Major * 10 + c.Minor == n) : null;
                if (ch != null) OpenTvChannel(ch.Id); else ShowFullBanner(string.Format(L.ChannelNotFound, typed));
                return false;
            };
            digitTimer.Start();
            return;
        }
        var steps = StepChannels(list);
        ulong from = lastTunedId != 0 ? lastTunedId : tvPrefetchCurrent;
        int i = steps.FindIndex(c => c.Id == from);
        bool up = k == "XF86RaiseChannel" || k == "ChannelUp";
        OpenTvChannel(steps[((i < 0 ? 0 : i + (up ? 1 : -1)) % steps.Count + steps.Count) % steps.Count].Id);
    }

    void OpenTvChannel(ulong id)
    {
        digits = ""; digitTimer?.Stop();
        fullBannerTimer?.Stop(); fullBanner?.Hide();
        if (headerIndex >= 0) FocusHeader(-1);
        if (gridIndex >= 0) FocusGrid(-1);
        if (focused != null) UnfocusCard();
        lastTunedId = id; lastTunedAt = Environment.TickCount;
        fullAfterLive = true;
        ShowTvPage(true);
    }

    // Number keys in the TV page list jump to that channel (focus only; OK previews it, as with the arrows).
    void ListDigit(char d)
    {
        if (digits.Length >= 4) digits = "";
        digits += d;
        if (tvCounter != null) tvCounter.Text = digits + " _";
        digitTimer?.Stop();
        digitTimer = Keep(new Timer(1200));
        digitTimer.Tick += (o, e) =>
        {
            Drop(digitTimer);
            string typed = digits; digits = "";
            int idx = int.TryParse(typed, out int n) ? tvChannels.FindIndex(c => c.Major == n) : -1;
            if (idx >= 0 && tvIndex >= 0) FocusTv(idx);
            else if (tvCounter != null && tvIndex >= 0) tvCounter.Text = (tvIndex + 1) + " / " + tvItems.Count;
            return false;
        };
        digitTimer.Start();
    }

    // ----- Favorites: listed first, with a star; marked from the full-screen list (→) or by holding OK in the TV page list.
    bool IsFavorite(ulong id) => prefs.FavChannels.Contains(id.ToString());

    void ToggleFavorite(ulong id)
    {
        if (!prefs.FavChannels.Remove(id.ToString())) prefs.FavChannels.Add(id.ToString());
        SavePrefs();
        var sorted = SortForDisplay(tvChannels);
        tvChannels.Clear(); tvChannels.AddRange(sorted); RefreshSchedule();
        // The TV page list follows the new order, keeping focus on the same channel.
        if (tvPage != null && tvClip != null && tvSub != null)
        {
            bool listFocus = tvIndex >= 0;
            tvPage.Remove(tvClip); tvClip.Dispose(); tvClip = null;
            tvItems.Clear(); tvIndex = -1;
            bool keepFocusList = tvFocusList; tvFocusList = listFocus;
            int keepHeader = headerIndex;
            BuildTvList(tvChannels, tvSub, id);
            tvFocusList = keepFocusList;
            if (!listFocus) { FocusTv(-1); if (keepHeader >= 0) FocusHeader(keepHeader); }
        }
        if (fullListOpen) { int at = fullListIdx; RefreshFullList(); int ni = flChannels.FindIndex(c => c.Id == id); FocusFullList(ni >= 0 ? ni : Math.Min(at, flChannels.Count - 1)); }
        else ShowFullBanner();
    }

    // CH+/CH− and Up/Down go through every channel by number; favorites only change where channels are listed.
    List<TayroPrivate.TvsLocal.Channel> StepChannels(List<TayroPrivate.TvsLocal.Channel> all = null) => (all ?? tvChannels).OrderBy(c => c.Major).ThenBy(c => c.Minor).ToList();

    // Lists are always in channel-number order; favorites are a filter (★) in the full-screen list, not a reordering.
    List<TayroPrivate.TvsLocal.Channel> SortForDisplay(List<TayroPrivate.TvsLocal.Channel> list) =>
        list.OrderBy(c => c.Major).ThenBy(c => c.Minor).ToList();

    void FullStep(int dir)
    {
        var list = StepChannels();
        if (list.Count == 0) return;
        browseId = 0;
        ulong from = stepId != 0 ? stepId : tvCurrent;
        int i = list.FindIndex(c => c.Id == from);
        if (i < 0)
        {
            // Not on a favorite: go to the nearest one in the requested direction.
            int all = tvChannels.FindIndex(c => c.Id == from);
            var next = dir > 0 ? list.FirstOrDefault(c => tvChannels.IndexOf(c) > all) ?? list[0] : list.LastOrDefault(c => tvChannels.IndexOf(c) < all) ?? list[list.Count - 1];
            stepId = next.Id;
        }
        else stepId = list[((i + dir) % list.Count + list.Count) % list.Count].Id;
        // A single press tunes at once; presses that follow quickly only move the banner and the channel is tuned once they stop.
        int sinceStep = Environment.TickCount - lastStepAt;
        lastStepAt = Environment.TickCount;
        chPressAt = Environment.TickCount; chKind = "full";
        ShowFullBanner();
        stepTimer?.Stop();
        stepTimer = Keep(new Timer(LauncherLogic.StepSettleMs(sinceStep)));
        stepTimer.Tick += (o, e) => { Drop(stepTimer); var id = stepId; stepId = 0; if (tvFull && id != 0) FullTune(id); return false; };
        stepTimer.Start();
    }

    ulong stepId;
    Timer stepTimer;
    int lastStepAt = -100000;

    ulong browseId, prevChannelId;

    void FullBrowse(int dir)
    {
        if (tvChannels.Count == 0) return;
        int i = tvChannels.FindIndex(c => c.Id == (browseId != 0 ? browseId : tvCurrent));
        browseId = tvChannels[((i + dir) % tvChannels.Count + tvChannels.Count) % tvChannels.Count].Id;
        if (browseId == tvCurrent) browseId = 0;
        ShowFullBanner();
    }

    void FullTune(ulong id)
    {
        browseId = 0; stepId = 0; stepTimer?.Stop();
        if (id == tvCurrent && videoRouted) { ShowFullBanner(); return; }
        if (chKind != "full" || Environment.TickCount - chPressAt > 5000) { chPressAt = Environment.TickCount; chKind = "full"; }
        if (tvCurrent != 0) prevChannelId = tvCurrent;
        tvCurrent = id; lastTunedId = id; lastTunedAt = Environment.TickCount;
        UpdateTvLiveDots();
        UpdateRadioScreen();
        ShowFullBanner();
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
        StartLiveVideo(id);
    }

    void FullDigit(char c)
    {
        if (fullListOpen) CloseFullList();
        if (digits.Length >= 4) digits = "";
        digits += c;
        ShowFullBanner();
        digitTimer?.Stop();
        digitTimer = Keep(new Timer(1500));
        digitTimer.Tick += (o, e) => { Drop(digitTimer); FullCommitDigits(); return false; };
        digitTimer.Start();
    }

    void FullCommitDigits()
    {
        digitTimer?.Stop();
        string typed = digits; digits = "";
        if (!int.TryParse(typed, out int n)) { ShowFullBanner(); return; }
        var ch = tvChannels.FirstOrDefault(c => c.Major == n) ?? tvChannels.FirstOrDefault(c => c.Major * 10 + c.Minor == n);
        if (ch != null) FullTune(ch.Id);
        else ShowFullBanner(string.Format(L.ChannelNotFound, typed));
    }

    // Same number as the list and the TV page; the minor part is a placeholder (65534) on these services.
    static string ChannelNumber(TayroPrivate.TvsLocal.Channel c) => c == null ? "" : c.Major.ToString();

    // The guide only gives the program on air now; once it ends, read the channels again in the background.
    int guideReadAt = -100000;

    void RefreshGuideIfStale()
    {
        RefreshSchedule();
        var ch = tvChannels.FirstOrDefault(c => c.Id == tvCurrent);
        if (ch?.End == null || EpgToday(ch.Start.Value, ch.End.Value).end > DateTime.Now || Environment.TickCount - guideReadAt < 60000) return;
        guideReadAt = Environment.TickCount;
        Task.Run(ReadChannels).ContinueWith(t =>
        {
            var (fresh, _, err) = t.Result;
            if (err != null || fresh.Count == 0) return;
            foreach (var f in fresh) { var c = tvChannels.FirstOrDefault(x => x.Id == f.Id); if (c != null && f.Program != null) { c.Program = f.Program; c.Start = f.Start; c.End = f.End; } }
            ApplySchedule();
        });
    }

    // ----- Banner: styled like the TV page's channel card (number badge, name, program, times and progress), on the
    // theme's menu colour so it reads over any picture. Rebuilt on each show; it only has a handful of views.
    bool FullBannerShown() => fullBanner != null && fullBanner.Visibility && fullBanner.Opacity > 0.05f;

    void HideFullBanner()
    {
        fullBannerTimer?.Stop();
        StopEq(bannerEqAnims);
        FadeRadioText(true);
        if (!FullBannerShown()) return;
        var an = new Animation(200); an.AnimateTo(fullBanner, "Opacity", 0f); an.Play();
    }

    void ShowFullBanner(string note = null)
    {
        if (fullListOpen) return;      // the list already shows the channels; the banner would sit under it
        const int W = ScreenW - 2 * 64, H = 262;
        if (fullBanner == null)
        {
            fullBanner = new View { Position2D = new Position2D(64, ScreenH - 48 - H), Size2D = new Size2D(W, H), CornerRadius = new Vector4(28, 28, 28, 28), BorderlineWidth = 1, BorderlineColor = new Color(1, 1, 1, 0.14f) };
            Window.Default.Add(fullBanner);      // outside the stage, which is hidden in full screen
        }
        foreach (var v in fullBanner.Children.ToList()) { fullBanner.Remove(v); v.Dispose(); }
        RefreshGuideIfStale();
        bool browsing = browseId != 0;
        var c = tvChannels.FirstOrDefault(x => x.Id == (browsing ? browseId : stepId != 0 ? stepId : tvCurrent));
        fullBanner.BackgroundColor = new Color(T.Menu.R, T.Menu.G, T.Menu.B, 0.94f);

        var badge = new View { Position2D = new Position2D(32, 26), Size2D = new Size2D(96, 58), CornerRadius = new Vector4(14, 14, 14, 14), BackgroundColor = Brand };
        var num = Label(digits.Length > 0 ? digits : ChannelNumber(c), 0, 0, 96, 58, 30, Text, DisplayFont, "bold");
        num.HorizontalAlignment = HorizontalAlignment.Center;
        badge.Add(num);
        fullBanner.Add(badge);
        string bannerLogo = digits.Length > 0 ? null : ChannelLogo(c?.Name);
        FillChannelBadge(badge, num, bannerLogo, 96, 58);
        var name = Label(digits.Length > 0 ? "" : bannerLogo != null ? ChannelNumber(c) + "   " + c.Name : c?.Name ?? "", 148, 26, 900, 58, 38, Text, DisplayFont, "bold");
        fullBanner.Add(name);
        int x = 148 + (int)Math.Min(name.NaturalSize.Width, 900) + 16;
        if (c != null && digits.Length == 0 && IsFavorite(c.Id))
        {
            // Star just before the name, as in the lists.
            fullBanner.Add(Label("★", 148, 26, 40, 58, 32, Hex("#FFD60A"), UiFont, "bold"));
            name.PositionX = 190; x += 42;
        }
        if (c != null && digits.Length == 0 && !browsing && stepId == 0)
        {
            // Same moving bars as the lists: this is what is playing.
            var eq = MakeEq();
            eq.Position2D = new Position2D(x + 6, 26 + (58 - EqH) / 2);
            fullBanner.Add(eq);
            AnimateEq(eq, bannerEqAnims);
        }
        var clock = Label(ClockText(), W - 32 - 200, 30, 200, 50, 32, Muted, DisplayFont, "semiBold");
        clock.HorizontalAlignment = HorizontalAlignment.End;
        fullBanner.Add(clock);
        fullBanner.Add(new View { Position2D = new Position2D(32, 104), Size2D = new Size2D(W - 64, 1), BackgroundColor = new Color(1, 1, 1, 0.10f) });

        string prog = note ?? (digits.Length > 0 ? "" : c?.Program);
        fullBanner.Add(Label(string.IsNullOrWhiteSpace(prog) ? (c != null && digits.Length == 0 ? L.DigitalBroadcastHint(c.Radio) : "") : prog, 32, 120, W - 64, 42, 28, Text, UiFont, "semiBold"));
        if (note == null && digits.Length == 0 && c?.Start != null && c.End != null && c.End > c.Start)
        {
            string hm(DateTime d) => prefs.Clock12 ? d.ToString("h:mm tt", L.Culture) : d.ToString("HH:mm");
            var (start, end) = EpgToday(c.Start.Value, c.End.Value);
            var after = NextProgramme(c.Id);
            string then = after == null ? "" : "      " + L.NextUp(hm(DateTimeOffset.FromUnixTimeSeconds(after.Start).LocalDateTime), after.Title);
            fullBanner.Add(Label(hm(start) + " – " + hm(end) + then, 32, 170, W - 64 - 340, 30, 22, Muted, UiFont, "medium"));
            var rem = Label(L.RemainingMinutes(Math.Max(1, (int)Math.Ceiling((end - DateTime.Now).TotalMinutes))), W - 32 - 320, 170, 320, 30, 22, T.AccentSoft, UiFont, "semiBold");
            rem.HorizontalAlignment = HorizontalAlignment.End;
            fullBanner.Add(rem);
            double f = Math.Clamp((DateTime.Now - start).TotalSeconds / (end - start).TotalSeconds, 0, 1);
            fullBanner.Add(new View { Position2D = new Position2D(32, 212), Size2D = new Size2D(W - 64, 10), CornerRadius = new Vector4(5, 5, 5, 5), BackgroundColor = new Color(1, 1, 1, 0.14f) });
            fullBanner.Add(new View { Position2D = new Position2D(32, 212), Size2D = new Size2D(Math.Max(10, (int)((W - 64) * f)), 10), CornerRadius = new Vector4(5, 5, 5, 5), BackgroundColor = Accent });
        }
        // Key hints: while browsing (OK watches that channel), and otherwise only the first few times in full screen.
        if (note == null && digits.Length == 0)
            fullBanner.Add(Label(browsing ? L.FullBrowseHint : L.FullHint, 32, H - 36, W - 64, 26, 18, new Color(1, 1, 1, 0.5f), UiFont, "medium"));

        fullBanner.Show(); fullBanner.Opacity = 1f; fullBanner.RaiseToTop();
        FadeRadioText(false);
        fullBannerTimer?.Stop();
        fullBannerTimer = Keep(new Timer(browsing ? 6000u : 4500u));
        fullBannerTimer.Tick += (o, e) =>
        {
            Drop(fullBannerTimer);
            if (digits.Length > 0 || fullListOpen || stepId != 0) return false;
            browseId = 0;
            StopEq(bannerEqAnims);
            var an = new Animation(300); an.AnimateTo(fullBanner, "Opacity", 0f); an.Play();
            FadeRadioText(true);
            return false;
        };
        fullBannerTimer.Start();
    }

    // ----- Channel list over the video, built like the TV page's list: Up/Down move, OK tunes, Right marks a favorite.
    View fullList, fullListRows;
    readonly List<(View row, View badge, TextLabel num, TextLabel name, TextLabel sub, View live, TextLabel star)> fullListItems = new List<(View, View, TextLabel, TextLabel, TextLabel, View, TextLabel)>();
    bool fullListOpen;
    int fullListIdx;
    // A floating card on the left, sized to its rows (not a full-height side panel).
    const int FlPad = 28, FlHead = 92, FlRows = 8;
    static int FlW => TvListW + 2 * FlPad;
    static int FlH => FlHead + FlRows * TvRowH + (FlRows - 1) * TvGap + 64;

    void OpenFullList()
    {
        if (tvChannels.Count == 0) return;
        flChannels = FilterChannels(tvChannels);
        if (fullList == null)
        {
            fullList = new View { Position2D = new Position2D(ScreenW - 64 - FlW, (ScreenH - FlH) / 2), Size2D = new Size2D(FlW, FlH), CornerRadius = new Vector4(28, 28, 28, 28), BorderlineWidth = 1, BorderlineColor = new Color(1, 1, 1, 0.14f) };
            fullList.Add(Label(L.ChannelsTitle, FlPad + 6, 24, 260, 50, 34, Text, DisplayFont, "bold"));
            BuildFilterChips();
            var clip = new View { Position2D = new Position2D(0, FlHead), Size2D = new Size2D(FlW, FlRows * TvRowH + (FlRows - 1) * TvGap), ClippingMode = ClippingModeType.ClipChildren };
            fullListRows = new View { Size2D = new Size2D(FlW, 4000) };
            clip.Add(fullListRows);
            fullList.Add(clip);
            fullList.Add(Label(L.FullListHint, FlPad + 6, FlH - 50, TvListW, 30, 19, new Color(1, 1, 1, 0.55f), UiFont, "medium"));
            Window.Default.Add(fullList);
        }
        fullList.BackgroundColor = new Color(T.Menu.R, T.Menu.G, T.Menu.B, 0.94f);
        RefreshFullList();
        fullListOpen = true; filterFocus = false;
        fullList.Show(); fullList.RaiseToTop();
        fullBannerTimer?.Stop(); fullBanner?.Hide();
        KeepFullListOpen();
        FocusFullList(Math.Max(0, flChannels.FindIndex(c => c.Id == tvCurrent)));
    }

    readonly List<(View pill, TextLabel lbl)> fullListPills = new List<(View, TextLabel)>();
    readonly List<View> fullListHeads = new List<View>();
    List<ulong> fullListIds = new List<ulong>();
    const int FlHeadH = 44;

    int FullRowY(int i) => i * (TvRowH + TvGap);

    void RefreshFullList()
    {
        if (fullListRows == null) return;
        foreach (var h in fullListHeads) { fullListRows.Remove(h); h.Dispose(); }
        fullListHeads.Clear();
        // Rebuilt when the channels or their order change (favorites move rows), so each row's logo matches its channel.
        flChannels = FilterChannels(tvChannels);
        var ids = flChannels.Select(c => c.Id).ToList();
        if (!ids.SequenceEqual(fullListIds))
        {
            fullListIds = ids;
            foreach (var v in fullListRows.Children.ToList()) { fullListRows.Remove(v); v.Dispose(); }
            fullListItems.Clear();
            fullListPills.Clear();
            for (int i = 0; i < flChannels.Count; i++)
            {
                var row = new View { Position2D = new Position2D(FlPad, i * (TvRowH + TvGap)), Size2D = new Size2D(TvListW, TvRowH), CornerRadius = new Vector4(18, 18, 18, 18) };
                var badge = new View { Position2D = new Position2D(14, 14), Size2D = new Size2D(76, 56), CornerRadius = new Vector4(12, 12, 12, 12) };
                var num = Label("", 0, 0, 76, 56, 26, Text, DisplayFont, "bold");
                num.HorizontalAlignment = HorizontalAlignment.Center;
                badge.Add(num); row.Add(badge);
                var name = Label("", 106, 12, TvListW - 106 - 176, 32, 24, Text, UiFont, "semiBold");
                var sub = Label("", 106, 46, TvListW - 106 - 176, 26, 19, Muted, UiFont, "medium");
                var star = Label("★", 106, 12, 28, 32, 22, Hex("#FFD60A"), UiFont, "bold");
                var live = MakeEq();
                live.Position2D = new Position2D(TvListW - 20 - EqW, (TvRowH - EqH) / 2);
                row.Add(name); row.Add(sub); row.Add(star); row.Add(live);
                // On the focused row: what → does, in place of the live tag.
                var pill = new View { Size2D = new Size2D(10, 34), CornerRadius = new Vector4(17, 17, 17, 17), BackgroundColor = new Color(Brand.R, Brand.G, Brand.B, 0.16f) };
                var pl = Label("", 0, 0, 10, 34, 17, Brand, UiFont, "bold");
                pl.HorizontalAlignment = HorizontalAlignment.Center;
                pill.Add(pl); pill.Hide(); row.Add(pill);
                fullListRows.Add(row);
                fullListItems.Add((row, badge, num, name, sub, live, star));
                fullListPills.Add((pill, pl));
            }
        }
        for (int i = 0; i < flChannels.Count; i++)
        {
            var c = flChannels[i]; var it = fullListItems[i];
            it.num.Text = c.Major.ToString();
            string logo = ChannelLogo(c.Name);
            if (logo != null && it.badge.ChildCount == 1) FillChannelBadge(it.badge, it.num, logo, 76, 56);
            it.name.Text = logo != null ? c.Major + "   " + c.Name : c.Name;
            it.sub.Text = TvSubText(c);
            if (IsFavorite(c.Id)) it.star.Show(); else it.star.Hide();
            if (c.Id == tvCurrent) { it.live.Show(); AnimateEq(it.live, fullEqAnims); } else it.live.Hide();
            // The star sits just before the name, like in the TV page list.
            bool fav = IsFavorite(c.Id);
            it.name.PositionX = fav ? 136 : 106;
            it.row.PositionY = FullRowY(i);
        }
        if (flChannels.Count == 0)
        {
            var empty = Label(L.NoChannelsInFilter, FlPad + 6, 20, TvListW, 40, 22, Muted, UiFont, "medium");
            fullListRows.Add(empty); fullListHeads.Add(empty);
        }
        if (fullListOpen) FocusFullList(fullListIdx);
    }

    void FocusFullList(int idx)
    {
        RefreshFilterChips();
        if (fullListItems.Count == 0) { fullListIdx = 0; return; }
        bool none = idx < 0 || filterFocus;
        idx = Math.Clamp(idx, 0, fullListItems.Count - 1);
        for (int i = 0; i < fullListItems.Count; i++)
        {
            var it = fullListItems[i]; bool f = i == idx && !none;
            it.row.BackgroundColor = f ? new Color(1, 1, 1, 0.94f) : new Color(1, 1, 1, 0.06f);
            it.badge.BackgroundColor = it.badge.ChildCount > 1 ? (f ? LogoTile : NoTile) : f ? new Color(Brand.R, Brand.G, Brand.B, 0.16f) : new Color(1, 1, 1, 0.08f);
            it.num.TextColor = f ? Brand : Text;
            it.name.TextColor = f ? Bg : Text;
            it.sub.TextColor = f ? new Color(0.24f, 0.18f, 0.38f, 0.88f) : Muted;
            SetEqColor(it.live, f ? LiveRedDark : LiveRed);
            var (pill, pl) = fullListPills[i];
            if (f)
            {
                pl.Text = IsFavorite(flChannels[i].Id) ? L.RightUnfavorite : L.RightFavorite;
                int pw = (int)pl.NaturalSize.Width + 32;
                pl.Size2D = new Size2D(pw, 34);
                pill.Size2D = new Size2D(pw, 34);
                pill.Position2D = new Position2D(TvListW - 16 - pw, (TvRowH - 34) / 2);
                pill.Show(); it.live.Hide();
            }
            else { pill.Hide(); if (flChannels[i].Id == tvCurrent) it.live.Show(); }
        }
        fullListIdx = idx;
        // Scroll so the focused row stays in the middle part of the card.
        int viewH = FlRows * TvRowH + (FlRows - 1) * TvGap;
        int targetY = FullRowY(idx) - viewH / 2 + TvRowH / 2;
        int maxY = Math.Max(0, FullRowY(fullListItems.Count - 1) + TvRowH - viewH);
        fullListRows.PositionY = -Math.Clamp(targetY, 0, maxY);
    }

    void CloseFullList()
    {
        fullListOpen = false;
        fullListTimer?.Stop();
        StopEq(fullEqAnims);
        fullList?.Hide();
    }

#endif

    // ----- Ambient screen ("K"): the wallpaper drifting slowly, a large clock at the bottom left with the date and
    // weather. Used in full screen on a radio station (with the station on one line under it) and as the Home screen
    // saver (without it). Banner and list still open on top of the radio one.
    View radioView, radioText;
    TextLabel radioClock, radioDate;
    bool saverOn;
    readonly List<Animation> radioBars = new List<Animation>();

#if TVS_LOCAL
    bool RadioScreenShown() => radioView != null && radioView.Visibility && !saverOn;

    // While the banner is up it covers the bottom of the screen, so the radio's clock and station line step aside.
    void FadeRadioText(bool show)
    {
        if (radioText == null || !RadioScreenShown()) return;
        var a = new Animation(200); a.AnimateTo(radioText, "Opacity", show ? 1f : 0f); a.Play();
    }

    void UpdateRadioScreen()
    {
        var ch = tvChannels.FirstOrDefault(c => c.Id == tvCurrent);
        if (!tvFull || ch == null || !ch.Radio) { HideRadioScreen(); return; }
        BuildAmbient(ch);
        StartRadioSleep();
    }
#endif

    void BuildAmbient(TayroPrivate.TvsLocal.Channel ch)
    {
        if (radioView == null)
        {
            radioView = new View { Size2D = new Size2D(ScreenW, ScreenH), ClippingMode = ClippingModeType.ClipChildren };
            Window.Default.Add(radioView);
        }
        StopEq(radioBars);
        foreach (var v in radioView.Children.ToList()) { radioView.Remove(v); v.Dispose(); }
        radioView.BackgroundColor = Bg;
        string w = prefs.Wallpaper ?? "off";
        saverWall = null;
        if (w != "off")
        {
            var walls = Wallpapers;
            var key = w == "rotate" ? walls[wallIndex % walls.Length].key : w;
            var img = new ImageView { ResourceUrl = root + "wallpapers/" + key + ".jpg", Size2D = new Size2D(ScreenW, ScreenH), PivotPoint = new Position(0.5f, 0.5f, 0.5f), PositionUsesPivotPoint = true, Position = new Position(ScreenW / 2, ScreenH / 2, 0) };
            radioView.Add(img);
            saverWall = img;
            // Slow drift (scale and a small pan), back and forth; one animation for the whole screen.
            var drift = new Animation(24000) { Looping = true, LoopingMode = Animation.LoopingModes.AutoReverse, DefaultAlphaFunction = new AlphaFunction(AlphaFunction.BuiltinFunctions.EaseInOutSine) };
            drift.AnimateTo(img, "Scale", new Vector3(1.1f, 1.1f, 1));
            drift.AnimateTo(img, "PositionX", ScreenW / 2 - 60f);
            drift.Play();
            radioBars.Add(drift);
        }
        // One light veil so the white text reads on any photo, without a box behind it.
        radioView.Add(new View { Size2D = new Size2D(ScreenW, ScreenH), BackgroundColor = new Color(T.Bg.R, T.Bg.G, T.Bg.B, 0.38f) });

        const int X = 112;
        radioText = new View { Size2D = new Size2D(ScreenW, ScreenH), Opacity = ch != null && FullBannerShown() ? 0f : 1f };
        radioView.Add(radioText);
        radioClock = Label(ClockText(), X, ScreenH - (ch != null ? 470 : 330), 1000, 190, 168, Text, DisplayFont, "semiBold");
        radioText.Add(radioClock);
        radioDate = Label(RadioDateText(), X + 6, ScreenH - (ch != null ? 274 : 134), 1400, 44, 32, new Color(1, 1, 1, 0.8f), UiFont, "medium");
        radioText.Add(radioDate);
        if (ch != null)
        {
            int rowY = ScreenH - 196;
            int x = X + 6;
            string logo = ChannelLogo(ch.Name);
            if (logo != null) { radioText.Add(new ImageView { ResourceUrl = logo, Position2D = new Position2D(x, rowY), Size2D = new Size2D(88, 64), FittingMode = FittingModeType.ShrinkToFit }); x += 104; }
            var st = Label(ch.Name, x, rowY, 700, 64, 34, Text, UiFont, "semiBold");
            radioText.Add(st);
            x += (int)Math.Min(st.NaturalSize.Width, 700) + 16;
            if (!string.IsNullOrWhiteSpace(ch.Program))
            {
                var pr = Label("·  " + ch.Program, x, rowY, 700, 64, 30, new Color(1, 1, 1, 0.75f), UiFont, "medium");
                radioText.Add(pr);
                x += (int)Math.Min(pr.NaturalSize.Width, 700) + 20;
            }
            var eq = MakeEq();
            SetEqColor(eq, new Color(1, 1, 1, 0.9f));
            eq.Position2D = new Position2D(x, rowY + (64 - EqH) / 2);
            radioText.Add(eq);
            var bars = new List<Animation>();
            AnimateEq(eq, bars);
            radioBars.AddRange(bars);
        }
        radioView.Show();
        if (ch != null) radioView.LowerToBottom();      // under the banner and the list
        else radioView.RaiseToTop();
    }

    // ----- Home screen saver: after a few idle minutes on Home, the ambient screen without a station. Any key closes it
    // (and is not passed on).
    int lastInputAt = Environment.TickCount;

    void StartSaverWatch()
    {
        var t = Keep(new Timer(5000));
        t.Tick += (o, e) =>
        {
            int delay = SaverDelay();
            if (saverOn || delay <= 0 || paused || splash != null || tvFull || heroVideo || moving || weatherOpen) return true;
            if (setIndex >= 0 || inputIndex >= 0 || sideIndex >= 0 || kbIndex >= 0 || (settingsPage != null && settingsPage.Visibility) || (tvPage != null && tvPage.Visibility)) return true;
            if (Environment.TickCount - lastInputAt >= delay * 1000) ShowSaver();
            return true;
        };
        t.Start();
    }

    int SaverDelay() => SaverLogic.DelaySec(prefs.SaverSec, prefs.SaverMin);
    string SaverShowMode() => SaverLogic.Show(prefs.SaverShow, prefs.SaverVideo);

    void ShowSaver()
    {
        saverOn = true;
        UpdateNightDim();
        BuildAmbient(null);
        string show = SaverShowMode();
        Log("saver-on", new { sec = SaverDelay(), show });
        if (show == "aerials") StartSaverVideo();
        else if (show == "art") StartSaverArt();
    }

    void HideSaver()
    {
        if (!saverOn) return;
        saverOn = false;
        UpdateNightDim();
        lastInputAt = Environment.TickCount;
        StopSaverVideo();
        StopSaverArt();
        StopEq(radioBars);
        radioView?.Hide();
    }

    // ----- Aerial videos behind the saver. An underlay VideoView plays Apple's
    // aerial clips in a hardware plane under the transparent window, so (like the live preview) the stage must be hidden
    // and radioView transparent. The drifting wallpaper is the cover: it stays opaque until the clip is playing, fades
    // out to reveal it, and fades back in between clips so a cut never shows black. Any failure keeps the wallpaper.
    VideoView saverVideo;
    Timer saverVideoTimer;
    View saverWall;
    List<string[]> aerials;
    int saverClipFails;
    Random aerialRng = new Random();

    List<string[]> LoadAerials()
    {
        if (aerials != null) return aerials;
        aerials = new List<string[]>();
        try { aerials = SaverLogic.ParseAerials(File.ReadAllLines(root + "aerials.tsv")); }
        catch (Exception ex) { Log("aerials-error", new { ex.Message }); }
        return aerials;
    }

    // Apple's newer clips (sylvan.apple.com) moved to HTTPS under Apple's own certificate authority, which this TV does
    // not trust (2026-12-18): the player showed nothing and the saver went black once the wallpaper faded out. The list
    // now holds Apple's first set, still served over HTTP (tools/make-aerials-list.py). The first byte of one clip is
    // still asked for first, and the video starts only if that works; otherwise the wallpaper stays.
    async void StartSaverVideo()
    {
        if (LoadAerials().Count == 0 || radioView == null || saverWall == null) return;
        try
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, aerials[aerialRng.Next(aerials.Count)][3]))
            {
                req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
                using (var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
                    if (!res.IsSuccessStatusCode) throw new HttpRequestException("HTTP " + (int)res.StatusCode);
            }
        }
        catch (Exception ex) { Log("saver-video-unreachable", new { ex.Message, inner = ex.InnerException?.Message }); return; }
        if (!saverOn || saverVideo != null || radioView == null || saverWall == null) return;
        try
        {
            saverClipFails = 0;
            saverVideo = new VideoView { Size2D = new Size2D(ScreenW, ScreenH), Underlay = true, Looping = false, Muted = true };
            saverVideo.BackgroundColor = new Color(0, 0, 0, 0);
            radioView.Add(saverVideo);
            saverVideo.LowerToBottom();
            saverVideo.Finished += (o, e) => { if (saverOn) PlayNextAerial(); };
            radioView.BackgroundColor = new Color(0, 0, 0, 0);
            stage.Opacity = 0f;
            PlayNextAerial();
        }
        catch (Exception ex) { Log("saver-video-error", new { ex.Message }); StopSaverVideo(); }
    }

    // Fade the wallpaper cover in, switch clip, and reveal the video once it has had time to start; a clip that
    // does not start (three in a row) ends the video and leaves the wallpaper on.
    void PlayNextAerial()
    {
        if (saverVideo == null || !saverOn) return;
        var list = aerials;
        var clip = list[aerialRng.Next(list.Count)];
        var cover = new Animation(500); cover.AnimateTo(saverWall, "Opacity", 1f); cover.Play();
        saverVideoTimer?.Stop(); saverVideoTimer = null;
        var t = Keep(new Timer(550));
        saverVideoTimer = t;
        t.Tick += (o, e) =>
        {
            Drop(t); if (saverVideoTimer == t) saverVideoTimer = null;
            if (saverVideo == null || !saverOn) return false;
            try
            {
                saverVideo.Stop();
                saverVideo.ResourceUrl = clip[3];
                saverVideo.Play();
                Log("saver-clip", new { place = clip[0], time = clip[2] });
            }
            catch (Exception ex) { Log("saver-clip-error", new { ex.Message }); if (++saverClipFails >= 3) { StopSaverVideo(); return false; } PlayNextAerial(); return false; }
            var reveal = Keep(new Timer(2500));
            saverVideoTimer = reveal;
            reveal.Tick += (o2, e2) =>
            {
                Drop(reveal); if (saverVideoTimer == reveal) saverVideoTimer = null;
                if (saverVideo == null || !saverOn) return false;
                var a = new Animation(900); a.AnimateTo(saverWall, "Opacity", 0f); a.Play();
                return false;
            };
            reveal.Start();
            return false;
        };
        t.Start();
    }

    void StopSaverVideo()
    {
        if (saverVideoTimer != null) { Drop(saverVideoTimer); saverVideoTimer = null; }
        if (saverVideo == null) return;
        try { saverVideo.Stop(); radioView?.Remove(saverVideo); saverVideo.Dispose(); } catch { }
        saverVideo = null;
        if (saverWall != null) saverWall.Opacity = 1f;
        if (radioView != null) radioView.BackgroundColor = Bg;
        stage.Opacity = 1f; SetOpaque(true);
    }

    // ----- Art gallery: the TV as a framed picture. Public-domain paintings listed in res/art.tsv (the Cleveland Museum of Art,
    // tools/make-art-list.py) and res/art-famous.tsv (well-known works from The Met and the Art Institute of Chicago, picked by
    // hand), plus upright ones in res/art-portrait.tsv (Cleveland again), with nothing over them: no clock, no date. On the wall a
    // small museum label hangs under the frame (title, artist and date, museum; Settings > Screen saver > Museum label). Each hangs in a slim wooden
    // frame on a lit gallery wall, or sits in a light or dark mat, or fills the screen (Settings > Screen saver > Frame;
    // SaverLogic.ArtPlace; an upright work is left out when it would fill the screen). One every five minutes (Settings > Screen saver >
    // Change every), in a shuffled order, with a slow cross-fade; the wall stays. Each picture (a few MB) is fetched once into the image
    // cache, the next one while the current one shows, and only the newest ArtKeep stay. Until the first picture is
    // ready the wallpaper shows; if none can be fetched, the usual clock screen comes back.
    const int ArtKeep = 20;
    List<ArtWork> artWorks, artShown;       // every work listed; the ones this frame style shows
    readonly List<int> artDeck = new List<int>();
    int artPos;
    View artLayer, artFrame, artPrev;
    string artStyle;
    Timer artTimer;
    Animation artFade;

    List<ArtWork> LoadArt()
    {
        if (artWorks != null) return artWorks;
        try
        {
            var lines = File.ReadAllLines(root + "art.tsv").AsEnumerable();
            foreach (var more in new[] { "art-famous.tsv", "art-portrait.tsv" })
                if (File.Exists(root + more)) lines = lines.Concat(File.ReadAllLines(root + more));
            artWorks = SaverLogic.ParseArt(lines);
        }
        catch (Exception ex) { artWorks = new List<ArtWork>(); Log("art-list-error", new { ex.Message }); }
        return artWorks;
    }

    ArtWork ArtAt(int pos)
    {
        while (artDeck.Count <= pos) SaverLogic.ExtendDeck(artDeck, artShown.Count, aerialRng);
        return artShown[artDeck[pos]];
    }

    static string ArtName(ArtWork a) => "art-" + LauncherLogic.Hash(a.Image) + ".jpg";

    async Task<string> ArtFile(ArtWork a)
    {
        string path = Path.Combine(cacheDir, ArtName(a));
        if (File.Exists(path)) return path;
        try
        {
            byte[] bytes;
            using (var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, a.Image))
            {
                var header = SaverLogic.ArtHeader(a.Image);
                if (header != null) req.Headers.TryAddWithoutValidation(header.Value.name, header.Value.value);
                using (var resp = await http.SendAsync(req))
                {
                    resp.EnsureSuccessStatusCode();
                    bytes = await resp.Content.ReadAsByteArrayAsync();
                }
            }
            var keep = new HashSet<string> { ArtName(a) };
            if (artPos > 0) keep.Add(ArtName(ArtAt(artPos - 1)));
            var dir = cacheDir;
            await Task.Run(() =>
            {
                LauncherLogic.WriteBytesAtomic(path, bytes);
                var files = new System.IO.DirectoryInfo(dir).GetFiles("art-*").Select(f => (f.Name, f.LastWriteTimeUtc));
                foreach (var name in SaverLogic.ArtToDrop(files, ArtKeep, keep)) try { File.Delete(Path.Combine(dir, name)); } catch { }
            });
            return path;
        }
        catch (Exception ex) { Log("art-download-error", new { a.Title, ex.Message }); return null; }
    }

    void StartSaverArt()
    {
        if (LoadArt().Count == 0 || radioView == null || artLayer != null) return;
        var style = SaverLogic.Frame(prefs.SaverFrame);
        var shown = SaverLogic.ArtFor(style, LoadArt());
        if (shown.Count == 0) return;
        // The deck holds places in the shown list: a style that shows other works starts a new round.
        if (artShown == null || artShown.Count != shown.Count) { artDeck.Clear(); artPos = 0; }
        artShown = shown;
        if (radioText != null) radioText.Opacity = 0f;
        artStyle = style;
        artLayer = new View { Size2D = new Size2D(ScreenW, ScreenH), Opacity = 0f };
        if (artStyle == "wall")
        {
            // Lit from above: a warm grey wall, brighter at the top centre and darker toward the floor and the sides.
            var g = new GradientVisual { Center = new Vector2(0f, -0.6f), Radius = 0.95f,
                StopOffset = new PropertyArray().Add(new PropertyValue(0f)).Add(new PropertyValue(0.55f)).Add(new PropertyValue(1f)),
                StopColor = new PropertyArray().Add(new PropertyValue(Hex("#4a443d"))).Add(new PropertyValue(Hex("#25221f"))).Add(new PropertyValue(Hex("#161412"))) };
            artLayer.Background = g.OutputVisualMap;
        }
        else artLayer.BackgroundColor = artStyle == "mat" ? Hex("#ebe6dc") : artStyle == "darkmat" ? Hex("#24211e") : new Color(0, 0, 0, 1);
        radioView.Add(artLayer);
        ShowNextArt();
    }

    async void ShowNextArt()
    {
        var layer = artLayer;
        if (layer == null || !saverOn) return;
        ArtWork a = null;
        string path = null;
        for (int tries = 0; path == null && tries < 3; tries++)
        {
            a = ArtAt(artPos++);
            path = await ArtFile(a);
            if (artLayer != layer || !saverOn) return;
        }
        if (path != null)
        {
            if (artPrev != null) { layer.Remove(artPrev); artPrev.Dispose(); }
            artPrev = artFrame;
            artFrame = ArtPiece(a, path);
            layer.Add(artFrame);
            artFade?.Stop();
            artFade = new Animation(2500) { DefaultAlphaFunction = new AlphaFunction(AlphaFunction.BuiltinFunctions.EaseInOutSine) };
            if (layer.Opacity < 1f) artFade.AnimateTo(layer, "Opacity", 1f);
            artFade.AnimateTo(artFrame, "Opacity", 1f);
            if (artPrev != null) artFade.AnimateTo(artPrev, "Opacity", 0f);
            artFade.Play();
            Log("saver-art", new { a.Title, a.Artist, frame = artStyle });
            _ = ArtFile(ArtAt(artPos));     // the next one, ready for its turn
        }
        else if (artFrame == null && radioText != null) radioText.Opacity = 1f;
        var t = Keep(new Timer((uint)(SaverLogic.ArtMinutes(prefs.SaverArtMin) * 60000)));
        if (artTimer != null) Drop(artTimer);
        artTimer = t;
        t.Tick += (o, e) => { Drop(t); if (artTimer == t) artTimer = null; ShowNextArt(); return false; };
        t.Start();
    }

    // One work as it hangs: the frame or the mat's bevel, the picture, and for a mat the shade its edge casts on the picture.
    View ArtPiece(ArtWork a, string path)
    {
        var (x, y, w, h, edge) = SaverLogic.ArtPlace(artStyle, a.Width, a.Height, ScreenW, ScreenH);
        var piece = new View { Size2D = new Size2D(ScreenW, ScreenH), Opacity = 0f };
        if (artStyle == "wall")
            piece.Add(new View { Position2D = new Position2D(x - edge, y - edge), Size2D = new Size2D(w + 2 * edge, h + 2 * edge), BackgroundColor = Hex("#2b1d12"),
                BorderlineWidth = 2, BorderlineColor = Hex("#5a4230"), BoxShadow = new Shadow(56, new Color(0, 0, 0, 0.65f), new Vector2(0, 28)) });
        else if (edge > 0)
            piece.Add(new View { Position2D = new Position2D(x - edge, y - edge), Size2D = new Size2D(w + 2 * edge, h + 2 * edge), BackgroundColor = artStyle == "mat" ? Hex("#faf8f3") : Hex("#3a3631") });
        if (artStyle == "wall" && prefs.SaverPlaque)
        {
            var place = SaverLogic.PlaquePlace(y + h + edge, ScreenW, ScreenH);
            var (title, byline, museum) = SaverLogic.Plaque(a);
            if (place != null && title.Length > 0)
            {
                var (px, py, pw, ph) = place.Value;
                // An off-white card, as beside a work in a museum; it fades in and out with its work.
                var card = new View { Position2D = new Position2D(px, py), Size2D = new Size2D(pw, ph), BackgroundColor = Hex("#e6dfd0"), CornerRadius = 3f,
                    BoxShadow = new Shadow(14, new Color(0, 0, 0, 0.5f), new Vector2(0, 6)) };
                void Line(string text, int ly, int lh, float size, string color, string weight)
                {
                    if (text.Length == 0) return;
                    var l = Label(text, 14, ly, pw - 28, lh, size, Hex(color), UiFont, weight);
                    l.HorizontalAlignment = HorizontalAlignment.Center; l.Ellipsis = true;
                    card.Add(l);
                }
                Line(title, 8, 24, 17, "#26221e", "semiBold");
                Line(byline, 33, 20, 14.5f, "#4a443d", "normal");
                Line(museum, 55, 16, 11.5f, "#7d7468", "normal");
                piece.Add(card);
            }
        }
        // Decoded at the size it is shown, not the file's few thousand pixels.
        piece.Add(new ImageView { ResourceUrl = path, Position2D = new Position2D(x, y), Size2D = new Size2D(w, h), DesiredWidth = w, DesiredHeight = h });
        if (artStyle == "mat" || artStyle == "darkmat")
        {
            var shade = new GradientVisual { StartPosition = new Vector2(0f, -0.5f), EndPosition = new Vector2(0f, 0.5f),
                StopOffset = new PropertyArray().Add(new PropertyValue(0f)).Add(new PropertyValue(1f)),
                StopColor = new PropertyArray().Add(new PropertyValue(new Color(0, 0, 0, artStyle == "mat" ? 0.35f : 0.55f))).Add(new PropertyValue(new Color(0, 0, 0, 0))) };
            piece.Add(new View { Position2D = new Position2D(x, y), Size2D = new Size2D(w, 8), Background = shade.OutputVisualMap });
        }
        return piece;
    }

    void StopSaverArt()
    {
        if (artTimer != null) { Drop(artTimer); artTimer = null; }
        artFade?.Stop();
        artFade = null;
        if (artLayer != null)
        {
            try
            {
                foreach (var v in artLayer.Children.ToList()) { artLayer.Remove(v); v.Dispose(); }
                radioView?.Remove(artLayer);
                artLayer.Dispose();
            }
            catch { }
        }
        artLayer = artFrame = artPrev = null;
    }

#if TVS_LOCAL
    // ----- Radio sleep timer (Settings > TV): on a radio station in full screen, after N minutes the sound stops and the
    // app returns to Home. Counts from when the radio screen opens; leaving the radio resets it.
    Timer radioSleepTimer;
    int radioSleepEndsAt;

    void StartRadioSleep()
    {
        if (prefs.RadioSleepMin <= 0 || radioSleepTimer != null) return;
        radioSleepEndsAt = Environment.TickCount + prefs.RadioSleepMin * 60000;
        radioSleepTimer = Keep(new Timer(15000));
        radioSleepTimer.Tick += (o, e) =>
        {
            if (Environment.TickCount < radioSleepEndsAt) return true;
            CancelRadioSleep();
            Log("radio-sleep");
            if (tvFull) { ExitFullscreen(false); }
            ShowHome(); FocusHeader(-1); rowIndex = 0; FocusShelf(true);      // Home parks the video, muted
            return false;
        };
        radioSleepTimer.Start();
    }

    void CancelRadioSleep()
    {
        if (radioSleepTimer == null) return;
        Drop(radioSleepTimer); radioSleepTimer = null;
    }

    int SleepMinutesLeft() => radioSleepTimer == null ? 0 : Math.Max(1, (int)Math.Ceiling((radioSleepEndsAt - Environment.TickCount) / 60000.0));

#endif

    string RadioDateText()
    {
        string d = Cap(DateTime.Now.ToString(L.IsSpanish ? "dddd d 'de' MMMM" : "dddd, MMMM d", L.Culture));
        string wx = weatherLabel?.Text;
        string text = string.IsNullOrWhiteSpace(wx) ? d : d + "   ·   " + wx;
#if TVS_LOCAL
        if (radioSleepTimer != null && !saverOn) text += "   ·   " + string.Format(L.SleepIn, SleepMinutesLeft());
#endif
        return text;
    }

#if TVS_LOCAL

    void HideRadioScreen()
    {
        CancelRadioSleep();
        if (saverOn) return;      // the saver uses the same view
        StopEq(radioBars);
        radioView?.Hide();
    }

    // ----- Filters over the channel list: Todos / ★ favorites / TV / Radio / HD (HD read from the channel name). Remembered.
    static readonly string[] ChannelFilters = { "all", "fav", "tv", "radio", "hd" };
    static string FilterName(string f) => f == "fav" ? "★" : f == "tv" ? L.FilterTv : f == "radio" ? L.FilterRadio : f == "hd" ? "HD" : L.FilterAll;
    static readonly System.Text.RegularExpressions.Regex HdName = new System.Text.RegularExpressions.Regex(@"\bHD\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    List<TayroPrivate.TvsLocal.Channel> flChannels = new List<TayroPrivate.TvsLocal.Channel>();
    readonly List<(View chip, TextLabel lbl)> filterChips = new List<(View, TextLabel)>();
    bool filterFocus;

    int FilterIndex() => Math.Max(0, Array.IndexOf(ChannelFilters, prefs.ChannelFilter ?? "all"));

    List<TayroPrivate.TvsLocal.Channel> FilterChannels(List<TayroPrivate.TvsLocal.Channel> all)
    {
        switch (prefs.ChannelFilter)
        {
            case "fav": return all.Where(c => IsFavorite(c.Id)).ToList();
            case "tv": return all.Where(c => !c.Radio).ToList();
            case "radio": return all.Where(c => c.Radio).ToList();
            case "hd": return all.Where(c => HdName.IsMatch(c.Name ?? "")).ToList();
            default: return all.ToList();
        }
    }

    void BuildFilterChips()
    {
        int x = FlW - FlPad;
        for (int i = ChannelFilters.Length - 1; i >= 0; i--)
        {
            var lbl = Label(FilterName(ChannelFilters[i]), 0, 0, 10, 40, 19, Text, UiFont, "semiBold");
            lbl.HorizontalAlignment = HorizontalAlignment.Center;
            int w = (int)lbl.NaturalSize.Width + 32;
            lbl.Size2D = new Size2D(w, 40);
            x -= w;
            var chip = new View { Position2D = new Position2D(x, 30), Size2D = new Size2D(w, 40), CornerRadius = new Vector4(20, 20, 20, 20) };
            chip.Add(lbl);
            fullList.Add(chip);
            filterChips.Insert(0, (chip, lbl));
            x -= 8;
        }
    }

    // Selected filter: filled; with focus on the tabs, the selected one is white like a focused row.
    void RefreshFilterChips()
    {
        int sel = FilterIndex();
        for (int i = 0; i < filterChips.Count; i++)
        {
            var (chip, lbl) = filterChips[i];
            bool on = i == sel;
            chip.BackgroundColor = on && filterFocus ? new Color(1, 1, 1, 0.94f) : on ? new Color(1, 1, 1, 0.18f) : new Color(1, 1, 1, 0.05f);
            lbl.TextColor = on && filterFocus ? Bg : on ? Text : Muted;
        }
    }

    void SetChannelFilter(int i)
    {
        prefs.ChannelFilter = ChannelFilters[i];
        SavePrefs();
        RefreshFullList();
        FocusFullList(-1);
    }

    // The list hides itself after 8 s without a key, like the banner.
    Timer fullListTimer;

    void KeepFullListOpen()
    {
        fullListTimer?.Stop();
        fullListTimer = Keep(new Timer(8000));
        fullListTimer.Tick += (o, e) => { Drop(fullListTimer); if (fullListOpen) CloseFullList(); return false; };
        fullListTimer.Start();
    }
#endif

    void FocusGrid(int index)
    {
        if (gridIndex >= 0 && gridIndex < gridItems.Count) { var o = gridItems[gridIndex].tile; o.BorderlineWidth = 0; o.Scale = new Vector3(1, 1, 1); }
        gridIndex = index;
        if (index < 0 || index >= gridItems.Count) return;
        var t = gridItems[index].tile;
        t.BorderlineWidth = RingW; t.BorderlineColor = FocusRing; t.BorderlineOffset = 2; t.RaiseToTop();
        var a = new Motion(220) { DefaultAlphaFunction = EaseOut() };
        float gs = 1.1f;
        a.AnimateTo(t, "Scale", new Vector3(gs, gs, 1));
        // Keep the focused row inside the viewport.
        int rowN = index / GridCols;
        a.AnimateTo(gridLayer, "PositionY", 20f - Math.Max(0, rowN - 2) * GridStepY);
        a.Play();
    }

}
