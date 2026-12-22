using Airlift.Core;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace Airlift.Desktop;

// Selecting several apps, reviewing them once, and reporting how each one ended.
public sealed partial class MainWindow
{
    private readonly ContentControl _selectionBar = new() { IsVisible = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly HashSet<string> _selected = [];
    private List<CatalogApp> _shown = [];
    private bool _selecting, _reviewing;

    private PackagePlan? TryPlan(CatalogApp app)
    {
        try { return _manager.Plan(app); } catch (Exception e) when (e is InvalidOperationException or NotSupportedException) { return null; }
    }
    /// <summary>Only an app with something to install: new or outdated, not pinned, with a package for this computer.</summary>
    private bool Selectable(CatalogApp app) => !_manager.IsBusy(app) && !_manager.Preferences(app).Pinned
        && (_manager.Installed(app) == null || _manager.HasUpdate(app)) && TryPlan(app) != null;
    private List<CatalogApp> Selection => _manager.VisibleApps.Where(a => _selected.Contains(a.Id) && Selectable(a)).ToList();
    private List<CatalogApp> Updatable => _manager.VisibleApps.Where(a => _manager.HasUpdate(a) && Selectable(a)).ToList();

    private void SetSelecting(bool selecting) { _selecting = selecting; _selected.Clear(); Render(); }
    private Control SelectionBox(CatalogApp app)
    {
        var selectable = Selectable(app);
        var box = new CheckBox { Name = "Select." + app.Id, IsEnabled = selectable, IsChecked = selectable && _selected.Contains(app.Id), MinWidth = 0, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(box, "Select " + app.Name);
        if (!selectable)
        {
            ToolTip.SetTip(box, _manager.IsBusy(app) ? "Already in Downloads" : _manager.Preferences(app).Pinned ? "Pinned" : TryPlan(app) == null ? "No package for this computer" : "Up to date");
            ToolTip.SetShowOnDisabled(box, true);
        }
        // Only the bar changes, so the checkbox keeps its focus and the page its place.
        box.IsCheckedChanged += (_, _) => { if (box.IsChecked == true) _selected.Add(app.Id); else _selected.Remove(app.Id); RenderSelectionBar(); };
        return box;
    }
    private void RenderSelectionBar()
    {
        _selectionBar.IsVisible = _selecting;
        if (!_selecting) { _selectionBar.Content = null; return; }
        var apps = Selection; var size = apps.Sum(a => TryPlan(a)?.Asset.Size ?? 0);
        var summary = Ui.Row(12, Ui.Text($"{apps.Count} selected", 14, weight: FontWeight.SemiBold), Ui.MutedText(apps.Count == 0 ? "Choose the apps to install or update." : Ui.Bytes(size), 11));
        var actions = Ui.Row(8,
            Ui.Button("Select all", () => { foreach (var app in _shown.Where(Selectable)) _selected.Add(app.Id); Render(); }, enabled: _shown.Any(a => !_selected.Contains(a.Id) && Selectable(a))),
            Ui.Button("Cancel", () => SetSelecting(false)),
            Ui.AsyncButton("Review", () => ReviewApps(Selection), "primary", apps.Count > 0));
        _selectionBar.Content = new Border { Name = "SelectionBar", Child = Ui.Between(summary, actions), Padding = new Thickness(Gutter, 12), Background = Themes.Brush(p => p.CardAccent), BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1, 0, 0) };
    }

    private static bool MayAskPermission(CatalogApp app, InstalledApp? installed) => OperatingSystem.IsWindows() &&
        (installed != null ? installed.Machine : app.DefaultDirectory.Contains("${PROGRAMFILES}", StringComparison.OrdinalIgnoreCase));

    private async Task ReviewApps(IReadOnlyList<CatalogApp> apps)
    {
        if (apps.Count == 0) return;
        if (apps.Count == 1) { await ReviewOperation(apps[0], _manager.Installed(apps[0]) == null ? "install" : "update"); return; }
        if (_reviewing) return; _reviewing = true;
        try
        {
            // Review the releases that will really be used, as a single review does.
            foreach (var app in apps) await _manager.CheckReleaseAsync(app);
            var choices = apps.Where(Selectable).Select(a => (App: a, Plan: _manager.Plan(a), Installed: _manager.Installed(a))).ToList();
            if (choices.Count == 0) { Notice("Nothing to install: these apps are already up to date."); return; }

            var window = Dialog("Review your apps", 580);
            var rows = Ui.Stack(12); var boxes = new List<CheckBox>();
            var total = Ui.MutedText("", 12); var note = Ui.MutedText("", 11);
            var silent = new CheckBox { Name = "InstallSilently", Content = "Install silently", IsChecked = true, IsVisible = OperatingSystem.IsWindows() && choices.Any(c => c.Plan.Format == "forge-exe") };
            var confirm = Ui.Button("", () => window.Close(true), "primary");
            void Refresh()
            {
                var picked = choices.Where((_, i) => boxes[i].IsChecked == true).ToList(); var count = picked.Count;
                var verb = picked.All(c => c.Installed != null) ? "Update" : picked.All(c => c.Installed == null) ? "Install" : "Continue with";
                confirm.Content = count == 0 ? "Choose an app" : $"{verb} {count} app{(count == 1 ? "" : "s")}"; confirm.IsEnabled = count > 0;
                total.Text = $"{count} of {choices.Count} apps  ·  {Ui.Bytes(picked.Sum(c => c.Plan.Asset.Size))}";
                var asking = picked.Count(c => MayAskPermission(c.App, c.Installed));
                note.Text = (silent is { IsVisible: true, IsChecked: true }
                    ? "Skips each wizard, accepts each app’s license and uses its default shortcuts. New apps go in their default folder; updates stay where they are."
                    : "Each app opens its own setup, one after another.")
                    + (asking > 0 ? $" Windows may ask for permission for {asking} of them." : "") + " Save your work first: running apps have to close.";
            }
            foreach (var (app, plan, installed) in choices)
            {
                var verified = plan.Asset.Sha256 != null;
                var details = Ui.Stack(3, Ui.Text(app.Name, 13, weight: FontWeight.SemiBold), Ui.MutedText(installed == null ? $"New · {plan.Release.Version}" : $"{installed.Version} → {plan.Release.Version}", 11));
                if (!verified) details.Children.Add(Ui.Text("No published checksum, so the download can’t be verified", 11, p => p.DangerText));
                // An app without a checksum is left out until the person ticks it, which is their consent to it.
                var box = new CheckBox { Name = "Include." + app.Id, IsChecked = verified, Content = Ui.Row(11, Ui.Icon(app, 34), details) };
                AutomationProperties.SetName(box, $"Include {app.Name}"); box.IsCheckedChanged += (_, _) => Refresh();
                boxes.Add(box); rows.Children.Add(Ui.Between(box, Ui.MutedText(Ui.Bytes(plan.Asset.Size), 11)));
            }
            silent.IsCheckedChanged += (_, _) => Refresh(); Refresh();
            var buttons = Ui.Row(9, Ui.Button("Cancel", () => window.Close(false)), confirm); buttons.HorizontalAlignment = HorizontalAlignment.Right;
            var body = Ui.Stack(18, Ui.Text("Review your apps", 23, weight: FontWeight.SemiBold), total, Listed(rows), Ui.Separator(), Ui.Stack(8, silent, note), buttons);
            Frame(window, new Border { Child = body, Padding = new Thickness(28, 10, 28, 28) });
            if (!await window.ShowDialog<bool>(this)) return;

            var items = choices.Where((_, i) => boxes[i].IsChecked == true).Select(c => new BatchItem(c.App, c.Installed == null ? "install" : "update",
                AllowUnverified: c.Plan.Asset.Sha256 == null, Silent: silent is { IsVisible: true, IsChecked: true } && c.Plan.Format == "forge-exe")).ToList();
            _ = RunBatch(items); Navigate("Downloads");
        }
        catch (Exception e) { Notice(e.Message, problem: true); }
        finally { _reviewing = false; }
    }
    private async Task RunBatch(IReadOnlyList<BatchItem> items)
    {
        try
        {
            var results = await _manager.ExecuteBatchAsync(items, AskToClose);
            Render(); if (IsVisible) await Summarise(results);
        }
        catch (Exception e) { Notice(e.Message, problem: true); Render(); }
    }
    private async Task Summarise(IReadOnlyList<BatchResult> results)
    {
        var ready = results.Count(r => r.Succeeded); var all = ready == results.Count;
        var title = $"{(all ? "" : ready + " of ")}{results.Count} app{(results.Count == 1 ? " is" : "s are")} ready";
        Notice(title + ".", problem: !all);
        var window = Dialog(title, 520); var rows = Ui.Stack(14);
        foreach (var result in results)
        {
            var text = result.Succeeded ? $"{(result.Action == "update" ? "Updated to" : "Installed")} {result.Version}" : result.Message;
            var outcome = Ui.Text(text, 11, result.Succeeded ? p => p.Muted : p => p.DangerText);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
            var details = Ui.Stack(3, Ui.Text(result.App.Name, 13, weight: FontWeight.SemiBold), outcome);
            row.Children.Add(Ui.Icon(result.App, 34)); row.Children.Add(details); Grid.SetColumn(details, 1); rows.Children.Add(row);
        }
        var done = Ui.Button("Done", window.Close, "primary"); done.HorizontalAlignment = HorizontalAlignment.Right;
        var body = Ui.Stack(20, Ui.Text(title, 23, weight: FontWeight.SemiBold), Listed(rows), done);
        if (!all) body.Children.Insert(1, Ui.MutedText("The others did not finish. You can try them again from Downloads or their app page.", 12));
        Frame(window, new Border { Child = body, Padding = new Thickness(28, 10, 28, 28) });
        await window.ShowDialog(this);
    }
    // A long list scrolls inside the dialog, so its buttons stay on screen.
    private static ScrollViewer Listed(Control rows) => new() { Content = rows, MaxHeight = 330, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, Ui.ScrollGutter, 0) };
}
