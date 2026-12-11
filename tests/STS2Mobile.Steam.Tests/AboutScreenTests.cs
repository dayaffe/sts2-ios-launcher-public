using STS2Mobile.Launcher;

namespace STS2Mobile.Steam.Tests;

public sealed class AboutScreenTests
{
    [Fact]
    public void NoticesCreditOnlyShippedFontsAndIncludeHarmony()
    {
        var notices = AboutScreen.Notices;

        Assert.DoesNotContain(notices, item => item.Component.Contains("Grenze", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(notices, item => item.Component == "Atkinson Hyperlegible typefaces" && item.License == "SIL OFL 1.1");

        int cecilIndex = -1, harmonyIndex = -1, astcIndex = -1;
        for (int i = 0; i < notices.Count; i++)
        {
            if (notices[i].Component.Contains("Mono.Cecil", StringComparison.Ordinal)) cecilIndex = i;
            if (notices[i].Component.Contains("Harmony 2.4.2", StringComparison.Ordinal)) harmonyIndex = i;
            if (notices[i].Component == "astc-encoder") astcIndex = i;
        }

        Assert.True(cecilIndex >= 0 && harmonyIndex > cecilIndex && astcIndex > harmonyIndex);
        var harmony = notices[harmonyIndex];
        Assert.Contains("Lib.Harmony", harmony.Component);
        Assert.Contains("MonoMod", harmony.Component);
        Assert.Contains("Iced", harmony.Component);
        Assert.Equal("MIT", harmony.License);
    }

    [Fact]
    public void StatusIncludesVersionWhenKnown()
    {
        Assert.StartsWith("STS2 Mobile 1.4.0 (build 42)\n", AboutScreen.Status(("1.4.0", "42")));
        Assert.StartsWith("STS2 Mobile\n", AboutScreen.Status(null));
    }
}
