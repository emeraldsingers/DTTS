using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DiffTTS.App.Services;
using DiffTTS.Core.Components;
using Serilog;

namespace DiffTTS.App.ViewModels;

/// <summary>A component in the list: its state, size and license, and whether it is ticked for installation.</summary>
public sealed partial class ComponentRow(ComponentStatus status, string stateKey, bool removable) : ObservableObject
{
    public ComponentDef Def => status.Def;
    public string Title => Def.Title;
    public string Group => Def.Group ?? "";
    public string License => Def.License.Name;

    /// <summary>License, and the languages the model has when it is a speech or alignment model.</summary>
    public string Details => Def.Languages.Count == 0 ? License : $"{License}  |  {string.Join(", ", Def.Languages)}";
    public string Size => FormatBytes(Def.ApproxBytes > 0 ? Def.ApproxBytes : Def.DownloadBytes(), Def.ApproxBytes > 0);
    public string StateKey { get; } = stateKey;
    public bool IsInstalled => status.IsInstalled;
    /// <summary>Not on disk (or damaged), so installing makes sense.</summary>
    public bool CanInstall => status.State is InstallState.NotInstalled or InstallState.Damaged;

    /// <summary>Installed by DiffTTS into its own folder; components found elsewhere are not ours to delete.</summary>
    public bool IsRemovable => removable;

    public bool CanSelect => CanInstall || removable;
    public bool IsRecommended => Def.Recommended;

    [ObservableProperty]
    private bool isSelected;

    public static string FormatBytes(long bytes, bool approximate = false)
    {
        var prefix = approximate ? "~" : "";
        return bytes >= 1L << 30 ? prefix + (bytes / (double)(1L << 30)).ToString("F1", CultureInfo.CurrentCulture) + " " + Strings.Get("Unit.GB")
            : prefix + Math.Max(1, bytes >> 20).ToString(CultureInfo.CurrentCulture) + " " + Strings.Get("Unit.MB");
    }
}

/// <summary>The component manager page: lists components, asks before downloading and installs with progress.</summary>
public sealed partial class ComponentsViewModel : ObservableObject, IDisposable
{
    private readonly ComponentManager manager;
    private readonly Action onInstalled;
    private CancellationTokenSource? cancel;
    private IReadOnlyList<PlannedComponent> plan = [];

    private bool removing;
    private readonly Action beforeRemove;

    public ComponentsViewModel(ComponentManager manager, Action onInstalled, Action beforeRemove)
    {
        this.manager = manager;
        this.onInstalled = onInstalled;
        this.beforeRemove = beforeRemove;
        Refresh();
    }

    public ObservableCollection<ComponentRow> Rows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool isConfirming;

    [ObservableProperty]
    private string confirmText = "";

    [ObservableProperty]
    private string progressText = "";

    [ObservableProperty]
    private double progressValue;

    [ObservableProperty]
    private bool progressKnown;

    [ObservableProperty]
    private string message = "";

    /// <summary>"Component 2 of 5: title" while installing.</summary>
    [ObservableProperty]
    private string itemText = "";

    /// <summary>Bytes done of total for the file or archive being processed.</summary>
    [ObservableProperty]
    private string byteText = "";

    /// <summary>True when the installation ended (successfully or not) and the progress window shows its result.</summary>
    [ObservableProperty]
    private bool isFinished;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool isRemoving;

    public bool IsIdle => !IsBusy && !IsConfirming && !IsRemoving;

    /// <summary>Something not installed is ticked: pressing OK in the settings should offer to install it, not close the dialog.</summary>
    public bool HasPendingInstall => Rows.Any(r => r.IsSelected && r.CanInstall);

    public string DepsFolder => manager.DepsRoot;

    public void Refresh()
    {
        var ticked = Rows.Where(r => r.IsSelected).Select(r => r.Def.Id).ToHashSet();
        Rows.Clear();
        foreach (var status in manager.InspectAll())
        {
            var state = status.State switch
            {
                InstallState.Installed or InstallState.Found => "Comp.Installed",
                InstallState.Damaged => "Comp.Damaged",
                InstallState.Unavailable => "Comp.Unavailable",
                _ => "Comp.NotInstalled",
            };
            var row = new ComponentRow(status, state, status.State is InstallState.Installed or InstallState.Damaged or InstallState.Found && status.Location is { } where && IsUnderDeps(where));
            row.IsSelected = row.CanSelect && ticked.Contains(row.Def.Id);
            row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ComponentRow.IsSelected))
                {
                    OnPropertyChanged(nameof(HasPendingInstall));
                }
            };
            Rows.Add(row);
        }
        OnPropertyChanged(nameof(HasPendingInstall));
    }

    private bool IsUnderDeps(string path) =>
        Path.GetFullPath(path).TrimEnd('/', '\\').StartsWith(Path.GetFullPath(manager.DepsRoot).TrimEnd('/', '\\') + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>Ticks what the app needs to speak the main languages and asks for confirmation.</summary>
    [RelayCommand]
    private Task InstallRecommended()
    {
        foreach (var row in Rows)
        {
            row.IsSelected = row.CanInstall && row.IsRecommended;
        }
        return Ask();
    }

    [RelayCommand]
    private Task InstallSelected() => Ask();

    private async Task Ask()
    {
        removing = false;
        var ids = Rows.Where(r => r.IsSelected && r.CanInstall).Select(r => r.Def.Id).ToList();
        if (ids.Count == 0)
        {
            Message = Strings.Get("Comp.NothingSelected");
            return;
        }
        Message = Strings.Get("Comp.Planning");
        try
        {
            plan = [.. (await manager.PlanAsync(ids)).Where(p => p.WillInstall)];
        }
        catch (Exception e) when (e is NotSupportedException or ArgumentException or HttpRequestException)
        {
            Message = e.Message;
            return;
        }
        if (plan.Count == 0)
        {
            Message = Strings.Get("Comp.AllInstalled");
            return;
        }
        var lines = plan.Select(p => $"{p.Def.Title}: {ComponentRow.FormatBytes(p.DownloadBytes, !p.Exact)}, {p.Def.License.Name}" + (p.Def.License.Notice is { } n ? "\n    " + n : ""));
        ConfirmText = Strings.Format("Comp.Confirm", ComponentRow.FormatBytes(plan.Sum(p => p.DownloadBytes)), plan.Count, manager.DepsRoot) + "\n\n" + string.Join("\n", lines);
        Message = "";
        IsConfirming = true;
    }

    [RelayCommand]
    private void RemoveSelected()
    {
        var ids = Rows.Where(r => r.IsSelected && r.IsRemovable).Select(r => r.Def.Id).ToList();
        if (ids.Count == 0)
        {
            Message = Strings.Get("Comp.NothingToRemove");
            return;
        }
        var doomed = manager.UninstallPlan(ids);
        removing = true;
        ConfirmText = Strings.Format("Comp.ConfirmRemove", doomed.Count, manager.DepsRoot) + "\n\n" + string.Join("\n", doomed.Select(d => d.Title));
        Message = "";
        IsConfirming = true;
        plan = [];
        removeIds = ids;
    }

    private IReadOnlyList<string> removeIds = [];

    private async Task RemoveAsync()
    {
        IsConfirming = false;
        IsRemoving = true;
        Message = Strings.Get("Comp.Removing");
        try
        {
            beforeRemove();
            var done = await manager.UninstallAsync(removeIds);
            Message = Strings.Format("Comp.Removed", done.Count);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            Log.Error(e, "Component removal failed");
            Message = Strings.Format("Comp.RemoveFailed", e.Message);
        }
        finally
        {
            IsRemoving = false;
            removing = false;
            Refresh();
            onInstalled();
        }
    }

    [RelayCommand]
    private void CancelConfirm()
    {
        IsConfirming = false;
        plan = [];
    }

    [RelayCommand]
    private async Task Confirm()
    {
        if (removing)
        {
            await RemoveAsync();
            return;
        }
        IsConfirming = false;
        IsFinished = false;
        ItemText = "";
        ByteText = "";
        ProgressText = "";
        Message = "";
        IsBusy = true;
        cancel = new CancellationTokenSource();
        var progress = new Progress<InstallProgress>(Report);
        var done = 0;
        try
        {
            foreach (var item in plan)
            {
                ItemText = Strings.Format("Install.Item", done + 1, plan.Count, item.Def.Title);
                await manager.InstallAsync(item.Def.Id, progress, false, cancel.Token);
                done++;
            }
            Message = Strings.Format("Comp.Done", done);
        }
        catch (OperationCanceledException)
        {
            Message = Strings.Get("Comp.Cancelled");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            Log.Error(e, "Component installation failed");
            Message = Strings.Format("Comp.Failed", e.Message);
        }
        finally
        {
            ProgressKnown = false;
            ProgressValue = 100;
            ProgressText = "";
            ByteText = "";
            IsFinished = true;
            IsBusy = false;
            cancel.Dispose();
            cancel = null;
            plan = [];
            Refresh();
            onInstalled();
        }
    }

    [RelayCommand]
    private void CancelInstall() => cancel?.Cancel();

    private void Report(InstallProgress p)
    {
        var stage = Strings.Get("Comp.Stage." + p.Stage);
        ProgressText = $"{p.ComponentId}: {stage}{(string.IsNullOrEmpty(p.Item) ? "" : " " + p.Item)}";
        ProgressKnown = p.Total > 0;
        ProgressValue = p.Total > 0 ? 100.0 * p.Done / p.Total : 0;
        ByteText = p.Total > 0 ? $"{ComponentRow.FormatBytes(p.Done)} / {ComponentRow.FormatBytes(p.Total)}" : "";
    }

    public void Dispose() => cancel?.Cancel();
}
