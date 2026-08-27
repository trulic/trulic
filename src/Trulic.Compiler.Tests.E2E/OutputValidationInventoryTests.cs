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
/// declares must be named by a row, or REACHED from the syntax tree of a
/// producer a row names.</para>
///
/// <para>Reached, not invoked, and the word is chosen. A producer wired in as a
/// field, a parameter or a generic argument is genuinely reached by the type
/// that holds it — the collective row over "<c>CSharpEmitter</c> and member
/// emitters" covers exactly such wiring. What is excluded is a mention: a
/// comment, a string, and a <c>nameof</c> argument, which names a member
/// without reaching it.</para>
///
/// <para>The second arm is not an exemption written into this class. It is
/// derived one hop from the inventory's own rows, because a row legitimately
/// covers a producer collectively — "<c>CSharpEmitter</c> and member emitters"
/// is one row over fourteen types, and forcing thirteen more rows would be
/// enumeration bought with nothing. An allowlist over a scan is what makes a
/// producer added in an unforeseen place fail rather than disappear; a list of
/// the places to look could never be complete.</para>
///
/// <para><b>Both sides ask for a relation, so neither reads text.</b> "Named by
/// a row" reads the Producer CELL, not the file — this class's own prose names
/// <c>CSharpEmitter</c>, and a gate reading the whole document counted its own
/// explanation as the coverage it requires. "Invoked by one that is" reads the
/// named producer's SYNTAX TREE, so a type named only in a comment beside a
/// listed producer is not reached by it. Comments and strings are trivia and
/// never appear.</para>
///
/// <para><b>What it does not hold.</b> That a row's stated strategy is the
/// strategy its test uses. A row reading "Golden snapshot" whose test asserts
/// <c>Contains</c> is this inventory's opening sentence inverted, and it reads
/// exactly like a correct row. The inventory states that limit under its own
/// § "What holds this file"; existence of the tests it cites belongs to
/// <see cref="CitationIntegrityTests.EveryCitedTestTypeExists"/>, which is also
/// the second half of <see cref="EveryRow_NamesAPinThatResolves"/>.</para>
/// </summary>
public class OutputValidationInventoryTests
{
    private const string TableHeading = "## Inventory";

    /// <summary>
    /// The Producer column of the inventory's table: the cell whose meaning is
    /// "the thing that writes this output".
    /// </summary>
    private const int ProducerColumn = 1;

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

        // The Producer CELL, not the row and not the file: a producer named in
        // another row's prose is discussed, not inventoried, and one named in
        // this class's own explanation is neither.
        var declared = string.Join('\n', Rows().Select(cells => cells[ProducerColumn]));

        var named = producers.Keys
            .Where(producer => Mentions(declared, producer))
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(named);

        var reached = named
            .SelectMany(producer => producers[producer])
            .Distinct(StringComparer.Ordinal)
            .SelectMany(TestingDocuments.IdentifiersIn)
            .Where(producers.ContainsKey)
            .ToHashSet(StringComparer.Ordinal);

        var uncovered = producers.Keys
            .Where(producer => !named.Contains(producer) && !reached.Contains(producer))
            .OrderBy(producer => producer, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            uncovered.Count == 0,
            "These producers ship without a row in " + TestingDocuments.OutputInventory
            + ", and no producer a row names reaches them, so nothing records how their output is "
            + "pinned:\n  " + string.Join("\n  ", uncovered));
    }

    /// <summary>
    /// A pin is a test, not a code span. A cell holding <c>`none`</c> or
    /// <c>`TODO`</c> reads as a pin to any check counting backticks, and names
    /// nothing that can fail — which is this inventory's own subject arriving in
    /// its Pinned-by column.
    ///
    /// <para>So the cell must name a type whose name says it is a test, and
    /// <see cref="CitationIntegrityTests.EveryCitedTestTypeExists"/> is what
    /// then requires that type to exist. The two together are the resolution: a
    /// row cannot name a pin that is not a test, and cannot name a test that is
    /// not compiled.</para>
    /// </summary>
    [Fact]
    public void EveryRow_NamesAPinThatResolves()
    {
        foreach (var cells in Rows())
        {
            var pins = TestingDocuments.BacktickToken
                .Matches(cells[^1])
                .Select(match => match.Groups[1].Value)
                .Where(token => Regex.IsMatch(token, @"^[A-Z]\w*Tests\b"))
                .ToList();

            Assert.True(
                pins.Count > 0,
                "This row names no test that could fail, so it records a surface as validated by "
                + "nothing: " + string.Join(" | ", cells));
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
                // half reaches the members would otherwise be read from the one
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
        var columns = HeaderColumns().Count;

        // Arity, because every cell here is read by POSITION. A row one cell
        // short slides the Strategy text into the Producer slot and the gate
        // goes on reporting, which is a derivation reading the wrong column
        // rather than failing.
        foreach (var cells in rows)
        {
            Assert.True(
                cells.Length == columns,
                $"An inventory row carries {cells.Length} cells where the header declares {columns}. "
                + "Every cell here is read by position, so a short row moves this gate onto the wrong "
                + "column: " + string.Join(" | ", cells));
        }

        Assert.True(
            rows.Count >= LeastRows,
            $"Read {rows.Count} inventory rows, below the floor of {LeastRows}. The table reader has "
            + "stopped matching, so this gate proves nothing. Repair it before you lower the floor.");

        return rows;
    }

    private static bool Mentions(string text, string name) =>
        Regex.IsMatch(text, @"\b" + Regex.Escape(name) + @"\b");

    /// <summary>
    /// The Producer cells hold what they say they hold. Reading a column by
    /// index is a claim about the table's shape, and a column inserted to its
    /// left would move this gate onto the Surface cells in silence.
    /// </summary>
    [Fact]
    public void TheProducerColumn_IsTheOneTheHeaderNames() =>
        Assert.Equal("Producer", HeaderColumns()[ProducerColumn]);

    /// <summary>
    /// The inventory table's header cells. The header is the row directly above
    /// the delimiter that opens the body, so it is found by position in the
    /// table rather than by its first cell's wording.
    /// </summary>
    private static List<string> HeaderColumns()
    {
        var lines = TestingDocuments.Text(TestingDocuments.OutputInventory).Split('\n');
        var heading = Array.FindIndex(lines, line => line.Trim() == TableHeading);
        Assert.True(heading >= 0, TestingDocuments.OutputInventory + " carries no " + TableHeading + " heading.");

        for (var index = heading + 1; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (line.StartsWith('|')
                && lines[index + 1].Trim().StartsWith("|---", StringComparison.Ordinal))
            {
                return [.. line.Trim('|').Split('|').Select(cell => cell.Trim())];
            }
        }

        throw new Xunit.Sdk.XunitException(
            TestingDocuments.OutputInventory + " carries no table under " + TableHeading + ".");
    }
}
