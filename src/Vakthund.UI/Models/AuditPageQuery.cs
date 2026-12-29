using Radzen;

namespace Vakthund.UI.Models;

public sealed record AuditPageQuery(int Skip, int Take, string Search, IEnumerable<FilterDescriptor> Filters, IEnumerable<SortDescriptor> Sorts)
{
    public AuditPage Execute(IQueryable<AuditSummary> rows, int total)
    {
        string term = Search.Trim().ToLowerInvariant();
        if (term.Length > 0)
        {
            rows = rows.Where(row => row.Method.ToLower().Contains(term)
                                     || (row.StatusCode.HasValue && row.StatusCode.Value.ToString().Contains(term))
                                     || (row.IncomingHost != null && row.IncomingHost.ToLower().Contains(term))
                                     || (row.Host != null && row.Host.ToLower().Contains(term))
                                     || (row.ClientIp != null && row.ClientIp.ToLower().Contains(term))
                                     || row.Path.ToLower().Contains(term)
                                     || (row.Query != null && row.Query.ToLower().Contains(term)));
        }
        FilterDescriptor[] filters = Filters.ToArray();
        if (filters.Length > 0)
        {
            rows = rows.Where(filters, LogicalFilterOperator.And, FilterCaseSensitivity.Default);
        }
        int matches = term.Length == 0 && filters.Length == 0 ? total : rows.Count();
        string[] sort = Sorts.Where(item => item.Property is not null && typeof(AuditSummary).GetProperty(item.Property) != null)
            .Select(item => item.Property + (item.SortOrder == SortOrder.Descending ? " desc" : " asc")).ToArray();
        IOrderedQueryable<AuditSummary> ordered = sort.Length == 0
            ? rows.OrderByDescending(row => row.Timestamp)
            : (IOrderedQueryable<AuditSummary>)rows.OrderBy(string.Join(", ", sort));
        AuditSummary[] page = ordered.ThenBy(row => row.Id).Skip(Skip).Take(Take).ToArray();
        return new AuditPage(page, matches, total);
    }
}
