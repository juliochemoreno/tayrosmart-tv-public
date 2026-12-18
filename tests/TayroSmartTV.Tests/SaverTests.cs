using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

public class SaverTests
{
    [Theory]
    [InlineData(-1, 10, 600)]     // prefs from before SaverSec: minutes rule
    [InlineData(-1, 0, 0)]        // and off stays off
    [InlineData(15, 10, 15)]      // a chosen value wins
    [InlineData(0, 10, 0)]        // off chosen
    public void DelaySec_OldAndNewPrefs(int sec, int min, int expected) => Assert.Equal(expected, SaverLogic.DelaySec(sec, min));

    [Fact]
    public void NextDelay_CyclesThroughEveryChoiceBackToOff()
    {
        var seen = new List<int>();
        int v = 0;
        do { v = SaverLogic.NextDelay(v); seen.Add(v); } while (v != 0 && seen.Count < 20);
        Assert.Equal(new[] { 15, 30, 60, 300, 600, 1200, 0 }, seen);
        Assert.Equal(15, SaverLogic.NextDelay(120));     // a value not in the list starts again at the shortest
    }

    [Theory]
    [InlineData(15, "15 s")]
    [InlineData(30, "30 s")]
    [InlineData(60, "1 min")]
    [InlineData(1200, "20 min")]
    public void DelayText(int sec, string expected) => Assert.Equal(expected, SaverLogic.DelayText(sec));

    [Theory]
    [InlineData(null, true, "aerials")]
    [InlineData(null, false, "wallpaper")]
    [InlineData("art", true, "art")]
    [InlineData("wallpaper", true, "wallpaper")]
    [InlineData("bogus", false, "wallpaper")]
    public void Show_FollowsOldSwitchUntilChosen(string show, bool video, string expected) => Assert.Equal(expected, SaverLogic.Show(show, video));

    [Fact]
    public void ParseArt_KeepsGoodLinesOnly()
    {
        var list = SaverLogic.ParseArt(new[]
        {
            "Museum\tA title\tAn Artist\t1873\t1263\t835\thttps://example.org/a.jpg\thttps://example.org/a",
            "Museum\tNo size\tX\t1900\t\t835\thttps://example.org/b.jpg\t",
            "Museum\tPlain http\tX\t1900\t100\t50\thttp://example.org/c.jpg\t",
            "too\tshort",
            "",
            null
        });
        var a = Assert.Single(list);
        Assert.Equal("A title", a.Title);
        Assert.Equal(1263, a.Width);
        Assert.Equal(835, a.Height);
        Assert.Equal("https://example.org/a", a.Page);
    }

    [Fact]
    public void ShippedList_ParsesWhole()
    {
        string dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "app", "res", "art.tsv"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var lines = File.ReadAllLines(Path.Combine(dir, "app", "res", "art.tsv"));
        var list = SaverLogic.ParseArt(lines);
        Assert.Equal(lines.Length, list.Count);
        Assert.True(list.Count >= 40);
        Assert.All(list, a => Assert.True(a.Width > a.Height, a.Title));
        Assert.Equal(list.Count, list.Select(a => a.Image).Distinct().Count());
    }

    // The well-known works (The Met, the Art Institute of Chicago): landscape, each picture once, none already in art.tsv,
    // and every Chicago link sent with the header its image server asks for.
    [Fact]
    public void ShippedFamousList_ParsesWhole()
    {
        string dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "app", "res", "art-famous.tsv"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var lines = File.ReadAllLines(Path.Combine(dir, "app", "res", "art-famous.tsv"));
        var list = SaverLogic.ParseArt(lines);
        Assert.Equal(lines.Length, list.Count);
        Assert.True(list.Count >= 40);
        Assert.All(list, a => Assert.True(a.Width > a.Height, a.Title));
        Assert.Equal(list.Count, list.Select(a => a.Image).Distinct().Count());
        var cleveland = SaverLogic.ParseArt(File.ReadAllLines(Path.Combine(dir, "app", "res", "art.tsv"))).Select(a => a.Image).ToHashSet();
        Assert.DoesNotContain(list, a => cleveland.Contains(a.Image));
        Assert.All(list.Where(a => a.Image.Contains("artic.edu")), a => Assert.NotNull(SaverLogic.ArtHeader(a.Image)));
    }

    [Theory]
    [InlineData("https://www.artic.edu/iiif/2/abc/full/1686,/0/default.jpg", true)]
    [InlineData("https://images.metmuseum.org/CRDImages/ep/original/DT1567.jpg", false)]
    [InlineData("https://openaccess-cdn.clevelandart.org/1927.1984/1927.1984_print.jpg", false)]
    [InlineData("https://notartic.edu.example.com/a.jpg", false)]
    [InlineData("not a link", false)]
    public void ArtHeader_OnlyChicagoNeedsOne(string url, bool needs)
    {
        var h = SaverLogic.ArtHeader(url);
        Assert.Equal(needs, h != null);
        if (needs) Assert.Equal("AIC-User-Agent", h.Value.name);
    }

    [Fact]
    public void ParseAerials_KeepsLinesWithALink()
    {
        var list = SaverLogic.ParseAerials(new[] { "Hawaii\taerial\tday\thttp://example.org/a.mov", "Hawaii\taerial\tday", "x\ty\tz\tnot-a-link", "", null });
        Assert.Equal("http://example.org/a.mov", Assert.Single(list)[3]);
    }

    // The TV cannot check Apple's HTTPS certificate (sylvan.apple.com), so every shipped clip must be plain HTTP.
    [Fact]
    public void ShippedAerials_AllPlainHttp()
    {
        string dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "app", "res", "aerials.tsv"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var lines = File.ReadAllLines(Path.Combine(dir, "app", "res", "aerials.tsv"));
        var list = SaverLogic.ParseAerials(lines);
        Assert.Equal(lines.Length, list.Count);
        Assert.True(list.Count >= 40);
        Assert.All(list, f => Assert.StartsWith("http://", f[3]));
        Assert.Equal(list.Count, list.Select(f => f[3]).Distinct().Count());
    }

    [Theory]
    [InlineData(3400, 2247, 1920, 1080, 1920, 1269)]  // narrower than the screen: top and bottom cut
    [InlineData(4000, 1950, 1920, 1080, 2216, 1080)]  // wider: the sides cut
    [InlineData(3840, 2160, 1920, 1080, 1920, 1080)]  // same shape: nothing cut
    [InlineData(0, 0, 1920, 1080, 1920, 1080)]        // unknown size: the screen
    public void Cover_FillsTheScreenKeepingProportions(int w, int h, int bw, int bh, int ew, int eh)
    {
        var (cw, ch) = SaverLogic.Cover(w, h, bw, bh);
        Assert.Equal(ew, cw);
        Assert.Equal(eh, ch);
    }

    [Fact]
    public void ArtToDrop_KeepsNewestAndInUse_IgnoresOtherFiles()
    {
        var t0 = new DateTime(2026, 12, 18, 0, 0, 0, DateTimeKind.Utc);
        var files = new List<(string, DateTime)>
        {
            ("art-a.jpg", t0.AddMinutes(1)), ("art-b.jpg", t0.AddMinutes(2)), ("art-c.jpg", t0.AddMinutes(3)),
            ("art-d.jpg", t0.AddMinutes(4)), ("shelf.jpg", t0)
        };
        Assert.Equal(new[] { "art-b.jpg", "art-a.jpg" }, SaverLogic.ArtToDrop(files, 2, null));
        Assert.Equal(new[] { "art-b.jpg" }, SaverLogic.ArtToDrop(files, 2, new HashSet<string> { "art-a.jpg" }));
        Assert.Empty(SaverLogic.ArtToDrop(files, 4, null));
    }

    [Fact]
    public void ExtendDeck_EachWorkOncePerRound_NoRepeatAtTheSeam()
    {
        for (int seed = 0; seed < 200; seed++)
        {
            var rng = new Random(seed);
            var deck = new List<int>();
            for (int round = 0; round < 3; round++) SaverLogic.ExtendDeck(deck, 5, rng);
            Assert.Equal(15, deck.Count);
            for (int r = 0; r < 3; r++) Assert.Equal(Enumerable.Range(0, 5), deck.Skip(r * 5).Take(5).OrderBy(i => i));
            for (int i = 1; i < deck.Count; i++) Assert.NotEqual(deck[i - 1], deck[i]);
        }
        var one = new List<int>();
        SaverLogic.ExtendDeck(one, 1, new Random(1));
        SaverLogic.ExtendDeck(one, 1, new Random(1));
        Assert.Equal(new[] { 0, 0 }, one);   // a single work has no other choice
    }

    [Theory]
    [InlineData(null, "wall")]
    [InlineData("", "wall")]
    [InlineData("gold", "wall")]
    [InlineData("mat", "mat")]
    [InlineData("none", "none")]
    public void Frame_UnknownIsTheGalleryWall(string pref, string frame) => Assert.Equal(frame, SaverLogic.Frame(pref));

    [Fact]
    public void NextFrame_GoesRoundEveryStyle()
    {
        string f = null;
        var seen = new List<string>();
        for (int i = 0; i < 4; i++) { f = SaverLogic.NextFrame(f); seen.Add(f); }
        Assert.Equal(new[] { "mat", "darkmat", "none", "wall" }, seen);
    }

    [Fact]
    public void ArtPlace_Wall_WholeWorkInsideTheMargins()
    {
        var (x, y, w, h, edge) = SaverLogic.ArtPlace("wall", 3400, 2247, 1920, 1080);
        Assert.Equal(3400.0 / 2247, (double)w / h, 2);          // its own shape, nothing cropped
        Assert.True(edge > 0);
        Assert.True(x - edge >= 173 && y - edge >= 115);         // 9 % and 6 % of the width round the frame
        Assert.InRange(1920 - x - w - x, 0, 1);                  // centred
        Assert.InRange(1080 - y - h - y, 0, 1);
    }

    [Fact]
    public void ArtPlace_PortraitWork_FitsByHeight()
    {
        var (_, y, w, h, edge) = SaverLogic.ArtPlace("wall", 800, 1000, 1920, 1080);
        Assert.Equal(1080 - 2 * 115 - 2 * edge, h);
        Assert.InRange(w, (int)(h * 0.8), (int)(h * 0.8) + 1);
        Assert.Equal(115 + edge, y);
    }

    [Fact]
    public void ArtPlace_Mat_HasAThinBevel_None_CoversTheScreen()
    {
        var mat = SaverLogic.ArtPlace("mat", 3400, 2247, 1920, 1080);
        Assert.True(mat.edge > 0 && mat.edge < 6);
        Assert.True(mat.h > SaverLogic.ArtPlace("wall", 3400, 2247, 1920, 1080).h);   // a mat leaves the work more room than the wall
        var none = SaverLogic.ArtPlace("none", 3400, 2247, 1920, 1080);
        Assert.Equal(SaverLogic.Cover(3400, 2247, 1920, 1080), (none.w, none.h));
        Assert.Equal(0, none.edge);
    }
}
