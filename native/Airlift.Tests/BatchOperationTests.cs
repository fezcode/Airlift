using Airlift.Core;
using System.Security.Cryptography;
using Xunit;

namespace Airlift.Tests;

public sealed class BatchOperationTests
{
    private static bool Supported => HostPlatform.Os == "windows" && HostPlatform.Arch == "x64";
    private static BatchItem Install(CatalogApp app) => new(app, "install", Silent: true);
    private static BatchItem Update(CatalogApp app) => new(app, "update", Silent: true);

    [Fact]
    public async Task ANewAppCanBeInstalledSilentlyWhenAsked()
    {
        if (!Supported) return;
        using var fixture = new BatchFixture(1); var app = fixture.Apps[0];
        var op = await fixture.Manager.ExecuteAsync(app, "install", silent: true);
        Assert.Equal("Succeeded", op.Status); Assert.Equal([app.Id], fixture.Provider.SilentInstalls);
        Assert.Equal("1.0.0", fixture.Manager.Installed(app)!.Version);
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("2.0.0")]
    public async Task ASilentInstallNeverReplacesTheSameOrANewerVersion(string existing)
    {
        if (!Supported) return;
        using var fixture = new BatchFixture(1); var app = fixture.Apps[0]; fixture.Provider.Add(app, existing);
        var op = await fixture.Manager.ExecuteAsync(app, "install", silent: true);
        Assert.Equal("Failed", op.Status); Assert.Empty(fixture.Provider.Order); Assert.Equal(existing, fixture.Provider.Current[app.Id].Version);
    }

    [Fact]
    public void SilentSetupUsesTheDefaultFolderForNewAppsAndTheExistingOneForUpdates()
    {
        if (!OperatingSystem.IsWindows()) return;
        var app = CoreTests.App;
        var fresh = WindowsForgeProvider.SetupArguments(true, null);
        Assert.Contains("--silent", fresh); Assert.Contains("--accept-license", fresh); Assert.DoesNotContain("--dir", fresh);
        var update = WindowsForgeProvider.SetupArguments(true, new(app.Id, "1.0.0", @"D:\My apps\Descry", "forge"));
        Assert.Equal(@"D:\My apps\Descry", update[update.IndexOf("--dir") + 1]);
        var wizard = WindowsForgeProvider.SetupArguments(false, null);
        Assert.DoesNotContain("--silent", wizard); Assert.DoesNotContain("--accept-license", wizard);
    }

    [Fact]
    public async Task OneFailureDoesNotStopTheRest()
    {
        if (!Supported) return;
        using var fixture = new BatchFixture(3); fixture.Provider.Fails.Add(fixture.Apps[1].Id);
        var results = await fixture.Manager.ExecuteBatchAsync(fixture.Apps.Select(Install).ToList());
        Assert.Equal(["Succeeded", "Failed", "Succeeded"], results.Select(r => r.Status));
        Assert.Equal(fixture.Apps.Select(a => a.Id), results.Select(r => r.App.Id));
        Assert.Contains("Installer failed", results[1].Message);
        Assert.Equal(fixture.Apps.Select(a => a.Id), fixture.Provider.Order); Assert.Equal(1, fixture.Provider.MostAtOnce);
        Assert.False(fixture.Manager.HasActiveOperations);
    }

    [Fact]
    public async Task RunningAppsAreAllAskedAboutBeforeAnyWorkAndADeclinedOneIsSkipped()
    {
        if (!Supported) return;
        using var fixture = new BatchFixture(3); var asked = new List<string>();
        foreach (var app in fixture.Apps) fixture.Provider.Add(app, "0.9.0");
        fixture.Provider.Running.Add(fixture.Apps[1].Id); fixture.Provider.Running.Add(fixture.Apps[2].Id);
        var results = await fixture.Manager.ExecuteBatchAsync(fixture.Apps.Select(Update).ToList(), (prompt, _) =>
        {
            Assert.Equal(0, fixture.Downloads); Assert.Empty(fixture.Provider.Order); asked.Add(prompt.App.Id);
            if (prompt.App.Id == fixture.Apps[1].Id) return Task.FromResult(false);
            prompt.ForceQuit(); return Task.FromResult(true);
        });
        Assert.Equal([fixture.Apps[1].Id, fixture.Apps[2].Id], asked);
        Assert.Equal(["Succeeded", "Skipped", "Succeeded"], results.Select(r => r.Status));
        Assert.Contains("still running", results[1].Message); Assert.Equal("0.9.0", fixture.Provider.Current[fixture.Apps[1].Id].Version);
        Assert.Equal([fixture.Apps[0].Id, fixture.Apps[2].Id], fixture.Provider.Order);
    }

    [Fact]
    public async Task AnAppReopenedDuringTheBatchFailsWithoutAskingAgain()
    {
        if (!Supported) return;
        using var fixture = new BatchFixture(2);
        foreach (var app in fixture.Apps) fixture.Provider.Add(app, "0.9.0");
        fixture.Provider.Installing = _ => fixture.Provider.Running.Add(fixture.Apps[1].Id);
        var results = await fixture.Manager.ExecuteBatchAsync(fixture.Apps.Select(Update).ToList(), (_, _) => throw new Exception("Must not ask"));
        Assert.Equal(["Succeeded", "Failed"], results.Select(r => r.Status)); Assert.Contains("is running", results[1].Message);
    }

    [Fact]
    public async Task AnUnverifiedAppInABatchStillNeedsItsOwnConsent()
    {
        if (!Supported) return;
        using var fixture = new BatchFixture(2, unverified: [0, 1]);
        var results = await fixture.Manager.ExecuteBatchAsync([Install(fixture.Apps[0]), Install(fixture.Apps[1]) with { AllowUnverified = true }]);
        Assert.Equal(["Failed", "Succeeded"], results.Select(r => r.Status)); Assert.Contains("SHA-256", results[0].Message);
    }

    [Fact]
    public async Task ABriefInventoryRefreshDoesNotFailAnOperation()
    {
        if (!Supported) return;
        using var fixture = new BatchFixture(1); var lease = fixture.Manager.Store.AcquireOperationLock();
        var operation = fixture.Manager.ExecuteAsync(fixture.Apps[0], "install", silent: true);
        await Task.Delay(300, TestContext.Current.CancellationToken); lease.Dispose();
        Assert.Equal("Succeeded", (await operation).Status);
    }
}

/// <summary>Several real catalog apps with releases, downloads and a provider that records what was installed.</summary>
internal sealed class BatchFixture : IDisposable
{
    public IReadOnlyList<CatalogApp> Apps { get; }
    public PackageManager Manager { get; }
    public BatchProvider Provider { get; } = new();
    public int Downloads;
    private readonly HttpClient _http;
    public BatchFixture(int count, params int[] unverified)
    {
        Apps = Catalog.Load().Where(a => a.Id != "io.fezcode.sirwordalot").Take(count).ToList();
        var files = Apps.ToDictionary(a => a.Repository, a => CoreTests.ForgeFixture(a.Id, "1.0.0"));
        _http = new(new ReleaseHistoryTests.Handler(request =>
        {
            Interlocked.Increment(ref Downloads);
            var file = files.Single(f => request.RequestUri!.AbsoluteUri.Contains($"/{f.Key}/")).Value;
            return new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(file) };
        }));
        Manager = new(new StateStore(CoreTests.TestDirectory()), _http, Provider);
        for (var i = 0; i < Apps.Count; i++)
        {
            var app = Apps[i]; var data = files[app.Repository]; var name = $"{app.Name}-Setup-1.0.0.exe";
            var asset = new ReleaseAsset(i + 1, name, data.Length, $"https://github.com/{app.Repository}/releases/download/v1.0.0/{name}",
                unverified.Contains(i) ? null : Convert.ToHexString(SHA256.HashData(data)));
            Manager.Store.Put("releases", app.Id + ":stable", new ReleaseCache(new("v1.0.0", "1.0.0", $"https://github.com/{app.Repository}/releases/tag/v1.0.0", "", DateTimeOffset.UtcNow, false, [asset]), null, DateTimeOffset.UtcNow, null));
        }
    }
    public void Dispose() { Manager.Dispose(); _http.Dispose(); }
}
internal sealed class BatchProvider : IPlatformProvider
{
    public readonly System.Collections.Concurrent.ConcurrentDictionary<string, InstalledApp> Current = new();
    public readonly HashSet<string> Running = [], Fails = [];
    public readonly List<string> Order = [], SilentInstalls = [], SilentUpdates = [];
    public Action<CatalogApp>? Installing;
    public int MostAtOnce; private int _now;
    public void Add(CatalogApp app, string version) => Current[app.Id] = new(app.Id, version, "custom folder", "fixture");
    public InstalledApp? FindInstalled(CatalogApp app) => Current.GetValueOrDefault(app.Id);
    public IReadOnlyList<string> FindRunning(InstalledApp installed) => Running.Contains(installed.AppId) ? ["fixture"] : [];
    public void ForceQuit(InstalledApp installed) => Running.Remove(installed.AppId);
    public async Task<InstalledApp> InstallAsync(PackagePlan plan, string file, CancellationToken ct)
    {
        MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref _now)); Order.Add(plan.App.Id); Installing?.Invoke(plan.App);
        try
        {
            await Task.Delay(20, ct); if (Fails.Contains(plan.App.Id)) throw new IOException("Installer failed");
            Add(plan.App, plan.Release.Version); return Current[plan.App.Id];
        }
        finally { Interlocked.Decrement(ref _now); }
    }
    public Task<InstalledApp> InstallSilentlyAsync(PackagePlan plan, string file, CancellationToken ct) { SilentInstalls.Add(plan.App.Id); return InstallAsync(plan, file, ct); }
    public Task<InstalledApp> UpdateSilentlyAsync(PackagePlan plan, string file, CancellationToken ct) { SilentUpdates.Add(plan.App.Id); return InstallAsync(plan, file, ct); }
    public Task UninstallAsync(CatalogApp app, InstalledApp installed, CancellationToken ct) => throw new NotSupportedException();
}
