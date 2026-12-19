using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

public class NightDimTests
{
    [Theory]
    [InlineData("off", 23, false)]
    [InlineData(null, 23, false)]
    [InlineData("nonsense", 23, false)]
    [InlineData("always", 12, true)]
    [InlineData("22-7", 21, false)]
    [InlineData("22-7", 22, true)]
    [InlineData("22-7", 0, true)]
    [InlineData("22-7", 6, true)]
    [InlineData("22-7", 7, false)]
    [InlineData("22-7", 12, false)]
    [InlineData("20-6", 19, false)]
    [InlineData("20-6", 20, true)]
    [InlineData("20-6", 5, true)]
    [InlineData("20-6", 6, false)]
    public void Active_WindowRunsPastMidnight(string schedule, int hour, bool on) => Assert.Equal(on, NightDim.Active(schedule, hour));

    [Fact]
    public void Shows_NotOverLiveTvInFullScreen_UnlessTheSaverIsUp()
    {
        Assert.True(NightDim.Shows("always", 12, false, false));
        Assert.False(NightDim.Shows("always", 12, true, false));
        Assert.True(NightDim.Shows("always", 12, true, true));
        Assert.True(NightDim.Shows("always", 12, false, true));
        Assert.False(NightDim.Shows("22-7", 12, false, true));
        Assert.False(NightDim.Shows("off", 23, false, false));
    }

    [Fact]
    public void NextSchedule_GoesRoundEveryChoice()
    {
        string s = null;                                         // prefs saved before the setting existed: off
        var seen = new List<string>();
        for (int i = 0; i < 4; i++) { s = NightDim.NextSchedule(s); seen.Add(s); }
        Assert.Equal(new[] { "22-7", "20-6", "always", "off" }, seen);
    }

    [Fact]
    public void Level_DefaultIsMedium_AndEachLevelIsDarker()
    {
        Assert.Equal("medium", NightDim.Level(null));
        Assert.Equal("medium", NightDim.Level("nonsense"));
        string l = null;
        var seen = new List<string>();
        for (int i = 0; i < 3; i++) { l = NightDim.NextLevel(l); seen.Add(l); }
        Assert.Equal(new[] { "high", "low", "medium" }, seen);
        Assert.True(0 < NightDim.Opacity("low") && NightDim.Opacity("low") < NightDim.Opacity("medium"));
        Assert.True(NightDim.Opacity("medium") < NightDim.Opacity("high") && NightDim.Opacity("high") < 0.7f);
        Assert.Equal(NightDim.Opacity("medium"), NightDim.Opacity(null));
    }
}
