namespace Trulic.Compiler.Syntax;

public enum TokenKind
{
    // Keywords
    Module,
    Import,
    As,
    Type,
    Shape,
    Entity,
    Union,
    Trait,
    Error,
    Pure,
    Contextual,
    Extern,
    Verify,
    Example,
    Tag,
    Projection,
    Transitions,
    Check,
    Rejects,
    Return,
    Reject,
    Emit,
    Emits,
    Match,
    If,
    Else,
    Let,
    Table,
    With,
    Using,
    Because,
    Rationale,
    Foreach,
    In,
    When,
    Init,
    Private,
    Some,
    None,
    True,
    False,
    Option,
    Result,
    List,
    Map,
    Handles,
    On,
    Propagates,
    Blocks,
    Is,
    Not,
    Tagged,
    Fulfills,
    Rounded,
    To,
    By,
    And,
    Or,
    Forall,
    Exists,
    Implement,
    Forbidden,
    Proof,
    Conjecture,
    Where,
    ImplKeyword,
    Public,
    Namespace,
    It,

    // Rounding modes
    Ceiling,
    Floor,
    HalfUp,
    HalfDown,
    HalfEven,
    Truncate,
    Away,

    // Literals
    StringLiteral,
    IntegerLiteral,
    DecimalLiteral,
    HexLiteral,

    // Identifiers
    Identifier,
    TypeIdentifier,

    // Punctuation
    LBrace,
    RBrace,
    LParen,
    RParen,
    LBracket,
    RBracket,
    Comma,
    Colon,
    Dot,
    Arrow,
    At,
    Underscore,
    Semicolon,

    // Operators
    Plus,
    Minus,
    Star,
    Slash,
    EqualEqual,
    NotEqual,
    LessThan,
    GreaterThan,
    LessEqual,
    GreaterEqual,
    AndAnd,
    OrOr,
    Bang,
    Equals,

    // Comments
    DocComment,

    // Special
    Newline,
    Eof,

    // Raw text captured by the lexer for blocks whose contents are opaque to
    // the rest of the grammar (currently just the body of a `rationale { ... }`).
    // Preserves the original source text verbatim so re-tokenization can't
    // corrupt whitespace or punctuation spacing (trulic/trulic#172).
    RationaleText,
}

/// <summary>
/// A lexed token. <see cref="Line"/>/<see cref="Column"/> are the 1-based start
/// position; <see cref="EndLine"/>/<see cref="EndColumn"/> are the 1-based
/// end position, exclusive — one column past the token's last character (so a
/// single-character token at column 5 ends at column 6). End positions are the
/// source of truth the parser threads into <see cref="Trulic.Compiler.Ast.AstNode.End"/> for
/// span-accurate edits and diagnostics; multi-line tokens (rationale bodies)
/// carry an <see cref="EndLine"/> greater than <see cref="Line"/>.
/// </summary>
public sealed record Token(
    TokenKind Kind, string Value, int Line, int Column, int EndLine, int EndColumn)
{
    public static readonly Dictionary<string, TokenKind> Keywords = new()
    {
        // Keywords
        ["module"] = TokenKind.Module,
        ["import"] = TokenKind.Import,
        ["as"] = TokenKind.As,
        ["type"] = TokenKind.Type,
        ["shape"] = TokenKind.Shape,
        ["entity"] = TokenKind.Entity,
        ["union"] = TokenKind.Union,
        ["trait"] = TokenKind.Trait,
        ["error"] = TokenKind.Error,
        ["pure"] = TokenKind.Pure,
        ["contextual"] = TokenKind.Contextual,
        ["extern"] = TokenKind.Extern,
        ["verify"] = TokenKind.Verify,
        ["example"] = TokenKind.Example,
        ["tag"] = TokenKind.Tag,
        ["projection"] = TokenKind.Projection,
        ["transitions"] = TokenKind.Transitions,
        ["check"] = TokenKind.Check,
        ["rejects"] = TokenKind.Rejects,
        ["return"] = TokenKind.Return,
        ["reject"] = TokenKind.Reject,
        ["emit"] = TokenKind.Emit,
        ["emits"] = TokenKind.Emits,
        ["match"] = TokenKind.Match,
        ["if"] = TokenKind.If,
        ["else"] = TokenKind.Else,
        ["let"] = TokenKind.Let,
        ["table"] = TokenKind.Table,
        ["with"] = TokenKind.With,
        ["using"] = TokenKind.Using,
        ["because"] = TokenKind.Because,
        ["rationale"] = TokenKind.Rationale,
        ["foreach"] = TokenKind.Foreach,
        ["in"] = TokenKind.In,
        ["when"] = TokenKind.When,
        ["init"] = TokenKind.Init,
        ["private"] = TokenKind.Private,
        ["true"] = TokenKind.True,
        ["false"] = TokenKind.False,
        ["handles"] = TokenKind.Handles,
        ["on"] = TokenKind.On,
        ["propagates"] = TokenKind.Propagates,
        ["blocks"] = TokenKind.Blocks,
        ["is"] = TokenKind.Is,
        ["not"] = TokenKind.Not,
        ["tagged"] = TokenKind.Tagged,
        ["fulfills"] = TokenKind.Fulfills,
        ["rounded"] = TokenKind.Rounded,
        ["to"] = TokenKind.To,
        ["by"] = TokenKind.By,
        ["and"] = TokenKind.And,
        ["or"] = TokenKind.Or,
        ["forall"] = TokenKind.Forall,
        ["exists"] = TokenKind.Exists,
        ["implement"] = TokenKind.Implement,
        ["forbidden"] = TokenKind.Forbidden,
        ["proof"] = TokenKind.Proof,
        ["conjecture"] = TokenKind.Conjecture,
        ["where"] = TokenKind.Where,
        ["impl"] = TokenKind.ImplKeyword,
        ["public"] = TokenKind.Public,
        ["namespace"] = TokenKind.Namespace,
        ["it"] = TokenKind.It,

        // Type and value constructors are PascalCase (booleans are lowercase, above).
        ["Some"] = TokenKind.Some,
        ["None"] = TokenKind.None,
        ["Option"] = TokenKind.Option,
        ["Result"] = TokenKind.Result,
        ["List"] = TokenKind.List,
        ["Map"] = TokenKind.Map,

        // Rounding modes
        ["Ceiling"] = TokenKind.Ceiling,
        ["Floor"] = TokenKind.Floor,
        ["HalfUp"] = TokenKind.HalfUp,
        ["HalfDown"] = TokenKind.HalfDown,
        ["HalfEven"] = TokenKind.HalfEven,
        ["Truncate"] = TokenKind.Truncate,
        ["Away"] = TokenKind.Away,
    };
}
