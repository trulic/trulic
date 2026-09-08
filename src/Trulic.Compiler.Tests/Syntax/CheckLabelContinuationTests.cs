using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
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
        var errors = diagnostics.Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error).ToList();
        Assert.NotEmpty(errors);
        Assert.Contains(
            "expected an expression",
            string.Join("\n", errors.Select(e => e.Message)),
            StringComparison.Ordinal);
        Assert.All(errors, e => Assert.True(e.Location.Line > 0 && e.Location.Column > 0));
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
