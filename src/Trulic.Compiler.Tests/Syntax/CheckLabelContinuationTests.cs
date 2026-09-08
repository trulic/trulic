using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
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
    /// carries the measurement, and this entry retires with it.
    /// </summary>
    private static readonly string[] HeldAgainstTheOwner = ["-"];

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
                + "Parser.StringContinuesAsCondition, and retire the probe the entry cites.");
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
    [InlineData("&&", 15)]
    [InlineData("||", 15)]
    [InlineData("*", 15)]
    [InlineData("/", 15)]
    public void AnOperatorNoStringTakes_LeavesTheStringAsTheLabel_AndTheParseReportsIt(
        string op, int column)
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
        Assert.Equal(4, error.Location.Line);
        Assert.Equal(column, error.Location.Column);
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
        Assert.Equal(DiagnosticCodes.UnexpectedToken, error.Code);
        Assert.Equal("expected a condition after the check label `lbl`, found `rejects`", error.Message);
        Assert.Equal(4, error.Location.Line);
        Assert.Equal(15, error.Location.Column);
    }

    [Fact]
    public void TheHeldBackToken_KeepsTheStringAsTheCondition()
    {
        var check = ParsedCheck(Source("-", "value"));
        Assert.Null(check.Label);
        Assert.Equal("-", Assert.IsType<BinaryExpr>(check.Condition).Operator);
    }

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
