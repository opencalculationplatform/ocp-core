using OCP.Plugin.Abstractions;

namespace OCP.Plugins.Tests;

/// <summary>Drawn command icons (API 1.2): only path data is drawn.</summary>
public class PluginIconTests
{
    [Fact]
    public void Path_data_on_the_grid_is_an_icon()
    {
        var icon = PluginIcon.Of(new IconPath("M 4 20 H 28 V 24 H 4 Z", IconStyle.Shape), new IconPath("M16 4 L 16 18", IconStyle.Accent),
            new IconPath("M 2 16 A 1.5 1.5 0 1 0 5 16 Z", IconStyle.Solid), new IconPath("m 1e1 2.5 c 1 1 2 2 3 3 z"));

        Assert.Null(icon.Validate());
    }

    [Theory]
    [InlineData("<svg><script>alert(1)</script></svg>")]
    [InlineData("M 0 0 L url(http://x)")]
    [InlineData("F1 M 0 0 L 1 1")]   // WPF's fill rule prefix is not SVG path data
    [InlineData("   ")]
    public void Anything_but_path_data_is_refused(string data) =>
        Assert.NotNull(PluginIcon.Of(new IconPath(data)).Validate());

    [Fact]
    public void An_icon_has_a_path_or_a_few_and_none_too_long()
    {
        Assert.NotNull(new PluginIcon([]).Validate());
        Assert.NotNull(new PluginIcon(Enumerable.Repeat(new IconPath("M 0 0 H 1"), PluginIcon.MaxPaths + 1).ToList()).Validate());
        Assert.NotNull(PluginIcon.Of(new IconPath("M 0 0 " + string.Concat(Enumerable.Repeat("L 1 1 ", 800)))).Validate());
    }

    [Fact]
    public void The_plugin_api_is_version_1_5() => Assert.Equal(new Version(1, 5), PluginApi.Version);
}
