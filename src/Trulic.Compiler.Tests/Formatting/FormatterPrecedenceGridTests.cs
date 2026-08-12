using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The parenthesis grid. The printer keeps some parentheses and drops others.
/// Each decision is one comparison. A <c>Contains</c> assertion leaves every one
/// of them free to change.
/// <para>
/// The grid has three DERIVED axes.
/// <list type="bullet">
///   <item>OPERATORS — any text the lexer makes one token from, and the parser
///   folds into a <see cref="BinaryExpr"/>.</item>
///   <item>SHAPES — every AST kind the expression printer has an arm for. The
///   printer's own unsupported-node marker names them.</item>
///   <item>ATOMS — one spelling for each token kind that parses to a leaf. This
///   axis carries the LEXEME, which the shape axis cannot. The parser reads a
///   type name and a following dot as one qualified name.</item>
/// </list>
/// </para>
/// <para>
/// The POSITIONS come from the AST. Each shape's node type gives its edges. A
/// slot that no cell nests a shape in fails the gate. The shape axis is wider
/// than the precedence table on purpose. A site that reads something other than
/// <c>Prec</c> is still a decision site, and the call target held no decision at
/// all. No axis derived from <c>Prec</c> can ask for one.
/// </para>
/// <para>
/// Each shape crosses each position, its own positions included. A shape thus
/// nests inside ITSELF. That crossing catches a production that does not nest,
/// such as unary and <c>with</c>.
/// </para>
/// <para>
/// Each cell asserts two independent things. Neither restates the precedence
/// table:
/// <list type="number">
///   <item>a committed golden pins the rendered text, for every cell at once
///   (regenerate with <c>UPDATE_GOLDENS=1</c> and read the diff);</item>
///   <item>the rendered text re-parses to the SAME TREE as its source. A golden
///   cannot make this assertion, because a person can regenerate a golden.
///   <c>a * (1 - b)</c> and <c>a * 1 - b</c> stay different programs.</item>
/// </list>
/// </para>
/// </summary>
public class FormatterPrecedenceGridTests
{
    private static string GoldenPath => Path.Combine(
        GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Formatting", "Goldens", "precedence-grid.txt");

    /// <summary>The text the expression printer answers an unknown node with.</summary>
    private const string UnsupportedMarker = "/* unsupported expr:";

    /// <summary>
    /// Token kinds no fixed text spells, so the probe below cannot offer one.
    /// Each entry gives the reason.
    /// <see cref="TheSpellingProbe_SeesEveryTokenKind"/> asserts the reason is
    /// still true. A kind added later is absent from this list. It thus fails
    /// that gate instead of quietly staying out of the grid.
    /// </summary>
    private static readonly ReadOnlyDictionary<TokenKind, string> KindsWithoutAFixedSpelling =
        new Dictionary<TokenKind, string>
        {
            [TokenKind.StringLiteral] = "the text is the quoted content, which changes with each literal",
            [TokenKind.DecimalLiteral] = "the text is a number with a decimal point, which changes",
            [TokenKind.HexLiteral] = "the text is a hexadecimal number, which changes",
            [TokenKind.DocComment] = "the text is comment prose, which changes",
            [TokenKind.RationaleText] = "the text is a rationale body, which changes",
            [TokenKind.Newline] = "the lexer makes it from a line break, not from printable text",
            [TokenKind.Eof] = "the lexer appends it to the end of each source",
        }.AsReadOnly();

    /// <summary>
    /// Every text the lexer turns into exactly one token, mapped to that token's
    /// kind. Word spellings come from <see cref="Token.Keywords"/>, the lexer's
    /// own table. The other spellings are found by offering the lexer each one-
    /// and two-character text over printable ASCII. No operator is listed here,
    /// and the coverage gate holds this probe to the enum.
    /// <para>
    /// The probes sweep the whole printable range, or the whole corpus. Each
    /// test in this class would pay for that again. These hold the results for
    /// the process. They memoise the probes. They do not fix their answers at
    /// authoring time.
    /// </para>
    /// </summary>
    private static readonly Lazy<IReadOnlyDictionary<string, TokenKind>> SpellingProbe =
        new(() => ProbeSingleTokenSpellings().AsReadOnly());

    private static readonly Lazy<IReadOnlyList<string>> OperatorProbe =
        new(() => ProbeBinaryOperators().AsReadOnly());

    private static readonly Lazy<IReadOnlyList<string>> ExpressionKindProbe =
        new(() => ProbeExpressionKinds().AsReadOnly());

    private static readonly Lazy<IReadOnlyList<string>> AtomProbe =
        new(() => ProbeAtomSpellings().AsReadOnly());

    private static IReadOnlyDictionary<string, TokenKind> SingleTokenSpellings() => SpellingProbe.Value;

    private static IReadOnlyList<string> BinaryOperators() => OperatorProbe.Value;

    private static IReadOnlyList<string> ExpressionKinds() => ExpressionKindProbe.Value;

    private static IReadOnlyList<string> AtomSpellings() => AtomProbe.Value;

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
    /// comparison is the <see cref="TokenKind"/> enum. The other is what the
    /// lexer returns. The two thus cannot drift together. A kind the probe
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
            var parsed = ParseOrNull($"a {candidate} b");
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
    /// visible. A new one fails here, and the failure says to regenerate the
    /// grid golden.
    /// </summary>
    [Fact]
    public void TheProbe_FindsExactlyTheLanguagesBinaryOperators()
    {
        Assert.Equal(
            new[] { "!=", "&&", "*", "+", "-", "/", "<", "<=", "==", ">", ">=", "||" },
            BinaryOperators().OrderBy(op => op, StringComparer.Ordinal).ToArray());
    }

    // -------------------------------------------------------------------------
    // The atom axis: one spelling for each token kind that parses to a leaf
    // -------------------------------------------------------------------------

    /// <summary>
    /// One spelling for each token kind the parser reads as a whole leaf
    /// expression. The shape axis cannot carry this. Two leaves of the same
    /// SHAPE can behave differently, because the lexer reads their text
    /// differently: <c>a.Member</c> is a member access, and <c>A.Member</c> is
    /// one qualified name.
    /// </summary>
    private static List<string> ProbeAtomSpellings()
    {
        var byKind = new SortedDictionary<TokenKind, string>();
        foreach (var (spelling, kind) in SingleTokenSpellings().OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (byKind.ContainsKey(kind))
                continue;
            var parsed = ParseOrNull(spelling);
            if (parsed is not null && FormatterCorpus.Walk(parsed).Count() == 1)
                byKind[kind] = spelling;
        }
        return byKind.Values.ToList();
    }

    /// <summary>
    /// The leaf spellings, pinned exactly. A token kind that starts parsing as a
    /// leaf fails here, and the failure says to regenerate the golden. Without
    /// this the atom axis could silently shrink to nothing.
    /// </summary>
    [Fact]
    public void TheProbe_FindsExactlyTheseLeafSpellings()
    {
        Assert.Equal(
            new[] { "0", "A", "List", "Map", "None", "Option", "Result", "_", "_0", "false", "it", "true" },
            AtomSpellings().OrderBy(s => s, StringComparer.Ordinal).ToArray());
    }

    // -------------------------------------------------------------------------
    // The shape axis: every kind the expression printer has an arm for
    // -------------------------------------------------------------------------

    /// <summary>
    /// The AST kinds the expression printer prints, read from the printer. A
    /// kind with no arm renders as the unsupported-node marker. The specimens
    /// come from the formatter's snapshot corpus, which
    /// <see cref="FormatterNodeKindCoverageTests"/> holds to every concrete node
    /// kind. A kind thus cannot escape by being absent.
    /// </summary>
    private static List<string> ProbeExpressionKinds()
    {
        var printed = new List<string>();
        foreach (var (kind, specimen) in FormatterCorpus.NodesByKind())
        {
            if (!Formatter.FormatExpression(specimen).Contains(UnsupportedMarker, StringComparison.Ordinal))
                printed.Add(kind);
        }
        return printed.OrderBy(name => name, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The kinds the expression printer prints, pinned exactly. A new arm fails
    /// here on the day it lands, and the failure says to spell the shape.
    /// </summary>
    [Fact]
    public void TheExpressionPrinter_PrintsExactlyTheseKinds()
    {
        Assert.Equal(
            new[]
            {
                nameof(BinaryExpr), nameof(CallExpr), nameof(ConstructExpr), nameof(FieldAssignment),
                nameof(IdentifierExpr), nameof(IfExpr), nameof(IndexExpr), nameof(IndexedFieldAssignment),
                nameof(ItExpr), nameof(LambdaExpr), nameof(ListExpr), nameof(LiteralExpr),
                nameof(MatchExpr), nameof(MemberAccessExpr), nameof(NoneExpr),
                nameof(QualifiedIdentifierExpr), nameof(RoundedDivisionExpr), nameof(SomeExpr),
                nameof(TableExpr), nameof(UnaryExpr), nameof(WithExpr),
            },
            ExpressionKinds().ToArray());
    }

    /// <summary>
    /// The kinds whose precedence level differs from an atom's, read from
    /// <c>Prec</c> over the same specimens. This set is a SUBSET of the shape
    /// axis, and pinning it keeps a new <c>Prec</c> arm visible.
    /// </summary>
    private static List<string> ShapesThePrecedenceTableNames()
    {
        var specimens = FormatterCorpus.NodesByKind();
        Assert.True(specimens.TryGetValue(nameof(IdentifierExpr), out var atom),
            "The corpus builds no IdentifierExpr, so the atom level cannot be read from the subject.");

        var atomLevel = DocBuilder.Prec(atom!);
        return specimens
            .Where(kv => DocBuilder.Prec(kv.Value) != atomLevel)
            .Select(kv => kv.Key)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    [Fact]
    public void ThePrecedenceTable_NamesExactlyTheseShapes()
    {
        var named = ShapesThePrecedenceTableNames();
        Assert.Equal(
            new[]
            {
                nameof(BinaryExpr), nameof(LambdaExpr), nameof(RoundedDivisionExpr),
                nameof(UnaryExpr), nameof(WithExpr),
            },
            named.ToArray());

        var unspelled = named.Where(s => !ShapeSpellings().ContainsKey(s)).ToArray();
        Assert.True(unspelled.Length == 0,
            "The precedence table names " + string.Join(", ", unspelled) + ", which the grid never nests.");
    }

    private const string Hole = "$X$";

    /// <summary>A shape's source spellings, and the positions it offers a nested
    /// expression. Each position holds the <see cref="Hole"/> once.</summary>
    private sealed record Spelling(IReadOnlyList<string> Instances, IReadOnlyList<Position> Positions);

    private sealed record Position(string Name, string Template);

    /// <summary>
    /// One spelling for each kind the expression printer prints.
    /// <see cref="TheShapeAxis_SpellsEveryKindTheExpressionPrinterPrints"/> holds
    /// this table to the derived axis in both directions.
    /// </summary>
    private static Dictionary<string, Spelling> ShapeSpellings()
    {
        var operators = BinaryOperators();
        return new Dictionary<string, Spelling>(StringComparer.Ordinal)
        {
            [nameof(LiteralExpr)] = new(["1"], []),
            [nameof(IdentifierExpr)] = new(["a"], []),
            [nameof(QualifiedIdentifierExpr)] = new(["S.X"], []),
            [nameof(ItExpr)] = new(["it"], []),
            [nameof(NoneExpr)] = new(["None"], []),

            [nameof(BinaryExpr)] = new(
                operators.Select(op => $"a {op} b").ToList(),
                operators.SelectMany(op => new[]
                {
                    new Position($"left of {op}", $"{Hole} {op} c"),
                    new Position($"right of {op}", $"c {op} {Hole}"),
                }).ToList()),

            [nameof(UnaryExpr)] = new(
                ["-a", "!flag"],
                [new Position("operand of -", $"-{Hole}"), new Position("operand of !", $"!{Hole}")]),

            [nameof(RoundedDivisionExpr)] = new(
                ["a / b rounded HalfUp to 2"],
                [
                    new Position("rounded dividend", $"{Hole} / c rounded HalfUp to 2"),
                    new Position("rounded divisor", $"a / {Hole} rounded HalfUp by 0.05"),
                ]),

            [nameof(CallExpr)] = new(
                ["f(1)"],
                [
                    new Position("call target", $"{Hole}(1)"),
                    new Position("call argument", $"f({Hole})"),
                ]),

            [nameof(MemberAccessExpr)] = new(
                ["a.M"],
                [new Position("member object", $"{Hole}.Member")]),

            [nameof(IndexExpr)] = new(
                ["a[0]"],
                [
                    new Position("index collection", $"{Hole}[0]"),
                    new Position("index subscript", $"a[{Hole}]"),
                ]),

            [nameof(WithExpr)] = new(
                ["a with { X: 1 }"],
                [
                    new Position("with base", $"{Hole} with {{ Y: 2 }}"),
                    new Position("with assignment", $"a with {{ {Hole} }}"),
                ]),

            [nameof(ConstructExpr)] = new(
                ["Box { W: 1 }"],
                [
                    new Position("constructor assignment", $"Box {{ {Hole} }}"),
                    new Position("constructor field value", $"Box {{ W: {Hole} }}"),
                ]),

            [nameof(FieldAssignment)] = new(
                ["Y: 2"],
                [new Position("field value", $"a with {{ Y: {Hole} }}")]),

            [nameof(IndexedFieldAssignment)] = new(
                ["Items[0].Qty: 2"],
                [
                    new Position("indexed field value", $"a with {{ Items[0].Qty: {Hole} }}"),
                    new Position("path segment index", $"a with {{ Items[{Hole}].Qty: 2 }}"),
                ]),

            [nameof(SomeExpr)] = new(
                ["Some(1)"],
                [new Position("Some value", $"Some({Hole})")]),

            [nameof(ListExpr)] = new(
                ["[1]"],
                [new Position("list element", $"[{Hole}]")]),

            [nameof(IfExpr)] = new(
                ["if (c) { a } else { b }"],
                [
                    new Position("if condition", $"if ({Hole}) {{ a }} else {{ b }}"),
                    new Position("if then branch", $"if (c) {{ {Hole} }} else {{ b }}"),
                    new Position("if else branch", $"if (c) {{ a }} else {{ {Hole} }}"),
                ]),

            [nameof(MatchExpr)] = new(
                ["match s { _ => 1 }"],
                [
                    new Position("match subject", $"match {Hole} {{ _ => 1 }}"),
                    new Position("match arm body", $"match s {{ _ => {Hole} }}"),
                ]),

            [nameof(TableExpr)] = new(
                ["table (p) { (_) => 1 }"],
                [new Position("table row result", $"table (p) {{ (_) => {Hole} }}")]),

            [nameof(LambdaExpr)] = new(
                ["x => x"],
                [new Position("lambda body", $"f(x => {Hole})")]),
        };
    }

    /// <summary>
    /// A shape the grammar reaches in some positions only, and the positions it
    /// reaches. <see cref="EveryShapeAndPosition_Cross_OrTheGrammarSaysWhyNot"/>
    /// asserts the record in both directions.
    /// </summary>
    private static readonly ReadOnlyDictionary<string, (string Reason, string[] Positions)> ConfinedShapes =
        new Dictionary<string, (string Reason, string[] Positions)>(StringComparer.Ordinal)
        {
            [nameof(LambdaExpr)] = (
                "the parser builds a lambda in ParseCallArg only; a call argument thus holds one, and so "
                + "does the body of a lambda that is itself a call argument",
                ["call argument", "lambda body"]),
            [nameof(FieldAssignment)] = (
                "a field assignment is a `with` or constructor block entry; no expression production "
                + "reads one",
                ["with assignment", "constructor assignment"]),
            [nameof(IndexedFieldAssignment)] = (
                "an indexed field assignment is a `with` block entry; a constructor block reads a plain "
                + "field assignment only",
                ["with assignment"]),
        }.AsReadOnly();

    /// <summary>
    /// A position that holds some shapes only, and the shapes it holds. This is
    /// the same record as <see cref="ConfinedShapes"/>, read along the other
    /// axis: an entry of a <c>with</c> or constructor block is an assignment, not
    /// an expression.
    /// </summary>
    private static readonly ReadOnlyDictionary<string, (string Reason, string[] Shapes)> RestrictedPositions =
        new Dictionary<string, (string Reason, string[] Shapes)>(StringComparer.Ordinal)
        {
            ["with assignment"] = (
                "a `with` block entry is a field assignment, plain or indexed",
                [nameof(FieldAssignment), nameof(IndexedFieldAssignment)]),
            ["constructor assignment"] = (
                "a constructor block entry is a plain field assignment",
                [nameof(FieldAssignment)]),
        }.AsReadOnly();

    /// <summary>
    /// Slots that no nested shape reaches, because the grammar fixes what the
    /// slot holds. Each entry gives the reason.
    /// <see cref="EveryShape_OffersAPositionForEachSlotThatHoldsAnExpression"/>
    /// asserts the reason is still true. A slot that starts accepting a shape
    /// stops being an excuse.
    /// </summary>
    private static readonly ReadOnlyDictionary<string, string> SlotsTheGrammarFixes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TableExpr.InputVars"] = "a table's inputs are the names its rows bind; the parser reads "
                + "identifiers there and nothing else",
            ["RoundedDivisionExpr.Increment"] = "the parser reads a positive numeric literal after `by`, "
                + "and rejects every other form at the token",
            ["ConstructExpr.Type"] = "a constructor names a TYPE, which the parser reads with "
                + "ParseTypeRef; no expression production reads that slot",
        }.AsReadOnly();

    private static List<Position> AllPositions() =>
        ShapeSpellings().OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .SelectMany(kv => kv.Value.Positions)
            .ToList();

    [Fact]
    public void TheShapeAxis_SpellsEveryKindTheExpressionPrinterPrints()
    {
        var spelled = ShapeSpellings();

        var unspelled = ExpressionKinds().Where(s => !spelled.ContainsKey(s)).ToArray();
        Assert.True(unspelled.Length == 0,
            "The expression printer prints " + string.Join(", ", unspelled)
            + ", and the grid has no spelling for it. No cell ever nests one. Add an instance, and the "
            + "position for each slot the kind holds an expression in. Then regenerate the golden.");

        var stale = spelled.Keys.Where(s => !ExpressionKinds().Contains(s)).ToArray();
        Assert.True(stale.Length == 0,
            "The grid spells " + string.Join(", ", stale)
            + ", which the expression printer no longer prints. Remove the spelling.");
    }

    /// <summary>
    /// An instance spelling must parse to the shape it claims. Every cell built
    /// from it would otherwise nest something else, and the crossing would be a
    /// fiction.
    /// </summary>
    [Fact]
    public void EveryInstanceSpelling_ParsesToTheShapeItClaims()
    {
        foreach (var (shape, spelling) in ShapeSpellings())
        {
            Assert.NotEmpty(spelling.Instances);
            foreach (var instance in spelling.Instances)
            {
                var tree = ReferenceTree(instance);
                Assert.True(tree is not null && string.Equals(tree.GetType().Name, shape, StringComparison.Ordinal),
                    $"The grid spells a {shape} as `{instance}`, which parses to "
                    + (tree is null ? "nothing" : tree.GetType().Name) + ".");
            }
        }
    }

    /// <summary>
    /// Every shape must cross every position. That is the grid. Where the
    /// grammar refuses a crossing, one of the two records must say so, and the
    /// records are asserted in both directions. A crossing that starts working,
    /// or stops working, thus fails here rather than leaving a hole.
    /// </summary>
    [Fact]
    public void EveryShapeAndPosition_Cross_OrTheGrammarSaysWhyNot()
    {
        var positions = AllPositions();
        Assert.NotEmpty(positions);

        var wrong = new List<string>();
        foreach (var (shape, spelling) in ShapeSpellings())
        {
            foreach (var position in positions)
            {
                var crosses = spelling.Instances.Any(i => Express(position.Template, i) is not null);
                var allowed = IsAllowed(shape, position.Name, out var why);
                if (crosses == allowed)
                    continue;

                wrong.Add(crosses
                    ? $"{shape} reaches {position.Name}, and the record says it cannot: {why}"
                    : $"No source puts a {shape} in {position.Name}. Record why in "
                      + nameof(ConfinedShapes) + " or " + nameof(RestrictedPositions) + ".");
            }
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    private static bool IsAllowed(string shape, string position, out string why)
    {
        if (ConfinedShapes.TryGetValue(shape, out var confined)
            && !confined.Positions.Contains(position, StringComparer.Ordinal))
        {
            why = confined.Reason;
            return false;
        }

        if (RestrictedPositions.TryGetValue(position, out var restricted)
            && !restricted.Shapes.Contains(shape, StringComparer.Ordinal))
        {
            why = restricted.Reason;
            return false;
        }

        why = string.Empty;
        return true;
    }

    /// <summary>
    /// Each printed kind must offer a position for each of its own slots. The
    /// slots come from the AST type's edges. A slot added later is thus
    /// uncovered until the grid names it, and the position list cannot silently
    /// lose one either. The call target was missing from both the printer and
    /// this grid.
    /// </summary>
    [Fact]
    public void EveryShape_OffersAPositionForEachSlotThatHoldsAnExpression()
    {
        var reached = Nestings().Select(n => $"{n.Host}.{n.Slot}").ToHashSet(StringComparer.Ordinal);

        foreach (var shape in ExpressionKinds())
        {
            foreach (var slot in AstNodeSlots(AstTypeNamed(shape)))
            {
                var qualified = $"{shape}.{slot}";
                if (SlotsTheGrammarFixes.TryGetValue(qualified, out var reason))
                {
                    Assert.False(reached.Contains(qualified),
                        $"{qualified} is excused because {reason}. A cell now nests a shape there. "
                        + "Remove the entry.");
                    continue;
                }

                Assert.True(reached.Contains(qualified),
                    $"No cell nests a shape in {qualified}, so nothing the printer does with that slot "
                    + "is crossed. Add the position, or excuse the slot in "
                    + nameof(SlotsTheGrammarFixes) + " with the reason the grammar fixes what it holds.");
            }
        }
    }

    /// <summary>
    /// A shape nested inside ITSELF. A production that reads its own operand at
    /// a TIGHTER level does not nest. The parentheses around a nested one then
    /// carry the program: <c>with</c> reads its base with ParseLogicalOr, and
    /// unary reads its operand with ParsePostfixExpr. Both dropped those
    /// parentheses while every other cell of this grid stayed green.
    /// </summary>
    [Fact]
    public void EveryShape_NestsInsideItself()
    {
        var nestings = Nestings();

        foreach (var shape in ExpressionKinds())
        {
            // A shape whose own positions the records already refuse cannot
            // nest inside itself, and the records are asserted in both
            // directions. A field assignment holds an expression, never another
            // field assignment.
            var own = ShapeSpellings()[shape].Positions;
            if (own.Count == 0 || own.All(p => !IsAllowed(shape, p.Name, out _)))
                continue;

            Assert.True(
                nestings.Any(n => string.Equals(n.Host, shape, StringComparison.Ordinal)
                                  && string.Equals(n.Nested, shape, StringComparison.Ordinal)),
                $"No cell nests a {shape} inside a {shape}. A production of that shape that does not "
                + "nest would lose its parentheses undetected. Give the shape a position that can hold "
                + "one, or excuse its slots.");
        }
    }

    [Fact]
    public void ParenthesisGrid_MatchesGolden_AndEveryCellReParsesToTheSameTree()
    {
        Assert.NotEmpty(BinaryOperators());
        Assert.NotEmpty(ExpressionKinds());
        Assert.NotEmpty(AtomSpellings());

        var sb = new StringBuilder();
        var currentGroup = string.Empty;
        var rewritten = new List<string>();
        foreach (var (group, source) in Cells())
        {
            if (!string.Equals(group, currentGroup, StringComparison.Ordinal))
            {
                sb.Append(sb.Length == 0 ? "# " : "\n# ").Append(group).Append('\n');
                currentGroup = group;
            }

            var parsed = TrulicParser.ParseExpression(source);

            // A cell whose text the expression grammar stops reading early
            // renders as its first atom and re-parses to itself. That is green,
            // and asserts nothing. Every cell nests something, so a leaf root
            // means the template, not the formatter, is wrong.
            Assert.False(parsed is IdentifierExpr or LiteralExpr,
                $"Grid cell `{source}` parses to a bare {parsed.GetType().Name}: the expression grammar "
                + "did not read the whole template, so the cell would assert nothing.");

            var rendered = Formatter.FormatExpression(parsed);
            sb.Append(source).Append('\n');
            foreach (var line in rendered.Split('\n'))
                sb.Append("  => ").Append(line).Append('\n');

            // The semantic half: the printer may drop a redundant parenthesis,
            // never a load-bearing one. Every cell is measured before the
            // failure reports. One run thus names every position that lost a
            // parenthesis, not only the first.
            var reparsed = ParseOrNull(rendered);
            if (reparsed is null)
                rewritten.Add($"{group}: `{source}` prints text no parse reads back — `{rendered}`");
            else if (!string.Equals(Dump(parsed), Dump(reparsed), StringComparison.Ordinal))
                rewritten.Add($"{group}: `{source}` prints a DIFFERENT program — `{rendered}`");
        }

        Assert.True(rewritten.Count == 0,
            "The printer dropped a load-bearing parenthesis in " + rewritten.Count + " cell(s):\n"
            + string.Join("\n", rewritten));

        GoldenFile.AssertMatches(GoldenPath, sb.ToString(),
            "Formatter parenthesis grid drift: a precedence or parenthesis decision changed.");
    }

    /// <summary>
    /// The cells. The operator pairs cross the operator axis with itself
    /// unparenthesized, which is the associativity half. Everything else crosses
    /// a nested expression with every position. The instance goes in the hole
    /// parenthesized, so the parser drops the parentheses, and the cell's tree is
    /// the nesting the position names. Where that text has no parse, the bare
    /// instance is offered instead.
    /// </summary>
    private static IEnumerable<(string Group, string Source)> Cells()
    {
        var operators = BinaryOperators();
        foreach (var outer in operators)
            foreach (var inner in operators)
                yield return ("operator pairs", $"a {inner} b {outer} c");

        var positions = AllPositions();
        foreach (var (shape, spelling) in ShapeSpellings().OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            foreach (var position in positions)
            {
                foreach (var instance in spelling.Instances)
                {
                    var source = Express(position.Template, instance);
                    if (source is not null)
                        yield return ($"{shape} in {position.Name}", source);
                }
            }
        }

        foreach (var atom in AtomSpellings())
        {
            foreach (var position in positions)
            {
                var source = Express(position.Template, atom);
                if (source is not null)
                    yield return ($"atom `{atom}` in {position.Name}", source);
            }
        }
    }

    // -------------------------------------------------------------------------
    // Cell construction
    // -------------------------------------------------------------------------

    private static readonly ConcurrentDictionary<(string Template, string Instance), string?> ExpressCache = new();
    private static readonly ConcurrentDictionary<string, AstNode?> ReferenceCache = new(StringComparer.Ordinal);

    /// <summary>
    /// The tightest source that puts <paramref name="instance"/> in the hole:
    /// the parenthesized instance when the grammar reads it, else the bare one.
    /// Null when neither parses to a tree that CONTAINS the instance's own tree
    /// below the root. That is a crossing the grammar cannot express, and a cell
    /// must not silently become an assertion about something else.
    /// </summary>
    private static string? Express(string template, string instance) =>
        ExpressCache.GetOrAdd((template, instance), key => BuildCell(key.Template, key.Instance));

    private static string? BuildCell(string template, string instance)
    {
        var wanted = Dump(ReferenceTree(instance));
        if (wanted is null)
            return null;

        foreach (var filled in new[]
                 {
                     template.Replace(Hole, "(" + instance + ")", StringComparison.Ordinal),
                     template.Replace(Hole, instance, StringComparison.Ordinal),
                 })
        {
            var parsed = ParseOrNull(filled);
            if (parsed is null)
                continue;
            if (FormatterCorpus.Walk(parsed).Skip(1).Any(n => string.Equals(Dump(n), wanted, StringComparison.Ordinal)))
                return filled;
        }

        return null;
    }

    /// <summary>
    /// An instance's own tree, read out of the widest position the grammar has.
    /// A call argument reads a lambda, and everything else through
    /// <c>ParseExpr</c>. A <c>with</c> block entry reads a field assignment.
    /// Parsing the instance on its own would not do: the grammar has no lambda
    /// at the top level, and <c>ParseExpression</c> would answer with the
    /// lambda's parameter name and no error.
    /// </summary>
    private static AstNode? ReferenceTree(string instance) =>
        ReferenceCache.GetOrAdd(instance, text =>
            ParseOrNull($"f({text})") is CallExpr { Arguments.Count: 1 } call ? call.Arguments[0]
            : ParseOrNull($"a with {{ {text} }}") is WithExpr { Assignments.Count: 1 } with ? with.Assignments[0]
            : null);

    /// <summary>
    /// A tree, without the layout flags a trailing comma sets. A <c>with</c>,
    /// constructor or list block records whether the SOURCE ended in a comma,
    /// and a block the printer breaks gains one. That moves no program. The
    /// re-parse comparison must not read it as a lost operand.
    /// </summary>
    private static string? Dump(AstNode? node) => node is null
        ? null
        : string.Join('\n', AstDump.Render(node, includeSpans: false)
            .Split('\n')
            .Where(line => !line.TrimStart().StartsWith("TrailingComma:", StringComparison.Ordinal)));

    private static AstNode? ParseOrNull(string source)
    {
        try
        {
            return TrulicParser.ParseExpression(source);
        }
        catch (ParseException)
        {
            return null;
        }
    }

    // -------------------------------------------------------------------------
    // Slot coverage
    // -------------------------------------------------------------------------

    /// <summary>
    /// Every nesting the cells realise: a host kind, the slot the nested node
    /// sits under, and the nested kind. Both the slot-coverage gate and the
    /// self-nesting gate read this one pass, so neither can claim a crossing the
    /// cells do not make.
    /// </summary>
    private static IReadOnlyList<(string Host, string Slot, string Nested)> Nestings() => NestingProbe.Value;

    private static readonly Lazy<IReadOnlyList<(string Host, string Slot, string Nested)>> NestingProbe =
        new(() => ProbeNestings().AsReadOnly());

    private static List<(string Host, string Slot, string Nested)> ProbeNestings()
    {
        var found = new HashSet<(string, string, string)>();
        var positions = AllPositions();
        var instances = ShapeSpellings().Values.SelectMany(s => s.Instances)
            .Concat(AtomSpellings())
            .ToList();

        foreach (var position in positions)
        {
            foreach (var instance in instances)
            {
                var source = Express(position.Template, instance);
                var reference = ReferenceTree(instance);
                var wanted = Dump(reference);
                if (source is null || wanted is null)
                    continue;
                var cell = ParseOrNull(source);
                if (cell is null)
                    continue;

                foreach (var host in FormatterCorpus.Walk(cell))
                {
                    if (string.Equals(Dump(host), wanted, StringComparison.Ordinal))
                        continue;
                    var type = host.GetType();
                    foreach (var slot in AstNodeSlots(type))
                    {
                        if (SubtreesOf(host, type, slot).SelectMany(FormatterCorpus.Walk)
                            .Any(n => string.Equals(Dump(n), wanted, StringComparison.Ordinal)))
                        {
                            found.Add((type.Name, slot, reference!.GetType().Name));
                        }
                    }
                }
            }
        }

        return found.OrderBy(n => n.Item1, StringComparer.Ordinal)
            .ThenBy(n => n.Item2, StringComparer.Ordinal)
            .ThenBy(n => n.Item3, StringComparer.Ordinal)
            .ToList();
    }

    private static AstNode[] SubtreesOf(AstNode host, Type type, string slot) =>
        type.GetProperty(slot)!.GetValue(host) switch
        {
            AstNode child => [child],
            System.Collections.IEnumerable items => items.OfType<AstNode>().ToArray(),
            _ => [],
        };

    /// <summary>An AST type's edges: the properties that hold a node, or a
    /// collection of them.</summary>
    private static IEnumerable<string> AstNodeSlots(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .Where(p => typeof(AstNode).IsAssignableFrom(p.PropertyType)
                        || (p.PropertyType.IsGenericType
                            && p.PropertyType.GetGenericArguments().Length == 1
                            && typeof(AstNode).IsAssignableFrom(p.PropertyType.GetGenericArguments()[0])))
            .Select(p => p.Name)
            .OrderBy(name => name, StringComparer.Ordinal);

    private static Type AstTypeNamed(string name) => typeof(AstNode).Assembly.GetTypes()
        .Single(t => !t.IsAbstract && typeof(AstNode).IsAssignableFrom(t)
                     && string.Equals(t.Name, name, StringComparison.Ordinal));
}
