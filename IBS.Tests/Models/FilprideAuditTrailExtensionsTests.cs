using IBS.Models.Filpride.Books;

namespace IBS.Tests.Models
{
    public class FilprideAuditTrailExtensionsTests
    {
        private static readonly DateOnly _day = new(2026, 1, 15);

        [Fact]
        public void Matching_DateRange_IncludesTheWholeOfBothDays()
        {
            var auditTrails = Trails(
                Trail(new DateTime(2026, 1, 14, 23, 59, 59)),
                Trail(new DateTime(2026, 1, 15, 0, 0, 0), activity: "first"),
                Trail(new DateTime(2026, 1, 15, 23, 59, 59, 999), activity: "last"),
                Trail(new DateTime(2026, 1, 16, 0, 0, 0)));

            var result = auditTrails.Matching(_day, _day, null, null).Select(a => a.Activity);

            Assert.Equal(["first", "last"], result);
        }

        [Fact]
        public void Matching_NoFilters_ReturnsEverything()
        {
            var auditTrails = Trails(Trail(DateTime.MinValue), Trail(DateTime.MaxValue));

            Assert.Equal(2, auditTrails.Matching(null, null, null, " ").Count());
        }

        [Fact]
        public void Matching_DocumentType_IgnoresCasingAndExcludesOtherTypes()
        {
            var auditTrails = Trails(
                Trail(documentType: "Authority To Load"),
                Trail(documentType: "Authority to Load"),
                Trail(documentType: "Sales Invoice"));

            Assert.Equal(2, auditTrails.Matching(null, null, "Authority To Load", null).Count());
        }

        [Fact]
        public void Matching_Search_NeedsEveryWordInTheUserOrTheActivity()
        {
            var auditTrails = Trails(
                Trail(username: "ANA CRUZ", activity: "Posted sales invoice# SI001"),
                Trail(username: "ANA CRUZ", activity: "Posted sales invoice# SI002"),
                Trail(username: "BEN REYES", activity: "Posted sales invoice# SI001"));

            var result = auditTrails.Matching(null, null, null, "ana  si001").Single();

            Assert.Equal("ANA CRUZ", result.Username);
            Assert.EndsWith("SI001", result.Activity);
        }

        private static IQueryable<FilprideAuditTrail> Trails(params FilprideAuditTrail[] auditTrails)
        {
            return auditTrails.AsQueryable();
        }

        private static FilprideAuditTrail Trail(
            DateTime date = default,
            string username = "USER",
            string activity = "",
            string documentType = "")
        {
            return new FilprideAuditTrail
            {
                Date = date,
                Username = username,
                Activity = activity,
                DocumentType = documentType
            };
        }
    }
}
