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
/// <c>Prec</c> is still a decision site. The call target held no decision at
/// all. No axis derived from <c>Prec</c> can ask for one.
/// </para>
/// <para>
/// Each shape crosses each position, its own positions included. A shape thus
/// nests inside ITSELF. That crossing catches a production that does not nest,
/// such as unary and <c>with</c>.
/// </para>
/// <para>
/// Each cell asserts three independent properties. None restates the precedence
/// table, and none stores text:
/// <list type="number">
///   <item>the render re-parses to the SAME TREE as its source, so a needed
///   parenthesis cannot be DROPPED. <c>a * (1 - b)</c> and <c>a * 1 - b</c>
///   stay different programs.</item>
///   <item>every parenthesis pair the render holds is REQUIRED: removing it
///   changes the tree or stops the parse. The first property is blind to a
///   parenthesis the printer ADDS and does not need.</item>
///   <item>the render writes no two spaces in a row, which is the token
///   spacing a tree comparison cannot see.</item>
/// </list>
/// </para>
/// </summary>
public class FormatterPrecedenceGridTests
{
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

    private static readonly Lazy<IReadOnlyList<string>> PrintedKindProbe =
        new(() => ProbePrintedKinds().AsReadOnly());

    private static readonly Lazy<IReadOnlyList<string>> AtomProbe =
        new(() => ProbeAtomSpellings().AsReadOnly());

    private static IReadOnlyDictionary<string, TokenKind> SingleTokenSpellings() => SpellingProbe.Value;

    private static IReadOnlyList<string> BinaryOperators() => OperatorProbe.Value;

    private static IReadOnlyList<string> ExpressionKinds() => ExpressionKindProbe.Value;

    private static IReadOnlyList<string> PrintedKinds() => PrintedKindProbe.Value;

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
    /// visible. A new one fails here.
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
    /// leaf fails here. Without this the atom axis could silently shrink to
    /// nothing.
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
    /// Every AST kind the formatter PRINTS, not only the kinds the expression
    /// switch prints. <c>DocBuilder</c> has four additional printers.
    /// <c>BuildStatement</c>, <c>BuildMatchArm</c>, <c>BuildTableRow</c>,
    /// <c>BuildPattern</c> and <c>BuildIndexedFieldAssignment</c> render kinds
    /// that never reach the expression switch. The marker probe reads those
    /// kinds as UNPRINTED, and their slots then went undemanded.
    /// <para>
    /// The set closes over the corpus. Each printed kind's slots are read for
    /// the CONCRETE types the corpus puts there, and those types join the set.
    /// A slot the grammar fixes is not followed, so a type reference does not
    /// pull the type system in.
    /// </para>
    /// </summary>
    private static List<string> ProbePrintedKinds()
    {
        var specimens = FormatterCorpus.NodesByKind();
        var printed = new HashSet<string>(ExpressionKinds(), StringComparer.Ordinal);

        var occupants = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var specimen in specimens.Values.SelectMany(FormatterCorpus.Walk))
        {
            var type = specimen.GetType();
            foreach (var slot in AstNodeSlots(type))
            {
                if (SlotsTheGrammarFixes.ContainsKey($"{type.Name}.{slot}"))
                    continue;
                foreach (var child in SubtreesOf(specimen, type, slot))
                {
                    if (!occupants.TryGetValue(type.Name, out var found))
                        occupants[type.Name] = found = new HashSet<string>(StringComparer.Ordinal);
                    found.Add(child.GetType().Name);
                }
            }
        }

        var pending = new Queue<string>(printed);
        while (pending.Count > 0)
        {
            if (!occupants.TryGetValue(pending.Dequeue(), out var children))
                continue;
            foreach (var child in children.Where(printed.Add))
                pending.Enqueue(child);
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
                nameof(BinaryExpr), nameof(BindingPattern), nameof(CallExpr), nameof(ConstructExpr),
                nameof(FieldAssignment), nameof(IdentifierExpr), nameof(IfExpr), nameof(IndexExpr),
                nameof(IndexedFieldAssignment), nameof(ItExpr), nameof(LambdaExpr), nameof(ListExpr),
                nameof(LiteralExpr), nameof(MatchExpr), nameof(MemberAccessExpr), nameof(NoneExpr),
                nameof(QualifiedIdentifierExpr), nameof(RoundedExpr), nameof(SomeExpr),
                nameof(TableExpr), nameof(TypeCasePattern), nameof(UnaryExpr), nameof(WithExpr),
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
                nameof(BinaryExpr), nameof(LambdaExpr), nameof(RoundedExpr),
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

            [nameof(RoundedExpr)] = new(
                ["a rounded HalfUp to 2", "a / b rounded HalfUp by 0.05"],
                [new Position("rounded operand", $"{Hole} rounded HalfUp to 2")]),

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
                    new Position("match arm pattern", $"match s {{ {Hole} => 1 }}"),
                    new Position("match arm guard", $"match s {{ _ when {Hole} => 1 }}"),
                    new Position("match arm body", $"match s {{ _ => {Hole} }}"),
                    new Position("match arm return", $"match s {{ _ => {{ return {Hole}; }} }}"),
                    new Position("match arm let", $"match s {{ _ => {{ let x = {Hole}; x; }} }}"),
                    new Position("match arm emit", $"match s {{ _ => {{ emit {Hole}; }} }}"),
                    new Position("match arm reject", $"match s {{ _ => {{ reject {Hole}; }} }}"),
                    new Position("match arm if condition", $"match s {{ _ => {{ if ({Hole}) {{ 1; }} 2; }} }}"),
                    new Position("match arm if then", $"match s {{ _ => {{ if (c) {{ {Hole}; }} 2; }} }}"),
                    new Position("match arm if else",
                        $"match s {{ _ => {{ if (c) {{ 1; }} else {{ {Hole}; }} 2; }} }}"),
                    // BuildPattern prints a leading-operator pattern without its
                    // synthetic `_`, and ParseComparisonPattern reads the operand
                    // as a postfix chain over ParsePrimaryAtom's atoms — tighter
                    // than ParseExpr, and named by no slot: the operand is a
                    // BinaryExpr.Right like any other. This grid's shapes are
                    // single-level, so ComparisonPatternOperandTests carries the
                    // head-kind and chain-kind cross.
                    new Position("comparison pattern operand", $"match s {{ >= {Hole} => 1 }}"),
                ]),

            [nameof(TableExpr)] = new(
                ["table (p) { (_) => 1 }"],
                [
                    new Position("table row pattern", $"table (p) {{ ({Hole}) => 1 }}"),
                    new Position("table row result", $"table (p) {{ (_) => {Hole} }}"),
                ]),

            [nameof(LambdaExpr)] = new(
                ["x => x"],
                [new Position("lambda body", $"f(x => {Hole})")]),

            // The D16 arm patterns (#1241): a case that binds, and a type case
            // with type arguments. Neither is an expression.
            [nameof(BindingPattern)] = new(
                ["Red c"],
                [new Position("binding case", $"match s {{ {Hole} c => 1 }}")]),

            [nameof(TypeCasePattern)] = new(["List<Integer>"], []),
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
            [nameof(BindingPattern)] = (
                "a case that binds is an arm pattern (#1241, D16): the parser reads one at the top of a "
                + "match arm or a table cell only",
                ["match arm pattern", "table row pattern"]),
            [nameof(TypeCasePattern)] = (
                "a type case with type arguments is an arm pattern (#1241, D8b), alone or before the "
                + "name it binds",
                ["match arm pattern", "table row pattern", "binding case"]),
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
            ["binding case"] = (
                "a name binds after a case only: a PascalCase or qualified name, `Some`, `None`, a type "
                + "case, or one with a payload (#1241, D16)",
                [nameof(QualifiedIdentifierExpr), nameof(ConstructExpr), nameof(SomeExpr), nameof(NoneExpr),
                    nameof(TypeCasePattern)]),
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
            ["QualifiedIdentifierExpr.HeadTypeArguments"] = "the type arguments of a generic union's "
                + "variant (`Box<Integer>.Empty`); the parser reads types there and nothing else",
            ["TypeCasePattern.Type"] = "a type case's type is a type reference; the parser reads types "
                + "there and nothing else (#1241, D8b)",
            ["TypeRef.TypeArgs"] = "a type argument is a type reference; the parser reads types there "
                + "and nothing else",
            ["RoundedExpr.Increment"] = "the parser reads a positive numeric literal after `by`, "
                + "and rejects every other form at the token",
            ["ConstructExpr.Type"] = "a constructor names a TYPE, which the parser reads with "
                + "ParseTypeRef; no expression production reads that slot",
            ["LetStatement.TypeAnnotation"] = "a `let` annotation names a TYPE, which the parser reads "
                + "with ParseTypeRef; no expression production reads that slot",
            ["FieldAssignment.Key"] = "a map entry's key is read only when the token IS a literal "
                + "(Parser.IsMapEntryKey), and the key is then parsed at the ATOM level, so the slot "
                + "holds a LiteralExpr and nothing lower-precedence; a literal never needs parentheses",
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
            + "position for each slot the kind holds an expression in.");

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
    /// Every shape must cross every position. That is the grid. One of the two
    /// records must say why the grammar refuses a crossing. Both records are
    /// asserted in both directions. A crossing that starts working, or stops
    /// working, thus fails here rather than leaving a hole.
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
    /// uncovered until the grid names it. The position list cannot silently lose
    /// one either. The call target was missing from both the printer and this
    /// grid.
    /// </summary>
    [Fact]
    public void EveryShape_OffersAPositionForEachSlotThatHoldsAnExpression()
    {
        var reached = Nestings().Select(n => $"{n.Host}.{n.Slot}").ToHashSet(StringComparer.Ordinal);
        var uncrossed = new List<string>();
        var stale = new List<string>();

        foreach (var shape in PrintedKinds())
        {
            foreach (var slot in AstNodeSlots(AstTypeNamed(shape)))
            {
                var qualified = $"{shape}.{slot}";
                if (SlotsTheGrammarFixes.TryGetValue(qualified, out var reason))
                {
                    if (reached.Contains(qualified))
                        stale.Add($"{qualified} is excused because {reason}, and a cell now nests one there");
                    continue;
                }

                if (!reached.Contains(qualified))
                    uncrossed.Add(qualified);
            }
        }

        Assert.True(stale.Count == 0, string.Join("\n", stale) + "\nRemove the entry.");
        Assert.True(uncrossed.Count == 0,
            "No cell nests a shape in " + string.Join(", ", uncrossed)
            + ". Nothing the printer does with those slots is crossed. Add the position, or excuse the "
            + "slot in " + nameof(SlotsTheGrammarFixes) + " with the reason the grammar fixes what it holds.");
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
            // nest inside itself. Both records are asserted in both directions.
            // A field assignment holds an expression, never another field
            // assignment.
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

    /// <summary>
    /// The gate. Three properties over every cell, and no stored text.
    /// <list type="number">
    ///   <item>the render re-parses to the SAME TREE. A parenthesis the printer
    ///   DROPS and the grammar needs moves the tree.</item>
    ///   <item>every parenthesis pair the render holds is REQUIRED. A pair is
    ///   required when removing it changes the tree or stops the parse. A
    ///   parenthesis the printer ADDS and does not need leaves the tree alone,
    ///   so the first property is blind to it.</item>
    ///   <item>the render holds no two spaces in a row. Token spacing moves no
    ///   tree and needs no parenthesis, so the other two are blind to it.</item>
    /// </list>
    /// The first two bound the printer on both sides.
    /// </summary>
    [Fact]
    public void EveryCell_ReParsesToTheSameTree_AndKeepsOnlyTheParenthesesItNeeds()
    {
        Assert.NotEmpty(BinaryOperators());
        Assert.NotEmpty(ExpressionKinds());
        Assert.NotEmpty(AtomSpellings());

        var rewritten = new List<string>();
        var removable = new List<(string Cell, string Detail)>();
        var spaced = new List<string>();
        var cells = 0;

        foreach (var (group, source) in Cells())
        {
            cells++;
            var parsed = TrulicParser.ParseExpression(source);

            // A cell whose text the expression grammar stops reading early
            // renders as its first atom and re-parses to itself. That is green,
            // and asserts nothing. Every cell nests something, so a leaf root
            // means the template, not the formatter, is wrong.
            Assert.False(parsed is IdentifierExpr or LiteralExpr,
                $"Grid cell `{source}` parses to a bare {parsed.GetType().Name}: the expression grammar "
                + "did not read the whole template, so the cell would assert nothing.");

            var rendered = Formatter.FormatExpression(parsed);

            // The printer may drop a redundant parenthesis, never a
            // load-bearing one. Every cell is measured before the failure
            // reports. One run thus names every position that lost a
            // parenthesis, not only the first.
            var reparsed = ParseOrNull(rendered);
            if (reparsed is null)
            {
                rewritten.Add($"{group}: `{source}` prints text no parse reads back — `{rendered}`");
                continue;
            }

            var tree = Dump(parsed);
            if (!string.Equals(tree, Dump(reparsed), StringComparison.Ordinal))
            {
                rewritten.Add($"{group}: `{source}` prints a DIFFERENT program — `{rendered}`");
                continue;
            }

            if (DoubleSpace(rendered))
                spaced.Add($"{group}: `{source}` prints `{rendered}`");

            foreach (var pair in ParenthesisPairs(rendered))
            {
                var without = rendered.Remove(pair.Close, 1).Remove(pair.Open, 1);
                if (ParseOrNull(without) is { } same
                    && string.Equals(tree, Dump(same), StringComparison.Ordinal))
                {
                    removable.Add((group, $"`{source}` prints `{rendered}`, and `{without}` is the "
                        + "same program"));
                }
            }
        }

        Assert.True(rewritten.Count == 0,
            "The printer dropped a load-bearing parenthesis in " + rewritten.Count + " of " + cells
            + " cell(s):\n" + string.Join("\n", rewritten));

        Assert.True(spaced.Count == 0,
            "The printer writes two spaces in a row in " + spaced.Count + " of " + cells
            + " cell(s):\n" + string.Join("\n", spaced));

        RedundantParenthesisFaults(removable);
    }

    /// <summary>
    /// The redundant parentheses, held to their IDENTITY and not to their
    /// number. A total cannot see a SWAP: one printer branch stops writing a
    /// known pair, another starts writing one somewhere else, the total is
    /// unchanged, and two cells silently print differently. A redundant
    /// parenthesis moves no tree in either direction, so nothing else in this
    /// grid would notice.
    /// <para>
    /// A cell's name is the grid's own coordinate — the shape it nests and the
    /// position it nests it in — so the exempt set is written in derived terms.
    /// The count in each cell is pinned as well, so a SECOND redundant pair in
    /// an already-exempt cell is a new fault and not a free ride.
    /// </para>
    /// <para>
    /// The failure names the DIFFERENCE only. A gate that prints 92 lines on
    /// every failure is a gate nobody reads.
    /// </para>
    /// </summary>
    private static void RedundantParenthesisFaults(List<(string Cell, string Detail)> removable)
    {
        var byCell = removable
            .GroupBy(r => r.Cell, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var known = KnownRedundantCells();

        var arrived = removable
            .Where(r => !known.Contains(r.Cell))
            .Select(r => $"  arrived: {r.Cell}: {r.Detail}")
            .OrderBy(line => line, StringComparer.Ordinal);

        var gone = known
            .Where(cell => !byCell.ContainsKey(cell))
            .Select(cell => $"  gone: {cell} no longer writes one")
            .OrderBy(line => line, StringComparer.Ordinal);

        var doubled = byCell
            .Where(kv => kv.Value.Count != 1)
            .Select(kv => $"  doubled: {kv.Key} writes {kv.Value.Count}, and one is known")
            .OrderBy(line => line, StringComparer.Ordinal);

        var faults = arrived.Concat(gone).Concat(doubled).ToList();
        Assert.True(faults.Count == 0,
            "The redundant parentheses moved in " + faults.Count + " cell(s). A pair that ARRIVES is new "
            + "output nobody chose. A pair that is GONE is output a user had, removed without a "
            + "decision. Neither changes the total, and neither moves a tree.\n" + Sample(faults));
    }

    /// <summary>
    /// The first few faults, and a count of the rest. The exempt set holds 92
    /// cells, and a change that moved all of them would otherwise print 92
    /// lines. A failure nobody reads is the failure mode this gate replaced.
    /// </summary>
    private static string Sample(List<string> faults)
    {
        const int shown = 12;
        var head = string.Join("\n", faults.Take(shown));
        return faults.Count <= shown
            ? head
            : head + $"\n  … and {faults.Count - shown} more";
    }

    /// <summary>The positions whose printer arm wraps an operand for a reason
    /// other than precedence. Every name is a position the grid offers, which
    /// <see cref="EveryExemptCell_NamesACoordinateTheGridOffers"/> holds.</summary>
    private static readonly string[] WrappedOperandPositions =
    [
        "index collection",
        "left of !=", "left of &&", "left of *", "left of +", "left of -", "left of /",
        "left of <", "left of <=", "left of ==", "left of >", "left of >=", "left of ||",
        "member object",
        "operand of !", "operand of -",
        "right of !=", "right of &&", "right of *", "right of +", "right of -", "right of /",
        "right of <", "right of <=", "right of ==", "right of >", "right of >=", "right of ||",
        "rounded operand",
    ];

    /// <summary>
    /// The parenthesis pairs the printer writes today that the grammar does not
    /// need, by the cell each one lives in. They are a record and not a fix:
    /// removing one changes what users see, and this gate does not take that
    /// decision.
    /// <para>
    /// The three block-bodied shapes share one position set exactly. That is
    /// the printer's <c>IsBlockBodied</c> clause, which wraps an operand
    /// whatever its precedence.
    /// </para>
    /// </summary>
    private static readonly ReadOnlyDictionary<string, IReadOnlyList<string>> RedundantParentheses =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["IfExpr"] = WrappedOperandPositions,
            ["MatchExpr"] = WrappedOperandPositions,
            ["TableExpr"] = WrappedOperandPositions,
        }.AsReadOnly();

    private static HashSet<string> KnownRedundantCells() =>
        RedundantParentheses
            .SelectMany(kv => kv.Value.Select(position => $"{kv.Key} in {position}"))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The exempt set names cells, so a shape or a position that leaves the
    /// grid must not leave a name behind. A stale name would exempt a cell that
    /// no longer exists, and hide the pair that replaced it.
    /// </summary>
    [Fact]
    public void EveryExemptCell_NamesACoordinateTheGridOffers()
    {
        var positions = AllPositions().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var shapes = ShapeSpellings().Keys.ToHashSet(StringComparer.Ordinal);

        var staleShapes = RedundantParentheses.Keys
            .Where(shape => !shapes.Contains(shape))
            .OrderBy(shape => shape, StringComparer.Ordinal)
            .ToArray();
        Assert.True(staleShapes.Length == 0,
            "The exempt set names " + string.Join(", ", staleShapes) + ", which the grid no longer spells.");

        var stalePositions = RedundantParentheses.Values.SelectMany(v => v)
            .Distinct(StringComparer.Ordinal)
            .Where(position => !positions.Contains(position))
            .OrderBy(position => position, StringComparer.Ordinal)
            .ToArray();
        Assert.True(stalePositions.Length == 0,
            "The exempt set names " + string.Join(", ", stalePositions) + ", which the grid no longer offers.");
    }

    /// <summary>
    /// Whether <paramref name="text"/> holds two spaces in a row where one
    /// token meets the next. A tree comparison cannot see token spacing, and
    /// nothing else in this grid can. Leading indentation is not one run of
    /// this kind, and a string literal keeps its own spaces.
    /// </summary>
    private static bool DoubleSpace(string text)
    {
        foreach (var line in text.Split('\n'))
        {
            var body = line.TrimStart();
            var inString = false;
            for (var i = 0; i < body.Length; i++)
            {
                if (inString)
                {
                    if (body[i] == '\\') i++;
                    else if (body[i] == '"') inString = false;
                    continue;
                }
                if (body[i] == '"') inString = true;
                else if (body[i] == ' ' && i + 1 < body.Length && body[i + 1] == ' ') return true;
            }
        }
        return false;
    }

    /// <summary>Every parenthesis pair in <paramref name="text"/>, innermost
    /// first. A string literal holds no delimiter.</summary>
    private static List<(int Open, int Close)> ParenthesisPairs(string text)
    {
        var pairs = new List<(int, int)>();
        var open = new Stack<int>();
        var inString = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inString)
            {
                if (ch == '\\') i++;
                else if (ch == '"') inString = false;
                continue;
            }
            if (ch == '"') inString = true;
            else if (ch == '(') open.Push(i);
            else if (ch == ')' && open.Count > 0) pairs.Add((open.Pop(), i));
        }
        return pairs;
    }

    /// <summary>
    /// The cells. The operator pairs cross the operator axis with itself
    /// unparenthesized, which is the associativity half. Everything else crosses
    /// a nested expression with every position. The instance goes in the hole
    /// parenthesized. The parser drops those parentheses, so the cell's tree is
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
                    var source = Source(position.Template, instance);
                    if (source is not null)
                        yield return ($"{shape} in {position.Name}", source);
                }
            }
        }

        foreach (var atom in AtomSpellings())
        {
            foreach (var position in positions)
            {
                var source = Source(position.Template, atom);
                if (source is not null)
                    yield return ($"atom `{atom}` in {position.Name}", source);
            }
        }
    }

    // -------------------------------------------------------------------------
    // Cell construction
    // -------------------------------------------------------------------------

    /// <summary>
    /// A cell's source, and the COLUMN the instance starts at. The column
    /// separates the node the hole placed from a node that happens to look the
    /// same. A template's own <c>_</c> pattern dumps identically to an <c>_</c>
    /// in the hole.
    /// <para>
    /// Column AND dump is strictly narrower than dump alone. A wrong answer here
    /// therefore DROPS a crossing; it cannot pass one off as covered. A dropped
    /// crossing fails
    /// <see cref="EveryShapeAndPosition_Cross_OrTheGrammarSaysWhyNot"/>. An
    /// ambiguous column would need two DIFFERENT nodes with one dump at one
    /// column. A tree holds no such pair. Nodes at one column nest, so the
    /// outer one dumps the inner one too.
    /// </para>
    /// </summary>
    private sealed record Cell(string Source, int Column);

    private static readonly ConcurrentDictionary<(string Template, string Instance), Cell?> ExpressCache = new();
    private static readonly ConcurrentDictionary<string, AstNode?> ReferenceCache = new(StringComparer.Ordinal);

    /// <summary>
    /// The tightest source that puts <paramref name="instance"/> in the hole:
    /// the parenthesized instance when the grammar reads it, else the bare one.
    /// Null when neither parses to a tree that CONTAINS the instance's own tree
    /// below the root. That is a crossing the grammar cannot express, and a cell
    /// must not silently become an assertion about something else.
    /// </summary>
    private static Cell? Express(string template, string instance) =>
        ExpressCache.GetOrAdd((template, instance), key => BuildCell(key.Template, key.Instance));

    private static string? Source(string template, string instance) => Express(template, instance)?.Source;

    private static Cell? BuildCell(string template, string instance)
    {
        var wanted = Dump(ReferenceTree(instance));
        if (wanted is null)
            return null;

        var hole = template.IndexOf(Hole, StringComparison.Ordinal);
        foreach (var (text, offset) in new[] { ("(" + instance + ")", 1), (instance, 0) })
        {
            var filled = template.Replace(Hole, text, StringComparison.Ordinal);
            var column = hole + offset + 1;
            var parsed = ParseOrNull(filled);
            if (parsed is null)
                continue;
            if (PlacedNodes(parsed, column, wanted).Any())
                return new Cell(filled, column);
        }

        return null;
    }

    /// <summary>The nodes a cell's hole placed: the ones that start at the
    /// hole's column AND dump as the instance's own tree.</summary>
    private static IEnumerable<AstNode> PlacedNodes(AstNode cell, int column, string wanted) =>
        FormatterCorpus.Walk(cell)
            .Where(n => n.Location.Line == 1 && n.Location.Column == column)
            .Where(n => string.Equals(Dump(n), wanted, StringComparison.Ordinal));

    /// <summary>
    /// An instance's own tree, read out of the widest position the grammar has.
    /// A call argument reads a lambda, and everything else through
    /// <c>ParseExpr</c>. A <c>with</c> block entry reads a field assignment.
    /// Parsing the instance on its own would not do. The grammar has no lambda
    /// at the top level. <c>ParseExpression</c> would answer with the lambda's
    /// parameter name, and no error.
    /// </summary>
    private static AstNode? ReferenceTree(string instance) =>
        ReferenceCache.GetOrAdd(instance, text =>
            ParseOrNull($"f({text})") is CallExpr { Arguments.Count: 1 } call ? call.Arguments[0]
            : ParseOrNull($"a with {{ {text} }}") is WithExpr { Assignments.Count: 1 } with ? with.Assignments[0]
            : ParseOrNull($"match s {{ {text} => 1 }}") is MatchExpr { Arms.Count: 1 } match ? match.Arms[0].Pattern
            : null);

    /// <summary>
    /// A tree, without the layout flags a trailing comma sets. A <c>with</c>,
    /// constructor or list block records whether the SOURCE ended in a comma. A
    /// block the printer breaks gains one. That moves no program, so the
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
    /// sits under, and the nested kind. The slot-coverage gate and the
    /// self-nesting gate read this one pass. Neither can thus claim a crossing
    /// the cells do not make.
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
                var cell = Express(position.Template, instance);
                var reference = ReferenceTree(instance);
                var wanted = Dump(reference);
                if (cell is null || wanted is null)
                    continue;
                var tree = ParseOrNull(cell.Source);
                if (tree is null)
                    continue;

                var placed = PlacedNodes(tree, cell.Column, wanted).ToHashSet(FormatterCorpus.ReferenceComparer.Instance);
                foreach (var host in FormatterCorpus.Walk(tree))
                {
                    if (placed.Contains(host))
                        continue;
                    var type = host.GetType();
                    foreach (var slot in AstNodeSlots(type))
                    {
                        if (SubtreesOf(host, type, slot).SelectMany(FormatterCorpus.Walk).Any(placed.Contains))
                            found.Add((type.Name, slot, reference!.GetType().Name));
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

    // -------------------------------------------------------------------------
    // The printer axis
    // -------------------------------------------------------------------------

    /// <summary>
    /// The position that reaches each of the formatter's printers, or the reason
    /// no cell reaches it. A reason begins with <c>no cell:</c>; every other
    /// value must name a position this grid has.
    /// <see cref="EveryPrinter_IsNamedByAPositionOrAReason"/> holds this table to
    /// the printer surface, so a new printer fails the gate on the day it lands.
    /// <c>BuildPattern</c> had no position, and it was one of the two printers
    /// that took no parenthesis decision.
    /// <para>
    /// The limit: this is printer-level, not branch-level. A printer with two
    /// branches is named by one position, and the other branch can stay
    /// uncrossed.
    /// </para>
    /// </summary>
    private const string NoCell = "no cell: ";

    private static readonly ReadOnlyDictionary<string, string> PositionForPrinter =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["BuildExpr"] = NoCell + "it is the entry point every cell renders through",
            ["Expr"] = NoCell + "every position renders through it",
            ["ParenIf"] = NoCell + "it writes the parentheses this whole grid measures",
            ["BuildBinary"] = "left of +",
            ["BuildRounded"] = "rounded operand",
            ["BuildList"] = "list element",
            ["BuildMatch"] = "match subject",
            ["BuildMatchArm"] = "match arm body",
            ["BuildTable"] = "table row result",
            ["BuildTableRow"] = "table row pattern",
            ["BuildPattern"] = "comparison pattern operand",
            ["BindingPatternDoc"] = "binding case",
            ["BuildFieldAssignment"] = "field value",
            ["BuildIndexedFieldAssignment"] = "indexed field value",
            ["BuildStatement"] = "match arm return",
            ["BuildDeclaration"] = NoCell + "it dispatches declarations, which no expression holds",
            ["BuildTopLevelItem"] = NoCell + "it dispatches top-level items, which no expression holds",
            ["BuildForall"] = NoCell + "a `verify … forall` block is a declaration member",
            ["FieldRelative"] = NoCell + "a colon-bound comparison lives in a `verify` expectation, which "
                + "no expression holds; Snapshots/precedence-parens/bound-field-chain and the "
                + "colon-bound rows of FormatterComparisonInverseGridTests cover it",
            ["BuildNestedExpectation"] = NoCell + "a nested structural expectation lives in a `verify` "
                + "expectation, which no expression holds; the nested-entry rows of "
                + "FormatterComparisonInverseGridTests cover it",
            ["BuildNestedEntry"] = NoCell + "it prints one entry of that same block, and the same rows "
                + "cover it",
            ["BuildArmLine"] = NoCell + "it quotes one arm in a diagnostic message (TRULIC3005), and "
                + "prints its pattern, guard and body through BuildPattern and Expr, which the "
                + "match-arm cells cross; OutcomeObligationTests pin the quoted arms",
            ["BuildPatternDoc"] = NoCell + "it hands one pattern of a function's rule to BuildPattern for the "
                + "docs (#1384), and the pattern cells cross BuildPattern; DocFunctionRuleTests reads each "
                + "rule text back through the formatter",
            ["BuildArmBodyDoc"] = NoCell + "it hands one case body of a function's rule to BuildBlock or "
                + "BuildStatement for the docs (#1384), and the match-arm cells cross both; "
                + "DocFunctionRuleTests reads each rule text back through the formatter",
        }.AsReadOnly();

    /// <summary>
    /// The formatter's printers: a <c>DocBuilder</c> method that answers with a
    /// <see cref="Doc"/> and takes something the AST owns. A compiler-made
    /// closure is not one.
    /// <para>
    /// "Something the AST owns" is namespace membership, not a list of node
    /// types. A printer that takes a DECOMPOSITION rather than a node — the
    /// factored entries of a colon-bound expectation — is still deciding how a
    /// tree reads back, and a filter that asked only for an
    /// <see cref="AstNode"/> parameter let those printers out of this gate
    /// entirely.
    /// </para>
    /// </summary>
    private static List<string> Printers()
    {
        var printed = PrintedKinds().ToHashSet(StringComparer.Ordinal);
        return typeof(DocBuilder)
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Public
                        | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.ReturnType == typeof(Doc))
            .Where(m => !m.Name.Contains('<', StringComparison.Ordinal))
            .Where(m => m.GetParameters().Any(param =>
                param.ParameterType == typeof(AstNode)
                || (typeof(AstNode).IsAssignableFrom(param.ParameterType)
                    && printed.Contains(param.ParameterType.Name))
                || DecomposesAnExpression(param.ParameterType)))
            .Select(m => m.Name)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// A type that is not a node and yet carries one: the factored form of a
    /// desugared expression, which <c>ComparisonPatterns</c> hands a printer in
    /// place of the tree. A printer over one still chooses parentheses for the
    /// operand it holds, so it belongs in this gate. Keying on "carries an
    /// AstNode" rather than on the record names means the next decomposition is
    /// caught on the day it lands.
    /// </summary>
    private static bool DecomposesAnExpression(Type type)
    {
        var element = type.IsGenericType && type.GetGenericArguments().Length == 1
            ? type.GetGenericArguments()[0]
            : type;
        element = Nullable.GetUnderlyingType(element) ?? element;
        return !typeof(AstNode).IsAssignableFrom(element) && CarriesANode(element, []);
    }

    private static bool CarriesANode(Type type, HashSet<Type> seen)
    {
        if (!seen.Add(type)) return false;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0) continue;
            var member = property.PropertyType;
            member = Nullable.GetUnderlyingType(member) ?? member;
            var element = member.IsGenericType && member.GetGenericArguments().Length == 1
                ? member.GetGenericArguments()[0]
                : member;
            element = Nullable.GetUnderlyingType(element) ?? element;
            if (typeof(AstNode).IsAssignableFrom(element)) return true;
            if (element.Assembly == typeof(AstNode).Assembly && CarriesANode(element, seen)) return true;
        }
        return false;
    }

    /// <summary>
    /// Every printer must be reached by a cell, or say why no cell reaches it.
    /// A printer no cell reaches takes its decisions unmeasured.
    /// <c>BuildPattern</c> and <c>FieldRelative</c> each printed an operand with
    /// no parenthesis decision at all.
    /// </summary>
    [Fact]
    public void EveryPrinter_IsNamedByAPositionOrAReason()
    {
        var printers = Printers();
        Assert.NotEmpty(printers);

        var unnamed = printers.Where(name => !PositionForPrinter.ContainsKey(name)).ToArray();
        Assert.True(unnamed.Length == 0,
            "The formatter prints through " + string.Join(", ", unnamed)
            + ", and no position names it. A printer no cell reaches takes its decisions unmeasured. "
            + "Name the position, or give the reason no cell can reach it.");

        var stale = PositionForPrinter.Keys.Where(name => !printers.Contains(name, StringComparer.Ordinal))
            .ToArray();
        Assert.True(stale.Length == 0,
            "The table names " + string.Join(", ", stale) + ", which is no longer a printer.");

        var names = AllPositions().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var missing = PositionForPrinter
            .Where(entry => !entry.Value.StartsWith(NoCell, StringComparison.Ordinal)
                            && !names.Contains(entry.Value))
            .Select(entry => $"{entry.Key} -> {entry.Value}")
            .ToArray();
        Assert.True(missing.Length == 0,
            "A printer names a position the grid does not have: " + string.Join(", ", missing));
    }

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
