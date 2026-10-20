using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

public class LazyAnalysisBuildTests
{
    [Fact]
    public void BytesWithoutConstructorCalls_DoesNotRequestAnAnalysis()
    {
        var modules = FunctionOnlyModules();
        var builds = 0;
        foreach (var module in modules)
            Assert.Empty(BytesConstructorAnalyzer.Analyze(module, modules, Build));
        Assert.Equal(0, builds);

        ModuleAnalysis Build(ModuleDecl module, IReadOnlyList<ModuleDecl> scope)
        {
            builds++;
            Assert.Same(modules, scope);
            return ModuleAnalysis.BuildWithoutCallReturnTypes(module, scope);
        }
    }

    [Fact]
    public void BoundaryWithoutGovernedTypes_DoesNotRequestAnAnalysis()
    {
        var modules = FunctionOnlyModules();
        var builds = 0;
        Assert.Empty(BoundaryParserTypeAnalyzer.Analyze(modules, Build));
        Assert.Equal(0, builds);

        ModuleAnalysis Build(ModuleDecl module, IReadOnlyList<ModuleDecl> scope)
        {
            builds++;
            Assert.Same(modules, scope);
            return ModuleAnalysis.Build(module, scope);
        }
    }

    [Fact]
    public void BytesMatchingNodes_RequestOneFreshLowerOwnerPerInvocation()
    {
        var module = TrulicParser.Parse("""
            module Lazy.BytesOwners
            pure Read(): Bytes {
              let first = Bytes.FromHex("00");
              return Bytes.FromString("later");
            }
            """);
        ModuleDecl[] modules = [module];
        var owners = new List<ModuleAnalysis>();
        for (var invocation = 0; invocation < 2; invocation++)
        {
            Assert.Empty(BytesConstructorAnalyzer.Analyze(module, modules, Build));
            Assert.Equal(invocation + 1, owners.Count);
        }
        Assert.NotSame(owners[0], owners[1]);

        ModuleAnalysis Build(ModuleDecl actual, IReadOnlyList<ModuleDecl> scope)
        {
            Assert.Same(module, actual);
            Assert.Same(modules, scope);
            var owner = ModuleAnalysis.BuildWithoutCallReturnTypes(actual, scope);
            owners.Add(owner);
            return owner;
        }
    }

    [Fact]
    public void BoundaryMatchingTypes_RequestOneFreshFullOwnerPerModule()
    {
        var modules = new[] { "First", "Second" }.Select(name => TrulicParser.Parse($$"""
            module Lazy.{{name}}
            shape Box<T> { Value: T }
            shape Pair {
              Left: Box<String>
              Right: Box<Integer>
            }
            """)).ToArray();
        var owners = new List<(ModuleDecl Module, ModuleAnalysis Analysis)>();
        Assert.Empty(BoundaryParserTypeAnalyzer.Analyze(modules, Build));
        Assert.Equal(modules, owners.Select(owner => owner.Module));
        Assert.NotSame(owners[0].Analysis, owners[1].Analysis);

        ModuleAnalysis Build(ModuleDecl module, IReadOnlyList<ModuleDecl> scope)
        {
            Assert.Same(modules, scope);
            var owner = ModuleAnalysis.Build(module, scope);
            owners.Add((module, owner));
            return owner;
        }
    }

    [Theory]
    [InlineData("00", false)]
    [InlineData("zz", true)]
    public void BytesLateConstructor_PreservesTheCompleteDiagnostic(string hex, bool invalid)
    {
        var module = TrulicParser.Parse($$"""
            module Lazy.Bytes
            pure Read(): Bytes {
              let first = Bytes.FromHex("00");
              return Bytes.FromHex("{{hex}}");
            }
            """);
        var last = Descendants(module.Declarations.OfType<FunctionDecl>().Single().Body!)
            .OfType<CallExpr>().Last();
        Diagnostic[] expected = invalid
            ? [new Diagnostic(DiagnosticCodes.InvalidBytesLiteral,
                "'Bytes.FromHex(\"zz\")' is not a valid even-length hexadecimal literal.",
                DiagnosticSeverity.Error, last.Location)]
            : [];

        Assert.Equal(expected, BytesConstructorAnalyzer.Analyze(module));
    }

    [Theory]
    [InlineData("String", false)]
    [InlineData("List<String>", true)]
    public void BoundaryLateGenericType_PreservesTheCompleteDiagnostic(string argument, bool invalid)
    {
        var module = TrulicParser.Parse($$"""
            module Lazy.Boundary
            pure Read(): Integer { return 1; }
            shape Box<T> { Value: T }
            shape Good { Value: Box<String> }
            shape Last { Value: Box<{{argument}}> }
            """);
        var field = module.Declarations.OfType<ShapeDecl>().Last().Fields.Single();
        Diagnostic[] expected = invalid
            ? [new Diagnostic(DiagnosticCodes.BoundaryParserUnsupportedType,
                "Field 'Value' has type 'Box<List<String>>', whose boundary parser cannot be generated: "
                + "the generic type argument 'List<String>' is a container or type parameter, "
                + "which is not composable as an element parser.", DiagnosticSeverity.Error, field.Location)]
            : [];
        var actual = BoundaryParserTypeAnalyzer.Analyze([module]);

        Assert.Equal(expected.Select(_ => "Lazy.Boundary"), actual.Select(diagnostic => diagnostic.ModuleName));
        Assert.Equal(expected, actual.Select(diagnostic => diagnostic.Diagnostic));
    }

    private static ModuleDecl[] FunctionOnlyModules() => new[] { "First", "Second" }
        .Select(name => TrulicParser.Parse($"module Lazy.{name}\npure Read(input: Integer): Integer {{ return input + 1; }}"))
        .ToArray();

    private static IEnumerable<AstNode> Descendants(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
        foreach (var descendant in Descendants(child)) yield return descendant;
    }
}
