using System.Text.RegularExpressions;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The gate under <c>docs/testing/harness-altitude-audit.md</c>.
///
/// <para>An audit whose membership is hand-kept is the defect it records. This
/// one derives its population from <c>Trulic.Verification.Tests</c> — every
/// class whose source calls <c>TrulicParser.Parse</c> — and compares it against
/// the table as a set, both ways, so a class added in any shape either has a
/// row or fails by name. Nothing is asked of the table that the project cannot
/// answer: the parse census and the analysis signal are re-taken per row, while
/// the risk and the note stay judgement and the audit says so.</para>
///
/// <para><b>The analysis signal is one-directional and that is deliberate.</b>
/// <c>none</c> means the file names no entry point that runs semantic analysis,
/// which is proof it never reaches the gate a fixture needs. <c>named</c> is
/// only evidence that it can: a class naming <c>VerifyRunner</c> in one method
/// and hand-building fixtures in another reads <c>named</c> too. So the load
/// bearing value is <c>none</c>, and the audit's Note column carries what the
/// entry point actually gates.</para>
/// </summary>
public class HarnessAltitudeAuditTests
{
    private const string AuditedProject = "src/Trulic.Verification.Tests";
    private const string TableHeading = "## Audit: Trulic.Verification.Tests classes that parse source";

    private static readonly Regex ParseCall = new(@"TrulicParser\.Parse", RegexOptions.Compiled);

    /// <summary>
    /// The entry points that run <c>SemanticAnalyzer</c> — directly, or through
    /// a driver that does. Named rather than derived, and pinned by
    /// <see cref="EveryAnalysisEntryPoint_IsANameTheShippedSourceDeclares"/> so
    /// a rename fails here instead of turning every row <c>none</c>.
    /// </summary>
    private static readonly string[] AnalysisEntryPoints = ["SemanticAnalyzer", "VerifyRunner", "IncrementalDriver"];

    private static readonly string[] Risks = ["high", "medium", "low", "—"];

    /// <summary>
    /// A floor under the population sweep. A file walk that stops matching
    /// would otherwise compare an empty population against an empty table.
    /// </summary>
    private const int LeastParsingClasses = 25;

    [Fact]
    public void EveryClassThatParsesSource_HasARow()
    {
        var measured = Census().Keys.OrderBy(name => name, StringComparer.Ordinal);
        var listed = Rows().Select(row => row.Class).OrderBy(name => name, StringComparer.Ordinal);

        Assert.Equal(measured, listed);
    }

    [Fact]
    public void EveryRow_CarriesTheParseCountItClaims()
    {
        var census = Census();
        var report = Rows()
            .Where(row => census[row.Class].ParseSites != row.ParseSites)
            .Select(row =>
                $"{row.Class} is listed with {row.ParseSites} parse sites and has "
                + $"{census[row.Class].ParseSites}");

        Assert.Empty(report);
    }

    [Fact]
    public void EveryRow_CarriesTheAnalysisSignalItClaims()
    {
        var census = Census();
        var report = Rows()
            .Where(row => census[row.Class].Analysis != row.Analysis)
            .Select(row =>
                $"{row.Class} is listed as '{row.Analysis}' and names "
                + $"'{census[row.Class].Analysis}'");

        Assert.Empty(report);
    }

    [Fact]
    public void EveryRow_CarriesARiskAndANote()
    {
        foreach (var row in Rows())
        {
            Assert.True(
                Risks.Contains(row.Risk, StringComparer.Ordinal),
                $"{row.Class} carries the risk '{row.Risk}', which is not one of "
                + string.Join(", ", Risks) + ". A row with no risk is a worklist entry nobody can act on.");

            Assert.True(
                row.Note.Length > 0,
                $"{row.Class} carries no note. The note is where the judgement the census cannot take is "
                + "written down, so an empty one leaves the row saying nothing the derivation did not.");
        }
    }

    /// <summary>
    /// The names the analysis signal reads have no compiler edge to break —
    /// they are strings matched against test sources. A rename in the shipped
    /// projects would turn every row <c>none</c> and read as a repo-wide
    /// altitude regression, so each name is required to exist.
    /// </summary>
    [Fact]
    public void EveryAnalysisEntryPoint_IsANameTheShippedSourceDeclares()
    {
        var declared = TestingDocuments.ShippingSources()
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var entryPoint in AnalysisEntryPoints)
        {
            Assert.True(
                declared.Contains(entryPoint),
                $"The analysis signal reads '{entryPoint}', which no shipped source file declares. "
                + "Every row of the audit would read 'none' while nothing about the fixtures changed.");
        }
    }

    /// <summary>
    /// What the project says: per class, the parse-site count and whether the
    /// file names an entry point that runs semantic analysis.
    /// </summary>
    private static Dictionary<string, (int ParseSites, string Analysis)> Census()
    {
        var census = new Dictionary<string, (int ParseSites, string Analysis)>(StringComparer.Ordinal);

        foreach (var path in Directory.EnumerateFiles(
            TestingDocuments.PathOf(AuditedProject), "*.cs", SearchOption.AllDirectories))
        {
            var normalized = path.Replace('\\', '/');
            if (normalized.Contains("/bin/", StringComparison.Ordinal)
                || normalized.Contains("/obj/", StringComparison.Ordinal))
            {
                continue;
            }

            var source = File.ReadAllText(path);
            var parseSites = ParseCall.Count(source);
            if (parseSites == 0)
            {
                continue;
            }

            var name = Path.GetFileNameWithoutExtension(path);
            Assert.Contains("class " + name, source, StringComparison.Ordinal);

            census[name] = (
                parseSites,
                AnalysisEntryPoints.Any(entry => source.Contains(entry, StringComparison.Ordinal))
                    ? "named"
                    : "none");
        }

        Assert.True(
            census.Count >= LeastParsingClasses,
            $"Found {census.Count} classes that parse source, below the floor of {LeastParsingClasses}. "
            + "The sweep has stopped matching, so this gate proves nothing. Repair it before you lower the floor.");

        return census;
    }

    /// <summary>What the audit says.</summary>
    private static List<(string Class, int ParseSites, string Analysis, string Risk, string Note)> Rows()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<(string, int, string, string, string)>();

        foreach (var cells in TestingDocuments.RowsUnder(TestingDocuments.AltitudeAudit, TableHeading))
        {
            Assert.True(
                cells.Length == 5,
                "An audit row carries a class, a parse count, an analysis signal, a risk and a note. "
                + "Offending row: " + string.Join(" | ", cells));

            var name = cells[0].Trim('`');
            Assert.True(
                seen.Add(name),
                $"The audit lists '{name}' twice. A class gets one row, so a repeat is a stale row rather "
                + "than an addition, and only one of the two would ever be compared.");

            Assert.True(
                int.TryParse(cells[1], out var parseSites),
                $"{name} carries '{cells[1]}' where its parse count belongs. A count that is not a number "
                + "cannot be re-taken, so it describes rather than asserts.");

            rows.Add((name, parseSites, cells[2], cells[3], cells[4]));
        }

        return rows;
    }
}
