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
/// member access, index, rounded division, call argument). Its axis is DERIVED:
/// an operator is any text the LEXER turns into one token and the PARSER folds
/// into a <see cref="BinaryExpr"/>, so a new operator crosses the whole grid on
/// the day the parser accepts it rather than when someone remembers to add a
/// case.
/// </para>
/// <para>
/// The derivation is held to the <see cref="TokenKind"/> enum by
/// <see cref="TheSpellingProbe_SeesEveryTokenKind"/>. Without it the probe
/// would only be as wide as the texts it offers the lexer, and an operator it
/// does not offer — a longer one, a word one, one over other characters — would
/// leave the grid silently while the exact-set assertion below stayed green.
/// That is the failure this class exists to prevent, one level up.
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
    /// Token kinds no fixed text spells, so the probe below cannot offer one.
    /// Each entry gives the reason, and
    /// <see cref="TheSpellingProbe_SeesEveryTokenKind"/> asserts the reason is
    /// still true. A kind added later is absent from this list, thus it fails
    /// that gate instead of quietly staying out of the grid.
    /// </summary>
    private static readonly IReadOnlyDictionary<TokenKind, string> KindsWithoutAFixedSpelling =
        new Dictionary<TokenKind, string>
        {
            [TokenKind.StringLiteral] = "the text is the quoted content, which changes with each literal",
            [TokenKind.DecimalLiteral] = "the text is a number with a decimal point, which changes",
            [TokenKind.HexLiteral] = "the text is a hexadecimal number, which changes",
            [TokenKind.DocComment] = "the text is comment prose, which changes",
            [TokenKind.RationaleText] = "the text is a rationale body, which changes",
            [TokenKind.Newline] = "the lexer makes it from a line break, not from printable text",
            [TokenKind.Eof] = "the lexer appends it to the end of each source",
        };

    /// <summary>
    /// Every text the lexer turns into exactly one token, mapped to that
    /// token's kind. Word spellings come from <see cref="Token.Keywords"/>, the
    /// lexer's own table. The other spellings are found by offering the lexer
    /// each one- and two-character text over printable ASCII — no operator is
    /// listed here, and the coverage gate holds this probe to the enum.
    /// <para>
    /// The probe sweeps the whole printable range, thus each test in this class
    /// would pay for it again. These two hold the result for the process. They
    /// memoise the probe; they do not fix its answer at authoring time.
    /// </para>
    /// </summary>
    private static readonly Lazy<IReadOnlyDictionary<string, TokenKind>> SpellingProbe =
        new(ProbeSingleTokenSpellings);

    private static readonly Lazy<IReadOnlyList<string>> OperatorProbe =
        new(ProbeBinaryOperators);

    private static IReadOnlyDictionary<string, TokenKind> SingleTokenSpellings() => SpellingProbe.Value;

    private static IReadOnlyList<string> BinaryOperators() => OperatorProbe.Value;

    private static Dictionary<string, TokenKind> ProbeSingleTokenSpellings()
    {
        var spellings = new Dictionary<string, TokenKind>(StringComparer.Ordinal);
        foreach (var keyword in Token.Keywords.Keys)
            AddIfOneToken(spellings, keyword);

        for (var first = '!'; first <= '~'; first++)
        {
            AddIfOneToken(spellings, first.ToString());
            for (var second = '!'; second <= '~'; second++)
                AddIfOneToken(spellings, string.Concat(first, second));
        }

        return spellings;
    }

    private static void AddIfOneToken(Dictionary<string, TokenKind> spellings, string text)
    {
        var lexed = Lexer.Tokenize(text);
        if (lexed.Diagnostics.Count > 0) return;

        var tokens = lexed.Tokens
            .Where(t => t.Kind is not (TokenKind.Eof or TokenKind.Newline))
            .ToList();
        if (tokens.Count != 1) return;
        if (!string.Equals(tokens[0].Value, text, StringComparison.Ordinal)) return;

        spellings[text] = tokens[0].Kind;
    }

    /// <summary>
    /// The probe must be able to spell every token kind. One side of this
    /// comparison is the <see cref="TokenKind"/> enum, the other is what the
    /// lexer returns, thus the two cannot drift together. A kind the probe
    /// cannot spell is an operator the grid can never see.
    /// </summary>
    [Fact]
    public void TheSpellingProbe_SeesEveryTokenKind()
    {
        var spelled = SingleTokenSpellings().Values.ToHashSet();

        var unspelled = Enum.GetValues<TokenKind>()
            .Where(kind => !spelled.Contains(kind) && !KindsWithoutAFixedSpelling.ContainsKey(kind))
            .ToArray();
        Assert.True(unspelled.Length == 0,
            "The spelling probe cannot spell " + string.Join(", ", unspelled)
            + ". A binary operator of that kind would never reach the grid, and the exact-set "
            + "assertion would stay green. Widen the probe, or give the kind a reason in "
            + nameof(KindsWithoutAFixedSpelling) + ".");

        var stale = KindsWithoutAFixedSpelling.Keys.Where(spelled.Contains).ToArray();
        Assert.True(stale.Length == 0,
            "The probe now spells " + string.Join(", ", stale)
            + ", so the reason in " + nameof(KindsWithoutAFixedSpelling) + " is no longer true. "
            + "Remove the entry.");
    }

    private static List<string> ProbeBinaryOperators()
    {
        var found = new List<string>();
        foreach (var candidate in SingleTokenSpellings().Keys)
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
    private static IEnumerable<string> Cells(IReadOnlyList<string> operators)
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
