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
    // ---------- Settings side panel: slides over the right side of the Home stage

    sealed class SetRow { public string Label, Glyph, Hint; public Func<string> Value; public Func<bool> Check; public bool Chevron, Sub, External, Async; public string Section; public Action Run, OnFocus; public Action<int> Adjust; public string Thumb; }
    View settingsPage, setList;
    TextLabel setTitle, setCrumb, setHint;
    readonly Stack<(string title, Func<List<SetRow>> build, int index)> setStack = new Stack<(string, Func<List<SetRow>>, int)>();
    List<SetRow> setRows = new List<SetRow>();
    readonly List<(View row, TextLabel label, TextLabel value, TextLabel chev)> setViews = new List<(View, TextLabel, TextLabel, TextLabel)>();
    int setIndex = -1;
    string setPageTitle;
    Func<List<SetRow>> setPageBuild;

    const int PanelW = 680;
    View setPort;
    View setDim;

    // Side drawer over Home so toggling or reordering rows updates visibly in real time behind the panel.
    void OpenSettings()
    {
        panelFromWeather = false;
        if (settingsPage == null)
        {
            setDim = new View { Size2D = new Size2D(ScreenW, ScreenH), BackgroundColor = new Color(0, 0, 0, 0.35f) };
            stage.Add(setDim);
            settingsPage = new View { Position2D = new Position2D(ScreenW, 0), Size2D = new Size2D(PanelW, ScreenH), BackgroundColor = T.Panel };
            setCrumb = Label("", 56, 56, PanelW - 112, 30, 22, Muted);
            setTitle = Label("", 56, 86, PanelW - 112, 60, 44, Text, DisplayFont, "bold");
            setHint = Label("", 56, ScreenH - 170, PanelW - 112, 120, 24, Muted); setHint.MultiLine = true; setHint.VerticalAlignment = VerticalAlignment.Bottom;
            setPort = new View { Position2D = new Position2D(24, 180), Size2D = new Size2D(PanelW - 48, ScreenH - 180 - 190), ClippingMode = ClippingModeType.ClipChildren };
            setList = new View { Position2D = new Position2D(8, 8), Size2D = new Size2D(PanelW - 64, 3000) };
            setPort.Add(setList);
            foreach (var v in new View[] { setCrumb, setTitle, setHint, setPort }) settingsPage.Add(v);
            stage.Add(settingsPage);
        }
        setStack.Clear();
        bool apple = true;
        // A floating card under the left icon (same place as the menu); purple: right side panel.
        int ph = apple ? ScreenH - 132 - 48 : ScreenH;
        settingsPage.Size2D = new Size2D(PanelW, ph);
        settingsPage.CornerRadius = apple ? new Vector4(32, 32, 32, 32) : new Vector4(0, 0, 0, 0);
        settingsPage.BackgroundColor = apple ? MenuFill : T.Panel;
        setHint.PositionY = ph - 170;
        setPort.Size2D = new Size2D(PanelW - 48, ph - 180 - 190);
        if (apple) setDim.Hide(); else { setDim.Show(); setDim.RaiseToTop(); }
        settingsPage.Show(); settingsPage.RaiseToTop();
        if (apple)
        {
            settingsPage.Position2D = new Position2D(ScreenW - Left + 24 - PanelW, 132);
            settingsPage.Opacity = 0;
            var fa = new Motion(160) { DefaultAlphaFunction = EaseOut() };
            fa.AnimateTo(settingsPage, "Opacity", 1f);
            fa.Play();
        }
        else
        {
            settingsPage.Opacity = 1;
            var a = new Motion(220) { DefaultAlphaFunction = EaseOut() };
            a.AnimateTo(settingsPage, "PositionX", (float)(ScreenW - PanelW));
            a.Play();
        }
        FocusHeader(-1);
        ShowSetPage(L.RailSettings, MainSettings, 0);
    }

    // One setting lives in one place only. Rows marked External open Samsung's menu on that section (LaunchMenu) and
    // show an arrow instead of the chevron.
    static string Unavailable => "—";

    // Five groups, each one thing: what Home shows, how it looks, live TV, apps, and the system (the TV's own picture,
    // sound and connections, Vetro, Samsung's menu, about). The everyday controls that used to sit on top (volume,
    // brightness, sleep timer) are gone from here: the remote has keys for the first, and the control center has cards for
    // the picture mode, the audio output and the sleep timer.
    List<SetRow> MainSettings() => new List<SetRow>
    {
        new SetRow { Label = L.TabHome, Glyph = "home", Chevron = true, Value = () => Simple ? L.LayoutSimple : L.LayoutBillboard, Hint = L.HomeGroupHint, Run = () => PushSet(L.TabHome, HomeSettings) },
        new SetRow { Label = L.AppearanceTitle, Glyph = "home", Chevron = true, Value = () => T == Graphite ? L.ThemeGraphite : L.ThemePurple, Hint = L.AppearanceHint, Run = () => PushSet(L.AppearanceTitle, AppearanceSettings) },
        new SetRow { Label = L.AppsGroup, Glyph = "apps", Chevron = true, Hint = L.AppsGroupHint, Run = () => PushSet(L.AppsGroup, AppsSettings) },
        new SetRow { Label = L.SectionSystem, Glyph = "info", Chevron = true, Async = true, Value = VetroSummary, Hint = L.SystemGroupHint, Run = () => PushSet(L.SectionSystem, SystemSettings) }
    };

    List<SetRow> SystemSettings() => new List<SetRow>
    {
        new SetRow { Label = L.PictureTitle, Chevron = true, Hint = L.PictureHint, Run = () => PushSet(L.PictureTitle, PictureSettings) },
        new SetRow { Label = L.SoundTitle, Chevron = true, Hint = L.SoundHint, Run = () => PushSet(L.SoundTitle, SoundSettings) },
        new SetRow { Label = L.ConnectionsTitle, Chevron = true, Async = true, Value = () => QuickSettings.NetworkSummary(), Hint = L.ConnectivityHint, Run = () => PushSet(L.ConnectionsTitle, ConnectivitySettings) },
        new SetRow { Label = "Vetro", Glyph = "info", Chevron = true, Async = true, Value = VetroSummary, Hint = L.VetroHint, Run = () => PushSet("Vetro", VetroSettings) },
        new SetRow { Label = L.SystemSettingsTitle, External = true, Hint = L.SystemSettingsHint, Run = () => Launch(MenuApp) },
        new SetRow { Label = L.SamsungHomeTitle, Glyph = "home", External = true, Hint = L.SamsungHomeHint, Run = () => Launch(SamsungHomeApp) },
        new SetRow { Label = L.About, Glyph = "info", Chevron = true, Value = () => L.VersionPrefix + AppVersion(), Hint = L.AboutHint, Run = () => PushSet(L.About, AboutSettings) }
    };

    // TV values come from the TV's native libraries (QuickSettings.cs). Left/Right adjust a value; OK toggles or cycles it.
    List<SetRow> PictureSettings() => new List<SetRow>
    {
        new SetRow { Label = L.GameModeTitle, Async = true, Value = () => QuickSettings.GetItem(QuickSettings.GameMode) == null ? Unavailable : (QuickSettings.GetGameMode() ? L.On : L.Off), Hint = L.GameModeHint,
            Run = () => { if (QuickSettings.GetItem(QuickSettings.GameMode) != null) QuickSettings.ToggleGameMode(); } },
        new SetRow { Label = L.PictureMoreTitle, External = true, Hint = L.PictureMoreHint, Run = () => LaunchMenu("picture") }
    };

    List<SetRow> SoundSettings() => new List<SetRow>
    {
        new SetRow { Label = L.BluetoothAudioTitle, External = true, Hint = L.BluetoothAudioHint, Run = () => LaunchMenu("soundoutput") },
        new SetRow { Label = L.SoundMoreTitle, External = true, Hint = L.SoundMoreHint, Run = () => LaunchMenu("sound") }
    };

    List<SetRow> ConnectivitySettings() => new List<SetRow>
    {
        new SetRow { Label = L.NetworkTitle, External = true, Async = true, Value = () => QuickSettings.NetworkSummary(), Hint = L.NetworkHint, Run = () => LaunchMenu("network") },
        new SetRow { Label = L.BluetoothDevicesTitle, External = true, Hint = L.BluetoothDevicesHint, Run = () => LaunchMenu("add-bluetooth-keyboard") },
        new SetRow { Label = L.ConnectionsMoreTitle, External = true, Hint = L.ConnectionsMoreHint, Run = () => LaunchMenu("connection") }
    };

    // How things look: theme, wallpaper, clock, screen saver and the weather options.
    List<SetRow> AppearanceSettings() => new List<SetRow>
    {
        new SetRow { Label = L.ThemeTitle, Chevron = true, Value = () => T == Graphite ? L.ThemeGraphite : L.ThemePurple, Hint = L.ThemeHint, Run = () => PushSet(L.ThemeTitle, ThemeSettings) },
        new SetRow { Label = L.Wallpaper, Chevron = true, Value = WallpaperName, Hint = L.WallpaperSettingHint, Run = () => PushSet(L.Wallpaper, WallpaperSettings) },
        new SetRow { Label = L.Clock, Glyph = "clock", Value = () => prefs.Clock12 ? L.Clock12h : L.Clock24h, Hint = L.ClockHint, Run = () => { prefs.Clock12 = !prefs.Clock12; SavePrefs(); clockLabel.Text = ClockText(); } },
        new SetRow { Label = L.SaverTitle, Glyph = "clock", Chevron = true, Value = SaverSummary, Hint = L.SaverHint, Run = () => PushSet(L.SaverTitle, SaverSettings) },
        new SetRow { Label = L.NightDimTitle, Glyph = "clock", Value = () => L.NightDimSchedule(NightDim.Schedule(prefs.NightDim)), Hint = L.NightDimHint, Run = () => { prefs.NightDim = NightDim.NextSchedule(prefs.NightDim); SavePrefs(); UpdateNightDim(); RefreshSet(); } },
        new SetRow { Label = L.NightDimLevelTitle, Glyph = "clock", Value = () => L.NightDimLevel(NightDim.Level(prefs.NightDimLevel)), Hint = L.NightDimLevelHint, Run = () => { prefs.NightDimLevel = NightDim.NextLevel(prefs.NightDimLevel); SavePrefs(); UpdateNightDim(); RefreshSet(); } },
        new SetRow { Label = L.WeatherTitle, Chevron = true, Value = () => prefs.AutoCity ? L.ApproxByIp : prefs.City, Hint = L.WeatherSettingsHint, Run = () => PushSet(L.WeatherTitle, WeatherOptions) }
    };

    string SaverSummary()
    {
        int sec = SaverDelay();
        if (sec <= 0) return L.Off;
        string show = SaverShowMode();
        return SaverLogic.DelayText(sec) + " · " + (show == "art" ? L.SaverArtShort : show == "aerials" ? L.SaverAerialsShort : L.SaverWallpaperShort);
    }

    // Screen saver: how long to wait, then what it shows.
    List<SetRow> SaverSettings()
    {
        void Pick(string v) { prefs.SaverShow = v; SavePrefs(); RefreshSet(); }
        return new List<SetRow>
        {
            new SetRow { Label = L.SaverAfter, Glyph = "clock", Value = () => SaverDelay() <= 0 ? L.Off : SaverLogic.DelayText(SaverDelay()), Hint = L.SaverAfterHint, Run = () => { prefs.SaverSec = SaverLogic.NextDelay(SaverDelay()); SavePrefs(); RefreshSet(); } },
            new SetRow { Section = L.SaverShowSection, Sub = true, Label = L.SaverWallpaper, Check = () => SaverShowMode() == "wallpaper", Hint = L.SaverWallpaperHint, Run = () => Pick("wallpaper") },
            new SetRow { Sub = true, Label = L.SaverAerials, Check = () => SaverShowMode() == "aerials", Hint = L.SaverAerialsHint, Run = () => Pick("aerials") },
            new SetRow { Sub = true, Label = L.SaverArt, Check = () => SaverShowMode() == "art", Hint = L.SaverArtHint, Run = () => Pick("art") },
            new SetRow { Section = L.SaverArt, Label = L.SaverFrame, Glyph = "clock", Value = () => L.FrameName(SaverLogic.Frame(prefs.SaverFrame)), Hint = L.SaverFrameHint, Run = () => { prefs.SaverFrame = SaverLogic.NextFrame(prefs.SaverFrame); SavePrefs(); RefreshSet(); } },
            new SetRow { Label = L.SaverArtEvery, Glyph = "clock", Value = () => SaverLogic.ArtMinutes(prefs.SaverArtMin) + " min", Hint = L.SaverArtEveryHint, Run = () => { prefs.SaverArtMin = SaverLogic.NextArtMinutes(prefs.SaverArtMin); SavePrefs(); RefreshSet(); } },
            new SetRow { Label = L.SaverPlaque, Glyph = "clock", Value = () => prefs.SaverPlaque ? L.On : L.Off, Hint = L.SaverPlaqueHint, Run = () => { prefs.SaverPlaque = !prefs.SaverPlaque; SavePrefs(); RefreshSet(); } }
        };
    }

    List<SetRow> AppsSettings() => new List<SetRow>
    {
        new SetRow { Label = L.ManageApps, Glyph = "apps", External = true, Hint = L.ManageAppsHint, Run = () => { try { Launch(StoreApp, "Sub_Menu", "setting"); } catch (Exception ex) { Log("manage-apps-error", new { ex.Message }); } } },
        new SetRow { Label = L.CloseBackgroundApps, Glyph = "apps", Value = () => closeAppsResult ?? "", Hint = L.CloseBackgroundAppsHint, Run = CloseBackgroundApps },
        new SetRow { Label = L.IdleAppsTitle, Glyph = "apps", Value = () => prefs.IdleAppsMin == 0 ? L.Off : prefs.IdleAppsMin + " min", Hint = L.IdleAppsHint, Run = () => { prefs.IdleAppsMin = prefs.IdleAppsMin == 0 ? 10 : prefs.IdleAppsMin == 10 ? 30 : prefs.IdleAppsMin == 30 ? 60 : 0; SavePrefs(); RefreshSet(); } },
        new SetRow { Label = L.ResetAppOrder, Glyph = "home", Value = () => File.Exists(OrderFile) || File.Exists(RowEditFile) ? L.CustomOrder : L.AlphabeticalOrder, Hint = L.ResetAppOrderHint, Run = () => { try { File.Delete(OrderFile); File.Delete(RowEditFile); } catch { } RebuildAppsRow(); } }
    };

    // ---------- Vetro: read-only view of what the Vetro service on this TV reports (VetroClient.cs). Values are read on the
    // settings worker thread (Async rows), so waiting on the HTTP call there does not block the UI.

    // Neither TayroSmart nor Vetro is worth listing among the apps in memory.
    static readonly HashSet<string> VetroSkipApps = new HashSet<string> { "TayroSmartTV.Native", "vetrotvapp.app", "vetrotvapp.svc" };

    string VetroSummary()
    {
        var s = Vetro.Monitor().GetAwaiter().GetResult();
        if (s == null) return L.VetroMissing;
        return s.AvailableMb + " MB" + (s.TempC is int t ? " · " + t + " °C" : "");
    }

    List<SetRow> VetroSettings() => new List<SetRow>
    {
        new SetRow { Label = L.VetroMemoryTitle, Glyph = "info", Async = true, Value = () => VetroParse.MemoryText(Vetro.Monitor(fresh: true).GetAwaiter().GetResult(), L.IsSpanish) ?? L.VetroMissing, Hint = L.VetroMemoryHint },
        new SetRow { Label = L.VetroTempTitle, Glyph = "info", Async = true, Value = () => Vetro.Monitor().GetAwaiter().GetResult()?.TempC is int t ? t + " °C" : Unavailable, Hint = L.VetroTempHint },
        new SetRow { Label = L.VetroAppsTitle, Glyph = "apps", Async = true, Value = () => VetroParse.AppsText(Vetro.Monitor().GetAwaiter().GetResult(), VetroSkipApps, 3, L.IsSpanish) ?? Unavailable, Hint = L.VetroAppsHint },
        new SetRow { Label = L.VetroPrivacyTitle, Glyph = "info", Async = true, Value = () => VetroParse.PrivacyText(Vetro.Privacy().GetAwaiter().GetResult(), L.IsSpanish) ?? Unavailable, Hint = L.VetroPrivacyHint },
        new SetRow { Label = L.TvPrivacyTitle, Glyph = "info", Chevron = true, Async = true, Value = TvPrivacySummary, Hint = L.TvPrivacyHint, Run = () => PushSet(L.TvPrivacyTitle, TvPrivacySettings) }
    };

    // ---------- What the TV shares, as Vetro reads it (GET /privacy and /debloat). Read only: Vetro's Debloater changes it.

    string TvPrivacySummary()
    {
        var text = VetroParse.RecognitionText(Vetro.TvPrivacy().GetAwaiter().GetResult(), L.IsSpanish);
        return text == null ? Unavailable : "ACR: " + text;
    }

    List<SetRow> TvPrivacySettings()
    {
        // One read for the whole page: the rows ask for their values one after another on the settings worker.
        var read = new Lazy<VetroTvPrivacy>(() => Vetro.TvPrivacy().GetAwaiter().GetResult());
        return new List<SetRow>
        {
            new SetRow { Label = L.RecognitionTitle, Glyph = "info", Async = true, Value = () => VetroParse.RecognitionText(read.Value, L.IsSpanish) ?? Unavailable, Hint = L.RecognitionHint },
            new SetRow { Label = L.AdServicesTitle, Glyph = "info", Async = true, Value = () => VetroParse.OtherServicesText(read.Value, L.IsSpanish) ?? Unavailable, Hint = L.AdServicesHint },
            new SetRow { Label = "HbbTV", Glyph = "info", Async = true, Value = () => VetroParse.YesNo(read.Value?.HbbtvOff, L.Off, L.On) ?? Unavailable, Hint = L.HbbtvHint },
            new SetRow { Label = L.AdIdTitle, Glyph = "info", Async = true, Value = () => VetroParse.YesNo(read.Value?.AdIdPresent, L.AdIdSaved, L.AdIdNone) ?? Unavailable, Hint = L.AdIdHint },
            new SetRow { Label = L.TvPlusTitle, Glyph = "info", Async = true, Value = () => VetroParse.YesNo(read.Value?.TvPlusConsent, L.ConsentGiven, L.ConsentNotGiven) ?? Unavailable, Hint = L.TvPlusHint }
        };
    }

    List<SetRow> AboutSettings() => new List<SetRow>
    {
        new SetRow { Label = "TayroSmart TV", Glyph = "info", Value = () => L.VersionPrefix + AppVersion(), Hint = L.AboutHint },
        new SetRow { Label = L.DiagnosticsTitle, Glyph = "info", Value = () => ModelSummary(), Hint = L.DiagnosticsHint, Run = OpenDiagnosticsDialog }
    };

    static string AppVersion()
    {
        try
        {
            return LauncherLogic.ParseManifestVersion(File.ReadAllText(Path.Combine(Application.Current.DirectoryInfo.Resource, "..", "tizen-manifest.xml")));
        }
        catch { return ""; }
    }

    static string ModelSummary()
    {
        return $"UN50U8000FKXZL · {ScreenW}x{ScreenH}";
    }

    static string FirmwareSummary()
    {
        return "T-KSU2EFUABC-0090-1300.9 (Tizen 9.0)";
    }

    static string GetIpAddress()
    {
        try
        {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(ua.Address))
                        return ua.Address.ToString();
                }
            }
        }
        catch { }
        return L.NoNetwork;
    }

    string ProcessSummary()
    {
        try
        {
            var p = Process.GetCurrentProcess();
            string host = IsSelf("com.samsung.tv.csfs") ? "Smart Hub (csfs)" : p.ProcessName;
            return $"{host} · PID {p.Id}";
        }
        catch { return "PID " + Process.GetCurrentProcess().Id; }
    }

    static string MemorySummary()
    {
        try
        {
            long ws = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
            long heap = GC.GetTotalMemory(false) / (1024 * 1024);
            return $"{ws} MB (Heap: {heap} MB)";
        }
        catch { return "—"; }
    }

    string UptimeSummary()
    {
        try
        {
            var el = clock.Elapsed;
            if (el.TotalHours >= 1)
                return $"{(int)el.TotalHours}h {el.Minutes}m {el.Seconds}s";
            return $"{el.Minutes}m {el.Seconds}s";
        }
        catch { return "—"; }
    }

    string InputSummary()
    {
        try
        {
            var inp = CurrentInput();
            int sys = CurrentSystemSource();
            string name = inp?.name ?? (sys == 0 ? L.TelevisionInput : (sys > 0 ? "HDMI " + (sys - 12) : (L.IsSpanish ? "Apps / Inicio" : "Apps / Home")));
            return $"{name} (id: {sys})";
        }
        catch { return "—"; }
    }

    void PingTelemetry()
    {
        telemetryStatus = L.IsSpanish ? "Enviando ping..." : "Sending ping...";
        if (diagLblTelemetry != null) diagLblTelemetry.Text = telemetryStatus;
        RefreshSet();
        Log("diag-ping", new { ts = DateTime.UtcNow.ToString("o"), uptime = clock.ElapsedMilliseconds });
        var t = Keep(new Timer(1200));
        t.Tick += (o, e) =>
        {
            Drop(t);
            if (diagLblTelemetry != null) diagLblTelemetry.Text = telemetryStatus;
            lock (recentLogs) { if (recentLogs.Count > 0 && diagLblRecent != null) diagLblRecent.Text = recentLogs[0]; }
            RefreshSet();
            return false;
        };
        t.Start();
    }

    View diagDim, diagCard, diagBtnPing, diagBtnClose;
    bool diagOpen;
    int diagBtnIndex;
    TextLabel diagLblPing, diagLblClose, diagLblTelemetry, diagLblRecent;

    void OpenDiagnosticsDialog()
    {
        CloseDiagnosticsDialog();
        diagOpen = true;
        diagBtnIndex = 1;
        // Stage 1 read-only probe 2 (TV-PLAN): system calls not reached by probe 1; writes only a breadcrumb file.
        Task.Run(() => { try { QuickSettings.ProbeSystem((m, d) => Log(m, d), Path.Combine(Application.Current.DirectoryInfo.Data, "probe-crumb.txt")); } catch (Exception ex) { Log("probe-error", new { ex.Message }); } });

        diagDim = new View
        {
            Position2D = new Position2D(0, 0),
            Size2D = new Size2D(ScreenW, ScreenH),
            BackgroundColor = new Color(0, 0, 0, 0.78f)
        };

        const int CW = 1040, CH = 670;
        diagCard = new View
        {
            Position2D = new Position2D((ScreenW - CW) / 2, (ScreenH - CH) / 2),
            Size2D = new Size2D(CW, CH),
            BackgroundColor = T.Panel,
            CornerRadius = new Vector4(24, 24, 24, 24),
            BorderlineWidth = 2,
            BorderlineColor = new Color(1, 1, 1, 0.12f)
        };
        diagDim.Add(diagCard);

        var title = Label(L.DiagnosticsTitle, 40, 24, CW - 80, 46, 32, Text, DisplayFont, "extraBold");
        title.Ellipsis = false;
        diagCard.Add(title);
        var sub = Label(L.DiagnosticsHint, 40, 70, CW - 80, 32, 20, Muted);
        sub.Ellipsis = false;
        diagCard.Add(sub);
        diagCard.Add(new View { Position2D = new Position2D(40, 110), Size2D = new Size2D(CW - 80, 2), BackgroundColor = new Color(1, 1, 1, 0.10f) });

        var items = new (string label, string val)[]
        {
            (L.ModelDisplay, ModelSummary()),
            (L.MemoryTitle, MemorySummary()),
            (L.FirmwareTitle, FirmwareSummary()),
            (L.UptimeTitle, UptimeSummary()),
            (L.IpAddressTitle, GetIpAddress() + " (" + QuickSettings.NetworkSummary() + ")"),
            (L.TvInputTitle, InputSummary()),
            (L.ProcessTitle, ProcessSummary()),
            (L.TelemetryTitle, telemetryStatus)
        };

        int colW = (CW - 110) / 2;
        for (int i = 0; i < items.Length; i++)
        {
            int col = i % 2, row = i / 2;
            int x = 40 + col * (colW + 30), y = 124 + row * 78;

            var box = new View { Position2D = new Position2D(x, y), Size2D = new Size2D(colW, 70), BackgroundColor = new Color(1, 1, 1, 0.05f), CornerRadius = new Vector4(12, 12, 12, 12) };
            var lbl = Label(items[i].label, 16, 6, colW - 32, 24, 16, Muted, UiFont, "normal");
            lbl.Ellipsis = false;
            var val = Label(items[i].val, 16, 30, colW - 32, 34, 19, Text, UiFont, "semiBold");
            val.Ellipsis = false;
            box.Add(lbl);
            box.Add(val);
            diagCard.Add(box);

            if (i == 7) diagLblTelemetry = val;
        }

        var logBox = new View { Position2D = new Position2D(40, 442), Size2D = new Size2D(CW - 80, 80), BackgroundColor = new Color(1, 1, 1, 0.05f), CornerRadius = new Vector4(12, 12, 12, 12) };
        var logTitle = Label(L.RecentEventsTitle, 16, 8, CW - 112, 24, 16, Muted);
        logTitle.Ellipsis = false;
        string lastEv = "";
        lock (recentLogs) { if (recentLogs.Count > 0) lastEv = recentLogs[0]; }
        diagLblRecent = Label(string.IsNullOrEmpty(lastEv) ? "Iniciado" : lastEv, 16, 32, CW - 112, 38, 19, Accent, UiFont, "medium");
        diagLblRecent.Ellipsis = false;
        logBox.Add(logTitle);
        logBox.Add(diagLblRecent);
        diagCard.Add(logBox);

        int btnY = 548;
        diagBtnPing = new View { Position2D = new Position2D(CW - 40 - 240 - 20 - 180, btnY), Size2D = new Size2D(240, 56), CornerRadius = new Vector4(14, 14, 14, 14), BackgroundColor = new Color(1, 1, 1, 0.12f) };
        diagLblPing = Label(L.IsSpanish ? "Probar Telemetría" : "Test Telemetry", 0, 0, 240, 56, 22, Text, UiFont, "semiBold");
        diagLblPing.HorizontalAlignment = HorizontalAlignment.Center;
        diagLblPing.Ellipsis = false;
        diagBtnPing.Add(diagLblPing);
        diagCard.Add(diagBtnPing);

        diagBtnClose = new View { Position2D = new Position2D(CW - 40 - 180, btnY), Size2D = new Size2D(180, 56), CornerRadius = new Vector4(14, 14, 14, 14), BackgroundColor = Accent };
        diagLblClose = Label(L.IsSpanish ? "Cerrar" : "Close", 0, 0, 180, 56, 22, Text, UiFont, "semiBold");
        diagLblClose.HorizontalAlignment = HorizontalAlignment.Center;
        diagLblClose.Ellipsis = false;
        diagBtnClose.Add(diagLblClose);
        diagCard.Add(diagBtnClose);

        stage.Add(diagDim);
        diagDim.RaiseToTop();
        FocusDiagButton(1);
    }

    void FocusDiagButton(int idx)
    {
        diagBtnIndex = idx;
        if (diagBtnPing != null) diagBtnPing.BackgroundColor = idx == 0 ? Accent : new Color(1, 1, 1, 0.12f);
        if (diagBtnClose != null) diagBtnClose.BackgroundColor = idx == 1 ? Accent : new Color(1, 1, 1, 0.12f);
    }

    void CloseDiagnosticsDialog()
    {
        if (diagDim != null)
        {
            stage.Remove(diagDim);
            diagDim.Dispose();
            diagDim = null;
            diagCard = null;
        }
        diagOpen = false;
        if (setIndex >= 0) FocusSet(setIndex);
    }

    List<SetRow> HomeSettings()
    {
        void SetLayout(string l) { prefs.Layout = l; SavePrefs(); ApplyLayout(); ShowSetPage(setPageTitle, setPageBuild, setIndex); }
        // One row for the mode: OK switches between Portada and Sencillo.
        var list = new List<SetRow> { new SetRow { Label = L.HomeMode, Glyph = "home", Value = () => Simple ? L.LayoutSimple : L.LayoutBillboard, Hint = Simple ? L.SimpleHint : L.BillboardHint, Run = () => SetLayout(Simple ? "cartelera" : "sencillo") } };
        list.Add(new SetRow { Label = L.AppsBarTitle, Glyph = "apps", Value = () => prefs.AppsBar ? L.AppsBarOn : L.AppsBarOff, Hint = L.AppsBarHint, Run = () => { prefs.AppsBar = !prefs.AppsBar; SavePrefs(); RebuildAppsRow(); appsSignature = null; RefreshAppsIfChanged(); RefreshSet(); } });
        list.Add(new SetRow { Label = L.HomeBarTitle, Glyph = "home", Value = () => prefs.HomeBar ? L.HomeBarOn : L.HomeBarOff, Hint = L.HomeBarHint, Run = () => { prefs.HomeBar = !prefs.HomeBar; SavePrefs(); Log("home-bar", new { on = prefs.HomeBar }); ShowSetPage(setPageTitle, setPageBuild, setIndex); } });
#if TVS_LOCAL
        list.Add(new SetRow { Label = L.TvOpenTitle, Glyph = "tv", Value = () => prefs.TvOpenFull ? L.TvOpenFull : L.TvOpenList, Hint = L.TvOpenHint, Run = () => { prefs.TvOpenFull = !prefs.TvOpenFull; SavePrefs(); RefreshSet(); } });
#endif
        // Portada's content rows sit under it as sub-options to show or hide; Sencillo has none.
        if (!Simple)
            foreach (var title in OrderedWithRecent(lastFeed ?? ReadFeedCache() ?? new List<CachedRow>()).Select(r => r.Title))
            {
                var t = title; bool first = !list.Any(r => r.Sub);
                list.Add(new SetRow { Section = first ? L.ShelfSection : null, Label = t, Glyph = "home", Sub = true, Check = () => !prefs.HiddenRows.Select(LocalizeRowTitle).Contains(t), Hint = L.RowToggleHint, Run = () => { if (prefs.HiddenRows.RemoveAll(h => LocalizeRowTitle(h) == t) == 0) prefs.HiddenRows.Add(t); SavePrefs(); BuildFeedRows(lastFeed ?? ReadFeedCache(), "prefs"); } });
            }
        // Only "Portada" has a shelf, so its options show in that mode only: the rows above, and the suggestions for apps.
        if (!Simple)
    list.Add(new SetRow { Section = list.Any(r => r.Sub) ? null : L.ShelfSection, Sub = true, Label = L.LiveShelfTitle, Glyph = "apps", Check = () => prefs.LiveShelf, Hint = L.LiveShelfHint, Run = () => { prefs.LiveShelf = !prefs.LiveShelf; SavePrefs(); RefreshSet(); } });
#if TVS_LOCAL
        if (!Simple)
            list.Add(new SetRow { Section = list.Any(r => r.Sub) ? null : L.ShelfSection, Sub = true, Label = L.HomeTvVideoTitle, Glyph = "tv", Check = () => prefs.HomeTvVideo, Hint = L.HomeTvVideoHint, Run = () => { prefs.HomeTvVideo = !prefs.HomeTvVideo; SavePrefs(); RefreshSet(); } });
#endif
        return list;
    }

    void PushSet(string title, Func<List<SetRow>> build)
    {
        Log("push-set", new { title });
        setStack.Push((setPageTitle, setPageBuild, setIndex));
        ShowSetPage(title, build, 0);
    }

    void ShowSetPage(string title, Func<List<SetRow>> build, int index)
    {
        var pageSw = Stopwatch.StartNew();
        setPageTitle = title; setPageBuild = build;
        setTitle.Text = title;
        setCrumb.Text = setStack.Count > 0 ? string.Join(" › ", setStack.Reverse().Select(s => s.title)) : "";
        setCrumb.Text = "‹  " + (setCrumb.Text.Length > 0 ? setCrumb.Text : "TayroSmart TV");
        foreach (var child in setList.Children.ToList()) { setList.Remove(child); child.Dispose(); }
        setViews.Clear();
        setRows = build();
        int y = 0;
        foreach (var r in setRows)
        {
            const int RW = PanelW - 64, RH = 92;
            // A block caption above the first row of each block (not focusable: it is only extra space and a label).
            if (r.Section != null)
            {
                if (y > 0) y += 14;
                setList.Add(Label(r.Section, 28, y, RW - 56, 34, 20, Muted, UiFont, "semiBold"));
                y += 42;
            }
            int rowH = r.Sub ? 76 : RH, rowX = r.Sub ? 44 : 0;
            var row = new View { Position2D = new Position2D(rowX, y), Size2D = new Size2D(RW - rowX, rowH), CornerRadius = new Vector4(16, 16, 16, 16) };
            bool twoLines = r.Value != null;
            // Sub-options sit indented under their parent with a vertical guide line.
            int rh = r.Sub ? 76 : RH, ind = r.Sub ? 44 : 0;
            if (r.Sub) setList.Add(new View { Position2D = new Position2D(30, y - 4), Size2D = new Size2D(2, rh + 4), BackgroundColor = new Color(1, 1, 1, 0.12f) });
            int tx0 = r.Thumb != null ? 116 : 28;
            var l = Label(r.Label, tx0, twoLines ? 12 : 0, RW - 100 - ind - (tx0 - 28), twoLines ? 38 : rh, r.Sub ? 26 : 28, Text, UiFont, r.Sub ? "normal" : "medium");
            var v = Label("", 28, 50, RW - 100, 30, 22, Muted);
            var c = Label(r.External ? "↗" : r.Chevron ? "›" : "", RW - rowX - 56, 0, 36, rowH, r.External ? 26 : r.Check != null ? 30 : 34, Muted, UiFont, r.Check != null ? "bold" : "normal");
            if (r.Thumb != null) row.Add(new ImageView { ResourceUrl = r.Thumb, Position2D = new Position2D(14, 10), Size2D = new Size2D(88, 56), CornerRadius = new Vector4(8, 8, 8, 8), DesiredWidth = 88, DesiredHeight = 56, SynchronousLoading = false });
            row.Add(l); row.Add(v); row.Add(c);
            setList.Add(row);
            setViews.Add((row, l, v, c));
            y += rowH + 8;
        }
        RefreshSet();
        setList.PositionY = 8;
        FocusSet(Math.Min(index, setRows.Count - 1));
        if (pageSw.ElapsedMilliseconds >= 30) Log("set-page", new { title, rows = setRows.Count, ms = pageSw.ElapsedMilliseconds });
    }

    bool rowMoving;

    // Swaps the lifted row with its neighbor (sub-rows only), persists the order, and rebuilds Home rows live.
    void MoveSetRow(int d)
    {
        int to = setIndex + d;
        if (to < 0 || to >= setRows.Count || !setRows[to].Sub) return;
        var titles = setRows.Where(r => r.Sub).Select(r => r.Label).ToList();
        int a = titles.IndexOf(setRows[setIndex].Label), b = titles.IndexOf(setRows[to].Label);
        (titles[a], titles[b]) = (titles[b], titles[a]);
        prefs.RowOrder = titles; SavePrefs();
        BuildFeedRows(lastFeed ?? ReadFeedCache(), "order");
        ShowSetPage(setPageTitle, setPageBuild, to);
        rowMoving = true;
        setViews[setIndex].row.BackgroundColor = Accent;
        setViews[setIndex].label.TextColor = Text;
        setHint.Text = L.MoveRowHint;
    }

    // Values that come from the TV's services (volume, brightness, sleep timer, network, game mode) are IPC calls that
    // took long enough to make the panel slow to open. Rows marked Async show the last known text at once and are
    // read on a worker thread, one after another; the result is applied only if the same page is still showing.
    readonly Dictionary<string, string> setValueCache = new Dictionary<string, string>();
    static readonly object setValueLock = new object();
    int setValueGen;

    void RefreshSet()
    {
        int gen = ++setValueGen;
        var slow = new List<(int i, string key, Func<string> read)>();
        for (int i = 0; i < setRows.Count; i++)
        {
            var r = setRows[i];
            if (r.Async && r.Value != null)
            {
                string key = setPageTitle + "/" + r.Label;
                setViews[i].value.Text = setValueCache.TryGetValue(key, out var known) ? known : "";
                slow.Add((i, key, r.Value));
            }
            else setViews[i].value.Text = r.Value?.Invoke() ?? "";
            if (r.Check != null) setViews[i].chev.Text = r.Check() ? "✓" : "";
        }
        if (slow.Count == 0) return;
        string page = setPageTitle;
        var job = Task.Run(() =>
        {
            var res = new List<(int i, string key, string text, long ms)>();
            lock (setValueLock)
                foreach (var (i, key, read) in slow)
                {
                    var sw = Stopwatch.StartNew();
                    string text;
                    try { text = read() ?? ""; } catch { text = ""; }
                    res.Add((i, key, text, sw.ElapsedMilliseconds));
                }
            return res;
        });
        var poll = Keep(new Timer(30));
        poll.Tick += (o, e) =>
        {
            if (!job.IsCompleted) return true;
            Drop(poll);
            if (job.IsFaulted) return false;
            long total = 0; string slowest = null; long worst = -1;
            foreach (var (i, key, text, ms) in job.Result)
            {
                setValueCache[key] = text;
                total += ms; if (ms > worst) { worst = ms; slowest = key; }
                if (gen == setValueGen && i < setViews.Count) setViews[i].value.Text = text;
            }
            if (total >= 50) Log("set-values", new { page, n = job.Result.Count, ms = total, slowest, worst });
            return false;
        };
        poll.Start();
    }

    void FocusSet(int index)
    {
        for (int i = 0; i < setViews.Count; i++)
        {
            var (row, l, v, c) = setViews[i];
            bool f = i == index;
            row.BackgroundColor = f ? Text : new Color(0, 0, 0, 0);
            l.TextColor = f ? Bg : Text;
            v.TextColor = f ? new Color(0, 0, 0, 0.55f) : Muted;
            c.TextColor = setRows[i].Check != null ? (f ? Brand : Accent) : v.TextColor;
        }
        setIndex = index;
        var r = setRows[index];
        setHint.Text = r.Hint ?? "";
        r.OnFocus?.Invoke();
        // Keep the focused row inside the viewport (rows have different heights; the viewport depends on the theme).
        var fr = setViews[index].row;
        float top = fr.PositionY, bottom = top + fr.SizeHeight, viewH = setPort.SizeHeight - 16, scroll = 8 - setList.PositionY;
        if (bottom - scroll > viewH) scroll = bottom - viewH;
        if (top - scroll < 0) scroll = top;
        setList.PositionY = 8 - scroll;
    }


    // homeKey: called for the Home key itself (a launch request), not for a resume that only looks like a return to Home.
    void BackToHome(string acPrevApp = null, bool homeKey = false)
    {
        if (!uiReady) return;      // Home is still being built after a cold boot
        if (homeKey && OverlayHandles("home")) return;
        weAreInFront = true;
        tuneHideTimer?.Stop();
        stage.Opacity = 1f; SetOpaque(true);
        try { Window.Default.Show(); Window.Default.Raise(); } catch { }
        if (tvPage != null && tvPage.Visibility && Environment.TickCount - openedTvAt < 1500)
        {
            Log("home-dup-ignored", new { acPrevApp, ms = Environment.TickCount - openedTvAt });
            return;
        }
        lastHomeAt = Environment.TickCount;
        HideOpeningVeil("home");
        if (resumeWhileOpening)
        {
            // The resume just before this Home key skipped its own work: close the media apps it left in the background.
            resumeWhileOpening = false;
            RefreshRunning();
            SetVideoWindowMode(true);
            PrepareVideo("home-after-opening");
        }
        HideSaver();
#if TVS_LOCAL
        fullAfterLive = false;
        if (tvFull)
        {
            // Home from our own full screen goes back to the TV page list (focus on the channel playing), not to Home.
            ExitFullscreen(false);
            int at = tvItems.FindIndex(t => t.id == tvCurrent);
            FocusPreview(false);
            FocusTv(at >= 0 ? at : 0);
            Log("home-from-full", new { at });
            return;
        }
#endif
        bool wasPaused = paused;
        paused = false;
        bool wasInViewer = inViewer;
        inViewer = false;
        int sysSrc = CurrentSystemSource();
        var prev = PreviousApp();
        bool tvPageWasOpen = tvPage != null && tvPage.Visibility;
        Log("home", new { previous = prev, acPrevApp, wasPaused, wasInViewer, sysSrc, tvPageWasOpen, lastLaunched });
        if (playingBehind) { playingBehind = false; return; }
        if (moving) EndMove();
        if (inputIndex >= 0) CloseInputs();
        if (runIndex >= 0) CloseRunning();
        if (diagOpen) CloseDiagnosticsDialog();
        if (setIndex >= 0 || (settingsPage != null && settingsPage.Visibility)) { setIndex = -1; ApplyWallpaper(); settingsPage.Hide(); setDim.Hide(); settingsPage.PositionX = ScreenW; }
        if (gridIndex >= 0 || (appsPage != null && appsPage.Visibility) || tvPageWasOpen) { if (gridIndex >= 0) FocusGrid(-1); ShowHome(); }
        if (headerIndex >= 0) FocusHeader(-1);
        if (railIndex >= 0) FocusRail(-1);
        if (weatherOpen) { weatherOpen = false; if (weatherView != null) { stage.Remove(weatherView); weatherView.Dispose(); weatherView = null; } }
        continueId = prev;
#if TVS_LOCAL
        // Returning from live broadcast: open the TV guide with the active channel focused for quick switching.
        // The system source stays at 0 (antenna) while streaming apps run, so it cannot identify the previous app on its own.
        // When the platform reports a different previous app (e.g. Apple TV, Netflix), always return to the regular Home.
        bool otherApp = !string.IsNullOrEmpty(acPrevApp) && acPrevApp != "org.tizen.tv-viewer" && !IsSelf(acPrevApp);
        // Only when we were actually behind the viewer: pressing Home while TayroSmart TV is already in front always means
        // Home, even if the platform still reports the viewer as the previous app.
        // Only two signs are certain: we opened live TV ourselves and have not come back (wasInViewer), or the last thing we
        // launched was the viewer on the antenna. The platform's "previous app" and the "playing now" card are guesses: when an
        // app closes or fails, Tizen puts its own viewer in front and both look like "was watching TV" (TV-PLAN: returns that
        // land on the TV page). The file data/home-legacy brings the old guesswork back for one version as a way back.
        bool useLegacy = File.Exists(Path.Combine(Application.Current.DirectoryInfo.Data, "home-legacy"));
        var hr = LauncherLogic.DecideHomeReturn(splash != null, powerOnPending, tvPageWasOpen, otherApp, lastSource, wasPaused, wasInViewer, acPrevApp, continueId, lastLaunched, useLegacy);
        bool basis = hr.Basis, legacy = hr.Legacy, certain = hr.Certain, fromViewer = hr.FromViewer;
        {
            string sign = hr.Sign;
            Log("home-sign", new { fromViewer, certain, legacy, useLegacy, sign, acPrevApp, lastLaunched, lastSource, lastLaunchAgeMs = Environment.TickCount - launchedAt });
        }
        if (fromViewer)
        {
            openedTvAt = Environment.TickCount;
            backFromViewerAt = Environment.TickCount;
            OpenTvFromHome();
            return;
        }
#endif
        if (sideIndex >= 0) CloseSide(false);
        if (focused != null) UnfocusCard();
        if (recentDirty) BuildFeedRows(lastFeed ?? ReadFeedCache() ?? new List<CachedRow>(), "recent");      // show the card just opened
        rowIndex = 0; FocusShelf(true);
    }

    void CloseSettings()
    {
        if (diagOpen) CloseDiagnosticsDialog();
        setIndex = -1;
        settingsPage.Hide(); setDim.Hide();
        if (panelFromWeather) panelFromWeather = false; else FocusIcon(1);     // back to the Settings icon
    }

    void RebuildAppsRow()
    {
        var old = rows[0];
        rows.RemoveAt(0);
        rowsLayer.Remove(old.Holder); old.Holder.Dispose();
        if (focused != null && old.Items.Contains(focused)) focused = null;
        BuildAppsRow();
        var r = rows[rows.Count - 1]; rows.RemoveAt(rows.Count - 1); rows.Insert(0, r);
        Layout();
        RefreshSet();
        RefreshGridTicks();
    }

    // ---------- Inputs popover: anchored next to the Inputs rail icon (HDMI & TV tuner)

    // TV is not an input here: it has its own tab and tile. With Vetro running, its list wins: only the inputs it found
    // (connected ones, if so chosen in Vetro) with the owner's names; otherwise the fixed list below.
    (string name, string port, int source)[] vetroInputs;
    (string name, string port, int source)[] Inputs => vetroInputs != null && vetroInputs.Length > 0 ? vetroInputs : DefaultInputs;

    // Asks Vetro in the background; the answer is used the next time the popover opens.
    void RefreshVetroInputs()
    {
        Task.Run(async () =>
        {
            var list = await Vetro.Inputs().ConfigureAwait(false);
            if (list != null) { vetroInputs = VetroParse.HdmiInputs(list); vetroUsbApp = VetroParse.UsbApp(list); vetroUsbKnown = true; }
        });
    }

    // ---------- USB drives in the Inputs menu, after Vetro's Sources page (UsbSources.cs): one row per drive the TV has mounted,
    // opened in My Contents as Samsung's Source list opens it. Vetro says whether My Contents is there and not turned off;
    // before it answers, an installed My Contents is enough.
    const string MyContentsApp = "com.samsung.tv.mycontents", MountsFile = "/proc/mounts";
    string vetroUsbApp;
    bool vetroUsbKnown;
    string UsbApp() => vetroUsbKnown ? vetroUsbApp : InstalledQuick(MyContentsApp) ? MyContentsApp : null;

    // The drives mounted now, with their names; none without the app that opens them.
    List<(string label, string path)> UsbDrivesNow()
    {
        if (UsbApp() == null) return new List<(string label, string path)>();
        try { return UsbSources.Labels(UsbSources.ParseMounts(File.ReadAllText(MountsFile)), UsbName); }
        catch (Exception ex) { Log("usb-mounts-error", new { ex.Message }); return new List<(string label, string path)>(); }
    }

    // A drive's vendor and model as the kernel reports them (/sys/block/sda/device), or null.
    static string UsbName(string device)
    {
        string disk = UsbSources.BlockName(device);
        if (disk == null) return null;
        string dir = System.IO.Path.Combine("/sys/block", disk, "device");
        string Read(string f) { try { var p = System.IO.Path.Combine(dir, f); return File.Exists(p) ? File.ReadAllText(p) : ""; } catch { return ""; } }
        return UsbSources.CleanName(Read("vendor"), Read("model"));
    }

    // Opens a drive in My Contents with its name, mount point and the type "USB": My Contents shows itself only for a request with
    // these three, and then opens on that drive. A drive pulled out since the menu opened is not sent.
    void OpenUsbDrive(string label, string path)
    {
        string app = UsbApp();
        bool mounted = false;
        try { mounted = UsbSources.Mounted(File.ReadAllText(MountsFile), path); } catch (Exception ex) { Log("usb-mounts-error", new { ex.Message }); }
        Log("usb-open", new { path, app, mounted });
        if (app == null || !mounted) return;
        AppControl Request()
        {
            var ac = new AppControl { ApplicationId = app, Operation = "http://tizen.org/appcontrol/operation/default" };
            ac.ExtraData.Add("device_name", label); ac.ExtraData.Add("device_path", path); ac.ExtraData.Add("device_type", "USB");
            return ac;
        }
        lastLaunched = app; launchedAt = Environment.TickCount; handedBack = false; lastLaunch = Request();
        try { AppControl.SendLaunchRequest(Request()); Log("launch-ok", new { id = app }); }
        catch (Exception ex) { Log("usb-open-error", new { path, ex.Message }); }
    }

    static (string name, string port, int source)[] DefaultInputs => new[]
    {
        // The port text is shown only when it adds something to the name (it used to read "HDMI 3 · HDMI 3").
        ("HDMI 1", "HDMI 1", 13),
        ("HDMI 2", "eARC", 14),
        ("HDMI 3", "HDMI 3", 15)
    };
    View inputsPop;
    readonly List<(View row, TextLabel name, TextLabel port)> inputRows = new List<(View, TextLabel, TextLabel)>();
    int inputIndex = -1;

    Position2D InputsPos() => new Position2D(ScreenW - Left + 24 - 460, 132);

    (string name, string port, int source)[] inputsShown;
    int inputsLooksAt;

    void OpenInputs()
    {
        var inputs = Inputs;
        RefreshVetroInputs();
        // The list changed since the popover was built (Vetro answered, or a source was connected): build it again.
        if (inputsPop != null && inputsShown != null && (!inputs.SequenceEqual(inputsShown) || inputsLooksAt != vetroLooksVersion))
        {
            inputsPop.Unparent(); inputsPop.Dispose(); inputsPop = null; inputRows.Clear();
        }
        inputsShown = inputs;
        var pics = inputs.Select(i => LookPicture("source:" + i.source)).ToArray();      // the owner's pictures from Vetro, where set
        inputsLooksAt = vetroLooksVersion;
        int textX = pics.Any(p => p != null) ? 84 : 22;
        if (inputsPop != null) inputsPop.Position2D = InputsPos();
        if (inputsPop == null)
        {
            const int W = 460, RowH = 76;
            int h = 20 + inputs.Length * RowH + (inputs.Length - 1) * 4;
            // Opens to the right of the navigation rail, level with the Inputs icon.
            inputsPop = new View { Position2D = InputsPos(), Size2D = new Size2D(W, h), BackgroundColor = T.Panel, CornerRadius = new Vector4(22, 22, 22, 22), BorderlineWidth = 1, BorderlineColor = new Color(1, 1, 1, 0.06f) };
            int y = 10;
            int at = 0;
            foreach (var (name, port, _) in inputs)
            {
                string pic = pics[at++];
                var row = new View { Position2D = new Position2D(10, y), Size2D = new Size2D(W - 20, RowH), CornerRadius = new Vector4(14, 14, 14, 14) };
                var n = Label(name, textX, 0, 260, RowH, 28, Text, UiFont, "medium");
                if (pic != null)
                {
                    // On a dark chip: a library glyph is white, and the focused row is white too.
                    var chip = new View { Position2D = new Position2D(16, (RowH - 52) / 2), Size2D = new Size2D(52, 52), CornerRadius = new Vector4(12, 12, 12, 12), BackgroundColor = new Color(0.10f, 0.11f, 0.15f, 1) };
                    chip.Add(new ImageView { ResourceUrl = pic, Position2D = new Position2D(8, 8), Size2D = new Size2D(36, 36), FittingMode = FittingModeType.ShrinkToFit, DesiredWidth = 36, DesiredHeight = 36 });
                    row.Add(chip);
                }
                var pt = Label(port == name ? "" : port, W - 20 - 22 - 160, 0, 160, RowH, 24, Muted);
                pt.HorizontalAlignment = HorizontalAlignment.End;
                row.Add(n); row.Add(pt);
                inputsPop.Add(row);
                inputRows.Add((row, n, pt));
                y += RowH + 4;
            }
            stage.Add(inputsPop);
        }
        inputsPop.Show();
        inputsPop.RaiseToTop();
        FocusInput(0);
    }

    void FocusInput(int index)
    {
        for (int i = 0; i < inputRows.Count; i++)
        {
            var (row, n, pt) = inputRows[i];
            bool f = i == index;
            row.BackgroundColor = f ? Text : new Color(0, 0, 0, 0);
            n.TextColor = f ? Bg : Text;
            pt.TextColor = f ? new Color(0, 0, 0, 0.55f) : Muted;
        }
        inputIndex = index;
    }

    void CloseInputs() { inputsPop?.Hide(); inputIndex = -1; FocusIcon(0); }

}
