using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class SemanticAnalysisOwnershipTests
{
    [Fact]
    public void OwnerSet_KeepsItsOrderedSnapshotAndIndependentEditedOwners()
    {
        var shared = TrulicParser.Parse("module Ownership.Shared pure Make(): Integer { return 1; }");
        var module = TrulicParser.Parse("""
            module Ownership.App
            import Ownership.Shared { Make }
            pure Read(): Integer { return Make(); }
            """);
        ModuleDecl[] scope = [shared, module];
        var owner = ModuleAnalysisSet.Build(scope);
        var independent = ModuleAnalysisSet.Build(scope);
        var call = Descendants(module.Declarations.OfType<FunctionDecl>().Single().Body!).OfType<CallExpr>().Single();
        AssertScope(scope, owner.Modules);
        Assert.Same(owner.For(module), owner.For(module));
        Assert.NotSame(owner.For(module), independent.For(module));
        Assert.Equal("Integer", owner.For(module).CallReturnTypeName(call.Target));
        var changed = TrulicParser.Parse("module Ownership.Shared pure Make(): String { return \"changed\"; }");
        scope[0] = changed;
        var edited = ModuleAnalysisSet.Build(scope);
        AssertScope(new[] { shared, module }, owner.Modules);
        AssertScope(scope, edited.Modules);
        Assert.Same(shared, owner.Modules[0]);
        Assert.Equal("Integer", owner.For(module).CallReturnTypeName(call.Target));
        Assert.Equal("String", edited.For(module).CallReturnTypeName(call.Target));
        Assert.NotSame(owner.For(module), edited.For(module));
        Assert.Throws<ArgumentException>(() => owner.For(changed));
        Assert.Throws<ArgumentException>(() => edited.For(shared));
        var reversed = ModuleAnalysisSet.Build(new[] { module, shared });
        AssertScope(new[] { module, shared }, reversed.Modules);
        Assert.Equal("Integer", reversed.For(module).CallReturnTypeName(call.Target));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnerHandoff_PreservesPublicAdapterDiagnostics(bool taint)
    {
        var module = TrulicParser.Parse("""
            module Ownership.App
            pure Inc(n: Integer): Integer
              verify "increment" { (1) == 2 }
            { return n + 1; }
            """);
        ModuleDecl[] scope = [module];
        Assert.Empty(SemanticAnalyzer.Analyze(scope).Diagnostics);
        var tables = Tables(scope);
        var owner = ModuleAnalysisSet.Build(scope);
        var fresh = taint
            ? TaintAnalyzer.Analyze(module, tables[module.Name], tables, scope)
            : IntegerRangeAnalyzer.Analyze(module, scope);
        var reused = Analyze(taint, module, tables, owner);
        Assert.Equal(JsonSerializer.Serialize(fresh), JsonSerializer.Serialize(reused));
        Assert.Empty(reused);
        Assert.Same(owner.For(module), owner.For(module));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnerHandoff_RejectsForeignAndReparsedModules(bool taint)
    {
        var module = TrulicParser.Parse("module Ownership.App");
        var sibling = TrulicParser.Parse("module Ownership.Shared");
        ModuleDecl[] scope = [module, sibling];
        var tables = Tables(scope);
        var owner = ModuleAnalysisSet.Build(scope);
        ModuleDecl[] foreign = [module with { }, TrulicParser.Parse("module Ownership.App"), sibling with { }];
        Assert.Equal(3, foreign.Length);
        foreach (var replacement in foreign)
        {
            var exception = Assert.Throws<ArgumentException>(() => Analyze(taint, replacement, tables, owner));
            Assert.Equal("module", exception.ParamName);
            Assert.StartsWith("The module does not belong to this analysis run.", exception.Message);
        }
        Assert.Equal("owner", Assert.Throws<ArgumentNullException>(() =>
            Analyze(taint, module, tables, null!)).ParamName);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void IntegerRange_PrimedOwnerPreservesForeignAliasesAndCompleteDiagnostics(bool reverse, bool invalid)
    {
        var shared = TrulicParser.Parse("module Ownership.Shared type Count: Integer shape Box { Value: Count }");
        var literal = invalid ? "99999999999999999999999999" : "2";
        var module = TrulicParser.Parse($$"""
            module Ownership.App
            import Ownership.Shared as Lib { Box }
            type Count: String
            pure Read(box: Box): Boolean
              verify "read" { (Lib.Box { Value: 1 }) == true }
            { return box.Value < {{literal}}; }
            """);
        ModuleDecl[] scope = [shared, module];
        var pipeline = SemanticAnalyzer.Analyze(scope);
        if (!invalid) Assert.Empty(pipeline.Diagnostics);
        else Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange,
            Assert.Single(pipeline.Diagnostics, d => d.Severity == DiagnosticSeverity.Error).Code);
        var rewritten = Rewrite(scope);
        module = rewritten[1];
        var owners = ModuleAnalysisSet.Build(rewritten);
        var owner = owners.For(module);
        Prime(module, rewritten, Tables(scope), owner, reverse);
        var foreign = AssertForeignAlias(rewritten[0], module, owner, "Integer");
        var before = TypeSnapshot(module, owner);
        var fresh = IntegerRangeAnalyzer.Analyze(module, rewritten);
        var reused = IntegerRangeAnalyzer.AnalyzeWithOwner(module, owners);
        Assert.Equal(JsonSerializer.Serialize(fresh), JsonSerializer.Serialize(reused));
        if (invalid)
        {
            var diagnostic = Assert.Single(reused);
            Assert.Equal(DiagnosticCodes.IntegerCheckOutOfRange, diagnostic.Code);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.True(diagnostic.Location.Line > 0 && diagnostic.Location.Column > 0);
        }
        else Assert.Empty(reused);
        Assert.Equal(before, TypeSnapshot(module, owner));
        Assert.Same(foreign, owner.BindType(rewritten[0].Declarations.OfType<ShapeDecl>().Single().Fields[0].Type));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Taint_PrimedOwnerPreservesForeignUpdatesAndFreshSessionDiagnostics(bool reverse, bool leaks)
    {
        var shared = TrulicParser.Parse("""
            module Ownership.Shared
            type Count: Integer
            tag PII propagates
            tag Public
            shape Box {
              Value: Count
              @PII Secret: String
              Note: String
            }
            """);
        var field = leaks ? "Secret" : "Note";
        var text = leaks ? "secret" : "note";
        var module = TrulicParser.Parse($$"""
            module Ownership.App
            import Ownership.Shared as Lib { Box, PII, Public }
            type Count: String
            pure Update(box: Box): Box
              verify "update" {
                (Lib.Box { Value: 1, Secret: "secret", Note: "note" }) == Lib.Box { Value: 1, Secret: "secret", Note: "{{text}}" }
              }
            { return box with { Note: box.{{field}} }; }
            pure Read(box: Box): @Public String
              verify "read" { (Lib.Box { Value: 1, Secret: "secret", Note: "note" }) == "{{text}}" }
            { return box.{{field}}; }
            """);
        ModuleDecl[] scope = [shared, module];
        var pipeline = SemanticAnalyzer.Analyze(scope);
        if (!leaks) Assert.Empty(pipeline.Diagnostics);
        else
        {
            Assert.Equal(new[] { DiagnosticCodes.TagPropagationViolation, DiagnosticCodes.TagDeclassificationViolation },
                pipeline.Diagnostics.Select(diagnostic => diagnostic.Code));
        }
        var tables = Tables(scope);
        var rewritten = Rewrite(scope);
        module = rewritten[1];
        var owners = ModuleAnalysisSet.Build(rewritten);
        var owner = owners.For(module);
        Prime(module, rewritten, tables, owner, reverse);
        var foreign = AssertForeignAlias(rewritten[0], module, owner, "Integer");
        var before = TypeSnapshot(module, owner);
        var fresh = TaintAnalyzer.Analyze(module, tables[module.Name], tables, rewritten);
        var reused = TaintAnalyzer.AnalyzeWithOwner(module, tables[module.Name], tables, owners);
        Assert.Equal(JsonSerializer.Serialize(fresh), JsonSerializer.Serialize(reused));
        Assert.Equal(JsonSerializer.Serialize(reused), JsonSerializer.Serialize(
            TaintAnalyzer.AnalyzeWithOwner(module, tables[module.Name], tables, owners)));
        if (leaks)
        {
            Assert.Equal(new[] { DiagnosticCodes.TagPropagationViolation, DiagnosticCodes.TagDeclassificationViolation },
                reused.Select(diagnostic => diagnostic.Code));
            Assert.Equal(new[] { DiagnosticSeverity.Warning, DiagnosticSeverity.Error },
                reused.Select(diagnostic => diagnostic.Severity));
            Assert.All(reused, diagnostic => Assert.True(diagnostic.Location.Line > 0 && diagnostic.Location.Column > 0));
        }
        else Assert.Empty(reused);
        Assert.Equal(before, TypeSnapshot(module, owner));
        Assert.Same(foreign, owner.BindType(rewritten[0].Declarations.OfType<ShapeDecl>().Single().Fields[0].Type));
    }

    private static IReadOnlyList<Diagnostic> Analyze(bool taint, ModuleDecl module,
        Dictionary<string, SymbolTable> tables, ModuleAnalysisSet owner) =>
        taint ? TaintAnalyzer.AnalyzeWithOwner(module, tables[module.Name], tables, owner)
            : IntegerRangeAnalyzer.AnalyzeWithOwner(module, owner);

    private static Dictionary<string, SymbolTable> Tables(IReadOnlyList<ModuleDecl> scope)
    {
        var tables = scope.ToDictionary(module => module.Name, module =>
        {
            var table = new SymbolTable(module.Name);
            table.Register(module);
            return table;
        }, StringComparer.Ordinal);
        foreach (var module in scope)
            foreach (var import in module.Imports)
                tables[module.Name].ImportFrom(tables[import.ModulePath], import);
        return tables;
    }

    private static ModuleDecl[] Rewrite(IReadOnlyList<ModuleDecl> scope)
    {
        var tables = Tables(scope);
        var lookup = UfcsRewriter.BuildModuleLookup(scope);
        var emits = UfcsRewriter.BuildCalleeEmits(scope);
        return scope.Select(module => UfcsRewriter.RewriteModule(
            module, tables[module.Name], scope, lookup, calleeEmits: emits)).ToArray();
    }

    private static void Prime(ModuleDecl module, IReadOnlyList<ModuleDecl> scope,
        Dictionary<string, SymbolTable> tables, ModuleAnalysis owner, bool reverse)
    {
        Action[] queries =
        [
            () => new TypeChecker(tables[module.Name], scope, tables, owner).Check(module),
            () => new ContractValidator(tables[module.Name]).Validate(module, owner),
            () => IntrinsicOperations.Collect(module, owner),
            () => ExpressionTypes.NumericListElementTargets(module, owner),
            () => ExpressionTypes.ForEmission(module, owner),
            () => ExpressionTypes.AliasCallsForEmission(module, owner),
        ];
        foreach (var query in reverse ? queries.Reverse() : queries)
            query();
    }

    private static BoundType AssertForeignAlias(ModuleDecl shared, ModuleDecl module, ModuleAnalysis owner, string baseType)
    {
        var field = shared.Declarations.OfType<ShapeDecl>().Single().Fields[0].Type;
        var foreign = Assert.IsType<BoundType>(owner.BindType(field));
        Assert.Equal(new BoundTypeIdentity.Declared(shared.Name, "Count"), foreign.Identity);
        Assert.Equal(new BoundTypeIdentity.BuiltIn(baseType), owner.ResolveBaseType(foreign)?.Base.Identity);
        var local = owner.BindType(TypeRef.Simple("Count", new SourceLocation(0, 0)))!;
        Assert.Equal(new BoundTypeIdentity.Declared(module.Name, "Count"), local.Identity);
        Assert.Equal(new BoundTypeIdentity.BuiltIn("String"), owner.ResolveBaseType(local)?.Base.Identity);
        return foreign;
    }

    private static string TypeSnapshot(ModuleDecl module, ModuleAnalysis owner) =>
        string.Join("\n", ExpressionTypes.ForEmission(module, owner)
            .OrderBy(pair => pair.Key.ToString(), StringComparer.Ordinal)
            .Select(pair => pair.Key + "=" + pair.Value.Type.Format() + "|" + pair.Value.Identity));

    private static void AssertScope(ModuleDecl[] expected, IReadOnlyList<ModuleDecl> actual)
    {
        Assert.Equal(expected.Length, actual.Count);
        for (var index = 0; index < expected.Length; index++)
            Assert.Same(expected[index], actual[index]);
    }

    private static IEnumerable<AstNode> Descendants(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
        foreach (var descendant in Descendants(child)) yield return descendant;
    }
}
