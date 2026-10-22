using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Tests.CodeGen;

public class CommonEmitterTests
{
    [Theory]
    [InlineData("Integer", "long")]
    [InlineData("Int64", "long")]
    [InlineData("Int32", "int")]
    [InlineData("Decimal", "decimal")]
    [InlineData("String", "string")]
    [InlineData("Boolean", "bool")]
    [InlineData("Uuid", "global::System.Guid")]
    [InlineData("Instant", "global::System.DateTimeOffset")]
    [InlineData("DateTime", "global::System.DateTime")]
    [InlineData("Date", "global::System.DateOnly")]
    [InlineData("Time", "global::System.TimeOnly")]
    [InlineData("Void", "void")]
    [InlineData("Bytes", "global::Trulic.Runtime.TrulicBytes")]
    public void MapType_MapsBuiltinTypes(string trulicType, string expectedCSharp)
    {
        Assert.Equal(expectedCSharp, CommonEmitter.MapType(trulicType));
    }

    [Fact]
    public void MapType_UnknownType_Passthrough()
    {
        Assert.Equal("Order", CommonEmitter.MapType("Order"));
        Assert.Equal("Money", CommonEmitter.MapType("Money"));
    }

    [Fact]
    public void ResolveType_SimpleType()
    {
        var typeRef = TypeRef.Simple("Integer");
        Assert.Equal("long", CommonEmitter.ResolveType(typeRef));
    }

    [Fact]
    public void ResolveType_ListOfT_UsesTrulicList()
    {
        var typeRef = new TypeRef("List", [TypeRef.Simple("String")], new SourceLocation(0, 0));
        Assert.Equal("global::Trulic.Runtime.TrulicList<string>", CommonEmitter.ResolveType(typeRef));
    }

    [Fact]
    public void ResolveType_OptionOfT_UsesOption()
    {
        var typeRef = new TypeRef("Option", [TypeRef.Simple("Instant")], new SourceLocation(0, 0));
        Assert.Equal("global::Trulic.Runtime.Option<global::System.DateTimeOffset>", CommonEmitter.ResolveType(typeRef));
    }

    [Fact]
    public void ResolveType_ResultOfTE_UsesResult()
    {
        var typeRef = new TypeRef("Result",
            [TypeRef.Simple("String"), TypeRef.Simple("Integer")],
            new SourceLocation(0, 0));
        Assert.Equal("global::Trulic.Runtime.Result<string, long>", CommonEmitter.ResolveType(typeRef));
    }

    [Fact]
    public void ResolveType_MapOfKV_UsesTrulicMap()
    {
        var typeRef = new TypeRef("Map",
            [TypeRef.Simple("String"), TypeRef.Simple("Integer")],
            new SourceLocation(0, 0));
        Assert.Equal("global::Trulic.Runtime.TrulicMap<string, long>", CommonEmitter.ResolveType(typeRef));
    }

    [Fact]
    public void ResolveType_UnknownType_Passthrough()
    {
        var typeRef = TypeRef.Simple("Order");
        Assert.Equal("Order", CommonEmitter.ResolveType(typeRef));
    }

    [Fact]
    public void ResolveType_NestedGenerics()
    {
        var inner = new TypeRef("Option", [TypeRef.Simple("Instant")], new SourceLocation(0, 0));
        var outer = new TypeRef("List", [inner], new SourceLocation(0, 0));
        Assert.Equal(
            "global::Trulic.Runtime.TrulicList<global::Trulic.Runtime.Option<global::System.DateTimeOffset>>",
            CommonEmitter.ResolveType(outer));
    }

    [Fact]
    public void ToCamelCase_ConvertsFirstCharToLowercase()
    {
        Assert.Equal("orderId", CommonEmitter.ToCamelCase("OrderId"));
        Assert.Equal("name", CommonEmitter.ToCamelCase("Name"));
        Assert.Equal("a", CommonEmitter.ToCamelCase("A"));
    }

    [Fact]
    public void ToPascalCase_ConvertsFirstCharToUppercase()
    {
        Assert.Equal("OrderId", CommonEmitter.ToPascalCase("orderId"));
        Assert.Equal("Name", CommonEmitter.ToPascalCase("name"));
    }

    [Fact]
    public void WrapInNamespace_ContainsUsingsAndNamespace()
    {
        var result = CommonEmitter.WrapInNamespace("Test.Module", "// body");

        Assert.DoesNotContain("using System;", result);
        Assert.Contains("using Trulic.Runtime;", result);
        Assert.Contains("namespace Test.Module;", result);
        Assert.Contains("// body", result);
    }

    [Theory]
    [InlineData("and", "&&")]
    [InlineData("or", "||")]
    [InlineData("not", "!")]
    [InlineData("==", "==")]
    [InlineData("!=", "!=")]
    [InlineData("+", "+")]
    public void MapOperator_MapsCorrectly(string trulicOp, string expectedCSharp)
    {
        Assert.Equal(expectedCSharp, CommonEmitter.MapOperator(trulicOp));
    }

    [Fact]
    public void EmitDocComment_Null_ReturnsEmpty()
    {
        Assert.Equal("", CommonEmitter.EmitDocComment(null));
    }

    [Fact]
    public void EmitDocComment_WithText_ReturnsSummaryXmlDoc()
    {
        var doc = new DocComment("This is a test", new SourceLocation(0, 0));
        var result = CommonEmitter.EmitDocComment(doc);

        Assert.Contains("/// <summary>", result);
        Assert.Contains("/// This is a test", result);
        Assert.Contains("/// </summary>", result);
    }

    // =========================================================================
    // EscapeStringLiteral
    // =========================================================================

    [Fact]
    public void EscapeStringLiteral_EmptyString()
    {
        Assert.Equal("", CommonEmitter.EscapeStringLiteral(""));
    }

    [Fact]
    public void EscapeStringLiteral_Backslashes()
    {
        Assert.Equal("\\\\", CommonEmitter.EscapeStringLiteral("\\"));
        Assert.Equal("a\\\\b", CommonEmitter.EscapeStringLiteral("a\\b"));
    }

    [Fact]
    public void EscapeStringLiteral_Quotes()
    {
        Assert.Equal("\\\"", CommonEmitter.EscapeStringLiteral("\""));
        Assert.Equal("say \\\"hi\\\"", CommonEmitter.EscapeStringLiteral("say \"hi\""));
    }

    [Fact]
    public void EscapeStringLiteral_NewlinesTabsReturns()
    {
        Assert.Equal("\\n", CommonEmitter.EscapeStringLiteral("\n"));
        Assert.Equal("\\r", CommonEmitter.EscapeStringLiteral("\r"));
        Assert.Equal("\\t", CommonEmitter.EscapeStringLiteral("\t"));
    }

    [Fact]
    public void EscapeStringLiteral_MixedEscapes()
    {
        Assert.Equal("line1\\nline2\\t\\\"quoted\\\"", CommonEmitter.EscapeStringLiteral("line1\nline2\t\"quoted\""));
    }

    [Fact]
    public void EscapeStringLiteral_Null_EmitsBackslashZero()
    {
        // A Trulic `\0` must lower to a C# `\0` escape, not a raw NUL byte.
        Assert.Equal("a\\0b", CommonEmitter.EscapeStringLiteral("a\0b"));
    }

    [Fact]
    public void EscapeStringLiteral_OtherControlChars_EmitUnicodeEscape()
    {
        // A bell (U+0007) has no short C# escape, so it must be emitted as
        // \uXXXX rather than a raw control byte that breaks generated C#.
        Assert.Equal("\\u0007", CommonEmitter.EscapeStringLiteral(((char)0x07).ToString()));
        Assert.Equal("\\u001B", CommonEmitter.EscapeStringLiteral(((char)0x1B).ToString()));
    }

    [Fact]
    public void EscapeStringLiteral_PrintableUnicode_PassesThrough()
    {
        Assert.Equal("café", CommonEmitter.EscapeStringLiteral("café"));
    }

    // =========================================================================
    // Edge cases for case conversion
    // =========================================================================

    [Fact]
    public void ToCamelCase_EmptyString_ReturnsEmpty()
    {
        Assert.Equal("", CommonEmitter.ToCamelCase(""));
    }

    [Fact]
    public void ToPascalCase_EmptyString_ReturnsEmpty()
    {
        Assert.Equal("", CommonEmitter.ToPascalCase(""));
    }

    [Fact]
    public void ToPascalCase_SingleChar()
    {
        Assert.Equal("A", CommonEmitter.ToPascalCase("a"));
    }

    // =========================================================================
    // Additional edge cases
    // =========================================================================

    [Fact]
    public void EmitDocComment_MultilineText()
    {
        var doc = new DocComment("Line one\nLine two\nLine three", new SourceLocation(0, 0));
        var result = CommonEmitter.EmitDocComment(doc);

        Assert.Contains("/// Line one", result);
        Assert.Contains("/// Line two", result);
        Assert.Contains("/// Line three", result);
    }

    // #922: a code span reaches IntelliSense as `<c>`, not as backticks. An
    // unmatched or escaped backtick is literal text, as in CommonMark.
    [Fact]
    public void EmitDocComment_RendersCodeSpansAsC()
    {
        var doc = new DocComment(
            "Uses `a < b`, ``x`y``, an \\`escaped\\` tick and a lone ` tick.", new SourceLocation(0, 0));

        Assert.Equal(
            "/// <summary>\n/// Uses <c>a &lt; b</c>, <c>x`y</c>, an `escaped` tick and a lone ` tick.\n/// </summary>\n",
            CommonEmitter.EmitDocComment(doc).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void EmitDocComment_RendersParagraphsAndBulletLists()
    {
        var doc = new DocComment(
            "First paragraph\ncontinues.\n\n- one\n- two\n  wraps\n\nLast.", new SourceLocation(0, 0));

        Assert.Equal(
            "/// <summary>\n"
            + "/// <para>First paragraph\n"
            + "/// continues.</para>\n"
            + "/// <list type=\"bullet\">\n"
            + "///   <item><description>one</description></item>\n"
            + "///   <item><description>two\n"
            + "/// wraps</description></item>\n"
            + "/// </list>\n"
            + "/// <para>Last.</para>\n"
            + "/// </summary>\n",
            CommonEmitter.EmitDocComment(doc).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void MapOperator_UnknownOp_Passthrough()
    {
        Assert.Equal("??", CommonEmitter.MapOperator("??"));
    }

    [Fact]
    public void ResolveType_GenericUserType()
    {
        var typeRef = new TypeRef("MyType", [TypeRef.Simple("String")], new SourceLocation(0, 0));
        Assert.Equal("MyType<string>", CommonEmitter.ResolveType(typeRef));
    }

    // =========================================================================
    // Tag attributes (#417): parameter tags emit the same attribute payload as
    // field tags, differing only in the C# attribute target.
    // =========================================================================

    private static readonly SourceLocation Zero = new(0, 0);

    [Fact]
    public void EmitParameterTagAttributes_MirrorsFieldTagAttributes_ExceptTarget()
    {
        List<TagApplication> tags = [new("PII", [], Zero)];
        Dictionary<string, TagDecl> decls = new()
        {
            ["PII"] = new TagDecl("PII", Propagates: true, Blocks: [], Fields: [], Zero),
        };

        var fieldForm = CommonEmitter.EmitFieldTagAttributes(tags, decls);
        var paramForm = CommonEmitter.EmitParameterTagAttributes(tags, decls);

        // Exact bytes for each target.
        Assert.Equal("[property: global::Trulic.Runtime.TrulicTagAttribute(\"PII\", Propagates = true)] [property: PII] ", fieldForm);
        Assert.Equal("[param: global::Trulic.Runtime.TrulicTagAttribute(\"PII\", Propagates = true)] [param: PII] ", paramForm);

        // Byte-consistent: identical payload, only the attribute target differs.
        Assert.Equal(fieldForm.Replace("property:", "param:"), paramForm);
    }

    [Fact]
    public void EmitParameterTagAttributes_WithBlocks_EmitsBlocksArray()
    {
        List<TagApplication> tags = [new("Secret", [], Zero)];
        Dictionary<string, TagDecl> decls = new()
        {
            ["Secret"] = new TagDecl("Secret", Propagates: true, Blocks: ["Logging"], Fields: [], Zero),
        };

        Assert.Equal(
            "[param: global::Trulic.Runtime.TrulicTagAttribute(\"Secret\", Propagates = true, Blocks = new[] { \"Logging\" })] [param: Secret] ",
            CommonEmitter.EmitParameterTagAttributes(tags, decls));
    }

    [Fact]
    public void EmitParameterTagAttributes_UnknownTag_EmitsNameOnly()
    {
        List<TagApplication> tags = [new("External", [], Zero)];

        Assert.Equal(
            "[param: global::Trulic.Runtime.TrulicTagAttribute(\"External\")] [param: External] ",
            CommonEmitter.EmitParameterTagAttributes(tags));
    }

    [Fact]
    public void EmitParameterTagAttributes_NoTags_ReturnsEmpty()
    {
        Assert.Equal("", CommonEmitter.EmitParameterTagAttributes([]));
    }
}
