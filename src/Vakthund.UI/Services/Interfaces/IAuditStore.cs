using Vakthund.Shared.Models;
using Vakthund.UI.Models;

namespace Vakthund.UI.Services.Interfaces;

public interface IAuditStore
{
    AuditPage ReadPage(AuditPageQuery query);
    void Add(AuditEntry entry);
    void AddRange(IEnumerable<AuditEntry> entries);
    int Delete(IEnumerable<Guid> ids);
    AuditEntry? Get(Guid id);
    IReadOnlyCollection<AuditEntry> All { get; }
    int Count { get; }
    IReadOnlyDictionary<int, int> StatusCounts { get; }
    AuditEntry? Latest();
    IReadOnlyCollection<AuditEntry> MetricsSeed();
}
