using OCP.Plugin.Runtime;

namespace OCP.Plugins.Tests;

/// <summary>Plugins' own ribbon tabs (API 1.3).</summary>
public class PluginRibbonTests
{
    private static readonly string[] OcpTabs = ["Math", "Insert", "Format", "Page Layout", "Report", "View"];

    [Theory]
    [InlineData("Structure", "Structure")]
    [InlineData("  Structure ", "Structure")]
    [InlineData(null, "Plugins")]
    [InlineData("", "Plugins")]
    [InlineData("Plugins", "Plugins")]
    [InlineData("Math", "Plugins")]          // OCP's own tabs stay OCP's
    [InlineData("page layout", "Plugins")]
    [InlineData("A tab name far too long for the ribbon", "Plugins")]
    [InlineData("Line\nbreak", "Plugins")]
    public void A_command_goes_on_the_tab_it_names_when_it_can(string? requested, string tab) =>
        Assert.Equal(tab, PluginRibbon.TabOf(requested, OcpTabs));

    [Fact]
    public void A_plugins_library_goes_on_its_commands_tab()
    {
        Assert.Equal("Structure", PluginRibbon.LibraryTab(["Plugins", "Structure", "Structure"]));
        Assert.Equal("Plugins", PluginRibbon.LibraryTab(["Plugins"]));
        Assert.Equal("Plugins", PluginRibbon.LibraryTab([]));   // functions only: on the Plugins tab
    }
}
