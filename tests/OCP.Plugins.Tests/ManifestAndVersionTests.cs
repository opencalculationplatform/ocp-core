using System.Text.Json.Nodes;
using OCP.Plugin.Abstractions;
using OCP.Plugin.Runtime;

namespace OCP.Plugins.Tests;

public class ManifestAndVersionTests
{
    private static JsonObject Valid() => new()
    {
        ["manifestVersion"] = 1,
        ["id"] = "com.example.hvac",
        ["name"] = "HVAC",
        ["version"] = "1.2.3",
        ["description"] = "Ducts.",
        ["publisher"] = new JsonObject { ["name"] = "Example Ltd", ["url"] = "https://example.com" },
        ["apiVersion"] = "1.0",
        ["entry"] = new JsonObject { ["assembly"] = "Example.Hvac.dll", ["type"] = "Example.Hvac.HvacPlugin" },
        ["dependencies"] = new JsonArray(new JsonObject { ["id"] = "ocp.structural-engineering", ["version"] = "^0.1.0" }),
        ["permissions"] = new JsonArray("network"),
        ["categories"] = new JsonArray("Mechanical Engineering"),
    };

    private static ManifestReadResult Read(Action<JsonObject>? change = null)
    {
        var json = Valid();
        change?.Invoke(json);
        return ManifestReader.Read(json.ToJsonString());
    }

    [Fact]
    public void Reads_a_valid_manifest()
    {
        var manifest = Read().Manifest!;

        Assert.Equal("com.example.hvac", manifest.Id);
        Assert.Equal(new Version(1, 0), manifest.ApiVersion);
        Assert.Equal("Example.Hvac.HvacPlugin", manifest.Entry.Type);
        Assert.Equal("^0.1.0", Assert.Single(manifest.Dependencies).Version);
        Assert.Equal([PluginPermissions.Network], manifest.Permissions);
        Assert.Equal(PluginEditions.Community, manifest.Edition);
    }

    [Theory]
    [InlineData("id", "Com.Example", "id")]
    [InlineData("id", "a", "id")]
    [InlineData("version", "1.2", "semantic version")]
    [InlineData("apiVersion", "1", "major.minor")]
    [InlineData("edition", "gold", "edition")]
    public void Rejects_invalid_values(string property, string value, string expected)
    {
        var result = Read(json => json[property] = value);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains(expected));
    }

    [Theory]
    [InlineData("../evil.dll")]
    [InlineData(@"C:\evil.dll")]
    [InlineData("evil.exe")]
    public void The_entry_assembly_is_a_dll_in_the_plugins_folder(string assembly)
    {
        var result = Read(json => json["entry"]!["assembly"] = assembly);

        Assert.Contains(result.Errors, e => e.Contains("entry.assembly"));
    }

    [Fact]
    public void Lists_every_missing_field()
    {
        var result = ManifestReader.Read("{}");

        foreach (var field in new[] { "manifestVersion", "id", "name", "version", "description", "publisher", "apiVersion", "entry" })
            Assert.Contains(result.Errors, e => e.StartsWith(field));
    }

    [Fact]
    public void Rejects_unknown_permissions_and_self_dependencies()
    {
        var result = Read(json =>
        {
            json["permissions"] = new JsonArray("kernel");
            json["dependencies"] = new JsonArray(new JsonObject { ["id"] = "com.example.hvac", ["version"] = "1.0.0" });
        });

        Assert.Contains(result.Errors, e => e.Contains("kernel"));
        Assert.Contains(result.Errors, e => e.Contains("itself"));
    }

    [Fact]
    public void Rejects_what_is_not_json_or_a_newer_manifest_format()
    {
        Assert.Contains("not valid JSON", ManifestReader.Read("{ id: ").Errors[0]);
        Assert.Contains(Read(json => json["manifestVersion"] = 2).Errors, e => e.Contains("manifestVersion 2"));
    }

    [Theory]
    [InlineData("1.0.0", "1.0.1", -1)]
    [InlineData("1.10.0", "1.9.9", 1)]
    [InlineData("1.0.0-beta", "1.0.0", -1)]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.10", -1)]
    [InlineData("1.0.0-alpha", "1.0.0-beta", -1)]
    [InlineData("2.0.0+build.5", "2.0.0", 0)]
    public void Orders_semantic_versions(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(SemanticVersion.Parse(a).CompareTo(SemanticVersion.Parse(b))));

    [Theory]
    [InlineData("1.2.0", "1.2.0", true)]
    [InlineData("1.2.0", "1.2.1", false)]
    [InlineData(">=1.2.0", "3.0.0", true)]
    [InlineData(">=1.2.0", "1.1.9", false)]
    [InlineData("^1.2.0", "1.9.0", true)]
    [InlineData("^1.2.0", "2.0.0", false)]
    [InlineData("^0.3.0", "0.3.5", true)]
    [InlineData("^0.3.0", "0.4.0", false)]
    public void Version_ranges_include_what_they_say(string range, string version, bool included) =>
        Assert.Equal(included, VersionRange.TryParse(range)!.Includes(SemanticVersion.Parse(version)));

    [Fact]
    public void The_api_accepts_older_minor_versions_only()
    {
        Assert.True(PluginApi.Supports(new Version(1, 0)));
        Assert.False(PluginApi.Supports(new Version(1, PluginApi.Version.Minor + 1)));
        Assert.False(PluginApi.Supports(new Version(2, 0)));
        Assert.False(PluginApi.Supports(new Version(0, 9)));
    }
}
