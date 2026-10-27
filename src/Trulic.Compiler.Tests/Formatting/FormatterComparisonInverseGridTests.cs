using System.Collections.ObjectModel;
using System.Globalization;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The comparison-inverse grid. Two parser productions give a comparison a left
/// operand the author never wrote. A printer that writes either form back must
/// put that operand back, and must not take a term with it.
/// <para>
/// The gate is <b>format, re-parse, compare the trees</b>. Idempotence cannot
/// state this property: both of its sides come from the printer, so a printer
/// that drops a term drops it identically twice and the check passes. The input
/// tree is the independent side here, and the printer is the subject.
/// </para>
/// <para>
/// A tree comparison is blind to layout, and it is blind to the trailing comma
/// a break adds, because <see cref="Dump"/> drops that flag. Every cell
/// therefore also goes through <see cref="FormatterLayoutInvariants"/>, which
/// reads the text and asks the printer nothing. Both sides are DERIVED, so this
/// grid stores no expected output.
/// </para>
/// <para>
/// What the layout half does NOT reach, measured. The layout rules say whether
/// a layout is legal. They never say WHERE the printer breaks. Forcing the
/// nested block to break one entry to a line passes all 10,722 cells at both
/// renderings, and reds only the snapshot fixture
/// <c>Snapshots/precedence-parens/comparison-inverse</c>. That fixture is the
/// only pin on break PLACEMENT for this construct. Do not trim it.
/// </para>
/// <para>
/// The 200 cells of the two pattern positions hold no break point at any width:
/// a <c>match</c> arm cannot wrap. For those cells the layout half reads only
/// the module scaffolding every cell shares, which
/// <see cref="FormatterSnapshotTests"/> already pins. Their coverage is the
/// tree comparison.
/// </para>
/// <para>
/// The axes are DERIVED.
/// <list type="bullet">
///   <item>POSITIONS come from the parser's IL: the methods that call
///   <c>InPatternContext</c> or <c>ParseFieldExpectationChain</c>. Those two are
///   the only routes to a synthesized left operand, so a position added to the
///   parser fails <see cref="ThePositionAxis_NamesEveryProductionThatSynthesizesALeftOperand"/>
///   on the day it lands.</item>
///   <item>OPERATORS come from the parser, one position at a time: every text
///   the lexer makes one token from is offered as a leading operator, and the
///   ones that parse to a synthesized left operand are the axis.</item>
///   <item>COMPOSITION comes from the parser the same way. It is not one axis:
///   a colon-bound expectation folds a CHAIN, and a comparison pattern is an
///   ATOM that composes like any other operand.</item>
/// </list>
/// </para>
/// <para>
/// The TAIL axis is the discriminator the inverse turns on, crossed. A
/// colon-bound entry keeps or loses its field by three answers — is it a
/// binary, is its operator one the colon form accepts, and does its left
/// operand spell the bound path. The tail cells cross all three. Path ARITY
/// crosses with them for free: one position binds <c>Total</c> and the other
/// binds <c>Line.Qty</c>.
/// </para>
/// </summary>
public partial class FormatterComparisonInverseGridTests
{
    private const string Hole = "$C$";

    /// <summary>
    /// The options every cell is rendered under. The second one is narrow, so
    /// the nested block this grid measures actually breaks. At the default
    /// width the whole expectation prints on one line, and the layout rules
    /// then see nothing of it. The indent unit differs as well, because the
    /// width decides against it.
    /// </summary>
    private static readonly FormattingOptions[] Renderings =
    [
        FormattingOptions.Default,
        new(40, IndentStyle.Spaces2),
    ];

    /// <summary>One source shape of a position. <c>BoundPath</c> is the field
    /// the hole's expectation factors out, and null at a pattern position.</summary>
    private sealed record Variant(string Name, string Template, string? BoundPath);

    /// <summary>
    /// A place a leading-operator comparison can be written. <c>Productions</c>
    /// names the parser methods the template reaches;
    /// <see cref="ThePositionAxis_NamesEveryProductionThatSynthesizesALeftOperand"/>
    /// holds the whole table to the parser.
    /// </summary>
    private sealed record Position(string Name, IReadOnlyList<Variant> Variants, string[] Productions);

    private static readonly Position[] Positions =
    [
        new("match arm pattern",
            [new("", "BODY:{ let r = match s { " + Hole + " => 1, _ => 0 }; return o; }", null)],
            ["ParseMatchArm"]),
        new("table row pattern",
            [new("", "BODY:{ let r = table (p) { (" + Hole + ") => 1, (_) => 0 }; return o; }", null)],
            ["ParseTableRow"]),
        new("bare is item",
            [new("", "VERIFY:(o) is { " + Hole + " }", null)],
            ["ParseIsExpectation"]),
        new("colon-bound item",
            [new("", "VERIFY:(o) is { Total: " + Hole + " }", "Total")],
            ["ParseVerifyPatternItem"]),
        new("nested entry",
            NestedVariants(),
            ["ParseNestedFieldExpectation", "ParseNestedEntry"]),
    ];

    /// <summary>
    /// The position names, published so
    /// <c>ComparisonPatternOperandTests.TheHostAxis_CoversEveryPositionThatReadsALeadingOperator</c>
    /// crosses its host axis against the axis
    /// <see cref="ThePositionAxis_NamesEveryProductionThatSynthesizesALeftOperand"/>
    /// holds to the parser, rather than keeping a second hand-list.
    /// </summary>
    internal static IReadOnlyList<string> PositionNames { get; } =
        Positions.Select(p => p.Name).ToArray();

    /// <summary>
    /// The LAYOUT axis of a nested structural block. <c>ParseNestedEntry</c>
    /// reads an entry name with <c>ParseDottedNamePath</c>, so an entry may
    /// carry a sub-path of its own, and the block fold keeps no record of where
    /// the block was. The block's path is read back as the longest prefix every
    /// entry shares, bounded by the SHORTEST entry path — so both the shape of
    /// each entry's path and the number of entries are dimensions here:
    /// <list type="bullet">
    ///   <item>the SHAPE of each entry's own path. Two entries under the SAME
    ///   sub-path share more than the block does, and two under DIFFERENT ones
    ///   share only the block. A sub-path of TWO segments makes the prefix the
    ///   entries share longer than the block again. And one shape is a bare
    ///   <c>B</c>, whose path is a strict PREFIX of the <c>B.</c> and
    ///   <c>B.C.</c> shapes: crossed against them it puts a short entry after a
    ///   long one, which is the only arrangement where reading the bound off
    ///   the FIRST entry rather than the shortest reaches past the end of
    ///   another entry's path.</item>
    ///   <item>the COUNT of entries — one, two or three. Three is where a
    ///   middle entry can be the one that does not factor.</item>
    /// </list>
    /// The hole moves through every entry, because an entry that keeps both
    /// operands may only be the last one.
    /// </summary>
    private static List<Variant> NestedVariants()
    {
        // Each shape is one entry NAME. `#` is the entry's slot, so entries stay
        // distinct unless the shape itself says otherwise — `B` carries no slot,
        // so it names the same field wherever it lands and is a strict prefix of
        // the two shapes that open with `B.`.
        string[] shapes = ["F#", "A.F#", "B.F#", "B.C.F#", "B"];
        var variants = new List<Variant>();

        for (var count = 1; count <= 3; count++)
        {
            foreach (var layout in Layouts(count, shapes.Length))
            {
                for (var hole = 0; hole < count; hole++)
                {
                    var names = Enumerable.Range(0, count)
                        .Select(i => shapes[layout[i]].Replace(
                            "#", i.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                        .ToList();

                    var entries = names.Select((name, i) =>
                        name + ": " + (i == hole ? Hole : (i + 1).ToString(CultureInfo.InvariantCulture)));

                    variants.Add(new Variant(
                        $"n={count} shape={string.Concat(layout)} hole={hole}",
                        "VERIFY:(o) is { Line: { " + string.Join(", ", entries) + " } }",
                        "Line." + names[hole]));
                }
            }
        }

        return variants;
    }

    /// <summary>Every assignment of <paramref name="shapes"/> to
    /// <paramref name="count"/> entries.</summary>
    private static IEnumerable<int[]> Layouts(int count, int shapes)
    {
        var total = (int)Math.Pow(shapes, count);
        for (var n = 0; n < total; n++)
        {
            var layout = new int[count];
            var rest = n;
            for (var i = 0; i < count; i++)
            {
                layout[i] = rest % shapes;
                rest /= shapes;
            }
            yield return layout;
        }
    }

    /// <summary>
    /// A parser method that reaches a synthesized left operand and yet names no
    /// position. Each entry gives the reason.
    /// <para>
    /// An entry does not absorb its callers.
    /// <see cref="ProductionsThatSynthesizeALeftOperand"/> climbs past one, so a
    /// reason of the form "no source reaches it" is a claim the gate checks.
    /// </para>
    /// </summary>
    private static readonly ReadOnlyDictionary<string, string> ProductionsWithoutAPosition =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ParsePattern"] = "it is the public single-pattern entry point for tests and tooling; "
                + "no production in the parser calls it, and the formatter never prints through it",
            ["InArmPattern"] = "it is the arm-pattern wrapper over InPatternContext (#1241, D16); "
                + "the positions are its callers, the match arm and the table row",
        }.AsReadOnly();

    // -------------------------------------------------------------------------
    // The position axis, read out of the parser
    // -------------------------------------------------------------------------

    /// <summary>The two productions that build a comparison over an operand the
    /// source does not spell. Everything else folds two parsed operands.</summary>
    private static readonly string[] SynthesizingProductions =
        ["InPatternContext", "ParseFieldExpectationChain"];

    /// <summary>
    /// The productions a synthesized left operand is reachable from. The walk
    /// goes BACKWARD along the call graph, and it climbs past a method that
    /// <see cref="ProductionsWithoutAPosition"/> excuses.
    /// <para>
    /// An excuse there says no source reaches the method. A caller of it is a
    /// source that does, so the walk must not stop at one — a production routed
    /// through an excused method would otherwise add no direct call, grow no
    /// set, and get no cells. The walk stops at a method a position names,
    /// because that position's cells exercise everything above it.
    /// </para>
    /// </summary>
    private static List<string> ProductionsThatSynthesizeALeftOperand()
    {
        var callers = CallersOfEachProduction();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(SynthesizingProductions, StringComparer.Ordinal);
        var pending = new Queue<string>(SynthesizingProductions);

        while (pending.Count > 0)
        {
            if (!callers.TryGetValue(pending.Dequeue(), out var direct))
                continue;

            foreach (var caller in direct)
            {
                if (!seen.Add(caller))
                    continue;
                found.Add(caller);
                if (ProductionsWithoutAPosition.ContainsKey(caller))
                    pending.Enqueue(caller);
            }
        }
        return [.. found];
    }

    /// <summary>
    /// The parser's own call graph, backward, by the method name a reader
    /// spells. A lambda body lives in a generated nested type, so its calls
    /// count for the method whose source holds it.
    /// </summary>
    private static Dictionary<string, List<string>> CallersOfEachProduction()
    {
        var parser = typeof(Compiler.Syntax.Parsing.Parser);
        var callers = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        foreach (var method in MethodIl.DeclaredMethodsDeep(parser))
        {
            var from = EnclosingSourceMethod(method.Name);
            foreach (var callee in MethodIl.Callees(method))
            {
                if (callee.DeclaringType is null || MethodIl.OutermostDeclaringType(callee) != parser)
                    continue;
                var to = EnclosingSourceMethod(callee.Name);
                if (string.Equals(from, to, StringComparison.Ordinal))
                    continue;
                if (!callers.TryGetValue(to, out var list))
                    callers[to] = list = [];
                list.Add(from);
            }
        }
        return callers;
    }

    /// <summary>The source method a compiler-generated name belongs to:
    /// <c>&lt;ParsePattern&gt;b__10_0</c> is written inside
    /// <c>ParsePattern</c>.</summary>
    private static string EnclosingSourceMethod(string name)
    {
        var open = name.IndexOf('<', StringComparison.Ordinal);
        var close = name.IndexOf('>', StringComparison.Ordinal);
        return open >= 0 && close > open + 1 ? name[(open + 1)..close] : name;
    }

    [Fact]
    public void ThePositionAxis_NamesEveryProductionThatSynthesizesALeftOperand()
    {
        var productions = ProductionsThatSynthesizeALeftOperand();
        Assert.NotEmpty(productions);

        var named = Positions.SelectMany(p => p.Productions).ToHashSet(StringComparer.Ordinal);

        var uncovered = productions
            .Where(p => !named.Contains(p) && !ProductionsWithoutAPosition.ContainsKey(p))
            .ToArray();
        Assert.True(uncovered.Length == 0,
            "The parser synthesizes a comparison's left operand in " + string.Join(", ", uncovered)
            + ", and no position in this grid reaches it. A printer's inverse there would be measured "
            + "by nothing. Add the position, or give the reason no source reaches it in "
            + nameof(ProductionsWithoutAPosition) + ".");

        var stale = named.Concat(ProductionsWithoutAPosition.Keys)
            .Where(p => !productions.Contains(p, StringComparer.Ordinal))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();
        Assert.True(stale.Length == 0,
            "This grid names " + string.Join(", ", stale)
            + ", which no longer synthesizes a comparison's left operand. Remove the entry.");
    }

    // -------------------------------------------------------------------------
    // The operator and composition axes, read out of the parser
    // -------------------------------------------------------------------------

    /// <summary>
    /// Every text the lexer turns into exactly one token. The operator axis is
    /// a subset of this, chosen by the parser rather than by a list.
    /// </summary>
    private static readonly Lazy<IReadOnlyList<string>> SpellingProbe =
        new(() => ProbeSingleTokenSpellings().AsReadOnly());

    private static List<string> ProbeSingleTokenSpellings()
    {
        var found = new List<string>();
        void Add(string text)
        {
            var lexed = Lexer.Tokenize(text);
            if (lexed.Diagnostics.Count > 0) return;
            var tokens = lexed.Tokens.Where(t => t.Kind is not (TokenKind.Eof or TokenKind.Newline)).ToList();
            if (tokens.Count != 1) return;
            if (!string.Equals(tokens[0].Value, text, StringComparison.Ordinal)) return;
            found.Add(text);
        }

        foreach (var keyword in Token.Keywords.Keys)
            Add(keyword);
        for (var first = '!'; first <= '~'; first++)
        {
            Add(first.ToString());
            for (var second = '!'; second <= '~'; second++)
                Add(string.Concat(first, second));
        }
        return found;
    }

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<string>>> LeadingOperatorProbe =
        new(() => Positions.ToDictionary(
            p => p.Name,
            p => (IReadOnlyList<string>)SpellingProbe.Value
                .Where(op => SynthesizesALeftOperand(p.Variants[0].Template, op + " 9", op))
                .OrderBy(op => op, StringComparer.Ordinal)
                .ToList(),
            StringComparer.Ordinal).AsReadOnly());

    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<string>>> CompositionProbe =
        new(() => Positions.ToDictionary(
            p => p.Name,
            p => (IReadOnlyList<string>)ProbeComposition(p),
            StringComparer.Ordinal).AsReadOnly());

    private static IReadOnlyList<string> LeadingOperators(Position p) => LeadingOperatorProbe.Value[p.Name];

    private static IReadOnlyList<string> Compositions(Position p) => CompositionProbe.Value[p.Name];

    private static List<string> ProbeComposition(Position p)
    {
        var leading = LeadingOperatorProbe.Value[p.Name];
        if (leading.Count == 0) return [];
        var head = leading[0];

        // A composition joins TWO leading comparisons. Both halves must still
        // synthesize a left operand, so an operator that merely ended the item
        // (a comma) is not one.
        return SpellingProbe.Value.Where(op =>
        {
            var filled = $"{head} 9 {op} {head} 3";
            return SynthesizesALeftOperand(p.Variants[0].Template, filled, head)
                && Parse(Fill(p.Variants[0].Template, filled).Source) is { } module
                && FormatterCorpus.Walk(module).OfType<BinaryExpr>()
                    .Any(b => string.Equals(b.Operator, op, StringComparison.Ordinal));
        }).OrderBy(op => op, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// True when the parse holds a comparison with <paramref name="op"/> whose
    /// LEFT operand starts at or after the operator itself. No written operand
    /// can do that: the operator is the hole's first character, so the parser
    /// synthesized that side. The criterion reads spans only, so it does not
    /// ask the class this grid measures.
    /// </summary>
    private static bool SynthesizesALeftOperand(string template, string filled, string op)
    {
        var (source, line, column) = Fill(template, filled);
        if (Parse(source) is not { } module) return false;

        return FormatterCorpus.Walk(module).OfType<BinaryExpr>().Any(b =>
            string.Equals(b.Operator, op, StringComparison.Ordinal)
            && b.Left.Location.Line == line
            && b.Left.Location.Column >= column);
    }

    /// <summary>
    /// The operator axis, pinned per position. A relational operator that stops
    /// reaching a position, or an operator that starts reaching one, fails
    /// here. Without this the axis could silently shrink to nothing and every
    /// cell below would still pass.
    /// </summary>
    [Fact]
    public void TheOperatorAxis_ComesFromTheParser()
    {
        Assert.Equal(
            new[] { "<", "<=", ">", ">=" },
            LeadingOperators(Positions[0]).ToArray());
        Assert.Equal(
            new[] { "<", "<=", ">", ">=" },
            LeadingOperators(Positions[1]).ToArray());
        Assert.Equal(
            new[] { "<", "<=", ">", ">=" },
            LeadingOperators(Positions[2]).ToArray());

        // The colon form adds equality: ParseOneFieldComparison reads its
        // operator with IsPatternComparisonOp, not with IsRelationalOperator.
        Assert.Equal(
            new[] { "!=", "<", "<=", "==", ">", ">=" },
            LeadingOperators(Positions[3]).ToArray());
        Assert.Equal(
            new[] { "!=", "<", "<=", "==", ">", ">=" },
            LeadingOperators(Positions[4]).ToArray());
    }

    /// <summary>
    /// The composition axis, pinned per position. A colon-bound expectation
    /// folds a CHAIN, which the parser reads with two connectors only. A
    /// comparison pattern is an ATOM, so every binary operator composes with
    /// one and there is no chain there at all.
    /// </summary>
    [Fact]
    public void TheCompositionAxis_ComesFromTheParser()
    {
        var everyBinary = new[] { "!=", "&&", "*", "+", "-", "/", "<", "<=", "==", ">", ">=", "||" };
        Assert.Equal(everyBinary, Compositions(Positions[0]).ToArray());
        Assert.Equal(everyBinary, Compositions(Positions[1]).ToArray());
        Assert.Equal(everyBinary, Compositions(Positions[2]).ToArray());

        Assert.Equal(new[] { "&&", "||" }, Compositions(Positions[3]).ToArray());
        Assert.Equal(new[] { "&&", "||" }, Compositions(Positions[4]).ToArray());
    }

    // -------------------------------------------------------------------------
    // The tail axis: the discriminator the inverse turns on
    // -------------------------------------------------------------------------

    /// <summary>
    /// Where a tail's own chain roots, against the path an enclosing nested
    /// block binds. <c>ComparisonPatterns.Flatten</c> splits that block's fold
    /// on exactly two questions — does the tail start with the block path, and
    /// does it reach past it — so both answers of both are a cell of this axis.
    /// </summary>
    private enum TailRoot
    {
        /// <summary>The tail opens with no comparison, so it roots nowhere.</summary>
        None,

        /// <summary>Under the block and deeper: the fold starts a new entry.</summary>
        Under,

        /// <summary>The block's own path, which reaches no deeper than it.</summary>
        AtTheBlock,

        /// <summary>Away from the block, and no deeper than it.</summary>
        Away,

        /// <summary>Away from the block, and deeper than it. Only this answer
        /// separates the segments from the segment COUNT.</summary>
        AwayAndDeeper,
    }

    /// <summary>
    /// One entry of a colon-bound chain, and the four answers that decide
    /// whether the bound field factors out of it and whether an enclosing block
    /// keeps it. <see cref="EveryTailSpelling_IsTheCrossItClaims"/> asserts each
    /// spelling really parses to the cross it names, so no cell is a fiction.
    /// </summary>
    private sealed record Tail(
        string Name, string Spelling, bool Binary, bool ComparisonOperator, bool LeftSpellsPath, TailRoot Root);

    private static Tail[] Tails(string path)
    {
        var root = path.Split('.')[0];

        Tail[] tails =
        [
            new("leading", "< 9", true, true, true, TailRoot.Under),
            new("same field", $"{path} < 9", true, true, true, TailRoot.Under),
            new("other subject", "x < 9", true, true, false, TailRoot.Away),
            new("other root", "Other.Z < 9", true, true, false, TailRoot.AwayAndDeeper),
            new("arithmetic", "x + y", true, false, false, TailRoot.None),
            new("field arithmetic", $"{path} + y", true, false, true, TailRoot.None),
            new("atom", "flag", false, false, false, TailRoot.None),
            new("nested logical", "(a || b) && c", true, false, false, TailRoot.None),
        ];

        // A tail rooted at the block's OWN path. It exists only where the bound
        // path has more than one segment; at a one-segment position it would
        // spell the same text as "same field".
        return string.Equals(root, path, StringComparison.Ordinal)
            ? tails
            : [.. tails, new("block root", $"{root} < 9", true, true, false, TailRoot.AtTheBlock)];
    }

    [Fact]
    public void EveryTailSpelling_IsTheCrossItClaims()
    {
        // Both bound positions, because the tail set is not the same at each:
        // the "block root" tail exists only where the bound path has more than
        // one segment, and only the nested position has one.
        Check(Positions.Single(p => p.Name == "colon-bound item"), v => true);
        var nested = Check(Positions.Single(p => p.Name == "nested entry"),
            v => v.Name.StartsWith("n=1 ", StringComparison.Ordinal));

        // The block axis is complete. A tail deleted here leaves an answer of
        // the block fold with no cell, and the check above holds the same tails
        // to what they really parse to, so a stale claim cannot fill the gap.
        // Only the nested position has a block, so only it crosses this axis.
        Assert.Equal(
            Enum.GetValues<TailRoot>().ToHashSet(),
            nested);

        // The ARITY, so that deleting a value and its tail together cannot go
        // green. The fold asks two questions of two answers each, and a tail
        // that roots nowhere is the fifth cell.
        Assert.Equal(2 * 2, nested.Count(r => r != TailRoot.None));
        Assert.Contains(TailRoot.None, nested);
    }

    /// <summary>The block a bound path sits in: every segment above the field
    /// itself, and empty where no block encloses the entry.</summary>
    private static string[] BlockOf(string path) => path.Split('.')[..^1];

    private static HashSet<TailRoot> Check(Position position, Func<Variant, bool> pick)
    {
        var variant = position.Variants.First(pick);
        var path = variant.BoundPath!;
        var block = BlockOf(path);
        var roots = new HashSet<TailRoot>();

        var wrong = new List<string>();
        foreach (var tail in Tails(path))
        {
            // Read the tail as the CHAIN builds it, not on its own: the parser
            // gives a tail that opens with a comparison operator the bound
            // path as its left operand, and a tail read on its own could never
            // show that.
            var node = ChainTail(variant.Template, $"> 9 && {tail.Spelling}");
            if (node is null)
            {
                wrong.Add($"{tail.Name}: `{tail.Spelling}` builds no chain tail");
                continue;
            }

            // A block is the only thing the root axis can be measured against,
            // so a position with none contributes no cell to it.
            if (block.Length > 0)
            {
                var parsed = RootOf(node, block);
                roots.Add(parsed);
                if (tail.Root != parsed)
                    wrong.Add($"{tail.Name}: claims Root={tail.Root}, roots {parsed}");
            }

            var binary = node as BinaryExpr;

            if (tail.Binary != (binary is not null))
                wrong.Add($"{tail.Name}: claims Binary={tail.Binary}, parses to {node.GetType().Name}");
            if (binary is null)
                continue;

            // The operator class comes from the PARSER's own axis for this
            // position, not from the class this grid measures.
            var isComparison = LeadingOperators(position).Contains(binary.Operator, StringComparer.Ordinal);
            if (tail.ComparisonOperator != isComparison)
                wrong.Add($"{tail.Name}: claims ComparisonOperator={tail.ComparisonOperator}, "
                    + $"operator is `{binary.Operator}`");

            var spells = string.Equals(Spell(binary.Left), path, StringComparison.Ordinal);
            if (tail.LeftSpellsPath != spells)
                wrong.Add($"{tail.Name}: claims LeftSpellsPath={tail.LeftSpellsPath}, left spells "
                    + $"`{Spell(binary.Left)}`");
        }

        Assert.True(wrong.Count == 0, position.Name + ":\n" + string.Join("\n", wrong));

        // The cross must be complete: both answers of each of the two questions
        // that apply to a binary tail, in every combination.
        var crossed = Tails(path).Where(t => t.Binary)
            .Select(t => (t.ComparisonOperator, t.LeftSpellsPath))
            .ToHashSet();
        Assert.Equal(4, crossed.Count);

        return roots;
    }

    /// <summary>
    /// Where a tail's chain roots, read off the parse. The chain root is the
    /// leftmost comparison's left operand, which every entry of that chain
    /// shares.
    /// </summary>
    private static TailRoot RootOf(AstNode tail, string[] block)
    {
        var node = tail;
        while (node is BinaryExpr { Operator: "&&" or "||" } chain)
            node = chain.Left;

        if (node is not BinaryExpr b
            || !ComparisonPatterns.IsFieldComparisonOperator(b.Operator)
            || Segments(b.Left) is not { } segments)
        {
            return TailRoot.None;
        }

        var under = segments.Length >= block.Length
            && segments.Take(block.Length).SequenceEqual(block, StringComparer.Ordinal);
        var deeper = segments.Length > block.Length;

        return (under, deeper) switch
        {
            (true, true) => TailRoot.Under,
            (true, false) => TailRoot.AtTheBlock,
            (false, true) => TailRoot.AwayAndDeeper,
            _ => TailRoot.Away,
        };
    }

    private static string[]? Segments(AstNode node) => node switch
    {
        IdentifierExpr id => [id.Name],
        QualifiedIdentifierExpr q => [.. q.Parts],
        _ => null,
    };

    /// <summary>The node the chain's last connector holds on its right — the
    /// one entry a printer must decide about.</summary>
    private static AstNode? ChainTail(string template, string filled)
    {
        var (source, _, _) = Fill(template, filled);
        if (Parse(source) is not { } module) return null;

        return FormatterCorpus.Walk(module)
            .OfType<VerifyPatternItem>()
            .Select(item => item.Predicate)
            .OfType<BinaryExpr>()
            .Where(b => b.Operator is "&&" or "||")
            .Select(b => b.Right)
            .LastOrDefault();
    }

    private static string Spell(AstNode node) => node switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr q => string.Join(".", q.Parts),
        _ => "<" + node.GetType().Name + ">",
    };

    // -------------------------------------------------------------------------
    // Cells
    // -------------------------------------------------------------------------

    private const string Head = """
        module M
        pure F(): R

        """;

    /// <summary>The module text, and the 1-based line/column the hole's first
    /// character lands on.</summary>
    private static (string Source, int Line, int Column) Fill(string template, string filled)
    {
        var body = template.StartsWith("VERIFY:", StringComparison.Ordinal)
            ? "  verify \"v\" {\n    " + template["VERIFY:".Length..] + "\n  }\n{ return o; }\n"
            : template["BODY:".Length..] + "\n";

        var source = Head + body;
        var at = source.IndexOf(Hole, StringComparison.Ordinal);
        var line = source.Take(at).Count(ch => ch == '\n') + 1;
        var column = at - (source.LastIndexOf('\n', at) + 1) + 1;
        return (source.Replace(Hole, filled, StringComparison.Ordinal), line, column);
    }

    private static ModuleDecl? Parse(string source)
    {
        var lex = Lexer.Tokenize(source);
        if (lex.Diagnostics.Count > 0) return null;
        var (module, diagnostics) = Compiler.Syntax.Parsing.Parser.ParseModule(lex.Tokens);
        return module is not null && diagnostics.Count == 0 ? module : null;
    }

    /// <summary>
    /// Every cell. A colon-bound position crosses its chain connectors with the
    /// tail axis, because that is where the field factors out. A pattern
    /// position crosses its composing operators with the two operand slots,
    /// because a comparison pattern is an atom and has no chain.
    /// <para>
    /// The nested position carries a LAYOUT axis as well. Every layout crosses
    /// every leading operator, and every layout crosses every connector and
    /// tail at the first operator the parser offers. LOGGED, so the gap is not
    /// silent: the corner where an unusual operator meets an unusual tail AND
    /// an unusual layout is not crossed. The block path a layout measures never
    /// reads the operator, and the entry chain a tail measures never reads the
    /// layout.
    /// </para>
    /// </summary>
    private static IEnumerable<(string Group, Variant Variant, string Filled)> Cells()
    {
        foreach (var position in Positions)
        {
            var operators = LeadingOperators(position);
            var compositions = Compositions(position);
            var chainOperators = position.Variants.Count == 1 ? operators : operators.Take(1).ToList();

            foreach (var variant in position.Variants)
            {
                var where = variant.Name.Length == 0
                    ? position.Name
                    : $"{position.Name} / {variant.Name}";

                foreach (var op in operators)
                    yield return ($"{where} / {op}", variant, $"{op} 9");

                foreach (var op in chainOperators)
                {
                    foreach (var composition in compositions)
                    {
                        if (variant.BoundPath is { } path)
                        {
                            foreach (var tail in Tails(path))
                            {
                                yield return (
                                    $"{where} / {op} {composition} {tail.Name}",
                                    variant,
                                    $"{op} 9 {composition} {tail.Spelling}");
                            }
                        }
                        else
                        {
                            yield return ($"{where} / {op} on the left of {composition}",
                                variant, $"{op} 9 {composition} q");
                            yield return ($"{where} / {op} on the right of {composition}",
                                variant, $"q {composition} {op} 9");
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// The gate. Each cell is formatted under each rendering, re-parsed, and
    /// compared tree to tree. The input tree is the independent side.
    /// <para>
    /// The two halves answer two different questions, and each is blind to the
    /// other's. The tree comparison ignores layout by construction, so it
    /// cannot see a blank line or an indent move. The layout rules read only
    /// the text, so they cannot see a dropped term:
    /// <c>&gt; 30.00 &amp;&amp; x + y</c> and <c>&gt; 30.00 &amp;&amp; + y</c>
    /// lay out the same and stay different programs.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryCell_ReParsesToTheSameTree_AndHoldsTheLayoutRules()
    {
        var cells = Cells().ToList();
        Assert.NotEmpty(cells);

        var rewritten = new List<(string Cell, string Detail)>();
        var mislaid = new List<(string Cell, string Detail)>();
        var threw = new List<(string Cell, string Detail)>();
        var unparsed = new List<string>();

        foreach (var (group, variant, filled) in cells)
        {
            var (source, _, _) = Fill(variant.Template, filled);
            var before = Parse(source);
            if (before is null)
            {
                // A cell the grammar refuses is a template fault, not a
                // formatter fault: every axis value came from the parser.
                unparsed.Add($"{group}: `{filled}` does not parse");
                continue;
            }

            foreach (var options in Renderings)
            {
                var at = $"`{filled}` at width {options.LineWidth}";
                string rendered;
                try
                {
                    rendered = Formatter.FormatOrThrow(source, options);
                }
                catch (Exception error) when (error is not Xunit.Sdk.XunitException)
                {
                    // Every cell is measured, so one throw does not hide the
                    // rest. A count is the evidence a single stack trace is not.
                    threw.Add((group, $"{at}: {error.GetType().Name}: {error.Message}"));
                    continue;
                }

                var after = Parse(rendered);
                if (after is null)
                {
                    rewritten.Add((group, $"{at} prints text no parse reads back:\n{rendered}"));
                    continue;
                }

                if (!string.Equals(Dump(before), Dump(after), StringComparison.Ordinal))
                    rewritten.Add((group, $"{at} prints a DIFFERENT program:\n{rendered}"));

                try
                {
                    foreach (var fault in FormatterLayoutInvariants.Faults(rendered, options))
                        mislaid.Add((group, $"{at}: {fault}"));
                }
                catch (Exception error) when (error is not Xunit.Sdk.XunitException)
                {
                    threw.Add((group, $"{at}: {error.GetType().Name}: {error.Message}"));
                }
            }
        }

        Assert.True(unparsed.Count == 0, string.Join("\n", unparsed));
        Report("threw", threw, cells.Count);
        Report("changed the program", rewritten, cells.Count);
        Report("broke a layout rule", mislaid, cells.Count);
    }

    /// <summary>The failing CELLS, not the failing renders: a cell is measured
    /// under every one of <see cref="Renderings"/>.</summary>
    private static void Report(string what, List<(string Cell, string Detail)> faults, int cells)
    {
        var failing = faults.Select(f => f.Cell).Distinct(StringComparer.Ordinal).Count();
        Assert.True(faults.Count == 0,
            $"The formatter {what} in {failing} of {cells} cell(s):\n"
            + string.Join("\n", faults.Select(f => $"{f.Cell}: {f.Detail}")));
    }

    /// <summary>
    /// A tree, without the trailing-comma flags. Those record whether the
    /// SOURCE ended a block in a comma; the printer legitimately adds one to a
    /// block it breaks. Spans are excluded because a reflow moves every one.
    /// </summary>
    private static string Dump(ModuleDecl module) =>
        string.Join('\n', AstDump.Render(module, includeSpans: false)
            .Split('\n')
            .Where(line => !TrailingCommaFlag().IsMatch(line)));

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*\w*TrailingComma: (true|false)$")]
    private static partial System.Text.RegularExpressions.Regex TrailingCommaFlag();
}
