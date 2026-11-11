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
/// <para>Reached means a CALL EDGE or a construction, and the measurement is
/// what settled it. Every producer relying on this arm is a
/// <c>public static class</c> — C# forbids holding one as a field, a parameter
/// or a generic argument — and every one is reached at a call in
/// <c>CSharpEmitter</c>. So restricting the arm to edges costs no rows, and it
/// closes what a name match let through: a <c>typeof</c> operand, a
/// <c>nameof</c> argument, a mention in a doc tag.</para>
///
/// <para>The second arm is not an exemption written into this class. It is
/// derived one hop from the inventory's own rows, because a row legitimately
/// covers a producer collectively — "<c>CSharpEmitter</c> and member emitters"
/// is one row over fourteen types, and forcing thirteen more rows would be
/// enumeration bought with nothing. An allowlist over a scan is what makes a
/// producer added in an unforeseen place fail rather than disappear; a list of
/// the places to look could never be complete.</para>
///
/// <para><b>The producer sweep asks syntax trees for declarations and call edges.</b>
/// "Named by a row" reads the Producer CELL rather than the document — this
/// class's own prose names <c>CSharpEmitter</c>, and a gate reading the whole
/// file counted its own explanation as the coverage it requires. Which types a
/// producer's file DECLARES, and which it REACHES, both come from the syntax
/// tree, so comments and strings are trivia in both directions. That second
/// half was the last text read here and it mattered: a pattern over the source
/// took <c>// … record its type</c> for a declaration of a type called
/// <c>its</c>, which admitted the file holding that comment into the closure.
/// Whether an uncovered producer was caught then depended on a sentence
/// somewhere else in the same file.</para>
///
/// <para><b>What it does not hold.</b> That a row's stated strategy is the
/// strategy its test uses. A row reading "Golden snapshot" whose test asserts
/// <c>Contains</c> is this inventory's opening sentence inverted, and it reads
/// exactly like a correct row. The inventory states that limit under its own
/// § "What holds this file"; existence of the C# test types it cites belongs to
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
    /// The Pinned-by column: the cell naming what would fail. Held by header
    /// like the one above, because reading it as "the last cell" is a second
    /// unstated claim about the table's shape.
    /// </summary>
    private const int PinColumn = 3;

    /// <summary>
    /// The suffixes a shipped type's NAME uses to say it writes something
    /// somebody reads. Judgement, and the only judgement left in this sweep: no
    /// owner anywhere answers "which types produce output", so the list cannot
    /// be derived and a longer one would still be a guess.
    ///
    /// <para>What the judgement is not allowed to do is hide a member. Every
    /// type matching any of these is swept, and each must be named by a row,
    /// reached from one that is, or carried in <see cref="NotOutputSurfaces"/>
    /// with the reason — so a producer added under any of these names fails by
    /// name rather than disappearing. Two suffixes with no such bound is what
    /// let <c>WitnessPrettyPrinter</c> and <c>ExecutionTraceRenderer</c> ship
    /// with no row at all.</para>
    /// </summary>
    private static readonly string[] ProducerSuffixes =
        ["Emitter", "Exporter", "Printer", "Renderer", "Writer", "Formatter", "Reporter", "Serializer"];

    /// <summary>
    /// Types the sweep reaches whose output is not a surface this inventory
    /// governs. Each carries its reason, and the list is asserted at its exact
    /// size — a count that describes would let this grow into the place
    /// inconvenient producers go.
    /// </summary>
    private static readonly (string Type, string Why)[] NotOutputSurfaces =
    [
        ("DocPrinter", "the formatter's layout primitive; its output is DocBuilder's, which the formatter rows govern"),
        ("TrulicExpressionFormatter", "renders a Trulic expression back into a doc comment inside emitted C#, pinned with the emitted text by the codegen snapshots"),
        ("VerifyExpectationFormatter", "the keyword of a verify row's comparison, which the formatter rows govern"),
        ("RenameManifestWriter", "an LSP workspace edit, not text a reader sees; Trulic.Lsp.Tests owns it"),
    ];

    private const int LeastProducers = 15;

    private const int DeclinedSurfaces = 4;

    private const int LeastRows = 30;

    [Fact]
    public void EveryProducer_IsNamedByARowOrReachedByOneThatIs()
    {
        var producers = Producers();

        // The Producer CELL, not the row and not the file: a producer named in
        // another row's prose is discussed, not inventoried, and one named in
        // this class's own explanation is neither.
        var declared = string.Join('\n', Rows().Select(cells => cells[ProducerColumn]));

        // Every type the inventory names as a producer that the shipped source
        // declares — not only the suffix-matched ones, because a row may name a
        // producer whose name says nothing (`DocBuilder`), and that row is what
        // makes its collaborators covered.
        var shipped = DeclaredTypes();
        var named = shipped.Keys
            .Where(type => Mentions(declared, type))
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(named);

        var reached = named
            .SelectMany(producer => shipped[producer])
            .Distinct(StringComparer.Ordinal)
            .SelectMany(TestingDocuments.ReachedTypesIn)
            .ToHashSet(StringComparer.Ordinal);

        var declined = NotOutputSurfaces.Select(row => row.Type).ToHashSet(StringComparer.Ordinal);

        var uncovered = producers.Keys
            .Where(producer => !named.Contains(producer)
                && !reached.Contains(producer)
                && !declined.Contains(producer))
            .OrderBy(producer => producer, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            uncovered.Count == 0,
            "These producers ship without a row in " + TestingDocuments.OutputInventory
            + ", no producer a row names reaches them, and no row of NotOutputSurfaces declines them, "
            + "so nothing records how their output is pinned:\n  " + string.Join("\n  ", uncovered));
    }

    /// <summary>
    /// The declined list is a place producers can go to stop being audited, so
    /// its size asserts rather than describes: growing it is an edit somebody
    /// has to make here, beside the reasons, rather than a quiet addition.
    /// </summary>
    [Fact]
    public void EveryDeclinedSurface_ShipsAndCarriesItsReason()
    {
        Assert.Equal(DeclinedSurfaces, NotOutputSurfaces.Length);

        var shipped = DeclaredTypes();

        foreach (var (type, why) in NotOutputSurfaces)
        {
            Assert.True(
                shipped.ContainsKey(type),
                $"'{type}' is declined as not an output surface, and no shipping project declares it. "
                + "A decline for a type that does not exist hides nothing and reads as coverage.");

            Assert.True(why.Length > 0, $"'{type}' is declined with no reason.");
        }
    }

    /// <summary>
    /// A pin is a test, not a code span. A cell holding <c>`none`</c> or
    /// <c>`TODO`</c> reads as a pin to any check counting backticks, and names
    /// nothing that can fail — which is this inventory's own subject arriving in
    /// its Pinned-by column.
    ///
    /// <para>C# test types resolve through
    /// <see cref="CitationIntegrityTests.EveryCitedTestTypeExists"/>.
    /// File pins use repository-relative paths to independently discovered
    /// extension tests and CI shell contracts. This checks file existence,
    /// not declarations or execution.</para>
    /// </summary>
    [Fact]
    public void EveryRow_NamesAPinThatResolves()
    {
        var fileTests = Directory
            .EnumerateFiles(TestingDocuments.PathOf("vscode-extension/test"), "*.test.ts", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(TestingDocuments.PathOf(".github/ci"), "test-*.sh"))
            .Select(path => Path.GetRelativePath(GoldenFile.RepoRoot(), path).Replace('\\', '/'))
            .ToHashSet(StringComparer.Ordinal);

        foreach (var cells in Rows())
        {
            Assert.True(
                HasResolvablePins(cells[PinColumn], fileTests),
                "This row has no supported test pin or cites a missing test file: "
                + string.Join(" | ", cells));
        }
    }

    [Theory]
    [InlineData("`OutputValidationInventoryTests`", true)]
    [InlineData("`vscode-extension/test/present.test.ts`", true)]
    [InlineData("`vscode-extension/test/nested/present.test.ts`", true)]
    [InlineData("`vscode-extension/test/missing.test.ts`", false)]
    [InlineData("`present.test.ts`", false)]
    [InlineData("`vscode-extension/src/present.test.ts`", false)]
    [InlineData("`vscode-extension/test/../test/present.test.ts`", false)]
    [InlineData("`vscode-extension/test/PRESENT.test.ts`", false)]
    [InlineData("`vscode-extension/test/present.ts`", false)]
    [InlineData("`TODO`", false)]
    [InlineData("`OutputValidationInventoryTests`, `vscode-extension/test/missing.test.ts`", false)]
    [InlineData("`vscode-extension/test/present.test.ts`, `vscode-extension/test/missing.test.ts`", false)]
    [InlineData("`.github/ci/test-present.sh`", true)]
    [InlineData("`.github/ci/test-missing.sh`", false)]
    [InlineData("`test-present.sh`", false)]
    [InlineData("`.github/ci/TEST-present.sh`", false)]
    [InlineData("`.github/ci/../ci/test-present.sh`", false)]
    [InlineData("`.github/ci/measure.sh`", false)]
    [InlineData("`OutputValidationInventoryTests`, `.github/ci/test-missing.sh`", false)]
    [InlineData("`.github/ci/test-present.sh`, `vscode-extension/test/missing.test.ts`", false)]
    public void PinResolution_RequiresEveryFileReferenceToNameAKnownTest(string cell, bool expected)
    {
        HashSet<string> extensionTests = new(StringComparer.Ordinal)
        {
            "vscode-extension/test/present.test.ts",
            "vscode-extension/test/nested/present.test.ts",
            ".github/ci/test-present.sh",
        };
        Assert.Equal(expected, HasResolvablePins(cell, extensionTests));
    }

    private static bool HasResolvablePins(string cell, HashSet<string> fileTests)
    {
        var tokens = TestingDocuments.BacktickToken.Matches(cell)
            .Select(match => match.Groups[1].Value)
            .ToArray();
        var filePins = tokens.Where(token =>
            token.StartsWith("vscode-extension/", StringComparison.Ordinal)
            || token.EndsWith(".test.ts", StringComparison.Ordinal)
            || token.StartsWith(".github/ci/", StringComparison.Ordinal)
            || token.EndsWith(".sh", StringComparison.Ordinal)).ToArray();

        return (tokens.Any(token => Regex.IsMatch(token, @"^[A-Z]\w*Tests\b")) || filePins.Length > 0)
            && filePins.All(fileTests.Contains);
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
    /// Every type a shipping project declares, mapped to the files declaring it.
    /// Asked of the syntax tree: this set picks the closure's ROOTS, so a word
    /// a comment happens to put after <c>record</c> admits the file that holds
    /// it, and the gate then catches an uncovered producer or not depending on
    /// prose elsewhere in the same file.
    /// </summary>
    private static Dictionary<string, List<string>> DeclaredTypes()
    {
        var types = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var path in TestingDocuments.ShippingSources())
        {
            foreach (var declared in TestingDocuments.DeclaredTypesIn(path))
            {
                if (!types.TryGetValue(declared, out var files))
                {
                    types[declared] = files = [];
                }

                files.Add(path);
            }
        }

        return types;
    }

    private static Dictionary<string, List<string>> Producers()
    {
        var producers = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var (type, files) in DeclaredTypes())
        {
            if (ProducerSuffixes.Any(suffix => type.EndsWith(suffix, StringComparison.Ordinal)))
            {
                producers[type] = files;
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
    public void TheProducerColumn_IsTheOneTheHeaderNames()
    {
        var columns = HeaderColumns();

        Assert.Equal("Producer", columns[ProducerColumn]);
        Assert.Equal("Pinned by", columns[PinColumn]);
    }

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
