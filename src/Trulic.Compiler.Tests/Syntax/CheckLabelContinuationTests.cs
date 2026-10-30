using System.Collections.ObjectModel;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Which leading string in a <c>check</c> clause is the LABEL, and which is the
/// condition's left operand (#210).
/// <para>
/// The parser answers one question — does the language define an expression
/// that continues from a <c>String</c> through the next token — and reads the
/// binary half out of <see cref="ExpressionTypes.StringTakesOperator"/>. This
/// class crosses the two: the operator population comes from the PARSER (every
/// text it folds into a <see cref="BinaryExpr"/>), and the expected answer from
/// the OWNER, so neither side of a cell restates the other. A <c>String</c>
/// pair added to the scalar table moves both together; a hand-edit to either
/// moves one and fails here.
/// </para>
/// </summary>
public class CheckLabelContinuationTests
{
    /// <summary>
    /// The one token the parser keeps against the owner's answer, and the reason
    /// it keeps it. <c>-</c> is a continuation the owner refuses, because a
    /// <c>check</c> condition is never required to be <c>Boolean</c>: reading
    /// <c>check "high" - 1</c> as a labelled check takes a TRULIC2117 refusal to
    /// a program the host refuses. <c>probes/996-check-condition-is-never-boolean</c>
    /// carries that measurement. The entry is due for deletion when a condition
    /// must be <c>Boolean</c>, and
    /// <see cref="EveryHeldBackToken_IsStillOneTheOwnerRefuses"/> reports the
    /// other trigger: the owner defining the pair.
    /// </summary>
    private static readonly string[] HeldAgainstTheOwner = ["-"];

    /// <summary>Where the condition opens in <see cref="Source"/>, read from the
    /// template rather than written down, so a fixture edit moves it. The label
    /// is the same width in every cell, so the position does not vary with the
    /// operator.</summary>
    private static readonly (int Line, int Column) ConditionPosition = HolePosition();

    private static (int Line, int Column) HolePosition()
    {
        var template = Source("{HOLE}", string.Empty);
        var index = template.IndexOf("{HOLE}", StringComparison.Ordinal);
        var before = template[..index];
        return (before.Count(ch => ch == '\n') + 1, index - before.LastIndexOf('\n'));
    }

    /// <summary>
    /// A held-back token is one the owner REFUSES. The day the scalar table
    /// defines the pair, the entry stops holding anything back and must be
    /// deleted; nothing else in this class would notice, because the expected
    /// side is a union and a member the owner already takes changes no cell.
    /// </summary>
    [Fact]
    public void EveryHeldBackToken_IsStillOneTheOwnerRefuses()
    {
        foreach (var op in HeldAgainstTheOwner)
        {
            Assert.False(ExpressionTypes.StringTakesOperator(op),
                $"The scalar table now defines `String {op} String`, so the parser's hold-back for "
                + $"`{op}` is dead. Delete it from {nameof(HeldAgainstTheOwner)} and from "
                + "Parser.StringContinuesAsCondition. The probe the entry cites records a "
                + "different gap and stays.");
        }
    }

    /// <summary>
    /// The question is asked of an OPERATOR, not of a token whose text happens
    /// to spell one. A string literal carries content in the same field an
    /// operator carries its spelling, so every operator text is crossed here as
    /// a literal as well: the label must survive it.
    /// </summary>
    [Theory]
    [MemberData(nameof(OperatorTextsAsStringLiterals))]
    public void AStringLiteralSpellingAnOperator_LeavesTheLabelAlone(string op)
    {
        var check = ParsedCheck(Source($"\"{op}\"", "== value"));
        Assert.Equal("lbl", check.Label);
        Assert.IsType<BinaryExpr>(check.Condition);
    }

    public static TheoryData<string> OperatorTextsAsStringLiterals()
    {
        var data = new TheoryData<string>();
        foreach (var op in BinaryOperatorSpellings())
            data.Add(op);
        return data;
    }

    [Fact]
    public void TheContinuationSet_IsTheOwnersAnswer_PlusTheHeldBackToken()
    {
        var operators = BinaryOperatorSpellings();
        Assert.NotEmpty(operators);

        var continues = operators.Where(op => !TakesTheLabel(op))
            .OrderBy(op => op, StringComparer.Ordinal).ToArray();
        var expected = operators
            .Where(op => ExpressionTypes.StringTakesOperator(op) || HeldAgainstTheOwner.Contains(op))
            .OrderBy(op => op, StringComparer.Ordinal).ToArray();

        Assert.Equal(expected, continues);

        // The count is the only thing that notices the population moving: a new
        // binary operator the lexer starts producing joins both sides at once.
        Assert.Equal(8, continues.Length);
        Assert.Equal(12, operators.Count);
    }

    /// <summary>
    /// An operator the owner refuses over a <c>String</c> and a condition cannot
    /// OPEN with. The label is taken and the parse then reports the operator's
    /// position, where the string-as-operand reading reached the host compiler
    /// (`check "lbl" &amp;&amp; (value &gt; 0)` emitted `("lbl" &amp;&amp; …)`, C# CS0019).
    /// </summary>
    [Theory]
    [InlineData("&&")]
    [InlineData("||")]
    [InlineData("*")]
    [InlineData("/")]
    public void AnOperatorNoStringTakes_LeavesTheStringAsTheLabel_AndTheParseReportsIt(string op)
    {
        var (module, diagnostics) = TrulicParser.TryParse(Source(op, "value"));

        Assert.Null(module);

        // The whole diagnostic, not one of several: this change turns a host
        // compiler failure into a parser one, so an extra or relocated
        // diagnostic is the regression to catch.
        var error = Assert.Single(diagnostics);
        Assert.Equal(Compiler.Diagnostics.DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(DiagnosticCodes.UnexpectedToken, error.Code);
        Assert.Equal($"expected an expression, found `{op}`", error.Message);
        Assert.Equal(ConditionPosition.Line, error.Location.Line);
        Assert.Equal(ConditionPosition.Column, error.Location.Column);
    }

    [Theory]
    [InlineData("+")]
    [InlineData("==")]
    [InlineData("!=")]
    [InlineData("<")]
    [InlineData("<=")]
    [InlineData(">")]
    [InlineData(">=")]
    public void AnOperatorAStringTakes_KeepsTheStringAsTheCondition(string op)
    {
        var check = ParsedCheck(Source(op, "value"));
        Assert.Null(check.Label);
        var condition = Assert.IsType<BinaryExpr>(check.Condition);
        Assert.Equal(op, condition.Operator);
    }

    /// <summary>
    /// <c>rejects</c> is not a continuation either: no expression continues a
    /// <c>String</c> through a keyword, so the string is the label and the
    /// clause has no condition. The parse reports that at the keyword, where
    /// reading the string as the condition gave a guard over a <c>String</c>
    /// (<c>probes/996-check-condition-is-never-boolean</c>).
    /// </summary>
    [Fact]
    public void RejectsAfterTheLabel_LeavesTheStringAsTheLabel_AndTheParseReportsIt()
    {
        var (module, diagnostics) = TrulicParser.TryParse("""
            module Test.Continuation

            type Code: String
              check "lbl" rejects CodeError.Bad
            """);

        Assert.Null(module);
        var error = Assert.Single(diagnostics);
        Assert.Equal(Compiler.Diagnostics.DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(DiagnosticCodes.UnexpectedToken, error.Code);
        Assert.Equal("expected a condition after the check label `lbl`, found `rejects`", error.Message);
        Assert.Equal(ConditionPosition.Line, error.Location.Line);
        Assert.Equal(ConditionPosition.Column, error.Location.Column);
    }

    [Fact]
    public void TheHeldBackToken_KeepsTheStringAsTheCondition()
    {
        var check = ParsedCheck(Source("-", "value"));
        Assert.Null(check.Label);
        Assert.Equal("-", Assert.IsType<BinaryExpr>(check.Condition).Operator);
    }

    // -------------------------------------------------------------------------
    // The printer's half of the same rule. `trulic compile fix` writes the label and
    // then the condition, so a condition whose first token this rule reads as a
    // continuation must be parenthesized or the re-parse binds it to the label.
    // -------------------------------------------------------------------------

    /// <summary>
    /// Every declaration surface that hosts a <c>check</c> clause, each as a
    /// module template with one hole.
    /// <see cref="TheSiteAxis_CoversEveryProductionThatReadsACheckClause"/>
    /// crosses the productions these reach against the parser's own callers of
    /// <c>ParseCheckClause</c>, so a surface added there fails here. A shape and
    /// an entity share one production and are both kept: the printer runs per
    /// clause, and the two declarations reach it by different source paths.
    /// </summary>
    private static readonly ReadOnlyDictionary<string, string> CheckSites =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type alias"] = """
                module Test.Sites

                type Age: Integer
                  check "lbl" {COND} rejects E.Bad
                """,
            ["shape invariant"] = """
                module Test.Sites

                shape S {
                  Value: Integer
                  check "lbl" {COND} rejects E.Bad
                }
                """,
            ["entity invariant"] = """
                module Test.Sites

                entity Ent {
                  Id: Integer
                  Value: Integer
                  check "lbl" {COND} rejects E.Bad
                }
                """,
            ["function precondition"] = """
                module Test.Sites

                pure F(value: Integer): Integer
                  check "lbl" {COND} rejects E.Bad
                {
                  return value;
                }
                """,
            ["extern precondition"] = """
                module Test.Sites

                public extern Hash(value: Integer): Integer
                  check "lbl" {COND} rejects E.Bad
                """,
            ["transition arrow"] = """
                module Test.Sites

                shape Doc {
                  Value: Integer
                  State: St
                  transitions on St {
                    Go {
                      Draft => Live
                        check "lbl" {COND} rejects E.Bad
                    }
                  }
                }
                """,
            // A clauses-only transition (#744 Q5): a shape that decorates its
            // union's graph writes the clauses under the transition's name.
            ["transition clauses"] = """
                module Test.Sites

                shape Doc {
                  Value: Integer
                  State: St
                  transitions on St {
                    Go
                      check "lbl" {COND} rejects E.Bad
                  }
                }
                """,
        }.AsReadOnly();

    /// <summary>
    /// The parser production each surface reaches. The names are the axis this
    /// class crosses against the parser's call graph; the surfaces above are how
    /// a reader writes them.
    /// </summary>
    private static readonly ReadOnlyDictionary<string, string> SiteProductions =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["type alias"] = "ParseTypeAliasDecl",
            ["shape invariant"] = "ParseShapeMember",
            ["entity invariant"] = "ParseShapeMember",
            ["function precondition"] = "ParseBodyFunction",
            ["extern precondition"] = "ParseExternFunction",
            ["transition arrow"] = "ParseTransitionArrow",
            ["transition clauses"] = "ParseTransitionArrow",
        }.AsReadOnly();

    /// <summary>
    /// Every production that reads a <c>check</c> clause has a surface here, and
    /// every surface names one the parser calls. The population comes from the
    /// PARSER's IL, so a new hosting production fails this gate rather than
    /// disappearing from the grid.
    /// </summary>
    [Fact]
    public void TheSiteAxis_CoversEveryProductionThatReadsACheckClause()
    {
        var productions = ProductionsThatReadACheckClause();
        Assert.NotEmpty(productions);

        var covered = SiteProductions.Values.ToHashSet(StringComparer.Ordinal);

        var uncovered = productions.Where(p => !covered.Contains(p))
            .OrderBy(p => p, StringComparer.Ordinal).ToArray();
        Assert.True(uncovered.Length == 0,
            "No cell of this class writes a check clause in " + string.Join(", ", uncovered)
            + ". Add the surface to CheckSites and name its production in SiteProductions.");

        var stale = covered.Where(p => !productions.Contains(p))
            .OrderBy(p => p, StringComparer.Ordinal).ToArray();
        Assert.True(stale.Length == 0,
            "This class names " + string.Join(", ", stale)
            + ", which no longer reads a check clause.");

        Assert.Equal(5, productions.Count);
        Assert.Equal(CheckSites.Count, SiteProductions.Count);
    }

    /// <summary>
    /// The parser methods whose IL calls <c>ParseCheckClause</c>, by the name a
    /// reader spells. A lambda body lives in a generated nested type, so its
    /// calls count for the method whose source holds it.
    /// </summary>
    private static HashSet<string> ProductionsThatReadACheckClause()
    {
        var parser = typeof(Compiler.Syntax.Parsing.Parser);
        var callers = new HashSet<string>(StringComparer.Ordinal);

        foreach (var method in MethodIl.DeclaredMethodsDeep(parser))
        {
            var from = EnclosingSourceMethod(method.Name);
            if (string.Equals(from, "ParseCheckClause", StringComparison.Ordinal))
                continue;
            foreach (var callee in MethodIl.Callees(method))
            {
                if (MethodIl.OutermostDeclaringType(callee) != parser)
                    continue;
                if (string.Equals(callee.Name, "ParseCheckClause", StringComparison.Ordinal))
                    callers.Add(from);
            }
        }
        return callers;
    }

    /// <summary>The source method a compiler-generated name belongs to:
    /// <c>&lt;ParseShapeMember&gt;b__10_0</c> is written inside
    /// <c>ParseShapeMember</c>.</summary>
    private static string EnclosingSourceMethod(string name)
    {
        var open = name.IndexOf('<', StringComparison.Ordinal);
        var close = name.IndexOf('>', StringComparison.Ordinal);
        return open >= 0 && close > open + 1 ? name[(open + 1)..close] : name;
    }

    /// <summary>
    /// Every condition shape crossed with every site. The population is the
    /// parser's own operator set — each text as a leading string LITERAL, which
    /// is the form the rule must not mistake for an operator — plus one
    /// condition opening with each token the rule treats as a continuation, and
    /// the ordinary openings a condition already had.
    /// </summary>
    public static TheoryData<string, string> LabelledConditionsAtEverySite()
    {
        var data = new TheoryData<string, string>();
        foreach (var site in CheckSites.Keys)
            foreach (var condition in LabelledConditions())
                data.Add(site, condition);
        return data;
    }

    private static List<string> LabelledConditions()
    {
        var conditions = new List<string>();

        // Each operator text as the condition's leading string literal.
        foreach (var op in BinaryOperatorSpellings())
            conditions.Add($"\"{op}\" == value");

        conditions.AddRange(
        [
            // A condition whose first token the rule reads as a continuation is
            // spellable only in parentheses; those are the cells the printer
            // must write back parenthesized.
            "(-value < 0)",
            "([1].Length > 0)",
            "(value > 0)",
            "(\"lbl\" == value)",
            // Openings the rule leaves alone, which the printer writes bare.
            "value > 0",
            "\"US\" == value",
            "\"x\".Length > 0",
            "!flag",
            "1 == value",
            "value.Length > 0",
        ]);
        return conditions;
    }

    /// <summary>
    /// A labelled check survives <c>trulic compile fix</c>: the module re-parses to
    /// the same tree, the label is still the label, and a second pass writes the
    /// same bytes. Tree equality alone would miss the second half, because a
    /// printer that never settles still prints a correct program each time.
    /// </summary>
    [Theory]
    [MemberData(nameof(LabelledConditionsAtEverySite))]
    public void ALabelledCheck_SurvivesFormatAndReParse(string site, string condition)
    {
        var source = CheckSites[site].Replace("{COND}", condition, StringComparison.Ordinal);
        var before = TrulicParser.Parse(source);

        // A cell whose source is not a labelled check measures nothing, so the
        // fixture is asserted before the printer is.
        Assert.Equal("lbl", LabelOf(before));

        var formatted = Formatter.FormatOrThrow(source);
        var after = TrulicParser.TryParse(formatted).Module;
        Assert.True(after is not null,
            $"`trulic compile fix` wrote a module no parse reads back:\n{formatted}");

        Assert.Equal(
            AstDump.Render(before, includeSpans: false),
            AstDump.Render(after!, includeSpans: false));
        Assert.Equal("lbl", LabelOf(after!));
        Assert.Equal(formatted, Formatter.FormatOrThrow(formatted));

        // The three asserts above are blind to a pair the printer writes and
        // does not need: it moves no tree and settles. So every pair it DOES
        // write is held to the grammar — remove it, and the clause must stop
        // being this labelled check.
        if (OuterPair(formatted) is not { } pair)
            return;

        var without = formatted.Remove(pair.Close, 1).Remove(pair.Open, 1);
        var reparsed = TrulicParser.TryParse(without).Module;
        var survives = reparsed is not null
            && string.Equals(
                AstDump.Render(before, includeSpans: false),
                AstDump.Render(reparsed, includeSpans: false),
                StringComparison.Ordinal);
        Assert.False(survives,
            $"The printer wrapped a condition the grammar reads without the pair:\n{formatted}");
    }

    /// <summary>
    /// The parentheses the printer wrapped the condition in, or null when it
    /// wrote the condition bare. The condition runs from after the label to the
    /// <c>rejects</c> that closes the clause, or to the end of its line when the
    /// clause breaks.
    /// </summary>
    private static (int Open, int Close)? OuterPair(string formatted)
    {
        const string head = "check \"lbl\" ";
        var start = formatted.IndexOf(head, StringComparison.Ordinal) + head.Length;
        if (start < head.Length || formatted[start] != '(')
            return null;

        var depth = 0;
        for (var i = start; i < formatted.Length; i++)
        {
            if (formatted[i] == '(') depth++;
            else if (formatted[i] == ')' && --depth == 0)
            {
                var after = formatted[(i + 1)..];
                return after.StartsWith(" rejects", StringComparison.Ordinal)
                    || after.StartsWith('\n')
                    ? (start, i)
                    : null;
            }
        }
        return null;
    }

    /// <summary>The label the module's one check clause carries, whichever
    /// declaration hosts it.</summary>
    private static string? LabelOf(ModuleDecl module)
    {
        var checks = module.Declarations.SelectMany(ChecksOf).ToList();
        return Assert.Single(checks).Label;
    }

    private static IEnumerable<CheckClause> ChecksOf(AstNode declaration) => declaration switch
    {
        TypeAliasDecl a => a.Checks,
        FunctionDecl f => f.Checks,
        ShapeDecl s => s.Checks.Concat(
            s.Transitions?.Entries.SelectMany(e => e.Arrows.SelectMany(r => r.Checks)
                .Concat(e.Clauses?.Checks ?? []))
            ?? []),
        EntityDecl e => e.Checks,
        _ => [],
    };

    private static CheckClause ParsedCheck(string source) =>
        Assert.Single(TrulicParser.Parse(source).Declarations.OfType<TypeAliasDecl>().Single().Checks);

    private static string Source(string op, string right) => $$"""
        module Test.Continuation

        type Code: String
          check "lbl" {{op}} {{right}} rejects CodeError.Bad
        """;

    /// <summary>
    /// True when the parser reads the leading string as the clause's label. A
    /// refused parse counts: the label was taken and no condition could start at
    /// the operator, which is the same decision reported one token later.
    /// </summary>
    private static bool TakesTheLabel(string op)
    {
        var (module, _) = TrulicParser.TryParse(Source(op, "value"));
        return module is null
            || module.Declarations.OfType<TypeAliasDecl>().Single().Checks[0].Label is not null;
    }

    /// <summary>
    /// Every text the parser folds into a <see cref="BinaryExpr"/>, found by
    /// offering it each one- and two-character printable text. The population is
    /// the parser's, so a new operator joins this class the day the parser reads
    /// one.
    /// </summary>
    private static List<string> BinaryOperatorSpellings()
    {
        var found = new List<string>();
        for (var first = '!'; first <= '~'; first++)
        {
            Consider(found, first.ToString());
            for (var second = '!'; second <= '~'; second++)
                Consider(found, string.Concat(first, second));
        }
        return found;
    }

    private static void Consider(List<string> found, string text)
    {
        try
        {
            if (TrulicParser.ParseExpression($"a {text} b") is BinaryExpr b
                && string.Equals(b.Operator, text, StringComparison.Ordinal))
            {
                found.Add(text);
            }
        }
        catch (ParseException)
        {
            // Not an operator: the text does not fold two names into a binary.
        }
    }
}
