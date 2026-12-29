using DesktopOrganizer.Infrastructure;
using DesktopOrganizer.Infrastructure.Interop;
using DesktopOrganizer.Infrastructure.Storage;
using Microsoft.Extensions.Logging;
using Serilog;

namespace DesktopOrganizer.Tests;

public sealed class PrivacyTests
{
    [Fact]
    public void RollingFilesDoNotRenderScopesMessagesPathsOrNestedExceptions()
    {
        using var root = new TestDirectory();
        const string marker = "sensitive-private-928";
        var profile = Path.Combine(root.DirectoryPath, marker);
        Directory.CreateDirectory(profile);
        using (var logger = new LoggerConfiguration().WriteTo.File(new OperationalLogFormatter(),
            Path.Combine(root.DirectoryPath, "test-.log"), rollingInterval: RollingInterval.Day, fileSizeLimitBytes: 512,
            rollOnFileSizeLimit: true, retainedFileCountLimit: 14).CreateLogger())
        using (var factory = LoggerFactory.Create(b => b.AddSerilog(logger)))
        {
            for (var i = 0; i < 10; i++)
            {
                var cause = new IOException(profile + "\\file.lnk");
                logger.ForContext("SourceContext", marker).ForContext("Count", marker).ForContext("Path", profile)
                    .Error(new UnauthorizedAccessException(marker, cause), "Desktop icon snapshot {Group} {Error}", marker, marker);
            }
            logger.Information("Auto-sort seen={Seen} matched={Matched} assigned={Assigned} skipped={Skipped} completed={Completed}",
                10, 3, 2, 8, true);
            logger.Information("Fence animation {PositionSample} {ExplicitSetWindowPosCount} {ExplicitSetWindowPosMilliseconds}", 1, 0, 0.0);
            logger.Error(new DllNotFoundException(profile), "Native Explorer ShellHook unavailable");
            File.WriteAllText(Path.Combine(profile, "fences.json"), "{" + marker);
            new JsonFenceStore(profile, factory.CreateLogger<JsonFenceStore>()).Load();
        }
        var files = Directory.GetFiles(root.DirectoryPath, "*.log");
        Assert.True(files.Length > 1);
        var output = string.Join("", files.Select(File.ReadAllText));
        Assert.DoesNotContain(marker, output);
        Assert.DoesNotContain(root.DirectoryPath, output);
        Assert.Contains("Inventory UnauthorizedAccessException HRESULT=0x", output);
        Assert.Contains("ShellHook DllNotFoundException", output);
        Assert.Contains("Groups.Validate", output);
        Assert.Contains("AutoSort Seen=10 Matched=3 Assigned=2 Skipped=8 Completed=True", output);
        Assert.Contains("PositionSample=1 ExplicitSetWindowPosCount=0 ExplicitSetWindowPosMilliseconds=0", output);
    }

    [Fact]
    public void ReportDoesNotIncludeCaptionsHandlesOrCoordinates()
    {
        SurfaceDiagnostic sample = new("private-hwnd", "private-parent", "private-root", "private-title", 1337, true, true, false, false, new(-1920, 0, 100, 100));
        var preview = DesktopDiagnostics.ReportPreview([sample]);
        Assert.Contains("\"VisibleCount\":1", preview);
        Assert.DoesNotContain("private", preview);
        Assert.DoesNotContain("-1920", preview);
        Assert.DoesNotContain("private-title", System.Text.Json.JsonSerializer.Serialize(sample));
    }
}
