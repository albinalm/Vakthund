using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Vakthund.Shared.Models;
using Vakthund.UI.Enums;
using Vakthund.UI.Models;
using Vakthund.UI.Options;

namespace Vakthund.UI.Components.Shared;

public sealed partial class MemoryWarningBanner
{
    private static readonly TimeSpan HighDiskRetentionThreshold = TimeSpan.FromDays(30);
    [Inject] private IJSRuntime JsRuntime { get; set; } = null!;
    private string StorageKey => $"Vakthund.DiskWarning:{Options.Value.PathBase}";
    private string? _settings;
    private bool _visible = true;
    private readonly List<string> _warnings = [];
    protected override async Task OnInitializedAsync()
    {
        UiOptions options = Options.Value;
        if (options.StorageMode == StorageMode.Disk)
        {
            string settings = $"{options.RetentionPeriod?.Ticks}:{options.MaxStoredAuditEntries}:{options.StoragePath}";
            _settings = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings)));
        }
        try
        {
            string? acknowledged = await JsRuntime.InvokeAsync<string?>("localStorage.getItem", StorageKey);
            if (acknowledged != null)
            {
                if (acknowledged == _settings)
                {
                    return;
                }
                await JsRuntime.InvokeVoidAsync("localStorage.removeItem", StorageKey);
            }
        }
        catch (JSException)
        {
            // Browsers can disable local storage.
        }
        if (options.StorageMode == StorageMode.Memory)
        {
            if (options.MaxStoredAuditEntries == 0)
            {
                _warnings.Add("UI request storage is uncapped in memory mode and will grow until the process restarts.");
            }
            ProxyConfigLoadResult result = await ProxyConfigService.GetAsync();
            ProxyConfig? config = result.Config;
            if (config?.MaxQueuedEntries == 0)
            {
                _warnings.Add("Proxy audit queueing is uncapped in memory mode and can grow without bound under sustained traffic.");
            }
            return;
        }
        TimeSpan? retention = options.RetentionPeriod;
        if (retention.HasValue && retention.Value >= HighDiskRetentionThreshold)
        {
            _warnings.Add($"Disk retention is set to {FormatRetention(retention.Value)}, which can create a very large audit database.");
        }
        else if (!retention.HasValue && options.MaxStoredAuditEntries == 0)
        {
            _warnings.Add("Disk storage has no retention window and no count cap, so the audit database can grow without bound.");
        }
    }
    private async Task DismissAsync()
    {
        _visible = false;
        if (_settings == null)
        {
            return;
        }
        try
        {
            await JsRuntime.InvokeVoidAsync("localStorage.setItem", StorageKey, _settings);
        }
        catch (JSException)
        {
            // Keep the warning dismissed for this page when storage is disabled.
        }
    }
    private static string FormatRetention(TimeSpan retention) =>
        retention.TotalDays >= 1
            ? $"{retention.TotalDays:N0} days"
            : $"{retention.TotalHours:N0} hours";
}
