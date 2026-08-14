using System.IO;
using System.Linq;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Fails when two files in <c>docs/adr/</c> claim the same ADR number.
/// The file names differ, so git merges both branches and reports no conflict.
/// Nothing else fails, and a reader later finds two documents named ADR-0020.
/// A gap does not fail, because a dropped branch abandons its number.
/// Renumbering merged history to close a gap would break the references
/// this gate protects.
/// </summary>
public class AdrNumberingTests
{
    [Fact]
    public void DuplicateNumberReport_NamesEveryCollidingNumberAndItsFiles()
    {
        var report = AdrNumbering.DuplicateNumberReport(
        [
            "0019-mutation-analysis-native-model.md",
            "0020-bytes-compares-by-content.md",
            "0020-verification-execution-package-split.md",
            "0021-sameness-is-entity-identity.md",
            "0021-manifest-lists-undischarged-claims.md",
            "21-a-third-claim-on-the-same-number.md",
            "0009-defects-throw-verified-means-defect-free.md",
            "9-leading-zeros-do-not-make-a-second-number.md",
        ]);

        // Numbers ascend, and the files under each ascend. 0009 leads 0020, so
        // the order is by value and not by text.
        Assert.Equal(
            "ADR number 0009 is claimed by 2 files: "
                + "0009-defects-throw-verified-means-defect-free.md, "
                + "9-leading-zeros-do-not-make-a-second-number.md\n"
                + "ADR number 0020 is claimed by 2 files: "
                + "0020-bytes-compares-by-content.md, 0020-verification-execution-package-split.md\n"
                + "ADR number 0021 is claimed by 3 files: "
                + "0021-manifest-lists-undischarged-claims.md, 0021-sameness-is-entity-identity.md, "
                + "21-a-third-claim-on-the-same-number.md",
            report);
    }

    [Fact]
    public void DuplicateNumberReport_IsEmpty_WhenEveryNumberIsClaimedOnce()
    {
        // 0022 is absent and README.md carries no number. Neither is a collision.
        var report = AdrNumbering.DuplicateNumberReport(
            ["0020-a.md", "0021-b.md", "0023-c.md", "README.md"]);

        Assert.Equal("", report);
    }

    [Fact]
    public void DuplicateNumberReport_ReadsAnAllZeroRunAsNumberZero()
    {
        var report = AdrNumbering.DuplicateNumberReport(
            ["0-a.md", "0000-b.md", "0009-c.md", "9-d.md"]);

        // 0000 leads 0009, so number zero keeps its place in the order.
        Assert.Equal(
            "ADR number 0000 is claimed by 2 files: 0-a.md, 0000-b.md\n"
                + "ADR number 0009 is claimed by 2 files: 0009-c.md, 9-d.md",
            report);
    }

    [Fact]
    public void DuplicateNumberReport_ReadsTheFileNameOutOfAFullPath()
    {
        var report = AdrNumbering.DuplicateNumberReport(
        [
            Path.Combine("docs", "adr", "0020-a.md"),
            Path.Combine("docs", "adr", "0020-b.md"),
        ]);

        Assert.Equal("ADR number 0020 is claimed by 2 files: 0020-a.md, 0020-b.md", report);
    }

    [Fact]
    public void CommittedAdrs_EachClaimTheirOwnNumber()
    {
        var directory = Path.Combine(GoldenFile.RepoRoot(), "docs", "adr");
        var files = Directory.EnumerateFiles(directory, "*.md").ToList();

        Assert.NotEmpty(files);

        var report = AdrNumbering.DuplicateNumberReport(files);

        Assert.True(
            report.Length == 0,
            "Two ADRs in docs/adr/ claim the same number. Rename one file in each group, "
                + "and update the references to it.\n" + report);
    }
}
