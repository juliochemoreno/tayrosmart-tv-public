using System;
using System.IO;
using System.Linq;
using Xunit;

public class HomeReturnTests
{
    const string V = "org.tizen.tv-viewer";

    static LauncherLogic.HomeReturn Decide(bool splash = false, bool powerOn = false, bool tvPage = false, bool otherApp = false,
        int lastSource = 0, bool wasPaused = false, bool wasInViewer = false, string acPrev = null, string cont = null,
        string lastLaunched = null, bool legacy = false)
        => LauncherLogic.DecideHomeReturn(splash, powerOn, tvPage, otherApp, lastSource, wasPaused, wasInViewer, acPrev, cont, lastLaunched, legacy);

    [Fact]
    public void NothingHappened_IsNotFromViewer()
    {
        var r = Decide();
        Assert.False(r.Basis); Assert.False(r.FromViewer); Assert.Null(r.Sign);
    }

    [Fact]
    public void WeOpenedLiveTvAndNeverCameBack_IsCertain()
    {
        var r = Decide(wasInViewer: true);
        Assert.True(r.Certain); Assert.True(r.FromViewer); Assert.Equal("wasInViewer", r.Sign);
    }

    [Fact]
    public void LastLaunchedViewerOnAntennaWhilePaused_IsCertain()
    {
        var r = Decide(wasPaused: true, lastLaunched: V, lastSource: 0);
        Assert.True(r.Certain); Assert.True(r.FromViewer); Assert.Equal("lastLaunched", r.Sign);
    }

    // Regression: another app closes or fails, Tizen puts its viewer in front. The platform's previous app and the
    // "playing now" card then look like "was watching TV", but that must NOT count as coming from TV (unless legacy).
    [Theory]
    [InlineData(V, null, null)]          // platform reports the viewer as previous app
    [InlineData(null, V, null)]          // "playing now" card is the viewer
    [InlineData(null, null, V)]          // last launched is the viewer, but not on the antenna (source != 0)
    public void ViewerShownAfterOtherAppCloses_IsNotFromViewer_UnlessLegacy(string acPrev, string cont, string lastLaunched)
    {
        int source = lastLaunched == V ? 5 : 0;
        var strict = Decide(wasPaused: true, acPrev: acPrev, cont: cont, lastLaunched: lastLaunched, lastSource: source);
        Assert.True(strict.Legacy); Assert.False(strict.Certain); Assert.False(strict.FromViewer);

        var old = Decide(wasPaused: true, acPrev: acPrev, cont: cont, lastLaunched: lastLaunched, lastSource: source, legacy: true);
        Assert.True(old.FromViewer);
    }

    [Theory]
    [InlineData(V, null, null, "acPrevApp")]
    [InlineData(null, V, null, "continueCard")]
    [InlineData(null, null, V, "lastLaunched")]
    public void LegacySignPriority(string acPrev, string cont, string lastLaunched, string expected)
        => Assert.Equal(expected, Decide(wasPaused: true, acPrev: acPrev, cont: cont, lastLaunched: lastLaunched, lastSource: 5).Sign);

    [Fact]
    public void SignPrefersWasInViewerOverOtherSigns()
        => Assert.Equal("wasInViewer", Decide(wasInViewer: true, acPrev: V, cont: V, lastLaunched: V).Sign);

    [Theory]
    [InlineData(true, false, false, false, 0)]    // splash still present
    [InlineData(false, true, false, false, 0)]    // power-on pending
    [InlineData(false, false, true, false, 0)]    // TV page was open
    [InlineData(false, false, false, true, 0)]    // another app was previous
    [InlineData(false, false, false, false, 13)]  // source is an HDMI input (13)
    public void BasisBlockers_DisableEverything(bool splash, bool powerOn, bool tvPage, bool otherApp, int source)
    {
        var r = Decide(splash, powerOn, tvPage, otherApp, source, wasPaused: true, wasInViewer: true, acPrev: V, cont: V, lastLaunched: V, legacy: true);
        Assert.False(r.Basis); Assert.False(r.Legacy); Assert.False(r.Certain); Assert.False(r.FromViewer); Assert.Null(r.Sign);
    }

    [Fact]
    public void PausedWithoutViewerSignals_IsBasisOnly()
    {
        var r = Decide(wasPaused: true, lastLaunched: "com.example.app");
        Assert.True(r.Basis); Assert.False(r.Legacy); Assert.False(r.Certain); Assert.False(r.FromViewer);
    }
}

public class PruneTests
{
    static readonly DateTime Now = new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);
    static readonly TimeSpan Age = TimeSpan.FromDays(30);
    const long Cap = 1000;

    static (string, DateTime, long) F(string n, double daysOld, long len) => (n, Now.AddDays(-daysOld), len);

    [Fact]
    public void EmptyFolder_DeletesNothing()
        => Assert.Empty(LauncherLogic.SelectPrune(Array.Empty<(string, DateTime, long)>(), Now, Age, Cap));

    [Fact]
    public void ExactlyAtCutoff_IsKept()
        => Assert.Empty(LauncherLogic.SelectPrune(new[] { F("a", 30, 10) }, Now, Age, Cap));

    [Fact]
    public void JustOlderThanCutoff_IsDeleted()
        => Assert.Equal(new[] { "a" }, LauncherLogic.SelectPrune(new[] { F("a", 30.001, 10) }, Now, Age, Cap));

    [Fact]
    public void ExactlyAtCap_KeepsAll()
        => Assert.Empty(LauncherLogic.SelectPrune(new[] { F("a", 2, 600), F("b", 1, 400) }, Now, Age, Cap));

    [Fact]
    public void OverCap_DeletesOldestFirstUntilUnderCap()
    {
        var files = new[] { F("new", 1, 500), F("old", 20, 400), F("mid", 10, 400) };   // total 1300
        Assert.Equal(new[] { "old" }, LauncherLogic.SelectPrune(files, Now, Age, Cap));   // 900 <= 1000
    }

    [Fact]
    public void OverCap_KeepsDeletingWhileStillOver()
    {
        var files = new[] { F("a", 3, 600), F("b", 2, 600), F("c", 1, 600) };            // total 1800
        Assert.Equal(new[] { "a", "b" }, LauncherLogic.SelectPrune(files, Now, Age, Cap));
    }

    [Fact]
    public void OldFilesGoEvenWhenUnderCap_AndOrderIsOldestFirst()
    {
        var files = new[] { F("fresh", 1, 10), F("stale2", 40, 10), F("stale1", 90, 10) };
        Assert.Equal(new[] { "stale1", "stale2" }, LauncherLogic.SelectPrune(files, Now, Age, Cap));
    }
}

public class AtomicWriteTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "tvs-test-" + Guid.NewGuid().ToString("N"));
    public AtomicWriteTests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    [Fact]
    public void WritesContent_AndLeavesNoTmp()
    {
        var p = Path.Combine(dir, "prefs.json");
        LauncherLogic.WriteJsonAtomic(p, "{\"a\":1}");
        Assert.Equal("{\"a\":1}", File.ReadAllText(p));
        Assert.False(File.Exists(p + ".tmp"));
    }

    [Fact]
    public void OverwritesExistingFile()
    {
        var p = Path.Combine(dir, "prefs.json");
        File.WriteAllText(p, "old content that is longer");
        LauncherLogic.WriteJsonAtomic(p, "new");
        Assert.Equal("new", File.ReadAllText(p));
        Assert.Single(Directory.GetFiles(dir));
    }

    [Fact]
    public void StaleTmpFromEarlierCrash_IsReplaced()
    {
        var p = Path.Combine(dir, "usage.json");
        File.WriteAllText(p + ".tmp", "garbage");
        LauncherLogic.WriteJsonAtomic(p, "ok");
        Assert.Equal("ok", File.ReadAllText(p));
        Assert.False(File.Exists(p + ".tmp"));
    }
}

public class ParserTests
{
    [Theory]
    [InlineData("<manifest xmlns=\"http://tizen.org/ns/packages\" api-version=\"6.0\" package=\"x\" version=\"0.3.4\">", "0.3.4")]
    [InlineData("<?xml version=\"1.0\"?>\n<manifest\n  package=\"x\"\n  version=\"1.2.0\">", "1.2.0")]
    [InlineData("<manifest package=\"x\">", "")]
    [InlineData("not xml", "")]
    public void ManifestVersion(string xml, string expected) => Assert.Equal(expected, LauncherLogic.ParseManifestVersion(xml));

    [Fact]
    public void ManifestVersion_IgnoresApiVersionAttribute()
        => Assert.Equal("2.0", LauncherLogic.ParseManifestVersion("<manifest api-version=\"9.0\" version=\"2.0\">"));

    [Theory]
    [InlineData(null, null)]                                  // no flag file: disabled
    [InlineData("", "http://default/log")]                    // empty flag: default URL
    [InlineData("  \n", "http://default/log")]                // whitespace only: default URL
    [InlineData(" http://10.0.0.2:9/log \n", "http://10.0.0.2:9/log")]
    public void DevLogUrlRule(string flag, string expected) => Assert.Equal(expected, LauncherLogic.ResolveDevLogUrl(flag, "http://default/log"));

    [Fact]
    public void Geo_Success()
    {
        Assert.True(LauncherLogic.TryParseGeo("{\"success\":true,\"city\":\"Lisbon\",\"latitude\":38.7077507,\"longitude\":-9.1365919}", out var city, out var lat, out var lon));
        Assert.Equal("Lisbon", city); Assert.Equal(38.7077507, lat, 6); Assert.Equal(-9.1365919, lon, 6);
    }

    [Fact]
    public void Geo_ServiceFailure_ReturnsFalse()
        => Assert.False(LauncherLogic.TryParseGeo("{\"success\":false,\"message\":\"rate limited\"}", out _, out _, out _));

    [Theory]
    [InlineData("{\"success\":true,\"city\":\"X\"}")]   // missing coordinates
    [InlineData("<html>")]                               // not JSON
    public void Geo_Malformed_Throws(string json)
        => Assert.ThrowsAny<Exception>(() => LauncherLogic.TryParseGeo(json, out _, out _, out _));

    [Fact]
    public void Hash_IsUppercaseSha1Hex_AndStable()
    {
        Assert.Equal("A9993E364706816ABA3E25717850C26C9CD0D89D", LauncherLogic.Hash("abc"));
        Assert.Equal(40, LauncherLogic.Hash("https://example.com/a.jpg").Length);
        Assert.NotEqual(LauncherLogic.Hash("a"), LauncherLogic.Hash("b"));
    }
}
