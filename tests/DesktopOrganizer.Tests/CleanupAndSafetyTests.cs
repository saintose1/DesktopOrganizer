using DesktopOrganizer.App.ViewModels;
using DesktopOrganizer.Core.Localization;
using DesktopOrganizer.Core.Models;
using DesktopOrganizer.Core.Storage;
using DesktopOrganizer.Infrastructure.Interop;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopOrganizer.Tests;

[Collection("Interface language")]
public sealed class CleanupAndSafetyTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(120, 450)]
    [InlineData(-1920, -300)]
    [InlineData(short.MinValue, short.MaxValue)]
    public void MouseMessagePointPacksAndUnpacksSignedCoordinates(int x, int y)
    {
        Assert.True(MouseMessagePoint.TryPack(x, y, out var packed));
        var point = MouseMessagePoint.Unpack(unchecked((uint)(long)packed));
        Assert.Equal(x, point.X);
        Assert.Equal(y, point.Y);
    }

    [Theory]
    [InlineData(40000, 0)]
    [InlineData(0, -40000)]
    public void MouseMessagePointRejectsOutOfRangeCoordinates(int x, int y)
        => Assert.False(MouseMessagePoint.TryPack(x, y, out _));

    [Fact]
    public void CloudSyncedCheckDetectsOneDriveRootsAndCloudAttributesWithoutFalsePositives()
    {
        var roots = new[] { @"C:\Users\Alice\OneDrive" };
        Assert.True(DesktopIconService.IsCloudSyncedPath(@"C:\Users\Alice\OneDrive\Desktop\app.lnk", FileAttributes.Normal, roots));
        Assert.True(DesktopIconService.IsCloudSyncedPath(@"c:\users\alice\onedrive\desktop\app.lnk", FileAttributes.Normal, roots));
        Assert.False(DesktopIconService.IsCloudSyncedPath(@"C:\Users\Alice\OneDriveBackup\app.lnk", FileAttributes.Normal, roots));
        Assert.False(DesktopIconService.IsCloudSyncedPath(@"C:\Users\Alice\Desktop\app.lnk", FileAttributes.Normal, roots));
        Assert.True(DesktopIconService.IsCloudSyncedPath(@"C:\Users\Alice\Desktop\cloud.lnk", FileAttributes.Offline, []));
        Assert.True(DesktopIconService.IsCloudSyncedPath(@"C:\Users\Alice\Desktop\cloud.lnk", (FileAttributes)0x00400000, [])); // RECALL_ON_DATA_ACCESS
    }

    [Fact]
    public void DisposedMainWindowViewModelStopsReceivingLanguageNotifications()
    {
        var previous = Texts.Language;
        try
        {
            Texts.SetLanguage(Texts.Russian);
            using var vm = new MainWindowViewModel(new EmptyStore(), NullLogger<MainWindowViewModel>.Instance);
            var notifications = 0;
            vm.PropertyChanged += (_, _) => notifications++;
            vm.Dispose();

            Texts.SetLanguage(Texts.English);
            Assert.Equal(0, notifications);
        }
        finally { Texts.SetLanguage(previous); }
    }

    private sealed class EmptyStore : IFenceStore
    {
        public FenceLoadResult Load() => new([]);
        public void Save(IReadOnlyCollection<Fence> fences) { }
    }
}
