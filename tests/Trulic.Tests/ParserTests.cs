using Xunit;
using Trulic.CodeAnalysis.Parser;
using Trulic.CodeAnalysis.Syntax;
using Pidgin;
using System.Linq;

namespace Trulic.Tests
{
    public class ParserTests
    {
        [Fact]
        public void CanParseModuleWithAliasAndFunction()
        {
            var code = @"
module MyModule

type ZipCode: String

pure MyFunc(zip: ZipCode): Boolean {
    return true
}
";
            var result = TrulicParsers.ModuleParser.ParseOrThrow(code);

            Assert.Equal("MyModule", result.Name);
            Assert.Equal(2, result.Members.Length);

            var alias = result.Members[0] as AliasDecl;
            Assert.NotNull(alias);
            Assert.Equal("ZipCode", alias.Name);
            Assert.Equal("String", alias.BaseType);

            var func = result.Members[1] as FunctionDecl;
            Assert.NotNull(func);
            Assert.Equal("MyFunc", func.Name);
            Assert.Single(func.Parameters);
            Assert.Equal("zip", func.Parameters[0].Name);
            Assert.Equal("ZipCode", func.Parameters[0].Type);
            Assert.Equal("Boolean", func.ReturnType);
            
            Assert.Single(func.Body.Statements);
            var ret = func.Body.Statements[0] as ReturnStatement;
            Assert.NotNull(ret);
        }

        [Fact]
        public void CanParseStringLiterals()
        {
            var code = @"
module Demo
pure GetMessage(): String {
    return ""Hello Trulic""
}
";
            var result = TrulicParsers.ModuleParser.ParseOrThrow(code);

            Assert.Equal("Demo", result.Name);
            Assert.Single(result.Members);

            var func = result.Members[0] as FunctionDecl;
            Assert.NotNull(func);
            Assert.Equal("GetMessage", func.Name);
            Assert.Empty(func.Parameters);
            Assert.Equal("String", func.ReturnType);
            
            Assert.Single(func.Body.Statements);
            var ret = func.Body.Statements[0] as ReturnStatement;
            Assert.NotNull(ret);
            
            var literal = ret.Expression as LiteralExpression;
            Assert.NotNull(literal);
            Assert.Equal("Hello Trulic", literal.Value);
        }
    }
}
