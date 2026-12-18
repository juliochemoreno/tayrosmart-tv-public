using System;
using System.IO;
using System.Linq;
using Xunit;

public class AtomicBytesTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "tvs-bytes-" + Guid.NewGuid().ToString("N"));
    public AtomicBytesTests() => Directory.CreateDirectory(dir);
    public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

    [Fact]
    public void WritesBytes_NoTmpLeft()
    {
        var p = Path.Combine(dir, "a.jpg");
        LauncherLogic.WriteBytesAtomic(p, new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(p));
        Assert.Single(Directory.GetFiles(dir));
    }

    [Fact]
    public void OverwritesExisting_AndReplacesStaleTmp()
    {
        var p = Path.Combine(dir, "a.jpg");
        File.WriteAllBytes(p, new byte[] { 9, 9, 9, 9 });
        File.WriteAllBytes(p + ".tmp", new byte[] { 7 });
        LauncherLogic.WriteBytesAtomic(p, new byte[] { 5 });
        Assert.Equal(new byte[] { 5 }, File.ReadAllBytes(p));
        Assert.False(File.Exists(p + ".tmp"));
    }
}

public class PruneTmpTests
{
    static readonly DateTime Now = new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);
    static readonly TimeSpan Age = TimeSpan.FromDays(30);
    static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    static (string, DateTime, long) F(string n, double minutesOld, long len) => (n, Now.AddMinutes(-minutesOld), len);

    [Fact]
    public void StaleTmp_IsSelected_FreshTmp_IsKept()
    {
        var files = new[] { F("old.jpg.tmp", 61, 10), F("new.jpg.tmp", 30, 10), F("ok.jpg", 5, 10) };
        Assert.Equal(new[] { "old.jpg.tmp" }, LauncherLogic.SelectPrune(files, Now, Age, 1000, Hour));
    }

    [Fact]
    public void TmpExactlyAtAge_IsKept()
        => Assert.Empty(LauncherLogic.SelectPrune(new[] { F("x.tmp", 60, 10) }, Now, Age, 1000, Hour));

    [Fact]
    public void WithoutStaleTmpAge_BehaviourIsUnchanged()
        => Assert.Empty(LauncherLogic.SelectPrune(new[] { F("old.jpg.tmp", 600, 10) }, Now, Age, 1000));

    [Fact]
    public void StaleTmpDoesNotCountTowardCap()
    {
        // 900 bytes of stale tmp must not push the real files (600 <= cap 1000) into deletion
        var files = new[] { F("big.tmp", 120, 900), F("a.jpg", 20, 300), F("b.jpg", 10, 300) };
        Assert.Equal(new[] { "big.tmp" }, LauncherLogic.SelectPrune(files, Now, Age, 1000, Hour));
    }

    [Fact]
    public void TmpMatchIsCaseInsensitive_AndOnlyBySuffix()
    {
        var files = new[] { F("A.JPG.TMP", 120, 10), F("tmp.jpg", 120, 10), F("live-movie.json.tmp", 120, 10) };
        Assert.Equal(new[] { "A.JPG.TMP", "live-movie.json.tmp" }.OrderBy(x => x), LauncherLogic.SelectPrune(files, Now, Age, 1000, Hour).OrderBy(x => x));
    }

    [Fact]
    public void RegularPruningStillAppliesAfterTmp()
    {
        var files = new[] { F("t.tmp", 120, 10), F("old.jpg", 60 * 24 * 31, 10), F("new.jpg", 5, 10) };
        Assert.Equal(new[] { "t.tmp", "old.jpg" }, LauncherLogic.SelectPrune(files, Now, Age, 1000, Hour));
    }
}

public class MayRetryTests
{
    static readonly TimeSpan Cool = TimeSpan.FromMinutes(5);
    static TimeSpan T(double s) => TimeSpan.FromSeconds(s);

    [Theory]
    [InlineData(100, 100, false)]      // just failed
    [InlineData(100, 399, false)]      // 299 s later
    [InlineData(100, 400, true)]       // exactly the cool-down
    [InlineData(100, 5000, true)]
    [InlineData(100, 50, true)]        // "now" earlier than the failure: do not block
    public void Decision(double failedAt, double now, bool expected)
        => Assert.Equal(expected, LauncherLogic.MayRetry(T(failedAt), T(now), Cool));

    [Fact]
    public void ZeroCoolDown_AlwaysAllows() => Assert.True(LauncherLogic.MayRetry(T(10), T(10), TimeSpan.Zero));
}
