using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using TrulicConversion = Trulic.Compiler.Analysis.Binding.Conversion;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The no-inference gate on the emitted C# (#1241): the emitter writes every
/// type and every conversion the typing pass records, so C# checks the Trulic
/// answer and never computes its own. A Roslyn walk over each emitted
/// compilation refuses a <c>var</c>, a generic invocation without type
/// arguments, an implicitly typed lambda parameter and an implicit
/// user-defined conversion.
/// </summary>
public class EmittedCodeInferenceGateTests
{
    public static TheoryData<string> Programs()
    {
        var data = new TheoryData<string>();
        foreach (var name in EmittedProgramCorpus.Names())
            data.Add(name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void EmittedProgram_LeavesNoTypeToTheHost(string name)
    {
        var compilation = EmittedProgramCorpus.Compile(name);
        var violations = HostInference.Violations(compilation);
        if (Environment.GetEnvironmentVariable("TRULIC_INFERENCE_ORACLE") == "1")
            Assert.Equal(HostInferenceOracle.Violations(compilation), violations);
        Assert.True(violations.Count == 0,
            $"'{name}' emits C# that infers {violations.Count} type(s) or conversion(s) itself:\n"
            + string.Join("\n", violations.Take(40).Select(v => "  " + v)));
    }

    /// <summary>
    /// The conversion the emitter spells where a value lands at a slot is the
    /// one the typed table records (#1241 Design 4, review B1): where the
    /// typing pass checked the value at that slot, the table's entry is the
    /// lattice's answer for the two types, and the emitter lands the value at
    /// the slot the typing pass checked, never at another of its own.
    /// </summary>
    [Theory]
    [MemberData(nameof(Programs))]
    public void EmittedProgram_SpellsTheConversionTheTableRecords(string name)
    {
        var spelled = EmittedProgramCorpus.SpelledConversions(name);
        var wrong = TableConversions.Disagreements(spelled);
        Assert.True(wrong.Count == 0,
            $"'{name}' spells {wrong.Count} conversion(s) the typed table does not record:\n"
            + string.Join("\n", wrong.Take(40).Select(w => "  " + w)));
    }

    /// <summary>
    /// A list row's literal expectation at a list of an alias lands each
    /// element at the alias the typing pass checked it at, and the row then
    /// compares at the numeric join as before (C2-R1): <c>[1]</c> at
    /// <c>List&lt;UserId&gt;</c> and <c>[[1], [2]]</c> at
    /// <c>List&lt;List&lt;UserId&gt;&gt;</c>. The rows run and pass.
    /// </summary>
    [Theory]
    [InlineData("List<UserId>", "[1]", "")]
    [InlineData("List<List<UserId>>", "[[1], [2]]", "")]
    [InlineData("List<UserId>", "[1]", "let held = Other(); ")]
    public void AListRowsLiteral_AtAnAliasElement_LandsAtTheAlias(string type, string expected, string held)
    {
        var body = held.Length == 0 ? $"return {expected};" : held + "return held;";
        var source = $$"""
            module Gate.ListRow
            type UserId: Integer
            private pure Other(): List<Integer> { return [1]; }
            pure F(): {{type}}
              verify "row" { () == {{expected}} }
            { {{body}} }
            """;
        var spelled = EmittedProgramCorpus.SpelledConversionsOf([("Gate.ListRow.trulic", source)]);
        var wrong = TableConversions.Disagreements(spelled);
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        Assert.Equal(["row: Pass"], ListSlotElementGridTests.RunRows([source], withActual: true));
    }

    /// <summary>
    /// A list row's literal expectation at a list of a checked alias is
    /// compared as written, not built through the alias: an element the
    /// check refuses makes <c>!=</c> pass and <c>==</c> report the mismatch,
    /// as on base, rather than refusing the expectation itself (g1).
    /// </summary>
    [Fact]
    public void AListRowsLiteral_AtACheckedAlias_ComparesAsWritten()
    {
        const string source = """
            module G1
            error CountError {
              Negative
            }
            type Count: Integer
              check value >= 0 rejects CountError.Negative
              verify "neg" { (-1) rejects CountError.Negative }
              verify "pos" { (1) == Count(1) }
            pure F(): List<Count>
              verify "ne" { () != [-1] }
              verify "eqwrong" { () == [-1] }
              verify "eq" { () == [1] }
            { return [1]; }
            """;
        var rows = ListSlotElementGridTests.RunRows([source], withActual: false);
        Assert.Contains("ne: Pass", rows);
        Assert.Contains("eqwrong: Fail", rows);
        Assert.Contains("eq: Pass", rows);
        var wrong = TableConversions.Disagreements(EmittedProgramCorpus.SpelledConversionsOf([("G1.trulic", source)]));
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    /// <summary>
    /// Inside a row's list literal at a list of an alias, each value the
    /// typing pass checked at the alias is built at its base and recorded as
    /// the row rule's exemption, which states that base, not a landing at the
    /// alias; elements, call results, branch leaves and nested literals alike
    /// (h1): twelve of them. Nothing else inside the literal is exempted.
    /// </summary>
    [Fact]
    public void ARowLiteralsAliasGap_IsTheRowRulesExemption_AtTheBase()
    {
        const string source = """
            module H1
            type UserId: Integer
            type Count: Integer
            union Choice(UserId, Integer)
            private pure Mk(n: Count): Integer { return n.Value; }
            private pure Pick(c: Choice): Integer { return 1; }
            pure F(p: Boolean): List<UserId>
              verify "a" { (true) == [Mk(1), Pick(2), if (true) { 3 } else { 4 }, 1 + 1, match 1 { 1 => 5, _ => 6 }] }
            { return [1, 1, 3, 2, 5]; }
            pure G(): List<List<UserId>>
              verify "b" { () == [[Mk(1)], [Pick(2)]] }
            { return [[1], [1]]; }
            pure H(): List<Option<UserId>>
              verify "c" { () == [Some(Mk(1)), None] }
            { return [Some(1), None]; }
            """;
        var spelled = EmittedProgramCorpus.SpelledConversionsOf([("H1.trulic", source)]);
        Assert.Empty(TableConversions.Disagreements(spelled));
        var exempt = spelled.Where(e => e.ComparesAsWritten).ToList();
        Assert.Equal(12, exempt.Count);
        Assert.All(exempt, e =>
        {
            Assert.Equal("Integer", e.Target.Type.Format());
            Assert.Equal("UserId", e.Analysis.Typed.SlotAt(e.Node)!.Type.Format());
        });
        Assert.All(spelled.Where(e => !e.ComparesAsWritten), e => Assert.False(ExpressionEmitter.IsRowRuleGap(e)));
    }

    /// <summary>
    /// The row rule's exemption can go red: a disagreement of another kind
    /// inside a row's list literal (a value checked at <c>UserId</c> spelled
    /// at <c>Decimal</c>) is not marked and is reported, and an entry marked
    /// as compared as written outside the alias-versus-base gap is reported.
    /// </summary>
    [Fact]
    public void ARowLiteralsOtherDisagreement_IsStillReported()
    {
        const string source = """
            module Gate.RowRule
            type UserId: Integer
            pure F(): List<UserId>
              verify "r" { () == [7] }
            { return [7]; }
            """;
        var own = Assert.Single(EmittedProgramCorpus.SpelledConversionsOf([("Gate.RowRule.trulic", source)]),
            e => e.ComparesAsWritten);
        var (element, analysis) = (own.Node, own.Analysis);
        Assert.Equal("UserId", analysis.Typed.SlotAt(element)!.Type.Format());
        var integer = analysis.Typed.TypeOf(element)!;
        var decimalType = analysis.BuiltInType("Decimal", element.Location);
        var elsewhere = new ExpressionEmitter.SpelledConversion(
            element, integer, decimalType, Analysis.Binding.ConversionLattice.Between(integer, decimalType, analysis), false, analysis);

        List<ExpressionEmitter.SpelledConversion> spelled = [elsewhere];
        ExpressionEmitter.MarkComparedAsWritten(spelled, 0);
        Assert.False(spelled[0].ComparesAsWritten);
        Assert.Contains("lands it at `Decimal`", Assert.Single(TableConversions.Disagreements(spelled)), StringComparison.Ordinal);

        var mislabelled = Assert.Single(TableConversions.Disagreements([elsewhere with { ComparesAsWritten = true }]));
        Assert.Contains("marked as compared as written", mislabelled, StringComparison.Ordinal);

        var gap = new ExpressionEmitter.SpelledConversion(
            element, integer, integer, Analysis.Binding.Conversion.None.Instance, false, analysis);
        Assert.Single(TableConversions.Disagreements([gap]));
        Assert.Empty(TableConversions.Disagreements([gap with { ComparesAsWritten = true }]));
    }

    /// <summary>
    /// The conversion comparison can go red: a table entry that is not the
    /// lattice's answer, and a landing at a slot other than the one the table
    /// checked, are each reported; the honest entries are not.
    /// </summary>
    [Fact]
    public void ConversionComparison_RefusesAWrongEntry_AndAcceptsTheTablesOwn()
    {
        const string source = """
            module Gate.Conversions

            type Money: Decimal

            pure Charge(amount: Money): Money
              verify "same" { (1.5) == 1.5 }
            {
              return amount;
            }

            pure Total(count: Integer): Money
              verify "two" { (2) == 2 }
            {
              return Charge(count);
            }
            """;
        var module = TrulicParser.Parse(source);
        var analyses = Analysis.SemanticAnalyzer.Analyze([module]).Analyses!;
        var analysis = analyses.For(analyses.Modules[0]);
        var total = module.Declarations.OfType<Ast.FunctionDecl>().Single(f => f.Name == "Total");
        var call = (Ast.CallExpr)((Ast.ReturnStatement)total.Body!.Statements[0]).Value;
        var argument = call.Arguments[0];
        var integer = analysis.Typed.TypeOf(argument)!;
        var money = analysis.Typed.SlotAt(argument)!;
        var honest = analysis.Typed.ConversionAt(argument);
        Assert.IsType<Analysis.Binding.Conversion.Path>(honest);

        Assert.Empty(TableConversions.Disagreements(
            [new ExpressionEmitter.SpelledConversion(argument, integer, money, honest, true, analysis)]));

        var corrupt = new Analysis.Binding.Conversion.ToAlias(1);
        var wrong = Assert.Single(TableConversions.Disagreements(
            [new ExpressionEmitter.SpelledConversion(argument, integer, money, corrupt, true, analysis)]));
        Assert.Contains("records ToAlias", wrong, StringComparison.Ordinal);

        var elsewhere = Assert.Single(TableConversions.Disagreements(
            [new ExpressionEmitter.SpelledConversion(argument, integer, integer, Analysis.Binding.Conversion.None.Instance, false, analysis)]));
        Assert.Contains("lands it at `Integer`", elsewhere, StringComparison.Ordinal);
    }

    /// <summary>
    /// The walk can go red: each refused form, written by hand, is reported
    /// with its kind, and the spelled form of each is not.
    /// </summary>
    [Fact]
    public void Walker_RefusesEachInferredForm_AndAcceptsItsSpelledForm()
    {
        const string inferred = """
            using System.Linq;
            public sealed record Age(long Value)
            {
                public static implicit operator long(Age self) => self.Value;
            }
            public static class C
            {
                public static long M(Age age, long[] xs)
                {
                    var a = 1L;
                    long b = age;
                    var picked = xs.Select(x => x + a).ToArray();
                    return b + picked.Length;
                }
            }
            """;
        const string spelled = """
            using System.Linq;
            public sealed record Age(long Value)
            {
                public static implicit operator long(Age self) => self.Value;
            }
            public static class C
            {
                public static long M(Age age, long[] xs)
                {
                    long a = 1L;
                    long b = age.Value;
                    long[] picked = Enumerable.ToArray<long>(Enumerable.Select<long, long>(xs, (long x) => x + a));
                    long c = (long)age;
                    return b + c + picked.Length;
                }
            }
            """;

        var kinds = HostInference.Violations(Compile(inferred)).Select(v => v.Kind).ToList();
        Assert.Equal(2, kinds.Count(k => k == "var"));
        Assert.Equal(1, kinds.Count(k => k == "implicit-conversion"));
        Assert.Equal(2, kinds.Count(k => k == "generic-inference"));
        Assert.Equal(1, kinds.Count(k => k == "untyped-lambda-parameter"));
        Assert.Equal(6, kinds.Count);

        Assert.Empty(HostInference.Violations(Compile(spelled)));
    }

    /// <summary>
    /// A type parameter named outside the declaration that declares it (a
    /// payload of a generic union spelled at its open <c>T</c>, #1241 D2) is
    /// refused as <c>open-type-parameter</c>; the same name inside its
    /// declaration is not.
    /// </summary>
    [Fact]
    public void Walker_RefusesAnOpenTypeParameterOutsideItsDeclaration()
    {
        const string source = """
            using System.Collections.Generic;
            public sealed record Bag<T>(List<T> Xs);
            public static class C
            {
                public static Bag<long> M() => new Bag<long>(new List<T>());
            }
            """;
        var compilation = RoslynReferences.CreateCompilation([CSharpSyntaxTree.ParseText(source)], nrtStrict: true);
        Assert.Equal(HostInferenceOracle.Violations(compilation), HostInference.Violations(compilation));
        var violation = Assert.Single(HostInference.Violations(compilation));
        Assert.Equal("open-type-parameter", violation.Kind);
        Assert.Equal("T", violation.Text);
    }

    [Fact]
    public void Operations_PreserveOrderedViolationsAcrossExecutableRoots()
    {
        const string source = """
            using System;
            public sealed record Age(long Value)
            {
                public static implicit operator long(Age self) => self.Value;
            }
            public class C
            {
                private static Age age = new Age(1);
                private long field = age;
                public long Property { get; } = age;
                public long Arrow => age;
                public long Accessor { get { return age; } }
                public C() { field = age; }
                public long M(bool flag)
                {
                    long nested = flag ? (age) : age;
                    long wrapped = ((age));
                    Func<long> lambda = () => age;
                    long[] array = new long[] { age, (long)age };
                    return nested + wrapped + lambda() + array[0];
                }
            }
            """;
        var compilation = Compile(source);
        var expected = HostInferenceOracle.Violations(compilation);
        Assert.Equal(11, expected.Count);
        Assert.All(expected, v => Assert.Equal("implicit-conversion", v.Kind));
        Assert.Equal(expected, HostInference.Violations(compilation));
        var excluded = compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Single(),
            CSharpSyntaxTree.ParseText(source, path: HostInference.HostImplementationPrefix + "fixture.cs"));
        Assert.Empty(HostInference.Violations(excluded));
    }

    [Fact]
    public void Operations_DoNotQueryExplicitConversions()
    {
        var compilation = Compile("""
            public record Age(long Value)
            {
                public static implicit operator long(Age age) => age.Value;
                public static long M(Age age) => (long)age;
            }
            """);
        var tree = compilation.SyntaxTrees.Single();
        Assert.Empty(HostInference.ConversionCandidates(tree.GetRoot(), compilation.GetSemanticModel(tree)));
    }

    [Theory]
    [InlineData("x + 1", "AddExpression")]
    [InlineData("x", "IdentifierName")]
    public void Operations_RejectAnUncoveredExecutableRoot(string argument, string kind)
    {
        var tree = CSharpSyntaxTree.ParseText($"class C(int x) : B({argument}) {{}} class B(int x) {{}}");
        var compilation = RoslynReferences.CreateCompilation([tree], nrtStrict: true);
        var error = Assert.Throws<InvalidOperationException>(() => HostInference.Violations(compilation));
        Assert.Equal($"Uncovered executable syntax: {kind}", error.Message);
    }

    private static CSharpCompilation Compile(string source)
    {
        var compilation = RoslynReferences.CreateCompilation([CSharpSyntaxTree.ParseText(source)], nrtStrict: true);
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Equal(HostInferenceOracle.Violations(compilation), HostInference.Violations(compilation));
        return compilation;
    }
}

/// <summary>One place in emitted C# where the host infers a type or a
/// conversion.</summary>
internal sealed record HostInferenceViolation(string Kind, string File, int Line, string Text)
{
    public override string ToString() => $"{Kind} {File}:{Line}: {Text}";
}

/// <summary>The Roslyn walk the no-inference gate reads.</summary>
internal static class HostInference
{
    /// <summary>The path prefix of an extern module's hand-written host
    /// implementation in a corpus compilation, which the walk does not judge.</summary>
    public const string HostImplementationPrefix = "host-impl:";

    public static IReadOnlyList<HostInferenceViolation> Violations(CSharpCompilation compilation)
    {
        var violations = new List<HostInferenceViolation>();
        // Every type parameter name an emitted declaration declares; one that
        // binds to nothing was named outside the declaration.
        var parameters = compilation.SyntaxTrees
            .SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<TypeParameterSyntax>())
            .Select(parameter => parameter.Identifier.Text)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees.Where(tree =>
                     !tree.FilePath.StartsWith(HostImplementationPrefix, StringComparison.Ordinal)))
        {
            var model = compilation.GetSemanticModel(tree);
            var candidates = ConversionCandidates(tree.GetRoot(), model);
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                var kind = node is IdentifierNameSyntax open
                    && parameters.Contains(open.Identifier.Text)
                    && model.GetSymbolInfo(open).Symbol is null
                    && model.GetTypeInfo(open).Type is null or IErrorTypeSymbol
                        ? "open-type-parameter"
                        : Classify(node, model, candidates);
                if (kind is null) continue;
                var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                var text = node.ToString().ReplaceLineEndings(" ");
                violations.Add(new HostInferenceViolation(
                    kind, Path.GetFileName(tree.FilePath), line, text.Length > 120 ? text[..120] : text));
            }
        }
        return violations;
    }

    private static string? Classify(SyntaxNode node, SemanticModel model, HashSet<SyntaxNode> candidates)
    {
        switch (node)
        {
            case IdentifierNameSyntax { IsVar: true } name when IsTypePosition(name):
                return "var";
            case VarPatternSyntax:
                return "var";
            case InvocationExpressionSyntax invocation:
                return model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { IsGenericMethod: true } method
                       && !WritesTypeArguments(invocation.Expression)
                       && method.TypeArguments.Length > 0
                    ? "generic-inference"
                    : null;
            case ParameterSyntax { Type: null, Parent: ParameterListSyntax { Parent: ParenthesizedLambdaExpressionSyntax } }:
            case ParameterSyntax { Type: null, Parent: SimpleLambdaExpressionSyntax }:
                return "untyped-lambda-parameter";
            case ExpressionSyntax expression when expression.Parent is not CastExpressionSyntax && candidates.Contains(expression):
                var conversion = model.GetConversion(expression);
                return conversion.IsUserDefined && conversion.IsImplicit ? "implicit-conversion" : null;
            default:
                return null;
        }
    }

    internal static HashSet<SyntaxNode> ConversionCandidates(SyntaxNode root, SemanticModel model)
    {
        var candidates = new HashSet<SyntaxNode>();
        var roots = root.DescendantNodes().Where(IsOperationRoot)
            .Where(node => node is not EqualsValueClauseSyntax || !node.Ancestors().Any(a => a is StatementSyntax))
            .Where(node => node is not ArrowExpressionClauseSyntax || node.Parent is not BaseMethodDeclarationSyntax and not AccessorDeclarationSyntax)
            .ToHashSet();
        foreach (var expression in root.DescendantNodes().OfType<ExpressionSyntax>())
        {
            if (expression is OmittedArraySizeExpressionSyntax || expression.AncestorsAndSelf().Any(roots.Contains)) continue;
            if (expression is TypeSyntax && model.GetOperation(expression) is null) continue;
            throw new InvalidOperationException($"Uncovered executable syntax: {expression.Kind()}");
        }
        var visited = new HashSet<IOperation>();
        foreach (var syntax in roots)
        {
            var operation = model.GetOperation(syntax);
            if (operation is null)
            {
                if (syntax is BaseMethodDeclarationSyntax { Body: null, ExpressionBody: null }
                    or AccessorDeclarationSyntax { Body: null, ExpressionBody: null }) continue;
                throw new InvalidOperationException($"No operation for executable root: {syntax.Kind()}");
            }
            while (operation.Parent is { } parent) operation = parent;
            Visit(operation);
        }
        return candidates;

        void Visit(IOperation operation)
        {
            if (!visited.Add(operation)) return;
            if (operation is IConversionOperation { IsImplicit: true, Conversion.IsUserDefined: true })
            {
                Add(operation.Syntax);
                foreach (var child in operation.ChildOperations) Add(child.Syntax);
            }
            foreach (var child in operation.ChildOperations) Visit(child);
        }

        void Add(SyntaxNode syntax)
        {
            candidates.Add(syntax);
            while (syntax.Parent is ParenthesizedExpressionSyntax parent)
            {
                candidates.Add(parent);
                syntax = parent;
            }
        }
    }

    private static bool IsOperationRoot(SyntaxNode node) => node is
        BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or EqualsValueClauseSyntax
        or ArrowExpressionClauseSyntax or AttributeSyntax or GlobalStatementSyntax;

    private static bool IsTypePosition(IdentifierNameSyntax name) => name.Parent switch
    {
        VariableDeclarationSyntax declaration => declaration.Type == name,
        DeclarationExpressionSyntax declaration => declaration.Type == name,
        ForEachStatementSyntax loop => loop.Type == name,
        _ => false,
    };

    private static bool WritesTypeArguments(ExpressionSyntax target) => target switch
    {
        GenericNameSyntax => true,
        MemberAccessExpressionSyntax { Name: GenericNameSyntax } => true,
        MemberBindingExpressionSyntax { Name: GenericNameSyntax } => true,
        _ => false,
    };
}

/// <summary>The comparison of each conversion the emitter spelled with the
/// typed table's entry at the same value (review B1).</summary>
internal static class TableConversions
{
    public static IReadOnlyList<string> Disagreements(IEnumerable<ExpressionEmitter.SpelledConversion> spelled)
    {
        var wrong = new List<string>();
        foreach (var entry in spelled)
        {
            var typed = entry.Analysis.Typed;
            var at = $"`{TrulicExpressionFormatter.Format(entry.Node)}` at "
                + $"{entry.Node.Location.Line}:{entry.Node.Location.Column}";
            if (entry.ComparesAsWritten)
            {
                // The row rule's exemption covers one gap only: the value is
                // built at the base of the alias the typing pass checked.
                if (!ExpressionEmitter.IsRowRuleGap(entry))
                    wrong.Add($"{at}: marked as compared as written, but `{entry.Target.Type.Format()}` is not the "
                        + $"base of the alias the typing pass checked it at"
                        + (typed.SlotAt(entry.Node) is { } checkedAt ? $" (`{checkedAt.Type.Format()}`)" : ""));
                continue;
            }
            if (entry.FromTable)
            {
                var lattice = Analysis.Binding.ConversionLattice.Between(entry.Source, entry.Target, entry.Analysis);
                if (!SameConversion(entry.Conversion, lattice))
                    wrong.Add($"{at}: the table records {Name(entry.Conversion)} from `{entry.Source.Type.Format()}` "
                        + $"to `{entry.Target.Type.Format()}`, the lattice {Name(lattice)}");
                continue;
            }
            if (typed.SlotAt(entry.Node) is { } slot && !Analysis.ModuleAnalysis.SameType(slot, entry.Target)
                && typed.TypeOf(entry.Node) is { } type && Analysis.ModuleAnalysis.SameType(type, entry.Source))
                wrong.Add($"{at}: the typing pass checked it at `{slot.Type.Format()}`, the emitter lands it at "
                    + $"`{entry.Target.Type.Format()}`");
        }
        return wrong;
    }

    private static bool SameConversion(TrulicConversion? left, TrulicConversion? right) => (left, right) switch
    {
        (TrulicConversion.ToCase leftCase, TrulicConversion.ToCase rightCase) =>
            leftCase.Case == rightCase.Case && Analysis.ModuleAnalysis.SameType(leftCase.Union, rightCase.Union),
        (TrulicConversion.ToTrait leftTrait, TrulicConversion.ToTrait rightTrait) =>
            Analysis.ModuleAnalysis.SameType(leftTrait.Trait, rightTrait.Trait),
        (TrulicConversion.Path leftPath, TrulicConversion.Path rightPath) =>
            SameConversion(leftPath.First, rightPath.First) && SameConversion(leftPath.Then, rightPath.Then),
        _ => Equals(left, right),
    };

    private static string Name(TrulicConversion? conversion) =>
        conversion?.ToString() ?? "no conversion";
}

/// <summary>
/// The programs whose emitted C# the no-inference gate walks: the shipped
/// examples, the stdlib, the dogfooded policy modules, each codegen snapshot,
/// each probe that analysis accepts, and each documentation block that carries
/// the <c>emit</c> flag.
/// </summary>
internal static class EmittedProgramCorpus
{
    private static readonly Lazy<IReadOnlyDictionary<string, IReadOnlyList<(string Path, string Source)>>> All =
        new(Build);

    public static IEnumerable<string> Names() => All.Value.Keys.OrderBy(k => k, StringComparer.Ordinal);

    public static CSharpCompilation Compile(string name)
    {
        var sources = All.Value[name];
        var modules = sources.Select(s => TrulicParser.Parse(s.Source)).ToList();
        var analysis = Analysis.SemanticAnalyzer.Analyze(modules);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        var emitted = CodeGenPipeline.EmitProject(modules, sources.Select(s => s.Path).ToList()).ToList();
        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        // An extern module's host implementation is compiled beside it, as
        // the verify pipeline does; it is hand-written, so the walk skips it.
        var root = GoldenFile.RepoRoot();
        foreach (var (module, (path, _)) in modules.Zip(sources))
        {
            foreach (var impl in module.ImplPaths)
            {
                var file = Path.Combine(root, Path.GetDirectoryName(path) ?? "", impl);
                trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: HostInference.HostImplementationPrefix + impl));
            }
        }
        var compilation = RoslynReferences.CreateCompilation(trees, nrtStrict: true);
        // The walk classifies a generic call and a conversion by their bound
        // symbols, so a program the host refuses would hide both (review N5).
        var errors = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.ToString())
            .ToList();
        Assert.True(errors.Count == 0, $"{name} does not compile:\n" + string.Join("\n", errors.Take(10)));
        return compilation;
    }

    /// <summary>Every conversion the emitter spells for <paramref name="name"/>
    /// where a value lands at a slot.</summary>
    public static IReadOnlyList<ExpressionEmitter.SpelledConversion> SpelledConversions(string name) =>
        SpelledConversionsOf(All.Value[name]);

    /// <summary>The conversions the emitter spells for these sources.</summary>
    public static IReadOnlyList<ExpressionEmitter.SpelledConversion> SpelledConversionsOf(
        IReadOnlyList<(string Path, string Source)> sources)
    {
        var modules = sources.Select(s => TrulicParser.Parse(s.Source)).ToList();
        ExpressionEmitter.SpelledConversions = [];
        try
        {
            _ = CodeGenPipeline.EmitProject(modules, sources.Select(s => s.Path).ToList()).ToList();
            return ExpressionEmitter.SpelledConversions;
        }
        finally
        {
            ExpressionEmitter.SpelledConversions = null;
        }
    }

    private static Dictionary<string, IReadOnlyList<(string Path, string Source)>> Build()
    {
        var root = GoldenFile.RepoRoot();
        var programs = new Dictionary<string, IReadOnlyList<(string Path, string Source)>>(StringComparer.Ordinal);

        void AddFiles(string name, IEnumerable<string> files) =>
            programs[name] = files.OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => (Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText(f)))
                .ToList();

        AddFiles("examples", Directory.GetFiles(Path.Combine(root, "examples"), "*.trulic")
            .Where(f => !f.EndsWith("MutationUnderConstrained.trulic", StringComparison.Ordinal)));
        AddFiles("stdlib", Directory.GetFiles(Path.Combine(root, "stdlib"), "*.trulic"));
        foreach (var project in new[] { "Trulic.Compiler", "Trulic.Verification", "Trulic.Verification.Execution", "Trulic.Lsp", "Trulic.Cli" })
        {
            var dir = Path.Combine(root, "src", project);
            var files = Directory.GetFiles(dir, "*.trulic", SearchOption.AllDirectories)
                .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                .ToList();
            if (files.Count > 0) AddFiles("dogfood:" + project, files);
        }
        foreach (var file in Directory.GetFiles(
                     Path.Combine(root, "src", "Trulic.Compiler.Tests", "CodeGen", "Snapshots"), "*.trulic"))
            AddFiles("snapshot:" + Path.GetFileNameWithoutExtension(file), [file]);
        foreach (var dir in Directory.GetDirectories(Path.Combine(root, "src", "Trulic.Compiler.Tests.E2E", "probes")))
        {
            var manifest = File.ReadAllText(Path.Combine(dir, "expected.txt"));
            if (manifest.Contains("status: clean", StringComparison.Ordinal))
                AddFiles("probe:" + Path.GetFileName(dir), Directory.GetFiles(dir, "*.trulic"));
        }
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "docs"), "*.md", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}generated{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                     .Append(Path.Combine(root, "README.md")))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            foreach (var snippet in DocSnippetExtractor.Extract(relative, File.ReadAllText(file)))
            {
                if (!snippet.RequiresEmit || snippet.IsIgnored) continue;
                programs[$"doc:{relative}#{snippet.BlockIndex}"] =
                    [($"{relative}#{snippet.BlockIndex}.trulic", DocSnippetChecker.Prepare(snippet.Code))];
            }
        }
        return programs;
    }
}
