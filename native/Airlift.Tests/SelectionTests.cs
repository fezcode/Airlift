using Airlift.Core;
using Airlift.Desktop;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Airlift.Tests;

public sealed class SelectionTests
{
    private static bool Supported => HostPlatform.Os == "windows" && HostPlatform.Arch == "x64";
    private static void Settle(Window window) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private static IEnumerable<T> Find<T>(Window window) where T : Control => window.GetVisualDescendants().OfType<T>();
    private static Button ButtonOf(Window window, string text) => Find<Button>(window).Single(b => b.Content as string == text);
    private static void Click(Button button) { Assert.True(button.IsEffectivelyEnabled); button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); }
    private static CheckBox Pick(Window window, CatalogApp app) => Find<CheckBox>(window).Single(c => c.Name == "Select." + app.Id);
    private static CheckBox Include(Window window, CatalogApp app) => Find<CheckBox>(window).Single(c => c.Name == "Include." + app.Id);
    private static bool Shows(Window window, string text) => Find<TextBlock>(window).Any(t => t.IsEffectivelyVisible && t.Text?.Contains(text) == true);
    private static async Task<Window> Dialog(Window main, Func<Window, bool>? match = null)
    {
        for (var i = 0; i < 500; i++)
        {
            if (main.OwnedWindows.FirstOrDefault(w => match?.Invoke(w) ?? true) is { } found) { Settle(found); return found; }
            await Task.Delay(10); Dispatcher.UIThread.RunJobs();
        }
        throw new TimeoutException("No dialog opened.");
    }
    private static MainWindow Open(BatchFixture fixture, string page = "Discover")
    {
        fixture.Manager.RefreshInventory();
        var main = new MainWindow(fixture.Manager, false); main.Show(); main.Navigate(page); Settle(main); return main;
    }
    // Index 0 is new, 1 has an update, 2 is up to date.
    private static BatchFixture Mixed(int count = 3, params int[] unverified)
    {
        var fixture = new BatchFixture(count, unverified); fixture.Provider.Add(fixture.Apps[1], "0.9.0"); fixture.Provider.Add(fixture.Apps[2], "1.0.0"); return fixture;
    }

    [AvaloniaTheory]
    [InlineData("+ Get", 0, "Install")]
    [InlineData("Update", 1, "Update")]
    public async Task GetAndUpdateStandOutAndGoStraightToTheConfirmation(string label, int index, string verb)
    {
        if (!Supported) return;
        using var fixture = Mixed(); var main = Open(fixture);
        Assert.Contains("primary", ButtonOf(main, label).Classes); Assert.DoesNotContain("primary", ButtonOf(main, "Manage").Classes);
        Click(ButtonOf(main, label));
        var review = await Dialog(main); Assert.Equal($"{verb} {fixture.Apps[index].Name}?", review.Title);
        review.Close(); Dispatcher.UIThread.RunJobs(); main.Close();
    }

    [AvaloniaFact]
    public void OnlyAppsWithSomethingToInstallCanBeSelected()
    {
        if (!Supported) return;
        using var fixture = Mixed(4); fixture.Provider.Add(fixture.Apps[3], "0.9.0"); fixture.Manager.SetPreferences(fixture.Apps[3], new(Pinned: true));
        var main = Open(fixture); Assert.DoesNotContain(Find<CheckBox>(main), c => c.Name?.StartsWith("Select.") == true);
        Click(ButtonOf(main, "Select")); Settle(main);
        Assert.Equal([true, true, false, false], fixture.Apps.Select(a => Pick(main, a).IsEnabled));
        Assert.True(Shows(main, "0 selected")); Assert.False(ButtonOf(main, "Review").IsEnabled);
        Click(ButtonOf(main, "Select all")); Settle(main);
        Assert.Equal([true, true, false, false], fixture.Apps.Select(a => Pick(main, a).IsChecked == true)); Assert.True(Shows(main, "2 selected"));
        Find<TextBox>(main).First().Text = "e"; Settle(main); Assert.True(Shows(main, "2 selected")); // Searching keeps the choice.
        Save(main, "selection-cards"); Click(ButtonOf(main, "List")); Save(main, "selection-list");
        Click(ButtonOf(main, "Cancel")); Settle(main); Click(ButtonOf(main, "Grid")); Save(main, "cards");
        Assert.DoesNotContain(Find<CheckBox>(main), c => c.Name?.StartsWith("Select.") == true); Assert.False(Shows(main, "selected"));
        main.Close();
    }

    [AvaloniaTheory]
    [InlineData("meadow")]
    [InlineData("altitude")]
    public async Task SeveralAppsAreReviewedOnceInstalledSilentlyAndSummarised(string theme)
    {
        if (!Supported) return;
        using var fixture = Mixed(5, unverified: 3); fixture.Provider.Fails.Add(fixture.Apps[4].Id);
        Assert.Contains(Themes.All, t => t.Id == theme); Themes.Apply(theme, Application.Current);
        try
        {
            var main = Open(fixture); Click(ButtonOf(main, "Select")); Settle(main);
            foreach (var index in new[] { 0, 1, 3, 4 }) Pick(main, fixture.Apps[index]).IsChecked = true;
            Settle(main); Assert.True(Shows(main, "4 selected")); Save(main, "selection-" + theme);
            Click(ButtonOf(main, "Review")); var review = await Dialog(main);
            Assert.True(Find<CheckBox>(review).Single(c => c.Name == "InstallSilently").IsChecked);
            Assert.True(Include(review, fixture.Apps[0]).IsChecked); Assert.False(Include(review, fixture.Apps[3]).IsChecked);
            Assert.True(Shows(review, "No published checksum")); Assert.True(Shows(review, "0.9.0 → 1.0.0")); Save(review, "batch-review-" + theme);
            Click(ButtonOf(review, "Continue with 3 apps"));
            var summary = await Dialog(main, w => w.Title == "2 of 3 apps are ready");
            Assert.True(Shows(summary, "Installer failed")); Save(summary, "batch-summary-" + theme);
            Assert.Equal([fixture.Apps[0].Id, fixture.Apps[4].Id], fixture.Provider.SilentInstalls); Assert.Equal([fixture.Apps[1].Id], fixture.Provider.SilentUpdates);
            Click(ButtonOf(summary, "Done")); Settle(main); main.Close();
        }
        finally { Themes.Apply(Themes.All[0].Id, Application.Current); }
    }

    [AvaloniaFact]
    public async Task UpdateAllReviewsEveryUpdateAndLeavesNewAppsAlone()
    {
        if (!Supported) return;
        using var fixture = Mixed(4); fixture.Provider.Add(fixture.Apps[3], "0.9.0");
        var main = Open(fixture, "Updates"); Click(ButtonOf(main, "Update all")); var review = await Dialog(main);
        Assert.Equal(new[] { "Include." + fixture.Apps[1].Id, "Include." + fixture.Apps[3].Id }, Find<CheckBox>(review).Select(c => c.Name).Where(n => n?.StartsWith("Include.") == true));
        Find<CheckBox>(review).Single(c => c.Name == "InstallSilently").IsChecked = false; Settle(review);
        Click(ButtonOf(review, "Update 2 apps")); var summary = await Dialog(main, w => w.Title == "2 apps are ready");
        Assert.Empty(fixture.Provider.SilentUpdates); Assert.Equal(2, fixture.Provider.Order.Count);
        Click(ButtonOf(summary, "Done")); main.Navigate("Updates"); Settle(main);
        Assert.DoesNotContain(Find<Button>(main), b => b.Content as string == "Update all"); main.Close();
    }

    private static void Save(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("AIRLIFT_SCREENSHOTS") is not { } destination) return;
        Settle(window); Directory.CreateDirectory(destination);
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height)); bitmap.Render(window);
        bitmap.Save(Path.Combine(destination, name + ".png"), new PngBitmapEncoderOptions());
    }
}
