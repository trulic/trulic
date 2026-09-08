using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// The operand of a leading-operator comparison pattern (<c>&gt;= 100.00</c>,
/// <c>&gt; limits.Heavy</c>) crossed with every host that reads one.
/// <para>
/// The operand grammar is a POSTFIX expression over the atoms
/// <c>ParsePrimaryAtom</c> admits. Both halves are asserted, and neither side of
/// a cell restates the parser:
/// </para>
/// <list type="number">
///   <item>the operand tree equals the tree the expression grammar reads for the
///   same text, so a suffix the pattern production leaves unread — the defect
///   <c>probes/979-comparison-pattern-swallows-member-access</c> records — moves
///   the tree and fails here;</item>
///   <item>the whole module re-parses to the same tree after
///   <c>compile format</c>, so a form the parser accepts and the printer cannot
///   write back fails here as well;</item>
///   <item>an atom the operand grammar does NOT admit keeps the parse
///   diagnostic it has today, so the widening reaches the suffixes only.</item>
/// </list>
/// </summary>
public class ComparisonPatternOperandTests
{
    /// <summary>
    /// Every operand form the language admits. Each is a postfix expression over
    /// one atom <c>ParsePrimaryAtom</c> reads.
    /// </summary>
    public static TheoryData<string> Operands()
    {
        var data = new TheoryData<string>();
        foreach (var operand in new[]
        {
            "5",                    // integer literal
            "100.00",               // decimal literal
            "0x1F",                 // hex literal
            "\"high\"",             // string literal
            "true",                 // boolean literal
            "limit",                // plain name
            "Money.Max",            // qualified name
            "limits.Heavy",         // member path over a value
            "a.b.c",                // deeper member path
            "cap(1)",              // call
            "cap(1).Field",        // call, then a member
            "Money.Of(1)",         // qualified call
            "rows[0]",             // indexer
            "rows[0].Qty",         // indexer, then a member
            "(1 + 2)",             // parenthesized expression
            "(1 + 2).length",      // parenthesized expression, then a member
        })
        {
            data.Add(operand);
        }
        return data;
    }

    /// <summary>
    /// The hosts that read a leading-operator pattern, each as a module template
    /// with one hole. <c>InPatternContext</c> names the same three.
    /// </summary>
    public static TheoryData<string, string> OperandsInEveryHost()
    {
        var data = new TheoryData<string, string>();
        foreach (var host in Hosts.Keys)
            foreach (var operand in new[] { "limits.Heavy", "cap(1)", "rows[0]", "(1 + 2)" })
                data.Add(host, operand);
        return data;
    }

    private static readonly Dictionary<string, string> Hosts = new(StringComparer.Ordinal)
    {
        ["table row"] = """
            module Test.Operand

            pure Fn(w: Integer): Integer {
              return table (w) {
                (> {OPERAND}) => 1
                (_) => 0
              };
            }
            """,
        ["match arm"] = """
            module Test.Operand

            pure Fn(w: Integer): Integer {
              return match w {
                > {OPERAND} => 1
                _ => 0
              };
            }
            """,
    };

    [Theory]
    [MemberData(nameof(Operands))]
    public void TheOperand_IsTheTreeTheExpressionGrammarReads(string operand)
    {
        var pattern = FirstRowPattern(Module("table row", operand));
        var comparison = Assert.IsType<BinaryExpr>(pattern);
        Assert.Equal(">", comparison.Operator);
        Assert.Equal("_", Assert.IsType<IdentifierExpr>(comparison.Left).Name);

        Assert.Equal(
            AstDump.Render(TrulicParser.ParseExpression(operand), includeSpans: false),
            AstDump.Render(comparison.Right, includeSpans: false));
    }

    [Theory]
    [MemberData(nameof(OperandsInEveryHost))]
    public void EveryHost_ReadsTheOperandTheSameWay(string host, string operand)
    {
        var comparison = Assert.IsType<BinaryExpr>(FirstRowPattern(Module(host, operand)));
        Assert.Equal(
            AstDump.Render(TrulicParser.ParseExpression(operand), includeSpans: false),
            AstDump.Render(comparison.Right, includeSpans: false));
    }

    [Theory]
    [MemberData(nameof(Operands))]
    public void TheOperand_SurvivesFormatAndReParse(string operand)
    {
        foreach (var host in Hosts.Keys)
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
    }

    /// <summary>
    /// An atom the operand grammar does not admit. The widening reaches the
    /// postfix suffixes, so each of these keeps the diagnostic it has today.
    /// </summary>
    public static TheoryData<string> RefusedOperands()
    {
        var data = new TheoryData<string>();
        foreach (var operand in new[]
        {
            "match w { _ => 1 }",
            "if (w > 0) { 1 } else { 2 }",
            "table (w) { (_) => 1 }",
            "[1]",
            "None",
            "Some(1)",
            "_",
            "-1",
            "!flag",
        })
        {
            data.Add(operand);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(RefusedOperands))]
    public void ARefusedAtom_KeepsTheOperandDiagnostic(string operand)
    {
        var (module, diagnostics) = TrulicParser.TryParse(Module("table row", operand));
        Assert.Null(module);

        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.NotEmpty(errors);
        Assert.Contains(
            "expected a value after the comparison operator",
            string.Join("\n", errors.Select(e => e.Message)),
            StringComparison.Ordinal);
        Assert.All(errors, e =>
        {
            Assert.True(e.Location.Line > 0, $"missing line on: {e.Message}");
            Assert.True(e.Location.Column > 0, $"missing column on: {e.Message}");
        });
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
    /// A map entry's key is the other caller of <c>ParsePrimaryAtom</c>, and its
    /// narrower read is deliberate (#729): the key stops at the atom so an
    /// operator cannot swallow the <c>:</c>. That narrowing is LOUD — the entry
    /// boundary is then missing and the parser says so — where the comparison
    /// operand's was silent.
    /// </summary>
    [Fact]
    public void AMapKey_StopsAtTheAtom_AndSaysSo()
    {
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Operand

            pure Fn(w: Integer): Map<String, Integer> {
              return Map<String, Integer> { "a".length: 1 };
            }
            """);
        Assert.Null(module);
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.NotEmpty(errors);
        Assert.All(errors, e => Assert.True(e.Location.Line > 0 && e.Location.Column > 0));
    }

    private static string Module(string host, string operand) =>
        Hosts[host].Replace("{OPERAND}", operand, StringComparison.Ordinal);

    private static AstNode FirstRowPattern(string source)
    {
        var body = TrulicParser.Parse(source).Declarations.OfType<FunctionDecl>().Single().Body!;
        var returned = ((ReturnStatement)body.Statements[0]).Value!;
        return returned switch
        {
            TableExpr table => table.Rows[0].Patterns[0],
            MatchExpr match => match.Arms[0].Pattern,
            _ => throw new InvalidOperationException($"unexpected body {returned.GetType().Name}"),
        };
    }
}
