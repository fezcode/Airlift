using Airlift.Core;
using Xunit;

namespace Airlift.Tests;

public sealed class UpdateOperationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletedUpdatesReplaceStaleInventoryAndClearUpdateBadge(bool silent)
    {
        if (HostPlatform.Os != "windows" || HostPlatform.Arch != "x64") return;
        var data = CoreTests.ForgeFixture();
        var store = new StateStore(CoreTests.TestDirectory());
        var provider = new UpdatingProvider();
        using var http = new HttpClient(new ReleaseHistoryTests.Handler(_ => new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(data) }));
        using var manager = new PackageManager(store, http, provider);
        store.Put("releases", CoreTests.App.Id + ":stable", new ReleaseCache(CoreTests.Release(data), null, DateTimeOffset.UtcNow, null));
        manager.RefreshInventory(); Assert.True(manager.HasUpdate(CoreTests.App));
        provider.BeforeCompletion = () =>
        {
            // A concurrent refresh cannot publish an old registry snapshot while Setup owns the lock.
            var reads = provider.Reads;
            Assert.False(manager.RefreshInventory()); Assert.Equal(reads, provider.Reads);
        };
        await manager.ExecuteAsync(CoreTests.App, "update", silent: silent);
        Assert.Equal(silent, provider.Silent);
        Assert.Equal("0.87.0", manager.Installed(CoreTests.App)!.Version);
        Assert.False(manager.HasUpdate(CoreTests.App));
        Assert.Equal("Succeeded", Assert.Single(store.All<Operation>("operations")).Status);
        // External installers are reconciled too, without waiting for a GitHub release check.
        provider.Current = provider.Current! with { Version = "0.88.0" };
        Assert.True(manager.RefreshInventory()); Assert.Equal("0.88.0", manager.Installed(CoreTests.App)!.Version);
    }

    [Theory]
    [InlineData("download")]
    [InlineData("uninstall")]
    public async Task SilentModeCannotBeUsedForOtherOperations(string action)
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()), provider: new UpdatingProvider());
        await Assert.ThrowsAsync<ArgumentException>(() => manager.ExecuteAsync(CoreTests.App, action, silent: true));
        Assert.Empty(manager.Store.All<Operation>("operations"));
    }

    [Fact]
    public async Task AnUninstalledAppCannotBecomeAFreshSilentInstall()
    {
        var provider = new UpdatingProvider { Current = null };
        using var http = new HttpClient(new ReleaseHistoryTests.Handler(_ => throw new Exception("Must not download")));
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()), http, provider);
        await manager.ExecuteAsync(CoreTests.App, "update", silent: true);
        Assert.Equal("Failed", Assert.Single(manager.Store.All<Operation>("operations")).Status);
        Assert.Equal(0, provider.Installs);
    }

    private static PackageManager RunningManager(UpdatingProvider provider, Action? onDownload = null)
    {
        var data = CoreTests.ForgeFixture();
        var http = new HttpClient(new ReleaseHistoryTests.Handler(_ => { onDownload?.Invoke(); return new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(data) }; }));
        var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()), http, provider);
        manager.Store.Put("releases", CoreTests.App.Id + ":stable", new ReleaseCache(CoreTests.Release(data), null, DateTimeOffset.UtcNow, null));
        return manager;
    }

    [Theory]
    [InlineData("update")]
    [InlineData("uninstall")]
    public async Task ARunningAppStopsBeforeAnyWorkWhenNobodyCanBeAsked(string action)
    {
        if (HostPlatform.Os != "windows" || HostPlatform.Arch != "x64") return;
        var provider = new UpdatingProvider { Running = true };
        using var manager = RunningManager(provider, () => throw new Exception("Must not download"));
        await manager.ExecuteAsync(CoreTests.App, action);
        var op = Assert.Single(manager.Store.All<Operation>("operations"));
        Assert.Equal("Failed", op.Status); Assert.Contains("is running", op.Message);
        Assert.Equal(0, provider.Installs); Assert.Equal(0, provider.ForceQuits); Assert.NotNull(provider.Current);
    }

    [Fact]
    public async Task DecliningToCloseARunningAppChangesNothing()
    {
        if (HostPlatform.Os != "windows" || HostPlatform.Arch != "x64") return;
        var provider = new UpdatingProvider { Running = true };
        using var manager = RunningManager(provider, () => throw new Exception("Must not download"));
        await manager.ExecuteAsync(CoreTests.App, "update", closeRunningApp: (_, _) =>
        {
            var waiting = Assert.Single(manager.Store.All<Operation>("operations"));
            Assert.Equal("Waiting", waiting.Status); Assert.True(waiting.Active); Assert.True(waiting.CanCancel);
            return Task.FromResult(false);
        });
        var op = Assert.Single(manager.Store.All<Operation>("operations"));
        Assert.Equal("Paused", op.Status); Assert.Contains("still running", op.Message);
        Assert.Equal(0, provider.Installs); Assert.Equal(0, provider.ForceQuits);
    }

    [Fact]
    public async Task AnAppReopenedDuringTheDownloadIsAskedAboutAgain()
    {
        if (HostPlatform.Os != "windows" || HostPlatform.Arch != "x64") return;
        var provider = new UpdatingProvider { Running = true }; var prompts = 0;
        using var manager = RunningManager(provider, () => provider.Running = true);
        await manager.ExecuteAsync(CoreTests.App, "update", closeRunningApp: (prompt, _) =>
        {
            prompts++; Assert.True(prompt.IsRunning()); prompt.ForceQuit(); Assert.False(prompt.IsRunning()); return Task.FromResult(true);
        });
        Assert.Equal(2, prompts); Assert.Equal(1, provider.Installs);
        Assert.Equal("Succeeded", Assert.Single(manager.Store.All<Operation>("operations")).Status);
    }

    [Fact]
    public async Task DownloadOnlyIgnoresARunningApp()
    {
        if (HostPlatform.Os != "windows" || HostPlatform.Arch != "x64") return;
        var provider = new UpdatingProvider { Running = true };
        using var manager = RunningManager(provider);
        await manager.ExecuteAsync(CoreTests.App, "download", closeRunningApp: (_, _) => throw new Exception("Must not ask"));
        Assert.Equal("Succeeded", Assert.Single(manager.Store.All<Operation>("operations")).Status);
    }

    [Fact]
    public void ForceQuitEndsOnlyProcessesInsideTheInstallationFolder()
    {
        if (!OperatingSystem.IsWindows()) return;
        var source = Path.Combine(Environment.SystemDirectory, "PING.EXE");
        System.Diagnostics.Process Start(string directory)
        {
            var file = Path.Combine(directory, "airlift-fixture.exe"); File.Copy(source, file);
            return System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file, "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!;
        }
        var inside = CoreTests.TestDirectory();
        using var target = Start(inside); using var other = Start(CoreTests.TestDirectory());
        try
        {
            var provider = new WindowsForgeProvider(new StateStore(CoreTests.TestDirectory()), new ProcessRunner());
            var installed = new InstalledApp(CoreTests.App.Id, "1.0.0", inside, "forge");
            Assert.Equal("airlift-fixture", Assert.Single(provider.FindRunning(installed)));
            provider.ForceQuit(installed);
            Assert.True(target.WaitForExit(5000)); Assert.Empty(provider.FindRunning(installed)); Assert.False(other.HasExited);
        }
        finally { if (!target.HasExited) target.Kill(); if (!other.HasExited) other.Kill(); }
    }

    internal sealed class UpdatingProvider : IPlatformProvider
    {
        public InstalledApp? Current = new(CoreTests.App.Id, "0.86.1", "custom folder", "fixture");
        public bool Silent;
        public int Installs, Reads, ForceQuits;
        public volatile bool Running;
        public IReadOnlyList<string> FindRunning(InstalledApp installed) => Running ? ["fixture"] : [];
        public void ForceQuit(InstalledApp installed) { ForceQuits++; Running = false; }
        public Action? BeforeCompletion;
        public InstalledApp? FindInstalled(CatalogApp app) { Reads++; return app.Id == CoreTests.App.Id ? Current : null; }
        public Task<InstalledApp> InstallAsync(PackagePlan plan, string file, CancellationToken ct)
        {
            BeforeCompletion?.Invoke(); Installs++;
            Current = (Current ?? new(CoreTests.App.Id, "", "default folder", "fixture")) with { Version = plan.Release.Version }; return Task.FromResult(Current);
        }
        public Task<InstalledApp> InstallSilentlyAsync(PackagePlan plan, string file, CancellationToken ct) { Silent = true; return InstallAsync(plan, file, ct); }
        public Task<InstalledApp> UpdateSilentlyAsync(PackagePlan plan, string file, CancellationToken ct) { Silent = true; return InstallAsync(plan, file, ct); }
        public Task UninstallAsync(CatalogApp app, InstalledApp installed, CancellationToken ct) => throw new NotSupportedException();
    }
}
