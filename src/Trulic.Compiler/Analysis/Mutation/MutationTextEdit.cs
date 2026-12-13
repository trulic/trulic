using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Mutation;

/// <summary>A mutation variant written as an edit of the module's text (ADR 0051): the changes to the text, and the
/// part of a declaration they edit. <see cref="Apply"/> parses the edited text and gives the original module with
/// that part taken from the new parse.</summary>
/// <remarks>The variant keeps every declaration but the edited one, and every field of that declaration but the
/// edited part, so the analysis of a variant still finds the unchanged declarations and verify blocks of the
/// original, as it does for a variant that rewrites the Ast. This graft goes when the variant is a
/// <see cref="SourceModule"/> that the build analyzes as it analyzes any module (#1651).</remarks>
internal sealed class MutationTextEdit
{
    private readonly MutationSource _source;
    private readonly IReadOnlyList<TextChange> _written;
    private readonly Lazy<Resolved> _resolved;

    /// <param name="intended">Each node the changes replace, with the node the operator means in its place: the Ast
    /// its label spells. The new parse must read so (<see cref="Apply"/>).</param>
    internal MutationTextEdit(
        MutationSource source, ModuleDecl module, AstNode declaration, MutationEditedPart part,
        IReadOnlyList<TextChange> changes, IReadOnlyList<(AstNode Target, AstNode Intended)> intended)
    {
        _source = source;
        _written = changes;
        Source = source.Source;
        Module = module;
        Declaration = declaration;
        Part = part;
        Intended = intended;
        _resolved = new Lazy<Resolved>(Resolve, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The text the changes refer to.</summary>
    public SourceModule Source { get; }

    /// <summary>The module the variant changes, as the generator read it.</summary>
    public ModuleDecl Module { get; }

    /// <summary>The declaration of <see cref="Module"/> that holds the edit.</summary>
    public AstNode Declaration { get; }

    public MutationEditedPart Part { get; }

    /// <summary>Each node the changes replace, and the node the operator means in its place.</summary>
    public IReadOnlyList<(AstNode Target, AstNode Intended)> Intended { get; }

    /// <summary>The changes the edit makes: the operator's, with a space where one would join the text beside it
    /// (<see cref="MutationSource.Separate"/>), and in parentheses where the new parse needs them to read as
    /// <see cref="Intended"/>. Worked out on the first read, as the variant's module is.</summary>
    public IReadOnlyList<TextChange> Changes => _resolved.Value.Changes;

    /// <summary>The edited text.</summary>
    public string Text => _resolved.Value.Text;

    /// <summary>The variant module. Throws when the edited text does not parse, holds no declaration where
    /// <see cref="Declaration"/> starts, or reads as another program than <see cref="Intended"/>: a variant is
    /// measured as the program its label names, or not at all.</summary>
    public ModuleDecl Apply()
    {
        var resolved = _resolved.Value;
        var grafted = Part.Graft(Declaration, resolved.Declaration, this);
        var declarations = new List<AstNode>(Module.Declarations.Count);
        foreach (var declaration in Module.Declarations)
            declarations.Add(ReferenceEquals(declaration, Declaration) ? grafted : declaration);
        return Module with { Declarations = declarations };
    }

    private sealed record Resolved(IReadOnlyList<TextChange> Changes, string Text, AstNode Declaration);

    // The operator's changes, spaced; failing that, with each change that writes a whole value in parentheses. The
    // first whose parse reads as intended is the edit.
    private Resolved Resolve()
    {
        var written = DeclarationAt(Source.Module)
            ?? throw new InvalidOperationException($"The mutated declaration of {Module.Name} is not in the parse of its text.");
        var parenthesized = _source.Parenthesized(_written);
        var candidates = parenthesized.SequenceEqual(_written) ? new[] { _written } : new[] { _written, parenthesized };
        string? first = null;
        foreach (var candidate in candidates)
        {
            var changes = _source.Separated(candidate);
            var text = TextChange.Apply(Source.Text, changes);
            var (declaration, failure) = TryParseDeclaration(text);
            failure ??= Misread(written, declaration!);
            if (failure is null)
                return new Resolved(changes, text, declaration!);
            first ??= failure;
        }
        throw new InvalidOperationException(
            $"The mutation edit of {Module.Name} at {Declaration.Location.Line}:{Declaration.Location.Column} {first}.");
    }

    // Where the new parse reads otherwise than intended, or null.
    private string? Misread(AstNode written, AstNode edited)
    {
        var counterparts = new Dictionary<AstNode, AstNode>(RejectionSites.ReferenceComparer<AstNode>.Instance);
        foreach (var (node, copy) in AstClone.Correspondence(written, edited))
            counterparts[node] = copy;
        foreach (var (target, intended) in Intended)
        {
            if (!counterparts.TryGetValue(target, out var counterpart))
                return $"loses the place of the edited {target.GetType().Name}";
            if (AstShape.Difference(intended, counterpart) is { } difference)
                return $"reads as another program: {difference}";
        }
        return null;
    }

    /// <summary>The declaration where <see cref="Declaration"/> starts, from a new parse of the edited text. Each
    /// call parses again, so two calls give two trees that share no node.</summary>
    internal AstNode ParseDeclaration()
    {
        var (declaration, failure) = TryParseDeclaration(Text);
        return declaration ?? throw new InvalidOperationException(
            $"The mutation edit of {Module.Name} at {Declaration.Location.Line}:{Declaration.Location.Column} {failure}.");
    }

    private (AstNode? Declaration, string? Failure) TryParseDeclaration(string text)
    {
        var (parsed, diagnostics) = TrulicParser.TryParseByGrammar(text);
        if (parsed is null)
            return (null, $"does not parse: {diagnostics.FirstOrDefault(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)?.Message}");
        return DeclarationAt(parsed) is { } declaration
            ? (declaration, null)
            : (null, "loses the declaration");
    }

    /// <summary>The declaration of <paramref name="module"/> of the kind of <see cref="Declaration"/> that starts
    /// where it starts.</summary>
    internal AstNode? DeclarationAt(ModuleDecl module) =>
        module.Declarations.FirstOrDefault(d =>
            d.GetType() == Declaration.GetType() && Equals(d.Location, Declaration.Location));
}

/// <summary>The part of a declaration that a text edit changes: a function's body, one of the declaration's own
/// <c>check</c> clauses, or the one node an edit of a transition writes (<see cref="Splice"/>).</summary>
internal abstract record MutationEditedPart
{
    private MutationEditedPart()
    {
    }

    /// <summary>The part of <paramref name="declaration"/> that holds <paramref name="root"/>, or null when it is
    /// not a part a text edit changes yet, such as a clause of a transition.</summary>
    public static MutationEditedPart? Of(AstNode declaration, AstNode root)
    {
        if (declaration is FunctionDecl { Body: var body } && ReferenceEquals(body, root))
            return new Body();
        var checks = declaration switch
        {
            FunctionDecl function => function.Checks,
            TypeAliasDecl alias => alias.Checks,
            ShapeDecl shape => shape.Checks,
            EntityDecl entity => entity.Checks,
            _ => null,
        };
        if (checks is null)
            return null;
        for (var i = 0; i < checks.Count; i++)
            if (ReferenceEquals(checks[i].Condition, root) || ReferenceEquals(checks[i].RejectsExpr, root))
                return new Check(i);
        return null;
    }

    /// <summary><paramref name="original"/> with this part taken from <paramref name="edited"/>, the declaration
    /// where it starts in a parse of the text of <paramref name="edit"/>.</summary>
    public abstract AstNode Graft(AstNode original, AstNode edited, MutationTextEdit edit);

    public sealed record Body : MutationEditedPart
    {
        public override AstNode Graft(AstNode original, AstNode edited, MutationTextEdit edit) =>
            ((FunctionDecl)original) with { Body = ((FunctionDecl)edited).Body, End = edited.End };
    }

    public sealed record Check(int Index) : MutationEditedPart
    {
        public override AstNode Graft(AstNode original, AstNode edited, MutationTextEdit edit) => original switch
        {
            FunctionDecl function => function with { Checks = With(function.Checks, ((FunctionDecl)edited).Checks), End = edited.End },
            TypeAliasDecl alias => alias with { Checks = With(alias.Checks, ((TypeAliasDecl)edited).Checks), End = edited.End },
            ShapeDecl shape => shape with { Checks = With(shape.Checks, ((ShapeDecl)edited).Checks), End = edited.End },
            EntityDecl entity => entity with { Checks = With(entity.Checks, ((EntityDecl)edited).Checks), End = edited.End },
            _ => throw new InvalidOperationException($"A {original.GetType().Name} has no check clauses."),
        };

        private List<CheckClause> With(IReadOnlyList<CheckClause> original, IReadOnlyList<CheckClause> edited)
        {
            if (edited.Count != original.Count)
                throw new InvalidOperationException("The mutation edit changed the number of check clauses.");
            var checks = original.ToList();
            checks[Index] = edited[Index];
            return checks;
        }
    }

    /// <summary>The written node <paramref name="Target"/>, whose text holds every change of the edit, and the copies
    /// of it that the analysis made for other arrows of a transition (<see cref="TransitionDecoration"/>). The graft
    /// finds the node at the place of <paramref name="Target"/> in the new parse, and puts it in the place of
    /// <paramref name="Target"/>, and a node from another parse in the place of each copy, so no two places share a
    /// node. Every other node of the declaration stays as the analysis left it: the arrows a decorating block takes
    /// over from its union, and the fact heads it rewrites.</summary>
    public sealed record Splice(AstNode Target, IReadOnlyList<AstNode> Copies) : MutationEditedPart
    {
        public override AstNode Graft(AstNode original, AstNode edited, MutationTextEdit edit)
        {
            var written = edit.DeclarationAt(edit.Source.Module)
                ?? throw new InvalidOperationException("The mutated declaration is not in the parse of its text.");
            var grafted = Put(original, Target, edited);
            foreach (var copy in Copies)
                grafted = Put(grafted, copy, edit.ParseDeclaration());
            return grafted;

            AstNode Put(AstNode declaration, AstNode place, AstNode parse)
            {
                var counterpart = AstClone.Correspondence(written, parse)
                    .FirstOrDefault(pair => ReferenceEquals(pair.Node, Target)).Copy
                    ?? throw new InvalidOperationException("The edited node is not in the new parse.");
                var put = AstSplice.ReplaceInDeclaration(declaration, place, counterpart);
                return ReferenceEquals(put, declaration)
                    ? throw new InvalidOperationException("The edited node is not in the mutated declaration.")
                    : put;
            }
        }
    }
}

/// <summary>The text of the module the generator mutates, and the edits of it that the operators write. A site is
/// found through the map between the Ast and the tree (<see cref="AstSyntaxMap"/>): an Ast node that the parser made
/// up has no text of its own, so an edit of it is null and the generator rewrites the Ast.</summary>
internal sealed class MutationSource
{
    private readonly Lazy<AstSyntaxMap> _map;
    private readonly Lazy<IReadOnlyList<Token>> _tokens;
    private readonly Lazy<HashSet<SourceSpan>> _values;

    public MutationSource(SourceModule source)
    {
        Source = source;
        _values = new Lazy<HashSet<SourceSpan>>(() => Values(source.Tree));
        _map = new Lazy<AstSyntaxMap>(() => AstSyntaxMap.Build(source.Module, source.Tree));
        _tokens = new Lazy<IReadOnlyList<Token>>(() => Lexer.Tokenize(source.Text).Tokens);
    }

    public SourceModule Source { get; }

    /// <summary>True when a node of <paramref name="module"/> is a node of <see cref="Source"/>'s parse: the module
    /// is that parse, or the analysis of it. A module parsed apart from the text shares no node with it, and no site
    /// of it would find its text.</summary>
    public bool Holds(ModuleDecl module)
    {
        if (module.Declarations.Count == 0)
            return true;
        foreach (var declaration in module.Declarations)
            foreach (var (node, _) in Analysis.AstClone.Correspondence(declaration, declaration))
                if (_map.Value.NodeOf(node) is not null || _map.Value.IsDesugared(node))
                    return true;
        return false;
    }

    /// <summary><paramref name="changes"/> of <see cref="Source"/>, with a space where a change would join the text
    /// beside it (<see cref="Separate"/>).</summary>
    public IReadOnlyList<TextChange> Separated(IReadOnlyList<TextChange> changes) =>
        Separate(Source.Text, _tokens.Value, changes);

    /// <summary><paramref name="changes"/> with each change that writes a whole value, in place of a value written
    /// in the text, in parentheses: the fix for a value that reads otherwise in its new place.</summary>
    public IReadOnlyList<TextChange> Parenthesized(IReadOnlyList<TextChange> changes) =>
        [.. changes.Select(change =>
            _values.Value.Contains(change.Span) && change.NewText.Trim() is { Length: > 0 } written
                && !(written.StartsWith("(", StringComparison.Ordinal) && written.EndsWith(")", StringComparison.Ordinal) && Encloses(written))
                ? change with { NewText = $"({written})" }
                : change)];

    // The spans of the values written in the text.
    private static HashSet<SourceSpan> Values(SyntaxTree tree)
    {
        var values = new HashSet<SourceSpan>();
        foreach (var node in tree.Root.DescendantNodesAndSelf())
            if (SyntaxViews.IsValue(node.Kind))
                values.Add(node.Span);
        return values;
    }

    // `(a) + (b)` starts and ends with a parenthesis that do not pair.
    private static bool Encloses(string written)
    {
        var depth = 0;
        for (var i = 0; i < written.Length; i++)
        {
            depth += written[i] == '(' ? 1 : written[i] == ')' ? -1 : 0;
            if (depth == 0 && i < written.Length - 1)
                return false;
        }
        return true;
    }

    /// <summary><paramref name="changes"/> of <paramref name="text"/>, lexed as <paramref name="tokens"/>, with a
    /// space on each side where the new text would lex into other tokens with the text beside it: <c>/</c> before
    /// <c>/* … */</c> would open a line comment, <c>&lt;</c> before <c>=</c> would read as <c>&lt;=</c>, a digit
    /// before <c>.1</c> as one number, a name before a name as one name. The edited text is lexed whole, since how a
    /// token lexes can depend on the one before it: each of its tokens must lie in the new text of a change or
    /// outside every change, the tokens outside must be the original's, in their places, and the tokens in a change
    /// must be the ones its new text lexes to alone, so a comment cannot take the new text in. A side that breaks this
    /// gets a space; if a change still joins its neighbours, every change gets a space on both sides. A space never
    /// joins two tokens.</summary>
    internal static IReadOnlyList<TextChange> Separate(string text, IReadOnlyList<Token> tokens, IReadOnlyList<TextChange> changes)
    {
        // In the order TextChange.Apply writes them: an insertion at an offset before a replacement that starts there,
        // as the `)` that closes an operand goes before the operator written right after it.
        var attempt = changes.OrderBy(change => change.Span.Start).ThenBy(change => change.Span.Length == 0 ? 0 : 1).ToList();
        for (var round = 0; round < 3; round++)
        {
            var joined = Joined(text, tokens, attempt);
            if (joined.Count == 0)
                return attempt;
            for (var k = 0; k < attempt.Count; k++)
            {
                var (left, right) = round == 0 ? (joined.Contains((k, false)), joined.Contains((k, true))) : (true, true);
                if (attempt[k].NewText.Length == 0)
                    attempt[k] = left || right ? attempt[k] with { NewText = " " } : attempt[k];
                else
                    attempt[k] = attempt[k] with { NewText = (left ? " " : "") + attempt[k].NewText + (right ? " " : "") };
            }
        }
        throw new InvalidOperationException(
            $"The mutation edit at offset {attempt[0].Span.Start} joins the tokens beside it.");
    }

    // The sides of `changes` (index, right side) where the edited text lexes into other tokens than its parts.
    private static HashSet<(int Change, bool Right)> Joined(string text, IReadOnlyList<Token> tokens, List<TextChange> changes)
    {
        var joined = new HashSet<(int, bool)>();
        // Each change's new text in the edited text, and the shift it gives the text after it.
        var spans = new List<(int Start, int End)>(changes.Count);
        var shift = 0;
        foreach (var change in changes)
        {
            spans.Add((change.Span.Start + shift, change.Span.Start + shift + change.NewText.Length));
            shift += change.NewText.Length - change.Span.Length;
        }
        int Moved(int offset)
        {
            var moved = offset;
            for (var k = 0; k < changes.Count && changes[k].Span.End <= offset; k++)
                moved += changes[k].NewText.Length - changes[k].Span.Length;
            return moved;
        }
        // The side a stray or missing token at `offset` of the edited text is put down to: the nearest change before it.
        (int, bool) SideBefore(int offset)
        {
            for (var k = spans.Count - 1; k >= 0; k--)
                if (spans[k].End <= offset)
                    return (k, true);
            return (0, false);
        }

        var expected = new Dictionary<int, Token>();
        foreach (var token in tokens)
            if (Counts(token) && !changes.Any(change => token.Start < change.Span.End && token.End > change.Span.Start
                    || change.Span.Length == 0 && token.Start < change.Span.Start && token.End > change.Span.Start))
                expected[Moved(token.Start)] = token;

        // The tokens each change's new text lexes to in the edited text.
        var own = spans.Select(_ => new List<Token>()).ToList();
        foreach (var token in Lexer.Tokenize(TextChange.Apply(text, changes)).Tokens.Where(Counts))
        {
            var inside = false;
            for (var k = 0; k < spans.Count; k++)
            {
                var (start, end) = spans[k];
                if (token.Start < start && token.End > start) joined.Add((k, false));
                if (token.Start < end && token.End > end) joined.Add((k, true));
                if (token.Start >= start && token.End <= end && end > start)
                {
                    inside = true;
                    own[k].Add(token);
                }
            }
            if (inside)
                continue;
            if (expected.TryGetValue(token.Start, out var original) && original.Kind == token.Kind && original.Value == token.Value)
                expected.Remove(token.Start);
            else
                joined.Add(SideBefore(token.Start));
        }
        // An original token that is gone: the text before it took it in, as `/` takes a comment's `/*` into `//`.
        foreach (var gone in expected.Keys)
            joined.Add(SideBefore(gone));
        // A change's new text lexes in place to the tokens it lexes to alone: a `/` before a block comment that runs
        // over a line end turns into a line comment that ends at that line end, leaving every other token in place
        // and itself gone. No side was found then, so both get a space; a later round spaces both sides anyway.
        for (var k = 0; k < changes.Count; k++)
        {
            var alone = Lexer.Tokenize(changes[k].NewText).Tokens.Where(Counts).Select(t => (t.Kind, t.Value));
            if (!own[k].Select(t => (t.Kind, t.Value)).SequenceEqual(alone)
                && !joined.Contains((k, false)) && !joined.Contains((k, true)))
            {
                joined.Add((k, false));
                joined.Add((k, true));
            }
        }
        return joined;
    }

    // A run of line ends lexes as one token, so a removed statement can merge two; a line end is not compared.
    private static bool Counts(Token token) => token.Kind is not (TokenKind.Eof or TokenKind.Newline);

    /// <summary>The node <paramref name="node"/> was written as, or null when the parser made it up or it is not a
    /// node of <see cref="Source"/>'s parse.</summary>
    public SyntaxNode? Node(AstNode node) =>
        _map.Value.IsDesugared(node) ? null : _map.Value.NodeOf(node);

    /// <summary>The node <paramref name="node"/> was written as, with the parentheses around it.</summary>
    public SyntaxNode? Written(AstNode node)
    {
        var written = Node(node);
        while (written?.Parent is { Kind: SyntaxKind.ParenthesizedExpression or SyntaxKind.ParenthesizedPattern } parent
               && parent.ChildNodes().Count() == 1)
            written = parent;
        return written;
    }

    public string Text(SyntaxElement element) => Source.Text.Substring(element.Span.Start, element.Span.Length);

    /// <summary>Writes <paramref name="text"/> in place of <paramref name="node"/>.</summary>
    public IReadOnlyList<TextChange>? Replace(AstNode node, string text) =>
        Node(node) is { } written ? [new TextChange(written.Span, text)] : null;

    /// <summary>Writes <paramref name="kept"/>, as written, in place of <paramref name="node"/>. The kept node binds
    /// at least as tightly as the node it replaces, so it needs no new parentheses.</summary>
    public IReadOnlyList<TextChange>? ReplaceWith(AstNode node, AstNode kept) =>
        Written(kept) is { } written ? Replace(node, Text(written)) : null;

    /// <summary>Writes <paramref name="name"/> for the last name of <paramref name="node"/>: the member of a member
    /// access, the last part of a dotted name, the name a call calls, or the last part of a construction's type.</summary>
    public IReadOnlyList<TextChange>? Rename(AstNode node, string name) =>
        Node(node) is { } written && LastName(written) is { } token ? [SyntaxEdits.Replace(token, name)] : null;

    /// <summary>Writes <c>!</c> before <paramref name="condition"/>.</summary>
    public IReadOnlyList<TextChange>? Negate(AstNode condition) =>
        Node(condition) is { } written ? [new TextChange(written.Span, "!" + Postfix(written))] : null;

    /// <summary>The text of <paramref name="node"/> where a prefix operator, or with <paramref name="member"/> a
    /// <c>.Member</c>, binds to it: in parentheses unless it binds as tightly as a call. A dotted name or a number takes
    /// a <c>.Member</c> into itself, so it needs them there too.</summary>
    public string Postfix(SyntaxNode node, bool member = false) =>
        node.Kind is SyntaxKind.NameExpression or SyntaxKind.MemberAccessExpression or SyntaxKind.CallExpression
            or SyntaxKind.IndexExpression or SyntaxKind.ParenthesizedExpression or SyntaxKind.ItExpression
            or SyntaxKind.ListExpression or SyntaxKind.SomeExpression
        || !member && node.Kind is SyntaxKind.QualifiedNameExpression or SyntaxKind.LiteralExpression
            ? Text(node)
            : $"({Text(node)})";

    /// <summary>The text of <paramref name="node"/> as an operand of an operator of <paramref name="precedence"/>: in
    /// parentheses when it is a bare operation that binds no more tightly.</summary>
    public string Operand(SyntaxNode node, int precedence) =>
        node.Kind == SyntaxKind.BinaryExpression && new BinaryExpressionSyntax(node).Operator is { } op
            && Precedence(op) <= precedence
            ? $"({Text(node)})"
            : Text(node);

    /// <summary>The edit that writes <paramref name="replacement"/> for the operator of <paramref name="binary"/>,
    /// or null when the operator is not a token of the text, as in a literal pattern the parser lowers to `==`. When
    /// the new operator binds more or less tightly than the old one, the edit adds the parentheses that keep the
    /// operands and the operation where they were.</summary>
    public IReadOnlyList<TextChange>? BinaryOperator(BinaryExpr binary, string replacement)
    {
        // A comparison in a table cell, `>= 100.00`, compares the column with the value after the operator.
        if (Node(binary) is { Kind: SyntaxKind.ComparisonPattern } pattern)
            return new ComparisonPatternSyntax(pattern).OperatorToken is { } compared
                && compared.Text == binary.Operator && replacement is "<" or "<=" or ">" or ">="
                    ? [SyntaxEdits.Replace(compared, replacement)]
                    : null;
        if (Node(binary) is not { Kind: SyntaxKind.BinaryExpression } node
            || new BinaryExpressionSyntax(node).OperatorToken is not { } token
            || token.Text != binary.Operator)
            return null;
        var changes = new List<TextChange> { SyntaxEdits.Replace(token, replacement) };
        var before = Precedence(binary.Operator);
        var after = Precedence(replacement);
        if (before == after)
            return changes;

        var operands = node.ChildNodes().Where(child => SyntaxViews.IsValue(child.Kind)).ToList();
        if (operands.Count != 2)
            return null;
        if (Regroups(operands[0], after, right: false))
            Parenthesize(operands[0]);
        if (Regroups(operands[1], after, right: true))
            Parenthesize(operands[1]);
        if (node.Parent?.Kind is SyntaxKind.BinaryExpression or SyntaxKind.RoundedExpression)
            Parenthesize(node);
        return changes;

        void Parenthesize(SyntaxNode wrapped)
        {
            changes.Add(TextChange.Insert(wrapped.Span.Start, "("));
            changes.Add(TextChange.Insert(wrapped.Span.End, ")"));
        }
    }

    /// <summary>The edit that writes <paramref name="mode"/> for the rounding mode of <paramref name="rounded"/>.</summary>
    public IReadOnlyList<TextChange>? RoundingMode(RoundedExpr rounded, string mode) =>
        Node(rounded) is { Kind: SyntaxKind.RoundedExpression } node
        && new RoundedExpressionSyntax(node).RoundingModeToken is { } token
        && token.Text == rounded.RoundingMode
            ? [SyntaxEdits.Replace(token, mode)]
            : null;

    /// <summary>The edit that writes <paramref name="places"/> for the places after <c>to</c> of
    /// <paramref name="rounded"/>.</summary>
    public IReadOnlyList<TextChange>? RoundingPlaces(RoundedExpr rounded, long places) =>
        Node(rounded) is { Kind: SyntaxKind.RoundedExpression } node
        && node.ChildToken(TokenKind.To) is { } to && to.NextToken() is { Kind: TokenKind.IntegerLiteral } token
            ? [SyntaxEdits.Replace(token, places.ToString(System.Globalization.CultureInfo.InvariantCulture))]
            : null;

    /// <summary>The edit that removes the statement <paramref name="statement"/> from <paramref name="block"/>. The
    /// block of an <c>else if</c> is the inner <c>if</c> alone, so removing that leaves <c>else { }</c>.</summary>
    public IReadOnlyList<TextChange>? Remove(AstNode block, AstNode statement) =>
        Node(statement) is { } written
            ? [new TextChange(written.Span, _map.Value.IsDesugared(block) ? "{ }" : "")]
            : null;

    /// <summary>The edit that removes the guard clause of <paramref name="arm"/> with the space before it.</summary>
    public IReadOnlyList<TextChange>? RemoveGuard(AstNode arm) =>
        Node(arm)?.ChildNode(SyntaxKind.GuardClause) is { } guard
        && guard.FirstToken()?.PreviousToken() is { } before
            ? [new TextChange(new SourceSpan(before.Span.End, guard.Span.End - before.Span.End), "")]
            : null;

    /// <summary>The edit that writes <paramref name="first"/> and <paramref name="second"/>, as written, each in the
    /// other's place. With <paramref name="firstIsReceiver"/>, the second goes to the place of the receiver of a member
    /// access (<see cref="Receiver"/>); <paramref name="plainName"/> says it is the name of a parameter or local.</summary>
    public IReadOnlyList<TextChange>? Swap(AstNode first, AstNode second, bool firstIsReceiver = false, bool plainName = false)
    {
        if (Written(first) is not { } a || Written(second) is not { } b || a.Span.End > b.Span.Start)
            return null;
        return [new TextChange(a.Span, firstIsReceiver ? Receiver(b, plainName) : Text(b)), new TextChange(b.Span, Text(a))];
    }

    /// <summary>The text of <paramref name="node"/> moved to the place of a receiver, before a <c>.Member</c>: in
    /// parentheses unless it is a member access, a call, an index or already in parentheses, or, with
    /// <paramref name="plainName"/>, the name of a parameter or local. Any other name may read as the head of a
    /// dotted name there: <c>Ready.Choose(a)</c> calls <c>Choose</c> of <c>Ready</c>, where <c>(Ready).Choose(a)</c>
    /// calls it on the case. A dotted name, a number, a unary or a binary operation would take the member into
    /// itself.</summary>
    public string Receiver(SyntaxNode node, bool plainName) =>
        node.Kind is SyntaxKind.MemberAccessExpression or SyntaxKind.CallExpression or SyntaxKind.IndexExpression
            or SyntaxKind.ParenthesizedExpression
        || plainName && node.Kind == SyntaxKind.NameExpression
            ? Text(node)
            : $"({Text(node)})";

    private static SyntaxToken? LastName(SyntaxNode node) => node.Kind switch
    {
        SyntaxKind.NameExpression => new NameExpressionSyntax(node).NameToken,
        SyntaxKind.QualifiedNameExpression => new QualifiedNameExpressionSyntax(node).PartTokens is { Count: > 0 } parts ? parts[parts.Count - 1] : null,
        SyntaxKind.MemberAccessExpression => new MemberAccessExpressionSyntax(node).MemberToken,
        SyntaxKind.CallExpression => new CallExpressionSyntax(node).Target is { } target ? LastName(target.Node) : null,
        SyntaxKind.ConstructExpression => node.ChildNode(SyntaxKind.TypeReference) is { } type
            ? type.Children.TakeWhile(c => c is not SyntaxNode { Kind: SyntaxKind.TypeArgumentList })
                .SelectMany(c => c is SyntaxNode n ? n.DescendantTokens() : [(SyntaxToken)c])
                .LastOrDefault(t => t.Kind != TokenKind.Dot)
            : null,
        _ => null,
    };

    // An operand regroups under the new operator when it is a bare operation that binds no more tightly: on the
    // left the parser groups equal operators to the left, so only a looser one regroups there.
    private static bool Regroups(SyntaxNode operand, int precedence, bool right) =>
        operand.Kind == SyntaxKind.BinaryExpression
        && new BinaryExpressionSyntax(operand).Operator is { } op
        && (right ? Precedence(op) <= precedence : Precedence(op) < precedence);

    /// <summary>How tightly the parser binds a binary operator: a higher number binds more tightly.</summary>
    internal static int Precedence(string op) => op switch
    {
        "||" => 1,
        "&&" => 2,
        "==" or "!=" => 3,
        "<" or "<=" or ">" or ">=" => 4,
        "+" or "-" => 5,
        "*" or "/" => 6,
        _ => throw new ArgumentOutOfRangeException(nameof(op), op, "not a binary operator"),
    };
}
