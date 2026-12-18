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
    // ---------- Weather (Open-Meteo forecast & geocoding)

    static string WeatherWord(int code) => L.WeatherWord(code);
    static string Cap(string w) => w.Length > 0 ? char.ToUpper(w[0]) + w.Substring(1) : w;
    string WeatherUrl() => string.Format(System.Globalization.CultureInfo.InvariantCulture,
        "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}" +
        "&current=temperature_2m,apparent_temperature,weather_code,relative_humidity_2m,wind_speed_10m,wind_direction_10m,pressure_msl,is_day" +
        "&hourly=temperature_2m,weather_code,precipitation_probability,visibility" +
        "&daily=temperature_2m_max,temperature_2m_min,weather_code,precipitation_probability_max,precipitation_sum,sunrise,sunset,uv_index_max" +
        "&forecast_days=7&timezone=auto{2}", prefs.Lat, prefs.Lon, prefs.Fahrenheit ? "&temperature_unit=fahrenheit&wind_speed_unit=mph" : "");

    string WeatherFile => Path.Combine(Application.Current.DirectoryInfo.Data, "weather.json");
    string weatherJson;

    // Renders the last cached reading immediately on startup, then refreshes in the background.
    async void LoadWeather()
    {
        try { if (weatherJson == null && File.Exists(WeatherFile)) { weatherJson = File.ReadAllText(WeatherFile); ShowWeather(); } } catch (Exception ex) { Log("weather-file-error", new { ex.Message }); }
        try
        {
            if (prefs.AutoCity) await LocateByConnection();
            var url = WeatherUrl();
            weatherJson = await http.GetStringAsync(url);
            try { LauncherLogic.WriteJsonAtomic(WeatherFile, weatherJson); } catch (Exception ex) { Log("weather-save-error", new { ex.Message }); }
            ShowWeather();
        }
        catch (Exception ex) { Log("weather-error", new { ex.Message }); }
        var again = Keep(new Timer(30 * 60 * 1000));
        again.Tick += (o, e) => { Drop(again); LoadWeather(); return false; };
        again.Start();
    }

    async Task LocateByConnection()
    {
        try
        {
            if (!LauncherLogic.TryParseGeo(await http.GetStringAsync("https://ipwho.is/?fields=success,city,latitude,longitude"), out var city, out var lat, out var lon)) return;
            prefs.City = city; prefs.Lat = lat; prefs.Lon = lon;
            SavePrefs();
        }
        catch (Exception ex) { Log("locate-error", new { ex.Message }); }
    }

    void ShowWeather()
    {
        try
        {
            using var doc = JsonDocument.Parse(weatherJson);
            var cur = doc.RootElement.GetProperty("current");
            weatherLabel.Text = (int)Math.Round(cur.GetProperty("temperature_2m").GetDouble()) + "° " + WeatherWord(cur.GetProperty("weather_code").GetInt32());
            UpdateClockPill();
        }
        catch (Exception ex) { Log("weather-parse-error", new { ex.Message }); }
    }

    // Weather side panel rows: current conditions, next hours, next 7 days, plus city and temperature unit options.
    List<SetRow> WeatherRows()
    {
        var list = new List<SetRow>();
        try
        {
            using var doc = JsonDocument.Parse(weatherJson ?? "{}");
            var root = doc.RootElement;
            var cur = root.GetProperty("current");
            int t = (int)Math.Round(cur.GetProperty("temperature_2m").GetDouble()), feel = (int)Math.Round(cur.GetProperty("apparent_temperature").GetDouble());
            string now = Cap(WeatherWord(cur.GetProperty("weather_code").GetInt32()));
            list.Add(new SetRow { Label = L.NowPrefix + t + "°", Value = () => L.FeelsLikeValue(now, feel), Hint = prefs.City });
            var hours = root.GetProperty("hourly").GetProperty("time").EnumerateArray().Select(x => DateTime.Parse(x.GetString())).ToList();
            var ht = root.GetProperty("hourly").GetProperty("temperature_2m").EnumerateArray().Select(x => x.GetDouble()).ToList();
            var hc = root.GetProperty("hourly").GetProperty("weather_code").EnumerateArray().Select(x => x.GetInt32()).ToList();
            int start = hours.FindIndex(h => h > DateTime.Now);
            for (int i = start, n = 0; i >= 0 && i < hours.Count && n < 4; i += 3, n++)
            {
                string label = (prefs.Clock12 ? hours[i].ToString("h tt", L.Culture) : hours[i].ToString("HH:mm")) + " · " + (int)Math.Round(ht[i]) + "°";
                string word = Cap(WeatherWord(hc[i]));
                list.Add(new SetRow { Label = label, Sub = true, Value = () => word, Hint = L.NextHoursIn(prefs.City) });
            }
            var days = root.GetProperty("daily").GetProperty("time").EnumerateArray().Select(x => DateTime.Parse(x.GetString())).ToList();
            var mx = root.GetProperty("daily").GetProperty("temperature_2m_max").EnumerateArray().Select(x => x.GetDouble()).ToList();
            var mn = root.GetProperty("daily").GetProperty("temperature_2m_min").EnumerateArray().Select(x => x.GetDouble()).ToList();
            var dc = root.GetProperty("daily").GetProperty("weather_code").EnumerateArray().Select(x => x.GetInt32()).ToList();
            for (int i = 1; i < days.Count; i++)
            {
                string label = Cap(days[i].ToString("dddd", L.Culture)) + " · " + (int)Math.Round(mn[i]) + "° / " + (int)Math.Round(mx[i]) + "°";
                string word = Cap(WeatherWord(dc[i]));
                list.Add(new SetRow { Label = label, Sub = true, Value = () => word, Hint = L.NextDaysIn(prefs.City) });
            }
        }
        catch { list.Add(new SetRow { Label = L.NoDataYet, Value = () => L.CheckInternet, Hint = "" }); }
        list.Add(new SetRow { Label = L.City, Chevron = true, Value = () => (prefs.AutoCity ? L.ApproxPrefix : "") + prefs.City, Hint = L.CityHint, Run = () => PushSet(L.City, CityRows) });
        list.Add(new SetRow { Label = L.Unit, Value = () => prefs.Fahrenheit ? "°F (Fahrenheit)" : "°C (Celsius)", Hint = L.UnitHint, Run = () => { prefs.Fahrenheit = !prefs.Fahrenheit; SavePrefs(); RefreshWeatherPanel(); } });
        return list;
    }

    static readonly (string name, double lat, double lon)[] Cities =
    {
        ("Santa Marta", 11.24, -74.2), ("Barranquilla", 10.96, -74.8), ("Cartagena", 10.39, -75.51), ("Bogotá", 4.71, -74.07),
        ("Medellín", 6.25, -75.56), ("Cali", 3.45, -76.53), ("Bucaramanga", 7.12, -73.12), ("Pereira", 4.81, -75.69),
        ("Ciudad de México", 19.43, -99.13), ("Miami", 25.76, -80.19), ("Madrid", 40.42, -3.70)
    };

    List<SetRow> CityRows()
    {
        var list = new List<SetRow>
        {
            new SetRow { Label = L.SearchCityEllipsis, Chevron = true, Hint = L.SearchCityHint, Run = OpenCitySearch },
            new SetRow { Label = L.ApproxByIp, Check = () => prefs.AutoCity, Hint = L.ApproxByIpHint, Run = () => { prefs.AutoCity = true; SavePrefs(); RefreshWeatherPanel(); } }
        };
        // Keep a custom searched city visible and checked even if it is not in the preset list.
        if (!prefs.AutoCity && !Cities.Any(c => c.name == prefs.City))
            list.Add(new SetRow { Label = prefs.City, Sub = true, Check = () => true, Hint = L.ChosenViaSearchHint });
        foreach (var c in Cities)
        {
            var city = c;
            list.Add(new SetRow { Label = c.name, Sub = true, Check = () => !prefs.AutoCity && prefs.City == city.name, Hint = L.WeatherForCityHint(c.name), Run = () => { prefs.AutoCity = false; prefs.City = city.name; prefs.Lat = city.lat; prefs.Lon = city.lon; SavePrefs(); RefreshWeatherPanel(); } });
        }
        return list;
    }

    // ---------- City search: on-screen D-pad keyboard + Open-Meteo worldwide geocoding search

    // 32 letters fill rows 0–4 (7 per row; the last letter row has 4), then Space · ⌫ · Search on row 5.
    static readonly string[] Keys = "A B C D E F G H I J K L M N Ñ O P Q R S T U V W X Y Z Á É Í Ó Ú ␣ ⌫ SEARCH".Split(' ');
    static int KeyRow(int i) => i >= 32 ? 5 : i / KbCols;
    static int KeyCol(int i) => i == 32 ? 0 : i == 33 ? 3 : i == 34 ? 4 : i % KbCols;
    static int KeyAt(int row, int col)
    {
        if (row >= 5) return col <= 2 ? 32 : col == 3 ? 33 : 34;
        int i = row * KbCols + col;
        return i < 32 ? i : 31;
    }
    const int KbCols = 7;
    View kbView; TextLabel kbQuery; readonly List<(View cell, TextLabel t)> kbCells = new List<(View, TextLabel)>();
    int kbIndex = -1; string query = "";

    void OpenCitySearch()
    {
        query = "";
        kbView = new View { Position2D = new Position2D(24, 180), Size2D = new Size2D(PanelW - 48, 700), BackgroundColor = T.Panel };
        var box = new View { Position2D = new Position2D(8, 0), Size2D = new Size2D(PanelW - 64, 76), CornerRadius = new Vector4(16, 16, 16, 16), BackgroundColor = new Color(1, 1, 1, 0.08f) };
        kbQuery = Label(L.TypeACityPlaceholder, 24, 0, PanelW - 112, 76, 30, Muted, UiFont, "medium");
        box.Add(kbQuery); kbView.Add(box);
        kbCells.Clear();
        int cw = (PanelW - 64 - (KbCols - 1) * 8) / KbCols;
        for (int i = 0; i < Keys.Length; i++)
        {
            int col = i % KbCols, row = i / KbCols, span = 1;
            if (Keys[i] == "␣") { col = 0; row = 5; span = 3; }
            else if (Keys[i] == "⌫") { col = 3; row = 5; }
            else if (Keys[i] == "SEARCH") { col = 4; row = 5; span = 3; }
            int w = cw * span + 8 * (span - 1);
            var cell = new View { Position2D = new Position2D(8 + col * (cw + 8), 100 + row * (cw + 8)), Size2D = new Size2D(w, cw), CornerRadius = new Vector4(12, 12, 12, 12), BackgroundColor = new Color(1, 1, 1, 0.08f) };
            string keyLabel = Keys[i] == "␣" ? L.SpaceKey : Keys[i] == "SEARCH" ? L.SearchKey : Keys[i];
            var t = Label(keyLabel, 0, 0, w, cw, Keys[i].Length > 1 ? 20 : 28, Text, UiFont, "semiBold");
            t.HorizontalAlignment = HorizontalAlignment.Center;
            cell.Add(t); kbView.Add(cell); kbCells.Add((cell, t));
        }
        settingsPage.Add(kbView);
        setTitle.Text = L.SearchCityTitle;
        setHint.Text = L.KeyboardHint;
        FocusKey(0);
    }

    void FocusKey(int i)
    {
        for (int k = 0; k < kbCells.Count; k++) { var (c, t) = kbCells[k]; c.BackgroundColor = k == i ? Text : new Color(1, 1, 1, 0.08f); t.TextColor = k == i ? Bg : Text; }
        kbIndex = i;
    }

    void CloseCitySearch() { if (kbView != null) { settingsPage.Remove(kbView); kbView.Dispose(); kbView = null; } kbIndex = -1; setTitle.Text = setPageTitle; }

    void TypeKey()
    {
        var key = Keys[kbIndex];
        if (key == "⌫") { if (query.Length > 0) query = query.Substring(0, query.Length - 1); }
        else if (key == "SEARCH") { SearchCities(); return; }
        else query += key == "␣" ? " " : (query.Length == 0 || query.EndsWith(" ") ? key : key.ToLower());
        kbQuery.Text = query.Length > 0 ? query : L.TypeACityPlaceholder;
        kbQuery.TextColor = query.Length > 0 ? Text : Muted;
    }

    async void SearchCities()
    {
        if (query.Trim().Length < 2) return;
        setHint.Text = L.Searching;
        var found = new List<(string label, string sub, double lat, double lon)>();
        try
        {
            string langParam = L.IsSpanish ? "es" : "en";
            using var doc = JsonDocument.Parse(await http.GetStringAsync("https://geocoding-api.open-meteo.com/v1/search?count=8&language=" + langParam + "&name=" + Uri.EscapeDataString(query.Trim())));
            if (doc.RootElement.TryGetProperty("results", out var res))
                foreach (var r in res.EnumerateArray())
                {
                    string name = Str(r, "name"), region = Str(r, "admin1"), country = Str(r, "country");
                    found.Add((name, string.Join(", ", new[] { region, country }.Where(x => x.Length > 0)), r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble()));
                }
        }
        catch (Exception ex) { Log("geocode-error", new { ex.Message }); }
        CloseCitySearch();
        PushSet(L.ResultsTitle, () => found.Count == 0
            ? new List<SetRow> { new SetRow { Label = L.NoResults, Value = () => L.TryAnotherName, Hint = L.NotFoundQuery(query) } }
            : found.Select(c => new SetRow { Label = c.label, Value = () => c.sub, Hint = L.UseWeatherOf(c.label), Run = () =>
              {
                  prefs.AutoCity = false; prefs.City = c.label; prefs.Lat = c.lat; prefs.Lon = c.lon; SavePrefs();
                  setStack.Pop(); var (t, b, i) = setStack.Pop(); ShowSetPage(t, b, i); RefreshWeatherPanel();
              } }).ToList());
    }

    async void RefreshWeatherPanel()
    {
        RefreshSet();
        try
        {
            if (prefs.AutoCity) await LocateByConnection();
            var url = WeatherUrl();
            weatherJson = await http.GetStringAsync(url);
            try { LauncherLogic.WriteJsonAtomic(WeatherFile, weatherJson); } catch (Exception ex) { Log("weather-save-error", new { ex.Message }); }
            ShowWeather();
            if (setIndex >= 0) RefreshSet();
            if (weatherOpen) { BuildWeatherView(); settingsPage?.RaiseToTop(); }
        }
        catch (Exception ex) { Log("weather-fetch-error", new { ex.Message }); }
    }

    // ---------- Full-screen Weather view: dynamic sky gradient, 7-day & hourly cards, and detail tiles

    static string Kind(int c) => c == 0 ? "clear" : c <= 2 ? "partly" : c == 3 ? "cloudy" : c <= 48 ? "fog" : c >= 95 ? "storm" : (c >= 71 && c <= 77) || c == 85 || c == 86 ? "snow" : "rain";
    static (string from, string to) Sky(string kind) => kind switch
    {
        "clear" => ("#3B1F6E", "#C27A2C"), "partly" => ("#2A2150", "#6B5B9A"), "cloudy" => ("#232838", "#4A5468"),
        "fog" => ("#2B2E38", "#5C6170"), "storm" => ("#120E26", "#3A2F6B"), "snow" => ("#2C3550", "#7E8DB0"), _ => ("#0E1A3A", "#2C4C8C")
    };

    View weatherView;
    bool weatherOpen;

    void OpenWeather()
    {
        weatherOpen = true;
        FocusHeader(-1);
        BuildWeatherView();
    }

    void CloseWeather()
    {
        weatherOpen = false;
        if (weatherView != null) { stage.Remove(weatherView); weatherView.Dispose(); weatherView = null; }
        FocusHeader(tabPills.Count);
    }

    // Translucent glass card with rounded corners and an optional header title.
    View Glass(View parent, int x, int y, int w, int h, string title)
    {
        var c = new View { Position2D = new Position2D(x, y), Size2D = new Size2D(w, h), CornerRadius = new Vector4(24, 24, 24, 24), BackgroundColor = new Color(1, 1, 1, 0.10f), BorderlineWidth = 1, BorderlineColor = new Color(1, 1, 1, 0.12f) };
        if (title != null) c.Add(Label(title, 22, 14, w - 44, 30, 20, new Color(1, 1, 1, 0.6f), UiFont, "semiBold"));
        parent.Add(c);
        return c;
    }

    // Generates small dynamic SVG gauges on disk and loads them via ImageView.
    int svgN;
    string Svg(string name, int w, int h, string body)
    {
        var dir = Path.Combine(Application.Current.DirectoryInfo.Data, "wx");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name + "-" + (++svgN) + ".svg");
        // The TV's SVG rasterizer renders rgba() as solid black, so convert rgba() into rgb() + *-opacity attributes.
        body = System.Text.RegularExpressions.Regex.Replace(body, @"(fill|stroke|stop-color)='rgba\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)\s*\)'",
            m => $"{m.Groups[1].Value}='rgb({m.Groups[2].Value},{m.Groups[3].Value},{m.Groups[4].Value})' {(m.Groups[1].Value == "stop-color" ? "stop-opacity" : m.Groups[1].Value + "-opacity")}='{m.Groups[5].Value}'");
        File.WriteAllText(path, $"<svg xmlns='http://www.w3.org/2000/svg' width='{w}' height='{h}' viewBox='0 0 {w} {h}'>{body}</svg>");
        return path;
    }

    static string Compass(double deg) => L.Compass(deg);

    void BuildWeatherView()
    {
        const int Left = 96;     // symmetric horizontal margin on the full-screen weather view
        if (weatherView != null) { stage.Remove(weatherView); weatherView.Dispose(); }
        try { var old = Path.Combine(Application.Current.DirectoryInfo.Data, "wx"); if (Directory.Exists(old)) foreach (var f in Directory.GetFiles(old)) File.Delete(f); } catch { }
        weatherView = new View { Size2D = new Size2D(ScreenW, ScreenH), BackgroundColor = Bg };
        stage.Add(weatherView);
        var dim = new Color(1, 1, 1, 0.7f);
        string Hm(DateTime d) => prefs.Clock12 ? d.ToString("h:mm tt", L.Culture) : d.ToString("HH:mm");
        try
        {
            using var doc = JsonDocument.Parse(weatherJson ?? "{}");
            var wx = doc.RootElement;
            var cur = wx.GetProperty("current");
            int code = cur.GetProperty("weather_code").GetInt32();
            bool day = !cur.TryGetProperty("is_day", out var dd) || dd.GetInt32() == 1;
            string kind = Kind(code);
            // Sky gradient: daytime blue or night navy, desaturated under clouds and rain.
            var (from, to) = !day ? (kind == "clear" || kind == "partly" ? ("#070B22", "#26305E") : ("#0D1020", "#2A3046"))
                : kind == "clear" ? ("#2F6FB5", "#86B9E6") : kind == "partly" ? ("#3C6A9E", "#93AFCB") : kind == "rain" || kind == "storm" ? ("#2A3546", "#56657C") : ("#4A5A70", "#8A98AA");
            weatherView.Add(new View { Size2D = new Size2D(ScreenW, ScreenH), Background = Gradient(from, to, 0) });

            var D = wx.GetProperty("daily");
            List<double> Dn(string n) => D.GetProperty(n).EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() : 0).ToList();
            var dmax = Dn("temperature_2m_max"); var dmin = Dn("temperature_2m_min"); var dpp = Dn("precipitation_probability_max");
            var dcode = D.GetProperty("weather_code").EnumerateArray().Select(x => x.GetInt32()).ToList();
            var days = D.GetProperty("time").EnumerateArray().Select(x => DateTime.Parse(x.GetString())).ToList();

            // Centered header: city, large temperature, condition, and daily high/low.
            void C(string t, int y, int h, float size, Color col, string fam, string w) { var l = Label(t, 0, y, ScreenW, h, size, col, fam, w); l.HorizontalAlignment = HorizontalAlignment.Center; l.Ellipsis = false; weatherView.Add(l); }
            C(prefs.City, 40, 56, 44, Text, UiFont, "medium");
            C((int)Math.Round(cur.GetProperty("temperature_2m").GetDouble()) + "°", 80, 180, 150, Text, "Inter Display", "light");
            C(Cap(WeatherWord(code)), 246, 40, 30, Text, UiFont, "medium");
            C(L.HighLowLine((int)Math.Round(dmax[0]), (int)Math.Round(dmin[0])), 286, 40, 26, Text, UiFont, "medium");

            // Hourly card (top right): summary line and the next 10 hours.
            var H = wx.GetProperty("hourly");
            var hours = H.GetProperty("time").EnumerateArray().Select(x => DateTime.Parse(x.GetString())).ToList();
            List<double> Hn(string n) => H.GetProperty(n).EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() : 0).ToList();
            var ht = Hn("temperature_2m"); var hp = Hn("precipitation_probability"); var hv = Hn("visibility");
            var hc = H.GetProperty("weather_code").EnumerateArray().Select(x => x.GetInt32()).ToList();
            int now = Math.Max(0, hours.FindLastIndex(h => h <= DateTime.Now));
            int rainAt = Enumerable.Range(now, Math.Min(12, hours.Count - now)).FirstOrDefault(i => hp[i] >= 50, -1);
            double wind = cur.GetProperty("wind_speed_10m").GetDouble();
            string unitW = prefs.Fahrenheit ? "mph" : "km/h";
            string summary = L.HourlySummary(rainAt >= 0 ? Hm(hours[rainAt]) : null, (int)Math.Round(wind), unitW);
            int cx = Left + 540 + 24, cw = ScreenW - Left - cx;
            var hcard = Glass(weatherView, cx, 350, cw, 220, null);
            hcard.Add(Label(summary, 22, 14, cw - 44, 34, 22, Text, UiFont, "medium"));
            hcard.Add(new View { Position2D = new Position2D(22, 56), Size2D = new Size2D(cw - 44, 1), BackgroundColor = new Color(1, 1, 1, 0.15f) });
            int colW = (cw - 44) / 10;
            for (int n = 0; n < 10 && now + n < hours.Count; n++)
            {
                int i = now + n, x = 22 + n * colW;
                var hl = Label(n == 0 ? L.NowLabel : (prefs.Clock12 ? hours[i].ToString("h tt", L.Culture) : hours[i].ToString("HH")), x, 66, colW, 30, 22, Text, UiFont, "semiBold"); hl.HorizontalAlignment = HorizontalAlignment.Center; hcard.Add(hl);
                hcard.Add(new ImageView { ResourceUrl = root + "icons/weather/" + Kind(hc[i]) + ".svg", Position2D = new Position2D(x + colW / 2 - 22, 102), Size2D = new Size2D(44, 44) });
                if (hp[i] >= 20) { var pl = Label((int)hp[i] + "%", x, 144, colW, 26, 18, Hex("#8EC5FF"), UiFont, "semiBold"); pl.HorizontalAlignment = HorizontalAlignment.Center; pl.Ellipsis = false; hcard.Add(pl); }
                var tl = Label((int)Math.Round(ht[i]) + "°", x, 170, colW, 34, 26, Text, UiFont, "semiBold"); tl.HorizontalAlignment = HorizontalAlignment.Center; hcard.Add(tl);
            }

            // 7-day forecast card (left): day, condition icon with precipitation probability, min, range bar, max.
            var dcard = Glass(weatherView, Left, 350, 540, 650, L.Forecast7Days);
            double lo = dmin.Min(), hi = Math.Max(lo + 1, dmax.Max());
            for (int i = 0; i < days.Count && i < 7; i++)
            {
                int y = 56 + i * 84;
                if (i > 0) dcard.Add(new View { Position2D = new Position2D(22, y - 2), Size2D = new Size2D(496, 1), BackgroundColor = new Color(1, 1, 1, 0.12f) });
                dcard.Add(Label(i == 0 ? L.TodayLabel : Cap(days[i].ToString("ddd", L.Culture).TrimEnd('.')), 22, y, 90, 82, 26, Text, UiFont, "semiBold"));
                dcard.Add(new ImageView { ResourceUrl = root + "icons/weather/" + Kind(dcode[i]) + ".svg", Position2D = new Position2D(112, y + (dpp[i] >= 20 ? 10 : 20)), Size2D = new Size2D(42, 42) });
                if (dpp[i] >= 20) { var pl = Label((int)dpp[i] + "%", 100, y + 52, 66, 24, 17, Hex("#8EC5FF"), UiFont, "semiBold"); pl.HorizontalAlignment = HorizontalAlignment.Center; dcard.Add(pl); }
                var mnl = Label((int)Math.Round(dmin[i]) + "°", 172, y, 60, 82, 24, dim, UiFont, "medium"); mnl.HorizontalAlignment = HorizontalAlignment.End; dcard.Add(mnl);
                int bx = 246, bw = 200;
                dcard.Add(new View { Position2D = new Position2D(bx, y + 38), Size2D = new Size2D(bw, 6), CornerRadius = new Vector4(3, 3, 3, 3), BackgroundColor = new Color(0, 0, 0, 0.2f) });
                int a = bx + (int)(bw * (dmin[i] - lo) / (hi - lo)), b = bx + (int)(bw * (dmax[i] - lo) / (hi - lo));
                var bar = new View { Position2D = new Position2D(a, y + 38), Size2D = new Size2D(Math.Max(10, b - a), 6) };
                bar.Background = Gradient("#7FD3A6", "#FFB347", 3);
                dcard.Add(bar);
                var mxl = Label((int)Math.Round(dmax[i]) + "°", 452, y, 66, 82, 24, Text, UiFont, "semiBold"); mxl.HorizontalAlignment = HorizontalAlignment.End; dcard.Add(mxl);
            }

            // Metric tiles (2 rows of 4) below the hourly card.
            int tw = (cw - 3 * 20) / 4, th = 200;
            View Tile(int col, int row, string title) => Glass(weatherView, cx + col * (tw + 20), 590 + row * (th + 10), tw, th, title);
            void Big(View t, string v, string sub, float size = 46) { var bl = Label(v, 22, 50, tw - 44, 60, size, Text, UiFont, "medium"); bl.Ellipsis = false; t.Add(bl); var sl = Label(sub, 22, 116, tw - 44, 70, 20, dim); sl.MultiLine = true; sl.VerticalAlignment = VerticalAlignment.Top; t.Add(sl); }
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string F(double v) => v.ToString("0.##", inv);
            int gw = tw - 44;

            // UV Index tile with color scale and peak marker.
            double uv = Dn("uv_index_max")[0];
            var tuv = Tile(0, 0, L.UvIndexTitle);
            Big(tuv, ((int)Math.Round(uv)).ToString(), L.UvLevel(uv));
            double ux = 6 + (gw - 12) * Math.Min(1, uv / 11);
            tuv.Add(new ImageView { ResourceUrl = Svg("uv", gw, 16, $"<defs><linearGradient id='g'><stop offset='0' stop-color='#4ADE80'/><stop offset='.35' stop-color='#FACC15'/><stop offset='.6' stop-color='#FB923C'/><stop offset='.8' stop-color='#EF4444'/><stop offset='1' stop-color='#A855F7'/></linearGradient></defs><rect x='0' y='5' width='{gw}' height='6' rx='3' fill='url(#g)'/><circle cx='{F(ux)}' cy='8' r='7' fill='white' stroke='rgba(0,0,0,.35)' stroke-width='2'/>"), Position2D = new Position2D(22, 168), Size2D = new Size2D(gw, 16) });

            // Sunrise / Sunset arc with current solar position.
            var sr = DateTime.Parse(D.GetProperty("sunrise")[0].GetString()); var ss = DateTime.Parse(D.GetProperty("sunset")[0].GetString());
            bool up = DateTime.Now > sr && DateTime.Now < ss;
            var tsun = Tile(1, 0, up ? L.SunsetTitle : L.SunriseTitle);
            var sv = Label(Hm(up ? ss : sr), 22, 48, gw, 56, 40, Text, UiFont, "medium"); sv.Ellipsis = false; tsun.Add(sv);
            double fr = Math.Clamp((DateTime.Now - sr).TotalMinutes / Math.Max(1, (ss - sr).TotalMinutes), 0, 1);
            double sxp = 8 + (gw - 16) * fr, syp = 58 - 46 * Math.Sin(Math.PI * fr);
            tsun.Add(new ImageView { ResourceUrl = Svg("sun", gw, 66, $"<path d='M8 58 Q {F(gw / 2.0)} -34 {gw - 8} 58' fill='none' stroke='rgba(255,255,255,.35)' stroke-width='2' stroke-dasharray='4 5'/><line x1='0' y1='58' x2='{gw}' y2='58' stroke='rgba(255,255,255,.25)' stroke-width='1.5'/>" + (up ? $"<circle cx='{F(sxp)}' cy='{F(syp)}' r='8' fill='#FFD36E'/>" : "")), Position2D = new Position2D(22, 100), Size2D = new Size2D(gw, 66) });
            var srl = Label((up ? L.SunriseTitle + " " + Hm(sr) : L.SunsetTitle + " " + Hm(ss)), 22, 166, gw, 26, 18, dim); srl.Ellipsis = false; tsun.Add(srl);

            // Wind speed & directional compass dial.
            double wdir = cur.GetProperty("wind_direction_10m").GetDouble();
            var twd = Tile(2, 0, L.WindTitle);
            var wl = Label(((int)Math.Round(wind)).ToString(), 22, 50, 120, 60, 46, Text, UiFont, "medium"); twd.Add(wl);
            twd.Add(Label(unitW, 22, 108, 120, 28, 20, dim));
            twd.Add(Label(L.FromDirection(Compass(wdir)), 22, 140, 130, 50, 20, dim));
            string ticks = string.Concat(Enumerable.Range(0, 24).Select(k => { double a = k * 15 * Math.PI / 180; return $"<line x1='{F(55 + 44 * Math.Sin(a))}' y1='{F(55 - 44 * Math.Cos(a))}' x2='{F(55 + 50 * Math.Sin(a))}' y2='{F(55 - 50 * Math.Cos(a))}' stroke='rgba(255,255,255,{(k % 6 == 0 ? ".6" : ".25")})' stroke-width='2'/>"; }));
            twd.Add(new ImageView { ResourceUrl = Svg("wind", 110, 110, ticks + "<text x='55' y='22' fill='white' font-size='13' font-family='sans-serif' text-anchor='middle'>N</text>" +
                $"<g transform='rotate({F(wdir + 180)} 55 55)'><line x1='55' y1='86' x2='55' y2='30' stroke='white' stroke-width='3' stroke-linecap='round'/><path d='M55 22 L62 36 L48 36 Z' fill='white'/><circle cx='55' cy='86' r='5' fill='none' stroke='white' stroke-width='2.5'/></g>"), Position2D = new Position2D(tw - 128, 62), Size2D = new Size2D(110, 110) });

            // Moon phase computed astronomically from current UTC date.
            double synodic = 29.530588853, age = ((DateTime.UtcNow - new DateTime(2000, 1, 6, 18, 14, 0, DateTimeKind.Utc)).TotalDays % synodic + synodic) % synodic, f = age / synodic;
            int illum = (int)Math.Round((1 - Math.Cos(2 * Math.PI * f)) / 2 * 100);
            string phase = L.MoonPhase(f);
            bool waxing = f < 0.5; double rx = 40 * Math.Abs(Math.Cos(2 * Math.PI * f));
            int s1 = waxing ? 1 : 0, s2 = waxing ? (f < 0.25 ? 0 : 1) : (f < 0.75 ? 1 : 0);
            var tm = Tile(3, 0, L.MoonTitle);
            string craters = "<circle cx='40' cy='38' r='8' fill='rgba(120,110,90,.10)'/><circle cx='60' cy='60' r='10' fill='rgba(120,110,90,.08)'/><circle cx='46' cy='66' r='5' fill='rgba(120,110,90,.08)'/>";
            tm.Add(new ImageView { ResourceUrl = Svg("moon", 100, 100,
                "<defs><radialGradient id='lit' cx='.4' cy='.38' r='.7'><stop offset='0' stop-color='#FFFDF3'/><stop offset='1' stop-color='#CFCBBE'/></radialGradient><radialGradient id='glow' r='.5'><stop offset='.7' stop-color='rgba(255,250,230,.25)'/><stop offset='1' stop-color='rgba(255,250,230,0)'/></radialGradient></defs>" +
                "<circle cx='50' cy='50' r='50' fill='url(#glow)'/><circle cx='50' cy='50' r='40' fill='#3A3F52'/>" +
                (illum < 2 ? "" : $"<path d='M50 10 A40 40 0 0 {s1} 50 90 A{F(rx)} 40 0 0 {s2} 50 10 Z' fill='url(#lit)'/>") + craters), Position2D = new Position2D(tw - 116, 12), Size2D = new Size2D(96, 96) });
            var pn = Label(phase, 22, 112, gw, 36, 26, Text, UiFont, "medium"); pn.Ellipsis = false; tm.Add(pn);
            var il = Label(L.Illumination(illum), 22, 152, gw, 30, 20, dim); il.Ellipsis = false; tm.Add(il);

            double feel = cur.GetProperty("apparent_temperature").GetDouble(), t0 = cur.GetProperty("temperature_2m").GetDouble();
            Big(Tile(0, 1, L.FeelsLikeTitle), (int)Math.Round(feel) + "°", L.FeelsLikeDesc(feel, t0));
            Big(Tile(1, 1, L.HumidityTitle), (int)cur.GetProperty("relative_humidity_2m").GetDouble() + "%", L.HumidityDesc);
            Big(Tile(2, 1, L.RainTitle), Math.Round(Dn("precipitation_sum")[0], 1) + " mm", L.RainDesc((int)dpp[0]));
            double pr = cur.GetProperty("pressure_msl").GetDouble();
            var tp = Tile(3, 1, L.PressureTitle);
            double pa = Math.Clamp((pr - 960) / 100, 0, 1), ang = (-135 + 270 * pa) * Math.PI / 180;
            string gticks = string.Concat(Enumerable.Range(0, 37).Select(k2 => { double a = (-135 + k2 * 7.5) * Math.PI / 180; return $"<line x1='{F(70 + 54 * Math.Sin(a))}' y1='{F(70 - 54 * Math.Cos(a))}' x2='{F(70 + 62 * Math.Sin(a))}' y2='{F(70 - 62 * Math.Cos(a))}' stroke='rgba(255,255,255,{(k2 % 6 == 0 ? ".55" : ".22")})' stroke-width='2.5' stroke-linecap='round'/>"; }));
            tp.Add(new ImageView { ResourceUrl = Svg("press", 140, 140, gticks + $"<line x1='{F(70 + 50 * Math.Sin(ang))}' y1='{F(70 - 50 * Math.Cos(ang))}' x2='{F(70 + 64 * Math.Sin(ang))}' y2='{F(70 - 64 * Math.Cos(ang))}' stroke='white' stroke-width='5' stroke-linecap='round'/>"), Position2D = new Position2D((tw - 140) / 2, 44), Size2D = new Size2D(140, 140) });
            var pv = Label(Math.Round(pr).ToString("N0", L.Culture), 0, 88, tw, 40, 28, Text, UiFont, "semiBold"); pv.HorizontalAlignment = HorizontalAlignment.Center; pv.Ellipsis = false; tp.Add(pv);
            var pu = Label("hPa", 0, 126, tw, 24, 18, dim); pu.HorizontalAlignment = HorizontalAlignment.Center; tp.Add(pu);
            var plo = Label(L.LowLabel, 30, 168, 80, 24, 17, dim); tp.Add(plo);
            var phi = Label(L.HighLabel, tw - 110, 168, 80, 24, 17, dim); phi.HorizontalAlignment = HorizontalAlignment.End; tp.Add(phi);
        }
        catch (Exception ex)
        {
            weatherView.Add(Label(L.NoWeatherDataYet, Left, 200, 1400, 80, 56, Text, DisplayFont, "bold"));
            weatherView.Add(Label(L.CheckInternetPeriod, Left, 290, 1400, 40, 28, Muted));
            Log("weather-view-error", new { ex.Message, ex.StackTrace });
        }
        // Keybinding hints in the top left and top right corners.
        void Hint(string key, string text, bool right)
        {
            var row = new View();
            int kw = key.Length > 2 ? 72 : 52;
            var badge = new View { Position2D = new Position2D(0, 12), Size2D = new Size2D(kw, 36), CornerRadius = new Vector4(8, 8, 8, 8), BackgroundColor = new Color(1, 1, 1, 0.92f) };
            var kl = Label(key, 0, 0, kw, 36, 18, Bg, UiFont, "bold"); kl.HorizontalAlignment = HorizontalAlignment.Center; badge.Add(kl);
            var tl = Label(text, kw + 14, 0, 360, 60, 24, Text, UiFont, "medium");
            int total = kw + 14 + (int)tl.NaturalSize.Width + 4;
            row.Add(badge); row.Add(tl);
            row.Size2D = new Size2D(total, 60);
            row.Position2D = new Position2D(right ? ScreenW - Left - total : Left, 40);
            weatherView.Add(row);
        }
        Hint(L.BackKeyLabel, L.GoToHomeHint, false);
        Hint("OK", L.CityAndUnitHint, true);
        weatherView.RaiseToTop();
    }

    List<SetRow> WeatherOptions() => WeatherRows().Where(r => r.Label == L.City || r.Label == L.Unit).ToList();
    bool panelFromWeather;

    static bool Installed(string id)
    {
        try { using (var info = ApplicationManager.GetInstalledApplication(id)) return info != null; } catch { return false; }
    }

    // Each ApplicationManager lookup costs ~280 ms on this TV, and the apps row used to ask for all 14 at start-up (about
    // 4 s of the cold start). The answers are cached on disk; the row is built from the cache and a background check
    // (a few seconds later) rebuilds it only if an app was installed or removed.
    static HashSet<string> installedSet;      // known app ids that were installed at the last check; null = never checked
    static string InstalledCacheFile => Path.Combine(Application.Current.DirectoryInfo.Data, "installed.json");

    static bool InstalledFast(string id)
    {
        if (installedSet == null)
        {
            try { if (File.Exists(InstalledCacheFile)) installedSet = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(InstalledCacheFile)).ToHashSet(); } catch { }
        }
        return installedSet != null ? installedSet.Contains(id) : Installed(id);
    }

    // For ids that may not be in the cache (e.g. the previously open app): the cache can only say yes.
    static bool InstalledQuick(string id) => (installedSet != null && installedSet.Contains(id)) || Installed(id);

    void RefreshInstalledInBackground()
    {
        var t = Keep(new Timer(4000));
        t.Tick += (o, e) =>
        {
            Drop(t);
            var ids = knownApps.Keys.ToList();
            var job = Task.Run(() => ids.Where(Installed).ToHashSet());
            var poll = Keep(new Timer(250));
            poll.Tick += (o2, e2) =>
            {
                if (!job.IsCompleted) return true;
                Drop(poll);
                if (job.IsFaulted) return false;
                var fresh = job.Result;
                bool hadCache = installedSet != null;
                bool changed = !hadCache || !installedSet.SetEquals(fresh);
                if (changed)
                {
                    installedSet = fresh;
                    try { LauncherLogic.WriteJsonAtomic(InstalledCacheFile, JsonSerializer.Serialize(fresh.ToList())); } catch (Exception ex) { Log("installed-cache-save-error", new { ex.Message }); }
                    Log("installed-changed", new { n = fresh.Count, rebuild = hadCache });
                    if (hadCache) RebuildAppsRow();      // the row was built from stale data
                }
                return false;
            };
            poll.Start();
            return false;
        };
        t.Start();
    }

    static Color Hex(string h)
    {
        int n = Convert.ToInt32(h.TrimStart('#'), 16);
        return new Color(((n >> 16) & 255) / 255f, ((n >> 8) & 255) / 255f, (n & 255) / 255f, 1);
    }

    Row NewRow(string title)
    {
        var r = new Row { Title = title };
        r.Holder = new View { Size2D = new Size2D(ScreenW, 300) };
        r.TitleLbl = Label(title, Left, 0, 900, 40, 28, Muted, UiFont, "semiBold");
        r.Holder.Add(r.TitleLbl);
        r.Track = new View { Position2D = new Position2D(0, 74), Size2D = new Size2D(ScreenW, 240) };
        r.Holder.Add(r.Track);
        rowsLayer.Add(r.Holder);
        rows.Add(r);
        return r;
    }

    void Layout()
    {
        int y = 0;
        foreach (var r in rows) { r.Y = y; r.Holder.Position2D = new Position2D(0, y); y += r.H > 0 ? r.H : 300; }
    }

}
