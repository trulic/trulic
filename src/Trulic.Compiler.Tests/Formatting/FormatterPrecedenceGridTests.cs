using System.IO;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The parenthesis grid (#440, P3). <c>DocBuilder.Expressions</c> was the one
/// formatter partial the mutation baseline showed as mostly SURVIVED rather
/// than NoCoverage — the code ran, and nothing checked what it printed. Its
/// densest logic is the precedence pair: <c>Prec</c> / <c>OpPrec</c> decide
/// which parentheses the printer keeps and which it drops, and every one of
/// those decisions is a single integer comparison that a
/// <c>Contains("a + b")</c> assertion leaves free.
/// <para>
/// The grid crosses every binary operator with every other binary operator and
/// with the non-binary shapes that also consult the precedence table (unary,
/// member access, index, rounded division, call argument). Its axis is DERIVED
/// from the parser: an operator is any spelling over the punctuation alphabet
/// the parser turns into a <see cref="BinaryExpr"/>, discovered by probing, so
/// a new operator crosses the whole grid on the day the parser accepts it
/// rather than when someone remembers to add a case.
/// </para>
/// <para>
/// Two independent things are asserted per cell, and neither restates the
/// precedence table:
/// <list type="number">
///   <item>the rendered text is pinned by a committed golden — the exact
///   characters, for every cell at once (regenerate with
///   <c>UPDATE_GOLDENS=1</c> and read the diff);</item>
///   <item>re-parsing the rendered text yields the SAME TREE as the source it
///   came from. This is the assertion a golden cannot make: it fails on a
///   dropped parenthesis even if someone regenerates the golden, because
///   <c>a * (1 - b)</c> and <c>a * 1 - b</c> are different programs.</item>
/// </list>
/// </para>
/// </summary>
public class FormatterPrecedenceGridTests
{
    private static string GoldenPath => Path.Combine(
        GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Formatting", "Goldens", "precedence-grid.txt");

    /// <summary>
    /// Every character an operator could be spelled from. The operator SET is
    /// not listed here — it is discovered by asking the parser what it accepts,
    /// so this stays a property of the alphabet rather than a mirror of the
    /// grammar.
    /// </summary>
    private const string PunctuationAlphabet = "!%&*+-/<=>^|~";

    private static List<string> BinaryOperators()
    {
        var found = new List<string>();
        foreach (var candidate in Candidates())
        {
            AstNode parsed;
            try
            {
                parsed = TrulicParser.ParseExpression($"a {candidate} b");
            }
            catch (ParseException)
            {
                continue;
            }

            if (parsed is BinaryExpr binary
                && string.Equals(binary.Operator, candidate, StringComparison.Ordinal)
                && binary.Left is IdentifierExpr { Name: "a" }
                && binary.Right is IdentifierExpr { Name: "b" })
            {
                found.Add(candidate);
            }
        }
        return found;
    }

    private static IEnumerable<string> Candidates()
    {
        foreach (var first in PunctuationAlphabet)
        {
            yield return first.ToString();
            foreach (var second in PunctuationAlphabet)
                yield return string.Concat(first, second);
        }
    }

    /// <summary>
    /// The probe must find the operators, or the grid below is an empty
    /// tautology. Pinning the exact set also makes an operator's ARRIVAL
    /// visible: a new one fails here, and the failure says to regenerate the
    /// grid golden rather than silently leaving the operator uncrossed.
    /// </summary>
    [Fact]
    public void TheProbe_FindsExactlyTheLanguagesBinaryOperators()
    {
        Assert.Equal(
            new[] { "!=", "&&", "*", "+", "-", "/", "<", "<=", "==", ">", ">=", "||" },
            BinaryOperators().OrderBy(op => op, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void ParenthesisGrid_MatchesGolden_AndEveryCellReParsesToTheSameTree()
    {
        var operators = BinaryOperators();
        Assert.NotEmpty(operators);

        var sb = new StringBuilder();
        foreach (var source in Cells(operators))
        {
            var parsed = TrulicParser.ParseExpression(source);

            // A cell whose text the expression grammar stops reading early
            // renders as its first atom and re-parses to itself — green, and
            // asserting nothing. Every cell nests something, so a leaf root
            // means the template, not the formatter, is wrong.
            Assert.False(parsed is IdentifierExpr or LiteralExpr,
                $"Grid cell `{source}` parses to a bare {parsed.GetType().Name}: the expression grammar "
                + "did not read the whole template, so the cell would assert nothing.");

            var rendered = Formatter.FormatExpression(parsed);
            sb.Append(source).Append("  =>  ").Append(rendered).Append('\n');

            // The semantic half: the printer may drop a redundant parenthesis,
            // never a load-bearing one.
            var reparsed = TrulicParser.ParseExpression(rendered);
            Assert.Equal(
                AstDump.Render(parsed, includeSpans: false),
                AstDump.Render(reparsed, includeSpans: false),
                StringComparer.Ordinal);
        }

        GoldenFile.AssertMatches(GoldenPath, sb.ToString(),
            "Formatter parenthesis grid drift: a precedence or parenthesis decision changed.");
    }

    /// <summary>
    /// The cell templates. Each one puts a nested expression in a position that
    /// consults the precedence table — a binary operand (both sides, since the
    /// right operand is parenthesized at EQUAL precedence and the left is not),
    /// a unary operand, a member/index target, a rounded-division operand, and
    /// a call argument (which never needs parentheses). The operator pairs come
    /// from the derived axis; the shapes are what the AST offers around them.
    /// </summary>
    private static IEnumerable<string> Cells(List<string> operators)
    {
        foreach (var outer in operators)
        {
            foreach (var inner in operators)
            {
                yield return $"a {inner} b {outer} c";
                yield return $"(a {inner} b) {outer} c";
                yield return $"a {outer} (b {inner} c)";
            }

            yield return $"!(a {outer} b)";
            yield return $"-(a {outer} b)";
            yield return $"(a {outer} b).Member";
            yield return $"(a {outer} b)[0]";
            yield return $"f(a {outer} b)";
            yield return $"(a {outer} b) / c rounded HalfUp to 2";
            yield return $"a / (b {outer} c) rounded HalfUp by 0.05";
            // A rounded division is a SUFFIX production: it is legal
            // unparenthesized only where the grammar reaches it, so its
            // parentheses are load-bearing in the tighter positions (#440).
            yield return $"(a / b rounded HalfUp to 2) {outer} c";
            yield return $"c {outer} (a / b rounded HalfUp to 2)";
            yield return $"Some(a {outer} b)";
            yield return $"f(x => a {outer} b)";
        }
    }
}
