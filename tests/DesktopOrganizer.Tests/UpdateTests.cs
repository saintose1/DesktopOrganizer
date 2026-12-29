using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DesktopOrganizer.App.ViewModels;
using DesktopOrganizer.Core.Localization;
using DesktopOrganizer.Core.Updates;
using DesktopOrganizer.Infrastructure.Settings;
using DesktopOrganizer.Infrastructure.Updates;
using Microsoft.Extensions.Logging.Abstractions;

namespace DesktopOrganizer.Tests;

[Collection("Interface language")]
public sealed class UpdateTests
{
    [Theory]
    [InlineData("0.8.0", 0, 8, 0)]
    [InlineData("v0.8.0", 0, 8, 0)]
    [InlineData("V1.2.3", 1, 2, 3)]
    [InlineData("0.8.0+e5cc887", 0, 8, 0)]
    public void AppVersionParsesValidStableVersions(string raw, int major, int minor, int patch)
    {
        Assert.True(AppVersion.TryParse(raw, out var version));
        Assert.Equal(new AppVersion(major, minor, patch), version);
        Assert.Equal($"{major}.{minor}.{patch}", version.ToString());
        Assert.Equal($"v{major}.{minor}.{patch}", version.TagName);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0.8")]
    [InlineData("0.8.0-beta.1")]
    [InlineData("v01.0.0")]
    [InlineData("0.8.0.1")]
    [InlineData("not-a-version")]
    public void AppVersionRejectsInvalidOrPrereleaseVersions(string raw)
    {
        Assert.False(AppVersion.TryParse(raw, out _));
    }

    [Fact]
    public void AppVersionSupportsFourPartAssemblyVersionWhenAllowedAndComparesCorrectly()
    {
        Assert.True(AppVersion.TryParse("0.8.0.0", out var parsed, allowFourPart: true));
        Assert.Equal(new AppVersion(0, 8, 0), parsed);
        Assert.True(new AppVersion(0, 8, 0) < new AppVersion(0, 8, 1));
        Assert.True(new AppVersion(0, 8, 9) < new AppVersion(0, 9, 0));
        Assert.True(new AppVersion(0, 9, 9) < new AppVersion(1, 0, 0));
    }

    [Fact]
    public void GitHubReleaseParserParsesAssetsReconcilesProvenanceAndRejectsConflicts()
    {
        var setupHash = Sha256Hex("setup-binary"u8);
        var zipHash = Sha256Hex("zip-archive"u8);
        var hookHash = Sha256Hex("hook-binary"u8);

        var releaseJson = BuildReleaseJson("v0.9.0", setupHash, zipHash);
        var release = GitHubReleaseParser.ParseLatestRelease(Encoding.UTF8.GetBytes(releaseJson));
        Assert.NotNull(release);
        Assert.Equal(new AppVersion(0, 9, 0), release.Version);
        Assert.Equal(setupHash, release.InstallerAsset?.ExpectedSha256);
        Assert.Equal(zipHash, release.PortableAsset?.ExpectedSha256);
        Assert.NotNull(release.ProvenanceUrl);

        var matchingProvenance = BuildProvenanceJson("0.9.0", setupHash, zipHash, hookHash);
        var reconciled = GitHubReleaseParser.ApplyProvenance(release, Encoding.UTF8.GetBytes(matchingProvenance));
        Assert.Equal(hookHash, reconciled.ExpectedHookSha256);
        Assert.Equal(setupHash, reconciled.InstallerAsset?.ExpectedSha256);

        var conflictingProvenance = BuildProvenanceJson("0.9.0", Sha256Hex("tampered"u8), zipHash, hookHash);
        var conflict = Assert.Throws<UpdateException>(() =>
            GitHubReleaseParser.ApplyProvenance(release, Encoding.UTF8.GetBytes(conflictingProvenance)));
        Assert.Equal(UpdateFailureKind.HashMismatch, conflict.Kind);
    }

    [Fact]
    public void GitHubReleaseParserIgnoresDraftAndPrereleaseAndUntrustedUrls()
    {
        var draftJson = """{"tag_name":"v0.9.0","draft":true,"prerelease":false,"assets":[]}""";
        var preJson = """{"tag_name":"v0.9.0","draft":false,"prerelease":true,"assets":[]}""";
        Assert.Null(GitHubReleaseParser.ParseLatestRelease(Encoding.UTF8.GetBytes(draftJson)));
        Assert.Null(GitHubReleaseParser.ParseLatestRelease(Encoding.UTF8.GetBytes(preJson)));

        Assert.True(GitHubReleaseParser.IsTrustedGitHubUri(new Uri("https://release-assets.githubusercontent.com/file.exe")));
        Assert.False(GitHubReleaseParser.IsTrustedGitHubUri(new Uri("http://github.com/saintose1/DesktopOrganizer")));
        Assert.False(GitHubReleaseParser.IsTrustedGitHubUri(new Uri("https://evil.example.com/setup.exe")));
        Assert.False(GitHubReleaseParser.IsTrustedGitHubUri(new Uri("https://user@github.com/saintose1/DesktopOrganizer")));
    }

    [Fact]
    public async Task GitHubAppUpdaterChecksDownloadsVerifiesAndReusesInstalledPackage()
    {
        using var dataDir = new TestDirectory();
        using var appDir = new TestDirectory();
        var setupBytes = Encoding.UTF8.GetBytes("fake-inno-setup-payload-0.9.0");
        var setupHash = Sha256Hex(setupBytes);
        var zipHash = Sha256Hex("zip-unused"u8);
        var hookHash = Sha256Hex("hook-unused"u8);
        var downloadCalls = 0;

        using var handler = new StubHttpHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == GitHubReleaseParser.LatestReleaseApiUrl)
                return JsonResponse(BuildReleaseJson("v0.9.0", setupHash, zipHash));
            if (url.EndsWith("-provenance.json", StringComparison.Ordinal))
                return JsonResponse(BuildProvenanceJson("0.9.0", setupHash, zipHash, hookHash));
            if (url == "https://release-assets.githubusercontent.com/assets/DesktopOrganizer-0.9.0-setup.exe")
            {
                downloadCalls++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(setupBytes) };
            }
            if (url.EndsWith("-setup.exe", StringComparison.Ordinal))
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                redirect.Headers.Location = new Uri("https://release-assets.githubusercontent.com/assets/DesktopOrganizer-0.9.0-setup.exe");
                return redirect;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var updater = new GitHubAppUpdater(
            dataDir.DirectoryPath,
            appDir.DirectoryPath,
            new AppVersion(0, 8, 0),
            InstallKind.Installed,
            NullLogger<GitHubAppUpdater>.Instance,
            httpHandler: handler);

        var check = await updater.CheckForUpdateAsync(TestContext.Current.CancellationToken);
        Assert.True(check.IsUpdateAvailable);
        Assert.Equal(new AppVersion(0, 9, 0), check.AvailableUpdate!.Version);

        var reported = new List<UpdateDownloadProgress>();
        var progress = new ImmediateProgress<UpdateDownloadProgress>(reported.Add);
        var prepared = await updater.DownloadAndPrepareAsync(check.AvailableUpdate, progress, TestContext.Current.CancellationToken);
        Assert.Equal(InstallKind.Installed, prepared.Kind);
        Assert.Equal(setupHash, prepared.VerifiedSha256);
        Assert.True(File.Exists(prepared.ExecutablePath));
        Assert.Equal(1, downloadCalls);
        Assert.NotEmpty(reported);

        // Second call reuses verified cached file without re-downloading.
        var reused = await updater.DownloadAndPrepareAsync(check.AvailableUpdate, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(prepared.ExecutablePath, reused.ExecutablePath);
        Assert.Equal(1, downloadCalls);

        var launchInfo = GitHubAppUpdater.BuildLaunchStartInfo(prepared, appDir.DirectoryPath, 4242, Texts.Russian);
        Assert.Equal(prepared.ExecutablePath, launchInfo.FileName);
        Assert.Contains("/SILENT", launchInfo.ArgumentList);
        Assert.Contains("/WAITPID=4242", launchInfo.ArgumentList);
        Assert.Contains("/RELAUNCH=1", launchInfo.ArgumentList);
        Assert.Contains($"/DIR={appDir.DirectoryPath}", launchInfo.ArgumentList);
        Assert.Contains("/LANG=russian", launchInfo.ArgumentList);
    }

    [Fact]
    public async Task GitHubAppUpdaterRejectsUntrustedRedirectAndTamperedChecksum()
    {
        using var dataDir = new TestDirectory();
        using var appDir = new TestDirectory();
        var expectedHash = Sha256Hex("good-setup"u8);

        using var redirectHandler = new StubHttpHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == GitHubReleaseParser.LatestReleaseApiUrl)
                return JsonResponse(BuildReleaseJson("v0.9.0", expectedHash, expectedHash, includeProvenance: false));
            var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
            redirect.Headers.Location = new Uri("https://malicious.example.net/payload.exe");
            return redirect;
        });

        using var updaterRedirect = new GitHubAppUpdater(
            dataDir.DirectoryPath, appDir.DirectoryPath, new AppVersion(0, 8, 0), InstallKind.Installed,
            NullLogger<GitHubAppUpdater>.Instance, httpHandler: redirectHandler);
        var check = await updaterRedirect.CheckForUpdateAsync(TestContext.Current.CancellationToken);
        var untrustedError = await Assert.ThrowsAsync<UpdateException>(() =>
            updaterRedirect.DownloadAndPrepareAsync(check.AvailableUpdate!, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(UpdateFailureKind.InvalidResponse, untrustedError.Kind);

        using var tamperedHandler = new StubHttpHandler(request =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("tampered-bytes"u8.ToArray()) });
        using var updaterTampered = new GitHubAppUpdater(
            dataDir.DirectoryPath, appDir.DirectoryPath, new AppVersion(0, 8, 0), InstallKind.Installed,
            NullLogger<GitHubAppUpdater>.Instance, httpHandler: tamperedHandler);
        var hashError = await Assert.ThrowsAsync<UpdateException>(() =>
            updaterTampered.DownloadAndPrepareAsync(check.AvailableUpdate!, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(UpdateFailureKind.HashMismatch, hashError.Kind);
        Assert.Empty(Directory.GetFiles(Path.Combine(dataDir.DirectoryPath, "Updates"), "*.downloading"));
    }

    [Fact]
    public async Task GitHubAppUpdaterExtractsPortableZipAndRejectsZipSlip()
    {
        using var dataDir = new TestDirectory();
        using var appDir = new TestDirectory();
        var hookBytes = "new-shell-hook-v090"u8.ToArray();
        var hookHash = Sha256Hex(hookBytes);
        var goodZip = CreateZipBytes(
            ("DesktopOrganizer.App.exe", "new-app-exe"u8.ToArray()),
            ("DesktopOrganizer.ShellHook.dll", hookBytes));
        var goodZipHash = Sha256Hex(goodZip);

        using var goodHandler = new StubHttpHandler(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (url == GitHubReleaseParser.LatestReleaseApiUrl)
                return JsonResponse(BuildReleaseJson("v0.9.0", Sha256Hex("unused"u8), goodZipHash));
            if (url.EndsWith("-provenance.json", StringComparison.Ordinal))
                return JsonResponse(BuildProvenanceJson("0.9.0", Sha256Hex("unused"u8), goodZipHash, hookHash));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(goodZip) };
        });

        using var updater = new GitHubAppUpdater(
            dataDir.DirectoryPath, appDir.DirectoryPath, new AppVersion(0, 8, 0), InstallKind.Portable,
            NullLogger<GitHubAppUpdater>.Instance, httpHandler: goodHandler);
        var check = await updater.CheckForUpdateAsync(TestContext.Current.CancellationToken);
        var prepared = await updater.DownloadAndPrepareAsync(check.AvailableUpdate!, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(InstallKind.Portable, prepared.Kind);
        Assert.NotNull(prepared.StagingDirectory);
        Assert.True(File.Exists(prepared.ExecutablePath));

        var launchInfo = GitHubAppUpdater.BuildLaunchStartInfo(prepared, appDir.DirectoryPath, 1337, Texts.English);
        Assert.Contains("--ApplyPortableUpdate=true", launchInfo.ArgumentList);
        Assert.Contains($"--UpdateSource={prepared.StagingDirectory}", launchInfo.ArgumentList);
        Assert.Contains($"--UpdateTarget={appDir.DirectoryPath}", launchInfo.ArgumentList);
        Assert.Contains("--WaitPid=1337", launchInfo.ArgumentList);

        // Zip Slip archive must be rejected even if its ZIP SHA-256 matched.
        var slipZip = CreateZipBytes(
            ("../escape.txt", "bad"u8.ToArray()),
            ("DesktopOrganizer.App.exe", "exe"u8.ToArray()));
        var slipHash = Sha256Hex(slipZip);
        var slipRelease = check.AvailableUpdate! with
        {
            PortableAsset = check.AvailableUpdate.PortableAsset! with { ExpectedSha256 = slipHash, SizeBytes = slipZip.Length },
            ExpectedHookSha256 = null
        };
        using var slipHandler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(slipZip) });
        using var slipDataDir = new TestDirectory();
        using var slipUpdater = new GitHubAppUpdater(
            slipDataDir.DirectoryPath, appDir.DirectoryPath, new AppVersion(0, 8, 0), InstallKind.Portable,
            NullLogger<GitHubAppUpdater>.Instance, httpHandler: slipHandler);
        var slipError = await Assert.ThrowsAsync<UpdateException>(() =>
            slipUpdater.DownloadAndPrepareAsync(slipRelease, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(UpdateFailureKind.InvalidResponse, slipError.Kind);
        Assert.False(File.Exists(Path.Combine(slipDataDir.DirectoryPath, "escape.txt")));
    }

    [Fact]
    public async Task PortableUpdateApplierReplacesFilesHandlesMappedHookAndRollsBackOnFailure()
    {
        using var stage = new TestDirectory();
        using var target = new TestDirectory();
        File.WriteAllText(Path.Combine(target.DirectoryPath, "DesktopOrganizer.App.exe"), "old-exe");
        File.WriteAllText(Path.Combine(target.DirectoryPath, "DesktopOrganizer.ShellHook.dll"), "old-hook");
        File.WriteAllText(Path.Combine(target.DirectoryPath, "user-note.txt"), "keep-me");

        File.WriteAllText(Path.Combine(stage.DirectoryPath, "DesktopOrganizer.App.exe"), "new-exe");
        File.WriteAllText(Path.Combine(stage.DirectoryPath, "DesktopOrganizer.ShellHook.dll"), "new-hook");
        File.WriteAllText(Path.Combine(stage.DirectoryPath, "new-file.dll"), "added");

        // Simulate Explorer holding ShellHook open with read+delete share (NTFS allows rename-in-place).
        using (var mappedHook = new FileStream(
            Path.Combine(target.DirectoryPath, "DesktopOrganizer.ShellHook.dll"),
            FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            var exe = await PortableUpdateApplier.ApplyAsync(
                stage.DirectoryPath,
                target.DirectoryPath,
                waitPid: 0,
                expectedSourceDirectory: stage.DirectoryPath,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(Path.Combine(target.DirectoryPath, "DesktopOrganizer.App.exe"), exe);
            Assert.Equal("new-exe", File.ReadAllText(exe));
            Assert.Equal("new-hook", File.ReadAllText(Path.Combine(target.DirectoryPath, "DesktopOrganizer.ShellHook.dll")));
            Assert.Equal("added", File.ReadAllText(Path.Combine(target.DirectoryPath, "new-file.dll")));
            Assert.Equal("keep-me", File.ReadAllText(Path.Combine(target.DirectoryPath, "user-note.txt")));
            // The open handle still points to the retired old inode, proving rename-in-place succeeded.
            mappedHook.Position = 0;
            using var reader = new StreamReader(mappedHook, Encoding.UTF8, leaveOpen: true);
            Assert.Equal("old-hook", reader.ReadToEnd());
        }

        // Retired hook files left behind by a previous run are cleaned up once unlocked.
        var leftoverRetired = Path.Combine(target.DirectoryPath, PortableUpdateApplier.RetiredHookPrefix + "deadbeef.dll");
        File.WriteAllText(leftoverRetired, "stale");
        PortableUpdateApplier.CleanupRetiredHooks(target.DirectoryPath);
        Assert.False(File.Exists(leftoverRetired));

        // Rollback when an unrelated target binary is exclusively locked.
        using var rollbackStage = new TestDirectory();
        using var rollbackTarget = new TestDirectory();
        File.WriteAllText(Path.Combine(rollbackTarget.DirectoryPath, "DesktopOrganizer.App.exe"), "orig-exe");
        File.WriteAllText(Path.Combine(rollbackTarget.DirectoryPath, "DesktopOrganizer.Core.dll"), "orig-core");
        File.WriteAllText(Path.Combine(rollbackStage.DirectoryPath, "DesktopOrganizer.App.exe"), "updated-exe");
        File.WriteAllText(Path.Combine(rollbackStage.DirectoryPath, "DesktopOrganizer.Core.dll"), "updated-core");
        File.WriteAllText(Path.Combine(rollbackStage.DirectoryPath, "extra.dll"), "extra");

        using (var exclusiveLock = new FileStream(
            Path.Combine(rollbackTarget.DirectoryPath, "DesktopOrganizer.Core.dll"),
            FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => PortableUpdateApplier.ApplyAsync(
                rollbackStage.DirectoryPath,
                rollbackTarget.DirectoryPath,
                waitPid: 0,
                expectedSourceDirectory: rollbackStage.DirectoryPath,
                cancellationToken: TestContext.Current.CancellationToken));
        }

        Assert.Equal("orig-exe", File.ReadAllText(Path.Combine(rollbackTarget.DirectoryPath, "DesktopOrganizer.App.exe")));
        Assert.Equal("orig-core", File.ReadAllText(Path.Combine(rollbackTarget.DirectoryPath, "DesktopOrganizer.Core.dll")));
        Assert.False(File.Exists(Path.Combine(rollbackTarget.DirectoryPath, "extra.dll")));
    }

    [Fact]
    public async Task CleanupStagedDirectoryOnlyDeletesChildrenUnderUpdatesStagePrefix()
    {
        using var dataDir = new TestDirectory();
        using var outsideDir = new TestDirectory();
        var validStage = Path.Combine(dataDir.DirectoryPath, "Updates", "stage-0.9.0-abcd1234");
        var nonStage = Path.Combine(dataDir.DirectoryPath, "Updates", "other");
        Directory.CreateDirectory(validStage);
        Directory.CreateDirectory(nonStage);
        File.WriteAllText(Path.Combine(validStage, "a.txt"), "x");
        File.WriteAllText(Path.Combine(nonStage, "b.txt"), "y");
        File.WriteAllText(Path.Combine(outsideDir.DirectoryPath, "c.txt"), "z");

        await PortableUpdateApplier.CleanupStagedDirectoryAsync(dataDir.DirectoryPath, validStage, TestContext.Current.CancellationToken);
        await PortableUpdateApplier.CleanupStagedDirectoryAsync(dataDir.DirectoryPath, nonStage, TestContext.Current.CancellationToken);
        await PortableUpdateApplier.CleanupStagedDirectoryAsync(dataDir.DirectoryPath, outsideDir.DirectoryPath, TestContext.Current.CancellationToken);

        Assert.False(Directory.Exists(validStage));
        Assert.True(Directory.Exists(nonStage));
        Assert.True(Directory.Exists(outsideDir.DirectoryPath));
    }

    [Fact]
    public async Task SettingsViewModelHandlesAutoCheckConsentCancelAndPreferencesPersistence()
    {
        var originalLanguage = Texts.Language;
        try
        {
            Texts.SetLanguage(Texts.Russian);
            using var dir = new TestDirectory();
            // Old settings file without CheckForUpdates defaults to true.
            File.WriteAllText(Path.Combine(dir.DirectoryPath, "settings.json"),
                """{"AutoExpandOnHover":true,"ExpandAnimationSeconds":0.2,"CollapseAnimationSeconds":0.1}""");
            var store = new JsonAppPreferences(dir.DirectoryPath, NullLogger<JsonAppPreferences>.Instance);
            Assert.True(store.Load().CheckForUpdates);

            var release = new UpdateRelease(
                new AppVersion(0, 9, 0),
                "v0.9.0",
                "DesktopOrganizer v0.9.0",
                "## Highlights\n- Built-in updater",
                new Uri("https://github.com/saintose1/DesktopOrganizer/releases/tag/v0.9.0"),
                DateTimeOffset.UtcNow,
                new UpdateAsset("DesktopOrganizer-0.9.0-setup.exe", new Uri("https://github.com/saintose1/DesktopOrganizer/releases/download/v0.9.0/DesktopOrganizer-0.9.0-setup.exe"), 1024, Sha256Hex("x"u8)),
                null,
                null);

            var fakeUpdater = new FakeUpdater(new AppVersion(0, 8, 0), InstallKind.Installed) { FailCheck = new UpdateException(UpdateFailureKind.Network, "offline") };
            var confirmed = false;
            var handedOff = false;
            var notifications = 0;

            using var vm = new SettingsViewModel(
                null,
                NullLogger<SettingsViewModel>.Instance,
                store,
                fakeUpdater,
                confirmInstall: _ => confirmed,
                handoffInstall: _ => { handedOff = true; return Task.FromResult(true); });
            vm.UpdateAvailableDetected += _ => notifications++;

            // Preserving CheckForUpdates across other preference edits.
            Assert.True(vm.CheckForUpdates);
            vm.CheckForUpdates = false;
            Assert.False(store.Load().CheckForUpdates);
            vm.IsThemeLight = true;
            Assert.False(store.Load().CheckForUpdates);
            vm.CheckForUpdates = true;
            Assert.True(store.Load().CheckForUpdates);

            // Automatic check hides transient network error.
            await vm.CheckForUpdatesAsync(automatic: true, TestContext.Current.CancellationToken);
            Assert.False(vm.HasUpdateError);
            Assert.Equal(UpdateCheckStatus.Idle, vm.UpdateStatus);

            // Manual check surfaces localized network error.
            await vm.CheckForUpdatesAsync(automatic: false, TestContext.Current.CancellationToken);
            Assert.True(vm.HasUpdateError);
            Assert.Equal(UpdateCheckStatus.Failed, vm.UpdateStatus);

            // Discovery notifies once per version and shows banner.
            fakeUpdater.FailCheck = null;
            fakeUpdater.NextRelease = release;
            await vm.CheckForUpdatesAsync(automatic: true, TestContext.Current.CancellationToken);
            await vm.CheckForUpdatesAsync(automatic: true, TestContext.Current.CancellationToken);
            Assert.Equal(1, notifications);
            Assert.True(vm.HasAvailableUpdate);
            Assert.True(vm.ShowUpdateBanner);
            Assert.Equal("0.9.0", vm.AvailableVersionText);

            // Dismissing banner hides banner but keeps update available in Settings.
            vm.DismissUpdateBannerCommand.Execute(null);
            Assert.False(vm.ShowUpdateBanner);
            Assert.True(vm.HasAvailableUpdate);

            // Declined consent never starts download.
            confirmed = false;
            await vm.InstallAvailableUpdateAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, fakeUpdater.DownloadCalls);
            Assert.False(handedOff);

            // Accepted consent downloads and hands off cleanly.
            confirmed = true;
            await vm.InstallAvailableUpdateAsync(TestContext.Current.CancellationToken);
            Assert.Equal(1, fakeUpdater.DownloadCalls);
            Assert.True(handedOff);

            // Language switch updates localized updater strings cleanly.
            Texts.SetLanguage(Texts.English);
            Assert.Contains("0.9.0", vm.UpdateBannerText);
            Assert.Equal("Installed version", vm.InstallKindText);
            Assert.Equal("Install update", vm.InstallActionLabel);
        }
        finally { Texts.SetLanguage(originalLanguage); }
    }

    [Fact]
    public async Task CancellingDownloadRestoresUpdateAvailableStateWithoutError()
    {
        var originalLanguage = Texts.Language;
        try
        {
            Texts.SetLanguage(Texts.Russian);
            var release = new UpdateRelease(
                new AppVersion(0, 9, 0),
                "v0.9.0",
                "DesktopOrganizer v0.9.0",
                "",
                new Uri("https://github.com/saintose1/DesktopOrganizer/releases/tag/v0.9.0"),
                null,
                new UpdateAsset("DesktopOrganizer-0.9.0-setup.exe", new Uri("https://github.com/saintose1/DesktopOrganizer/releases/download/v0.9.0/DesktopOrganizer-0.9.0-setup.exe"), 1024, Sha256Hex("x"u8)),
                null,
                null);
            var downloadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var updater = new FakeUpdater(new AppVersion(0, 8, 0), InstallKind.Installed)
            {
                NextRelease = release,
                OnDownloadAsync = async ct =>
                {
                    downloadStarted.SetResult();
                    await Task.Delay(TimeSpan.FromSeconds(10), ct);
                }
            };
            using var vm = new SettingsViewModel(null, NullLogger<SettingsViewModel>.Instance, null, updater, confirmInstall: _ => true);
            await vm.CheckForUpdatesAsync(automatic: false, TestContext.Current.CancellationToken);
            var installTask = vm.InstallAvailableUpdateAsync(TestContext.Current.CancellationToken);
            await downloadStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
            Assert.True(vm.IsDownloadingUpdate);
            Assert.True(vm.CancelUpdateCommand.CanExecute(null));
            vm.CancelUpdateCommand.Execute(null);
            await installTask;
            Assert.Equal(UpdateCheckStatus.UpdateAvailable, vm.UpdateStatus);
            Assert.False(vm.HasUpdateError);
            Assert.True(vm.HasAvailableUpdate);
        }
        finally { Texts.SetLanguage(originalLanguage); }
    }

    private static string BuildReleaseJson(string tag, string setupSha, string zipSha, bool includeProvenance = true)
    {
        var version = tag.TrimStart('v');
        var assets = new List<object>
        {
            new
            {
                name = $"DesktopOrganizer-{version}-setup.exe",
                size = 1024,
                digest = $"sha256:{setupSha.ToLowerInvariant()}",
                browser_download_url = $"https://github.com/saintose1/DesktopOrganizer/releases/download/{tag}/DesktopOrganizer-{version}-setup.exe"
            },
            new
            {
                name = $"DesktopOrganizer-{version}-win-x64.zip",
                size = 2048,
                digest = $"sha256:{zipSha.ToLowerInvariant()}",
                browser_download_url = $"https://github.com/saintose1/DesktopOrganizer/releases/download/{tag}/DesktopOrganizer-{version}-win-x64.zip"
            }
        };
        if (includeProvenance)
        {
            assets.Add(new
            {
                name = $"DesktopOrganizer-{version}-provenance.json",
                size = 512,
                browser_download_url = $"https://github.com/saintose1/DesktopOrganizer/releases/download/{tag}/DesktopOrganizer-{version}-provenance.json"
            });
        }
        return JsonSerializer.Serialize(new
        {
            tag_name = tag,
            name = $"DesktopOrganizer {tag}",
            body = "Release highlights",
            draft = false,
            prerelease = false,
            published_at = "2026-12-30T12:00:00Z",
            html_url = $"https://github.com/saintose1/DesktopOrganizer/releases/tag/{tag}",
            assets
        });
    }

    private static string BuildProvenanceJson(string version, string setupSha, string zipSha, string hookSha) =>
        JsonSerializer.Serialize(new
        {
            version,
            hook = hookSha,
            files = new[]
            {
                new { name = $"DesktopOrganizer-{version}-win-x64.zip", sha256 = zipSha },
                new { name = $"DesktopOrganizer-{version}-setup.exe", sha256 = setupSha }
            }
        });

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string Sha256Hex(ReadOnlySpan<byte> bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes));

    private static byte[] CreateZipBytes(params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var entryStream = entry.Open();
                entryStream.Write(content, 0, content.Length);
            }
        }
        return stream.ToArray();
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class ImmediateProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }

    private sealed class FakeUpdater(AppVersion currentVersion, InstallKind installKind) : IAppUpdater
    {
        public AppVersion CurrentVersion { get; } = currentVersion;
        public InstallKind InstallKind { get; } = installKind;
        public bool CanSelfUpdate => true;
        public UpdateRelease? NextRelease { get; set; }
        public Exception? FailCheck { get; set; }
        public Func<CancellationToken, Task>? OnDownloadAsync { get; set; }
        public int DownloadCalls { get; private set; }

        public Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken cancellationToken = default)
        {
            if (FailCheck is not null) throw FailCheck;
            return Task.FromResult(new UpdateCheckResult(CurrentVersion, NextRelease, DateTimeOffset.UtcNow));
        }

        public async Task<PreparedUpdate> DownloadAndPrepareAsync(
            UpdateRelease release,
            IProgress<UpdateDownloadProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            DownloadCalls++;
            progress?.Report(new UpdateDownloadProgress(512, 1024));
            if (OnDownloadAsync is not null) await OnDownloadAsync(cancellationToken);
            progress?.Report(new UpdateDownloadProgress(1024, 1024));
            return new PreparedUpdate(release.Version, InstallKind, @"C:\fake\setup.exe", Sha256Hex("x"u8));
        }

        public void LaunchPreparedUpdate(PreparedUpdate update) { }
    }
}
