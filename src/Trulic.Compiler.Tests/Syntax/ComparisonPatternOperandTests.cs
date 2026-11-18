using System.Collections.ObjectModel;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Formatting;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// The operand of a leading-operator comparison pattern (<c>&gt;= 100.00</c>,
/// <c>&gt; limits.Heavy</c>), crossed with every position that reads one.
/// <para>
/// The operand grammar is a POSTFIX chain over the atoms <c>ParsePrimaryAtom</c>
/// admits. Four properties hold it, and no cell restates the parser:
/// </para>
/// <list type="number">
///   <item>the operand tree equals the tree the expression grammar reads for the
///   same text, which is what the mis-association
///   <c>probes/979-comparison-pattern-swallows-member-access</c> recorded moves;</item>
///   <item>the module re-parses to the same tree after <c>trulic compile fix</c>,
///   and formatting is idempotent;</item>
///   <item>every parenthesis the printer writes around an operand is required,
///   crossed over the operand's HEAD kind and its CHAIN kind — the two
///   discriminators the printer's and the parser's rules turn on;</item>
///   <item>an atom the operand grammar does NOT admit keeps the parse
///   diagnostic it has, by code, message and location.</item>
/// </list>
/// <para>
/// The POSITION axis is not this class's: it comes from
/// <see cref="FormatterComparisonInverseGridTests.PositionNames"/>, which holds
/// itself to the parser's own productions, so a position added there fails
/// <see cref="TheHostAxis_CoversEveryPositionThatReadsALeadingOperator"/> here
/// until it is covered or declined.
/// </para>
/// </summary>
public class ComparisonPatternOperandTests
{
    /// <summary>
    /// Every operand form the language admits: a postfix chain over one atom
    /// <c>ParsePrimaryAtom</c> reads.
    /// </summary>
    public static TheoryData<string> Operands()
    {
        var data = new TheoryData<string>();
        foreach (var operand in OperandForms)
            data.Add(operand);
        return data;
    }

    public static TheoryData<string, string> OperandsInEveryHost()
    {
        var data = new TheoryData<string, string>();
        foreach (var host in Hosts.Keys)
            foreach (var operand in OperandForms)
                data.Add(host, operand);
        return data;
    }

    private static readonly string[] OperandForms =
    [
        "5",                    // integer literal
        "100.00",               // decimal literal
        "0x1F",                 // hex literal
        "\"high\"",             // string literal
        "true",                 // boolean literal
        "limit",                // plain name
        "Money.Max",            // qualified name
        "limits.Heavy",         // member path over a value
        "a.b.c",                // deeper member path
        "cap(1)",               // call
        "cap(1).Field",         // call, then a member
        "Money.Of(1)",          // qualified call
        "rows[0]",              // indexer
        "rows[0].Qty",          // indexer, then a member
        "(1 + 2)",              // parenthesized expression
        "(-1)",                 // parenthesized negative expression
        "(1 + 2).Length",       // parenthesized expression, then a member
        "Row { X: 1 }",         // construction — ParseTypeIdentExpr reads the block
        "it",                   // the subject keyword
        "it(1)",                // the subject keyword, applied
    ];

    /// <summary>
    /// One module template per position, each with one hole. The names each
    /// template uses are the position's own; the operand text is the same in all
    /// three, so a cell measures the position and not the fixture.
    /// </summary>
    private static readonly ReadOnlyDictionary<string, string> Hosts =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["table row pattern"] = """
                module Test.Operand

                pure Fn(w: Integer): Integer {
                  return table (w) {
                    (> {OPERAND}) => 1
                    (_) => 0
                  };
                }
                """,
            ["match arm pattern"] = """
                module Test.Operand

                pure Fn(w: Integer): Integer {
                  return match w {
                    > {OPERAND} => 1
                    _ => 0
                  };
                }
                """,
            ["bare is item"] = """
                module Test.Operand

                pure Fn(w: Integer): Integer
                  verify "row" { (1) is { > {OPERAND} } }
                {
                  return w;
                }
                """,
        }.AsReadOnly();

    /// <summary>
    /// A position the inverse grid names that this class covers through a
    /// different method, against the reason. Both are the colon-bound
    /// production, which reads its operand with <c>ParseAddSub</c> rather than
    /// with the postfix loop this class measures.
    /// </summary>
    private static readonly ReadOnlyDictionary<string, string> CoveredElsewhere =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["colon-bound item"] =
                "ParseOneFieldComparison reads the operand with ParseAddSub, not with the postfix "
                + "loop; AFieldExpectation_ReadsTheWholeOperand crosses the same operand forms there",
            ["nested entry"] =
                "the same production, reached through ParseNestedEntry",
        }.AsReadOnly();

    [Fact]
    public void TheHostAxis_CoversEveryPositionThatReadsALeadingOperator()
    {
        var positions = FormatterComparisonInverseGridTests.PositionNames;
        Assert.NotEmpty(positions);

        var uncovered = positions
            .Where(p => !Hosts.ContainsKey(p) && !CoveredElsewhere.ContainsKey(p))
            .ToArray();
        Assert.True(uncovered.Length == 0,
            "No cell of this class reads a comparison operand in " + string.Join(", ", uncovered)
            + ". Add the position to Hosts, or record in CoveredElsewhere which method covers it.");

        var stale = Hosts.Keys.Concat(CoveredElsewhere.Keys)
            .Where(name => !positions.Contains(name, StringComparer.Ordinal))
            .ToArray();
        Assert.True(stale.Length == 0,
            "This class names " + string.Join(", ", stale) + ", which the inverse grid no longer offers.");

        Assert.Equal(5, positions.Count);
    }

    [Theory]
    [MemberData(nameof(OperandsInEveryHost))]
    public void TheOperand_IsTheTreeTheExpressionGrammarReads(string host, string operand)
    {
        var comparison = Assert.IsType<BinaryExpr>(PatternIn(host, operand));
        Assert.Equal(">", comparison.Operator);
        Assert.Equal("_", Assert.IsType<IdentifierExpr>(comparison.Left).Name);

        Assert.Equal(
            AstDump.Render(TrulicParser.ParseExpression(operand), includeSpans: false),
            AstDump.Render(comparison.Right, includeSpans: false));
    }

    [Theory]
    [MemberData(nameof(OperandsInEveryHost))]
    public void TheOperand_SurvivesFormatAndReParse(string host, string operand)
    {
        var source = Module(host, operand);
        var formatted = Formatter.FormatOrThrow(source);

        Assert.Equal(
            AstDump.Render(TrulicParser.Parse(source), includeSpans: false),
            AstDump.Render(TrulicParser.Parse(formatted), includeSpans: false));

        // Idempotence: a second pass writes the same text, so the operand's
        // parentheses settle rather than growing on each run.
        Assert.Equal(formatted, Formatter.FormatOrThrow(formatted));
    }

    /// <summary>
    /// Every HEAD the operand's chain can root at, crossed with every CHAIN the
    /// suffix loop builds over it. The parenthesis grid crosses neither: its
    /// shapes are single-level, so a pair that survives only over a chain is
    /// invisible there.
    /// </summary>
    public static TheoryData<string> HeadsCrossedWithChains()
    {
        var data = new TheoryData<string>();
        foreach (var head in new[]
        {
            "limit",        // a plain name the operand grammar reads whole
            "Money.Max",    // a qualified name, which absorbs a following dot
            "5",            // a literal
            "it",           // the subject keyword
            "(1 + 2)",      // a head the printer already wraps
            "(None)",       // a head no atom of the operand grammar reads
            "([1])",
            "(Some(1))",
            "(-1)",
        })
        {
            foreach (var chain in new[] { "", ".Field", "[0]", "(1)", ".Field.Inner", "[0].Qty" })
                data.Add(head + chain);
        }
        return data;
    }

    /// <summary>
    /// Every parenthesis pair the printer writes is REQUIRED: removing it changes
    /// the tree or stops the parse. Tree equality and idempotence are both blind
    /// to a pair the printer adds and does not need.
    /// </summary>
    [Theory]
    [MemberData(nameof(HeadsCrossedWithChains))]
    public void TheOperandKeepsOnlyTheParenthesesItNeeds(string operand)
    {
        var source = Module("table row pattern", operand);
        if (ParseOrNull(source) is null)
            return;

        var formatted = Formatter.FormatOrThrow(source);
        var tree = AstDump.Render(TrulicParser.Parse(formatted), includeSpans: false);

        var redundant = new List<string>();
        foreach (var (open, close) in ParenthesisPairs(formatted))
        {
            var without = formatted.Remove(close, 1).Remove(open, 1);
            if (ParseOrNull(without) is { } same
                && string.Equals(tree, AstDump.Render(same, includeSpans: false), StringComparison.Ordinal))
            {
                redundant.Add($"`{formatted.Trim()}` and `{without.Trim()}` are the same program");
            }
        }

        Assert.True(redundant.Count == 0,
            $"The printer wrote {redundant.Count} parenthesis pair(s) the grammar does not need around "
            + $"`{operand}`:\n" + string.Join("\n", redundant));
    }

    /// <summary>
    /// An atom the operand grammar does not admit, against the token the
    /// diagnostic names. The widening reaches the postfix suffixes only, so each
    /// of these keeps the diagnostic it has.
    /// </summary>
    public static TheoryData<string, string, string> RefusedOperandsInEveryHost()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var host in Hosts.Keys)
            foreach (var (operand, found) in new[]
            {
                ("match w { _ => 1 }", "`match`"),
                ("if (w > 0) { 1 } else { 2 }", "`if`"),
                ("table (w) { (_) => 1 }", "`table`"),
                ("[1]", "`[`"),
                ("None", "`None`"),
                ("Some(1)", "`Some`"),
                ("_", "`_`"),
                ("-1", "`-`"),
                ("!flag", "`!`"),
            })
            {
                data.Add(host, operand, found);
            }
        return data;
    }

    /// <summary>
    /// The cells whose refusal is followed by recovery diagnostics, and how many
    /// the whole parse reports. Every other cell reports exactly one. An `if`
    /// operand carries brace-delimited blocks, so statement recovery re-enters
    /// them and reports the braces it cannot close; the bare-<c>is</c> position
    /// ends the item at the first brace and reports one.
    /// </summary>
    private static readonly ReadOnlyDictionary<string, int> DiagnosticsPerCell =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["table row pattern|if (w > 0) { 1 } else { 2 }"] = 4,
            ["match arm pattern|if (w > 0) { 1 } else { 2 }"] = 4,
        }.AsReadOnly();

    /// <summary>
    /// The whole diagnostic set for every refused form in every position: its
    /// exact size, every member's severity and code, and the offending
    /// diagnostic's exact message and location. A filtered subset would stay
    /// green while recovery added a diagnostic or moved this one.
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusedOperandsInEveryHost))]
    public void ARefusedAtom_KeepsTheOperandDiagnostic(string host, string operand, string found)
    {
        var (module, diagnostics) = TrulicParser.TryParse(Module(host, operand));
        Assert.Null(module);

        var expected = DiagnosticsPerCell.GetValueOrDefault($"{host}|{operand}", 1);
        Assert.Equal(expected, diagnostics.Count);
        Assert.All(diagnostics, d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Equal(DiagnosticCodes.UnexpectedToken, d.Code);
        });

        var error = diagnostics[0];
        Assert.Equal($"expected a value after the comparison operator, found {found}", error.Message);

        // The expected position comes from the TEMPLATE, so a fixture edit moves
        // it without a second hand-written number.
        var (line, column) = HolePosition(host);
        Assert.Equal(line, error.Location.Line);
        Assert.Equal(column, error.Location.Column);
    }

    /// <summary>The 1-based line and column the operand hole opens at in a
    /// host's template.</summary>
    private static (int Line, int Column) HolePosition(string host)
    {
        var template = Hosts[host];
        var index = template.IndexOf("{OPERAND}", StringComparison.Ordinal);
        var before = template[..index];
        var lastBreak = before.LastIndexOf('\n');
        return (before.Count(ch => ch == '\n') + 1, index - lastBreak);
    }

    // -------------------------------------------------------------------------
    // The sibling positions that read an operand, measured against the same
    // question: does the production read the whole expression the author wrote?
    // -------------------------------------------------------------------------

    /// <summary>
    /// The colon-bound field expectation (<c>Total: &gt; 30.00</c>) is the other
    /// production that synthesizes a comparison. It reads its operand with
    /// <c>ParseAddSub</c>, so the suffixes already land inside the operand.
    /// </summary>
    [Theory]
    [MemberData(nameof(Operands))]
    public void AFieldExpectation_ReadsTheWholeOperand(string operand)
    {
        var module = TrulicParser.Parse($$"""
            module Test.Operand

            pure Fn(w: Integer): Integer
              verify "row" { (1) is { Total: > {{operand}} } }
            {
              return w;
            }
            """);

        var item = module.Declarations.OfType<FunctionDecl>().Single()
            .VerifyBlocks[0].Assertions[0].Expected.PatternItems![0];
        var comparison = Assert.IsType<BinaryExpr>(item.Predicate);
        Assert.Equal(">", comparison.Operator);
        Assert.Equal(
            AstDump.Render(TrulicParser.ParseExpression(operand), includeSpans: false),
            AstDump.Render(comparison.Right, includeSpans: false));
    }

    /// <summary>
    /// A map entry accepts an expression key. The colon remains the entry
    /// boundary after the expression parser consumes the member access (#781).
    /// </summary>
    [Fact]
    public void AMapKey_AcceptsAMemberAccessExpression()
    {
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Operand

            pure Fn(w: Integer): Map<String, Integer> {
              return Map<String, Integer> { "a".Length: 1 };
            }
            """);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var function = Assert.IsType<FunctionDecl>(Assert.Single(module.Declarations));
        var construct = Assert.IsType<ConstructExpr>(Assert.IsType<ReturnStatement>(
            Assert.Single(function.Body!.Statements)).Value);
        Assert.IsType<MemberAccessExpr>(Assert.Single(construct.Assignments).Key);
    }

    // -------------------------------------------------------------------------

    private static string Module(string host, string operand) =>
        Hosts[host].Replace("{OPERAND}", operand, StringComparison.Ordinal);

    private static ModuleDecl? ParseOrNull(string source) => TrulicParser.TryParse(source).Module;

    private static AstNode PatternIn(string host, string operand)
    {
        var function = TrulicParser.Parse(Module(host, operand))
            .Declarations.OfType<FunctionDecl>().Single();

        if (string.Equals(host, "bare is item", StringComparison.Ordinal))
            return function.VerifyBlocks[0].Assertions[0].Expected.PatternItems![0].Predicate!;

        var returned = ((ReturnStatement)function.Body!.Statements[0]).Value;
        return returned switch
        {
            TableExpr table => table.Rows[0].Patterns[0],
            MatchExpr match => match.Arms[0].Pattern,
            _ => throw new InvalidOperationException($"unexpected body {returned.GetType().Name}"),
        };
    }

    private static List<(int Open, int Close)> ParenthesisPairs(string text)
    {
        var pairs = new List<(int, int)>();
        var open = new Stack<int>();
        var inString = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inString)
            {
                if (ch == '\\') i++;
                else if (ch == '"') inString = false;
                continue;
            }
            if (ch == '"') inString = true;
            else if (ch == '(') open.Push(i);
            else if (ch == ')' && open.Count > 0) pairs.Add((open.Pop(), i));
        }
        return pairs;
    }
}
