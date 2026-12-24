namespace IBS.Models.Filpride.Books
{
    public static class FilprideAuditTrailExtensions
    {
        // shortcut: only the primary key is indexed, so each search scans the table (35 ms at 440,000 rows), add a Date index when the page gets slow
        public static IQueryable<FilprideAuditTrail> Matching(
            this IQueryable<FilprideAuditTrail> auditTrails,
            DateOnly? dateFrom,
            DateOnly? dateTo,
            string? documentType,
            string? search)
        {
            if (dateFrom.HasValue)
            {
                var start = dateFrom.Value.ToDateTime(TimeOnly.MinValue);
                auditTrails = auditTrails.Where(a => a.Date >= start);
            }

            if (dateTo.HasValue)
            {
                var end = dateTo.Value.ToDateTime(TimeOnly.MaxValue);
                auditTrails = auditTrails.Where(a => a.Date <= end);
            }

            if (!string.IsNullOrWhiteSpace(documentType))
            {
                // The same type is recorded with different casing, such as "Authority To Load" and "Authority to Load".
                var type = documentType.ToLower();
                auditTrails = auditTrails.Where(a => a.DocumentType.ToLower() == type);
            }

            // Every word must match, so a user and a document number can be searched together.
            foreach (var word in (search ?? string.Empty).ToLower().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                auditTrails = auditTrails.Where(a => a.Username.ToLower().Contains(word) || a.Activity.ToLower().Contains(word));
            }

            return auditTrails;
        }
    }
}
