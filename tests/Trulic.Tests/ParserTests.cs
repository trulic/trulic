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
        [Fact]
        public void CanParseContextualFunctionWithCapabilities()
        {
            var code = @"
module MyModule

contextual ProcessPayment(amount: Decimal): Boolean using [Moment, CauseId] {
    return true
}
";
            var result = TrulicParsers.ModuleParser.ParseOrThrow(code);

            Assert.Equal("MyModule", result.Name);
            Assert.Single(result.Members);

            var func = result.Members[0] as FunctionDecl;
            Assert.NotNull(func);
            Assert.Equal("ProcessPayment", func.Name);
            Assert.Equal(FunctionKind.Contextual, func.Kind);
            Assert.Equal(2, func.Capabilities.Length);
            Assert.Equal("Moment", func.Capabilities[0]);
            Assert.Equal("CauseId", func.Capabilities[1]);
            Assert.Single(func.Parameters);
            Assert.Equal("amount", func.Parameters[0].Name);
            Assert.Equal("Decimal", func.Parameters[0].Type);
            Assert.Equal("Boolean", func.ReturnType);
        }

        [Fact]
        public void CanParseContextualFunctionWithSeedCapability()
        {
            var code = @"
module RandomModule

contextual GenerateRandomNumber(): Integer using [Seed] {
    return result
}
";
            var result = TrulicParsers.ModuleParser.ParseOrThrow(code);

            Assert.Equal("RandomModule", result.Name);
            Assert.Single(result.Members);

            var func = result.Members[0] as FunctionDecl;
            Assert.NotNull(func);
            Assert.Equal("GenerateRandomNumber", func.Name);
            Assert.Equal(FunctionKind.Contextual, func.Kind);
            Assert.Single(func.Capabilities);
            Assert.Equal("Seed", func.Capabilities[0]);
            Assert.Empty(func.Parameters);
            Assert.Equal("Integer", func.ReturnType);
        }

        [Fact]
        public void CanParseMixedPureAndContextualFunctions()
        {
            var code = @"
module MixedModule

pure Calculate(x: Integer): Integer {
    return x
}

contextual LogEvent(message: String): Boolean using [Moment, CauseId] {
    return true
}
";
            var result = TrulicParsers.ModuleParser.ParseOrThrow(code);

            Assert.Equal("MixedModule", result.Name);
            Assert.Equal(2, result.Members.Length);

            var pureFunc = result.Members[0] as FunctionDecl;
            Assert.NotNull(pureFunc);
            Assert.Equal("Calculate", pureFunc.Name);
            Assert.Equal(FunctionKind.Pure, pureFunc.Kind);
            Assert.Empty(pureFunc.Capabilities);

            var contextualFunc = result.Members[1] as FunctionDecl;
            Assert.NotNull(contextualFunc);
            Assert.Equal("LogEvent", contextualFunc.Name);
            Assert.Equal(FunctionKind.Contextual, contextualFunc.Kind);
            Assert.Equal(2, contextualFunc.Capabilities.Length);
            Assert.Equal("Moment", contextualFunc.Capabilities[0]);
            Assert.Equal("CauseId", contextualFunc.Capabilities[1]);
        }

        [Fact]
        public void CannotParsePureFunctionWithCapabilities()
        {
            var code = @"
module MyModule

pure InvalidPure(x: Integer): Integer using [Moment] {
    return x
}
";
            var ex = Assert.Throws<InvalidOperationException>(() => 
                TrulicParsers.ModuleParser.ParseOrThrow(code));
            
            Assert.Contains("Pure function 'InvalidPure' cannot declare capabilities", ex.Message);
        }

        [Fact]
        public void CannotParseContextualFunctionWithoutCapabilities()
        {
            var code = @"
module MyModule

contextual InvalidContextual(x: Integer): Integer {
    return x
}
";
            var ex = Assert.Throws<InvalidOperationException>(() => 
                TrulicParsers.ModuleParser.ParseOrThrow(code));
            
            Assert.Contains("Contextual function 'InvalidContextual' must declare at least one capability", ex.Message);
        }
    }
}
