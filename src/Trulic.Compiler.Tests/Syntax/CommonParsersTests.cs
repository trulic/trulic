using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Parsers;

namespace Trulic.Compiler.Tests.Syntax;

public class CommonParsersTests
{
    // -----------------------------------------------------------------------
    // TypeRef
    // -----------------------------------------------------------------------

    private static TypeRef ParseTypeRef(string source)
    {
        var tokens = Lexer.Tokenize(source).Tokens;
        return TokenParser.Parse(CommonParsers.TypeRef, tokens);
    }

    [Fact]
    public void TypeRef_Simple()
    {
        var t = ParseTypeRef("Integer");
        Assert.Equal("Integer", t.Name);
        Assert.Empty(t.TypeArgs);
    }

    [Fact]
    public void TypeRef_GenericOneArg()
    {
        var t = ParseTypeRef("List<Order>");
        Assert.Equal("List", t.Name);
        Assert.Single(t.TypeArgs);
        Assert.Equal("Order", t.TypeArgs[0].Name);
    }

    [Fact]
    public void TypeRef_GenericTwoArgs()
    {
        var t = ParseTypeRef("Result<Money, OrderError>");
        Assert.Equal("Result", t.Name);
        Assert.Equal(2, t.TypeArgs.Count);
        Assert.Equal("Money", t.TypeArgs[0].Name);
        Assert.Equal("OrderError", t.TypeArgs[1].Name);
    }

    [Fact]
    public void TypeRef_OptionGeneric()
    {
        var t = ParseTypeRef("Option<Money>");
        Assert.Equal("Option", t.Name);
        Assert.Single(t.TypeArgs);
        Assert.Equal("Money", t.TypeArgs[0].Name);
    }

    [Fact]
    public void TypeRef_MapGeneric()
    {
        var t = ParseTypeRef("Map<String, Integer>");
        Assert.Equal("Map", t.Name);
        Assert.Equal(2, t.TypeArgs.Count);
        Assert.Equal("String", t.TypeArgs[0].Name);
        Assert.Equal("Integer", t.TypeArgs[1].Name);
    }

    [Fact]
    public void TypeRef_NestedGeneric()
    {
        var t = ParseTypeRef("List<Option<Order>>");
        Assert.Equal("List", t.Name);
        Assert.Single(t.TypeArgs);
        Assert.Equal("Option", t.TypeArgs[0].Name);
        Assert.Single(t.TypeArgs[0].TypeArgs);
        Assert.Equal("Order", t.TypeArgs[0].TypeArgs[0].Name);
    }

    // -----------------------------------------------------------------------
    // QualifiedName
    // -----------------------------------------------------------------------

    private static IReadOnlyList<string> ParseQualifiedName(string source)
    {
        var tokens = Lexer.Tokenize(source).Tokens;
        return TokenParser.Parse(CommonParsers.QualifiedName, tokens);
    }

    [Fact]
    public void QualifiedName_SingleSegment()
    {
        var parts = ParseQualifiedName("Orders");
        Assert.Single(parts);
        Assert.Equal("Orders", parts[0]);
    }

    [Fact]
    public void QualifiedName_TwoSegments()
    {
        var parts = ParseQualifiedName("Examples.Core");
        Assert.Equal(2, parts.Count);
        Assert.Equal("Examples", parts[0]);
        Assert.Equal("Core", parts[1]);
    }

    [Fact]
    public void QualifiedName_ThreeSegments()
    {
        var parts = ParseQualifiedName("A.B.C");
        Assert.Equal(3, parts.Count);
        Assert.Equal(new[] { "A", "B", "C" }, parts);
    }

    // -----------------------------------------------------------------------
    // FieldDecl
    // -----------------------------------------------------------------------

    private static FieldDecl ParseFieldDecl(string source)
    {
        var tokens = Lexer.Tokenize(source).Tokens;
        return TokenParser.Parse(CommonParsers.FieldDecl, tokens);
    }

    [Fact]
    public void FieldDecl_SimpleType()
    {
        var field = ParseFieldDecl("Name: String");
        Assert.Equal("Name", field.Name);
        Assert.Equal("String", field.Type.Name);
        Assert.Empty(field.Type.TypeArgs);
    }

    [Fact]
    public void FieldDecl_GenericType()
    {
        var field = ParseFieldDecl("Items: List<Product>");
        Assert.Equal("Items", field.Name);
        Assert.Equal("List", field.Type.Name);
        Assert.Single(field.Type.TypeArgs);
        Assert.Equal("Product", field.Type.TypeArgs[0].Name);
    }

    [Fact]
    public void FieldDecl_OptionType()
    {
        var field = ParseFieldDecl("Discount: Option<Money>");
        Assert.Equal("Discount", field.Name);
        Assert.Equal("Option", field.Type.Name);
        Assert.Single(field.Type.TypeArgs);
    }

    // -----------------------------------------------------------------------
    // ParamDecl
    // -----------------------------------------------------------------------

    private static ParamDecl ParseParamDecl(string source)
    {
        var tokens = Lexer.Tokenize(source).Tokens;
        return TokenParser.Parse(CommonParsers.ParamDecl, tokens);
    }

    [Fact]
    public void ParamDecl_Simple()
    {
        var param = ParseParamDecl("order: Order");
        Assert.Equal("order", param.Name);
        Assert.Equal("Order", param.Type.Name);
    }

    [Fact]
    public void ParamDecl_GenericType()
    {
        var param = ParseParamDecl("items: List<Item>");
        Assert.Equal("items", param.Name);
        Assert.Equal("List", param.Type.Name);
        Assert.Single(param.Type.TypeArgs);
    }

    // -----------------------------------------------------------------------
    // ParamList
    // -----------------------------------------------------------------------

    private static IReadOnlyList<ParamDecl> ParseParamList(string source)
    {
        var tokens = Lexer.Tokenize(source).Tokens;
        return TokenParser.Parse(CommonParsers.ParamList, tokens);
    }

    [Fact]
    public void ParamList_TwoParams()
    {
        var pars = ParseParamList("(a: Integer, b: String)");
        Assert.Equal(2, pars.Count);
        Assert.Equal("a", pars[0].Name);
        Assert.Equal("Integer", pars[0].Type.Name);
        Assert.Equal("b", pars[1].Name);
        Assert.Equal("String", pars[1].Type.Name);
    }

    [Fact]
    public void ParamList_SingleParam()
    {
        var pars = ParseParamList("(order: Order)");
        Assert.Single(pars);
        Assert.Equal("order", pars[0].Name);
        Assert.Equal("Order", pars[0].Type.Name);
    }

    [Fact]
    public void ParamListOrEmpty_Empty()
    {
        var tokens = Lexer.Tokenize("()").Tokens;
        var pars = TokenParser.Parse(CommonParsers.ParamListOrEmpty, tokens);
        Assert.Empty(pars);
    }

    // -----------------------------------------------------------------------
    // FieldAssignment
    // -----------------------------------------------------------------------

    private static FieldAssignment ParseFieldAssignment(string source)
    {
        var tokens = Lexer.Tokenize(source).Tokens;
        return TokenParser.Parse(CommonParsers.FieldAssignment, tokens);
    }

    [Fact]
    public void FieldAssignment_SimplePath()
    {
        var fa = ParseFieldAssignment("Name: x");
        Assert.Equal(new[] { "Name" }, fa.Path);
        Assert.IsType<IdentifierExpr>(fa.Value);
    }

    [Fact]
    public void FieldAssignment_DottedPath()
    {
        var fa = ParseFieldAssignment("Audit.UpdatedAt: now");
        Assert.Equal(new[] { "Audit", "UpdatedAt" }, fa.Path);
        Assert.IsType<IdentifierExpr>(fa.Value);
    }

    [Fact]
    public void FieldAssignment_LiteralValue()
    {
        var fa = ParseFieldAssignment("Count: 42");
        Assert.Equal(new[] { "Count" }, fa.Path);
        var val = Assert.IsType<LiteralExpr>(fa.Value);
        Assert.Equal(LiteralKind.Integer, val.Kind);
    }
}
