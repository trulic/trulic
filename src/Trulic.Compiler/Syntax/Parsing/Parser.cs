using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Syntax.Parsing;

#pragma warning disable CA1064 // intentionally internal: never escapes the parser
internal sealed class ParseFailureException : Exception
#pragma warning restore CA1064
{
    public static readonly ParseFailureException Instance = new();

    private ParseFailureException()
        : base("Internal parse failure (control flow only — never user visible).")
    {
    }
}

public sealed partial class Parser
{
    /// <summary>What a line break means where the parser is: it separates two items of a braced list (the default
    /// outside a block), or it is whitespace, inside a statement and inside parentheses and brackets.</summary>
    private enum NewlineMode : byte
    {
        Separator = 0,
        Whitespace = 1,
    }

    /// <summary>Sets <see cref="_newlineMode"/> until the scope is disposed.</summary>
    private NewlineScope Newlines(NewlineMode mode)
    {
        var scope = new NewlineScope(this, _newlineMode);
        _newlineMode = mode;
        return scope;
    }

    private readonly struct NewlineScope(Parser parser, NewlineMode saved) : IDisposable
    {
        public void Dispose() => parser._newlineMode = saved;
    }

    private readonly IReadOnlyList<Token> _tokens;
    private readonly string _source;
    private readonly List<Diagnostic> _diagnostics = [];
    private int _pos;
    private int _speculationDepth;

    private int _patternContextDepth;

    private int _armPatternDepth;

    // An arm over several inputs has no guard.
    private bool _inTableRowPattern;

    private bool _canFollowWithMatchGuard;

    private NewlineMode _newlineMode = NewlineMode.Separator;

    private int[]? _matchingDelimiters;

    private int _verifyBlockDepth;

    // The token where an expected event or rejection starts: the braces of the case written there hold expectation
    // items, as an `is { … }` does. -1 outside such a value.
    private int _expectedPayloadAt = -1;

    private string? _bindingPatternRole;

    private int _lastErrorPos = -1;

    private readonly SyntaxTreeBuilder _cst;

    /// <summary>How deep a syntax tree can be. Each stage walks the tree with recursive calls, so a deeper tree could
    /// overflow the stack of a pool thread (1.4 MB), which ends the process.</summary>
    internal const int MaxTreeDepth = 256;

    private bool _nestsTooDeep;

    /// <summary>The nodes that are open around a slice which this parser reads.</summary>
    private int _outerDepth;

    /// <summary>False for the text of a mutation variant: the parser then skips the rules it applies to how code is
    /// written rather than to its grammar, such as <see cref="DiagnosticCodes.RoundedDivisionByOne"/>. A variant is
    /// code no author wrote, and it is measured as the module the edit makes.</summary>
    private readonly bool _authoringRules;

    private Parser(IReadOnlyList<Token> tokens, string source, bool authoringRules = true)
    {
        _authoringRules = authoringRules;
        _source = source ?? string.Empty;
        _tokens = tokens.Count > 0
            ? tokens
            : [new Token(TokenKind.Eof, string.Empty, 0, 0, 0, 0)];
        _cst = new SyntaxTreeBuilder(_tokens.Count);
    }

    /// <summary>Parses <paramref name="tokens"/>, lexed from <paramref name="source"/>, into its lossless
    /// concrete syntax tree and diagnostics.</summary>
    internal static (IReadOnlyList<Diagnostic> Diagnostics, GreenNode Tree) ParseModuleWithTree(
        IReadOnlyList<Token> tokens, string source) =>
        ParseModuleWithTree(tokens, source, authoringRules: true);

    /// <summary>Parses <paramref name="tokens"/>, as <see cref="ParseModuleWithTree(IReadOnlyList{Token}, string)"/>,
    /// without the authoring rules (<see cref="_authoringRules"/>): only the grammar can fail it.</summary>
    internal static (IReadOnlyList<Diagnostic> Diagnostics, GreenNode Tree) ParseModuleByGrammarWithTree(
        IReadOnlyList<Token> tokens, string source) =>
        ParseModuleWithTree(tokens, source, authoringRules: false);

    /// <summary>Parses a declaration slice without authoring rules for single-declaration CST splicing.</summary>
    internal static (IReadOnlyList<Diagnostic> Diagnostics, GreenNode Tree) ParseDeclarationsByGrammarWithTree(
        IReadOnlyList<Token> tokens, string source)
    {
        var parser = new Parser(tokens, source, authoringRules: false);
        var cst = parser._cst;
        cst.Open(SyntaxKind.SourceFile);
        try
        {
            using (parser.Node(SyntaxKind.Module))
            {
                parser.SkipNewlines();
                parser.ParseDeclarations();
            }
        }
        catch (ParseFailureException)
        {
        }
        cst.CloseTo(1);
        if (parser._pos < parser._tokens.Count - 1)
        {
            cst.Open(SyntaxKind.Error);
            while (parser._pos < parser._tokens.Count - 1)
                parser.Advance();
            cst.Close();
        }
        cst.Token(parser._tokens.Count - 1);
        cst.Close();
        return (parser._diagnostics, parser.BuildTree());
    }

    private static (IReadOnlyList<Diagnostic> Diagnostics, GreenNode Tree) ParseModuleWithTree(
        IReadOnlyList<Token> tokens, string source, bool authoringRules)
    {
        var parser = new Parser(tokens, source, authoringRules: authoringRules);
        var cst = parser._cst;
        cst.Open(SyntaxKind.SourceFile);
        try
        {
            parser.ParseModuleRoot();
        }
        catch (ParseFailureException)
        {
        }
        cst.CloseTo(1);
        if (parser._pos < parser._tokens.Count - 1)
        {
            cst.Open(SyntaxKind.Error);
            while (parser._pos < parser._tokens.Count - 1)
                parser.Advance();
            cst.Close();
        }
        cst.Token(parser._tokens.Count - 1);
        cst.Close();
        return (parser._diagnostics, parser.BuildTree());
    }

    internal static SyntaxTree ParseFragment(
        IReadOnlyList<Token> tokens, string source, Action<Parser> production)
    {
        if (tokens == null) throw new ArgumentNullException(nameof(tokens));
        var parser = new Parser(tokens, source);
        var cst = parser._cst;
        cst.Open(SyntaxKind.SourceFile);
        try
        {
            production(parser);
            ThrowIfErrors(parser);
        }
        catch (ParseFailureException)
        {
            ThrowIfErrors(parser);
            // Defensive: a failure without a recorded diagnostic.
            throw new ParseException("Parse error.", parser.Current.Line, parser.Current.Column);
        }
        cst.CloseTo(1);
        if (parser._pos < parser._tokens.Count - 1)
        {
            cst.Open(SyntaxKind.Error);
            while (parser._pos < parser._tokens.Count - 1)
                parser.Advance();
            cst.Close();
        }
        cst.Token(parser._tokens.Count - 1);
        cst.Close();
        var green = parser.BuildTree();
        ThrowIfErrors(parser);
        return new SyntaxTree(source, green, parser._diagnostics);
    }

    internal void ParseStandalonePattern()
    {
        using (Newlines(NewlineMode.Separator))
        {
            InArmPattern(() => _ = ParseExpr());
        }
    }

    private SyntaxView? ParseSliceView(
        int startPos,
        int endPos,
        Action<Parser> parse,
        int armPatternDepth = 0,
        int patternContextDepth = 0,
        string? bindingPatternRole = null)
    {
        var count = endPos - startPos;
        if (count <= 0)
            return null;

        var baseOffset = _tokens[startPos].Start;
        var endOffset = _tokens[endPos - 1].End;
        var sliceSource = endOffset >= baseOffset && endOffset <= _source.Length
            ? _source.Substring(baseOffset, endOffset - baseOffset)
            : string.Empty;
        var sliceTokens = new Token[count + 1];
        for (var i = 0; i < count; i++)
        {
            var token = _tokens[startPos + i];
            sliceTokens[i] = token with { Start = token.Start - baseOffset, End = token.End - baseOffset };
        }
        var last = _tokens[endPos - 1];
        var eofOffset = Math.Max(0, endOffset - baseOffset);
        sliceTokens[count] = new Token(
            TokenKind.Eof, string.Empty, last.EndLine, last.EndColumn, eofOffset, eofOffset);

        var sub = new Parser(sliceTokens, sliceSource, authoringRules: false)
        {
            _armPatternDepth = armPatternDepth,
            _patternContextDepth = patternContextDepth,
            _bindingPatternRole = bindingPatternRole,
            _outerDepth = _outerDepth + _cst.Depth,
        };
        sub._cst.Open(SyntaxKind.SourceFile);
        try
        {
            parse(sub);
        }
        catch (ParseFailureException)
        {
        }
        sub._cst.CloseTo(1);
        if (sub._pos < sliceTokens.Length - 1)
        {
            sub._cst.Open(SyntaxKind.Error);
            while (sub._pos < sliceTokens.Length - 1)
                sub.Advance();
            sub._cst.Close();
        }
        sub._cst.Token(sliceTokens.Length - 1);
        sub._cst.Close();
        var green = sub.BuildTree();
        var tree = new SyntaxTree(sliceSource, green, sub._diagnostics);
        foreach (var child in tree.Root.ChildNodes())
        {
            if (SyntaxView.Of(child) is { } view)
                return view;
        }
        return null;
    }

    private string SpellExprSlice(int startPos, int endPos) =>
        SyntaxSpelling.Spell(ParseSliceView(
            startPos, endPos, static p => _ = p.ParseExpr(), _armPatternDepth, _patternContextDepth));

    private string SpellTypeRefSlice(int startPos, int endPos) =>
        SyntaxSpelling.Spell(ParseSliceView(startPos, endPos, static p => _ = p.ParseTypeRefInternal()));

    private static void ThrowIfErrors(Parser parser)
    {
        var error = parser._diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error is not null)
            throw new ParseException(error.Message, error.Location.Line, error.Location.Column);
    }

    private Token Current => _tokens[_pos];

    private TokenKind Kind => _tokens[_pos].Kind;

    private SourceLocation Loc => new(Current.Line, Current.Column);

    private Token Previous => _tokens[Math.Max(0, _pos - 1)];

    private Token Peek(int offset = 1)
    {
        var index = _pos + offset;
        return index < _tokens.Count ? _tokens[index] : _tokens[_tokens.Count - 1];
    }

    private Token Advance()
    {
        var token = _tokens[_pos];
        if (_pos < _tokens.Count - 1)
        {
            _cst.Token(_pos);
            _pos++;
        }
        return token;
    }

    private Token AdvanceContextual(TokenKind contextualKind)
    {
        var token = _tokens[_pos];
        if (_pos < _tokens.Count - 1)
        {
            _cst.Token(_pos, contextualKind);
            _pos++;
        }
        return token;
    }

    private bool IsContextual(string word, int offset = 0)
    {
        var tok = offset == 0 ? Current : Peek(offset);
        return tok.Kind == TokenKind.Identifier && tok.Value == word;
    }

    private bool MatchContextual(string word, TokenKind contextualKind)
    {
        if (!IsContextual(word))
            return false;
        AdvanceContextual(contextualKind);
        return true;
    }

    private Token ExpectContextual(string word, TokenKind contextualKind, string context, string? help = null)
    {
        if (IsContextual(word))
            return AdvanceContextual(contextualKind);

        throw Error(
            $"expected {Describe(contextualKind)} {context}, found {DescribeActual(Current)}",
            Current,
            label: $"expected {Describe(contextualKind)} here",
            help: help,
            expected: [contextualKind.ToString()]);
    }

    private bool NextPastNewlinesIsContextual(string word)
    {
        var i = _pos;
        while (TokenAt(i).Kind == TokenKind.Newline)
            i++;
        var tok = TokenAt(i);
        return tok.Kind == TokenKind.Identifier && tok.Value == word;
    }

    private ParseFailureException ItCannotBeBinderError(Token at) =>
        Error(
            "`it` names the verification subject inside `verify` blocks and cannot be used as a binding name",
            at,
            label: "`it` is reserved for the subject inside `verify`",
            help: "choose another binding name inside the `verify` block; `it` always refers to the subject under test");

    /// <summary>Opens a node of the lossless tree; disposing the scope closes it, and every node opened
    /// inside it, so a parse failure unwinding through a production still leaves the tree balanced.</summary>
    private NodeScope Node(SyntaxKind kind)
    {
        ThrowIfTooDeep();
        _cst.Open(kind);
        return new NodeScope(_cst);
    }

    /// <summary><paramref name="expression"/>, or its pattern counterpart inside a match arm, a table row, or
    /// a transition's source or fact head.</summary>
    private SyntaxKind ExprOrPattern(SyntaxKind expression) =>
        _armPatternDepth == 0 ? expression : expression switch
        {
            SyntaxKind.LiteralExpression => SyntaxKind.LiteralPattern,
            SyntaxKind.NameExpression => SyntaxKind.CasePattern,
            SyntaxKind.QualifiedNameExpression => SyntaxKind.CasePattern,
            SyntaxKind.CallExpression => SyntaxKind.CasePayloadPattern,
            SyntaxKind.ConstructExpression => SyntaxKind.RecordPattern,
            SyntaxKind.BareConstructExpression => SyntaxKind.RecordPattern,
            SyntaxKind.FieldAssignment => SyntaxKind.FieldPattern,
            SyntaxKind.SomeExpression => SyntaxKind.SomePattern,
            SyntaxKind.NoneExpression => SyntaxKind.NonePattern,
            SyntaxKind.BinaryExpression => SyntaxKind.BinaryPattern,
            SyntaxKind.UnaryExpression => SyntaxKind.UnaryPattern,
            SyntaxKind.ParenthesizedExpression => SyntaxKind.ParenthesizedPattern,
            SyntaxKind.ListExpression => SyntaxKind.ListPattern,
            SyntaxKind.MemberAccessExpression => SyntaxKind.MemberAccessPattern,
            _ => expression,
        };

    private int Checkpoint() => _cst.Checkpoint();

    private void OpenAt(int checkpoint, SyntaxKind kind)
    {
        ThrowIfTooDeep();
        _cst.OpenAt(checkpoint, kind);
    }

    /// <summary>Stops the parse at a construct inside <see cref="MaxTreeDepth"/> others: recovery would open more.</summary>
    private void ThrowIfTooDeep()
    {
        if (_cst.Depth + _outerDepth < MaxTreeDepth) return;
        var at = Current;
        if (_speculationDepth == 0 && !_nestsTooDeep)
        {
            while (_pos < _tokens.Count - 1)
                Advance();
            ReportTooDeep(new SourceLocation(at.Line, at.Column), DefaultUnderlineLength(at));
        }
        throw ParseFailureException.Instance;
    }

    private void ReportTooDeep(SourceLocation location, int length)
    {
        _nestsTooDeep = true;
        _diagnostics.Add(new Diagnostic(
            DiagnosticCodes.NestsTooDeep,
            $"this code nests more than {MaxTreeDepth} levels deep",
            DiagnosticSeverity.Error,
            location)
        {
            Length = length,
            Label = "the nesting is too deep here",
            Help = "name a part with `let`, or move a part to a function; a chain of calls, operators or `else if` "
                + "nests one level for each link",
        });
    }

    /// <summary>The tree of the recorded events. A tree that is too deep becomes a flat one, which still spells the
    /// source and which every walk can read.</summary>
    private GreenNode BuildTree()
    {
        GreenNode Flat() => new SyntaxTreeBuilder().Build(_tokens, _source);
        GreenNode tree;
        try
        {
            tree = _cst.Build(_tokens, _source);
        }
        catch (InvalidOperationException)
        {
            // A recording defect must not fail the parse.
            tree = Flat();
        }
        if (tree.Depth > MaxTreeDepth && !_nestsTooDeep)
        {
            var at = TokenAtDepth(tree, MaxTreeDepth);
            ReportTooDeep(new SourceLocation(at.Line, at.Column), DefaultUnderlineLength(at));
        }
        return _nestsTooDeep ? Flat() : tree;
    }

    /// <summary>The first token of the node at <paramref name="depth"/> on the longest path of <paramref name="tree"/>.</summary>
    private Token TokenAtDepth(GreenNode tree, int depth)
    {
        var start = 0;
        for (; depth > 1; depth--)
        {
            var deepest = tree.Children.OfType<GreenNode>().OrderByDescending(child => child.Depth).First();
            start += tree.Children.TakeWhile(child => !ReferenceEquals(child, deepest)).Sum(child => child.FullWidth);
            tree = deepest;
        }
        start += tree.LeadingWidth;
        return _tokens.First(token => token.End > start || token.Kind == TokenKind.Eof);
    }

    private void CloseNode() => _cst.Close();

    private int TreeDepth => _cst.Depth;

    private (int Pos, SyntaxTreeBuilder.State Tree) Mark() => (_pos, _cst.Save());

    private void Reset((int Pos, SyntaxTreeBuilder.State Tree) mark)
    {
        _pos = mark.Pos;
        _cst.Restore(mark.Tree);
    }

    /// <summary>Runs a recovery loop's resynchronization inside an <see cref="SyntaxKind.Error"/> node, after
    /// closing the nodes the failed production left open.</summary>
    private void Recover(int depth, int before, Action synchronize)
    {
        _cst.CloseTo(depth);
        using var error = Node(SyntaxKind.Error);
        synchronize();
        if (_pos == before)
            Advance(); // guarantee progress
    }

    private readonly ref struct NodeScope(SyntaxTreeBuilder builder)
    {
        private readonly int _depth = builder.Depth;

        public void Retag(SyntaxKind kind)
        {
            if (builder.Depth == _depth)
                builder.Retag(kind);
        }

        public void Dispose() => builder.CloseTo(_depth - 1);
    }

    private bool Match(TokenKind kind)
    {
        if (Kind != kind)
            return false;
        Advance();
        return true;
    }

    private bool AllowLeadingNewlineInExpr => _newlineMode == NewlineMode.Whitespace;

    private Token PeekNonNewline() => NextNonNewlineToken(_pos);

    private bool TryAdvancePastNewlineTo(TokenKind kind)
    {
        if (Kind == kind)
            return true;
        if (AllowLeadingNewlineInExpr && Kind == TokenKind.Newline && PeekNonNewline().Kind == kind)
        {
            SkipNewlines();
            return true;
        }
        return false;
    }

    private bool TryAdvancePastNewlineTo(TokenKind a, TokenKind b)
    {
        if (Kind == a || Kind == b)
            return true;
        if (AllowLeadingNewlineInExpr && Kind == TokenKind.Newline)
        {
            var nextKind = PeekNonNewline().Kind;
            if (nextKind == a || nextKind == b)
            {
                SkipNewlines();
                return true;
            }
        }
        return false;
    }

    private bool TryAdvancePastNewlineToComparison()
    {
        if (Kind is TokenKind.LessEqual or TokenKind.GreaterEqual or TokenKind.LessThan or TokenKind.GreaterThan)
            return true;
        if (AllowLeadingNewlineInExpr && Kind == TokenKind.Newline
            && PeekNonNewline().Kind is TokenKind.LessEqual or TokenKind.GreaterEqual or TokenKind.LessThan or TokenKind.GreaterThan)
        {
            SkipNewlines();
            return true;
        }
        return false;
    }

    private bool TryAdvancePastNewlineToPostfix()
    {
        if (Kind is TokenKind.Dot or TokenKind.LBracket or TokenKind.LParen)
            return !StartsDecisions(_pos);
        if (AllowLeadingNewlineInExpr && Kind == TokenKind.Newline
            && PeekNonNewline().Kind is TokenKind.Dot or TokenKind.LBracket or TokenKind.LParen
            && !StartsDecisions(NextNonNewlineIndex(_pos)))
        {
            SkipNewlines();
            return true;
        }
        return false;
    }

    private void SkipNewlines()
    {
        while (Kind == TokenKind.Newline)
            Advance();
    }

    private void SkipNonCode()
    {
        while (Kind is TokenKind.Newline or TokenKind.DocComment)
            Advance();
    }

    private bool ConsumeMemberSep()
    {
        if (Kind == TokenKind.Comma)
        {
            Advance();
            SkipNewlines();
            return true;
        }

        if (Kind == TokenKind.Newline)
        {
            SkipNewlines();
            if (Kind == TokenKind.Comma)
            {
                Advance();
                SkipNewlines();
            }
            else if (ContinuesAnExpressionOnly(Kind))
            {
                throw ItemCannotStartHere();
            }
            return true;
        }

        return false;
    }

    /// <summary>The error for a line in an item list that starts with a token only an expression can continue with.</summary>
    private ParseFailureException ItemCannotStartHere() => Error(
        $"a line break ends the item above, so this line cannot start with `{Current.Value}`",
        Current,
        label: "an item cannot start here",
        help: $"in an item list, end the line above with `{Current.Value}`, or put the value in parentheses");

    /// <summary>A token that can continue an expression but cannot start an item of a braced list. A relational
    /// operator is absent because it starts a comparison pattern.</summary>
    private static bool ContinuesAnExpressionOnly(TokenKind kind) => kind is TokenKind.Dot or TokenKind.Question
        or TokenKind.Colon
        or TokenKind.Plus or TokenKind.Star or TokenKind.Slash or TokenKind.EqualEqual or TokenKind.NotEqual
        or TokenKind.AndAnd or TokenKind.OrOr;

    private ParseFailureException Error(
        string message,
        Token at,
        string? label = null,
        string? help = null,
        IReadOnlyList<string>? expected = null,
        string code = DiagnosticCodes.UnexpectedToken,
        SourceLocation? location = null,
        int length = 0)
    {
        if (_speculationDepth == 0 && _pos != _lastErrorPos && !_nestsTooDeep)
        {
            _lastErrorPos = _pos;
            _diagnostics.Add(new Diagnostic(
                code,
                message,
                DiagnosticSeverity.Error,
                location ?? new SourceLocation(at.Line, at.Column))
            {
                Length = length > 0 ? length : DefaultUnderlineLength(at),
                Label = label,
                Help = help,
                Expected = expected ?? Array.Empty<string>(),
                Found = at.Kind == TokenKind.Eof ? null : at.Value,
            });
        }

        return ParseFailureException.Instance;
    }

    private static int DefaultUnderlineLength(Token at)
    {
        if (at.EndLine == at.Line)
            return Math.Max(at.EndColumn - at.Column, 1);
        return 1; // multi-line token (e.g. a rationale body): a one-column caret
    }

    private Token Expect(TokenKind kind, string context, string? help = null)
    {
        if (Kind == kind)
            return Advance();

        throw Error(
            $"expected {Describe(kind)} {context}, found {DescribeActual(Current)}",
            Current,
            label: $"expected {Describe(kind)} here",
            help: help,
            expected: [kind.ToString()]);
    }

    private Token ExpectTerminator(TokenKind kind, string context, string? help = null)
    {
        if (Kind == kind)
            return Advance();

        var prev = Previous;
        var afterPrev = new SourceLocation(prev.EndLine, prev.EndColumn);

        throw Error(
            $"expected {Describe(kind)} {context}, found {DescribeActual(Current)}",
            Current,
            label: $"expected {Describe(kind)} here",
            help: help,
            expected: [kind.ToString()],
            location: afterPrev,
            length: 1);
    }

    private bool Speculate(Action production)
    {
        var mark = Mark();
        _speculationDepth++;
        try
        {
            production();
            return true;
        }
        catch (ParseFailureException)
        {
            Reset(mark);
            return false;
        }
        finally
        {
            _speculationDepth--;
        }
    }

    /// <summary>Runs <paramref name="probe"/> speculatively without recording diagnostics, and always rewinds.</summary>
    private bool Probe(Func<bool> probe)
    {
        var mark = Mark();
        _speculationDepth++;
        try
        {
            return probe();
        }
        catch (ParseFailureException)
        {
            return false;
        }
        finally
        {
            _speculationDepth--;
            Reset(mark);
        }
    }

    private void InArmPattern(Action production, bool tableRow = false)
    {
        var outer = _inTableRowPattern;
        _inTableRowPattern = tableRow;
        _armPatternDepth++;
        try
        {
            InPatternContext(production);
        }
        finally
        {
            _armPatternDepth--;
            _inTableRowPattern = outer;
        }
    }

    private T InBindingPattern<T>(string role, Func<T> production)
    {
        var outer = _bindingPatternRole;
        _bindingPatternRole = role;
        _armPatternDepth++;
        try
        {
            return production();
        }
        finally
        {
            _armPatternDepth--;
            _bindingPatternRole = outer;
        }
    }

    private void InPatternContext(Action production)
    {
        _patternContextDepth++;
        try
        {
            production();
        }
        finally
        {
            _patternContextDepth--;
        }
    }

    private T InPatternContext<T>(Func<T> production)
    {
        _patternContextDepth++;
        try
        {
            return production();
        }
        finally
        {
            _patternContextDepth--;
        }
    }

    private void InVerifyBlock(Action production)
    {
        _verifyBlockDepth++;
        try
        {
            production();
        }
        finally
        {
            _verifyBlockDepth--;
        }
    }

    private void SyncToDeclaration()
    {
        var depth = 0;
        while (Kind != TokenKind.Eof)
        {
            switch (Kind)
            {
                case TokenKind.LBrace:
                    depth++;
                    break;
                case TokenKind.RBrace:
                    depth--;
                    break;
                default:
                    if (depth <= 0 && IsDeclarationStart(Current))
                        return;
                    break;
            }
            Advance();
        }
    }

    /// <summary>Skips to the next statement of the block whose statement started at <paramref name="statementStart"/>.
    /// The braces the failed statement left open must close first, so their <c>}</c> does not end the block.</summary>
    private void SyncToStatement(int statementStart)
    {
        var depth = 0;
        for (var i = statementStart; i < _pos; i++)
        {
            if (_tokens[i].Kind == TokenKind.LBrace)
                depth++;
            else if (_tokens[i].Kind == TokenKind.RBrace && depth > 0)
                depth--;
        }
        while (Kind != TokenKind.Eof && !AtDeclarationLine)
        {
            switch (Kind)
            {
                case TokenKind.Semicolon when depth <= 0:
                    Advance();
                    return;
                case TokenKind.LBrace:
                    depth++;
                    break;
                case TokenKind.RBrace:
                    if (depth <= 0)
                        return; // let the block loop close itself
                    depth--;
                    break;
                default:
                    if (depth <= 0 && IsStatementStart(Kind))
                        return;
                    break;
            }
            Advance();
        }
    }

    private void SyncToMember()
    {
        var depth = 0;
        while (Kind != TokenKind.Eof)
        {
            switch (Kind)
            {
                case TokenKind.Newline when depth <= 0:
                case TokenKind.Comma when depth <= 0:
                    return;
                case TokenKind.LBrace:
                    depth++;
                    break;
                case TokenKind.RBrace:
                    if (depth <= 0)
                        return;
                    depth--;
                    break;
            }
            Advance();
        }
    }

    private static bool IsDeclarationStart(Token token) => token.Kind is
        TokenKind.Type or TokenKind.Trait or TokenKind.Union or TokenKind.Enum or TokenKind.Error
        or TokenKind.Entity or TokenKind.Shape or TokenKind.Pure or TokenKind.Contextual
        or TokenKind.Extern or TokenKind.Public or TokenKind.Private
        || (token.Kind == TokenKind.Identifier && token.Value is "tag" or "projection" or "const");

    /// <summary>Whether a declaration header starts a line here: a keyword that starts a declaration and nothing inside
    /// a body, followed on its line by a type name or another such keyword. Recovery inside a body stops there even
    /// when a brace is left open; elsewhere such a keyword is a word misused as a name.</summary>
    private bool AtDeclarationLine =>
        OnlyStartsADeclaration(Kind)
        && (_pos == 0 || Previous.Kind == TokenKind.Newline)
        && TokenAt(_pos + 1).Kind is var next
        && (next is TokenKind.TypeIdentifier or TokenKind.Module || OnlyStartsADeclaration(next));

    private static bool OnlyStartsADeclaration(TokenKind kind) => kind is TokenKind.Pure or TokenKind.Contextual
        or TokenKind.Extern or TokenKind.Shape or TokenKind.Entity or TokenKind.Union or TokenKind.Public or TokenKind.Private;

    private static bool IsStatementStart(TokenKind kind) => kind is
        TokenKind.Let or TokenKind.Return or TokenKind.Reject or TokenKind.Emit or TokenKind.If or TokenKind.Match;

    private static bool IsAnyName(TokenKind kind) =>
        kind is TokenKind.Identifier or TokenKind.TypeIdentifier;

    private static bool IsTypeNameStart(TokenKind kind) => kind is
        TokenKind.TypeIdentifier or TokenKind.Option or TokenKind.Result
        or TokenKind.List or TokenKind.Map;

    /// <summary>Whether <paramref name="name"/> reads as the head of a qualified name, so that a <c>.</c>
    /// after it continues the name instead of reading a member: <c>Shape.Area</c> is one name.</summary>
    internal static bool StartsAQualifiedName(string name) => FirstTokenKind(name) is { } kind && IsTypeNameStart(kind);

    /// <summary>Whether <paramref name="name"/> reads as a name: a plain name or the head of a qualified
    /// one, and not a keyword such as <c>None</c>.</summary>
    internal static bool ReadsAsAName(string name) =>
        FirstTokenKind(name) is { } kind && (kind == TokenKind.Identifier || IsTypeNameStart(kind));

    /// <summary><see cref="StartsAQualifiedName(string)"/> for a name the lexer has read as <paramref name="kind"/>.</summary>
    internal static bool StartsAQualifiedName(TokenKind kind) => IsTypeNameStart(kind);

    /// <summary><see cref="ReadsAsAName(string)"/> for a name the lexer has read as <paramref name="kind"/>.</summary>
    internal static bool ReadsAsAName(TokenKind kind) => kind == TokenKind.Identifier || IsTypeNameStart(kind);

    private static TokenKind? FirstTokenKind(string name)
    {
        var lexed = Lexer.Tokenize(name);
        return lexed.Diagnostics.Count == 0 && lexed.Tokens.Count > 0 ? lexed.Tokens[0].Kind : null;
    }

    internal static string Describe(TokenKind kind) => kind switch
    {
        TokenKind.Semicolon => "`;`",
        TokenKind.Question => "`?`",
        TokenKind.Colon => "`:`",
        TokenKind.Comma => "`,`",
        TokenKind.Dot => "`.`",
        TokenKind.LBrace => "`{`",
        TokenKind.RBrace => "`}`",
        TokenKind.LParen => "`(`",
        TokenKind.RParen => "`)`",
        TokenKind.LBracket => "`[`",
        TokenKind.RBracket => "`]`",
        TokenKind.Arrow => "`=>`",
        TokenKind.Equals => "`=`",
        TokenKind.EqualEqual => "`==`",
        TokenKind.LessThan => "`<`",
        TokenKind.GreaterThan => "`>`",
        TokenKind.At => "`@`",
        TokenKind.Identifier => "an identifier",
        TokenKind.TypeIdentifier => "a name",
        TokenKind.StringLiteral => "a string",
        TokenKind.IntegerLiteral => "an integer",
        TokenKind.DecimalLiteral => "a decimal number",
        TokenKind.Newline => "a line break",
        TokenKind.Eof => "end of file",
        TokenKind.DocComment => "a doc comment",
        TokenKind.ImplKeyword => "`impl`",
        TokenKind.RationaleText => "rationale text",
        _ => $"`{kind.ToString().ToLowerInvariant()}`",
    };

    internal static string DescribeActual(Token token) => token.Kind switch
    {
        TokenKind.Eof => "end of file",
        TokenKind.Newline => "end of line",
        TokenKind.StringLiteral => $"string \"{token.Value}\"",
        TokenKind.DocComment => "a doc comment",
        _ => $"`{token.Value}`",
    };
}
