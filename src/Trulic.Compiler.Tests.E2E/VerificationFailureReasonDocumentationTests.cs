using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Trulic.Verification;

namespace Trulic.Compiler.Tests.E2E;

public class VerificationFailureReasonDocumentationTests
{
    [Fact]
    public void Adr0003ReasonList_MatchesVerificationFailureReason()
    {
        var path = Path.Combine(
            GoldenFile.RepoRoot(), "docs", "adr", "0003-whole-module-verification-conditions.md");
        var reasonRow = Assert.Single(
            File.ReadLines(path), line => line.StartsWith("| `Reason` |", StringComparison.Ordinal));
        var valuesMarker = reasonRow.IndexOf("Values:", StringComparison.Ordinal);
        Assert.True(valuesMarker >= 0, "ADR-0003's Reason row has no Values list.");
        var values = reasonRow[(valuesMarker + "Values:".Length)..];
        var documented = Regex.Matches(values, "`([A-Za-z][A-Za-z0-9]*)`")
            .Select(match => match.Groups[1].Value)
            .ToArray();

        Assert.NotEmpty(documented);
        Assert.Equal(documented.Length, documented.Distinct(StringComparer.Ordinal).Count());

        var expected = Enum.GetNames<VerificationFailureReason>()
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var actual = documented.OrderBy(name => name, StringComparer.Ordinal).ToArray();

        Assert.Equal(expected, actual);
    }
}
