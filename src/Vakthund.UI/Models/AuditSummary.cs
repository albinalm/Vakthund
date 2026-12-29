using Vakthund.Shared.Models;

namespace Vakthund.UI.Models;

public sealed record AuditSummary(Guid Id, DateTimeOffset Timestamp, string Scheme, string? Host, string Path, string? Query, string Method, string? ClientIp,
    int? StatusCode, long? TargetDurationMs, long DurationMs, bool Upstreamed, string? IncomingHost)
{
    public static AuditSummary FromEntry(AuditEntry entry) =>
        new(entry.Id, entry.Timestamp, entry.Scheme, entry.Host, entry.Path, entry.Query, entry.Method, entry.ClientIp,
            entry.StatusCode, entry.TargetDurationMs, entry.DurationMs, entry.Upstreamed, entry.IncomingHost);
}
