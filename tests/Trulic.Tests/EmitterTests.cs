using Xunit;
using Trulic.Compiler;
using Trulic.CodeAnalysis.Syntax;
using System.Collections.Generic;

namespace Trulic.Tests
{
    public class EmitterTests
    {
        [Fact]
        public void TypeMapper_MapsBuiltinTypes()
        {
            var emitter = new CSharpEmitter();
            
            // Core primitives
            Assert.Equal("TrulicString", emitter.MapType("String"));
            Assert.Equal("TrulicInteger", emitter.MapType("Integer"));
            Assert.Equal("TrulicBoolean", emitter.MapType("Boolean"));
            Assert.Equal("TrulicDecimal", emitter.MapType("Decimal"));
            Assert.Equal("TrulicByte", emitter.MapType("Byte"));
            
            // Date/Time types
            Assert.Equal("TrulicDate", emitter.MapType("Date"));
            Assert.Equal("TrulicTime", emitter.MapType("Time"));
            Assert.Equal("TrulicDateTime", emitter.MapType("DateTime"));
            Assert.Equal("TrulicZonedDate", emitter.MapType("ZonedDate"));
            Assert.Equal("TrulicDuration", emitter.MapType("Duration"));
            
            // Identity types
            Assert.Equal("TrulicUuid", emitter.MapType("Uuid"));
            Assert.Equal("TrulicSeed", emitter.MapType("Seed"));
            
            // Physical unit types
            Assert.Equal("TrulicWeight", emitter.MapType("Weight"));
            Assert.Equal("TrulicLength", emitter.MapType("Length"));
            Assert.Equal("TrulicVolume", emitter.MapType("Volume"));
        }

        [Fact]
        public void TypeMapper_PreservesCustomTypes()
        {
            var emitter = new CSharpEmitter();
            
            Assert.Equal("ZipCode", emitter.MapType("ZipCode"));
            Assert.Equal("CustomType", emitter.MapType("CustomType"));
        }

        [Fact]
        public void EmitModule_GeneratesInterfaceAndStaticClass()
        {
            var emitter = new CSharpEmitter();
            var param = new Parameter("x", "Integer");
            var returnStmt = new ReturnStatement(new LiteralExpression("true"));
            var block = new Block(new[] { returnStmt });
            var func = new FunctionDecl("Add", new[] { param }, "Boolean", block);
            var module = new ModuleDecl("Test.MyModule", new TrulicNode[] { func });

            var code = emitter.EmitModule(module);

            // Should contain interface
            Assert.Contains("public interface IMyModule", code);
            
            // Should contain static class
            Assert.Contains("public static partial class MyModule", code);
            
            // Should contain namespace
            Assert.Contains("namespace Test", code);
        }

        [Fact]
        public void EmitModule_InterfaceMethodsDoNotHaveContext()
        {
            var emitter = new CSharpEmitter();
            var param = new Parameter("x", "Integer");
            var returnStmt = new ReturnStatement(new LiteralExpression("42"));
            var block = new Block(new[] { returnStmt });
            var func = new FunctionDecl("GetNumber", new[] { param }, "Integer", block);
            var module = new ModuleDecl("Test.MyModule", new TrulicNode[] { func });

            var code = emitter.EmitModule(module);

            // Interface method should NOT have TrulicContext parameter
            Assert.Contains("TrulicInteger GetNumber(TrulicInteger x);", code);
            
            // Extract interface section and verify no TrulicContext in it
            int interfaceStart = code.IndexOf("public interface IMyModule");
            int interfaceEnd = code.IndexOf("public static partial class");
            
            Assert.True(interfaceStart >= 0, "Could not find interface declaration in emitted code.");
            Assert.True(interfaceEnd > interfaceStart, "Could not find static class declaration after interface in emitted code.");
            
            string interfaceSection = code.Substring(interfaceStart, interfaceEnd - interfaceStart);
            Assert.DoesNotContain("TrulicContext", interfaceSection);
        }

        [Fact]
        public void EmitModule_StaticMethodsHaveContext()
        {
            var emitter = new CSharpEmitter();
            var param = new Parameter("x", "Integer");
            var returnStmt = new ReturnStatement(new LiteralExpression("42"));
            var block = new Block(new[] { returnStmt });
            var func = new FunctionDecl("GetNumber", new[] { param }, "Integer", block);
            var module = new ModuleDecl("Test.MyModule", new TrulicNode[] { func });

            var code = emitter.EmitModule(module);

            // Static method SHOULD have TrulicContext as first parameter
            Assert.Contains("public static TrulicInteger GetNumber(TrulicContext context, TrulicInteger x)", code);
        }

        [Fact]
        public void EmitModule_IncludesTypeAliases()
        {
            var emitter = new CSharpEmitter();
            var alias = new AliasDecl("ZipCode", "String");
            var module = new ModuleDecl("Test.MyModule", new TrulicNode[] { alias });

            var code = emitter.EmitModule(module);

            // Should contain type alias as readonly record struct
            Assert.Contains("public readonly record struct ZipCode(TrulicString Value);", code);
        }

        [Fact]
        public void EmitModule_WithMultipleFunctions()
        {
            var emitter = new CSharpEmitter();
            
            var param1 = new Parameter("x", "Integer");
            var returnStmt1 = new ReturnStatement(new LiteralExpression("42"));
            var block1 = new Block(new[] { returnStmt1 });
            var func1 = new FunctionDecl("FirstFunc", new[] { param1 }, "Integer", block1);

            var param2 = new Parameter("y", "String");
            var returnStmt2 = new ReturnStatement(new LiteralExpression("hello"));
            var block2 = new Block(new[] { returnStmt2 });
            var func2 = new FunctionDecl("SecondFunc", new[] { param2 }, "String", block2);

            var module = new ModuleDecl("MyModule", new TrulicNode[] { func1, func2 });

            var code = emitter.EmitModule(module);

            // Should contain both functions in interface
            Assert.Contains("TrulicInteger FirstFunc(TrulicInteger x);", code);
            Assert.Contains("TrulicString SecondFunc(TrulicString y);", code);
            
            // Should contain both functions in static class with context
            Assert.Contains("public static TrulicInteger FirstFunc(TrulicContext context, TrulicInteger x)", code);
            Assert.Contains("public static TrulicString SecondFunc(TrulicContext context, TrulicString y)", code);
        }
    }
}
