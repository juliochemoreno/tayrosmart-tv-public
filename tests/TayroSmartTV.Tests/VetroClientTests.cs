using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

// Answers shaped like Vetro 0.7.6's, read from the UN50U8000F on 2026-12-17 (trimmed).
public class VetroParseTests
{
    internal const string MonitorJson = @"{""ts"":1,""memory"":{""totalBytes"":1643679744,""availableBytes"":548892672,""freeBytes"":32018432,
        ""swapTotalBytes"":1068126208,""swapFreeBytes"":800739328},""cpu"":{""percent"":null},
        ""telemetry"":{""soctemp_c"":81,""uptime_s"":2225.94},
        ""processes"":[
          {""pid"":97,""name"":""bgrecompd"",""rssBytes"":0,""kernel"":true},
          {""pid"":1262,""name"":""GIBBON_MAIN"",""appId"":""org.tizen.netflix-app"",""rssBytes"":92696576,""kernel"":false},
          {""pid"":1480,""name"":""home-mainhub"",""appId"":""com.samsung.tv.home.mainhub"",""rssBytes"":38662144,""kernel"":false},
          {""pid"":1500,""name"":""wrt-service"",""appId"":""com.samsung.tv.home.mainhub"",""rssBytes"":5242880,""kernel"":false},
          {""pid"":1600,""name"":""dlogutil"",""rssBytes"":1048576}]}";

    [Fact]
    public void Monitor_ReadsMemoryTemperatureAndApps()
    {
        var s = VetroParse.Monitor(MonitorJson);
        Assert.NotNull(s);
        Assert.Equal(523, s.AvailableMb);
        Assert.Equal(1567, s.TotalMb);
        Assert.Equal(255, s.SwapUsedMb);
        Assert.Equal(81, s.TempC);
        Assert.Equal(2225.94, s.UptimeSeconds, 2);
        // Kernel threads and processes without an app id are left out; one app's processes are summed; largest first.
        Assert.Equal(new[] { "org.tizen.netflix-app", "com.samsung.tv.home.mainhub" }, s.Apps.Select(a => a.AppId));
        Assert.Equal(88, s.Apps[0].RssMb);
        Assert.Equal(41, s.Apps[1].RssMb);
    }

    [Fact]
    public void Monitor_WithoutTelemetry_HasNoTemperature()
    {
        var s = VetroParse.Monitor(@"{""memory"":{""totalBytes"":1048576,""availableBytes"":524288}}");
        Assert.NotNull(s);
        Assert.Null(s.TempC);
        Assert.Empty(s.Apps);
        Assert.Equal(0, s.SwapUsedMb);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData(@"{""error"":""Pair this device first""}")]
    public void Monitor_UnexpectedAnswer_IsNull(string json) => Assert.Null(VetroParse.Monitor(json));

    [Fact]
    public void Performance_ReadsOnAndIdleMinutes()
    {
        var p = VetroParse.Performance(@"{""on"":true,""status"":""on"",""keepOpen"":[],""choices"":[],""closed"":8,""recent"":[],""busy"":false,""legacy"":[],""idleMinutes"":15,""lowIdleMinutes"":2,""lowMemoryMiB"":500}");
        Assert.True(p.On);
        Assert.Equal(15, p.IdleMinutes);
        Assert.False(VetroParse.Performance(@"{""on"":false}").On);
        Assert.Equal(0, VetroParse.Performance(@"{""on"":false}").IdleMinutes);
    }

    [Theory]
    [InlineData(@"{""error"":""Extra performance mode unreadable""}")]
    [InlineData(@"{""on"":""yes""}")]
    [InlineData(@"[]")]
    [InlineData(@"not json")]
    public void Performance_UnexpectedAnswer_IsNull(string json) => Assert.Null(VetroParse.Performance(json));

    [Fact]
    public void Privacy_CountsDomainsAndNeedsBothFlags()
    {
        var p = VetroParse.Privacy(@"{""enabled"":true,""domains"":[""a.com"",""b.com"",""c.com""],""applied"":true,""resolvers"":[]}");
        Assert.True(p.Active);
        Assert.Equal(3, p.Domains);
        Assert.False(VetroParse.Privacy(@"{""enabled"":true,""domains"":[],""applied"":false}").Active);
        Assert.Null(VetroParse.Privacy(@"{""enabled"":true}"));
    }

    [Fact]
    public void ShardTiles_OnlyAppsAShardTookOver()
    {
        var map = VetroParse.ShardTiles(@"{""entries"":[
            {""slug"":""youtube"",""appId"":""9Ur5IzDKqV.TizenYouTube"",""shard"":true},
            {""slug"":""netflix"",""appId"":""org.tizen.netflix-app"",""shard"":false},
            {""slug"":""Bad Slug"",""appId"":""x.y"",""shard"":true}],
            ""allApps"":[{""slug"":""other"",""appId"":""a.b"",""shard"":true},{""slug"":""none"",""shard"":true}]}");
        Assert.Equal(new[] { "9Ur5IzDKqV.TizenYouTube", "a.b" }, map.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal("youtube", map["9Ur5IzDKqV.TizenYouTube"]);
        Assert.Empty(VetroParse.ShardTiles(@"{""enabled"":false}"));
        Assert.Null(VetroParse.ShardTiles("not json"));
    }

    [Fact]
    public void YouTubeProxy_OnlyWhenUpAndReady()
    {
        Assert.Equal("192.168.0.10:8101", VetroParse.YouTubeProxy(@"{""setup"":""ready"",""proxy"":""up"",""proxyAddress"":""192.168.0.10:8101""}"));
        Assert.Null(VetroParse.YouTubeProxy(@"{""setup"":""ready"",""proxy"":""down"",""proxyAddress"":""192.168.0.10:8101""}"));
        Assert.Null(VetroParse.YouTubeProxy(@"{""setup"":""working"",""proxy"":""up"",""proxyAddress"":""192.168.0.10:8101""}"));
        Assert.Null(VetroParse.YouTubeProxy(@"{""setup"":""ready"",""proxy"":""up"",""proxyAddress"":""x --content=/tmp:1""}"));
        Assert.Null(VetroParse.YouTubeProxy("nope"));
    }

    [Fact]
    public void Accepted_OnlyWhenVetroSaysOk()
    {
        Assert.NotNull(VetroParse.Accepted(@"{""ok"":true}"));
        Assert.Null(VetroParse.Accepted(@"{""ok"":false,""error"":""No plugin tile with that name""}"));
        Assert.Null(VetroParse.Accepted("oops"));
    }

    [Fact]
    public void Inputs_KeepNamesAndSources()
    {
        var list = VetroParse.Inputs(@"{""inputs"":[
            {""slug"":""in-tv"",""label"":""TV"",""appId"":""source:0"",""source"":0},
            {""slug"":""in-hdmi2"",""label"":""HDMI 2 - PC"",""appId"":""source:14"",""source"":14},
            {""slug"":""in-usb"",""label"":""USB"",""appId"":""usb:com.samsung.tv.mycontents"",""source"":null},
            {""slug"":""broken"",""label"":"""",""appId"":""source:9""}]}");
        Assert.Equal(new[] { "TV", "HDMI 2 - PC", "USB" }, list.Select(i => i.Label));
        Assert.Equal(new int?[] { 0, 14, null }, list.Select(i => i.Source));
        Assert.Null(VetroParse.Inputs(@"{""enabled"":false}"));
    }

    [Theory]
    [InlineData(@"{""ok"":true,""verified"":true,""action"":""stop""}", true)]
    [InlineData(@"{""ok"":true}", true)]
    [InlineData(@"{""ok"":true,""verified"":false}", false)]
    [InlineData(@"{""ok"":false,""error"":""Not found""}", false)]
    [InlineData("oops", false)]
    public void ActionDone(string json, bool expected) => Assert.Equal(expected, VetroParse.ActionDone(json));

    // Answers as Vetro 0.7.6 gave them on a UN50U8000F (2026-12-18), the debloat list cut to a few services.
    internal const string PrivacyJson = "{\"hbbtv\":{\"dataService\":19,\"off\":true,\"appRunning\":false},\"doNotTrack\":0,\"acr\":{\"recognitionStatus\":0,\"reset\":0},\"adId\":{\"psidPresent\":true},\"tvPlusConsent\":false,\"agreementsAvailable\":false,\"agreements\":[],\"scope\":\"Read from the TV's settings.\"}";
    internal const string DebloatJson = "{\"services\":[" +
        "{\"package\":\"com.samsung.tv.coba.privacy_app\",\"app_id\":\"com.samsung.tv.coba.privacychoice\",\"disabled\":true,\"kind\":\"privacy\"}," +
        "{\"package\":\"adplatform\",\"app_id\":\"adplatform.ADPlayer\",\"disabled\":true,\"kind\":\"ads\"}," +
        "{\"package\":\"com.samsung.tv.ad-web-framework\",\"app_id\":\"com.samsung.tv.ad-web-framework\",\"disabled\":false,\"kind\":\"ads\"}," +
        "{\"package\":\"com.samsung.tv.iacr\",\"app_id\":\"com.samsung.tv.iacr\",\"disabled\":true,\"kind\":\"ads\"}," +
        "{\"package\":\"com.samsung.tv.canalysis-service\",\"app_id\":\"com.samsung.tv.canalysis-service\",\"disabled\":true,\"kind\":\"ads\"}," +
        "{\"package\":\"com.samsung.tv.contents-recognition-dbmgr\",\"app_id\":\"com.samsung.tv.contents-recognition-dbmgr\",\"disabled\":false,\"kind\":\"ads\"}]}";

    [Fact]
    public void Monitor_SumsEachAppsCpu_AndReadsTheSampleInterval()
    {
        var s = VetroParse.Monitor(@"{""memory"":{""totalBytes"":1048576,""availableBytes"":524288},""intervalSeconds"":3.2,""processes"":[
            {""pid"":1,""appId"":""yt"",""rssBytes"":1048576,""cpuPercent"":30.4},
            {""pid"":2,""appId"":""yt"",""rssBytes"":1048576,""cpuPercent"":11.2},
            {""pid"":3,""appId"":""nf"",""rssBytes"":1048576,""cpuPercent"":null},
            {""pid"":4,""name"":""kworker"",""kernel"":true,""cpuPercent"":90}]}");
        Assert.Equal(3.2, s.IntervalSeconds);
        Assert.Equal(41.6, s.Apps.First(a => a.AppId == "yt").CpuPercent.Value, 3);
        Assert.Null(s.Apps.First(a => a.AppId == "nf").CpuPercent);      // no earlier sample of it yet
        Assert.Equal(2, s.Apps.Count);                                    // kernel threads stay out
    }

    [Fact]
    public void Monitor_WithoutAnEarlierSample_HasNoCpuOrInterval()
    {
        var s = VetroParse.Monitor(MonitorJson);
        Assert.Null(s.IntervalSeconds);
        Assert.All(s.Apps, a => Assert.Null(a.CpuPercent));
    }

    [Fact]
    public void TvPrivacy_ReadsHbbtvAdIdAndTvPlus()
    {
        var p = VetroParse.TvPrivacy(PrivacyJson);
        Assert.True(p.HbbtvOff);
        Assert.True(p.AdIdPresent);
        Assert.False(p.TvPlusConsent);
        Assert.False(p.ServicesKnown);
    }

    [Fact]
    public void TvPrivacy_UnknownValuesStayNull()
    {
        var p = VetroParse.TvPrivacy("{\"hbbtv\":{\"off\":null},\"adId\":{\"psidPresent\":null},\"tvPlusConsent\":null}");
        Assert.Null(p.HbbtvOff); Assert.Null(p.AdIdPresent); Assert.Null(p.TvPlusConsent);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nope")]
    [InlineData("[]")]
    [InlineData("{\"error\":\"busy\"}")]
    public void TvPrivacy_UnexpectedAnswer_IsNull(string json) => Assert.Null(VetroParse.TvPrivacy(json));

    [Fact]
    public void DebloatServices_CountsScreenRecognitionApartFromTheOtherServices()
    {
        var p = new VetroTvPrivacy();
        Assert.True(VetroParse.DebloatServices(DebloatJson, p));
        Assert.True(p.ServicesKnown);
        Assert.Equal(3, p.RecognitionTotal); Assert.Equal(2, p.RecognitionOff);     // iacr, canalysis, contents-recognition
        Assert.Equal(3, p.OtherTotal); Assert.Equal(2, p.OtherOff);
    }

    [Theory]
    [InlineData("com.samsung.tv.acr", true)]
    [InlineData("com.samsung.tv.acr-service-app", true)]
    [InlineData("com.samsung.tv.vision-data-recognition-service", true)]
    [InlineData("com.samsung.tv.nvision-analysis-dbmgr", true)]
    [InlineData("com.samsung.tv.acrobat", false)]
    [InlineData("adplatform", false)]
    public void DebloatServices_KnowsTheRecognitionServicesByName(string id, bool recognition)
    {
        var p = new VetroTvPrivacy();
        VetroParse.DebloatServices("{\"services\":[{\"package\":\"" + id + "\",\"app_id\":\"" + id + "\",\"disabled\":false}]}", p);
        Assert.Equal(recognition ? 1 : 0, p.RecognitionTotal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"error\":\"busy\"}")]
    [InlineData("{\"services\":{}}")]
    public void DebloatServices_UnexpectedAnswer_IsFalse(string json) => Assert.False(VetroParse.DebloatServices(json, new VetroTvPrivacy()));
}

public class VetroTextTests
{
    [Fact]
    public void HdmiInputs_LeaveOutAntennaAndUsb_KeepOwnerNames()
    {
        var list = VetroParse.Inputs(@"{""inputs"":[
            {""label"":""TV"",""appId"":""source:0"",""source"":0},
            {""label"":""HDMI 2 - PC"",""appId"":""source:14"",""source"":14},
            {""label"":""USB"",""appId"":""usb:com.samsung.tv.mycontents"",""source"":null},
            {""label"":""Odd"",""appId"":""app:org.x"",""source"":15}]}");
        var hdmi = VetroParse.HdmiInputs(list);
        Assert.Single(hdmi);
        Assert.Equal(("HDMI 2 - PC", "", 14), hdmi[0]);
        Assert.Empty(VetroParse.HdmiInputs(null));
    }

    [Fact]
    public void Texts_InBothLanguages()
    {
        var s = VetroParse.Monitor(VetroParseTests.MonitorJson);
        Assert.Equal("523 MB libres de 1567 MB", VetroParse.MemoryText(s, true));
        Assert.Equal("523 MB free of 1567 MB", VetroParse.MemoryText(s, false));
        Assert.Null(VetroParse.MemoryText(null, true));

        var skip = new HashSet<string> { "com.samsung.tv.home.mainhub" };
        Assert.Equal("netflix-app 88 MB", VetroParse.AppsText(s, skip, 3, true));
        Assert.Equal("netflix-app 88 MB · mainhub 41 MB", VetroParse.AppsText(s, null, 3, false));
        Assert.Equal("netflix-app 88 MB", VetroParse.AppsText(s, null, 1, true));
        Assert.Equal("Ninguna", VetroParse.AppsText(VetroParse.Monitor(@"{""memory"":{}}"), null, 3, true));

        var on = VetroParse.Privacy(@"{""enabled"":true,""applied"":true,""domains"":[""a"",""b""]}");
        Assert.Equal("Activa · 2 dominios bloqueados", VetroParse.PrivacyText(on, true));
        Assert.Equal("On · 2 domains blocked", VetroParse.PrivacyText(on, false));
        Assert.Equal("Desactivada", VetroParse.PrivacyText(VetroParse.Privacy(@"{""enabled"":true,""applied"":false,""domains"":[]}"), true));
    }

    [Theory]
    [InlineData("org.tizen.netflix-app", "netflix-app")]
    [InlineData("com.samsung.tv.cobalt-yt", "cobalt-yt")]
    [InlineData("plain", "plain")]
    [InlineData("ends.", "ends.")]
    [InlineData("", "")]
    public void ShortName(string id, string expected) => Assert.Equal(expected, VetroParse.ShortName(id));

    [Fact]
    public void RecognitionText_SaysOffOrHowManyAreOn()
    {
        Assert.Null(VetroParse.RecognitionText(null, true));
        Assert.Null(VetroParse.RecognitionText(new VetroTvPrivacy(), true));          // Vetro's list not read
        Assert.Equal("Apagado", VetroParse.RecognitionText(new VetroTvPrivacy { ServicesKnown = true, RecognitionTotal = 3, RecognitionOff = 3 }, true));
        Assert.Equal("1 of 3 on", VetroParse.RecognitionText(new VetroTvPrivacy { ServicesKnown = true, RecognitionTotal = 3, RecognitionOff = 2 }, false));
        Assert.Equal("No hay en esta TV", VetroParse.RecognitionText(new VetroTvPrivacy { ServicesKnown = true }, true));
    }

    [Fact]
    public void OtherServicesText_CountsTheOnesOff()
    {
        Assert.Equal("8 de 8 apagados", VetroParse.OtherServicesText(new VetroTvPrivacy { ServicesKnown = true, OtherTotal = 8, OtherOff = 8 }, true));
        Assert.Equal("5 of 8 off", VetroParse.OtherServicesText(new VetroTvPrivacy { ServicesKnown = true, OtherTotal = 8, OtherOff = 5 }, false));
        Assert.Null(VetroParse.OtherServicesText(null, false));
    }

    [Fact]
    public void YesNo_LeavesAnUnknownValueOut()
    {
        Assert.Equal("sí", VetroParse.YesNo(true, "sí", "no"));
        Assert.Equal("no", VetroParse.YesNo(false, "sí", "no"));
        Assert.Null(VetroParse.YesNo(null, "sí", "no"));
    }
}

public class VetroClientTests
{
    sealed class FakeHandler : HttpMessageHandler
    {
        public readonly List<(HttpRequestMessage Req, string Body)> Seen = new List<(HttpRequestMessage, string)>();
        public Func<HttpRequestMessage, Task<HttpResponseMessage>> Reply;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Seen.Add((request, request.Content == null ? null : await request.Content.ReadAsStringAsync()));
            return await Reply(request);
        }
    }

    static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Theory]
    [InlineData("{\"home\":true,\"id\":\"3\"}", HomeWaitResult.Home, "3")]
    [InlineData("{\"home\":false}", HomeWaitResult.None, null)]
    [InlineData("{\"home\":false,\"replaced\":true}", HomeWaitResult.None, null)]
    [InlineData("{\"home\":true,\"id\":\"3;rm\"}", HomeWaitResult.Failed, null)]
    [InlineData("{\"home\":true}", HomeWaitResult.Failed, null)]
    [InlineData("[]", HomeWaitResult.Failed, null)]
    [InlineData("nope", HomeWaitResult.Failed, null)]
    public void HomeWait_ReadsVetrosAnswer(string json, HomeWaitResult want, string id)
    {
        var r = VetroParse.HomeWait(json);
        Assert.Equal(want, r.result);
        Assert.Equal(id, r.id);
    }

    [Fact]
    public async Task HomeWait_AsksOnLoopback_AndA404MeansThisVetroHasNoHandOver()
    {
        var h = new FakeHandler { Reply = _ => Task.FromResult(Json("{\"home\":true,\"id\":\"7\"}")) };
        var c = new VetroClient(new HttpClient(h));
        Assert.Equal((HomeWaitResult.Home, "7"), await c.HomeWait(20000, CancellationToken.None));
        Assert.Equal("http://127.0.0.1:8099/plugins/launcher/api/home-wait?ms=20000", h.Seen[0].Req.RequestUri.ToString());
        Assert.Null(h.Seen[0].Req.Headers.Referrer);
        h.Reply = _ => Task.FromResult(Json("{\"error\":\"Not found\"}", HttpStatusCode.NotFound));
        Assert.Equal(HomeWaitResult.Unsupported, (await c.HomeWait(20000, CancellationToken.None)).result);
        h.Reply = _ => Task.FromException<HttpResponseMessage>(new HttpRequestException("refused"));
        Assert.Equal(HomeWaitResult.Failed, (await c.HomeWait(20000, CancellationToken.None)).result);
    }

    [Fact]
    public async Task HomeAck_TakesOrDeclinesThePress_ById()
    {
        var h = new FakeHandler { Reply = _ => Task.FromResult(Json("{\"ok\":true}")) };
        var c = new VetroClient(new HttpClient(h));
        Assert.True(await c.HomeAck("7", true));
        Assert.True(await c.HomeAck("8", false));
        Assert.False(await c.HomeAck("7&take=1", true));
        Assert.Equal(new[] { "/plugins/launcher/api/home-ack?id=7&take=1", "/plugins/launcher/api/home-ack?id=8&take=0" },
            h.Seen.Select(s => s.Req.RequestUri.PathAndQuery).ToArray());
        Assert.All(h.Seen, s => Assert.Equal(HttpMethod.Post, s.Req.Method));
    }

    [Fact]
    public async Task Monitor_CallsVetroOnLoopback_WithoutOrigin_AndCaches()
    {
        var h = new FakeHandler { Reply = _ => Task.FromResult(Json(VetroParseTests.MonitorJson)) };
        var clock = new DateTime(2026, 12, 17, 20, 0, 0, DateTimeKind.Utc);
        var c = new VetroClient(new HttpClient(h), now: () => clock);

        Assert.Null(c.Available);
        var s = await c.Monitor();
        Assert.Equal(81, s.TempC);
        Assert.True(c.Available);
        Assert.Equal("http://127.0.0.1:8099/monitor", h.Seen[0].Req.RequestUri.ToString());
        Assert.Equal(HttpMethod.Get, h.Seen[0].Req.Method);
        Assert.False(h.Seen[0].Req.Headers.Contains("Origin"));   // Vetro lets a TV app in only without Origin

        await c.Monitor();                     // within 10 s: cached
        Assert.Single(h.Seen);
        clock = clock.AddSeconds(11);
        await c.Monitor();                     // stale: read again
        Assert.Equal(2, h.Seen.Count);
        await c.Monitor(fresh: true);
        Assert.Equal(3, h.Seen.Count);
    }

    [Fact]
    public async Task VetroMissing_ReturnsNull_AndMarksUnavailable()
    {
        var h = new FakeHandler { Reply = _ => throw new HttpRequestException("Connection refused") };
        var c = new VetroClient(new HttpClient(h));
        Assert.Null(await c.Monitor());
        Assert.Null(await c.Privacy());
        Assert.False(await c.StopApp("org.tizen.netflix-app"));
        Assert.False(c.Available);
        Assert.Contains("Connection refused", c.LastError);
    }

    [Fact]
    public async Task SlowVetro_GivesUpAfterTheTimeout()
    {
        var h = new FakeHandler { Reply = async r => { await Task.Delay(TimeSpan.FromSeconds(5)); return Json("{}"); } };
        var c = new VetroClient(new HttpClient(h), timeout: TimeSpan.FromMilliseconds(100));
        var started = DateTime.UtcNow;
        Assert.Null(await c.Inputs());
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(2));
        Assert.False(c.Available);
        Assert.Contains("no answer in time", c.LastError);
    }

    [Fact]
    public async Task ErrorStatus_IsReachableButNull()
    {
        var h = new FakeHandler { Reply = _ => Task.FromResult(Json(@"{""error"":""Pair this device first""}", HttpStatusCode.Unauthorized)) };
        var c = new VetroClient(new HttpClient(h));
        Assert.Null(await c.Monitor());
        Assert.True(c.Available);
        Assert.Equal("/monitor answered 401", c.LastError);
    }

    [Fact]
    public async Task StopApp_PostsTheStopAction_AndDropsTheCache()
    {
        var h = new FakeHandler
        {
            Reply = r => Task.FromResult(r.RequestUri.AbsolutePath == "/components/action"
                ? Json(@"{""ok"":true,""verified"":true,""action"":""stop"",""appId"":""org.tizen.netflix-app""}")
                : Json(VetroParseTests.MonitorJson))
        };
        var c = new VetroClient(new HttpClient(h));
        await c.Monitor();
        Assert.True(await c.StopApp("org.tizen.netflix-app"));
        var post = h.Seen[1];
        Assert.Equal(HttpMethod.Post, post.Req.Method);
        Assert.Equal("http://127.0.0.1:8099/components/action", post.Req.RequestUri.ToString());
        Assert.Equal(@"{""action"":""stop"",""appId"":""org.tizen.netflix-app""}", post.Body);
        Assert.Equal("application/json", post.Req.Content.Headers.ContentType.MediaType);
        await c.Monitor();                     // the stop invalidated the cached list
        Assert.Equal(3, h.Seen.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("app; rm -rf /")]
    [InlineData("../etc/passwd")]
    public async Task StopApp_RejectsBadIds_WithoutCalling(string id)
    {
        var h = new FakeHandler { Reply = _ => Task.FromResult(Json(@"{""ok"":true}")) };
        Assert.False(await new VetroClient(new HttpClient(h)).StopApp(id));
        Assert.Empty(h.Seen);
    }

    [Fact]
    public async Task OtherBase_IsUsed()
    {
        var h = new FakeHandler { Reply = _ => Task.FromResult(Json(@"{""enabled"":true,""domains"":[""x""],""applied"":true}")) };
        var c = new VetroClient(new HttpClient(h), baseUrl: "http://192.168.0.10:8099/");
        Assert.Equal(1, (await c.Privacy()).Domains);
        Assert.Equal("http://192.168.0.10:8099/dns", h.Seen[0].Req.RequestUri.ToString());
    }

    [Fact]
    public async Task TvPrivacy_ReadsBothAnswers()
    {
        var h = new FakeHandler { Reply = r => Task.FromResult(Json(r.RequestUri.AbsolutePath == "/privacy" ? VetroParseTests.PrivacyJson : VetroParseTests.DebloatJson)) };
        var p = await new VetroClient(new HttpClient(h)).TvPrivacy();
        Assert.Equal(new[] { "/privacy", "/debloat" }, h.Seen.Select(x => x.Req.RequestUri.AbsolutePath));
        Assert.True(p.HbbtvOff);
        Assert.True(p.ServicesKnown);
        Assert.Equal(3, p.RecognitionTotal);
    }

    [Fact]
    public async Task TvPrivacy_KeepsWhatAnswered_AndIsNullWhenNothingDid()
    {
        var onlyList = new FakeHandler { Reply = r => Task.FromResult(r.RequestUri.AbsolutePath == "/privacy" ? Json("{\"error\":\"x\"}", HttpStatusCode.ServiceUnavailable) : Json(VetroParseTests.DebloatJson)) };
        var p = await new VetroClient(new HttpClient(onlyList)).TvPrivacy();
        Assert.Null(p.HbbtvOff);
        Assert.Equal(2, p.RecognitionOff);
        var none = new FakeHandler { Reply = _ => Task.FromResult(Json("{}", HttpStatusCode.NotFound)) };
        Assert.Null(await new VetroClient(new HttpClient(none)).TvPrivacy());
    }
}

public class LiveMuteTests
{
    [Theory]
    [InlineData("init=0 surface=24 av=1 mv=0 ma=0 xwin=1 xwinsz=1 sz=1", true)]     // cold start on 2026-12-17: the channel kept sounding
    [InlineData("init=0 surface=32 av=1 mv=1 ma=0 xwin=1 xwinsz=1 sz=1", true)]
    [InlineData("init=0 surface=32 av=1 mv=1 ma=1 xwin=1 xwinsz=1 sz=1", false)]
    [InlineData("init=0 surface=0", false)]
    [InlineData("InvalidOperationException: no connection", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void LiveMuteFailed(string result, bool expected) => Assert.Equal(expected, LauncherLogic.LiveMuteFailed(result));
}

public class ListMoveTests
{
    [Theory]
    [InlineData(0, 1)] [InlineData(5, 1)] [InlineData(6, 3)] [InlineData(13, 3)] [InlineData(14, 8)] [InlineData(100, 8)]
    public void HoldStep_SpeedsUpWhileHeld(int repeats, int step) => Assert.Equal(step, LauncherLogic.HoldStep(repeats));

    [Fact]
    public void ListMove_WrapsSingleSteps_StopsFastRunsAndPagesAtTheEnds()
    {
        Assert.Equal(0, LauncherLogic.ListMove(14, 15, 1));       // last -> first
        Assert.Equal(14, LauncherLogic.ListMove(0, 15, -1));      // first -> last
        Assert.Equal(4, LauncherLogic.ListMove(3, 15, 1));
        Assert.Equal(14, LauncherLogic.ListMove(12, 15, 8));      // a held key stops at the end
        Assert.Equal(0, LauncherLogic.ListMove(2, 15, -3));
        Assert.Equal(8, LauncherLogic.ListMove(0, 15, 8));        // a page
        Assert.Equal(0, LauncherLogic.ListMove(5, 15, -8));
        Assert.Equal(0, LauncherLogic.ListMove(0, 1, 1));
        Assert.Equal(-1, LauncherLogic.ListMove(0, 0, 1));
    }
}

public class NumberPadTests
{
    static readonly (int, int)[] Channels = { (1, 0), (5, 1), (6, 0), (51, 0), (12, 2) };

    [Theory]
    [InlineData("6", 2)] [InlineData("51", 3)] [InlineData("122", 4)] [InlineData("7", -1)] [InlineData("", -1)] [InlineData("0", -1)] [InlineData("x", -1)]
    public void ChannelForNumber(string typed, int index) => Assert.Equal(index, LauncherLogic.ChannelForNumber(Channels, typed));

    [Fact]
    public void Pad_StartsOnFive_WrapsAndTypes()
    {
        var p = new NumberEntry();
        Assert.Equal("5", p.SelectedLabel);
        Assert.Equal(PadAction.Digit, p.Press());
        p.Move(1, 0); p.Move(1, 0);                       // 8, then 0
        Assert.Equal("0", p.SelectedLabel);
        p.Press(); p.Move(0, -1);
        Assert.Equal("Delete", p.SelectedLabel);
        Assert.Equal(PadAction.Delete, p.Press());
        Assert.Equal("5", p.Text);
        p.Move(0, -1);                                    // wraps to Go
        Assert.Equal(PadAction.Go, p.Press());
        p.TypeDigit(1); Assert.True(p.Typed); p.Move(0, 1); Assert.False(p.Typed);
        for (int i = 0; i < 9; i++) p.AddDigit(9);
        Assert.Equal(NumberEntry.MaxDigits, p.Text.Length);
    }
}

public class AudioTrackTests
{
    [Theory]
    [InlineData(0, 2, 1)] [InlineData(1, 2, 0)] [InlineData(-1, 2, 1)] [InlineData(0, 1, -1)] [InlineData(0, 0, -1)] [InlineData(2, 3, 0)]
    public void NextAudioIndex(int current, int count, int next) => Assert.Equal(next, LauncherLogic.NextAudioIndex(current, count));

    [Fact]
    public void AudioText_SaysTrack()
    {
        Assert.Equal("Audio 2 de 2", LauncherLogic.AudioText(1, 2, true));
        Assert.Equal("Audio 1 of 2", LauncherLogic.AudioText(0, 2, false));
        Assert.Equal("Este canal solo tiene una pista de audio", LauncherLogic.AudioText(0, 1, true));
    }
}

public class ScheduleTests
{
    static byte[] Entry(byte tag, byte kind, params byte[][] body)
    {
        var all = body.SelectMany(x => x).ToArray();
        return new[] { tag, kind }.Concat(BitConverter.GetBytes((uint)all.Length)).Concat(all).ToArray();
    }
    static byte[] Leaf(byte tag, uint v) => Entry(tag, 4, BitConverter.GetBytes(v));
    static byte[] Programme(uint start, uint duration, string title) =>
        Entry(0, 8, Leaf(1, 7), Leaf(2, start), Leaf(3, duration), Entry(6, 8, Entry(0, 4, System.Text.Encoding.BigEndianUnicode.GetBytes(title)), Entry(1, 4, System.Text.Encoding.BigEndianUnicode.GetBytes("about"))));
    static byte[] Reply(params (uint start, uint duration, string title)[] p) =>
        Entry(0, 8, Leaf(0, 1), Entry(1, 8, p.SelectMany(x => Leaf(0, x.start).Concat(Programme(x.start, x.duration, x.title))).ToArray()));

    [Fact]
    public void Parse_ReadsProgrammesInOrder()
    {
        Assert.True(GuideReply.Parse(Reply((1000, 600, "NOTICIAS\u0086 RCN^News"), (1600, 1800, "ANA DE NADIE")), out var ev));
        Assert.Equal(2, ev.Count);
        Assert.Equal("NOTICIAS RCN", ev[0].Title);
        Assert.Equal(1000, ev[0].Start); Assert.Equal(1600, ev[0].End);
        Assert.Equal("ANA DE NADIE", ev[1].Title);
        Assert.Equal("about", ev[1].Description);
    }

    [Theory]
    [InlineData(5000, 20u)] [InlineData(1201, 20u)] [InlineData(300, 450u)] [InlineData(1200, 450u)] [InlineData(-5, 20u)]
    public void StepSettle_FirstPressTunesAtOnce(int since, uint wait) => Assert.Equal(wait, LauncherLogic.StepSettleMs(since));

    [Fact]
    public void Parse_NoDataIsNotAnError()
    {
        Assert.True(GuideReply.Parse(Entry(0, 8, Leaf(0, 0)), out var ev));
        Assert.Empty(ev);
    }

    [Fact]
    public void Parse_GarbledReplyGivesNothing()
    {
        var good = Reply((1000, 600, "A"));
        Assert.False(GuideReply.Parse(good.Take(good.Length - 5).ToArray(), out var ev));
        Assert.Empty(ev);
        Assert.False(GuideReply.Parse(null, out _));
        Assert.False(GuideReply.Parse(new byte[] { 1, 2, 3 }, out _));
    }

    [Fact]
    public void Parse_SkipsProgrammesWithoutLength()
    {
        Assert.True(GuideReply.Parse(Reply((1000, 0, "A"), (2000, 60, "B")), out var ev));
        Assert.Single(ev);
        Assert.Equal("B", ev[0].Title);
    }

    [Fact]
    public void NowNext_PicksTheProgrammeOnAirAndTheFollowing()
    {
        var ev = new List<GuideEvent> { new GuideEvent { Start = 100, Duration = 50, Title = "A" }, new GuideEvent { Start = 150, Duration = 50, Title = "B" }, new GuideEvent { Start = 200, Duration = 50, Title = "C" } };
        var (now, next) = LauncherLogic.NowNext(ev, 160);
        Assert.Equal("B", now.Title); Assert.Equal("C", next.Title);
        (now, next) = LauncherLogic.NowNext(ev, 50);
        Assert.Null(now); Assert.Equal("A", next.Title);
        (now, next) = LauncherLogic.NowNext(ev, 249);
        Assert.Equal("C", now.Title); Assert.Null(next);
        Assert.Null(LauncherLogic.NowNext(ev, 250).now);
        Assert.Null(LauncherLogic.NowNext(null, 1).now);
    }

    [Theory]
    [InlineData(null, false, false)] [InlineData("org.tizen.tv-viewer", false, false)] [InlineData("org.tizen.tv-viewer", true, true)]
    [InlineData("org.tizen.netflix-app", false, true)]
    public void ContinueCard_IsNotDrawnForSamsungsLiveTv(string id, bool input, bool shown) => Assert.Equal(shown, LauncherLogic.ShowContinueCard(id, input));
}

public class GuideGridTests
{
    static List<GuideEvent> Row() => new List<GuideEvent> { new GuideEvent { Start = 3600, Duration = 1800 }, new GuideEvent { Start = 5400, Duration = 3600 }, new GuideEvent { Start = 9000, Duration = 600 } };

    [Theory]
    [InlineData(0, 0)] [InlineData(3600, 0)] [InlineData(5399, 0)] [InlineData(5400, 1)] [InlineData(9599, 2)] [InlineData(99999, 2)]
    public void FocusIndex(long at, int index) => Assert.Equal(index, LauncherLogic.GuideFocusIndex(Row(), at));

    [Fact]
    public void FocusIndex_EmptyRow() => Assert.Equal(-1, LauncherLogic.GuideFocusIndex(new List<GuideEvent>(), 5));

    [Fact]
    public void Window_MovesOnlyWhenTheFocusLeavesIt()
    {
        Assert.Equal(3600, LauncherLogic.GuideWindow(0, 7200, 4000, 4000));       // opens on the half hour of now
        Assert.Equal(3600, LauncherLogic.GuideWindow(3600, 7200, 9000, 4000));    // still inside
        Assert.Equal(10800, LauncherLogic.GuideWindow(3600, 7200, 11000, 4000));  // past the end
        Assert.Equal(3600, LauncherLogic.GuideWindow(10800, 7200, 4000, 4000));   // back
        Assert.Equal(5400, LauncherLogic.GuideWindow(3600, 7200, 6000, 6000));    // time went by: never before now
    }

    [Fact]
    public void Cell_IsClippedToTheWindow()
    {
        Assert.Equal((0, 250), LauncherLogic.GuideCell(0, 1800, 0, 7200, 1000));
        Assert.Equal((250, 750), LauncherLogic.GuideCell(1800, 99999, 0, 7200, 1000));
        Assert.Equal((0, 125), LauncherLogic.GuideCell(-5000, 900, 0, 7200, 1000));
        Assert.Equal(0, LauncherLogic.GuideCell(7200, 9000, 0, 7200, 1000).w);
        Assert.Equal(0, LauncherLogic.GuideCell(-900, 0, 0, 7200, 1000).w);
    }

    [Theory]
    [InlineData(0, 0, 0)] [InlineData(0, 5, 0)] [InlineData(0, 6, 1)] [InlineData(4, 2, 2)] [InlineData(0, 11, 6)] [InlineData(9, 11, 6)]
    public void ScrollTop_KeepsTheRowInView(int top, int index, int expected) => Assert.Equal(expected, LauncherLogic.ScrollTop(top, index, 6, 12));

    [Fact]
    public void ScrollTop_ShortList() => Assert.Equal(0, LauncherLogic.ScrollTop(3, 2, 6, 4));

    // A row scrolls as a window (screen 1920, margins 132): it stays put while the focused card is in view.
    [Theory]
    [InlineData(0f, 132, 300, 0f)]            // first card, nothing to do
    [InlineData(0f, 1700, 300, -212f)]        // past the right edge: brought in at the right margin
    [InlineData(-1000f, 1300, 300, -1000f)]   // scrolled, moving left onto a card still in view: the row stays
    [InlineData(-1000f, 1000, 300, -868f)]    // past the left edge: brought in at the left margin
    [InlineData(-50f, 132, 300, 0f)]          // never past the row's start
    public void TrackX_ScrollsOnlyAtTheEdges(float tx, int x, int w, float expected) => Assert.Equal(expected, LauncherLogic.TrackX(tx, x, w, 1920, 132));
}

public class RowEditTests
{
    static readonly string[] None = new string[0];

    [Fact]
    public void DefaultApp_IsHiddenAndComesBack()
    {
        var (added, hidden) = LauncherLogic.ToggleRowApp("netflix", true, None, None);
        Assert.Empty(added); Assert.Equal(new[] { "netflix" }, hidden);
        Assert.False(LauncherLogic.InRow("netflix", true, added, hidden));
        (added, hidden) = LauncherLogic.ToggleRowApp("netflix", true, added, hidden);
        Assert.Empty(added); Assert.Empty(hidden);
        Assert.True(LauncherLogic.InRow("netflix", true, added, hidden));
    }

    [Fact]
    public void OtherApp_IsAddedAndRemoved()
    {
        Assert.False(LauncherLogic.InRow("plex", false, None, None));
        var (added, hidden) = LauncherLogic.ToggleRowApp("plex", false, None, None);
        Assert.Equal(new[] { "plex" }, added); Assert.Empty(hidden);
        Assert.True(LauncherLogic.InRow("plex", false, added, hidden));
        (added, hidden) = LauncherLogic.ToggleRowApp("plex", false, added, hidden);
        Assert.Empty(added); Assert.Empty(hidden);
    }

    [Fact]
    public void Toggle_LeavesOtherAppsAlone()
    {
        var (added, hidden) = LauncherLogic.ToggleRowApp("plex", false, new[] { "kodi" }, new[] { "netflix" });
        Assert.Equal(new[] { "kodi", "plex" }, added); Assert.Equal(new[] { "netflix" }, hidden);
    }
}

public class RunningAppsTests
{
    [Fact]
    public void SortRunning_LargestFirstThenByName()
    {
        var mb = new Dictionary<string, long> { ["yt"] = 300, ["nf"] = 450 };
        var r = LauncherLogic.SortRunning(new[] { ("zz", "Zeta"), ("yt", "YouTube"), ("aa", "alfa"), ("nf", "Netflix") }, mb);
        Assert.Equal(new[] { "nf", "yt", "aa", "zz" }, r.Select(x => x.id).ToArray());
        Assert.Equal(450, r[0].mb); Assert.Equal(0, r[3].mb);
    }

    [Fact]
    public void SortRunning_WorksWithoutMemory() =>
        Assert.Equal(new[] { "a", "b" }, LauncherLogic.SortRunning(new[] { ("b", "B"), ("a", "A") }, null).Select(x => x.id).ToArray());

    [Theory]
    [InlineData(245, 41.4, true, "245 MB · 41 %")]
    [InlineData(245, 41.6, false, "245 MB · 42%")]
    [InlineData(245, null, true, "245 MB")]
    [InlineData(0, 3.0, true, "3 %")]
    [InlineData(0, null, true, "")]
    public void RunningSide_MemoryAndCpu(long mb, double? cpu, bool es, string want) => Assert.Equal(want, LauncherLogic.RunningSide(mb, cpu, es));

    [Theory]
    [InlineData(3.0, true)]
    [InlineData(10.0, true)]
    [InlineData(42.0, false)]
    [InlineData(0.0, false)]
    [InlineData(null, false)]
    public void CpuIsRecent_OnlyForAShortSample(double? seconds, bool want) => Assert.Equal(want, LauncherLogic.CpuIsRecent(seconds));

    [Fact]
    public void KeepSelection_FollowsTheSameApp()
    {
        var before = new[] { "nf", "yt", "plex" };
        Assert.Equal(0, LauncherLogic.KeepSelection(before, 1, new[] { "yt", "nf", "plex" }));     // re-sorted: still on YouTube
        Assert.Equal(1, LauncherLogic.KeepSelection(before, 1, new[] { "nf", "plex" }));           // closed: same place
        Assert.Equal(0, LauncherLogic.KeepSelection(before, 2, new[] { "nf" }));                   // fewer rows: the last one
        Assert.Equal(0, LauncherLogic.KeepSelection(before, 1, new string[0]));
    }
}

public class VetroLooksTests
{
    const string Json = "{\"enabled\":false,\"looks\":{\"app:SampleTV1.Player\":{\"name\":\" My TV \"},\"source:14\":{\"picture\":\"e6ea298a9f55\",\"library\":\"vetro/pc\"},\"app:bad\":{\"picture\":\"../../etc\"},\"../x\":{\"name\":\"n\"}}}";

    [Fact]
    public void Looks_ReadsNamesAndPictures()
    {
        var l = VetroParse.Looks(Json);
        Assert.Equal("My TV", l["app:SampleTV1.Player"].Name);
        Assert.Null(l["app:SampleTV1.Player"].Picture);
        Assert.Equal("/opt/usr/home/owner/share/vetro-icon-source_14-e6ea298a9f55.png", l["source:14"].Picture);
        Assert.True(l["source:14"].Glyph);
        Assert.False(l["app:SampleTV1.Player"].Glyph);
    }

    [Fact]
    public void Looks_DropsBadKeysAndHashes()
    {
        var l = VetroParse.Looks(Json);
        Assert.False(l.ContainsKey("app:bad"));
        Assert.False(l.ContainsKey("../x"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"looks\":[]}")]
    public void Looks_EmptyOnBadInput(string json) => Assert.Empty(VetroParse.Looks(json));
}

public class VetroRowOrderTests
{
    [Fact]
    public void RowOrder_MapsAppsLiveTvTilesAndInputs()
    {
        var o = VetroParse.RowOrder("{\"row\":{\"order\":[\"live:RF\",\"app:a.b\",\"source:14\",\"source:x\",\"tile:x\",\"tile:Bad_Id\",\"app:c.d\",\"app:a.b\",7]}}", "tv");
        Assert.Equal(new[] { "tv", "a.b", "source:14", "tile:x", "c.d" }, o.ToArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"row\":{\"order\":null}}")]
    public void RowOrder_EmptyOnBadInput(string json) => Assert.Empty(VetroParse.RowOrder(json, "tv"));

    [Fact]
    public void OrderLike_NamedFirstThenTheRestAsTheyWere()
    {
        var r = LauncherLogic.OrderLike(new[] { "a", "b", "c", "d" }, new[] { "d", "x", "b" }, s => s);
        Assert.Equal(new[] { "d", "b", "a", "c" }, r.ToArray());
        Assert.Equal(new[] { "a", "b" }, LauncherLogic.OrderLike(new[] { "a", "b" }, new string[0], s => s).ToArray());
    }
}

public class VetroSettingsTests
{
    [Fact]
    public void Settings_ReadsWhatTheLauncherFollows()
    {
        var s = VetroParse.Settings("{\"noMotion\":true,\"clock\":\"12\",\"appStore\":\"samsung\",\"allAppsHidden\":[\"app:a.b\",\"source:14\",\"app:../x\",3]}");
        Assert.True(s.NoMotion); Assert.Equal("12", s.Clock); Assert.Equal("samsung", s.AppStore);
        Assert.Equal(new[] { "a.b" }, s.AllAppsHidden.ToArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"clock\":\"off\",\"noMotion\":\"yes\"}")]
    public void Settings_DefaultsWhenMissingOrOdd(string json)
    {
        var s = VetroParse.Settings(json);
        Assert.False(s.NoMotion); Assert.Null(s.Clock); Assert.Equal("tvstore", s.AppStore); Assert.Empty(s.AllAppsHidden);
    }
}

public class VetroCardTests
{
    [Fact]
    public void ShownCards_ReadsKeysAndShardNames()
    {
        var c = VetroParse.ShownCards("tasks,audio,shard:match-alerts:Desporto,shard:x-y:Caf=C3=A9=20bar,tasks,BAD!");
        Assert.Equal(new[] { "tasks", "audio", "shard:match-alerts", "shard:x-y" }, c.Select(x => x.key).ToArray());
        Assert.Equal("Desporto", c[2].label);
        Assert.Equal("Café bar", c[3].label);
        Assert.Null(c[0].label);
        Assert.Empty(VetroParse.ShownCards(null));
    }

    [Fact]
    public void Settings_CarriesTheCards() =>
        Assert.Equal(2, VetroParse.Settings("{\"shownCards\":\"tasks,shard:match-alerts:Desporto\"}").Cards.Count);

    [Fact]
    public void Card_ReadsRows()
    {
        var c = VetroParse.Card("status\tok\nnote\tQuick actions\nchoosable\t1\nrow\tcheck-sport\tCheck sport\tidle\t0\nrow\tb\tB\ton\t1\nrow\tbad id\tX\n");
        Assert.True(c.Ok); Assert.True(c.Choosable); Assert.Equal("Quick actions", c.Note);
        Assert.Equal(2, c.Rows.Count);
        Assert.Equal("check-sport", c.Rows[0].Id); Assert.Equal("Check sport", c.Rows[0].Label); Assert.False(c.Rows[0].Active);
        Assert.True(c.Rows[1].Active);
    }

    [Fact]
    public void Card_UnavailableAndGarbage()
    {
        Assert.False(VetroParse.Card("status\tunavailable\nnote\tNo such card\nchoosable\t0\n").Ok);
        Assert.Null(VetroParse.Card(""));
        Assert.Null(VetroParse.Card("<html>"));
    }

    [Fact]
    public void Settings_TakesTheChosenCardsOverTheShownOnes()
    {
        // "shownCards" goes stale while a custom launcher is on; it still gives the Shard's name.
        var c = VetroParse.Settings("{\"cards\":[\"tasks\",\"audio\",\"shard:match-alerts\",\"picture\",\"picture\",\"BAD!\",7],\"shownCards\":\"tasks,audio,shard:match-alerts:Desporto\"}").Cards;
        Assert.Equal(new[] { "tasks", "audio", "shard:match-alerts", "picture" }, c.Select(x => x.key).ToArray());
        Assert.Equal("Desporto", c[2].label);
        Assert.Null(c[3].label);
    }

    [Fact]
    public void CardPath_KnowsShardsAndThePictureCard()
    {
        Assert.Equal("/plugins/launcher/api/tv-card?card=picture", VetroParse.CardPath("picture", false));
        Assert.Equal("/plugins/launcher/api/tv-card-select?card=picture", VetroParse.CardPath("picture", true));
        Assert.Equal("/plugins/launcher/api/card?plugin=match-alerts", VetroParse.CardPath("shard:match-alerts", false));
        Assert.Equal("/plugins/launcher/api/card-select?plugin=match-alerts", VetroParse.CardPath("shard:match-alerts", true));
        foreach (var k in new[] { "tasks", "audio", "sleep", "shard:Bad&x=1", "shard:", null }) Assert.Null(VetroParse.CardPath(k, false));
    }

    [Fact]
    public void PrettyId_MakesATitle()
    {
        Assert.Equal("Match alerts", LauncherLogic.PrettyId("match-alerts"));
        Assert.Equal("", LauncherLogic.PrettyId(null));
    }

    [Fact]
    public void AudioRows_TvFirstThenDevicesConnectedOnTop()
    {
        var paired = new[] {
            new AudioDevice { Address = "AA:01", Name = "Zeta buds", MajorClass = 4 },
            new AudioDevice { Address = "AA:02", Name = "Keyboard", MajorClass = 5 },
            new AudioDevice { Address = "AA:03", Name = "Bar", MajorClass = 4, Connected = true },
            new AudioDevice { Address = "AA:04", Name = null, MajorClass = 0 } };
        // sound on the TV's speakers: the connected bar is only "Connected"
        var rows = AudioOutLogic.Rows(paired, 0, "TV", "Connected", false);
        Assert.Equal(new[] { "tv", "bt:AA:03", "bt:AA:04", "bt:AA:01" }, rows.Select(r => r.Id).ToArray());
        Assert.True(rows[0].Active);
        Assert.Equal("Connected", rows[1].State);
        Assert.Equal("AA:04", rows[2].Label);
        Assert.Equal("bluetooth", AudioOutLogic.ActionFor(rows[1], "Connected"));
        Assert.Equal("connect", AudioOutLogic.ActionFor(rows[3], "Connected"));
        Assert.Equal("none", AudioOutLogic.ActionFor(rows[0], "Connected"));
        // sound on Bluetooth (5, or 6): the bar plays
        rows = AudioOutLogic.Rows(paired, 6, "TV", "Connected", false);
        Assert.False(rows[0].Active);
        Assert.True(rows[1].Active);
        Assert.Equal("tv", AudioOutLogic.ActionFor(rows[0], "Connected"));
        // unknown output with a connected device: taken to be playing
        Assert.True(AudioOutLogic.Rows(paired, -1, "TV", "Connected", false)[1].Active);
    }

    [Fact]
    public void AudioRows_AnExternalOutputGetsItsOwnTickedRow()
    {
        var rows = AudioOutLogic.Rows(null, 2, "TV", "Connected", true);
        Assert.Equal(new[] { "tv", "ext:2" }, rows.Select(r => r.Id).ToArray());
        Assert.False(rows[0].Active);
        Assert.True(rows[1].Active);
        Assert.Equal("Receptor (HDMI)", rows[1].Label);
        Assert.Equal("tv", AudioOutLogic.ActionFor(rows[0], "Conectado"));
        // no devices, sound on the TV
        rows = AudioOutLogic.Rows(null, 0, "TV", "Connected", true);
        Assert.Single(rows);
        Assert.True(rows[0].Active);
    }
}

// GET /dock, shaped like the answer of the TV on 2026-12-18 (cut down): what used to be read from Vetro's state file.
public class VetroDockApiTests
{
    const string Dock = "{\"enabled\":true,\"noMotion\":true,\"clock\":\"12\",\"appStore\":\"tvstore\",\"rowCustomised\":true,"
        + "\"cards\":[\"tasks\",\"shard:match-alerts\",\"picture\"],\"cardShards\":{\"shard:match-alerts\":\"Desporto\"},"
        + "\"looks\":{\"app:SampleTV1.Player\":{\"name\":\"My TV\"},\"live:RF\":{\"picture\":\"059ba0890105\",\"library\":\"vetro/tv\"}},"
        + "\"entries\":[{\"slug\":\"livetv\",\"key\":\"live:RF\",\"appId\":\"source:0\",\"icon\":\"/opt/usr/home/owner/share/vetro-icon-live_RF-059ba0890105.png\"},"
        + "{\"slug\":\"sampletv\",\"key\":\"app:SampleTV1.Player\",\"appId\":\"SampleTV1.Player\",\"icon\":\"/opt/share/x.png\"},"
        + "{\"slug\":\"in-hdmi2\",\"label\":\" HDMI 2 - PC \",\"key\":\"source:14\",\"appId\":\"source:14\"},"
        + "{\"slug\":\"youtube\",\"key\":\"app:9Ur5IzDKqV.TizenYouTube\",\"appId\":\"9Ur5IzDKqV.TizenYouTube\",\"shard\":true},"
        + "{\"slug\":\"allapps\",\"key\":null,\"appId\":\"panel:allapps\"}],"
        + "\"allAppsHidden\":[{\"slug\":\"samsung-promotion\",\"key\":\"app:yL49PNFmjW.PromotionApp\",\"appId\":\"yL49PNFmjW.PromotionApp\"}],"
        + "\"log\":\"21:28:02.757 home-launch TayroSmartTV.Native rc=0\"}";

    [Fact]
    public void RowOrder_FromEntries_WhenTheOwnerArrangedTheRow()
    {
        Assert.Equal(new[] { "tv", "SampleTV1.Player", "source:14", "9Ur5IzDKqV.TizenYouTube" }, VetroParse.RowOrder(Dock, "tv").ToArray());
        Assert.Empty(VetroParse.RowOrder(Dock.Replace("\"rowCustomised\":true", "\"rowCustomised\":false"), "tv"));
    }

    [Fact]
    public void Settings_FromDock()
    {
        var s = VetroParse.Settings(Dock);
        Assert.True(s.NoMotion);
        Assert.Equal("12", s.Clock);
        Assert.Equal("tvstore", s.AppStore);
        Assert.Equal(new[] { "yL49PNFmjW.PromotionApp" }, s.AllAppsHidden.ToArray());
        Assert.Equal(new[] { ("tasks", (string)null), ("shard:match-alerts", "Desporto"), ("picture", (string)null) }, s.Cards.ToArray());
    }

    [Fact]
    public void Looks_TakeThePicturePathVetroGives()
    {
        var l = VetroParse.Looks(Dock);
        Assert.Equal("My TV", l["app:SampleTV1.Player"].Name);
        Assert.Equal("/opt/usr/home/owner/share/vetro-icon-live_RF-059ba0890105.png", l["live:RF"].Picture);
        Assert.True(l["live:RF"].Glyph);
    }

    [Fact]
    public void Subset_KeepsWhatIsUsed_DropsTheRest_AndReadsTheSame()
    {
        string sub = VetroParse.DockSubset(Dock);
        Assert.DoesNotContain("home-launch", sub);          // the log
        Assert.DoesNotContain("sampletv", sub);         // slugs and app ids
        Assert.Equal(sub, VetroParse.DockSubset(sub));      // a copy compares equal to a fresh answer
        Assert.Equal(VetroParse.RowOrder(Dock, "tv"), VetroParse.RowOrder(sub, "tv"));
        Assert.Equal(VetroParse.Settings(Dock).Cards, VetroParse.Settings(sub).Cards);
        Assert.Equal(VetroParse.Settings(Dock).AllAppsHidden, VetroParse.Settings(sub).AllAppsHidden);
        Assert.Equal(VetroParse.Looks(Dock)["live:RF"].Picture, VetroParse.Looks(sub)["live:RF"].Picture);
        Assert.Single(VetroParse.ShardTiles(Dock));                         // the Shards' tiles are read from the full answer
        Assert.Equal(VetroParse.RowInputs(Dock), VetroParse.RowInputs(sub));      // an input's name is kept
    }

    // The inputs the owner pinned to Vetro's row (from its Sources page), with the names they have there.
    [Fact]
    public void RowInputs_PinnedInVetrosRow_WithTheirNames()
    {
        Assert.Equal(new[] { (14, "HDMI 2 - PC") }, VetroParse.RowInputs(Dock).ToArray());
        string other = Dock.Replace("\"label\":\" HDMI 2 - PC \",", "");      // no name: not a tile
        Assert.Empty(VetroParse.RowInputs(other));
        Assert.Empty(VetroParse.RowInputs("{\"entries\":[{\"key\":\"source:abc\",\"label\":\"X\"},{\"key\":\"source:999999\",\"label\":\"Y\"}]}"));
        Assert.Empty(VetroParse.RowInputs("[]"));
    }

    // Vetro's custom tiles (dashboard > Launcher > Tiles): the ones in its row, in its order, with their names.
    const string WithTiles = "{\"rowCustomised\":true,"
        + "\"tiles\":[{\"id\":\"lights\",\"label\":\"Lights\",\"actions\":[{\"type\":\"mqtt\",\"topic\":\"home/lights\",\"payload\":\"off\"}]},"
        + "{\"id\":\"pc\",\"label\":\" PC \",\"actions\":[{\"type\":\"key\",\"key\":\"KEY_HDMI2\"}]},"
        + "{\"id\":\"Bad_Id\",\"label\":\"Bad\",\"actions\":[]},{\"id\":\"nameless\",\"label\":\"\",\"actions\":[]}],"
        + "\"entries\":[{\"slug\":\"pc\",\"key\":\"tile:pc\",\"appId\":\"tile:pc\"},{\"slug\":\"yt\",\"key\":\"app:a.b\",\"appId\":\"a.b\"},"
        + "{\"slug\":\"bad\",\"key\":\"tile:Bad_Id\",\"appId\":\"tile:Bad_Id\"},{\"slug\":\"nameless\",\"key\":\"tile:nameless\",\"appId\":\"tile:nameless\"},"
        + "{\"slug\":\"gone\",\"key\":\"tile:gone\",\"appId\":\"tile:gone\"}]}";

    [Fact]
    public void Tiles_OnlyTheOnesInTheRow_InItsOrder_WithTheirNames()
    {
        // "lights" was taken out of the row; "gone" has no tile any more; a bad id or an empty name is never a tile.
        Assert.Equal(new[] { ("pc", "PC") }, VetroParse.Tiles(WithTiles).ToArray());
        Assert.Equal(new[] { "tile:pc", "a.b" }, VetroParse.RowOrder(WithTiles, "tv").Where(k => k != "tile:gone" && k != "tile:nameless").ToArray());
        Assert.Empty(VetroParse.Tiles(Dock));
        Assert.Empty(VetroParse.Tiles("[]"));
    }

    [Fact]
    public void Subset_KeepsTheTilesNames_NotTheirActions()
    {
        string sub = VetroParse.DockSubset(WithTiles);
        Assert.DoesNotContain("KEY_HDMI2", sub);            // what a tile does stays in Vetro
        Assert.DoesNotContain("home/lights", sub);
        Assert.Equal(VetroParse.Tiles(WithTiles), VetroParse.Tiles(sub));
        Assert.Equal(sub, VetroParse.DockSubset(sub));
    }

    [Theory]
    [InlineData("pc", true)]
    [InlineData("hdmi-2", true)]
    [InlineData("Bad_Id", false)]
    [InlineData("a/b", false)]
    [InlineData("", false)]
    [InlineData("abcdefghijklmnopqrstuvwxy", false)]      // 25 characters: Vetro's ids have at most 24
    public void TileId_AsVetroMakesThem(string id, bool ok) => Assert.Equal(ok, VetroParse.TileIdRe.IsMatch(id));

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    public void Subset_NullOnBadInput(string json) => Assert.Null(VetroParse.DockSubset(json));
}
