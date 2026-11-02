using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// The <c>private</c> modifier (#1247) parses before a <c>pure</c> or
/// <c>contextual</c> function and before a <c>type</c>, <c>shape</c>,
/// <c>entity</c>, <c>union</c>, <c>enum</c>, <c>error</c> or <c>trait</c>, and
/// is refused before anything else.
/// </summary>
public class PrivateModifierParserTests
{
    public static TheoryData<string, string> Kinds => new()
    {
        { "pure", "pure F(n: Integer): Integer { return n; }" },
        { "contextual", "contextual F(n: Integer): Integer { return n; }" },
        { "type", "type Cents: Integer" },
        { "shape", "shape Box {\n  Size: Integer\n}" },
        { "entity", "entity Order {\n  OrderId: Uuid\n}" },
        { "union", "union Light {\n  Red\n  Green\n}" },
        { "enum", "enum Level {\n  Low\n  High\n}" },
        { "error", "error Oops {\n  Bad\n}" },
        { "trait", "trait Named {\n  Name: String\n}" },
    };

    private static AstNode ParseOne(string declaration) =>
        Assert.Single(TrulicParser.Parse("module Test.Private\n\n" + declaration + "\n")!.Declarations);

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Private_MakesTheDeclarationPrivate_AndItsSpanStartsAtTheModifier(string kind, string declaration)
    {
        _ = kind;
        var plain = ParseOne(declaration);
        var marked = ParseOne("private " + declaration);

        Assert.Equal(Visibility.Public, VisibilityRules.Of(plain));
        Assert.Equal(Visibility.Private, VisibilityRules.Of(marked));
        Assert.Equal(new SourceLocation(3, 1), marked.Location);
        Assert.Equal(
            plain.End is { } end ? new SourceLocation(end.Line, end.Line == 3 ? end.Column + "private ".Length : end.Column) : null,
            marked.End);
    }

    [Fact]
    public void Private_KeepsTheDocCommentAboveIt()
    {
        var function = Assert.IsType<FunctionDecl>(ParseOne("/// Adds one.\nprivate pure F(n: Integer): Integer { return n + 1; }"));
        Assert.Equal((Visibility.Private, "Adds one."), (function.Visibility, function.Doc?.Text));
    }

    [Theory]
    [InlineData("extern module Test.Ext impl \"Ext.impl.cs\"\n\nprivate extern Hash(data: Bytes): Bytes",
        3, 9, "`private` cannot modify `extern`",
        "an extern's visibility is `extern` (library-internal) or `public extern` (ADR-0005)")]
    [InlineData("extern module Test.Ext impl \"Ext.impl.cs\"\n\nprivate public extern Hash(data: Bytes): Bytes",
        3, 9, "`private` cannot modify `public`",
        "an extern's visibility is `extern` (library-internal) or `public extern` (ADR-0005)")]
    [InlineData("module Test.Private\n\nprivate tag Audited {\n  By: String\n}",
        3, 9, "`private` cannot modify `tag`",
        "`private` modifies a `pure` or `contextual` function, or a `type`, `shape`, `entity`, `union`, `enum`, `error` or `trait`")]
    [InlineData("module Test.Private\n\nprivate projection Dashboard handles OrderEvent {\n  init { Count: 0 }\n  when Submitted(evt) { return state; }\n}",
        3, 9, "`private` cannot modify `projection`",
        "`private` modifies a `pure` or `contextual` function, or a `type`, `shape`, `entity`, `union`, `enum`, `error` or `trait`")]
    [InlineData("module Test.Private\n\nprivate private pure F(n: Integer): Integer { return n; }",
        3, 9, "duplicate `private` modifier", "write `private` once")]
    public void Private_BeforeADeclarationThatTakesNone_IsRefusedAtThatDeclaration(
        string source, int line, int column, string message, string help)
    {
        var (_, diagnostics) = TrulicParser.TryParse(source);
        Assert.Equal(
            [("TRULIC1001", line, column, message, help)],
            diagnostics.Select(d => (d.Code, d.Location.Line, d.Location.Column, d.Message, d.Help)));
    }
}
