using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Tizen.Applications;
using Tizen.NUI;
using Tizen.NUI.BaseComponents;
using Timer = Tizen.NUI.Timer;

// Running apps, after the Task manager of Vetro's launcher: a mark under the Home row's apps that are open, and a panel that
// lists the open apps with their memory and CPU (from Vetro, when it answers). OK goes to the app, holding OK closes it.
// While that list is on screen it is read again every few seconds, so the CPU stays current; closed, nothing is measured.
public partial class TayroSmartTV
{
    sealed class RunApp { public string Id, Label; public long Mb; public double? Cpu; public object Context; }

    HashSet<string> runningIds = new HashSet<string>();
    readonly Dictionary<string, View> rowDots = new Dictionary<string, View>();
    List<RunApp> runApps = new List<RunApp>();
    View runPop;
    int runIndex = -1;
    bool runBusy;
    string runMemory;
    Timer runTicker;
    const uint RunTickMs = 3000;

    // The user's apps that are running now (never this launcher, system services or the TV viewer), largest first.
    async Task<List<RunApp>> ReadRunningApps()
    {
        var found = await Task.Run(async () =>
        {
            var list = new List<(string id, string label, object ctx)>();
            try
            {
                foreach (var r in await ApplicationManager.GetRunningApplicationsAsync())
                {
                    string id = r.ApplicationId;
                    if (string.IsNullOrEmpty(id) || IsSelf(id) || Internal.Contains(id) || id == LauncherLogic.ViewerId || list.Any(x => x.id == id)) continue;
                    bool user = false; string label = null;
                    try { using (var info = ApplicationManager.GetInstalledApplication(id)) { user = IsConsumer(info); label = info.Label; } } catch { }
                    if (user) list.Add((id, label, r));
                }
            }
            catch (Exception ex) { Log("running-read-error", new { ex.Message }); }
            return list;
        });
        var status = await Vetro.Monitor(true);
        runMemory = VetroParse.MemoryText(status, L.IsSpanish);
        var mb = new Dictionary<string, long>();
        var cpu = new Dictionary<string, double?>();
        bool cpuRecent = status != null && LauncherLogic.CpuIsRecent(status.IntervalSeconds);
        if (status != null) foreach (var a in status.Apps) if (a.AppId != null) { mb[a.AppId] = a.RssMb; if (cpuRecent) cpu[a.AppId] = a.CpuPercent; }
        var ordered = LauncherLogic.SortRunning(found.Select(f => (f.id, LookName(f.id) ?? (knownApps.TryGetValue(f.id, out var k) && !string.IsNullOrEmpty(k.Label) ? k.Label : f.label ?? VetroParse.ShortName(f.id)))), mb);
        var apps = ordered.Select(o => new RunApp { Id = o.id, Label = o.label, Mb = o.mb, Cpu = cpu.TryGetValue(o.id, out var c) ? c : null, Context = found.First(f => f.id == o.id).ctx }).ToList();
        if (runIndex >= 0) Log("running-read", new { n = apps.Count, interval = status?.IntervalSeconds, cpu = string.Join(",", apps.Where(a => a.Cpu != null).Select(a => VetroParse.ShortName(a.Id) + ":" + Math.Round(a.Cpu.Value))) });
        return apps;
    }

    // Reads which apps are open and updates the marks under the row and the count on the tile.
    async void RefreshRunning()
    {
        if (runBusy) return;
        runBusy = true;
        try
        {
            var fresh = await ReadRunningApps();
            // Re-sorted by memory: the selection stays on the app it was on.
            if (runIndex >= 0) runIndex = LauncherLogic.KeepSelection(runApps.Select(a => a.Id).ToList(), runIndex, fresh.Select(a => a.Id).ToList());
            runApps = fresh;
            runningIds = new HashSet<string>(runApps.Select(a => a.Id));
            RefreshRunningDots();
            if (runIndex >= 0 && OnTasksCard) DrawRunning();
        }
        catch (Exception ex) { Log("running-error", new { ex.Message }); }
        finally { runBusy = false; }
    }

    // The row's tile stands for every build of the same app (YouTube has three ids): running under any of them counts.
    bool RunningInRow(string key)
    {
        if (runningIds.Contains(key)) return true;
        if (!knownApps.TryGetValue(key, out var mine)) return false;
        return runningIds.Any(id => knownApps.TryGetValue(id, out var other) && other.Label == mine.Label);
    }

    void RefreshRunningDots()
    {
        if (rows.Count == 0) return;
        int TW = AppTileW; const int TH = 110;
        foreach (var d in rowDots)
        {
            var item = rows[0].Items.FirstOrDefault(i => i.Key == d.Key);
            if (item == null || moving || !RunningInRow(d.Key)) { d.Value.Hide(); continue; }
            d.Value.Position2D = new Position2D(item.X + TW / 2 - 12, TH + (prefs.AppsBar ? 8 : 9));
            d.Value.RaiseToTop();
            d.Value.Show();
        }
        if (runTileSub != null)
        {
            runTileSub.Text = runApps.Count.ToString();
            if (runApps.Count > 0) runTileSub.Show(); else runTileSub.Hide();
        }
    }

    TextLabel runTileSub;

    // ---------- Control center: the cards chosen in Vetro (dashboard > Launcher), side by side as tabs.
    // Drawn here: Running apps ("tasks") and the cards of Vetro's plugins ("shard:<id>", rows served by Vetro). The TV's own
    // cards (audio, picture, sleep) need Vetro's root launcher and are left out.

    List<(string key, string title)> ccCards = new List<(string, string)>();
    int ccCard;                 // which card is shown
    int ccTop;                  // first row drawn of the card on screen
    VetroCard shardCard;        // the plugin card on screen (null while it loads or when Vetro does not answer)
    int shardRow;
    bool shardBusy;
    string shardNote;

    bool OnTasksCard => ccCard >= 0 && ccCard < ccCards.Count && ccCards[ccCard].key == "tasks";
    // The card on screen when Vetro serves it (a Shard's, or the TV's picture mode): its key in Vetro's list.
    string ShardId => ccCard >= 0 && ccCard < ccCards.Count && CardShown(ccCards[ccCard].key) && ccCards[ccCard].key != "tasks" ? ccCards[ccCard].key : null;
    // The cards this launcher can show: its own (apps in use, audio output) and the ones Vetro serves (a Shard's, the picture mode).
    static bool CardShown(string key) => key == "tasks" || key == "audio" || key == "sleep" || VetroParse.CardPath(key, false) != null;

    // The Audio output card, made here from the TV's own libraries (AudioOut): the same shape as a card from Vetro.
    VetroCard AudioCard()
    {
        int selection = AudioOut.Selection();
        var paired = AudioOut.Paired();
        var card = new VetroCard { Status = "ok", Choosable = true, Note = paired == null ? L.AudioNoBluetooth : "" };
        card.Rows = AudioOutLogic.Rows(paired, selection, L.AudioTvSpeakers, L.AudioConnected, L.IsSpanish);
        Log("audio-card", new { selection, paired = paired?.Count, rows = card.Rows.Count, err = AudioOut.LastError });
        return card;
    }

    // The Sleep timer card: Samsung's own timer and its five choices, through the TV's settings library (QuickSettings).
    VetroCard SleepCard()
    {
        int? index = QuickSettings.GetSleepIndex();
        bool known = index != null && index >= 0 && index < QuickSettings.SleepMinutes.Length;
        var card = new VetroCard { Status = "ok", Choosable = known, Note = known ? "" : L.CardNote("Not available") };
        for (int i = 0; i < QuickSettings.SleepMinutes.Length; i++)
            card.Rows.Add(new VetroCardRow { Id = i.ToString(), Label = i == 0 ? L.Off : QuickSettings.SleepMinutes[i] + " min", State = "", Active = known && i == index });
        return card;
    }

    VetroCard ChooseSleep(VetroCardRow row)
    {
        bool ok = int.TryParse(row.Id, out int index) && QuickSettings.SetSleepIndex(index);
        Log("sleep-choose", new { row = row.Id, ok, now = QuickSettings.GetSleepIndex() });
        var card = SleepCard();
        card.Result = ok ? "ok" : "fail";
        if (!ok) card.Note = L.CardFailed;
        return card;
    }

    // Choosing an output: the TV's speakers, an external one or a connected device switch the sound; a paired device is connected first.
    async Task<VetroCard> ChooseAudio(VetroCardRow row)
    {
        string what = AudioOutLogic.ActionFor(row, L.AudioConnected);
        bool ok = true;
        AudioOut.LastError = "";
        if (what == "tv") ok = AudioOut.Select(AudioOutLogic.Tv);
        else if (what == "bluetooth") ok = AudioOut.Select(AudioOutLogic.Bluetooth);
        else if (what == "external") ok = int.TryParse(row.Id.Substring(4), out int sel) && AudioOut.Select(sel);
        else if (what == "connect")
        {
            ok = AudioOut.Connect(row.Id.Substring(3));
            if (ok) { await Task.Delay(4500); AudioOut.Select(AudioOutLogic.Bluetooth); }      // the device needs a moment before the sound can go to it
        }
        Log("audio-choose", new { row = row.Id, what, ok, err = AudioOut.LastError });
        if (what != "none") await Task.Delay(1200);
        var card = AudioCard();
        card.Result = ok ? "ok" : "fail";
        if (!ok) card.Note = L.CardFailed;
        return card;
    }
    bool OnPictureCard => ShardId == "picture";

    void OpenRunning()
    {
        Looks();
        // Vetro's cards, in its order: the ones this launcher can show.
        ccCards = vetroSet.Cards.Where(c => CardShown(c.key))
            .Select(c => (c.key, c.key == "tasks" ? L.RunningTitle : c.key == "audio" ? L.CardAudio : c.key == "sleep" ? L.CardSleep : c.key == "picture" ? L.CardPicture : c.label ?? LauncherLogic.PrettyId(c.key.Substring(6)))).ToList();
        if (!ccCards.Any(c => c.key == "tasks")) ccCards.Insert(0, ("tasks", L.RunningTitle));      // always there: it is this tile's own job
        ccCard = 0; ccTop = 0;
        if (runPop == null)
        {
            runPop = new View { BackgroundColor = T.Panel, CornerRadius = new Vector4(26, 26, 26, 26), BorderlineWidth = 1, BorderlineColor = new Color(1, 1, 1, 0.12f) };
            Window.Default.Add(runPop);
        }
        runIndex = 0;
        DrawRunning();
        runPop.Show(); runPop.RaiseToTop();
        RefreshRunning();
        StartRunTicker();
        Log("control-open", new { cards = string.Join(",", ccCards.Select(c => c.key)) });
    }

    void CloseRunning() { runTicker?.Stop(); runPop?.Hide(); runIndex = -1; RefreshRunningDots(); }

    // Reads the open apps again every few seconds while the list of apps in use is on screen (Vetro's CPU figures cover the
    // time since its previous sample). Stops on its own once the panel is closed.
    void StartRunTicker()
    {
        if (runTicker == null)
        {
            runTicker = new Timer(RunTickMs);
            runTicker.Tick += (s, e) =>
            {
                if (runIndex < 0) return false;
                if (OnTasksCard) RefreshRunning();
                return true;
            };
        }
        runTicker.Stop();
        runTicker.Start();
    }

    void ShowCard(int index)
    {
        ccCard = index; ccTop = 0;
        if (OnTasksCard) { DrawRunning(); RefreshRunning(); return; }
        shardCard = null; shardRow = 0; shardNote = null;
        DrawRunning();
        LoadShardCard();
    }

    async void LoadShardCard()
    {
        string id = ShardId;
        if (id == null) return;
        var card = id == "audio" ? AudioCard() : id == "sleep" ? SleepCard() : await Vetro.Card(id);
        if (runIndex < 0 || ShardId != id) return;      // closed or moved on meanwhile
        shardCard = card; shardNote = card == null ? L.CardUnavailable : null;
        Log("control-card", new { id, ok = card?.Ok, rows = card?.Rows.Count, note = card?.Note, choosable = card?.Choosable });
        // Start on the mode that is on.
        if (card != null) { int on = card.Rows.FindIndex(r => r.Active); if (on >= 0) shardRow = on; }
        DrawRunning();
    }

    void DrawRunning()
    {
        const int W = 860, RowH = 72, Pad = 28;
        foreach (var v in runPop.Children.ToList()) { runPop.Remove(v); v.Dispose(); }
        bool tasks = OnTasksCard;
        int n = tasks ? runApps.Count : shardCard?.Rows.Count ?? 0;
        if (tasks) runIndex = Math.Max(0, Math.Min(runIndex, Math.Max(0, n - 1))); else shardRow = Math.Max(0, Math.Min(shardRow, Math.Max(0, n - 1)));
        int sel = tasks ? runIndex : shardRow;
        // One size for every card: four rows; a longer list scrolls with the selection.
        const int Shown = 4;
        ccTop = LauncherLogic.ScrollTop(ccTop, sel, Shown, n);
        int head = 96, h = head + Shown * (RowH + 4) + 62;
        runPop.Size2D = new Size2D(W, h);
        // Under its icon in the header, as the inputs menu under its own.
        runPop.Position2D = new Position2D(ScreenW - Left + 24 - W, 132);
        // Header: the cards as tabs when there is more than one, else the card's title.
        if (ccCards.Count > 1)
        {
            // The header's tabs, smaller: one pill holding them, the card on screen in the theme's brand colour.
            // Five or six cards (Vetro allows that many with a custom launcher) get tighter tabs so they still fit.
            int chars = ccCards.Sum(c => c.title.Length), room = W - 2 * (Pad - 8);
            bool tight = 12 + ccCards.Count * 36 + chars * 14 > room;
            int cw = tight ? 12 : 14, tp = tight ? 26 : 36, fs = tight ? 20 : 22;
            int x = 6, total = 12 + ccCards.Sum(c => tp + c.title.Length * cw);
            var strip = new View { Position2D = new Position2D(Pad - 8, 18), Size2D = new Size2D(total, 56), CornerRadius = new Vector4(28, 28, 28, 28), BackgroundColor = new Color(1, 1, 1, 0.06f) };
            for (int i = 0; i < ccCards.Count; i++)
            {
                bool on = i == ccCard;
                int w = tp + ccCards[i].title.Length * cw;
                var tab = new View { Position2D = new Position2D(x, 5), Size2D = new Size2D(w, 46), CornerRadius = new Vector4(23, 23, 23, 23), BackgroundColor = on ? Brand : new Color(0, 0, 0, 0) };
                var tl = Label(ccCards[i].title, 0, 0, w, 46, fs, on ? new Color(1, 1, 1, 1) : Muted, UiFont, on ? "semiBold" : "normal");
                tl.HorizontalAlignment = HorizontalAlignment.Center; tl.VerticalAlignment = VerticalAlignment.Center;
                tab.Add(tl);
                strip.Add(tab);
                x += w;
            }
            runPop.Add(strip);
        }
        else runPop.Add(Label(L.RunningTitle, Pad, 22, 400, 44, 32, Text, DisplayFont, "bold"));
        string right = tasks ? runMemory : L.CardNote(shardCard?.Note);
        if (!string.IsNullOrEmpty(right) && ccCards.Count <= 1)
        {
            var mem = Label(right, W - Pad - 360, 30, 360, 32, 21, Muted);
            mem.HorizontalAlignment = HorizontalAlignment.End;
            runPop.Add(mem);
        }
        if (n == 0) runPop.Add(Label(tasks ? L.RunningNone : shardNote ?? (shardCard == null ? L.CardLoading : L.CardEmpty), Pad, head, W - 2 * Pad, RowH, 26, Muted));
        if (n > Shown)
        {
            // Where the window is in the list.
            int trackH = Shown * (RowH + 4) - 12, barH = Math.Max(24, trackH * Shown / n), barY = (trackH - barH) * ccTop / (n - Shown);
            runPop.Add(new View { Position2D = new Position2D(W - 9, head + barY), Size2D = new Size2D(4, barH), CornerRadius = new Vector4(2, 2, 2, 2), BackgroundColor = new Color(1, 1, 1, 0.35f) });
        }
        for (int i = ccTop; i < Math.Min(n, ccTop + Shown); i++)
        {
            bool f = i == sel;
            string name = tasks ? runApps[i].Label : OnPictureCard ? L.PictureMode(shardCard.Rows[i].Label) : shardCard.Rows[i].Label;
            string side = tasks ? LauncherLogic.RunningSide(runApps[i].Mb, runApps[i].Cpu, L.IsSpanish) : CardStateText(shardCard.Rows[i]);
            var row = new View { Position2D = new Position2D(12, head - 4 + (i - ccTop) * (RowH + 4)), Size2D = new Size2D(W - 24, RowH), CornerRadius = new Vector4(14, 14, 14, 14), BackgroundColor = f ? Text : new Color(0, 0, 0, 0) };
            var nl = Label(name, 20, 0, W - 24 - 240, RowH, 27, f ? Bg : Text, UiFont, "medium");
            nl.VerticalAlignment = VerticalAlignment.Center; nl.Ellipsis = true;
            row.Add(nl);
            var sl = Label(side, W - 24 - 20 - 200, 0, 200, RowH, 23, f ? new Color(0, 0, 0, 0.55f) : Muted);
            sl.HorizontalAlignment = HorizontalAlignment.End; sl.VerticalAlignment = VerticalAlignment.Center;
            row.Add(sl);
            runPop.Add(row);
        }
        string foot = tasks ? (ccCards.Count > 1 ? (runMemory != null ? runMemory + "    " : "") + L.RunningHintShort : L.RunningHint)
            : shardBusy ? L.CardWorking : shardCard == null ? "" : shardCard.Result == "fail" ? L.CardNote(shardCard.Note) ?? L.CardFailed : L.CardNote(shardCard.Note) ?? "";
        if (!tasks && ccCards.Count > 1 && !shardBusy) foot = (foot.Length > 0 ? foot + "    " : "") + L.CardHint;
        runPop.Add(Label(foot, Pad, h - 46, W - 2 * Pad, 28, 19, new Color(1, 1, 1, 0.55f), UiFont, "medium"));
    }

    // What a plugin's row says on its right: on/off for a switch, else its own state word (nothing while idle).
    static string CardStateText(VetroCardRow r) => r.Active ? "●" : r.State == "idle" || string.IsNullOrEmpty(r.State) ? "" : r.State;

    void RunKey(string k)
    {
        bool tasks = OnTasksCard;
        if (k == "XF86Back" || k == "Escape") CloseRunning();
        else if ((k == "Left" || k == "Right") && ccCards.Count > 1)
        {
            int to = ccCard + (k == "Right" ? 1 : -1);
            if (to >= 0 && to < ccCards.Count) ShowCard(to);
        }
        else if (k == "Left" || k == "Right") CloseRunning();
        else if (k == "Up" || k == "Down")
        {
            int n = tasks ? runApps.Count : shardCard?.Rows.Count ?? 0, d = k == "Up" ? -1 : 1;
            if (tasks) { if (runIndex + d >= 0 && runIndex + d < n) { runIndex += d; DrawRunning(); } }
            else if (shardRow + d >= 0 && shardRow + d < n) { shardRow += d; DrawRunning(); }
        }
    }

    // OK released without holding: go to the app, or choose the plugin's row.
    void RunOpenSelected()
    {
        if (!OnTasksCard) { ChooseShardRow(); return; }
        if (runIndex < 0 || runIndex >= runApps.Count) { CloseRunning(); return; }
        string id = runApps[runIndex].Id;
        CloseRunning();
        try { Launch(id); } catch (Exception ex) { Log("open-error", new { ex.Message }); }
    }

    async void ChooseShardRow()
    {
        string id = ShardId;
        if (id == null || shardBusy || shardCard == null || !shardCard.Choosable || shardRow >= shardCard.Rows.Count) return;
        string row = shardCard.Rows[shardRow].Id;
        shardBusy = true; DrawRunning();
        var card = id == "audio" ? await ChooseAudio(shardCard.Rows[shardRow]) : id == "sleep" ? ChooseSleep(shardCard.Rows[shardRow]) : await Vetro.CardSelect(id, row);
        shardBusy = false;
        Log("control-choose", new { id, row, ok = card != null && card.Ok, result = card?.Result });
        if (runIndex < 0 || ShardId != id) return;
        if (card != null) shardCard = card; else shardNote = L.CardUnavailable;
        DrawRunning();
    }

    // Closes the selected app: the platform's own call first (we are in front, so the app is in the background), Vetro's stop
    // when that is refused.
    async void RunCloseSelected()
    {
        if (!OnTasksCard) return;
        if (runIndex < 0 || runIndex >= runApps.Count) return;
        var app = runApps[runIndex];
        string how = "platform";
        // Off the list at once; the checks below take a moment.
        runApps = runApps.Where(a => a.Id != app.Id).ToList();
        runningIds.Remove(app.Id);
        if (runIndex >= 0) DrawRunning();
        try
        {
            var term = typeof(ApplicationManager).GetMethod("TerminateBackgroundApplication", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (term == null) throw new InvalidOperationException("no terminate call");
            term.Invoke(null, new object[] { app.Context });
        }
        catch (Exception) { how = "vetro"; }
        // The platform's call only asks: an app may carry on without a word (seen 2026-12-17). Look again, and
        // have Vetro stop what is still there.
        bool gone = false;
        if (how == "platform")
        {
            await Task.Delay(1200);
            try { gone = !ApplicationManager.IsRunning(app.Id); } catch { }
            if (!gone) how = "platform+vetro";
        }
        if (!gone) gone = await Vetro.StopApp(app.Id);
        Log("running-close", new { app.Id, how, gone });
        RefreshRunning();
    }
}
