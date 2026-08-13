using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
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
    private static string GoldenPath => Path.Combine(
        GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Formatting", "Goldens", "comparison-inverse-grid.txt");

    private const string Hole = "$C$";

    /// <summary>
    /// A place a leading-operator comparison can be written. <c>Productions</c>
    /// names the parser methods the template reaches;
    /// <see cref="ThePositionAxis_NamesEveryProductionThatSynthesizesALeftOperand"/>
    /// holds the whole table to the parser. <c>BoundPath</c> is the field a
    /// colon-bound expectation factors out, and null at a pattern position.
    /// </summary>
    /// <summary>One source shape of a position. <c>BoundPath</c> is the field
    /// the hole's expectation factors out, and null at a pattern position.</summary>
    private sealed record Variant(string Name, string Template, string? BoundPath);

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
    /// </summary>
    private static readonly ReadOnlyDictionary<string, string> ProductionsWithoutAPosition =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ParsePattern"] = "it is the public single-pattern entry point for tests and tooling; "
                + "no source position reaches it, and the formatter never prints through it",
        }.AsReadOnly();

    // -------------------------------------------------------------------------
    // The position axis, read out of the parser
    // -------------------------------------------------------------------------

    /// <summary>The two productions that build a comparison over an operand the
    /// source does not spell. Everything else folds two parsed operands.</summary>
    private static readonly string[] SynthesizingProductions =
        ["InPatternContext", "ParseFieldExpectationChain"];

    private static List<string> ProductionsThatSynthesizeALeftOperand()
    {
        var parser = typeof(Compiler.Syntax.Parsing.Parser);
        return MethodIl.DeclaredMethodsDeep(parser)
            .Where(m => MethodIl.Callees(m).Any(c =>
                SynthesizingProductions.Contains(c.Name, StringComparer.Ordinal)))
            // A lambda body lives in a generated nested type; the method a
            // reader names is the one whose source spells it.
            .Select(m => EnclosingSourceMethod(m.Name))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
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
    /// reaching a position, or an operator that starts reaching one, fails here
    /// and the failure says to regenerate the golden. Without this the axis
    /// could silently shrink to nothing and every cell below would still pass.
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
    /// One entry of a colon-bound chain, and the three answers that decide
    /// whether the bound field factors out of it.
    /// <see cref="EveryTailSpelling_IsTheCrossItClaims"/> asserts each spelling
    /// really parses to the cross it names, so no cell is a fiction.
    /// </summary>
    private sealed record Tail(string Name, string Spelling, bool Binary, bool ComparisonOperator, bool LeftSpellsPath);

    private static Tail[] Tails(string path)
    {
        var root = path.Split('.')[0];

        Tail[] tails =
        [
            new("leading", "< 9", true, true, true),
            new("same field", $"{path} < 9", true, true, true),
            new("other subject", "x < 9", true, true, false),
            // A tail whose ROOT is not the enclosing block's. A block splits its
            // fold on the segments an entry shares with it, and a one-segment
            // subject like `x` can never reach past that test on length alone.
            new("other root", "Other.Z < 9", true, true, false),
            new("arithmetic", "x + y", true, false, false),
            new("field arithmetic", $"{path} + y", true, false, true),
            new("atom", "flag", false, false, false),
            new("nested logical", "(a || b) && c", true, false, false),
        ];

        // A tail rooted at the block's OWN path — neither under it nor away from
        // it. It exists only where the bound path has more than one segment; at
        // a one-segment position it would spell the same text as "same field".
        return string.Equals(root, path, StringComparison.Ordinal)
            ? tails
            : [.. tails, new("block root", $"{root} < 9", true, true, false)];
    }

    [Fact]
    public void EveryTailSpelling_IsTheCrossItClaims()
    {
        // Both bound positions, because the tail set is not the same at each:
        // the "block root" tail exists only where the bound path has more than
        // one segment, and only the nested position has one.
        Check(Positions.Single(p => p.Name == "colon-bound item"), v => true);
        Check(Positions.Single(p => p.Name == "nested entry"),
            v => v.Name.StartsWith("n=1 ", StringComparison.Ordinal));
    }

    private static void Check(Position position, Func<Variant, bool> pick)
    {
        var variant = position.Variants.First(pick);
        var path = variant.BoundPath!;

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
    }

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
    /// The gate. Each cell is formatted, re-parsed, and compared tree to tree.
    /// The input tree is the independent side.
    /// <para>
    /// The two halves answer two different questions, and each is blind to the
    /// other's. The tree comparison ignores layout by construction, so it
    /// cannot see a blank line or an indent move. The golden pins every
    /// character of every cell's output, so it can — and it is the only side
    /// that can. It must therefore normalise NOTHING: a golden that trimmed
    /// blank lines and trailing spaces left a layout regression invisible to
    /// both halves at once.
    /// </para>
    /// <para>
    /// The golden alone would not be enough either: a person can regenerate a
    /// golden, and <c>&gt; 30.00 &amp;&amp; x + y</c> and
    /// <c>&gt; 30.00 &amp;&amp; + y</c> stay different programs. Regenerate with
    /// <c>UPDATE_GOLDENS=1</c> and read the diff.
    /// </para>
    /// </summary>
    [Fact]
    public void ComparisonInverseGrid_MatchesGolden_AndEveryCellReParsesToTheSameTree()
    {
        var cells = Cells().ToList();
        Assert.NotEmpty(cells);

        var sb = new StringBuilder();
        var rewritten = new List<string>();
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

            var rendered = Formatter.FormatOrThrow(source);
            sb.Append("# ").Append(group).Append('\n');
            sb.Append(filled).Append('\n');
            foreach (var line in Verbatim(rendered))
                sb.Append(line).Append('\n');

            var after = Parse(rendered);
            if (after is null)
            {
                rewritten.Add($"{group}: `{filled}` prints text no parse reads back:\n{rendered}");
                continue;
            }

            if (!string.Equals(Dump(before), Dump(after), StringComparison.Ordinal))
                rewritten.Add($"{group}: `{filled}` prints a DIFFERENT program:\n{rendered}");
        }

        Assert.True(unparsed.Count == 0, string.Join("\n", unparsed));

        Assert.True(rewritten.Count == 0,
            "The formatter changed the program in " + rewritten.Count + " of " + cells.Count
            + " cell(s):\n" + string.Join("\n", rewritten));

        GoldenFile.AssertMatches(GoldenPath, sb.ToString(),
            "Comparison-inverse grid drift: a leading-operator comparison prints differently.");
    }

    /// <summary>
    /// A cell's complete output, character for character. Nothing is dropped
    /// and nothing is trimmed: the tree comparison ignores layout by design, so
    /// this golden is the ONLY side that can see a layout change, and anything
    /// it normalises away is a regression neither side would report.
    /// <para>
    /// Each line is wrapped as <c>&gt; …|</c>. The wrapper is an encoding, not
    /// a normalisation — it preserves every character while keeping a trailing
    /// space off the END of a golden line, which <c>.editorconfig</c>'s
    /// repo-wide <c>trim_trailing_whitespace</c> would otherwise delete. A
    /// blank line reads as <c>&gt; |</c>, and a trailing space is visible
    /// before the bar.
    /// </para>
    /// </summary>
    private static IEnumerable<string> Verbatim(string rendered) =>
        rendered.Split('\n').Select(line => "  > " + line + "|");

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
