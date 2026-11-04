using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Syntax.Parsing;

/// <summary>
/// Internal control-flow exception thrown when a production cannot continue.
/// It unwinds to the nearest recovery point (declaration, member, or statement
/// loop), which synchronizes and resumes parsing so multiple independent
/// errors are reported from a single parse. A shared instance is thrown to
/// avoid allocation on error paths; the diagnostic itself is recorded before
/// throwing.
/// </summary>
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

/// <summary>
/// Hand-written recursive-descent parser for Trulic (#263): explicit error
/// productions, recovery points for multi-error reporting, and a suggestion
/// catalog for fix-it hints.
/// </summary>
public sealed partial class Parser
{
    private readonly IReadOnlyList<Token> _tokens;
    private readonly List<Diagnostic> _diagnostics = [];
    private int _pos;
    private int _speculationDepth;

    /// <summary>
    /// Nesting depth of pattern positions (match-arm patterns, table-row
    /// patterns, <c>is { … }</c> pattern items). Leading-operator comparison
    /// patterns like <c>&gt;= 5</c> (shorthand for <c>_ &gt;= 5</c>) are only
    /// valid where this is positive; elsewhere a leading comparison operator is
    /// a missing left-hand operand (#483).
    /// </summary>
    private int _patternContextDepth;

    /// <summary>
    /// Depth of nested arm patterns: a <c>match</c> arm's pattern or a
    /// <c>table</c> row's cells, not an <c>is { … }</c> item. The D16 pattern
    /// grammar (#1241) reads only here: a case that binds (<c>Gone a</c>),
    /// <c>Some</c> without a payload, a type case with type arguments, and a
    /// destructure with no head (<c>{ X: 5 }</c>).
    /// </summary>
    private int _armPatternDepth;

    /// <summary>
    /// The pattern a <c>transitions</c> block reads at a fact's head or an
    /// arrow's source (#744 with #1241, D16), or null outside one. It is the
    /// arm grammar with no test in it, so a leading comparison operator there
    /// is refused where it is read (TRULIC1014), and no left operand is
    /// supplied for it.
    /// </summary>
    private string? _bindingPatternRole;

    /// <summary>Token index of the most recent reported error, for cascade suppression.</summary>
    private int _lastErrorPos = -1;

    private Parser(IReadOnlyList<Token> tokens)
    {
        _tokens = tokens.Count > 0
            ? tokens
            : [new Token(TokenKind.Eof, string.Empty, 0, 0, 0, 0)];
    }

    // -------------------------------------------------------------------------
    // Public entry points
    // -------------------------------------------------------------------------

    /// <summary>
    /// Parses a complete module from a token stream. Returns the module (possibly
    /// partial when errors were recovered from) and all collected diagnostics.
    /// </summary>
    public static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics) ParseModule(
        IReadOnlyList<Token> tokens)
    {
        // Defensive null-guard on a public entry point; callers (the lexer
        // pipeline) never pass null, so it has no test and none should be written
        // to exercise an unreachable contract violation.
        // Stryker disable once Statement : intentionally-unreachable defensive guard
        if (tokens == null) throw new ArgumentNullException(nameof(tokens));
        var parser = new Parser(tokens);
        ModuleDecl? module;
        try
        {
            module = parser.ParseModuleRoot();
        }
        catch (ParseFailureException)
        {
            // A failure that escaped every recovery point (e.g. broken module
            // header). The diagnostic was already recorded.
            module = null;
        }
        return (module, parser._diagnostics);
    }

    /// <summary>Parses a single expression (test/tooling entry point).</summary>
    public static AstNode ParseExpression(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseExpr());

    /// <summary>Parses a single statement (test/tooling entry point).</summary>
    public static AstNode ParseStatement(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseStandaloneStatement());

    /// <summary>
    /// Parses a single pattern expression — an expression in pattern position,
    /// so leading-operator comparison patterns (<c>&gt;= 5</c>) are accepted
    /// (test/tooling entry point).
    /// </summary>
    public static AstNode ParsePattern(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.InArmPattern(p.ParseExpr));

    /// <summary>Parses a braced statement block (test/tooling entry point).</summary>
    public static Block ParseBlock(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseBlockInternal());

    /// <summary>Parses a type reference (test/tooling entry point).</summary>
    public static TypeRef ParseTypeRef(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseTypeRefInternal());

    /// <summary>Parses a dotted qualified name (test/tooling entry point).</summary>
    public static IReadOnlyList<string> ParseQualifiedName(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseQualifiedNameParts());

    /// <summary>Parses a field declaration like <c>Name: Type</c> (test/tooling entry point).</summary>
    public static FieldDecl ParseFieldDecl(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseFieldDeclInternal());

    /// <summary>Parses a function parameter like <c>name: Type</c> (test/tooling entry point).</summary>
    public static ParamDecl ParseParamDecl(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseParamDeclInternal());

    /// <summary>Parses a parenthesized parameter list (test/tooling entry point).</summary>
    public static IReadOnlyList<ParamDecl> ParseParamList(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseParamListOrEmpty());

    /// <summary>Parses a field assignment like <c>Name: expr</c> (test/tooling entry point).</summary>
    public static FieldAssignment ParseFieldAssignment(IReadOnlyList<Token> tokens) =>
        RunIsolated(tokens, p => p.ParseFieldAssignmentInternal());

    /// <summary>
    /// Runs a single production over a token list, throwing <see cref="ParseException"/>
    /// (with the first diagnostic's message and location) on failure.
    /// </summary>
    private static T RunIsolated<T>(IReadOnlyList<Token> tokens, Func<Parser, T> production)
    {
        // Defensive null-guard on the single-production entry points; every caller
        // passes a real lexer token list, so this contract violation is unreachable
        // and intentionally untested.
        // Stryker disable once Statement : intentionally-unreachable defensive guard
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

    // -------------------------------------------------------------------------
    // Token access
    // -------------------------------------------------------------------------

    private Token Current => _tokens[_pos];

    private TokenKind Kind => _tokens[_pos].Kind;

    private SourceLocation Loc => new(Current.Line, Current.Column);

    /// <summary>
    /// The end position (exclusive) of the most recently consumed token — the
    /// natural end of a node whose last token was just consumed. Threaded into
    /// <see cref="AstNode.End"/> via <see cref="Spanned{T}"/>.
    /// </summary>
    private SourceLocation PrevEnd => new(Previous.EndLine, Previous.EndColumn);

    /// <summary>
    /// Stamps <paramref name="node"/> with an end-span reaching the end of the
    /// last consumed token (<see cref="PrevEnd"/>). Wrap each construction site
    /// where the node's final token has just been consumed; the runtime record
    /// type is preserved. Leave synthetic placeholders (no backing tokens)
    /// unwrapped so their <see cref="AstNode.End"/> stays null.
    /// </summary>
    private T Spanned<T>(T node) where T : AstNode => node with { End = PrevEnd };

    /// <summary>The most recently consumed token (or the first token before any consumption).</summary>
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
            _pos++;
        return token;
    }

    private bool Match(TokenKind kind)
    {
        if (Kind != kind)
            return false;
        Advance();
        return true;
    }

    // -------------------------------------------------------------------------
    // Newline handling
    // -------------------------------------------------------------------------

    private void SkipNewlines()
    {
        while (Kind == TokenKind.Newline)
            Advance();
    }

    /// <summary>Skips newlines and stray doc comments (non-code tokens).</summary>
    private void SkipNonCode()
    {
        while (Kind is TokenKind.Newline or TokenKind.DocComment)
            Advance();
    }

    /// <summary>
    /// Consumes a member separator: a comma (with optional surrounding newlines)
    /// or at least one newline. Returns false (consuming nothing) when neither
    /// is present.
    /// </summary>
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

    // -------------------------------------------------------------------------
    // Error reporting
    // -------------------------------------------------------------------------

    /// <summary>
    /// Records an error diagnostic (unless speculating or cascading at the same
    /// token) and returns the shared failure exception for the caller to throw.
    /// </summary>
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

    /// <summary>
    /// The default caret underline length for a token: its real source span
    /// width, not <see cref="Token.Value"/>'s length. For a string literal
    /// <c>Value</c> excludes the quotes and decodes escapes, so it under- or
    /// over-counts; the token's start/end columns are the source of truth (#483).
    /// </summary>
    private static int DefaultUnderlineLength(Token at)
    {
        if (at.EndLine == at.Line)
            return Math.Max(at.EndColumn - at.Column, 1);
        return 1; // multi-line token (e.g. a rationale body): a one-column caret
    }

    /// <summary>
    /// Consumes a token of the given kind or reports
    /// <c>expected X &lt;context&gt;, found Y</c> and fails.
    /// </summary>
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

    /// <summary>
    /// Like <see cref="Expect"/> but anchors the error right after the previous
    /// token instead of at the found token — the natural position for missing
    /// terminators (<c>;</c>, <c>)</c>, <c>}</c>) where the cause is "you forgot
    /// X after this", not the next construct that happened to follow.
    /// </summary>
    private Token ExpectTerminator(TokenKind kind, string context, string? help = null)
    {
        if (Kind == kind)
            return Advance();

        // Anchor the caret one column past the end of the previous token. Use
        // the token's real end span (EndLine/EndColumn), not `Column + Value.Length`
        // — `Value` excludes quotes / decodes escapes / strips `///`, which would
        // land the caret inside a preceding string literal or doc comment (#483).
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

    // -------------------------------------------------------------------------
    // Speculation
    // -------------------------------------------------------------------------

    /// <summary>
    /// Runs a production speculatively: on failure the position is restored and
    /// null is returned; no diagnostics are recorded either way. Used for the
    /// few genuinely ambiguous constructs (generic arguments vs. less-than,
    /// constructor braces vs. block braces).
    /// </summary>
    private T? Speculate<T>(Func<T> production) where T : class
    {
        var savedPos = _pos;
        _speculationDepth++;
        try
        {
            return production();
        }
        catch (ParseFailureException)
        {
            _pos = savedPos;
            return null;
        }
        finally
        {
            _speculationDepth--;
        }
    }

    /// <summary>Runs <paramref name="production"/> as an arm pattern
    /// (<see cref="_armPatternDepth"/>), which is also a pattern position.</summary>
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

    /// <summary>Runs <paramref name="production"/> as a binding-only pattern
    /// of <paramref name="role"/> (<see cref="_bindingPatternRole"/>): an arm
    /// pattern that is no comparison position.</summary>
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

    /// <summary>
    /// Runs <paramref name="production"/> in a pattern position, so
    /// leading-operator comparison patterns (<c>&gt;= 5</c>) are accepted within
    /// it (match-arm patterns, table-row patterns, <c>is { … }</c> items).
    /// </summary>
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

    // -------------------------------------------------------------------------
    // Recovery synchronization
    // -------------------------------------------------------------------------

    /// <summary>
    /// Skips tokens until the next plausible declaration start at or above the
    /// current nesting level, so independent declarations after a broken one
    /// still get parsed (and produce their own diagnostics).
    /// </summary>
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

    /// <summary>
    /// Skips tokens until the next statement boundary inside a block: past the
    /// next semicolon, or to a statement keyword or the block's closing brace.
    /// </summary>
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

    /// <summary>
    /// Skips tokens until the next shape/entity member boundary: a newline or
    /// comma at the member level, or the enclosing closing brace.
    /// </summary>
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

    // -------------------------------------------------------------------------
    // Token descriptions for error messages
    // -------------------------------------------------------------------------

    // internal (not private) so the full TokenKind -> description mapping can be
    // asserted directly; these strings are the parser's user-facing error-message
    // vocabulary.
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
