using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

public class HomeReturnExtraTests
{
    const string V = "org.tizen.tv-viewer";

    // Same inputs, only useLegacy flips: legacy mode trusts the guesses, strict mode only the certain signs.
    [Theory]
    [InlineData(false, false, null, null, null, 0, false, false)]   // nothing: both modes say no
    [InlineData(true, false, V, null, null, 5, true, false)]        // acPrevApp guess: legacy yes, strict no
    [InlineData(true, false, null, V, null, 5, true, false)]        // continue card guess
    [InlineData(true, false, null, null, V, 5, true, false)]        // lastLaunched viewer, source not antenna
    [InlineData(true, false, null, null, V, 0, true, true)]         // lastLaunched viewer on antenna: certain in both
    [InlineData(false, true, V, V, V, 0, true, true)]               // wasInViewer: certain in both
    public void LegacyOnOff_SameInputs(bool wasPaused, bool wasInViewer, string acPrev, string cont, string last, int source, bool legacyExpected, bool strictExpected)
    {
        var on = LauncherLogic.DecideHomeReturn(false, false, false, false, source, wasPaused, wasInViewer, acPrev, cont, last, true);
        var off = LauncherLogic.DecideHomeReturn(false, false, false, false, source, wasPaused, wasInViewer, acPrev, cont, last, false);
        Assert.Equal(legacyExpected, on.FromViewer);
        Assert.Equal(strictExpected, off.FromViewer);
    }

    [Fact]
    public void Source13_BlocksEvenCertainSigns_InBothModes()
    {
        foreach (var legacy in new[] { true, false })
        {
            var r = LauncherLogic.DecideHomeReturn(false, false, false, false, 13, true, true, V, V, V, legacy);
            Assert.False(r.FromViewer); Assert.False(r.Basis);
        }
    }

    [Fact]
    public void Source12And14_AreNotBlocked()
    {
        Assert.True(LauncherLogic.DecideHomeReturn(false, false, false, false, 14, false, true, null, null, null, false).FromViewer);
        Assert.True(LauncherLogic.DecideHomeReturn(false, false, false, false, 12, false, true, null, null, null, false).FromViewer);
    }

    [Fact]
    public void SignIsNull_WhenNotLegacy_EvenIfStrictFlagIsOn()
        => Assert.Null(LauncherLogic.DecideHomeReturn(true, false, false, false, 0, true, true, V, V, V, false).Sign);
}

public class UsageClockWeatherBarTests
{
    [Fact]
    public void RecordUse_NewApp_StartsAtOne()
    {
        var s = new Dictionary<string, double>();
        LauncherLogic.RecordUse(s, "a");
        Assert.Equal(1.0, s["a"], 10);
    }

    [Fact]
    public void RecordUse_DecaysOthersAndAddsOne()
    {
        var s = new Dictionary<string, double> { ["a"] = 10, ["b"] = 2 };
        LauncherLogic.RecordUse(s, "a");
        Assert.Equal(10 * 0.97 + 1, s["a"], 10);
        Assert.Equal(2 * 0.97, s["b"], 10);
    }

    [Fact]
    public void RecordUse_RepeatedOpensConvergeBelowCeiling()
    {
        var s = new Dictionary<string, double>();
        for (int i = 0; i < 2000; i++) LauncherLogic.RecordUse(s, "a");
        Assert.InRange(s["a"], 33.0, 1 / 0.03 + 0.01);     // fixed point of x = 0.97x + 1
    }

    [Fact]
    public void RecordUse_RankingFollowsRecency()
    {
        var s = new Dictionary<string, double>();
        for (int i = 0; i < 5; i++) LauncherLogic.RecordUse(s, "old");
        for (int i = 0; i < 5; i++) LauncherLogic.RecordUse(s, "new");
        Assert.True(s["new"] > s["old"]);
    }

    [Theory]
    [InlineData(0, 5, false, false, "00:05")]
    [InlineData(15, 30, false, true, "15:30")]
    [InlineData(0, 5, true, false, "12:05 AM")]
    [InlineData(12, 0, true, false, "12:00 PM")]
    [InlineData(13, 45, true, false, "1:45 PM")]
    [InlineData(9, 5, true, false, "9:05 AM")]
    [InlineData(0, 5, true, true, "12:05 a. m.")]
    [InlineData(13, 45, true, true, "1:45 p. m.")]
    public void FormatClock(int hour, int minute, bool clock12, bool spanish, string expected)
    {
        var t = new DateTime(2026, 11, 13, hour, minute, 0);
        Assert.Equal(expected, LauncherLogic.FormatClock(t, clock12, spanish));
    }

    [Theory]
    [InlineData(0, "clear", "despejado")]
    [InlineData(1, "clear", "despejado")]
    [InlineData(2, "cloudy", "nublado")]
    [InlineData(3, "cloudy", "nublado")]
    [InlineData(45, "fog", "niebla")]
    [InlineData(48, "fog", "niebla")]
    [InlineData(51, "drizzle", "llovizna")]
    [InlineData(57, "drizzle", "llovizna")]
    [InlineData(61, "rain", "lluvia")]
    [InlineData(67, "rain", "lluvia")]
    [InlineData(71, "snow", "nieve")]
    [InlineData(77, "snow", "nieve")]
    [InlineData(80, "showers", "chubascos")]
    [InlineData(84, "showers", "chubascos")]
    [InlineData(85, "snow", "nieve")]
    [InlineData(86, "snow", "nieve")]
    [InlineData(95, "thunderstorm", "tormenta")]
    [InlineData(99, "thunderstorm", "tormenta")]
    public void WeatherWord_BoundariesInBothLanguages(int code, string en, string es)
    {
        Assert.Equal(en, LauncherLogic.WeatherWord(code, false));
        Assert.Equal(es, LauncherLogic.WeatherWord(code, true));
    }

    [Theory]
    [InlineData(0, 100, 10, "□□□□□□□□□□")]
    [InlineData(100, 100, 10, "■■■■■■■■■■")]
    [InlineData(50, 100, 10, "■■■■■□□□□□")]
    [InlineData(150, 100, 10, "■■■■■■■■■■")]      // clamped high
    [InlineData(-20, 100, 10, "□□□□□□□□□□")]      // clamped low
    [InlineData(5, 0, 10, "□□□□□□□□□□")]          // max <= 0 falls back to 100; 5% of 10 = 0.5 rounds to 0 (banker's rounding)
    public void RenderBar(int val, int max, int width, string expected)
    {
        Assert.Equal(expected, LauncherLogic.RenderBar(val, max, width));
    }

    [Fact]
    public void RenderBar_CustomWidth() => Assert.Equal("■■□□", LauncherLogic.RenderBar(50, 100, 4));
}

public class LiveShelfTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "tvs-live-" + Guid.NewGuid().ToString("N"));
    public LiveShelfTests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    sealed class Fake : HttpMessageHandler
    {
        public readonly List<string> Urls = new List<string>();
        public Func<string, string> Reply;      // null result = network failure
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.RequestUri.ToString());
            var body = Reply(request.RequestUri.ToString());
            if (body == null) throw new HttpRequestException("offline");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    const string Movies = @"{""metas"":[
        {""name"":""A"",""imdb_id"":""tt1"",""background"":""http://bg/a.jpg"",""imdbRating"":""8.1"",""year"":""2020"",""genre"":[""Drama"",""Crime"",""Thriller""]},
        {""name"":""B"",""id"":""tt2"",""releaseInfo"":""2019""},
        {""name"":""NoArt""},
        {""name"":""D"",""imdb_id"":""tt4"",""background"":""http://bg/d.jpg""}]}";

    const string Music = @"{""feed"":{""results"":[
        {""name"":""Album1"",""artistName"":""Art1"",""artworkUrl100"":""http://x/100x100bb.jpg""},
        {""name"":""NoArt"",""artistName"":""Z"",""artworkUrl100"":""""},
        {""name"":""Album2"",""artistName"":""Art2"",""artworkUrl100"":""http://y/100x100bb.jpg""}]}}";

    [Theory]
    [InlineData("es-CO", "co")]
    [InlineData("en-US", "us")]
    [InlineData("pt-BR", "br")]
    [InlineData("en", "us")]
    [InlineData("", "us")]
    [InlineData(null, "us")]
    [InlineData("zh-Hans-CN", "us")]      // second part is a script, not a 2-letter region
    public void Region(string culture, string expected) => Assert.Equal(expected, LiveShelf.Region(culture));

    [Fact]
    public async Task Movies_ParsedWithRatingYearGenres_AndFallbackArt_AndSkips()
    {
        var h = new Fake { Reply = u => Movies };
        var list = await LiveShelf.Get(new HttpClient(h), dir, "movie", "en-US");
        Assert.Equal(new[] { "A", "B", "D" }, list.Select(e => e.Title));
        Assert.Equal("★ 8.1  ·  2020  ·  Drama  ·  Crime", list[0].Sub);        // only 2 genres
        Assert.Equal("http://bg/a.jpg", list[0].Image);
        Assert.Equal("https://images.metahub.space/background/medium/tt2/img", list[1].Image);
        Assert.Equal("2019", list[1].Sub);
        Assert.Equal("", list[2].Sub);
    }

    [Fact]
    public async Task Movies_RespectMax()
    {
        var h = new Fake { Reply = u => Movies };
        Assert.Equal(2, (await LiveShelf.Get(new HttpClient(h), dir, "movie", "en-US", 2)).Count);
    }

    [Fact]
    public async Task Music_UsesRegionFeed_AndUpscalesArtwork_AndSkipsEmptyArt()
    {
        var h = new Fake { Reply = u => Music };
        var list = await LiveShelf.Get(new HttpClient(h), dir, "music", "es-CO");
        Assert.Contains("/api/v2/co/music/", h.Urls[0]);
        Assert.Equal(new[] { "Album1", "Album2" }, list.Select(e => e.Title));
        Assert.Equal("http://x/1200x1200bb.jpg", list[0].Image);
        Assert.Equal("Art1", list[0].Sub);
    }

    [Fact]
    public async Task Music_RegionWithoutFeed_FallsBackToUs()
    {
        var h = new Fake { Reply = u => u.Contains("/co/") ? null : Music };
        var logs = new List<string>();
        var list = await LiveShelf.Get(new HttpClient(h), dir, "music", "es-CO", 12, (n, d) => logs.Add(n));
        Assert.Equal(2, list.Count);
        Assert.Contains(h.Urls, u => u.Contains("/us/music/"));
        Assert.Contains("liveshelf-fetch-error", logs);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"metas\":\"x\"}")]
    public async Task UnexpectedShape_ReturnsEmpty_NoThrow(string json)
    {
        var h = new Fake { Reply = u => json };
        var list = await LiveShelf.Get(new HttpClient(h), dir, "movie", "en-US");
        Assert.Empty(list);
    }

    [Fact]
    public async Task FreshCache_AvoidsNetwork()
    {
        var first = new Fake { Reply = u => Movies };
        await LiveShelf.Get(new HttpClient(first), dir, "movie", "en-US");
        var second = new Fake { Reply = u => null };
        var list = await LiveShelf.Get(new HttpClient(second), dir, "movie", "en-US");
        Assert.Empty(second.Urls);
        Assert.Equal(3, list.Count);
    }

    [Fact]
    public async Task StaleCache_RefetchesAndWrites_NoTmpLeft()
    {
        var file = Path.Combine(dir, "live-movie.json");
        File.WriteAllText(file, "{\"metas\":[]}");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(-7));
        var h = new Fake { Reply = u => Movies };
        var list = await LiveShelf.Get(new HttpClient(h), dir, "movie", "en-US");
        Assert.Single(h.Urls);
        Assert.Equal(3, list.Count);
        Assert.Equal(Movies, File.ReadAllText(file));
        Assert.False(File.Exists(file + ".tmp"));
    }

    [Fact]
    public async Task StaleCache_Offline_UsesLastAnswer_AndLogs()
    {
        var file = Path.Combine(dir, "live-movie.json");
        File.WriteAllText(file, Movies);
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-3));
        var logs = new List<string>();
        var list = await LiveShelf.Get(new HttpClient(new Fake { Reply = u => null }), dir, "movie", "en-US", 12, (n, d) => logs.Add(n));
        Assert.Equal(3, list.Count);
        Assert.Contains("liveshelf-fetch-error", logs);
    }

    [Fact]
    public async Task Offline_NoCache_ReturnsEmpty()
        => Assert.Empty(await LiveShelf.Get(new HttpClient(new Fake { Reply = u => null }), dir, "series", "en-US"));
}
