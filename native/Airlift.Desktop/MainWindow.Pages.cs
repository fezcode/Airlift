using Airlift.Core;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using System.Text.Json;

namespace Airlift.Desktop;
public sealed partial class MainWindow
{
    private void BuildDownloads(StackPanel content)
    {
        content.Children.Add(Ui.Between(Ui.Text("Activity", 18), Ui.Row(10,
            Ui.AsyncButton("Clear old installers", ClearOldInstallers),
            Ui.Button("Clear completed", () => { _manager.ClearHistory(); Render(); }, "link"))));
        var operations = _manager.Store.All<Operation>("operations").OrderByDescending(o => o.Started).ToList();
        if (operations.Count == 0) { content.Children.Add(Empty("A clear runway.", "Downloads, installations and updates will appear here.")); return; }
        foreach (var operation in operations)
        {
            var app = _manager.Apps.Single(a => a.Id == operation.AppId);
            var progress = new ProgressBar { Minimum = 0, Maximum = 100, Value = operation.Progress, IsIndeterminate = operation.Status is "Installing" or "Uninstalling" or "Reconciling" };
            var actions = Ui.Row(8);
            if (operation.CanCancel) actions.Children.Add(Ui.Button("Pause", () => _manager.Pause(operation.Id)));
            else if (!operation.Active && operation.Status is "Paused" or "Failed" or "Interrupted") actions.Children.Add(Ui.AsyncButton("Review & retry", () => Details(app)));
            if (operation.File is { } file && File.Exists(file)) actions.Children.Add(Ui.AsyncButton("Show file", async () => await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(Path.GetDirectoryName(file)!))));
            var heading = Ui.Between(Ui.Row(13, Ui.Icon(app, 38), Ui.Stack(4, Ui.Text(operation.AppName + "  ·  " + operation.Action, 14), Ui.MutedText(operation.Version + "  ·  " + operation.Status, 10))), actions);
            content.Children.Add(Ui.Card(Ui.Stack(15, heading, progress, Ui.MutedText(operation.Message, 11)), 20));
        }
    }
    private void BuildCollections(StackPanel content)
    {
        var choices = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 14 };
        var index = 0;
        foreach (var (collection, description, color) in new[] {
            ("Everyday essentials", "A little less friction. A lot more flow.", (Func<Palette, string>)(p => p.CollectionOne)),
            ("The creative desk", "Space for your next good idea.", p => p.CollectionTwo),
            ("After hours", "Good tools for your downtime.", p => p.CollectionThree) })
        {
            var number = ++index;
            var button = Ui.Button("", () => { _collection = collection; Render(); }, "identity"); button.HorizontalAlignment = HorizontalAlignment.Stretch; button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            var card = Ui.Card(Ui.Stack(15, Ui.MutedText($"COLLECTION  /  0{number}", 9), Ui.Text(collection, 21, weight: FontWeight.SemiBold), Ui.MutedText(description, 11), Ui.Text(_collection == collection ? "Exploring this collection  ↓" : "Explore collection  →", 11, p => p.Accent)), 22, color);
            if (_collection == collection) card.BorderBrush = Ui.Lime;
            button.Content = card; choices.Children.Add(button); Grid.SetColumn(button, number - 1);
        }
        content.Children.Add(choices);
        var apps = _manager.VisibleApps.Where(a => _collection == "The creative desk" ? a.Category is "Creative" or "Productivity" : _collection == "After hours" ? a.Category is "Media" or "Gaming" : a.Name is "clockt" or "Hisashi" or "Atelier" or "pidi").ToList();
        content.Children.Add(Ui.Between(Ui.Text($"{apps.Count} apps in this collection", 17), Ui.AsyncButton("Download available apps  ↓", async () =>
        {
            var plans = new List<PackagePlan>(); foreach (var app in apps) { try { plans.Add(_manager.Plan(app)); } catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { } }
            if (plans.Count == 0) { Notice("Check releases first. This collection has no mapped packages available for this computer yet."); return; }
            if (!await Confirm("Download this collection?", $"Download {plans.Count} packages ({Ui.Bytes(plans.Sum(p => p.Asset.Size))}) from their public GitHub releases. Installation can be started individually after review.", "Download collection")) return;
            foreach (var plan in plans) _ = RunOperation(plan.App, "download", false);
            Navigate("Downloads");
        })));
        content.Children.Add(Cards(apps));
    }
    private void BuildSources(StackPanel content)
    {
        content.Children.Add(Ui.Card(Ui.Between(Ui.Stack(8, Ui.Text("GitHub Releases", 21, weight: FontWeight.SemiBold), Ui.MutedText($"{_manager.VisibleApps.Count} public repositories · No sign-in required", 12)), Ui.AsyncButton(_checking ? "Checking…" : "↻ Check releases", () => CheckReleases(true), enabled: !_checking))));
        foreach (var app in _manager.VisibleApps)
        {
            var cache = _manager.Release(app); var release = cache?.Release; var preferences = _manager.Preferences(app);
            var metadata = Ui.Stack(9, Ui.AsyncButton(app.Repository + "  ↗", () => OpenUrl($"https://github.com/{app.Repository}/releases"), "link"),
                Ui.MutedText(release == null ? (cache?.Unavailable == true ? PackageManager.NotPublic : cache?.Error ?? "Not checked yet") : $"{release.Tag}  ·  {release.Published.LocalDateTime:d}  ·  {(preferences.IncludePrerelease ? "Prereleases included" : "Stable channel")}", 11));
            if (cache?.Error != null && release != null) metadata.Children.Add(Ui.MutedText("Cached release · " + cache.Error, 10));
            var card = Ui.Stack(14, Ui.Between(Ui.Row(13, Ui.Icon(app, 38), metadata), Ui.AsyncButton("Releases", () => Details(app, true))));
            if (release != null)
            {
                foreach (var asset in release.Assets)
                    card.Children.Add(Ui.Between(Ui.AsyncButton(asset.Name + "  ↗", () => OpenUrl(asset.Url), "link"), Ui.MutedText(Ui.Bytes(asset.Size) + (asset.Sha256 != null ? "  ·  SHA-256 available" : "  ·  no digest"), 10)));
            }
            content.Children.Add(Ui.Card(card, 20));
        }
    }
    private void BuildSettings(StackPanel content)
    {
        var startup = new CheckBox { Content = "Check for releases when Airlift starts", IsChecked = _manager.Settings.CheckOnStartup };
        startup.IsCheckedChanged += (_, _) => _manager.SetSettings(_manager.Settings with { CheckOnStartup = startup.IsChecked == true });
        var intervals = new (int Minutes, string Label)[] { (5, "5 minutes"), (15, "15 minutes"), (60, "1 hour"), (360, "6 hours"), (1440, "24 hours") };
        var interval = new ComboBox { Name = "CheckInterval", ItemsSource = intervals.Select(i => i.Label).ToArray(), SelectedIndex = Array.FindIndex(intervals, i => i.Minutes == _manager.Settings.CheckIntervalMinutes), Width = 130 };
        interval.SelectionChanged += (_, _) => { if (interval.SelectedIndex >= 0) _manager.SetSettings(_manager.Settings with { CheckIntervalMinutes = intervals[interval.SelectedIndex].Minutes }); };
        content.Children.Add(Appearance());
        content.Children.Add(Ui.Card(Ui.Stack(20, Ui.Text("Release tracking", 19), startup, Ui.Between(Ui.Stack(5, Ui.Text("Background check interval", 13), Ui.MutedText("How often Airlift looks for new releases while it is open. Updates always wait for your review.", 11)), interval))));
        var inventory = Ui.Between(Ui.Stack(5, Ui.Text("Installed apps", 13), Ui.MutedText("Reconcile Airlift with installed Forge apps on this computer.", 11)), Ui.AsyncButton("Refresh inventory", async () => { try { await Task.Run(_manager.RefreshInventory); Notice("Installed apps refreshed."); Render(); } catch (Exception e) { Notice(e.Message); } }));
        var storage = Ui.Between(Ui.Stack(5, Ui.Text("Local storage", 13), Ui.MutedText(_manager.Store.Root, 10)), Ui.AsyncButton("Open folder", async () => await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(_manager.Store.Root))));
        content.Children.Add(Ui.Card(Ui.Stack(18, Ui.Text("Your workspace", 19), inventory, storage)));
        content.Children.Add(Ui.Card(Ui.Stack(14, Ui.Text("Installer cache", 19),
            Ui.MutedText("Remove downloaded installers older than your installed apps, including Airlift. Current versions, newer updates and unfinished downloads are kept.", 12),
            Ui.AsyncButton("Clear old installers", ClearOldInstallers))));
        var setupActions = Ui.Row(10, Ui.AsyncButton("Export setup", ExportSetup), Ui.AsyncButton("Import setup", ImportSetup));
        content.Children.Add(Ui.Card(Ui.Stack(17, Ui.Text("Take your setup with you", 19), Ui.MutedText("Export app identities, version pins and channel preferences. Importing updates preferences; it does not install or remove applications.", 12), setupActions)));
        content.Children.Add(SelfUpdateCard());
        content.Children.Add(Ui.Card(Ui.Stack(14, Ui.Text("Support Airlift", 19),
            Ui.MutedText("Airlift is free and open source. A star on GitHub costs you one click and helps other people find it.", 12),
            Ui.Row(9, Ui.AsyncButton("★  Star on GitHub", () => OpenUrl(SelfUpdater.RepositoryUrl), "primary"),
                Ui.AsyncButton("Report an issue  ↗", () => OpenUrl(SelfUpdater.RepositoryUrl + "/issues"), "link")))));
    }
    /// <summary>One tile per theme. New palettes appear here without touching this method.</summary>
    private Control Appearance()
    {
        var tiles = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var palette in Themes.All)
        {
            var chosen = Themes.Current.Id == palette.Id;
            var swatches = Ui.Row(6);
            foreach (var hex in new[] { palette.Accent, palette.Card, palette.Raised, palette.Line })
                swatches.Children.Add(new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Background = Brush.Parse(hex), BorderBrush = Brush.Parse(palette.Line), BorderThickness = new Thickness(1) });
            var tile = Ui.Button("", () => SelectTheme(palette), "identity");
            tile.Name = "ThemeTile." + palette.Id;
            tile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            tile.Margin = new Thickness(0, 0, 12, 0);
            Avalonia.Automation.AutomationProperties.SetName(tile, palette.Name);
            var body = Ui.Card(Ui.Stack(12, swatches,
                Ui.Stack(4, Ui.Text(palette.Name, 15, weight: FontWeight.SemiBold), Ui.MutedText(palette.Summary, 11)),
                Ui.Text(chosen ? "In use" : "Use this theme", 11, chosen ? p => p.Accent : p => p.Muted)), 16, _ => palette.Window);
            body.Name = "ThemeTile." + palette.Id;
            body.Width = 210;
            if (chosen) body.BorderBrush = Ui.Lime;
            tile.Content = body; tiles.Children.Add(tile);
        }
        return Ui.Card(Ui.Stack(16, Ui.Text("Appearance", 19),
            Ui.MutedText("Airlift keeps your choice between sessions. Each app's own colour stays its own.", 12), tiles));
    }
    private void SelectTheme(Palette palette)
    {
        if (Themes.Current.Id == palette.Id) return;
        _manager.SetSettings(_manager.Settings with { Theme = palette.Id });
        Themes.Apply(palette.Id, Application.Current);
        Render();
    }
    /// <summary>A problem the person asked for and should see, rather than a line they may miss.</summary>
    private async Task Problem(string title, string advice, string? detail = null)
    {
        var window = Dialog(title, 480);
        var body = Ui.Stack(18, Ui.Text(title, 21, weight: FontWeight.SemiBold), Ui.MutedText(advice, 12));
        if (!string.IsNullOrWhiteSpace(detail))
        {
            var reported = Ui.Card(Ui.MutedText(detail, 11), 14, p => p.Code);
            reported.Name = "ProblemDetail"; body.Children.Add(reported);
        }
        var buttons = Ui.Row(9,
            Ui.Button("See sources", () => { window.Close(); Navigate("Sources"); }, "link"),
            Ui.Button("Close", window.Close, "primary"));
        buttons.HorizontalAlignment = HorizontalAlignment.Right; body.Children.Add(buttons);
        Frame(window, new Border { Child = body, Padding = new Thickness(28, 10, 28, 28) });
        await window.ShowDialog(this);
    }
    private async Task ClearOldInstallers()
    {
        try
        {
            var old = await Task.Run(_manager.FindOldInstallers);
            if (old.Count == 0) { Notice("No old installers to clear."); return; }
            if (!await Confirm("Clear old installers?", $"Remove {old.Count} cached installers and free {Ui.Bytes(old.Sum(i => i.Bytes))}? Only versions older than your installed apps will be removed.", "Clear installers")) return;
            var result = await Task.Run(() => _manager.ClearOldInstallers(old));
            Notice($"Removed {result.Removed} installers · freed {Ui.Bytes(result.Bytes)}." + (result.Skipped > 0 ? $" Kept {result.Skipped} files that are in use or no longer eligible." : ""));
            Render();
        }
        catch (IOException) { Notice("Finish the active download or installation, then try clearing installers again."); }
        catch (Exception e) { Notice("Could not clear installers: " + e.Message); }
    }
    private async Task ExportSetup()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export Airlift setup", SuggestedFileName = "airlift-setup.json", FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }] });
        if (file == null) return;
        var setup = new SetupDocument(1, _manager.Apps.Where(a => _manager.Installed(a) != null || _manager.Preferences(a) != new AppPreferences()).Select(a => new SetupEntry(a.Id, _manager.Installed(a)?.Version, _manager.Preferences(a))).ToList());
        await using var stream = await file.OpenWriteAsync(); stream.SetLength(0); await JsonSerializer.SerializeAsync(stream, setup, JsonData.Options); Notice("Setup exported.");
    }
    private async Task ImportSetup()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Import Airlift setup", AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }] });
        if (files.Count == 0) return;
        try
        {
            await using var stream = await files[0].OpenReadAsync(); using var reader = new StreamReader(stream); var json = await reader.ReadToEndAsync();
            var setup = SetupDocument.Parse(json, _manager.Apps);
            if (!await Confirm("Import setup preferences?", $"Apply version pins and release channels for {setup.Apps.Count} apps. Installed apps will remain unchanged.", "Import preferences")) return;
            foreach (var entry in setup.Apps) _manager.SetPreferences(_manager.Apps.Single(a => a.Id == entry.AppId), entry.Preferences);
            Notice("Setup preferences imported. Use the library to review and install missing apps."); Render();
        }
        catch (Exception e) { Notice("Could not import setup: " + e.Message); }
    }
    private async Task Details(CatalogApp app, bool showReleases = false)
    {
        var window = Dialog(app.Name, 760); window.SizeToContent = SizeToContent.Manual; window.Height = 760; window.MinHeight = 500; window.CanResize = true;
        using var lifetime = new CancellationTokenSource(); var token = lifetime.Token;
        window.Closed += (_, _) => lifetime.Cancel();
        var history = new ReleaseHistoryView(_manager, app, OpenUrl, token);
        var latest = new ContentControl(); var facts = Ui.Stack(18); var status = Ui.MutedText("", 11);
        var pinned = new CheckBox { Name = "PinVersion", Content = "Pin installed version (exclude from updates)", IsChecked = _manager.Preferences(app).Pinned, IsEnabled = _manager.Installed(app) != null };
        var previews = new CheckBox { Name = "IncludePrereleases", Content = "Include prereleases", IsChecked = _manager.Preferences(app).IncludePrerelease };
        var body = Ui.Stack(18, Ui.MutedText(app.Description, 13), latest, Ui.Separator(), facts, Ui.Stack(4, pinned, previews), status);
        var header = Ui.Row(17, Ui.Icon(app, 56), Ui.Stack(6, Ui.Text(app.Name, 28, weight: FontWeight.SemiBold), Ui.MutedText(app.Tagline, 12)));
        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        var tabs = Ui.Row(8); var overviewTab = Ui.Button("Overview", () => { }, "chip"); var releasesTab = Ui.Button("Releases", () => { }, "chip");
        tabs.Children.Add(overviewTab); tabs.Children.Add(releasesTab);
        // The scrollbar floats over the content, so the body keeps a gutter clear for it the way
        // the main window's page margin does. Right-aligned values would sit under it otherwise.
        var scroll = new ScrollViewer { Name = "DetailsScroll", HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Margin = new Thickness(0, 18), Padding = new Thickness(0, 0, Ui.ScrollGutter, 0) };
        void SelectTab(bool releases)
        {
            overviewTab.Classes.Set("active", !releases); releasesTab.Classes.Set("active", releases);
            scroll.Content = releases ? history : body; scroll.Offset = default;
        }
        overviewTab.Click += (_, _) => SelectTab(false); releasesTab.Click += (_, _) => SelectTab(true);
        string? shownTag = null; var channelBusy = false;
        void RefreshOverview(bool checking = false)
        {
            var installed = _manager.Installed(app); var cache = _manager.Release(app); var release = cache?.Release; shownTag = release?.Tag; channelBusy = checking;
            PackagePlan? plan = null; string? unavailable = null;
            try { plan = _manager.Plan(app); } catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { unavailable = e.Message; }
            facts.Children.Clear();
            foreach (var (label, value) in new[] { ("Publisher", app.Publisher), ("Repository", app.Repository), ("Published version", release?.Tag ?? "Not available"), ("Installed version", installed?.Version ?? "Not installed"), ("Download", plan == null ? "No mapped package" : Ui.Bytes(plan.Asset.Size)), ("Integrity", plan?.Asset.Sha256 != null ? "GitHub SHA-256 digest available" : "No download digest published") })
                facts.Children.Add(Ui.Between(Ui.MutedText(label, 11), Ui.Text(value, 11)));
            latest.Content = null; latest.IsVisible = release != null;
            if (release != null)
            {
                var notes = string.IsNullOrWhiteSpace(release.Notes) ? "No release notes were published." : release.Notes;
                var preview = new Border { Child = new MarkdownNotes(notes, release.Url, OpenUrl), MaxHeight = 160, ClipToBounds = true };
                latest.Content = Ui.Card(Ui.Stack(10, Ui.Between(Ui.Stack(5, Ui.Text("Latest release  ·  " + release.Tag, 14, weight: FontWeight.SemiBold), Ui.MutedText(release.Published.ToLocalTime().ToString("MMM d, yyyy"), 10)), Ui.Button("All releases →", () => SelectTab(true), "link")), preview), 16);
            }
            status.Text = checking ? "Checking the selected release channel…" : cache?.Error ?? unavailable;
            status.IsVisible = !string.IsNullOrEmpty(status.Text);
            actions.Children.Clear();
            if (installed?.Executable is { } executable && File.Exists(executable)) actions.Children.Add(Ui.AsyncButton("Open app ↗", async () => { var file = await StorageProvider.TryGetFileFromPathAsync(executable); if (file != null) await Launcher.LaunchFileAsync(file); }));
            actions.Children.Add(Ui.AsyncButton("See repo ↗", () => OpenUrl($"https://github.com/{app.Repository}")));
            if (plan != null)
            {
                var canInstall = installed == null || SemVersion.IsNewer(plan.Release.Version, installed.Version);
                if (canInstall) actions.Children.Add(Ui.AsyncButton((installed == null ? "Install " : "Update to ") + plan.Release.Version, async () => { window.Close(); await ReviewOperation(app, installed == null ? "install" : "update"); }, "primary", !checking && !_manager.IsBusy(app)));
                actions.Children.Add(Ui.AsyncButton("Download only", async () => { window.Close(); await ReviewOperation(app, "download"); }, enabled: !checking && !_manager.IsBusy(app)));
            }
            if (installed != null) actions.Children.Add(Ui.AsyncButton("Uninstall", async () => { window.Close(); await ReviewOperation(app, "uninstall"); }, "danger", !_manager.IsBusy(app)));
            foreach (var child in actions.Children) child.Margin = new Thickness(0, 0, 8, 8);
        }
        pinned.IsCheckedChanged += (_, _) => _manager.SetPreferences(app, _manager.Preferences(app) with { Pinned = pinned.IsChecked == true });
        // A refresh in the Releases tab or a background check can find a newer release while this window is open.
        void FollowRelease() => Dispatcher.UIThread.Post(() =>
        {
            if (token.IsCancellationRequested || channelBusy || _manager.Release(app)?.Release?.Tag == shownTag) return;
            RefreshOverview(); _ = history.LoadAsync();
        });
        _manager.Changed += FollowRelease; window.Closed += (_, _) => _manager.Changed -= FollowRelease;
        var channelRevision = 0;
        previews.IsCheckedChanged += async (_, _) =>
        {
            var revision = ++channelRevision;
            _manager.SetPreferences(app, _manager.Preferences(app) with { IncludePrerelease = previews.IsChecked == true });
            RefreshOverview(checking: true);
            try
            {
                await _manager.CheckReleaseAsync(app, token);
                if (token.IsCancellationRequested || revision != channelRevision) return;
                RefreshOverview(); await history.LoadAsync();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (token.IsCancellationRequested || revision != channelRevision) return;
                RefreshOverview(); status.Text = "Could not refresh this channel: " + error.Message; status.IsVisible = true;
            }
        };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), Margin = new Thickness(27, 6, 27, 27) };
        header.Margin = new Thickness(0, 0, 24, 22); layout.Children.Add(header); layout.Children.Add(tabs); Grid.SetRow(tabs, 1);
        layout.Children.Add(scroll); Grid.SetRow(scroll, 2);
        var actionbar = new Border { Child = actions, Padding = new Thickness(0, 16, 0, 0), BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1, 0, 0) }; layout.Children.Add(actionbar); Grid.SetRow(actionbar, 3);
        RefreshOverview(); SelectTab(showReleases); Frame(window, layout);
        window.Opened += async (_, _) => await history.LoadAsync();
        await window.ShowDialog(this); Render();
    }
    private async Task ReviewOperation(CatalogApp app, string action)
    {
        if (_reviewing) return; _reviewing = true;
        try
        {
            // Review the release that will really be used, so the version shown here is the one that gets installed.
            if (action != "uninstall") await _manager.CheckReleaseAsync(app);
            PackagePlan? plan = action == "uninstall" ? null : _manager.Plan(app);
            var message = action == "uninstall" ? $"Remove {app.Name} and its installed files from this computer. Personal settings and data will be kept. Save your work and close the app before continuing." :
                $"{(action == "download" ? "Download" : "Download and install")} {app.Name} {plan!.Release.Version} from {app.Repository}.\n\nPackage: {plan.Asset.Name}\nSize: {Ui.Bytes(plan.Asset.Size)}\n\n{(plan.Asset.Sha256 != null ? "Airlift will verify the published SHA-256 digest." : "This release has no SHA-256 digest. Its download cannot be verified against a published hash.")}\n\n{(action != "download" && plan.Format == "forge-exe" ? "Forge will open its setup wizard. Review its license and installation options there. Windows may ask for administrator permission." : "")}";
            var silent = action is "install" or "update" && plan?.Format == "forge-exe" && OperatingSystem.IsWindows()
                ? new CheckBox { Name = "InstallSilently", Content = "Install silently", IsChecked = false } : null;
            var option = silent == null ? null : Ui.Stack(8, silent, Ui.MutedText("Skip the wizard and accept this release’s license using its default options. " + (action == "update" ? "Keep the current installation folder. Save your work and close the app first." : "Install into its default folder.") + " Windows may still request permission.", 11));
            if (!await Confirm(action == "uninstall" ? $"Uninstall {app.Name}?" : $"{(action == "download" ? "Download" : action == "update" ? "Update" : "Install")} {app.Name}?", message, action == "uninstall" ? "Uninstall app" : action == "download" ? "Download" : "Continue to installation", action == "uninstall", option)) return;
            _ = RunOperation(app, action, plan?.Asset.Sha256 == null, silent?.IsChecked == true); Navigate("Downloads");
        }
        catch (Exception e) { Notice(e.Message); }
        finally { _reviewing = false; }
    }
    private async Task RunOperation(CatalogApp app, string action, bool allowUnverified, bool silent = false)
    {
        try { await _manager.ExecuteAsync(app, action, allowUnverified, silent: silent, closeRunningApp: AskToClose); }
        catch (Exception e) { Notice(e.Message); }
        await Dispatcher.UIThread.InvokeAsync(Render);
    }
    private Task<bool> AskToClose(RunningAppPrompt prompt, CancellationToken ct) => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        var name = prompt.App.Name; var window = Dialog($"{name} is running", 485); var closed = false;
        var error = Ui.Text("", 12, p => p.DangerText); error.IsVisible = false;
        var quit = Ui.AsyncButton("Force quit", async () =>
        {
            try { await Task.Run(prompt.ForceQuit); if (!closed) window.Close(true); }
            catch (Exception e) { error.Text = e.Message; error.IsVisible = true; }
        }, "danger");
        var buttons = Ui.Row(9, Ui.Button("Cancel", () => window.Close(false)), quit); buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var body = Ui.Stack(22, Ui.Text($"{name} is running", 23, weight: FontWeight.SemiBold),
            Ui.MutedText($"Save your work and quit {name}. If it stays in the tray after you close its window, quit it from its tray icon. Airlift will continue the {prompt.Action} as soon as it exits.", 12),
            Ui.MutedText($"Force quit ends {name} immediately. Unsaved work and anything in progress may be lost.", 12), error, buttons);
        Frame(window, new Border { Child = body, Padding = new Thickness(28, 10, 28, 28) });
        window.Closed += (_, _) => closed = true;
        async Task Watch()
        {
            while (!closed)
            {
                if (ct.IsCancellationRequested) { window.Close(false); return; }
                var running = await Task.Run(prompt.IsRunning);
                if (closed) return;
                if (!running) { window.Close(true); return; }
                await Task.Delay(500);
            }
        }
        window.Opened += async (_, _) => { try { await Watch(); } catch (Exception e) { error.Text = e.Message; error.IsVisible = true; } };
        return await window.ShowDialog<bool>(this);
    });
    private static Window Dialog(string title, double width)
    {
        var window = new Window { Title = title, Width = width, SizeToContent = SizeToContent.Height, MaxHeight = 800, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        Chrome.Extend(window); return window;
    }
    // Every Airlift window wears the same frame: a drag strip with our close glyph, then the body.
    private static void Frame(Window window, Control body)
    {
        var layout = new Grid { RowDefinitions = new RowDefinitions($"{Chrome.Height},*") };
        layout.Children.Add(Chrome.TitleBar(window, Ui.MutedText("Airlift", 10), resizable: false));
        Grid.SetRow(body, 1); layout.Children.Add(body);
        window.Content = layout; Chrome.KeepInsideScreen(window, layout);
    }
    private async Task<bool> Confirm(string title, string message, string action, bool danger = false, Control? option = null)
    {
        var window = Dialog(title, 485); var body = Ui.Stack(22, Ui.Text(title, 23, weight: FontWeight.SemiBold), Ui.MutedText(message, 12));
        if (option != null) body.Children.Add(option);
        var buttons = Ui.Row(9, Ui.Button("Cancel", () => window.Close(false)), Ui.Button(action, () => window.Close(true), danger ? "danger" : "primary")); buttons.HorizontalAlignment = HorizontalAlignment.Right; body.Children.Add(buttons);
        Frame(window, new Border { Child = body, Padding = new Thickness(28, 10, 28, 28) }); return await window.ShowDialog<bool>(this);
    }
    private async Task OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo != "" || !uri.IsDefaultPort) { Notice("Only HTTPS web links are supported."); return; }
        await Launcher.LaunchUriAsync(uri);
    }
}
