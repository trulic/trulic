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
    Enum,
    Trait,
    Error,
    Pure,
    Contextual,
    Extern,
    Verify,
    Example,
    Tag,
    Projection,
    Const,
    Transitions,
    Check,
    Rejects,
    Return,
    Reject,
    Emit,
    Emits,
    Match,
    Fold,
    If,
    Else,
    Let,
    Table,
    With,
    Using,
    Because,
    Rationale,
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
    Redacts,
    Blocks,
    Is,
    Not,
    Tagged,
    Fulfills,
    Rounded,
    To,
    By,
    Forall,
    Implement,
    Never,
    Where,
    ImplKeyword,
    Public,
    It,
    Assert,
    Then,
    And,
    Given,
    Expect,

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
    Question,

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
    Pipe,
    Equals,

    // Comments
    DocComment,

    // Special
    Newline,
    Eof,

    RationaleText,
    Hash,
}

public sealed record Token(
    TokenKind Kind, string Value, int Line, int Column, int EndLine, int EndColumn)
{
    /// <summary>The offset in the source of the token's first character.</summary>
    public int Start { get; init; }

    /// <summary>The offset in the source just past the token's last character. A token covers
    /// <c>[Start, End)</c>; text between two tokens is trivia.</summary>
    public int End { get; init; }

    /// <summary>Globally reserved keywords lexed directly to their keyword <see cref="TokenKind"/>:
    /// core structural keywords, visibility modifiers, and PascalCase built-in constructors/types.</summary>
    public static readonly Dictionary<string, TokenKind> Keywords = new()
    {
        // Core structural keywords
        ["module"] = TokenKind.Module,
        ["import"] = TokenKind.Import,
        ["type"] = TokenKind.Type,
        ["shape"] = TokenKind.Shape,
        ["entity"] = TokenKind.Entity,
        ["union"] = TokenKind.Union,
        ["enum"] = TokenKind.Enum,
        ["trait"] = TokenKind.Trait,
        ["error"] = TokenKind.Error,
        ["pure"] = TokenKind.Pure,
        ["contextual"] = TokenKind.Contextual,
        ["extern"] = TokenKind.Extern,
        ["return"] = TokenKind.Return,
        ["reject"] = TokenKind.Reject,
        ["emit"] = TokenKind.Emit,
        ["match"] = TokenKind.Match,
        ["if"] = TokenKind.If,
        ["else"] = TokenKind.Else,
        ["let"] = TokenKind.Let,
        ["table"] = TokenKind.Table,
        ["true"] = TokenKind.True,
        ["false"] = TokenKind.False,

        // Declaration visibility modifiers
        ["private"] = TokenKind.Private,
        ["public"] = TokenKind.Public,

        // Type and value constructors are PascalCase (booleans are lowercase, above).
        ["Some"] = TokenKind.Some,
        ["None"] = TokenKind.None,
        ["Option"] = TokenKind.Option,
        ["Result"] = TokenKind.Result,
        ["List"] = TokenKind.List,
        ["Map"] = TokenKind.Map,
    };

    /// <summary>Words that the lexer emits as ordinary identifiers and the parser recognizes only in
    /// their grammatical slots, retagging the CST token to the corresponding <see cref="TokenKind"/>.</summary>
    public static readonly Dictionary<string, TokenKind> ContextualKeywords = new()
    {
        ["as"] = TokenKind.As,
        ["verify"] = TokenKind.Verify,
        ["example"] = TokenKind.Example,
        ["tag"] = TokenKind.Tag,
        ["projection"] = TokenKind.Projection,
        ["const"] = TokenKind.Const,
        ["transitions"] = TokenKind.Transitions,
        ["check"] = TokenKind.Check,
        ["rejects"] = TokenKind.Rejects,
        ["emits"] = TokenKind.Emits,
        ["with"] = TokenKind.With,
        ["using"] = TokenKind.Using,
        ["because"] = TokenKind.Because,
        ["rationale"] = TokenKind.Rationale,
        ["when"] = TokenKind.When,
        ["fold"] = TokenKind.Fold,
        ["init"] = TokenKind.Init,
        ["handles"] = TokenKind.Handles,
        ["on"] = TokenKind.On,
        ["propagates"] = TokenKind.Propagates,
        ["redacts"] = TokenKind.Redacts,
        ["blocks"] = TokenKind.Blocks,
        ["is"] = TokenKind.Is,
        ["not"] = TokenKind.Not,
        ["tagged"] = TokenKind.Tagged,
        ["fulfills"] = TokenKind.Fulfills,
        ["rounded"] = TokenKind.Rounded,
        ["to"] = TokenKind.To,
        ["by"] = TokenKind.By,
        ["forall"] = TokenKind.Forall,
        ["implement"] = TokenKind.Implement,
        ["never"] = TokenKind.Never,
        ["where"] = TokenKind.Where,
        ["impl"] = TokenKind.ImplKeyword,
        ["it"] = TokenKind.It,
        ["assert"] = TokenKind.Assert,
        ["then"] = TokenKind.Then,
        ["and"] = TokenKind.And,
        ["given"] = TokenKind.Given,
        ["expect"] = TokenKind.Expect,

        // Rounding modes (contextual after `rounded`)
        ["Ceiling"] = TokenKind.Ceiling,
        ["Floor"] = TokenKind.Floor,
        ["HalfUp"] = TokenKind.HalfUp,
        ["HalfDown"] = TokenKind.HalfDown,
        ["HalfEven"] = TokenKind.HalfEven,
        ["Truncate"] = TokenKind.Truncate,
        ["Away"] = TokenKind.Away,
    };

    /// <summary>Contextual rounding-mode names accepted after <c>rounded</c>.</summary>
    public static readonly Dictionary<string, TokenKind> RoundingModes = new()
    {
        ["Ceiling"] = TokenKind.Ceiling,
        ["Floor"] = TokenKind.Floor,
        ["HalfUp"] = TokenKind.HalfUp,
        ["HalfDown"] = TokenKind.HalfDown,
        ["HalfEven"] = TokenKind.HalfEven,
        ["Truncate"] = TokenKind.Truncate,
        ["Away"] = TokenKind.Away,
    };
}
