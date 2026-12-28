using DesktopOrganizer.Infrastructure;

namespace DesktopOrganizer.Tests;

public sealed class ShortcutFeaturesTests
{
    [Fact]
    public void SearchMatchesAllWordsAndRanksThePrefixFirst()
    {
        ProgramShortcut[] items =
        [
            new("Legacy WinSCP Client", "legacy.lnk"),
            new("WinSCP Client", "winscp.lnk"),
            new("WinSCP Manual", "help.lnk"),
            new("Калькулятор", "calculator.lnk")
        ];
        Assert.Equal(["winscp.lnk", "legacy.lnk"], ProgramShortcutSearch.Match(items, "winscp client").Select(x => x.Path));
        Assert.Equal("calculator.lnk", Assert.Single(ProgramShortcutSearch.Match(items, "КАЛЬК")).Path);
        Assert.Empty(ProgramShortcutSearch.Match(items, "Vortex"));
    }

    [Fact]
    public void MoveKeepsIdenticalOriginalInTheBackupAndCommitsPersonalPath()
    {
        using var root = new TestDirectory();
        var (migration, shared, personal) = Arrange(root.DirectoryPath);
        string? assigned = null;
        Assert.True(migration.Move(shared, path => { assigned = path; return true; }));
        Assert.Equal(personal, assigned);
        Assert.False(File.Exists(shared));
        Assert.Equal("fixture", File.ReadAllText(personal));
        var original = Assert.Single(Directory.EnumerateFiles(
            Path.Combine(root.DirectoryPath, "shared-shortcut-backups"), "*.lnk", SearchOption.AllDirectories));
        Assert.Equal("fixture", File.ReadAllText(original));
    }

    [Fact]
    public void FailedSaveKeepsSharedShortcutAndRemovesOnlyTheNewCopy()
    {
        using var root = new TestDirectory();
        var (migration, shared, personal) = Arrange(root.DirectoryPath);
        Assert.False(migration.Move(shared, _ => false));
        Assert.Equal("fixture", File.ReadAllText(shared));
        Assert.False(File.Exists(personal));
    }

    [Fact]
    public void ExistingPersonalShortcutIsNeverOverwritten()
    {
        using var root = new TestDirectory();
        var (migration, shared, personal) = Arrange(root.DirectoryPath);
        File.WriteAllText(personal, "existing");
        var writes = 0;
        Assert.Throws<IOException>(() => migration.Move(shared, _ => { writes++; return true; }));
        Assert.Equal(0, writes);
        Assert.Equal("existing", File.ReadAllText(personal));
        Assert.Equal("fixture", File.ReadAllText(shared));
    }

    [Theory]
    [InlineData("Prepared")]
    [InlineData("Copied")]
    [InlineData("Verified")]
    [InlineData("Assigned")]
    [InlineData("Archived")]
    public void MigrationResumesPerFileAcrossCheckpoints(string phase)
    {
        using var root = new TestDirectory();
        var (_, source, destination) = Arrange(root.DirectoryPath);
        var initial = new SharedShortcutMigration(Path.GetDirectoryName(source)!, Path.GetDirectoryName(destination)!, root.DirectoryPath)
        {
            Checkpoint = name => { if (name == phase) throw new IOException("interrupted"); }
        };
        var assigned = source;
        Assert.Throws<IOException>(() => initial.Move(source, path => { assigned = path; return true; }));
        Assert.Equal("fixture", File.ReadAllText(assigned));
        var restarted = new SharedShortcutMigration(Path.GetDirectoryName(source)!, Path.GetDirectoryName(destination)!, root.DirectoryPath);
        if (phase != "Archived")
        {
            Assert.Equal(source, restarted.Candidate(assigned));
            Assert.True(restarted.Move(source, path => { assigned = path; return true; }));
        }
        Assert.Equal(destination, assigned);
        Assert.False(File.Exists(source));
        Assert.Equal("fixture", File.ReadAllText(destination));
        Assert.Null(restarted.Candidate(destination));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(root.DirectoryPath, "shared-shortcut-backups"), "*.lnk", SearchOption.AllDirectories));
    }

    [Fact]
    public void ByteIdenticalReplacementAfterConfirmationIsNotTheOriginal()
    {
        using var root = new TestDirectory();
        var (migration, shared, personal) = Arrange(root.DirectoryPath);
        var confirmation = migration.Capture(shared);
        File.Move(shared, shared + ".old");
        File.Copy(shared + ".old", shared);
        Assert.Throws<IOException>(() => migration.Move(confirmation, _ => true));
        Assert.True(File.Exists(shared));
        Assert.False(File.Exists(personal));
    }

    [Fact]
    public void ReplacementOfAssignedDestinationBlocksSourceDisposition()
    {
        using var root = new TestDirectory();
        var (migration, shared, personal) = Arrange(root.DirectoryPath);
        Assert.Throws<IOException>(() => migration.Move(shared, _ => throw new IOException("commit uncertain")));
        File.Move(personal, personal + ".old");
        File.Copy(personal + ".old", personal);
        Assert.Throws<IOException>(() => migration.Move(shared, _ => true));
        Assert.True(File.Exists(shared));
        Assert.True(File.Exists(personal));
    }

    private static (SharedShortcutMigration Service, string Shared, string Personal) Arrange(string root)
    {
        var shared = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;
        var personal = Directory.CreateDirectory(Path.Combine(root, "personal")).FullName;
        var source = Path.Combine(shared, "Demo.lnk");
        File.WriteAllText(source, "fixture");
        return (new SharedShortcutMigration(shared, personal, root), source, Path.Combine(personal, "Demo.lnk"));
    }
}
