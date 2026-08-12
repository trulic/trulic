using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The parenthesis grid. <c>Prec</c> and <c>OpPrec</c> in
/// <c>DocBuilder.Expressions</c> decide which parentheses the printer keeps and
/// which it drops. Each decision is one integer comparison, which a
/// <c>Contains("a + b")</c> assertion leaves free.
/// <para>
/// The grid has two derived axes. The OPERATOR axis is any text the LEXER turns
/// into one token and the PARSER folds into a <see cref="BinaryExpr"/>;
/// <see cref="TheSpellingProbe_SeesEveryTokenKind"/> holds that derivation to
/// the <see cref="TokenKind"/> enum, so an operator the probe cannot spell
/// cannot stay out of the grid unseen. The SHAPE axis is every AST kind whose
/// precedence level differs from an atom's — read from <c>Prec</c> itself, over
/// a specimen of each kind the formatter's corpus builds. A shape the table
/// names but the grid never nests is exactly the gap that hid the lost
/// parentheses of a nested unary and of a <c>with</c> base, so
/// <see cref="TheShapeAxis_SpellsEveryShapeThePrecedenceTableNames"/> fails when
/// a new arm arrives without a spelling.
/// </para>
/// <para>
/// Each shape is crossed with each POSITION, its own positions included, thus a
/// shape is also nested inside ITSELF. That crossing is what catches a
/// non-nesting production: <c>with</c> and unary each read their operand one
/// level TIGHTER than themselves, so the parentheses around a nested one are
/// load-bearing. The positions themselves answer to the AST:
/// <see cref="EveryShape_OffersAPositionForEachSlotThatHoldsAnExpression"/>
/// reads each shape's edges off its node type, so a position the grid never had
/// — the <c>with</c> base — fails the gate rather than staying absent.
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
        }.AsReadOnly();

    /// <summary>
    /// Every text the lexer turns into exactly one token, mapped to that
    /// token's kind. Word spellings come from <see cref="Token.Keywords"/>, the
    /// lexer's own table. The other spellings are found by offering the lexer
    /// each one- and two-character text over printable ASCII — no operator is
    /// listed here, and the coverage gate holds this probe to the enum.
    /// <para>
    /// The probe sweeps the whole printable range, thus each test in this class
    /// would pay for it again. These hold the result for the process. They
    /// memoise the probe; they do not fix its answer at authoring time.
    /// </para>
    /// </summary>
    private static readonly Lazy<IReadOnlyDictionary<string, TokenKind>> SpellingProbe =
        new(() => ProbeSingleTokenSpellings().AsReadOnly());

    private static readonly Lazy<IReadOnlyList<string>> OperatorProbe =
        new(() => ProbeBinaryOperators().AsReadOnly());

    private static readonly Lazy<IReadOnlyList<string>> ShapeProbe =
        new(() => ProbeShapesThePrecedenceTableNames().AsReadOnly());

    private static IReadOnlyDictionary<string, TokenKind> SingleTokenSpellings() => SpellingProbe.Value;

    private static IReadOnlyList<string> BinaryOperators() => OperatorProbe.Value;

    private static IReadOnlyList<string> ShapesThePrecedenceTableNames() => ShapeProbe.Value;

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

    // -------------------------------------------------------------------------
    // The shape axis
    // -------------------------------------------------------------------------

    /// <summary>
    /// The AST kinds the precedence table names, read from the table itself: a
    /// kind whose level differs from an atom's is a kind that can need
    /// parentheses. The specimens come from the formatter's snapshot corpus,
    /// which <see cref="FormatterNodeKindCoverageTests"/> holds to every
    /// concrete node kind, so a kind cannot escape by being absent.
    /// <para>
    /// The limit: an arm that returns the atom level is indistinguishable from
    /// the default arm. Such an arm decides nothing, thus it moves no
    /// parenthesis.
    /// </para>
    /// </summary>
    private static List<string> ProbeShapesThePrecedenceTableNames()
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

    /// <summary>
    /// The shapes the table names, pinned exactly. This makes a shape's ARRIVAL
    /// visible in the same way the operator set does: a new arm in <c>Prec</c>
    /// fails here, and the failure says to spell the shape and regenerate the
    /// golden rather than leaving it uncrossed.
    /// </summary>
    [Fact]
    public void ThePrecedenceTable_NamesExactlyTheseShapes()
    {
        Assert.Equal(
            new[]
            {
                nameof(BinaryExpr), nameof(IfExpr), nameof(LambdaExpr), nameof(MatchExpr),
                nameof(RoundedDivisionExpr), nameof(TableExpr), nameof(UnaryExpr), nameof(WithExpr),
            },
            ShapesThePrecedenceTableNames().ToArray());
    }

    private const string Hole = "$X$";

    /// <summary>A shape's source spellings, and the positions it offers a
    /// nested expression. Each position holds the <see cref="Hole"/> once.</summary>
    private sealed record Spelling(IReadOnlyList<string> Instances, IReadOnlyList<Position> Positions);

    private sealed record Position(string Name, string Template);

    /// <summary>
    /// One spelling for each shape the precedence table names.
    /// <see cref="TheShapeAxis_SpellsEveryShapeThePrecedenceTableNames"/> holds
    /// this table to the derived axis in both directions.
    /// </summary>
    private static Dictionary<string, Spelling> ShapeSpellings()
    {
        var operators = BinaryOperators();
        return new Dictionary<string, Spelling>(StringComparer.Ordinal)
        {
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

            [nameof(WithExpr)] = new(
                ["a with { X: 1 }"],
                [
                    new Position("with base", $"{Hole} with {{ Y: 2 }}"),
                    new Position("with field value", $"a with {{ Y: {Hole} }}"),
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
    /// Positions that consult the precedence table but are not a named shape's
    /// own slot: the postfix targets, and the argument positions that never need
    /// parentheses and are here as the controls that prove the grid can tell the
    /// two apart.
    /// </summary>
    private static List<Position> PostfixAndArgumentPositions() =>
    [
        new Position("member object", $"{Hole}.Member"),
        new Position("index collection", $"{Hole}[0]"),
        new Position("index subscript", $"a[{Hole}]"),
        new Position("call argument", $"f({Hole})"),
        new Position("Some value", $"Some({Hole})"),
        new Position("list element", $"[{Hole}]"),
    ];

    /// <summary>
    /// A shape the grammar reaches in some positions only. The reason is
    /// asserted in both directions by
    /// <see cref="EveryShape_ReachesEveryPosition_OrIsRecordedAsConfined"/>: the named
    /// positions must hold the shape, and every other position must refuse it.
    /// </summary>
    private static readonly ReadOnlyDictionary<string, (string Reason, string[] Positions)> ConfinedShapes =
        new Dictionary<string, (string Reason, string[] Positions)>(StringComparer.Ordinal)
        {
            [nameof(LambdaExpr)] = (
                "the parser builds a lambda in ParseCallArg only, thus a call argument holds one and so "
                + "does the body of a lambda that is itself a call argument; every other position reads "
                + "ParseExpr, which has no lambda production",
                ["call argument", "lambda body"]),
        }.AsReadOnly();

    private static List<Position> AllPositions() =>
        ShapeSpellings().Values.SelectMany(s => s.Positions)
            .Concat(PostfixAndArgumentPositions())
            .ToList();

    [Fact]
    public void TheShapeAxis_SpellsEveryShapeThePrecedenceTableNames()
    {
        var spelled = ShapeSpellings();

        var unspelled = ShapesThePrecedenceTableNames().Where(s => !spelled.ContainsKey(s)).ToArray();
        Assert.True(unspelled.Length == 0,
            "The precedence table names " + string.Join(", ", unspelled)
            + ", and the grid has no spelling for it, thus no cell ever nests one. Add an instance and "
            + "the position(s) that shape offers a nested expression, then regenerate the golden.");

        var stale = spelled.Keys.Where(s => !ShapesThePrecedenceTableNames().Contains(s)).ToArray();
        Assert.True(stale.Length == 0,
            "The grid spells " + string.Join(", ", stale)
            + ", which the precedence table no longer names. Remove the spelling.");
    }

    /// <summary>
    /// An instance spelling must parse to the shape it claims, or every cell
    /// built from it nests something else and the crossing is a fiction.
    /// </summary>
    [Fact]
    public void EveryInstanceSpelling_ParsesToTheShapeItClaims()
    {
        foreach (var (shape, spelling) in ShapeSpellings())
        {
            Assert.NotEmpty(spelling.Instances);
            Assert.NotEmpty(spelling.Positions);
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
    /// Every position must hold every shape, which is what crosses the axes.
    /// A shape the grammar confines names the positions it reaches, and this
    /// asserts that set exactly — a position that starts accepting a confined
    /// shape fails here rather than staying uncrossed.
    /// </summary>
    [Fact]
    public void EveryShape_ReachesEveryPosition_OrIsRecordedAsConfined()
    {
        var positions = AllPositions();

        foreach (var (shape, spelling) in ShapeSpellings())
        {
            var reached = positions
                .Where(p => spelling.Instances.Any(i => Express(p.Template, i) is not null))
                .Select(p => p.Name)
                .ToArray();

            if (!ConfinedShapes.TryGetValue(shape, out var confined))
            {
                var refused = positions.Select(p => p.Name).Except(reached, StringComparer.Ordinal).ToArray();
                Assert.True(refused.Length == 0,
                    $"No source puts a {shape} in " + string.Join(", ", refused)
                    + ". Either the spelling is wrong, or the grammar confines the shape — in which case "
                    + "add it to " + nameof(ConfinedShapes) + " with the reason.");
                continue;
            }

            var expected = confined.Positions.OrderBy(n => n, StringComparer.Ordinal).ToArray();
            var actual = reached.OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.True(expected.SequenceEqual(actual, StringComparer.Ordinal),
                $"{shape} is recorded as confined because {confined.Reason}. It reaches "
                + string.Join(", ", actual) + ", and the record says "
                + string.Join(", ", expected) + ".");
        }
    }

    /// <summary>
    /// Slots of a named shape that no nested shape reaches, because the grammar
    /// fixes what the slot holds. Each entry gives the reason, and
    /// <see cref="EveryShape_OffersAPositionForEachSlotThatHoldsAnExpression"/>
    /// asserts the reason is still true — a slot that starts accepting a shape
    /// stops being an excuse.
    /// </summary>
    private static readonly ReadOnlyDictionary<string, string> SlotsTheGrammarFixes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TableExpr.InputVars"] = "a table's inputs are the names its rows bind, thus the parser "
                + "reads identifiers there and nothing else",
            ["RoundedDivisionExpr.Increment"] = "the parser reads a positive numeric literal after `by`, "
                + "and rejects every other form at the token",
        }.AsReadOnly();

    /// <summary>
    /// Each named shape must offer a position for each of its own slots. The
    /// slots come from the AST type's edges, so a slot added later is uncovered
    /// until the grid names it — the position list cannot silently lose one
    /// either, which is how the <c>with</c> base stayed uncrossed.
    /// </summary>
    [Fact]
    public void EveryShape_OffersAPositionForEachSlotThatHoldsAnExpression()
    {
        var instances = ShapeSpellings().Values.SelectMany(s => s.Instances).ToList();

        foreach (var (shape, spelling) in ShapeSpellings())
        {
            var type = typeof(AstNode).Assembly.GetTypes()
                .Single(t => !t.IsAbstract && typeof(AstNode).IsAssignableFrom(t)
                             && string.Equals(t.Name, shape, StringComparison.Ordinal));

            var reached = new HashSet<string>(StringComparer.Ordinal);
            foreach (var position in spelling.Positions)
                foreach (var instance in instances)
                    reached.UnionWith(SlotsReached(position.Template, instance, type));

            foreach (var slot in AstNodeSlots(type))
            {
                var qualified = $"{shape}.{slot}";
                if (SlotsTheGrammarFixes.TryGetValue(qualified, out var reason))
                {
                    Assert.False(reached.Contains(slot),
                        $"{qualified} is excused because {reason}, and a cell now nests a shape there. "
                        + "Remove the entry.");
                    continue;
                }

                Assert.True(reached.Contains(slot),
                    $"No position of {shape} nests a shape in {qualified}, so nothing the printer does "
                    + "with that slot is crossed. Add the position, or excuse the slot in "
                    + nameof(SlotsTheGrammarFixes) + " with the reason the grammar fixes what it holds.");
            }
        }
    }

    /// <summary>The slots of <paramref name="host"/> that a cell built from
    /// <paramref name="template"/> puts <paramref name="instance"/> in.</summary>
    private static IEnumerable<string> SlotsReached(string template, string instance, Type host)
    {
        var source = Express(template, instance);
        if (source is null)
            yield break;
        var wanted = Dump(ReferenceTree(instance));
        var cell = ParseOrNull(source);
        if (cell is null)
            yield break;

        foreach (var node in FormatterCorpus.Walk(cell))
        {
            if (node.GetType() != host || string.Equals(Dump(node), wanted, StringComparison.Ordinal))
                continue;
            foreach (var slot in AstNodeSlots(host))
            {
                var value = host.GetProperty(slot)!.GetValue(node);
                var subtrees = value is AstNode child ? [child]
                    : value is System.Collections.IEnumerable items
                        ? items.OfType<AstNode>().ToArray()
                        : Array.Empty<AstNode>();
                if (subtrees.SelectMany(FormatterCorpus.Walk)
                    .Any(n => string.Equals(Dump(n), wanted, StringComparison.Ordinal)))
                {
                    yield return slot;
                }
            }
        }
    }

    /// <summary>An AST type's edges: the properties that hold a node, or a
    /// collection of them.</summary>
    private static IEnumerable<string> AstNodeSlots(Type type) =>
        type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .Where(p => typeof(AstNode).IsAssignableFrom(p.PropertyType)
                        || (p.PropertyType.IsGenericType
                            && p.PropertyType.GetGenericArguments().Length == 1
                            && typeof(AstNode).IsAssignableFrom(p.PropertyType.GetGenericArguments()[0])))
            .Select(p => p.Name)
            .OrderBy(name => name, StringComparer.Ordinal);

    /// <summary>
    /// A shape nested inside ITSELF. A production that reads its own operand at
    /// a TIGHTER level does not nest, so the parentheses around a nested one
    /// carry the program: <c>with</c> reads its base with ParseLogicalOr and
    /// unary reads its operand with ParsePostfixExpr. Both dropped those
    /// parentheses while every other cell of this grid stayed green.
    /// </summary>
    [Fact]
    public void EveryShape_NestsInsideItself()
    {
        foreach (var (shape, spelling) in ShapeSpellings())
        {
            var cells = spelling.Positions
                .SelectMany(p => spelling.Instances, (p, i) => Express(p.Template, i))
                .Where(source => source is not null)
                .ToArray();

            Assert.True(cells.Length > 0,
                $"No cell nests a {shape} inside a {shape}, so a non-nesting production of that shape "
                + "would lose its parentheses undetected. Give the shape a position it can hold itself in.");
        }
    }

    [Fact]
    public void ParenthesisGrid_MatchesGolden_AndEveryCellReParsesToTheSameTree()
    {
        var operators = BinaryOperators();
        Assert.NotEmpty(operators);
        Assert.NotEmpty(ShapesThePrecedenceTableNames());

        var sb = new StringBuilder();
        var currentGroup = string.Empty;
        var rewritten = new List<string>();
        foreach (var (group, source) in Cells(operators))
        {
            if (!string.Equals(group, currentGroup, StringComparison.Ordinal))
            {
                sb.Append(sb.Length == 0 ? "# " : "\n# ").Append(group).Append('\n');
                currentGroup = group;
            }

            var parsed = TrulicParser.ParseExpression(source);

            // A cell whose text the expression grammar stops reading early
            // renders as its first atom and re-parses to itself — green, and
            // asserting nothing. Every cell nests something, so a leaf root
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
            // failure reports, so one run names every position that lost a
            // parenthesis rather than only the first.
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
    /// The cells. The operator pairs cross the derived operator axis with itself
    /// unparenthesized, which is the associativity half. Everything else is the
    /// shape axis crossed with every position: the instance goes in the hole
    /// parenthesized, so the parser drops the parentheses and the cell's tree is
    /// the nesting the position names. Where that text has no parse, the bare
    /// instance is offered instead, and a crossing neither spelling expresses is
    /// a confined shape — <see cref="EveryShape_ReachesEveryPosition_OrIsRecordedAsConfined"/>
    /// asserts which.
    /// </summary>
    private static IEnumerable<(string Group, string Source)> Cells(IReadOnlyList<string> operators)
    {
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
    }

    /// <summary>
    /// The tightest source that puts <paramref name="instance"/> in the hole:
    /// the parenthesized instance when the grammar reads it, else the bare one.
    /// Null when neither parses to a tree that CONTAINS the instance's own tree
    /// below the root — a crossing the grammar cannot express, which a cell must
    /// not silently become an assertion about something else.
    /// </summary>
    private static string? Express(string template, string instance)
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
    /// An instance's own tree, read out of a call argument. That is the widest
    /// position the grammar has — <c>ParseCallArg</c> reads a lambda, and
    /// everything else through <c>ParseExpr</c> — so one route parses every
    /// shape. Parsing the instance on its own would not: the grammar has no
    /// lambda at the top level, and <c>ParseExpression</c> would answer with the
    /// lambda's parameter name and no error.
    /// </summary>
    private static AstNode? ReferenceTree(string instance) =>
        ParseOrNull($"f({instance})") is CallExpr { Arguments.Count: 1 } call ? call.Arguments[0] : null;

    /// <summary>
    /// A tree, without the layout flags a trailing comma sets. <c>with</c>,
    /// constructor and list blocks record whether the SOURCE ended in a comma,
    /// and a block the printer breaks gains one. That moves no program, so the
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
}
