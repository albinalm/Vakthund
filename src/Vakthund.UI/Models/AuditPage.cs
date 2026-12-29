namespace Vakthund.UI.Models;

public sealed record AuditPage(IReadOnlyList<AuditSummary> Rows, int Matches, int Total);
