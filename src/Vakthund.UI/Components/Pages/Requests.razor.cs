using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;
using Microsoft.JSInterop;
using Radzen;
using Radzen.Blazor;
using Vakthund.UI.Enums;
using Vakthund.UI.Models;
using Vakthund.UI.Options;
using Vakthund.UI.Services;
using Vakthund.UI.Services.Interfaces;

namespace Vakthund.UI.Components.Pages;

public partial class Requests : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    [Inject] private IJSRuntime JsRuntime { get; set; } = null!;
    [Inject] private IServiceProvider ServiceProvider { get; set; } = null!;
    [Inject] private IOptions<UiOptions> Options { get; set; } = null!;

    private IAuditStore AuditStore { get; set; } = null!;
    [Inject] private DialogService DialogService { get; set; } = null!;
    [Inject] private ToastService ToastService { get; set; } = null!;

    private const string ProfilesKey = "Requests_GridProfiles";
    private const string ActiveProfileKey = "Requests_GridActiveProfile";
    private const string DefaultProfileName = "Default";

    private int _pageSize = 10;
    private readonly IEnumerable<int> _pageSizeOptions = [10, 20, 30, 50];
    private RadzenDataGrid<AuditSummary> _grid = null!;
    private IReadOnlyList<AuditSummary>? _entries;
    private int _matches;
    private CancellationTokenSource? _searchDelay;
    private IList<AuditSummary> _selectedEntries = [];
    private string _searchText = string.Empty;
    private int _loadedCount;
    private bool _hasNewRequests;
    private bool _disposed;
    private readonly CancellationTokenSource _cts = new();
    private int MaxAuditEntries => Options.Value.MaxStoredAuditEntries;

    private Dictionary<string, DataGridSettings?> _profiles = new() { [DefaultProfileName] = null };
    private string _activeProfileName = DefaultProfileName;

    private DataGridSettings? Settings { get; set; }

    private IReadOnlyList<AuditSummary> VisibleEntries => _entries ?? [];

    private int SelectedCount => _selectedEntries.Count;

    private bool AreAllVisibleSelected =>
        VisibleEntries.Count > 0 && VisibleEntries.All(IsEntrySelected);

    protected override void OnInitialized()
    {
        AuditStore = ServiceProvider.GetRequiredKeyedService<IAuditStore>(Options.Value.StorageMode);
        _ = PollLoopAsync(_cts.Token);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        int height = await JsRuntime.InvokeAsync<int>("getViewportHeight");
        const int controlsHeight = 350;
        const int rowHeight = 46;
        _pageSize = _pageSizeOptions.LastOrDefault(size => height >= controlsHeight + size * rowHeight, 10);
        await SetTitle("Requests — Vakthund");
        await LoadAsync();
        StateHasChanged();
    }

    private async Task LoadAsync()
    {
        string? profilesJson = await JsRuntime.InvokeAsync<string?>("window.localStorage.getItem", ProfilesKey);
        if (!string.IsNullOrEmpty(profilesJson))
        {
            Dictionary<string, DataGridSettings?>? loaded =
                JsonSerializer.Deserialize<Dictionary<string, DataGridSettings?>>(profilesJson);
            if (loaded is not null)
            {
                _profiles = loaded;
            }
        }

        if (!_profiles.ContainsKey(DefaultProfileName))
        {
            _profiles[DefaultProfileName] = null;
        }

        string? active = await JsRuntime.InvokeAsync<string?>("window.localStorage.getItem", ActiveProfileKey);
        if (!string.IsNullOrEmpty(active) && _profiles.ContainsKey(active))
        {
            _activeProfileName = active;
        }

        Settings = _profiles[_activeProfileName];
    }

    private async Task OnProfileChangedAsync(ChangeEventArgs e)
    {
        string? value = e.Value?.ToString();

        if (value == "__create__")
        {
            await OpenCreateDialogAsync();
            return;
        }

        if (string.IsNullOrEmpty(value) || !_profiles.ContainsKey(value) || value == _activeProfileName)
        {
            return;
        }
        
        _activeProfileName = value;
        Settings = _profiles[value];
        await SaveActiveProfileAsync();
        await _grid.ReloadSettings(true);
    }

    private async Task OpenCreateDialogAsync()
    {
        dynamic? result = await DialogService.OpenAsync<CreateViewDialog>(
            "Create view",
            options: new DialogOptions
            {
                CloseDialogOnEsc = true,
                CloseDialogOnOverlayClick = true,
                Width = "360px",
                ShowClose = true
            });

        string? name = result as string;
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        _profiles[name] = Settings;
        _activeProfileName = name;
        await SaveProfilesAsync();
        await SaveActiveProfileAsync();
        ToastService.Show("View created", $"\"{name}\" saved with the current layout.", ToastColor.Accent);
    }

    private async Task TryDeleteProfileAsync()
    {
        bool? confirmed = await DialogService.Confirm(
            $"Delete \"{_activeProfileName}\"? This cannot be undone.",
            "Delete view",
            new ConfirmOptions { OkButtonText = "Delete", CancelButtonText = "Cancel" });

        if (confirmed != true)
        {
            return;
        }

        string deleted = _activeProfileName;
        _profiles.Remove(deleted);
        _activeProfileName = DefaultProfileName;
        Settings = _profiles[DefaultProfileName];
        await SaveProfilesAsync();
        await SaveActiveProfileAsync();
        ToastService.Show("View deleted", $"\"{deleted}\" has been removed.", ToastColor.Accent);
    }

    private async Task SaveActiveProfileAsync()
    {
        await JsRuntime.InvokeVoidAsync("window.localStorage.setItem", ActiveProfileKey, _activeProfileName);
    }

    private async Task SaveProfilesAsync()
    {
        await JsRuntime.InvokeVoidAsync("window.localStorage.setItem", ProfilesKey,
            JsonSerializer.Serialize(_profiles));
    }

    private async Task SaveCurrentLayoutAsync()
    {
        _profiles[_activeProfileName] = Settings;
        await SaveProfilesAsync();
        ToastService.Show("Layout saved", $"View \"{_activeProfileName}\" updated.", ToastColor.Accent);
    }

    private void SelectAllVisible()
    {
        Dictionary<Guid, AuditSummary> selectedById = _selectedEntries.ToDictionary(entry => entry.Id);
        foreach (AuditSummary entry in VisibleEntries)
        {
            selectedById[entry.Id] = entry;
        }

        _selectedEntries = selectedById.Values.ToList();
    }

    private void ClearSelection() => _selectedEntries = [];

    private bool IsEntrySelected(AuditSummary entry) =>
        _selectedEntries.Any(selectedEntry => selectedEntry.Id == entry.Id);

    private void ToggleSelectAllVisible(bool selected)
    {
        if (selected)
        {
            SelectAllVisible();
            return;
        }

        HashSet<Guid> visibleIds = VisibleEntries.Select(entry => entry.Id).ToHashSet();
        _selectedEntries = _selectedEntries.Where(entry => !visibleIds.Contains(entry.Id)).ToList();
    }

    private void ToggleEntrySelection(AuditSummary entry, bool selected)
    {
        List<AuditSummary> selectedEntries = _selectedEntries
            .Where(selectedEntry => selectedEntry.Id != entry.Id)
            .ToList();

        if (selected)
        {
            selectedEntries.Add(entry);
        }

        _selectedEntries = selectedEntries;
    }

    private async Task TryDeleteSelectedAsync()
    {
        Guid[] selectedIds = _selectedEntries
            .Select(entry => entry.Id)
            .Distinct()
            .ToArray();

        if (selectedIds.Length == 0)
        {
            return;
        }

        bool? confirmed = await DialogService.Confirm(
            $"Delete {selectedIds.Length:N0} selected request{(selectedIds.Length == 1 ? "" : "s")}? This cannot be undone.",
            "Delete requests",
            new ConfirmOptions { OkButtonText = "Delete", CancelButtonText = "Cancel" });

        if (confirmed != true)
        {
            return;
        }

        int deleted = AuditStore.Delete(selectedIds);
        ClearSelection();
        await _grid.FirstPage(true);

        ToastService.Show(
            "Requests deleted",
            $"{deleted:N0} request{(deleted == 1 ? "" : "s")} removed.",
            ToastColor.Accent);
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(PollInterval, ct);

                if (_disposed)
                {
                    return;
                }

                int current = AuditStore.Count;
                bool hasNew = current != _loadedCount;

                await InvokeAsync(() =>
                {
                    if (_disposed)
                    {
                        return;
                    }

                    if (_hasNewRequests != hasNew)
                    {
                        _hasNewRequests = hasNew;
                        StateHasChanged();
                    }
                });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException
                                           or OperationCanceledException)
            {
                if (ct.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }

    private async Task SetTitle(string title) =>
        await JsRuntime.InvokeVoidAsync("setDocumentTitle", title);

    private Task RefreshAsync() => _grid.Reload();
    private async Task SearchAsync()
    {
        _searchDelay?.Cancel();
        using var delay = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        _searchDelay = delay;
        try
        {
            await Task.Delay(300, delay.Token);
            await _grid.FirstPage(true);
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested)
        {
        }
        finally
        {
            if (_searchDelay == delay)
            {
                _searchDelay = null;
            }
        }
    }
    private void LoadPage(LoadDataArgs args)
    {
        AuditPage page = AuditStore.ReadPage(new AuditPageQuery(args.Skip ?? 0, args.Top ?? _pageSize, _searchText, args.Filters ?? [], args.Sorts ?? []));
        _entries = page.Rows;
        _matches = page.Matches;
        _loadedCount = page.Total;
        _hasNewRequests = false;
    }
    public void Dispose()
    {
        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
    }
}
