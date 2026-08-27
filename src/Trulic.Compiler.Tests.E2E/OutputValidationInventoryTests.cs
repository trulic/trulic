using System.Text.RegularExpressions;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The gate under <c>docs/testing/output-validation-inventory.md</c>.
///
/// <para>"Output surface" has no owner to ask — the lexer's token stream, the
/// formatter's layout and the rendered CLI help are all rows there and none of
/// them is a type whose name says so. What DOES have an owner is the producer
/// families the shipped source declares by name, and that is the population
/// bounded here: every <c>*Emitter</c> and <c>*Exporter</c> a shipping project
/// declares must be named by a row, or invoked by a producer a row names.</para>
///
/// <para>The second arm is not an exemption written into this class. It is
/// derived one hop from the inventory's own rows, because a row legitimately
/// covers a producer collectively — "<c>CSharpEmitter</c> and member emitters"
/// is one row over fourteen types, and forcing thirteen more rows would be
/// enumeration bought with nothing. An allowlist over a scan is what makes a
/// producer added in an unforeseen place fail rather than disappear; a list of
/// the places to look could never be complete.</para>
///
/// <para><b>What it does not hold.</b> That a row's stated strategy is the
/// strategy its test uses. A row reading "Golden snapshot" whose test asserts
/// <c>Contains</c> is this inventory's opening sentence inverted, and it reads
/// exactly like a correct row. The inventory states that limit under its own
/// § "What holds this file"; existence of the tests it cites belongs to
/// <see cref="CitationIntegrityTests.EveryCitedTestTypeExists"/>.</para>
/// </summary>
public class OutputValidationInventoryTests
{
    private const string TableHeading = "## Inventory";

    /// <summary>
    /// The producer families a name settles. Both are suffixes the shipped
    /// source uses for "this type writes text somebody reads".
    /// </summary>
    private static readonly Regex ProducerDeclaration = new(
        @"\b(?:class|record|struct)\s+([A-Za-z0-9_]+(?:Emitter|Exporter))\b",
        RegexOptions.Compiled);

    private const int LeastProducers = 15;

    private const int LeastRows = 30;

    [Fact]
    public void EveryProducer_IsNamedByARowOrInvokedByOneThatIs()
    {
        var producers = Producers();

        // The ROWS, not the file. A producer this class's own prose happens to
        // mention would otherwise count as inventoried, and the gate would read
        // its own explanation as the coverage it exists to require.
        var rows = string.Join('\n', Rows().Select(cells => string.Join(" | ", cells)));

        var named = producers.Keys
            .Where(producer => Mentions(rows, producer))
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(named);

        var reached = named
            .SelectMany(producer => producers[producer])
            .Distinct(StringComparer.Ordinal)
            .Select(File.ReadAllText)
            .SelectMany(source => producers.Keys.Where(other => Mentions(source, other)))
            .ToHashSet(StringComparer.Ordinal);

        var uncovered = producers.Keys
            .Where(producer => !named.Contains(producer) && !reached.Contains(producer))
            .OrderBy(producer => producer, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            uncovered.Count == 0,
            "These producers ship without a row in " + TestingDocuments.OutputInventory
            + ", and no producer a row names invokes them, so nothing records how their output is "
            + "pinned:\n  " + string.Join("\n  ", uncovered));
    }

    [Fact]
    public void EveryRow_NamesAtLeastOnePin()
    {
        foreach (var cells in Rows())
        {
            Assert.True(
                TestingDocuments.BacktickToken.IsMatch(cells[^1]),
                "This row names no pin, so it records a surface as validated by nothing: "
                + string.Join(" | ", cells));
        }
    }

    [Fact]
    public void TheProducerSweep_ReadsTheShippedSourceOnly()
    {
        var producers = Producers();

        // The suffixes are common enough that a test project declares them too,
        // and a test double named *Emitter is not a surface anyone's output
        // reaches. Losing the IsTestProject filter would add rows nobody owes.
        Assert.DoesNotContain(
            producers.Values.SelectMany(paths => paths),
            path => path.Replace('\\', '/').Contains(".Tests", StringComparison.Ordinal));

        Assert.Contains("CSharpEmitter", producers.Keys);
        Assert.Contains("TrxExporter", producers.Keys);
    }

    /// <summary>
    /// Every producer the shipped source declares, mapped to the file that
    /// declares it — the file being what the one-hop closure above reads.
    /// </summary>
    private static Dictionary<string, List<string>> Producers()
    {
        var producers = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var path in TestingDocuments.ShippingSources())
        {
            foreach (Match declaration in ProducerDeclaration.Matches(File.ReadAllText(path)))
            {
                // Every declaring file, because a partial producer whose other
                // half invokes the members would otherwise be read from the one
                // half that does not, and the closure would drop them.
                if (!producers.TryGetValue(declaration.Groups[1].Value, out var paths))
                {
                    producers[declaration.Groups[1].Value] = paths = [];
                }

                paths.Add(path);
            }
        }

        Assert.True(
            producers.Count >= LeastProducers,
            $"Found {producers.Count} producers, below the floor of {LeastProducers}. The sweep has "
            + "stopped matching, so this gate proves nothing. Repair it before you lower the floor.");

        return producers;
    }

    private static List<string[]> Rows()
    {
        var rows = TestingDocuments.RowsUnder(TestingDocuments.OutputInventory, TableHeading);

        Assert.True(
            rows.Count >= LeastRows,
            $"Read {rows.Count} inventory rows, below the floor of {LeastRows}. The table reader has "
            + "stopped matching, so this gate proves nothing. Repair it before you lower the floor.");

        return rows;
    }

    private static bool Mentions(string text, string name) =>
        Regex.IsMatch(text, @"\b" + Regex.Escape(name) + @"\b");
}
