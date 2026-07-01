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
    [InlineData("Uuid", "Guid")]
    [InlineData("DateTime", "DateTimeOffset")]
    [InlineData("Date", "DateOnly")]
    [InlineData("Time", "TimeOnly")]
    [InlineData("Void", "void")]
    [InlineData("Bytes", "byte[]")]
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
        Assert.Equal("TrulicList<string>", CommonEmitter.ResolveType(typeRef));
    }

    [Fact]
    public void ResolveType_OptionOfT_UsesOption()
    {
        var typeRef = new TypeRef("Option", [TypeRef.Simple("DateTime")], new SourceLocation(0, 0));
        Assert.Equal("Option<DateTimeOffset>", CommonEmitter.ResolveType(typeRef));
    }

    [Fact]
    public void ResolveType_ResultOfTE_UsesResult()
    {
        var typeRef = new TypeRef("Result",
            [TypeRef.Simple("String"), TypeRef.Simple("Integer")],
            new SourceLocation(0, 0));
        Assert.Equal("Result<string, long>", CommonEmitter.ResolveType(typeRef));
    }

    [Fact]
    public void ResolveType_MapOfKV_UsesTrulicMap()
    {
        var typeRef = new TypeRef("Map",
            [TypeRef.Simple("String"), TypeRef.Simple("Integer")],
            new SourceLocation(0, 0));
        Assert.Equal("TrulicMap<string, long>", CommonEmitter.ResolveType(typeRef));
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
        var inner = new TypeRef("Option", [TypeRef.Simple("DateTime")], new SourceLocation(0, 0));
        var outer = new TypeRef("List", [inner], new SourceLocation(0, 0));
        Assert.Equal("TrulicList<Option<DateTimeOffset>>", CommonEmitter.ResolveType(outer));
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

        Assert.Contains("using System;", result);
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
}
