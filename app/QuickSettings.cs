// Quick settings through the TV's own native libraries (volume, mute, brightness, game mode, sleep timer).
// Signatures follow jss8649/quiet-tizen (launcher/src/Home.cs), verified there on the same TV family.
// Every call is wrapped: a missing library or a refused call returns "unavailable" (null / false), never throws.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Tizen.Network.Connection;

static class QuickSettings
{
    const string Sound = "libcapi-media-sound-manager-tv.so.0";
    const string Api = "libsettings-api.so";

    [DllImport(Sound)] static extern int sound_manager_get_master_volume(out int value);
    [DllImport(Sound)] static extern int sound_manager_set_master_volume(int value);
    [DllImport(Sound)] static extern int sound_manager_get_master_mute(out int value);
    [DllImport(Sound)] static extern int sound_manager_set_master_mute(int value);
    [DllImport(Api)] static extern bool CSharpGetItemValue(string id, out string name, out string value);
    [DllImport(Api)] static extern bool CSharpSetItemValue(string id, string value);
    [DllImport(Api)] static extern bool CSharpGetItemEnable(string id, out bool enabled);
    [DllImport(Api)] static extern bool CSharpGetItemMinMaxStepValue(string id, out double min, out double max, out double step);

    public const string Brightness = "brightness", GameMode = "game-mode", SleepTimer = "sleeptimer";

    // Sleep timer steps as the TV stores them (index 0..4) and Samsung's minutes for each (read from the firmware by Vetro,
    // dock/src/Core/TvSettingsCards.cs SleepTimer).
    public static readonly int[] SleepMinutes = { 0, 30, 60, 120, 180 };

    // ----- Volume / mute (null = unavailable)

    public static int? GetVolume()
    {
        try { return sound_manager_get_master_volume(out int v) == 0 ? v : (int?)null; } catch { return null; }
    }

    public static bool SetVolume(int value)
    {
        try { return sound_manager_set_master_volume(Math.Max(0, Math.Min(100, value))) == 0; } catch { return false; }
    }

    public static bool? GetMute()
    {
        try { return sound_manager_get_master_mute(out int m) == 0 ? m == 1 : (bool?)null; } catch { return null; }
    }

    public static bool SetMute(bool mute)
    {
        try { return sound_manager_set_master_mute(mute ? 1 : 0) == 0; } catch { return false; }
    }

    public static bool StepVolume(int delta)
    {
        var cur = GetVolume();
        if (cur == null) return false;
        if (delta > 0 && GetMute() == true) SetMute(false);
        return SetVolume(cur.Value + delta);
    }

    public static bool ToggleMute()
    {
        var m = GetMute();
        return m != null && SetMute(!m.Value);
    }

    public static string RenderBar(int val, int max, int width = 10)
        => LauncherLogic.RenderBar(val, max, width);

    public static readonly int[] BrightnessLevels = { 15, 25, 38, 50 };

    public static string VolumeVisual()
    {
        var v = GetVolume();
        if (v == null) return "—";
        if (GetMute() == true) return L.IsSpanish ? "Silenciado (" + v.Value + "%)" : "Muted (" + v.Value + "%)";
        return v.Value + "%";
    }

    public static string BrightnessVisual()
    {
        var b = GetBrightness();
        if (b == null) return "—";
        int val = b.Value;
        if (val <= 19) return L.IsSpanish ? "Noche (15)" : "Night (15)";
        if (val <= 31) return L.IsSpanish ? "Estándar (25)" : "Standard (25)";
        if (val <= 44) return L.IsSpanish ? "Día (38)" : "Day (38)";
        return L.IsSpanish ? "Máximo (50)" : "Maximum (50)";
    }

    public static bool CycleBrightness(int direction = 1)
    {
        if (!IsEnabled(Brightness)) return false;
        var cur = GetBrightness() ?? 25;
        int bestIdx = 0;
        int bestDist = Math.Abs(cur - BrightnessLevels[0]);
        for (int i = 1; i < BrightnessLevels.Length; i++)
        {
            int d = Math.Abs(cur - BrightnessLevels[i]);
            if (d < bestDist) { bestDist = d; bestIdx = i; }
        }
        int nextIdx = direction >= 0
            ? (bestIdx + 1) % BrightnessLevels.Length
            : (bestIdx - 1 + BrightnessLevels.Length) % BrightnessLevels.Length;
        return SetItem(Brightness, BrightnessLevels[nextIdx].ToString(CultureInfo.InvariantCulture));
    }

    public static string SleepVisual()
    {
        var n = GetSleepIndex();
        if (n == null || n < 0 || n >= SleepMinutes.Length) return "—";
        return n.Value == 0 ? L.Off : (SleepMinutes[n.Value] + " min");
    }

    public static string NetworkSummary()
    {
        try
        {
            var item = ConnectionManager.CurrentConnection;
            if (item != null)
            {
                if (item.Type == ConnectionType.WiFi)
                {
                    try
                    {
                        var prof = ConnectionProfileManager.GetCurrentProfile() as WiFiProfile;
                        if (!string.IsNullOrEmpty(prof?.Essid)) return "Wi-Fi · " + prof.Essid;
                        if (!string.IsNullOrEmpty(prof?.Name)) return "Wi-Fi · " + prof.Name;
                    }
                    catch { }
                    return "Wi-Fi";
                }
                if (item.Type == ConnectionType.Ethernet) return "Ethernet";
                if (item.Type == ConnectionType.Cellular) return L.IsSpanish ? "Red Móvil" : "Cellular";
                if (item.Type == ConnectionType.Bluetooth) return "Bluetooth";
            }
        }
        catch { }
        return L.IsSpanish ? "Sin conexión" : "Not connected";
    }

    // ----- Settings API items (value is the TV's own string; null = unavailable for the current input)

    public static string GetItem(string id)
    {
        try { return CSharpGetItemValue(id, out _, out string value) && !string.IsNullOrEmpty(value) ? value : null; } catch { return null; }
    }

    public static bool IsEnabled(string id)
    {
        try { return CSharpGetItemEnable(id, out bool e) && e; } catch { return false; }
    }

    public static bool SetItem(string id, string value)
    {
        try { return CSharpSetItemValue(id, value); } catch { return false; }
    }

    public static bool GetGameMode() => GetItem(GameMode) == "1";
    public static bool ToggleGameMode() => SetItem(GameMode, GetGameMode() ? "0" : "1");

    // Brightness: min / max / step come from the TV (fallback 0..50 step 1, as on the reference TV).
    public static int? GetBrightness()
    {
        return int.TryParse((GetItem(Brightness) ?? "").Split('.')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : (int?)null;
    }

    public static bool AdjustBrightness(int steps)
    {
        var cur = GetBrightness();
        if (cur == null || !IsEnabled(Brightness)) return false;
        double min = 0, max = 50, step = 1;
        try { if (!CSharpGetItemMinMaxStepValue(Brightness, out min, out max, out step) || step <= 0) { min = 0; max = 50; step = 1; } } catch { min = 0; max = 50; step = 1; }
        double next = Math.Max(min, Math.Min(max, cur.Value + steps * step));
        return SetItem(Brightness, ((int)Math.Round(next)).ToString(CultureInfo.InvariantCulture));
    }

    public static int? GetSleepIndex()
    {
        return int.TryParse(GetItem(SleepTimer), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : (int?)null;
    }

    public static bool SetSleepIndex(int index) =>
        index >= 0 && index < SleepMinutes.Length && SetItem(SleepTimer, index.ToString(CultureInfo.InvariantCulture));

    public static bool CycleSleepTimer()
    {
        var n = GetSleepIndex();
        return n != null && SetItem(SleepTimer, ((n.Value + 1) % SleepMinutes.Length).ToString(CultureInfo.InvariantCulture));
    }

    // ----- Read-only probe (TV-PLAN stage 1): logs what the TV answers for the candidate settings. Writes nothing.
    // Runs off the UI thread; every call is wrapped, a missing library or a refused call is logged as a failure.
    [DllImport("libsettings-datafw.so")] static extern bool CSharpGetItemValue(string id, StringBuilder name, StringBuilder value);
    [DllImport("libsettings-datafw.so")] static extern IntPtr CSharpGetItemDataList(string id);
    [DllImport("libsettings-datafw.so")] static extern bool CSharpFindListItemDisplayNameByValue(string id, string value, StringBuilder name);
    [DllImport("libsettings-datafw.so")] static extern bool CSharpGetItemDisplayName(string id, StringBuilder name);
    [DllImport("libsettings-datafw.so")] static extern bool CSharpGetItemDisableText(string id, StringBuilder text, out bool toast);
    [DllImport("libsettings-datafw.so")] static extern bool CSharpGetItemEnable(string id, bool skipCheckSubitems);
    [DllImport("libsource-api.so")] static extern IntPtr get_source_list();
    [DllImport("libvconf.so.0")] static extern IntPtr vconf_get_str(string key);
    [DllImport("libvconf.so.0")] static extern int vconf_get_int(string key, out int value);
    [DllImport("libc.so.6")] static extern void free(IntPtr p);

    static readonly string[] ProbeIds =
    {
        "picturemode", "contrast", "sharpness", "brightness", "sound-mode", "autovolume", "game-mode",
        "WIFI_ON_OFF", "AutomaticBluetoothAudioConnection", "MobileDeviceTV_US", "hdmicec", "smarthub_autostart",
        "sleeptimer", "auto-power-off",
        // privacy (cleaning track step 1)
        "smarthub-term-3", "smarthub-term-4", "general-voice-voice-wake-up", "resetpsiditem"
    };
    static readonly string[] ProbeLists = { "picturemode", "sound-mode", "sleeptimer", "auto-power-off" };

    static string PtrString(IntPtr p, bool free_ = true)
    {
        if (p == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringAnsi(p); } finally { if (free_) { try { free(p); } catch { } } }
    }

    public static void ProbeSettings(Action<string, object> log)
    {
        foreach (var id in ProbeIds)
        {
            var row = new Dictionary<string, object> { ["id"] = id };
            // libsettings-api.so path (the one the app uses today)
            try { row["api"] = GetItem(id); } catch (Exception ex) { row["apiEx"] = ex.GetType().Name; }
            try { row["apiEnabled"] = IsEnabled(id); } catch { }
            try { if (CSharpGetItemMinMaxStepValue(id, out double mn, out double mx, out double st)) row["minMaxStep"] = mn + "/" + mx + "/" + st; } catch { }
            // libsettings-datafw.so path (the one Samsung's menu uses)
            try
            {
                var n = new StringBuilder(256); var v = new StringBuilder(256);
                if (CSharpGetItemValue(id, n, v)) { row["dfwName"] = n.ToString(); row["dfwValue"] = v.ToString(); } else row["dfw"] = "false";
            }
            catch (Exception ex) { row["dfwEx"] = ex.GetType().Name; }
            try { var d = new StringBuilder(256); if (CSharpGetItemDisplayName(id, d)) row["display"] = d.ToString(); } catch { }
            try { row["dfwEnabled"] = CSharpGetItemEnable(id, false); } catch { }
            try { var t = new StringBuilder(512); if (CSharpGetItemDisableText(id, t, out bool toast) && t.Length > 0) row["disabledText"] = t.ToString(); } catch { }
            log("probe-setting", row);
        }
        foreach (var id in ProbeLists)
        {
            try
            {
                string list = PtrString(CSharpGetItemDataList(id));
                var names = new Dictionary<string, string>();
                if (!string.IsNullOrEmpty(list))
                    foreach (var val in list.Split(','))
                    {
                        if (val.Length == 0) continue;
                        try { var n = new StringBuilder(256); if (CSharpFindListItemDisplayNameByValue(id, val, n)) names[val] = n.ToString(); } catch { }
                    }
                log("probe-list", new { id, list, names });
            }
            catch (Exception ex) { log("probe-list", new { id, ex = ex.GetType().Name }); }
        }
    }

    [DllImport("libsettings-datafw.so")] static extern bool CSharpGetSubListItemVisible(string id, string value);

    // Probe 2 (TV-PLAN stage 1): the calls that were not reached on 2026-11-11 because the process restarted after the
    // lists. Native crashes cannot be caught, so each step writes a breadcrumb file BEFORE it runs; the next run logs
    // the previous breadcrumb. Order: safest first, the software version call was removed after it crashed the app.
    public static void ProbeSystem(Action<string, object> log, string crumbFile)
    {
        try { if (System.IO.File.Exists(crumbFile)) log("probe-crumb", new { previous = System.IO.File.ReadAllText(crumbFile) }); } catch { }
        void Crumb(string step) { try { System.IO.File.WriteAllText(crumbFile, step + " " + DateTime.UtcNow.ToString("o")); } catch { } }

        Crumb("vconf");
        try
        {
            vconf_get_int("db/menu/system/time/sleeptimer/time_t", out int st);
            vconf_get_int("db/menu/smart_hub/ontvsetting/auto_start", out int autoInt);
            log("probe-vconf", new { sleepTimeT = st, autoStartInt = autoInt });
        }
        catch (Exception ex) { log("probe-vconf", new { ex = ex.GetType().Name }); }

        Crumb("sources");
        try { log("probe-sources", new { raw = PtrString(get_source_list(), false) }); } catch (Exception ex) { log("probe-sources", new { ex = ex.GetType().Name }); }

        Crumb("picture-visible");
        try
        {
            string list = PtrString(CSharpGetItemDataList("picturemode"));
            var visible = new List<string>();
            if (!string.IsNullOrEmpty(list))
                foreach (var val in list.Split(',')) if (val.Length > 0 && CSharpGetSubListItemVisible("picturemode", val)) visible.Add(val);
            log("probe-picture-visible", new { visible });
        }
        catch (Exception ex) { log("probe-picture-visible", new { ex = ex.GetType().Name }); }

        // CSharpGetSoftwareVersion (libmenu-util.so) is not called: it never answered and the process restarted (2026-11-11).
        Crumb("done");
    }
}
