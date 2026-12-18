using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Tizen.NUI;
using Timer = Tizen.NUI.Timer;

// Home over an app without pausing it (2026-12-18). Launched by Home, we make the TV treat the press as an app switch and the app in
// front pauses (Overlay.cs). With a Vetro that hands Home over (api/home-wait, the fork's feat/custom-launcher-home-overlay), we wait
// for the press while another app is in front instead, and show the bar in a second window of notification level, the size of the
// bar, as Vetro's own launcher does. The main window stays where it is, so the TV sees no app switch: tried on the UN50U8000F, the
// YouTube video went on playing and sounding, and the remote's keys reached only the bar. Home again over the bar declines the press,
// and Vetro launches us: the full Home. A Vetro without the hand-over answers 404, and Home launches us as before.
public sealed partial class TayroSmartTV
{
    const int HomeWaitMs = 20000;
    Window floatWin;
    bool barInFloat;                // the bar is up in the floating window (not over our own main window)
    bool? vetroHandsHome;           // null: not known yet; false: this Vetro launches us on Home, as before
    int homeWaitUnsupportedAt = -1000000;       // asked again 10 min later: Vetro may have been updated meanwhile
    CancellationTokenSource homeWaitCts;      // the running wait; cancelled when we come to the front
    int fullHomeAskedAt = -100000;            // we declined a Home press for the full Home: Vetro launches us next
    VetroClient homeVetroClient;
    // The wait lasts HomeWaitMs: its own client, without the shared one's 10 s limit.
    VetroClient HomeVetro => homeVetroClient ??= new VetroClient(new HttpClient { Timeout = Timeout.InfiniteTimeSpan });

    // From OnPause: another app (or input) is in front, so the next Home may be handed to us.
    async void StartHomeWait()
    {
        if ((homeWaitCts != null && !homeWaitCts.IsCancellationRequested) || !HomeBarOn) return;
        if (vetroHandsHome == false && Environment.TickCount - homeWaitUnsupportedAt < 600000) return;
        var cts = homeWaitCts = new CancellationTokenSource();      // a wait cancelled a moment ago ends on its own
        int failures = 0;
        try
        {
            while (!cts.IsCancellationRequested)
            {
                var (result, id) = await HomeVetro.HomeWait(HomeWaitMs, cts.Token);
                if (cts.IsCancellationRequested)
                {
                    if (result == HomeWaitResult.Home) _ = HomeVetro.HomeAck(id, false);     // we are in front already: Vetro launches us
                    break;
                }
                if (result == HomeWaitResult.Unsupported)
                {
                    if (vetroHandsHome != false) Log("home-wait", new { result = "unsupported", err = HomeVetro.LastError });
                    vetroHandsHome = false; homeWaitUnsupportedAt = Environment.TickCount;
                    break;
                }
                if (result == HomeWaitResult.Failed)
                {
                    // Vetro restarting, or not installed: try again a little later, while another app is still in front.
                    if (++failures == 1 || failures % 10 == 0) Log("home-wait", new { result = "failed", failures, err = HomeVetro.LastError });
                    try { await Task.Delay(Math.Min(30000, 2000 * failures), cts.Token); } catch (TaskCanceledException) { break; }
                    continue;
                }
                failures = 0;
                if (vetroHandsHome != true) { vetroHandsHome = true; Log("home-wait", new { result = "supported" }); }
                if (result == HomeWaitResult.Home) HomeHandedOver(id);
            }
        }
        finally { if (homeWaitCts == cts) homeWaitCts = null; cts.Dispose(); }
    }

    // From OnResume: we are in front, Home is ours as usual.
    void StopHomeWait() { try { homeWaitCts?.Cancel(); } catch (ObjectDisposedException) { } homeWaitCts = null; }

    // Vetro handed us a Home press: show the bar over the app (take it), or let Vetro launch us for the full Home (decline it).
    void HomeHandedOver(string id)
    {
        bool barUp = overlayOn && barInFloat;
        string behind = barUp ? overlayApp : AppBehind();
        bool take = !barUp && uiReady && paused && HomeBarOn && RealApp(behind);
        _ = HomeVetro.HomeAck(id, take);        // at once: Vetro launches us anyway after about a second
        Log("home-handed", new { take, barUp, behind });
        if (barUp) { fullHomeAskedAt = Environment.TickCount; LeaveOverlay("home"); return; }      // Home again: Vetro launches us, the full Home
        if (take) ShowFloatBar(behind);
    }

    void CreateFloatWindow()
    {
        floatWin = new Window("tayrosmart-bar", new Rectangle(0, ScreenH - BarH, ScreenW, BarH), true);
        floatWin.SetAcceptFocus(false);
        floatWin.Type = WindowType.Notification;
        // As Vetro's launcher: without the geometry hint the compositor may ignore the size of a notification window.
        floatWin.AddAuxiliaryHint("wm.policy.win.user.geometry", "1");
        floatWin.AddAuxiliaryHint("wm.comp.win.effect.enable", "0");
        floatWin.BackgroundColor = new Color(0, 0, 0, 0);
        floatWin.KeyEvent += (s, e) =>
        {
            // Back closes on its release, as Vetro's launcher does (BackRelease.cs): the whole press stays with the bar.
            string k = e.Key.KeyPressedName;
            bool back = k == "XF86Back" || k == "Escape";
            if (e.Key.State == (back ? Key.StateType.Up : Key.StateType.Down)) OverlayKey(k);
        };
    }

    // The first bar in a new window took about 1.2 s on the TV (2026-12-18), the later ones 0.1 s. So the window and a first bar are
    // made ahead, hidden, while our own Home is in front: made over another app the window would resume us, as showing it does.
    Timer floatPrepTimer;
    void PrepareFloatBarSoon()
    {
        if (floatWin != null || floatPrepTimer != null || !HomeBarOn || vetroHandsHome == false) return;
        floatPrepTimer = Keep(new Timer(4000));
        floatPrepTimer.Tick += (o, e) =>
        {
            Drop(floatPrepTimer); floatPrepTimer = null;
            if (floatWin != null || paused || !uiReady || overlayOn || !HomeBarOn) return false;      // the next resume tries again
            var sw = Stopwatch.StartNew();
            string step = "window";
            try
            {
                CreateFloatWindow();
                floatWin.Hide();
                long windowMs = sw.ElapsedMilliseconds;
                step = "bar";
                barInFloat = true;
                BuildBar();
                overlayBar.Hide();
                Log("float-prepared", new { windowMs, ms = sw.ElapsedMilliseconds });
            }
            catch (Exception ex) { Log("overlay-float-error", new { step = "prepare-" + step, err = ex.Message }); }
            finally { barInFloat = false; }
            return false;
        };
        floatPrepTimer.Start();
    }

    void ShowFloatBar(string behind)
    {
        string step = "window";
        var sw = Stopwatch.StartNew();
        try
        {
            bool prepared = floatWin != null;
            if (floatWin == null) CreateFloatWindow();
            step = "bar";
            overlayOn = true; barInFloat = true; overlayAt = Environment.TickCount; overlayApp = behind; overlayArmed = false;
            BuildBar();
            overlayBar.Show();
            barIndex = -1;
            FocusBar(0);
            long buildMs = sw.ElapsedMilliseconds;
            step = "show";
            bool level = floatWin.SetNotificationLevel(NotificationLevel.Top);
            floatWin.SetAcceptFocus(true);
            floatWin.Show();
            floatWin.Raise();
            RestartBarTimer();
            Log("overlay-enter", new { why = "home", how = "float", app = behind, slots = barSlots.Count, level, prepared, buildMs, ms = sw.ElapsedMilliseconds });
        }
        catch (Exception ex)
        {
            overlayOn = false; barInFloat = false;
            Log("overlay-float-error", new { step, err = ex.GetType().Name + ": " + ex.Message });
        }
    }

    // The bar leaves the floating window; the app behind keeps the screen and the keys.
    void HideFloatBar()
    {
        barInFloat = false;
        try { floatWin?.SetAcceptFocus(false); floatWin?.Hide(); }
        catch (Exception ex) { Log("overlay-float-error", new { step = "hide", err = ex.Message }); }
    }
}
