using System.Text.RegularExpressions;
using DesktopOrganizer.Infrastructure.Interop;

namespace DesktopOrganizer.Tests;

public sealed class ReleaseDocumentationTests
{
    private static string Root()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "DesktopOrganizer.sln")))
            folder = folder.Parent;
        return folder?.FullName ?? throw new DirectoryNotFoundException("Missing source tree.");
    }

    [Fact]
    public void CurrentGuideMatchesNativeCapacityAndRecoveryOptions()
    {
        var root = Root();
        var guide = File.ReadAllText(Path.Combine(root, "README.md"));
        Assert.Contains($"{ShellHookBridge.MaxFences} группы / groups", guide);
        Assert.Contains($"{ShellHookBridge.MaxItems} значков / items", guide);
        Assert.Contains("DesktopOrganizer.ShellHook.dll", guide);
        Assert.Contains("Neutral Graphite Dark", guide);
        Assert.Contains("Neutral Light", guide);
        Assert.DoesNotContain("Forest UI", guide);
        foreach (var archive in new[] { "UI-FOREST.md", "UI-DESIGN-MAGICPATH.md" })
            Assert.Contains("Архив / Archive", File.ReadAllText(Path.Combine(root, "docs", archive)));
        var recovery = File.ReadAllText(Path.Combine(root, "docs", "RECOVERY.md"));
        Assert.Contains("--RestoreHidden=true", recovery);
        Assert.Contains("--StorageDirectory", recovery);
        foreach (var code in new[] { 0, 1, 2 }) Assert.Contains($"| {code} |", recovery);
    }

    [Fact]
    public void SourceGuideLinksResolveWithoutLocalUserAssets()
    {
        var root = Root();
        foreach (var relative in new[] { "README.md", "ROADMAP.md", "docs/RECOVERY.md",
            "docs/RELEASE-CHECKLIST.md", "src/DesktopOrganizer.App/Assets/Branding/README.md" })
        {
            var path = Path.Combine(root, relative);
            // A PowerShell cast such as [xml](Get-Content ...) is not a Markdown link.
            var contents = Regex.Replace(File.ReadAllText(path), "```.*?```", "", RegexOptions.Singleline);
            foreach (Match link in Regex.Matches(contents, @"\[[^\]\r\n]+\]\((?!https?://|#)([^)#]+)"))
            {
                var target = Path.GetFullPath(link.Groups[1].Value, Path.GetDirectoryName(path)!);
                Assert.StartsWith(root + Path.DirectorySeparatorChar, target, StringComparison.OrdinalIgnoreCase);
                Assert.True(File.Exists(target), $"{relative} links to missing {target}.");
            }
        }
    }
}
