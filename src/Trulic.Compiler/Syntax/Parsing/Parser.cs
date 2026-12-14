using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Tree;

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
    private readonly IReadOnlyList<Token> _tokens;
    private readonly List<Diagnostic> _diagnostics = [];
    private int _pos;
    private int _speculationDepth;

    private int _patternContextDepth;

    private int _armPatternDepth;

    private string? _bindingPatternRole;

    private int _lastErrorPos = -1;

    /// <summary>Records the lossless tree while the parser builds the AST; null when the parser has no
    /// source text to take trivia from.</summary>
    private readonly SyntaxTreeBuilder? _cst;

    /// <summary>False for the text of a mutation variant: the parser then skips the rules it applies to how code is
    /// written rather than to its grammar, such as <see cref="DiagnosticCodes.RoundedDivisionByOne"/>. A variant is
    /// code no author wrote, and it is measured as the module the edit makes.</summary>
    private readonly bool _authoringRules = true;

    private Parser(IReadOnlyList<Token> tokens, bool buildTree = false, bool authoringRules = true)
    {
        _authoringRules = authoringRules;
        _tokens = tokens.Count > 0
            ? tokens
            : [new Token(TokenKind.Eof, string.Empty, 0, 0, 0, 0)];
        if (buildTree)
            _cst = new SyntaxTreeBuilder(_tokens.Count);
    }

    public static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics) ParseModule(
        IReadOnlyList<Token> tokens)
    {
        if (tokens == null) throw new ArgumentNullException(nameof(tokens));
        var parser = new Parser(tokens);
        return (parser.ParseModuleOrNull(), parser._diagnostics);
    }

    /// <summary>The module of <paramref name="tokens"/>, as <see cref="ParseModule(IReadOnlyList{Token})"/>, but
    /// without the authoring rules (<see cref="_authoringRules"/>): only the grammar can fail it.</summary>
    internal static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics) ParseModuleByGrammar(
        IReadOnlyList<Token> tokens)
    {
        var parser = new Parser(tokens, authoringRules: false);
        return (parser.ParseModuleOrNull(), parser._diagnostics);
    }

    /// <summary>The module of <paramref name="tokens"/>, lexed from <paramref name="source"/>, with the
    /// lossless tree of the same parse.</summary>
    internal static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics, GreenNode Tree) ParseModuleWithTree(
        IReadOnlyList<Token> tokens, string source) =>
        ParseModuleWithTree(tokens, source, authoringRules: true);

    /// <summary>The module of <paramref name="tokens"/>, as <see cref="ParseModuleWithTree(IReadOnlyList{Token}, string)"/>,
    /// without the authoring rules (<see cref="_authoringRules"/>): only the grammar can fail it.</summary>
    internal static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics, GreenNode Tree) ParseModuleByGrammarWithTree(
        IReadOnlyList<Token> tokens, string source) =>
        ParseModuleWithTree(tokens, source, authoringRules: false);

    private static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics, GreenNode Tree) ParseModuleWithTree(
        IReadOnlyList<Token> tokens, string source, bool authoringRules)
    {
        var parser = new Parser(tokens, buildTree: true, authoringRules: authoringRules);
        var cst = parser._cst!;
        cst.Open(SyntaxKind.SourceFile);
        var module = parser.ParseModuleOrNull();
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
        GreenNode tree;
        try
        {
            tree = cst.Build(parser._tokens, source);
        }
        catch (InvalidOperationException)
        {
            // A recording defect must not fail the parse; the flat tree still spells the source.
            tree = new SyntaxTreeBuilder().Build(parser._tokens, source);
        }
        return (module, parser._diagnostics, tree);
    }

    private ModuleDecl? ParseModuleOrNull()
    {
        try
        {
            return ParseModuleRoot();
        }
        catch (ParseFailureException)
        {
            return null;
        }
    }

    public static AstNode ParseExpression(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseExpr());

    public static AstNode ParseStatement(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseStandaloneStatement());

    public static AstNode ParsePattern(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.InArmPattern(p.ParseExpr));

    public static Block ParseBlock(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseBlockInternal());

    public static TypeRef ParseTypeRef(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseTypeRefInternal());

    public static IReadOnlyList<string> ParseQualifiedName(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseQualifiedNameParts());

    public static FieldDecl ParseFieldDecl(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseFieldDeclInternal());

    public static ParamDecl ParseParamDecl(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseParamDeclInternal());

    public static IReadOnlyList<ParamDecl> ParseParamList(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseParamListOrEmpty());

    public static FieldAssignment ParseFieldAssignment(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseFieldAssignmentInternal());

    private static T RunIsolated<T>(IReadOnlyList<Token> tokens, Func<Parser, T> production)
    {
        if (tokens == null) throw new ArgumentNullException(nameof(tokens));
        var parser = new Parser(tokens);
        try
        {
            var result = production(parser);
            ThrowIfErrors(parser);
            return result;
        }
        catch (ParseFailureException)
        {
            ThrowIfErrors(parser);
            // Defensive: a failure without a recorded diagnostic.
            throw new ParseException("Parse error.", parser.Current.Line, parser.Current.Column);
        }
    }

    private static void ThrowIfErrors(Parser parser)
    {
        var error = parser._diagnostics.FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error is not null)
            throw new ParseException(error.Message, error.Location.Line, error.Location.Column);
    }

    private Token Current => _tokens[_pos];

    private TokenKind Kind => _tokens[_pos].Kind;

    private SourceLocation Loc => new(Current.Line, Current.Column);

    private SourceLocation PrevEnd => new(Previous.EndLine, Previous.EndColumn);

    private T Spanned<T>(T node) where T : AstNode => node with { End = PrevEnd };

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
            _cst?.Token(_pos);
            _pos++;
        }
        return token;
    }

    /// <summary>Opens a node of the lossless tree; disposing the scope closes it, and every node opened
    /// inside it, so a parse failure unwinding through a production still leaves the tree balanced.</summary>
    private NodeScope Node(SyntaxKind kind)
    {
        _cst?.Open(kind);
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

    private int Checkpoint() => _cst?.Checkpoint() ?? 0;

    private void OpenAt(int checkpoint, SyntaxKind kind) => _cst?.OpenAt(checkpoint, kind);

    private void CloseNode() => _cst?.Close();

    private int TreeDepth => _cst?.Depth ?? 0;

    private (int Pos, SyntaxTreeBuilder.State Tree) Mark() => (_pos, _cst?.Save() ?? default);

    private void Reset((int Pos, SyntaxTreeBuilder.State Tree) mark)
    {
        _pos = mark.Pos;
        _cst?.Restore(mark.Tree);
    }

    /// <summary>Runs a recovery loop's resynchronization inside an <see cref="SyntaxKind.Error"/> node, after
    /// closing the nodes the failed production left open.</summary>
    private void Recover(int depth, int before, Action synchronize)
    {
        _cst?.CloseTo(depth);
        using var error = Node(SyntaxKind.Error);
        synchronize();
        if (_pos == before)
            Advance(); // guarantee progress
    }

    private readonly ref struct NodeScope(SyntaxTreeBuilder? builder)
    {
        private readonly int _depth = builder?.Depth ?? 0;

        public void Retag(SyntaxKind kind)
        {
            if (builder is not null && builder.Depth == _depth)
                builder.Retag(kind);
        }

        public void Dispose() => builder?.CloseTo(_depth - 1);
    }

    private bool Match(TokenKind kind)
    {
        if (Kind != kind)
            return false;
        Advance();
        return true;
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
            return true;
        }

        return false;
    }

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
        if (_speculationDepth == 0 && _pos != _lastErrorPos)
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

    private T? Speculate<T>(Func<T> production) where T : class
    {
        var mark = Mark();
        _speculationDepth++;
        try
        {
            return production();
        }
        catch (ParseFailureException)
        {
            Reset(mark);
            return null;
        }
        finally
        {
            _speculationDepth--;
        }
    }

    private T InArmPattern<T>(Func<T> production)
    {
        _armPatternDepth++;
        try
        {
            return InPatternContext(production);
        }
        finally
        {
            _armPatternDepth--;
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
                    if (depth <= 0 && IsDeclarationStart(Kind))
                        return;
                    break;
            }
            Advance();
        }
    }

    private void SyncToStatement()
    {
        var depth = 0;
        while (Kind != TokenKind.Eof)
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

    private static bool IsDeclarationStart(TokenKind kind) => kind is
        TokenKind.Type or TokenKind.Trait or TokenKind.Union or TokenKind.Enum or TokenKind.Error
        or TokenKind.Entity or TokenKind.Shape or TokenKind.Pure or TokenKind.Contextual
        or TokenKind.Extern or TokenKind.Public or TokenKind.Private or TokenKind.Tag or TokenKind.Projection;

    private static bool IsStatementStart(TokenKind kind) => kind is
        TokenKind.Let or TokenKind.Return or TokenKind.Reject or TokenKind.Emit or TokenKind.If;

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
