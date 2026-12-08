using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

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

    private Parser(IReadOnlyList<Token> tokens)
    {
        _tokens = tokens.Count > 0
            ? tokens
            : [new Token(TokenKind.Eof, string.Empty, 0, 0, 0, 0)];
    }

    public static (ModuleDecl? Module, IReadOnlyList<Diagnostic> Diagnostics) ParseModule(
        IReadOnlyList<Token> tokens)
    {
        if (tokens == null) throw new ArgumentNullException(nameof(tokens));
        var parser = new Parser(tokens);
        ModuleDecl? module;
        try
        {
            module = parser.ParseModuleRoot();
        }
        catch (ParseFailureException)
        {
            module = null;
        }
        return (module, parser._diagnostics);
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
