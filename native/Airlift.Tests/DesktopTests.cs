using Airlift.Core;
using Airlift.Desktop;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Airlift.Tests.TestAppBuilder))]
namespace Airlift.Tests;
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
public sealed class DesktopTests
{
    [AvaloniaFact]
    public async Task InstallerCleanupRequiresReviewAndCancelKeepsFiles()
    {
        var store = new StateStore(CoreTests.TestDirectory());
        var directory = Path.Combine(store.Root, "downloads", CoreTests.App.Id, "123"); Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "old.exe"); File.WriteAllBytes(file, CoreTests.ForgeFixture(version: "0.1.0"));
        using var manager = new PackageManager(store, provider: new UpdateOperationTests.UpdatingProvider());
        var window = new MainWindow(manager, false); window.Show(); window.Navigate("Settings"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        SaveScreenshot(window, "installer-cache-settings");
        window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Clear old installers").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 200 && !window.OwnedWindows.Any(); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        var review = Assert.Single(window.OwnedWindows); review.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.True(File.Exists(file)); SaveScreenshot(review, "installer-cache-review");
        review.Close(false); Dispatcher.UIThread.RunJobs();
        Assert.True(File.Exists(file));
        window.Navigate("Downloads"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Clear old installers");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("quit")]
    [InlineData("force")]
    [InlineData("cancel")]
    public async Task ARunningAppIsAskedAboutInsteadOfFailingTheUpdate(string answer)
    {
        if (HostPlatform.Os != "windows" || HostPlatform.Arch != "x64") return;
        var data = CoreTests.ForgeFixture();
        var provider = new UpdateOperationTests.UpdatingProvider { Running = true };
        using var http = new HttpClient(new ReleaseHistoryTests.Handler(_ => new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(data) }));
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()), http, provider);
        manager.RefreshInventory();
        manager.Store.Put("releases", CoreTests.App.Id + ":stable", new ReleaseCache(CoreTests.Release(data), null, DateTimeOffset.UtcNow, null));
        var main = new MainWindow(manager, false); main.Show(); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        void Click(Window window, string text) => window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == text).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        main.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("identity")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var details = Assert.Single(main.OwnedWindows); details.UpdateLayout(); Dispatcher.UIThread.RunJobs(); Click(details, "Update to 0.87.0");
        var review = Assert.Single(main.OwnedWindows); review.UpdateLayout(); Dispatcher.UIThread.RunJobs(); Click(review, "Continue to installation");
        Window? Prompt() => main.OwnedWindows.SingleOrDefault(w => w.Title == $"{CoreTests.App.Name} is running");
        for (var i = 0; i < 300 && Prompt() == null; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        var prompt = Prompt(); Assert.NotNull(prompt); prompt.UpdateLayout(); Dispatcher.UIThread.RunJobs(); SaveScreenshot(prompt, "running-app-prompt");
        Assert.Equal(0, provider.Installs);
        if (answer == "quit") provider.Running = false; else Click(prompt, answer == "force" ? "Force quit" : "Cancel");
        var expected = answer == "cancel" ? "Paused" : "Succeeded";
        for (var i = 0; i < 500 && manager.Store.All<Operation>("operations").All(o => o.Status != expected); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.Equal(expected, Assert.Single(manager.Store.All<Operation>("operations")).Status);
        Assert.Null(Prompt()); Assert.Equal(answer == "force" ? 1 : 0, provider.ForceQuits); Assert.Equal(answer == "cancel" ? 0 : 1, provider.Installs);
        for (var i = 0; i < 100 && manager.HasActiveOperations; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        main.Close();
    }

    [AvaloniaFact]
    public async Task RefreshingReleasesInDetailsUpdatesTheInstallButton()
    {
        if (HostPlatform.Os != "windows" || HostPlatform.Arch != "x64") return;
        var store = new StateStore(CoreTests.TestDirectory()); var published = false;
        System.Text.Json.Nodes.JsonNode Release(string version)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(ReleaseHistoryTests.ReleaseJson("v" + version))!;
            var name = $"{CoreTests.App.Name}-Setup-{version}.exe";
            node["assets"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
            {
                ["id"] = 1, ["name"] = name, ["size"] = 10, ["state"] = "uploaded", ["digest"] = "sha256:" + new string('a', 64),
                ["browser_download_url"] = $"https://github.com/{CoreTests.App.Repository}/releases/download/v{version}/{name}"
            });
            return node;
        }
        using var http = new HttpClient(new ReleaseHistoryTests.Handler(_ => ReleaseHistoryTests.IndexResponse(published
            ? ReleaseHistoryTests.IndexJson(Release("1.0.1").ToJsonString(), Release("1.0.0").ToJsonString())
            : ReleaseHistoryTests.IndexJson(Release("1.0.0").ToJsonString()))));
        using var manager = new PackageManager(store, http, new UpdateOperationTests.UpdatingProvider { Current = null });
        await manager.CheckReleasesAsync(true); await manager.GetReleaseHistoryAsync(CoreTests.App);
        var main = new MainWindow(manager, false); main.Show(); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        main.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("identity")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var details = Assert.Single(main.OwnedWindows);
        for (var i = 0; i < 20; i++) { await Task.Delay(10); details.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        Button? Find(string text) => details.GetVisualDescendants().OfType<Button>().SingleOrDefault(b => b.Content as string == text);
        Assert.NotNull(Find("Install 1.0.0"));
        // Publish 1.0.1 and refresh only the Releases tab, as someone waiting for a release would.
        published = true; var earlier = DateTimeOffset.UtcNow.AddMinutes(-2);
        store.Put("release-index", "main", store.Get<ReleaseIndexCache>("release-index", "main")! with { CheckedAt = earlier });
        store.Put("release-history", CoreTests.App.Id + ":1", store.Get<ReleaseHistoryPage>("release-history", CoreTests.App.Id + ":1")! with { CheckedAt = earlier });
        Find("Releases")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); details.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Find("Refresh")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 200 && Find("Install 1.0.1") == null; i++) { await Task.Delay(10); details.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        Assert.NotNull(Find("Install 1.0.1")); Assert.Null(Find("Install 1.0.0"));
        Find("Install 1.0.1")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 100 && !main.OwnedWindows.Any(w => w != details); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        var review = main.OwnedWindows.Single(w => w != details); review.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Contains(review.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains($"{CoreTests.App.Name}-Setup-1.0.1.exe") == true);
        review.Close(); main.Close();
    }

    [AvaloniaFact]
    public async Task ManagedSilentChoiceIsOnlyOfferedForUpdatesAndClearsTheOldVersion()
    {
        if (HostPlatform.Os != "windows" || HostPlatform.Arch != "x64") return;
        foreach (var updating in new[] { false, true })
        {
            var data = CoreTests.ForgeFixture();
            var provider = new UpdateOperationTests.UpdatingProvider();
            if (!updating) provider.Current = null;
            using var http = new HttpClient(new ReleaseHistoryTests.Handler(_ => new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(data) }));
            using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()), http, provider);
            manager.RefreshInventory();
            manager.Store.Put("releases", CoreTests.App.Id + ":stable", new ReleaseCache(CoreTests.Release(data), null, DateTimeOffset.UtcNow, null));
            var main = new MainWindow(manager, false); main.Show(); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            main.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("identity")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var details = Assert.Single(main.OwnedWindows); details.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            details.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == (updating ? "Update to 0.87.0" : "Install 0.87.0")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var review = Assert.Single(main.OwnedWindows); review.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var options = review.GetVisualDescendants().OfType<CheckBox>().Where(c => c.Name == "SilentUpdate").ToArray();
            if (!updating) { Assert.Empty(options); review.Close(); main.Close(); continue; }
            var silent = Assert.Single(options); Assert.False(silent.IsChecked); silent.IsChecked = true;
            Assert.True(review.IsVisible); SaveScreenshot(review, "silent-managed-update");
            review.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Continue to installation").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            for (var i = 0; i < 200 && manager.Store.All<Operation>("operations").All(o => o.Status != "Succeeded"); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
            Assert.True(provider.Silent); Assert.False(manager.HasUpdate(CoreTests.App));
            main.Navigate("My library"); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Contains(main.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Installed 0.87.0");
            Assert.DoesNotContain(main.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Update");
            main.Close();
        }
    }

    [AvaloniaFact]
    public async Task ACheckThatCouldNotRunNeverClaimsAirliftIsUpToDate()
    {
        var store = new StateStore(CoreTests.TestDirectory());
        // A release saved before the pause, older than what is really published by now.
        store.Put("releases", SelfUpdater.App.Id + ":stable", new ReleaseCache(
            new AppRelease("v0.0.1", "0.0.1", "https://github.com/fezcode/Airlift/releases/tag/v0.0.1", "",
                DateTimeOffset.UtcNow.AddDays(-1), false, []), "etag", DateTimeOffset.UtcNow.AddHours(-2), null));
        var reset = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds();
        using var http = new HttpClient(new ReleaseHistoryTests.Handler(_ =>
        {
            var response = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Forbidden);
            response.Headers.TryAddWithoutValidation("X-RateLimit-Reset", reset.ToString());
            return response;
        }));
        using var manager = new PackageManager(store, http);
        var window = new MainWindow(manager, false); window.Show(); window.Navigate("Settings");
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();

        // Twice: the first check is refused by GitHub, the second reuses that failure without asking again.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Check for Airlift updates")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            for (var i = 0; i < 200 && manager.SelfUpdate.Cached?.Error == null; i++)
            { await Task.Delay(10); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
            Assert.DoesNotContain("You’re running the latest Airlift version.", texts);
            Assert.Contains(texts, t => t.Contains("release list could not be loaded"));
        }
        SaveScreenshot(window, "self-update-check-failed"); window.Close();
    }

    [AvaloniaFact]
    public void SearchOffersAClearButtonOnlyWhileItHasText()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var window = new MainWindow(manager, false); window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var search = window.GetVisualDescendants().OfType<TextBox>().Single();
        var clear = Assert.IsType<Button>(search.InnerRightContent);
        string[] Shown() => window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();

        Assert.False(clear.IsVisible); // Nothing to clear yet.
        search.Text = "descry"; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.True(clear.IsVisible);
        Assert.DoesNotContain("Typewriter", Shown());
        clear.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Equal("", search.Text);
        Assert.False(clear.IsVisible);
        Assert.Contains("Typewriter", Shown());

        // Escape is the conventional way out of a search field.
        search.Text = "descry"; search.Focus(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, "");
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Equal("", search.Text); Assert.False(clear.IsVisible);
        SaveScreenshot(window, "search-clear"); window.Close();
    }

    [AvaloniaFact]
    public void TheTopOfTheSidebarDragsTheWindow()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var window = new MainWindow(manager, false); window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var caption = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SidebarDrag");
        Assert.Equal(WindowDecorationsElementRole.TitleBar, WindowDecorationProperties.GetElementRole(caption));
        // The platform resolves the caption by hit-testing, and a panel without a background is
        // invisible to that, so the region has to answer a hit across its whole area.
        foreach (var point in new[] { new Point(12, 8), new Point(114, 34), new Point(200, 96) })
        {
            var hit = window.InputHitTest(point) as Visual;
            Assert.True(hit == caption || (hit != null && hit.GetVisualAncestors().Contains(caption)),
                $"{point} hits {hit?.GetType().Name ?? "nothing"} rather than the sidebar caption");
        }
        // Navigation below it must stay clickable rather than becoming drag surface.
        var discover = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("nav")
            && ((StackPanel)b.Content!).Children.OfType<TextBlock>().Any(t => t.Text == "Discover"));
        Assert.Null(WindowDecorationProperties.GetElementRole(discover) is WindowDecorationsElementRole.TitleBar ? "nav must not drag" : null);
        window.Close();
    }

    [AvaloniaFact]
    public void DiscoverCanHideInstalledAppsAndTheLibraryIsLeftAlone()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var owned = manager.Apps.Single(a => a.Name == "Cogas");
        manager.Store.Put("installed", owned.Id, new InstalledApp(owned.Id, "0.17.0", "test", "fixture"));
        var window = new MainWindow(manager, false); window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        string[] Listed() => window.GetVisualDescendants().OfType<AppGrid>().Single().Children
            .SelectMany(card => card.GetVisualDescendants().OfType<TextBlock>())
            .Select(t => t.Text ?? "").Where(t => manager.Apps.Any(a => a.Name == t)).ToArray();
        Button Toggle() => window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Hide installed");

        Assert.Contains(owned.Name, Listed());
        Assert.DoesNotContain("active", Toggle().Classes);
        Toggle().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(owned.Name, Listed());
        Assert.Contains("Gitland", Listed()); // Not installed here, so it stays on the shelf.
        Assert.Contains("active", Toggle().Classes);
        SaveScreenshot(window, "discover-hide-installed");

        // The library exists to show installed apps, so the switch has no business there.
        window.Navigate("My library"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Hide installed");
        Assert.Equal(new[] { owned.Name }, Listed());

        window.Navigate("Discover"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(owned.Name, Listed()); // The choice survives navigation, like the grid/list one.
        Toggle().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Contains(owned.Name, Listed());
        window.Close();
    }

    [AvaloniaFact]
    public void ManageOffersTheRepositoryAndTheInstalledProgram()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var app = manager.Apps.Single(a => a.Project == "SirWordALot");
        var directory = CoreTests.TestDirectory(); var program = Path.Combine(directory, "SirWordALot.exe"); File.WriteAllBytes(program, [77, 90]);
        manager.Store.Put("installed", app.Id, new InstalledApp(app.Id, app.Version, directory, "fixture", program));
        var main = new MainWindow(manager, false); main.Show(); main.Navigate("My library"); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        main.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("identity")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var details = Assert.Single(main.OwnedWindows); details.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        string[] Actions() => details.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string ?? "").ToArray();
        Assert.Contains("See repo ↗", Actions());
        // An app whose name is no file name still offers its program: Sir Word-a-lot ships SirWordALot.exe.
        Assert.Contains("Open app ↗", Actions());
        SaveScreenshot(details, "manage-actions");
        details.Close(); main.Close();
    }

    [AvaloniaFact]
    public void EveryThemeAnswersEveryRoleAndIsDistinct()
    {
        Assert.True(Themes.All.Count >= 2);
        Assert.Equal(Themes.All.Count, Themes.All.Select(p => p.Id).Distinct().Count());
        var roles = Themes.Entries(Themes.Default).Select(e => e.Key).ToList();
        Assert.True(roles.Count > 40, $"expected a full palette, found {roles.Count} roles");
        foreach (var palette in Themes.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(palette.Name));
            Assert.False(string.IsNullOrWhiteSpace(palette.Summary));
            // Same roles in every theme, each a real colour: a new palette cannot be half-finished.
            Assert.Equal(roles, Themes.Entries(palette).Select(e => e.Key).ToList());
            foreach (var (key, hex) in Themes.Entries(palette))
                Assert.True(System.Text.RegularExpressions.Regex.IsMatch(hex, "^#[0-9A-Fa-f]{6}$"), $"{palette.Id}.{key} = {hex}");
        }
        // Meaning, not mood: danger reads the same whichever theme is on.
        Assert.Single(Themes.All.Select(p => p.DangerSurface).Distinct());
        Assert.Equal(Themes.All.Count, Themes.All.Select(p => p.Accent).Distinct().Count());
    }

    [AvaloniaFact]
    public void ChoosingAThemeRepaintsTheWindowAndOutlivesTheSession()
    {
        var store = new StateStore(CoreTests.TestDirectory());
        using var manager = new PackageManager(store);
        Themes.Apply(Themes.Default.Id, Application.Current);
        var window = new MainWindow(manager, false); window.Show(); window.Navigate("Settings");
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();

        // Re-queried every time: switching palette rebuilds the sidebar, so a held reference goes stale.
        Color SidebarColour() => Assert.IsAssignableFrom<ISolidColorBrush>(window.GetVisualDescendants()
            .OfType<Border>().First(b => b.Name == "SidebarDrag").FindAncestorOfType<Border>()!.Background).Color;
        var before = SidebarColour();

        // Every theme gets a tile, so adding one needs no change here or in the settings page.
        foreach (var palette in Themes.All)
            Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => b.Name == "ThemeTile." + palette.Id);

        var other = Themes.All.First(p => p.Id != Themes.Default.Id);
        window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ThemeTile." + other.Id)
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();

        Assert.Equal(other.Id, Themes.Current.Id);
        Assert.Equal(other.Id, manager.Settings.Theme);
        Assert.Equal(Color.Parse(other.Sidebar), SidebarColour());
        Assert.NotEqual(before, SidebarColour());
        Assert.Equal(other.Id, new StateStore(store.Root).Get<AppSettings>("settings", "main")!.Theme);
        SaveScreenshot(window, "theme-" + other.Id);

        window.Navigate("Discover"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        SaveScreenshot(window, "discover-" + other.Id);
        window.Close();
        Themes.Apply(Themes.Default.Id, Application.Current); // Leave the shared application as we found it.
    }

    [AvaloniaFact]
    public async Task ARefusedCheckReachesTheStatusBarAndAModal()
    {
        var store = new StateStore(CoreTests.TestDirectory());
        var reset = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds();
        using var http = new HttpClient(new ReleaseHistoryTests.Handler(_ =>
        {
            var response = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Forbidden);
            response.Headers.TryAddWithoutValidation("X-RateLimit-Reset", reset.ToString());
            return response;
        }));
        using var manager = new PackageManager(store, http);
        var window = new MainWindow(manager, false); window.Show(); window.Navigate("Settings");
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Check for Airlift updates")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 400 && !window.OwnedWindows.Any(); i++) { await Task.Delay(10); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

        var dialog = Assert.Single(window.OwnedWindows);
        dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var shown = dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
        Assert.Contains(shown, t => t.Contains("could not check"));
        Assert.Contains(shown, t => t.Contains("release list could not be loaded"));
        SaveScreenshot(dialog, "check-failed-modal");
        dialog.Close(); Dispatcher.UIThread.RunJobs();

        // The same failure stays readable in the status bar after the modal is dismissed.
        var status = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text?.StartsWith("Airlift’s release check could not run.") == true);
        Assert.Equal(Color.Parse(Themes.Current.DangerText), Assert.IsAssignableFrom<ISolidColorBrush>(status.Foreground).Color);
        window.Close();
    }

    [AvaloniaFact]
    public void MarkdownHeadingsGetRoomForTheirOwnTypeSize()
    {
        const string source = "# Gitland 0.9.0\n\n## Windows release\n\nBody copy sits at the paragraph size.";
        var notes = new MarkdownNotes(source, "https://github.com/fezcode/gitland/releases/tag/v0.9.0", _ => Task.CompletedTask);
        var window = new Window { Width = 620, Height = 400, Content = new ScrollViewer { Content = notes, Padding = new Thickness(20) } };
        window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        foreach (var (text, size) in new[] { ("Gitland 0.9.0", 23d), ("Windows release", 19d) })
        {
            var heading = window.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => ReadText(t) == text);
            Assert.Equal(size, heading.FontSize);
            // A heading inheriting the body's 20px line box loses its ascenders and descenders.
            Assert.True(heading.LineHeight >= size * 1.25, $"{text}: line height {heading.LineHeight} cannot hold {size}px type");
            Assert.True(heading.Bounds.Height >= size * 1.25, $"{text}: rendered {heading.Bounds.Height}px tall");
        }
        SaveScreenshot(window, "markdown-headings"); window.Close();
    }

    [AvaloniaFact]
    public async Task DetailsKeepsItsTextClearOfTheScrollbar()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var app = manager.Apps.Single(a => a.Name == "Gitland");
        var main = new MainWindow(manager, false); main.Show(); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        main.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Classes.Contains("identity") && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == app.Name))
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 200 && !main.OwnedWindows.Any(); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        var dialog = Assert.Single(main.OwnedWindows);
        dialog.Height = 420; // Force the vertical scrollbar to appear.
        dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs(); dialog.UpdateLayout();
        var scroll = dialog.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "DetailsScroll");
        var bar = scroll.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
            .Single(b => b.Orientation == Orientation.Vertical);
        Assert.True(bar.IsVisible, "the scrollbar should be showing for this assertion to mean anything");
        var barLeft = bar.TranslatePoint(default, dialog)!.Value.X;
        foreach (var value in new[] { "Fezcode", "fezcode/gitland" })
        {
            var text = dialog.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == value);
            var right = text.TranslatePoint(new Point(text.Bounds.Width, 0), dialog)!.Value.X;
            Assert.True(right <= barLeft + .1, $"'{value}' reaches {right}, under the {bar.Bounds.Width}px scrollbar at {barLeft}");
        }
        SaveScreenshot(dialog, "details-scrollbar");
        Assert.Equal(app.Name, dialog.Title);
        dialog.Close(); main.Close();
    }

    [AvaloniaFact]
    public void SidebarFooterReportsTheRunningVersionAndAnAvailableUpdate()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var window = new MainWindow(manager, false); window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var footer = window.GetVisualDescendants().OfType<StackPanel>().Single(c => c.Name == "SidebarFooter");
        var lines = footer.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Airlift", lines); Assert.Contains(AppVersion.Current, lines);
        Assert.Contains("Updates not checked yet", lines);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Local workspace");
        var dot = footer.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single();
        Assert.NotEqual(Color.Parse("#D7F59A"), Assert.IsAssignableFrom<ISolidColorBrush>(dot.Fill).Color);

        manager.Store.Put("releases", SelfUpdater.App.Id + ":stable", new ReleaseCache(SelfUpdateTests.Release([1]), null, DateTimeOffset.UtcNow, null));
        window.Navigate("Discover"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var state = footer.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text?.StartsWith("Version ") == true);
        Assert.Equal("Version 999.0.0 available", state.Text);
        Assert.Equal(Color.Parse("#D7F59A"), Assert.IsAssignableFrom<ISolidColorBrush>(dot.Fill).Color);
        // The card is the shortest route from "an update exists" to the page that applies it.
        footer.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("version")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Workspace   ›   Updates");
        SaveScreenshot(window, "sidebar-version-card"); window.Close();
    }

    [AvaloniaFact]
    public void SettingsOffersAGitHubStarThatPointsAtAirliftsOwnRepository()
    {
        Assert.Equal("https://github.com/fezcode/Airlift", SelfUpdater.RepositoryUrl);
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var window = new MainWindow(manager, false); window.Show(); window.Navigate("Settings"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Support Airlift");
        var star = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "★  Star on GitHub");
        Assert.True(star.IsEffectivelyVisible); Assert.Contains("primary", star.Classes);
        Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Report an issue  ↗");
        SaveScreenshot(window, "settings-support"); window.Close();
    }

    [AvaloniaFact]
    public void WindowWearsItsOwnChromeAndWidensGuttersWhenMaximized()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var window = new MainWindow(manager, false); window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.True(window.ExtendClientAreaToDecorationsHint);
        var buttons = window.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "WindowButtons")
            .Children.OfType<Button>().ToList();
        Assert.Equal(3, buttons.Count);
        Assert.Equal(new[] { "Minimize", "Maximize", "Close" }, buttons.Select(Avalonia.Automation.AutomationProperties.GetName));
        Assert.All(buttons, b => Assert.NotEqual(WindowDecorationsElementRole.None, WindowDecorationProperties.GetElementRole(b)));
        var chrome = window.GetVisualDescendants().OfType<Border>().First(b => b.Name == "WindowChrome");
        Assert.Equal(WindowDecorationsElementRole.TitleBar, WindowDecorationProperties.GetElementRole(chrome));

        var header = window.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "HeaderBar");
        Assert.Equal(32, header.Margin.Left);
        window.WindowState = WindowState.Maximized; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(44, header.Margin.Left);
        Assert.Equal("Restore", Avalonia.Automation.AutomationProperties.GetName(buttons[1]));
        var root = Assert.IsType<Grid>(window.Content);
        Assert.Equal(window.OffScreenMargin, root.Margin); // Maximized content must clear the off-screen resize border.
        window.WindowState = WindowState.Normal; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(32, header.Margin.Left);
        Assert.Equal("Maximize", Avalonia.Automation.AutomationProperties.GetName(buttons[1]));
        window.Close();
    }

    [AvaloniaFact]
    public void SidebarNeverOverlapsFooterAtShortWindowHeights()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var window = new MainWindow(manager, false); window.Show();
        foreach (var height in new[] { 640, 720, 920, 640 })
        {
            window.Height = height; window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var navigation = window.GetVisualDescendants().OfType<ScrollViewer>().Single(c => c.Name == "SidebarNavigation");
            var footer = window.GetVisualDescendants().OfType<StackPanel>().Single(c => c.Name == "SidebarFooter");
            var navTop = navigation.TranslatePoint(default, window)!.Value.Y;
            var footerTop = footer.TranslatePoint(default, window)!.Value.Y;
            Assert.True(navTop + navigation.Bounds.Height <= footerTop + .1);
            var sources = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("nav") && ((StackPanel)b.Content!).Children.OfType<TextBlock>().Any(t => t.Text == "Sources"));
            sources.BringIntoView(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var sourceTop = sources.TranslatePoint(default, window)!.Value.Y;
            Assert.InRange(sourceTop, navTop - 1, footerTop - sources.Bounds.Height + 1);
            Assert.True(footerTop + footer.Bounds.Height <= window.Bounds.Height);
        }
        SaveScreenshot(window, "sidebar-short"); window.Close();
    }

    [AvaloniaFact]
    public async Task SilentSelfUpdateIsOptionalAndPassedToHandoff()
    {
        if (HostPlatform.Os != "windows" || HostPlatform.Arch != "x64") return;
        var data = CoreTests.ForgeFixture(SelfUpdater.App.Id, "999.0.0");
        using var http = new HttpClient(new ReleaseHistoryTests.Handler(_ => new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(data) }));
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()), http);
        manager.Store.Put("releases", SelfUpdater.App.Id + ":stable", new ReleaseCache(SelfUpdateTests.Release(data), null, DateTimeOffset.UtcNow, null));
        var launcher = new FakeSelfUpdateLauncher { Fail = false };
        var main = new MainWindow(manager, false, launcher); main.Show(); main.Navigate("Updates"); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        main.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Update Airlift").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var dialog = Assert.Single(main.OwnedWindows); dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var silent = dialog.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "SilentSelfUpdate");
        Assert.True(silent.IsVisible); Assert.False(silent.IsChecked); silent.IsChecked = true;
        SaveScreenshot(dialog, "silent-self-update");
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Download & update").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 200 && main.IsVisible; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.True(launcher.Silent); Assert.Equal(1, launcher.Calls); Assert.False(main.IsVisible);
    }

    [AvaloniaFact]
    public void AppGridFillsViewportAcrossResizesAndFilters()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var window = new MainWindow(manager, false); window.Show();
        foreach (var width in new[] { 1330, 1240, 960, 1600, 1220, 1330 })
        {
            window.Width = width; window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var grid = Assert.Single(window.GetVisualDescendants().OfType<AppGrid>());
            Assert.Equal(manager.Apps.Count, grid.Children.Count);
            var columns = grid.Children.Count(c => Math.Abs(c.Bounds.Y) < .1);
            Assert.Equal(Math.Clamp((int)((grid.Bounds.Width + 14) / 314), 1, 3), columns);
            Assert.InRange(Math.Abs(grid.Children[columns - 1].Bounds.Right - grid.Bounds.Width), 0, 1);
            Assert.InRange(grid.Children[0].Bounds.Width, 299, 700);
            Assert.True(grid.Children[columns].Bounds.Y >= grid.Children[0].Bounds.Bottom + 13);
        }
        SaveScreenshot(window, "grid-filled");
        window.GetVisualDescendants().OfType<TextBox>().Single().Text = "osXos";
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var filtered = Assert.Single(window.GetVisualDescendants().OfType<AppGrid>()); Assert.Single(filtered.Children);
        Assert.InRange(filtered.Children[0].Bounds.Width, 299, 400); // A partial final row keeps normal card widths.
        window.Close();
    }

    [AvaloniaFact]
    public async Task SelfUpdateShowsNotesAndOnlyClosesAfterSuccessfulHandoff()
    {
        if (HostPlatform.Os != "windows" || HostPlatform.Arch != "x64") return;
        var data = CoreTests.ForgeFixture(SelfUpdater.App.Id, "999.0.0");
        using var http = new HttpClient(new ReleaseHistoryTests.Handler(_ => new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(data) }));
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()), http);
        manager.Store.Put("releases", SelfUpdater.App.Id + ":stable", new ReleaseCache(SelfUpdateTests.Release(data), null, DateTimeOffset.UtcNow, null));
        var launcher = new FakeSelfUpdateLauncher();
        var main = new MainWindow(manager, false, launcher); main.Show(); main.Navigate("Settings"); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        main.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Update Airlift").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var dialog = Assert.Single(main.OwnedWindows); dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Contains(dialog.GetVisualDescendants().OfType<SelectableTextBlock>(), t => ReadText(t) == "Improvements");
        SaveScreenshot(dialog, "self-update-review");
        var install = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Download & update");
        install.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 200 && !install.IsEnabled; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.Equal(1, launcher.Calls); Assert.True(main.IsVisible); Assert.True(dialog.IsVisible);
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("Setup was cancelled") == true);
        launcher.Fail = false;
        install.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 200 && main.IsVisible; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.Equal(2, launcher.Calls); Assert.False(main.IsVisible);
    }

    [AvaloniaFact]
    public async Task CancellingSelfUpdateDownloadLeavesAirliftOpen()
    {
        if (HostPlatform.Os != "windows" || HostPlatform.Arch != "x64") return;
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = false;
        using var http = new HttpClient(new AsyncHandler(_ => { started = true; return pending.Task; }));
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()), http);
        manager.Store.Put("releases", SelfUpdater.App.Id + ":stable", new ReleaseCache(SelfUpdateTests.Release([1]), null, DateTimeOffset.UtcNow, null));
        var launcher = new FakeSelfUpdateLauncher();
        var main = new MainWindow(manager, false, launcher); main.Show(); main.Navigate("Updates"); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        main.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Update Airlift").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var dialog = Assert.Single(main.OwnedWindows); dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Download & update").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 200 && !started; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.True(started); dialog.Close();
        pending.TrySetCanceled();
        for (var i = 0; i < 10; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.Equal(0, launcher.Calls); Assert.True(main.IsVisible);
        using (manager.Store.AcquireOperationLock()) { } // Cancellation releases the workspace operation lock.
        main.Close();
    }

    [AvaloniaFact]
    public void AirliftUpdateIsVisibleWithoutAnyCatalogUpdates()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        manager.Store.Put("releases", SelfUpdater.App.Id + ":stable", new ReleaseCache(SelfUpdateTests.Release([1]), null, DateTimeOffset.UtcNow, null));
        var window = new MainWindow(manager, false); window.Show(); window.Navigate("Updates"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Update Airlift");
        Assert.True(window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "UpdateBadge").IsVisible);
        SaveScreenshot(window, "self-update-available"); window.Close();
    }

    private sealed class FakeSelfUpdateLauncher : ISelfUpdateLauncher
    {
        public bool Fail = true;
        public int Calls;
        public bool SupportsSilentUpdate => true;
        public bool Silent;
        public void Start(PreparedSelfUpdate update)
        {
            Assert.Equal(SelfUpdater.App.Id, ForgeInspector.Verify(update.File, update.Plan).Id);
            Calls++;
            Silent = update.Silent;
            if (Fail) throw new IOException("Setup was cancelled");
        }
    }

    [AvaloniaFact]
    public void EveryNativePageRendersWithoutMissingAssets()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var window = new MainWindow(manager, false); window.Show();
        var destination = Environment.GetEnvironmentVariable("AIRLIFT_SCREENSHOTS");
        foreach (var page in new[] { "Discover", "My library", "Updates", "Downloads", "Collections", "Sources", "Settings" })
        {
            window.Navigate(page); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => !string.IsNullOrWhiteSpace(t.Text));
            Assert.All(window.GetVisualDescendants().OfType<Image>(), image => Assert.NotNull(image.Source));
            if (destination != null)
            {
                Directory.CreateDirectory(destination); using var bitmap = new RenderTargetBitmap(new PixelSize(1330, 920)); bitmap.Render(window);
                bitmap.Save(Path.Combine(destination, page.Replace(" ", "-").ToLowerInvariant() + ".png"), new PngBitmapEncoderOptions());
            }
        }
        window.Close();
    }
    [AvaloniaFact]
    public void SearchNarrowsNativeCatalog()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory())); var window = new MainWindow(manager, false); window.Show();
        window.GetVisualDescendants().OfType<TextBox>().Single().Text = "descry"; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var text = window.GetVisualDescendants().OfType<TextBlock>().Select(x => x.Text).ToList();
        Assert.Contains("Descry", text); Assert.DoesNotContain("Typewriter", text); window.Close();
    }
    [AvaloniaFact]
    public void IdentityHoverStaysTransparentAndNavigationContentIsCentered()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var app = manager.Apps.Single(a => a.Name == "Cogas");
        manager.Store.Put("installed", app.Id, new InstalledApp(app.Id, "0.15.1", "test", "fixture"));
        var window = new MainWindow(manager, false); window.Show(); window.Navigate("My library"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        foreach (var button in window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("nav")))
        {
            var row = Assert.IsType<StackPanel>(button.Content);
            var offset = row.TranslatePoint(default, button)!.Value;
            Assert.InRange(Math.Abs(offset.Y + row.Bounds.Height / 2 - button.Bounds.Height / 2), 0, 1);
            Assert.Equal(VerticalAlignment.Center, button.VerticalContentAlignment);
        }
        var identity = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("identity"));
        var position = identity.TranslatePoint(new Point(20, 20), window)!.Value;
        window.MouseMove(position); Dispatcher.UIThread.RunJobs();
        Assert.True(identity.IsPointerOver);
        var presenter = identity.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
        Assert.Equal(0, Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background).Color.A);
        window.MouseDown(position, MouseButton.Left); Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, Assert.IsAssignableFrom<ISolidColorBrush>(presenter.Background).Color.A);
        SaveScreenshot(window, "identity-hover");
        // Move away before releasing, so the test doesn't open a details dialog.
        window.MouseMove(new Point(10, 10)); window.MouseUp(new Point(10, 10), MouseButton.Left);
        window.GetVisualDescendants().OfType<TextBox>().Single().Focus();
        identity.Focus(NavigationMethod.Tab); Dispatcher.UIThread.RunJobs();
        Assert.True(identity.IsKeyboardFocusWithin); Assert.Equal(1, presenter.BorderThickness.Top);
        window.Close();
    }
    [AvaloniaFact]
    public async Task ReleaseHistoryRendersNotesAssetsAndEveryIndexedVersion()
    {
        using var http = new HttpClient(new ReleaseHistoryTests.Handler(_ => ReleaseHistoryTests.IndexResponse(ReleaseHistoryTests.IndexJson(
            ReleaseHistoryTests.ReleaseJson("v2.0.0"), ReleaseHistoryTests.ReleaseJson("v1.0.0", published: "2026-01-01T00:00:00Z")))));
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()), http);
        using (var json = System.Text.Json.JsonDocument.Parse(ReleaseHistoryTests.ReleaseJson("v2.0.0")))
            manager.Store.Put("releases", CoreTests.App.Id + ":stable", new ReleaseCache(GitHubClient.ParseRelease(json.RootElement, CoreTests.App.Repository), null, DateTimeOffset.UtcNow, null));
        var main = new MainWindow(manager, false); main.Show(); main.Navigate("Sources"); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        main.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Releases").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var window = Assert.Single(main.OwnedWindows); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var history = window.GetVisualDescendants().OfType<ReleaseHistoryView>().Single();
        await history.LoadAsync(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var text = window.GetVisualDescendants().OfType<TextBlock>().Select(x => x.Text).ToList();
        Assert.Contains("v2.0.0", text); Assert.Contains("Descry-Setup-2.0.0.exe", text);
        Assert.Contains(window.GetVisualDescendants().OfType<SelectableTextBlock>(), t => ReadText(t).Contains("Faster startup"));
        Assert.Contains("v1.0.0", text); // The index holds the whole history, so nothing is left to page through.
        Assert.False(window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Load older releases").IsVisible);
        SaveScreenshot(window, "release-history");
        window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Overview").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Latest release  ·  v2.0.0");
        SaveScreenshot(window, "app-overview"); window.Close(); main.Close();
    }
    [AvaloniaFact]
    public void CheckedGlyphContrastsWithAccentInNormalHoverPressedAndDisabledStates()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var window = new MainWindow(manager, false); window.Show(); window.Navigate("Settings"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var check = window.GetVisualDescendants().OfType<CheckBox>().Single();
        var glyph = check.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single(p => p.Name == "CheckGlyph");
        var square = check.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "NormalRectangle");
        void AssertContrast()
        {
            Assert.Equal(Color.Parse("#25311C"), Assert.IsAssignableFrom<ISolidColorBrush>(glyph.Fill).Color);
            Assert.True(Assert.IsAssignableFrom<ISolidColorBrush>(square.Background).Color.G > 180);
            Assert.Equal(1, glyph.Opacity);
        }
        AssertContrast(); var point = check.TranslatePoint(new Point(10, 15), window)!.Value;
        window.MouseMove(point); Dispatcher.UIThread.RunJobs(); AssertContrast();
        window.MouseDown(point, MouseButton.Left); Dispatcher.UIThread.RunJobs(); AssertContrast();
        window.MouseUp(point, MouseButton.Left); Dispatcher.UIThread.RunJobs(); Assert.False(manager.Settings.CheckOnStartup); Assert.Equal(0, glyph.Opacity);
        check.Focus(NavigationMethod.Tab); window.KeyPress(Key.Space, Avalonia.Input.RawInputModifiers.None, PhysicalKey.Space, " "); window.KeyRelease(Key.Space, Avalonia.Input.RawInputModifiers.None, PhysicalKey.Space, " "); Dispatcher.UIThread.RunJobs();
        Assert.True(manager.Settings.CheckOnStartup); AssertContrast(); SaveScreenshot(window, "checkbox-contrast");
        check.IsEnabled = false; Dispatcher.UIThread.RunJobs(); AssertContrast(); window.Close();
    }
    [AvaloniaFact]
    public async Task PreferencesStayOpenAndSlowPreviewCannotOverwriteTheSelectedStableChannel()
    {
        var preview = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var previewStarted = false;
        var indexJson = ReleaseHistoryTests.IndexJson(ReleaseHistoryTests.ReleaseJson("v3.0.0-rc.1", true), ReleaseHistoryTests.ReleaseJson("v2.0.0"));
        using var http = new HttpClient(new AsyncHandler(_ =>
        {
            // Only the preview channel needs the index here; the stable release is already saved.
            if (!previewStarted) { previewStarted = true; return preview.Task; }
            return Task.FromResult(ReleaseHistoryTests.IndexResponse(indexJson));
        }));
        var store = new StateStore(CoreTests.TestDirectory()); var app = CoreTests.App;
        using (var json = System.Text.Json.JsonDocument.Parse(ReleaseHistoryTests.ReleaseJson("v2.0.0")))
            store.Put("releases", app.Id + ":stable", new ReleaseCache(GitHubClient.ParseRelease(json.RootElement, app.Repository), null, DateTimeOffset.UtcNow, null));
        store.Put("installed", app.Id, new InstalledApp(app.Id, "1.0.0", "fixture", "fixture"));
        using var manager = new PackageManager(store, http);
        var main = new MainWindow(manager, false); main.Show(); main.Navigate("My library"); main.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        main.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("identity")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var dialog = Assert.Single(main.OwnedWindows); dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var pin = dialog.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "PinVersion");
        var channel = dialog.GetVisualDescendants().OfType<CheckBox>().Single(b => b.Name == "IncludePrereleases");
        void ClickCheck(CheckBox check)
        {
            check.BringIntoView(); dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var point = check.TranslatePoint(new Point(10, 15), dialog)!.Value;
            dialog.MouseMove(point); dialog.MouseDown(point, MouseButton.Left); dialog.MouseUp(point, MouseButton.Left); Dispatcher.UIThread.RunJobs();
        }
        ClickCheck(pin); Assert.True(manager.Preferences(app).Pinned); Assert.True(dialog.IsVisible);
        ClickCheck(channel); Assert.True(previewStarted); Assert.True(manager.Preferences(app).IncludePrerelease); Assert.True(dialog.IsVisible);
        Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<Button>(), b => b.IsEnabled && (b.Content as string)?.StartsWith("Update to ") == true);
        ClickCheck(channel); Assert.False(manager.Preferences(app).IncludePrerelease); Assert.True(dialog.IsVisible);
        preview.SetResult(ReleaseHistoryTests.IndexResponse(indexJson));
        for (var i = 0; i < 200 && (manager.Store.Get<ReleaseCache>("releases", app.Id + ":preview")?.Release == null ||
            !dialog.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Latest release  ·  v2.0.0")); i++)
        { await Task.Delay(10); dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        Assert.True(dialog.IsVisible); Assert.False(channel.IsChecked); Assert.True(pin.IsChecked);
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Latest release  ·  v2.0.0");
        if (HostPlatform.Os == "windows" && HostPlatform.Arch == "x64")
            Assert.Contains(dialog.GetVisualDescendants().OfType<Button>(), b => b.IsEnabled && b.Content as string == "Update to 2.0.0");
        else Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<Button>(), b => (b.Content as string)?.StartsWith("Update to ") == true);
        Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<Button>(), b => (b.Content as string)?.Contains("3.0.0-rc.1") == true);
        ClickCheck(channel); dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs(); // The cached preview should now update this same dialog.
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Latest release  ·  v3.0.0-rc.1");
        if (HostPlatform.Os == "windows" && HostPlatform.Arch == "x64")
            Assert.Contains(dialog.GetVisualDescendants().OfType<Button>(), b => b.IsEnabled && b.Content as string == "Update to 3.0.0-rc.1");
        SaveScreenshot(dialog, "preferences-open"); dialog.Close(); main.Close();
        var persisted = new StateStore(store.Root).Get<AppPreferences>("preferences", app.Id)!;
        Assert.True(persisted.Pinned); Assert.True(persisted.IncludePrerelease);
    }
    [AvaloniaFact]
    public void MarkdownRendersFormattingAndOnlyActivatesHttpsLinks()
    {
        const string source = "## Improvements\n\n**Bold** and *italic* with `inline code` and ~~removed~~.\n\n- Parent\n  - Child\n\n1. First\n2. Second\n\n> A useful quote\n\n```csharp\nvar version = 2;\n```\n\n| Platform | Status |\n| --- | --- |\n| Windows | Ready |\n\n[Changelog](https://github.com/fezcode/Descry/releases) [Blocked](file:///etc/passwd)\n\n<script>alert(1)</script>";
        var opened = new List<string>();
        var notes = new MarkdownNotes(source, "https://github.com/fezcode/Descry/releases/tag/v2", url => { opened.Add(url); return Task.CompletedTask; });
        var window = new Window { Width = 760, Height = 860, Content = new ScrollViewer { Content = notes, Padding = new Thickness(27) } }; window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var paragraphs = window.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
        Assert.Contains(paragraphs, p => ReadText(p) == "Improvements" && p.FontSize == 19);
        Assert.Contains(paragraphs.SelectMany(p => p.Inlines?.OfType<Span>() ?? []), s => s.FontWeight == FontWeight.Bold);
        Assert.Contains(paragraphs.SelectMany(p => p.Inlines?.OfType<Span>() ?? []), s => s.FontStyle == FontStyle.Italic);
        Assert.Contains(paragraphs, p => ReadText(p).Contains("var version = 2;"));
        Assert.Contains(paragraphs, p => ReadText(p) == "Ready"); Assert.Contains(paragraphs, p => ReadText(p) == "Child");
        var links = window.GetVisualDescendants().OfType<Button>().ToList(); Assert.Single(links);
        links[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Assert.Single(opened);
        Assert.False(MarkdownNotes.TryResolveLink(new Uri("https://github.com/a/b"), "javascript:alert(1)", out _));
        Assert.True(MarkdownNotes.TryResolveLink(new Uri("https://github.com/a/b"), "/a/b/issues/1", out var relative)); Assert.Equal("https://github.com/a/b/issues/1", relative!.AbsoluteUri);
        SaveScreenshot(window, "markdown-notes"); window.Close();
    }
    [AvaloniaFact]
    public async Task AScheduledCheckFindsANewReleaseWithoutBeingAsked()
    {
        var app = CoreTests.App; var store = new StateStore(CoreTests.TestDirectory()); var earlier = DateTimeOffset.UtcNow.AddMinutes(-20);
        // Settings saved before the interval was in minutes keep the rest and pick up the new default.
        store.Put("settings", "main", new { CheckOnStartup = false, CheckIntervalHours = 6, Theme = "altitude" });
        Assert.Equal(new AppSettings(false, 5, "altitude"), store.Get<AppSettings>("settings", "main"));
        store.Put("release-index", "main", new ReleaseIndexCache(ReleaseHistoryTests.IndexJson(ReleaseHistoryTests.ReleaseJson("v1.0.0")), null, earlier, null));
        using (var json = System.Text.Json.JsonDocument.Parse(ReleaseHistoryTests.ReleaseJson("v1.0.0")))
            store.Put("releases", app.Id + ":stable", new ReleaseCache(GitHubClient.ParseRelease(json.RootElement, app.Repository), null, earlier, null));
        var calls = 0;
        using var http = new HttpClient(new AsyncHandler(_ => { calls++; return Task.FromResult(ReleaseHistoryTests.IndexResponse(ReleaseHistoryTests.IndexJson(ReleaseHistoryTests.ReleaseJson("v2.0.0")))); }));
        using var manager = new PackageManager(store, http, new InstalledFixture(app));
        var window = new MainWindow(manager); window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        for (var i = 0; i < 150; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.Equal(0, calls); // Startup checks are off and 5 minutes have not passed.
        manager.SetSettings(manager.Settings with { CheckIntervalMinutes = 0 });
        for (var i = 0; i < 500 && manager.Release(app)?.Release?.Version != "2.0.0"; i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.Equal("2.0.0", manager.Release(app)!.Release!.Version); Assert.True(manager.HasUpdate(app));
        Assert.Equal(1, calls); window.Close();
    }
    [AvaloniaFact]
    public async Task StartupReadsTheIndexOnceAndShowsUpdates()
    {
        var app = CoreTests.App; var store = new StateStore(CoreTests.TestDirectory());
        using (var json = System.Text.Json.JsonDocument.Parse(ReleaseHistoryTests.ReleaseJson("v1.0.0")))
            store.Put("releases", app.Id + ":stable", new ReleaseCache(GitHubClient.ParseRelease(json.RootElement, app.Repository), null, DateTimeOffset.UtcNow.AddHours(-1), null));
        var calls = 0;
        var index = ReleaseHistoryTests.Index((app.Repository, true, [ReleaseHistoryTests.ReleaseJson("v2.0.0")]),
            (SelfUpdater.Repository, true, [ReleaseHistoryTests.ReleaseJson("v0.0.1", repository: SelfUpdater.Repository)]));
        using var http = new HttpClient(new AsyncHandler(_ => { calls++; return Task.FromResult(ReleaseHistoryTests.IndexResponse(index)); }));
        using var manager = new PackageManager(store, http, new InstalledFixture(app));
        var window = new MainWindow(manager); window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        for (var i = 0; i < 50 && !window.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == "Review updates →"); i++)
        { await Task.Delay(100); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "1 app update available");
        Assert.Contains(window.GetVisualDescendants().OfType<Button>(), b => b.Content as string == "Update");
        var badge = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "UpdateBadge"); Assert.True(badge.IsVisible);
        SaveScreenshot(window, "updates-discover");
        window.Navigate("Updates"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Update available · 1.0.0 → 2.0.0");
        for (var i = 0; i < 50 && !window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.StartsWith("Release check complete.") == true); i++)
        { await Task.Delay(20); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("1 update available.") == true);
        Assert.Equal(1, calls); // Every app and Airlift itself came from the same request.
        SaveScreenshot(window, "updates-available"); window.Close();
    }
    [AvaloniaFact]
    public void MissingReleasesAndPinnedAppsNeverClaimEverythingWasChecked()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory())); var app = CoreTests.App;
        manager.Store.Put("installed", app.Id, new InstalledApp(app.Id, "1.0.0", "fixture", "fixture"));
        manager.Store.Put("releases", app.Id + ":stable", new ReleaseCache(null, null, DateTimeOffset.UtcNow, "No public release found for this channel."));
        var window = new MainWindow(manager, false); window.Show(); window.Navigate("Updates"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Some updates couldn’t be checked.");
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "You’re all caught up.");
        manager.SetPreferences(app, new AppPreferences(Pinned: true)); window.Navigate("Updates"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Your installed versions are pinned.");
        window.Close();
    }
    [AvaloniaFact]
    public void AppsWithoutAPublicRepositoryAreHiddenUnlessInstalled()
    {
        using var manager = new PackageManager(new StateStore(CoreTests.TestDirectory()));
        var hidden = manager.Apps.Single(a => a.Name == "Cogas");
        manager.Store.Put("releases", hidden.Id + ":stable", new ReleaseCache(null, null, DateTimeOffset.UtcNow, null, Unavailable: true));
        string[] Texts(Window w) => w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
        var window = new MainWindow(manager, false); window.Show();
        foreach (var page in new[] { "Discover", "Sources", "Collections" })
        {
            window.Navigate(page); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain("Cogas", Texts(window));
        }
        manager.Store.Put("installed", hidden.Id, new InstalledApp(hidden.Id, "1.0.0", "fixture", "fixture"));
        window.Navigate("My library"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Contains("Cogas", Texts(window));
        window.Navigate("Updates"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain("Some updates couldn’t be checked.", Texts(window));
        window.Close();
    }
    private sealed class InstalledFixture(CatalogApp installedApp) : IPlatformProvider
    {
        public InstalledApp? FindInstalled(CatalogApp app) => app.Id == installedApp.Id ? new(app.Id, "1.0.0", "fixture", "fixture") : null;
        public Task<InstalledApp> InstallAsync(PackagePlan plan, string file, CancellationToken ct) => throw new NotSupportedException();
        public Task UninstallAsync(CatalogApp app, InstalledApp installed, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class AsyncHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request).WaitAsync(ct);
    }
    private static void SaveScreenshot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("AIRLIFT_SCREENSHOTS") is not { } destination) return;
        Directory.CreateDirectory(destination); using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Width, (int)window.Height)); bitmap.Render(window);
        bitmap.Save(Path.Combine(destination, name + ".png"), new PngBitmapEncoderOptions());
    }
    private static string ReadText(SelectableTextBlock text) => text.Inlines?.Text ?? text.Text ?? "";
}


