using OCP.Core.Documents;
using OCP.Core.Persistence;

namespace OCP.Tests.Core;

public sealed class RecoveryStoreTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("engcal-recovery-");

    public void Dispose() => _directory.Delete(recursive: true);

    private static WorksheetDocument Document(string content) =>
        new([new Region(RegionId.New(), RegionKind.Math, 40, 40, content)]);

    [Fact]
    public void Saves_lists_and_deletes_copies()
    {
        var store = new RecoveryStore(_directory.FullName);

        store.Save("session-1", Document("a"), @"C:\work\beam.engcal");
        store.Save("session-2", Document("b"), originalPath: null);

        var entries = store.List();
        Assert.Equal(2, entries.Count);
        var first = Assert.Single(entries, e => e.Key == "session-1");
        Assert.Equal(@"C:\work\beam.engcal", first.OriginalPath);
        Assert.Equal("a", WorksheetFile.LoadFromFile(first.FilePath).Document.Regions[0].Content);

        store.Delete("session-1");
        Assert.Equal(["session-2"], store.List().Select(e => e.Key));
    }

    [Fact]
    public void A_later_save_replaces_the_session_copy()
    {
        var store = new RecoveryStore(_directory.FullName);

        store.Save("session", Document("old"), null);
        store.Save("session", Document("new"), null);

        var entry = Assert.Single(store.List());
        Assert.Equal("new", WorksheetFile.LoadFromFile(entry.FilePath).Document.Regions[0].Content);
    }

    [Fact]
    public void Skips_incomplete_or_damaged_copies()
    {
        var store = new RecoveryStore(_directory.FullName);
        store.Save("good", Document("a"), null);
        File.WriteAllText(Path.Combine(_directory.FullName, "orphan.engcal"), "no info file");
        File.WriteAllText(Path.Combine(_directory.FullName, "damaged.engcal"), "x");
        File.WriteAllText(Path.Combine(_directory.FullName, "damaged.json"), "{ not json");

        Assert.Equal(["good"], store.List().Select(e => e.Key));
    }

    [Fact]
    public void A_missing_folder_has_no_copies()
    {
        Assert.Empty(new RecoveryStore(Path.Combine(_directory.FullName, "absent")).List());
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData(@"..\escape")]
    [InlineData("")]
    [InlineData("a b")]
    public void Rejects_keys_that_are_not_plain_names(string key)
    {
        var store = new RecoveryStore(_directory.FullName);

        Assert.Throws<ArgumentException>(() => store.Save(key, Document("a"), null));
    }
}
