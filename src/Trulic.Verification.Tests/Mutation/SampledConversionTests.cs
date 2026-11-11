using System.Numerics;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Conversion = Trulic.Compiler.Analysis.Binding.Conversion;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;
using Trulic.Verification.Internal;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Mutation;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Mutation;

public class SampledConversionTests
{
    private static readonly string ProbeSource = File.ReadAllText(Path.Combine(Trulic.Testing.GoldenFile.RepoRoot(),
        "src/Trulic.Compiler.Tests.E2E/probes/1285-sampled-call-conversion/original.trulic"));

    private static ModuleDecl Parse(string source)
    {
        var module = TrulicParser.Parse(source);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([module]).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        return module;
    }

    private static Trulic.Runtime.Rational Execute(ModuleDecl module, long input, params ModuleDecl[] imports)
        => Assert.IsType<Trulic.Runtime.Rational>(ExecuteValue(module, input, imports));

    private static object ExecuteValue(ModuleDecl module, long input, params ModuleDecl[] imports)
    {
        ModuleDecl[] modules = [.. imports, module];
        Assert.DoesNotContain(SemanticAnalyzer.Analyze(modules).Diagnostics,
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var trees = modules.SelectMany(parsed => CSharpEmitter.Emit(parsed, modules))
            .Select(source => CSharpSyntaxTree.ParseText(source.SourceText, path: source.HintName));
        var compilation = CSharpCompilation.Create("Conversion_" + Guid.NewGuid().ToString("N"), trees,
            VerificationPipeline.BuildReferences(), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        var emitted = compilation.Emit(pe);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        var assembly = Assembly.Load(pe.ToArray());
        var function = Assert.Single(assembly.GetTypes().SelectMany(type => type.GetMethods()), method => method.Name == "Compute");
        return function.Invoke(null, [input])!;
    }

    private static EquivalenceAssessment Compare(ModuleDecl original, ModuleDecl candidate,
        IEquivalenceProver? prover = null, params ModuleDecl[] imports)
    {
        ModuleDecl[] modules = [.. imports, original];
        foreach (var module in new[] { original, candidate })
            Assert.DoesNotContain(SemanticAnalyzer.Analyze([.. imports, module]).Diagnostics,
                diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var variant = new MutationVariant(candidate, original.Name + ".Compute", MutationOp.ArithmeticSwap,
            new SourceLocation(8, 1), null, "+", "-");
        return new EquivalenceChecker(prover).Check(original, modules, variant, default);
    }

    private sealed class RefusingProver : IEquivalenceProver
    {
        public EquivalenceAssessment Check(ModuleDecl module, IReadOnlyList<ModuleDecl> modules,
            MutationVariant variant, CancellationToken cancellationToken) => EquivalenceAssessment.Refused("TRULIC3015", "solver unknown");
    }

    [Fact]
    public void CallWidening_DoesNotInventASharedIntegerOverflow()
    {
        var original = Parse(ProbeSource);
        var candidate = Parse(ProbeSource.Replace("Wide(n) + 1.0", "Wide(n) - 1.0", StringComparison.Ordinal));
        Assert.Equal(9223372036854775808m, Execute(original, long.MaxValue));
        Assert.Equal(9223372036854775806m, Execute(candidate, long.MaxValue));
        var result = Compare(original, candidate, new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Equal(0, result.Sampling!.Lost);
        Assert.Contains(long.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture), result.Witness, StringComparison.Ordinal);
    }

    [Fact]
    public void CallWidening_DoesNotInventACounterexampleToAgreeingComputation()
    {
        var prefix = ProbeSource[..ProbeSource.IndexOf("pure Compute", StringComparison.Ordinal)];
        const string function = """
            pure Compute(n: Integer): Rational
              verify "zero" { (0) == 0.0 }
            { return BODY; }
            """;
        var original = Parse(prefix + function.Replace("BODY", "Wide(n)", StringComparison.Ordinal));
        var candidate = Parse(prefix + function.Replace("BODY", "(n * 2.0) / 2.0", StringComparison.Ordinal));
        foreach (var input in new[] { long.MinValue, -1L, 0L, 1L, long.MaxValue })
        {
            Assert.Equal((decimal)input, Execute(original, input));
            Assert.Equal((decimal)input, Execute(candidate, input));
        }
        var result = Compare(original, candidate, new RefusingProver());
        Assert.Equal(EquivalenceVerdict.EquivalentBySampling, result.Verdict);
        Assert.Equal(1000, result.Sampling!.Compared);
        Assert.Equal(0, result.Sampling.Lost);
    }

    [Theory]
    [InlineData("let value: Decimal = n; return (value * 2) / 2;")]
    [InlineData("return (Lift(n) * 2) / 2;")]
    [InlineData("let box = Box { Value: n }; return (box.Value * 2) / 2;")]
    [InlineData("let box = Box { Value: 0.0 }; let changed = box with { Value: n }; return (changed.Value * 2) / 2;")]
    [InlineData("let value: Decimal = if (n > 0) { n } else { n }; return (value * 2) / 2;")]
    [InlineData("let value: Amount = n; return (value * 2) / 2;")]
    public void StoredSlots_UseRecordedConversions_AndAgreeWithEmittedExecution(string body)
    {
        const string source = """
            module Probe.ConversionSlots
            type Amount: Decimal
            shape Box { Value: Decimal }
            pure Lift(n: Integer): Rational
              verify "zero" { (0) == 0.0 }
            { return n; }
            pure Compute(n: Integer): Rational
              verify "zero" { (0) == 0.0 }
            { BODY }
            """;
        var original = Parse(source.Replace("BODY", body, StringComparison.Ordinal));
        var candidate = Parse(source.Replace("BODY", "return (n * 2.0) / 2.0;", StringComparison.Ordinal));
        Assert.Equal((decimal)long.MaxValue, Execute(original, long.MaxValue));
        Assert.Equal((decimal)long.MaxValue, Execute(candidate, long.MaxValue));
        var assessment = Compare(original, candidate, new RefusingProver());
        Assert.Equal(EquivalenceVerdict.EquivalentBySampling, assessment.Verdict);
        Assert.Equal(1000, assessment.Sampling!.Compared);
        Assert.Equal(0, assessment.Sampling.Lost);
        var analysis = ModuleAnalysis.Build(original, [original]);
        var function = original.Declarations.OfType<FunctionDecl>().Single(function => function.Name == "Compute");
        var returned = Assert.IsType<ConjectureSampler.CallOutcome.Returned>(ConjectureSampler.EvaluateCall(function,
            analysis, new Dictionary<string, object> { ["n"] = new BigInteger(long.MaxValue) }));
        Assert.Equal(new Trulic.Runtime.Rational(long.MaxValue), Assert.IsType<Trulic.Runtime.Rational>(returned.Value));
    }

    [Theory]
    [InlineData("Wide(n, n)")]
    [InlineData("n.Wide(n)")]
    public void ImportedAndUfcsCalls_WidenInTheCallerAndTypeTheCallee(string call)
    {
        var library = TrulicParser.Parse("""
            module Lib.Conversion
            pure Wide(receiver: Integer, n: Decimal): Rational
              verify "zero" { (0, 0.0) == 0.0 }
            { let stored: Decimal = n; return (stored * 2) / 2; }
            """);
        const string source = """
            module Probe.ImportedConversion
            import Lib.Conversion
            pure Compute(n: Integer): Rational
              verify "zero" { (0) == 0.0 }
            { return BODY; }
            """;
        var original = TrulicParser.Parse(source.Replace("BODY", call, StringComparison.Ordinal));
        var candidate = TrulicParser.Parse(source.Replace("BODY", "(n * 2.0) / 2.0", StringComparison.Ordinal));
        Assert.Equal((decimal)long.MaxValue, Execute(original, long.MaxValue, library));
        Assert.Equal((decimal)long.MaxValue, Execute(candidate, long.MaxValue, library));
        var result = Compare(original, candidate, new RefusingProver(), library);
        Assert.Equal(EquivalenceVerdict.EquivalentBySampling, result.Verdict);
        Assert.Equal(1000, result.Sampling!.Compared);
        Assert.Equal(0, result.Sampling.Lost);
    }

    [Fact]
    public void RejectionPayloads_UseTheSameRecordedConversions()
    {
        var prefix = ProbeSource[..ProbeSource.IndexOf("pure Compute", StringComparison.Ordinal)];
        const string function = """
            error Fault { Stop(Value: Decimal) }
            pure Compute(n: Integer): Rational
              rejects Fault
              check n == 0 rejects Fault.Stop((PAYLOAD).toDecimalExact())
              verify "zero" { (0) == 0.0 }
              verify "stop" { (3) rejects Fault.Stop(3.0) }
            { return 0.0; }
            """;
        var original = Parse(prefix + function.Replace("PAYLOAD", "Wide(n)", StringComparison.Ordinal));
        var candidate = Parse(prefix + function.Replace("PAYLOAD", "n * 1.0", StringComparison.Ordinal));
        foreach (var module in new[] { original, candidate })
        {
            var result = ExecuteValue(module, long.MaxValue);
            Assert.Equal(true, result.GetType().GetProperty("IsError")!.GetValue(result));
            var error = result.GetType().GetProperty("Error")!.GetValue(result)!;
            Assert.Equal((decimal)long.MaxValue, Assert.IsType<decimal>(error.GetType().GetProperty("Value")!.GetValue(error)));
        }
        var sampled = Compare(original, candidate, new RefusingProver());
        Assert.Equal(EquivalenceVerdict.EquivalentBySampling, sampled.Verdict);
        Assert.Equal(1000, sampled.Sampling!.Compared);
        Assert.Equal(0, sampled.Sampling.Lost);
    }

    [Theory]
    [InlineData("trait")]
    [InlineData("case")]
    public void UnsupportedRecordedConversions_RefuseEvenWhenBothVersionsAgree(string kind)
    {
        var source = kind == "trait" ? """
            module Probe.UnsupportedTraitConversion
            trait HasValue { Value: Integer }
            shape Box : HasValue { Value: Integer }
            pure Read(box: HasValue): Rational
              verify "zero" { (Box { Value: 0 }) == 0.0 }
            { return (box.Value * 2.0) / 2.0; }
            pure Compute(n: Integer): Rational
              verify "zero" { (0) == 0.0 }
            { return Read(Box { Value: n }); }
            """ : """
            module Probe.UnsupportedCaseConversion
            union Number(Decimal) { Empty }
            pure Compute(n: Integer): Rational
              verify "zero" { (0) == 0.0 }
            { let wrapped: Number = n; return 0.0; }
            """;
        var module = Parse(source);
        Assert.Equal(kind == "trait" ? (decimal)long.MaxValue : 0m, Execute(module, long.MaxValue));
        var result = Compare(module, module, new RefusingProver());
        Assert.Equal(EquivalenceVerdict.Refused, result.Verdict);
        Assert.Equal(1, result.Sampling!.Lost);
        Assert.Equal(0, result.Sampling.Compared);
        Assert.Contains("slot conversion", result.Cause, StringComparison.Ordinal);
    }

    [Fact]
    public void OrdinaryForallAndVerificationPipeline_UseConvertedCallSlots()
    {
        var prefix = ProbeSource[..ProbeSource.IndexOf("pure Compute", StringComparison.Ordinal)];
        var module = Parse(prefix + """
            pure Compute(n: Integer): Rational
              verify "zero" { (0) == 0.0 }
              verify "identity" forall (n) { (n) == n * 1.0 }
            { return Wide(n); }
            """);
        var function = module.Declarations.OfType<FunctionDecl>().Single(function => function.Name == "Compute");
        var sampled = ConjectureSampler.Sample(Assert.Single(function.ForallBlocks), function, module, 1285, 1000);
        Assert.Equal(ConjectureSampler.Outcome.Verified, sampled.Outcome);
        Assert.Equal(1000, sampled.CasesRun);
        var directory = Directory.CreateTempSubdirectory("trulic-conversion-pipeline-");
        try
        {
            var path = Path.Combine(directory.FullName, "Probe.trulic");
            File.WriteAllText(path, prefix + """
                pure Compute(n: Integer): Rational
                  verify "zero" { (0) == 0.0 }
                  verify "identity" forall (n) { (n) == n * 1.0 }
                { return Wide(n); }
                """);
            var result = MutationBaseline.Run([path]);
            Assert.True(result.IsOk, result.IsError ? result.Error.ToString() : "");
            Assert.Equal(3, result.Value.Results.Count);
            Assert.Equal(3, result.Value.Results.Count(row => row.State == VerificationState.Verified));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void ImportedAliasCheck_UsesItsDeclaringModulesArgumentConversion()
    {
        var library = TrulicParser.Parse("""
            module Lib.AliasConversion
            private pure Wide(n: Decimal): Rational
              verify "zero" { (0.0) == 0.0 }
            { return (n * 2) / 2; }
            type Guarded: Integer
              check Wide(value) <= 9223372036854775807.0 rejects OutOfRange("range")
            """);
        const string source = """
            module Probe.AliasConversion
            import Lib.AliasConversion { Guarded }
            pure Compute(n: Integer): Rational
              verify "zero" { (0) == 0.0 }
            {
              let guarded: Guarded = n;
              if (n == 9223372036854775807) { return 1.0; }
              return 0.0;
            }
            """;
        var original = TrulicParser.Parse(source);
        var candidate = TrulicParser.Parse(source.Replace("return 1.0;", "return -1.0;", StringComparison.Ordinal));
        Assert.Equal(1m, Execute(original, long.MaxValue, library));
        Assert.Equal(-1m, Execute(candidate, long.MaxValue, library));
        var result = Compare(original, candidate, new RefusingProver(), library);
        Assert.Equal(EquivalenceVerdict.Disproved, result.Verdict);
        Assert.Equal(0, result.Sampling!.Lost);
        Assert.Equal(0, result.Sampling.Excluded);
    }

    [Fact]
    public void OrdinaryWitnessImportedBody_UsesTheCalleesRecordedConversions()
    {
        var library = TrulicParser.Parse("""
            module Lib.WitnessConversion
            pure Lift(n: Integer): Rational
              verify "zero" { (0) == 0.0 }
            { let value: Decimal = n; return (value * 2) / 2; }
            """);
        var module = TrulicParser.Parse("""
            module Probe.WitnessConversion
            import Lib.WitnessConversion
            pure Compute(n: Integer): Rational
              verify "zero" { (0) == 0.0 }
            { return Lift(n); }
            """);
        Assert.Equal((decimal)long.MaxValue, Execute(module, long.MaxValue, library));
        var analysis = ModuleAnalysis.Build(module, [library, module]);
        var function = module.Declarations.OfType<FunctionDecl>().Single(function => function.Name == "Compute");
        var callable = library.Declarations.OfType<FunctionDecl>().Concat(module.Declarations.OfType<FunctionDecl>())
            .ToDictionary(function => function.Name, StringComparer.Ordinal);
        var result = ConjectureSampler.EvaluateCall(function, analysis,
            new Dictionary<string, object> { ["n"] = new BigInteger(long.MaxValue) }, callable);
        var returned = Assert.IsType<ConjectureSampler.CallOutcome.Returned>(result);
        Assert.Equal(new Trulic.Runtime.Rational(long.MaxValue), Assert.IsType<Trulic.Runtime.Rational>(returned.Value));
    }

    [Fact]
    public void ConversionKinds_HaveAnExplicitCompleteInterpretationOrRefusal()
    {
        var analysis = ModuleAnalysis.Build(TrulicParser.Parse("module Probe.Types\nunion Number(Decimal) { Empty }"));
        var number = analysis.BindType(TypeRef.Simple("Number"))!;
        (Conversion Step, object? Expected)[] cases = [
            (Conversion.None.Instance, new BigInteger(7)),
            (new Conversion.Widen("Integer", "Decimal"), 7m),
            (new Conversion.ToBase(1), new BigInteger(7)),
            (new Conversion.ToAlias(1), new BigInteger(7)),
            (new Conversion.Path(new Conversion.ToBase(1), new Conversion.Widen("Integer", "Decimal")), 7m),
            (new Conversion.ToCase(number, "Decimal"), null),
            (new Conversion.ToTrait(number), null),
        ];
        Assert.Equal(new[] { "None", "Path", "ToAlias", "ToBase", "ToCase", "ToTrait", "Widen" },
            typeof(Conversion).GetNestedTypes(BindingFlags.NonPublic).Select(type => type.Name).OrderBy(name => name, StringComparer.Ordinal));
        foreach (var (step, expected) in cases)
            if (expected is null) Assert.Throws<InterpreterUnknownException>(() => ConjectureSampler.ConvertForSlot(step, new BigInteger(7)));
            else
            {
                var actual = ConjectureSampler.ConvertForSlot(step, new BigInteger(7));
                Assert.Equal(expected.GetType(), actual.GetType());
                Assert.Equal(expected, actual);
            }
        Assert.Equal(7, cases.Length);
        Assert.Equal(5, cases.Count(item => item.Expected is not null));
        Assert.Equal(2, cases.Count(item => item.Expected is null));
    }

    [Fact]
    public void UninterpretableConversions_AreLossRatherThanRuntimeFaults()
    {
        (Conversion Step, object Value)[] cases = [
            (new Conversion.Widen("Decimal", "Integer"), 7m),
            (new Conversion.Widen("Integer", "Decimal"), "7"),
            (new Conversion.Widen("Integer", "Decimal"), BigInteger.Pow(10, 100)),
            (new Conversion.ToAlias(-1), new BigInteger(7)),
            (new Conversion.Path(new Conversion.ToBase(1), new Conversion.Widen("String", "Decimal")), "7"),
        ];
        foreach (var (step, value) in cases)
        {
            var refused = Assert.Throws<InterpreterUnknownException>(() => ConjectureSampler.ConvertForSlot(step, value));
            Assert.Null(ConjectureSampler.DefectOf(refused));
        }
        Assert.Equal(5, cases.Length);
    }
}
