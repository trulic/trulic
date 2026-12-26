using System.Runtime.ExceptionServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The conversions a host gets on a generated alias (#1559): it reads as its base type without a cast, and a base value
/// enters it only where the host writes the check.
/// </summary>
public sealed class AliasHostConversionTests
{
    private const string Module = """
        module Host.Ids

        type Price: Decimal
          check value > 0.0 rejects NotPositive("must be positive")

        type Cheap: Price
          check value < 10.0 rejects TooDear("must be below ten")

        type Plain: Decimal

        type Outer: Plain

        shape Line {
          Unit: Price
        }

        pure Read(p: Price): Decimal
        {
          return p

          verify "reads" { (2.0) == 2.0 }
        }
        """;

    private static (CSharpCompilation Compilation, List<(string HintName, string SourceText)> Emitted) Compile(string body)
    {
        var module = TrulicParser.Parse(Module);
        var analysis = SemanticAnalyzer.Analyze([module]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Ids.trulic"], config: null, EmitMode.Production)
            .Select(file => (file.HintName, file.SourceText)).ToList();
        emitted.Add(("Host.cs", $$"""
            using Host.Ids;
            using Trulic.Runtime;

            public static class HostCode
            {
                public static object Run(decimal raw)
                {
                    {{body}}
                }
            }
            """));
        return (RoslynReferences.CreateCompilation(emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))), emitted);
    }

    private static object? Run(string body, decimal raw)
    {
        var (compilation, emitted) = Compile(body);
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "the host did not compile");
        return RoslynReferences.RunInCollectible(pe, assembly =>
        {
            try
            {
                return assembly.GetType("HostCode")!.GetMethod("Run")!.Invoke(null, [raw]);
            }
            catch (System.Reflection.TargetInvocationException thrown) when (thrown.InnerException is { } inner)
            {
                ExceptionDispatchInfo.Capture(inner).Throw();
                throw;
            }
        });
    }

    [Theory]
    [InlineData("Price p = raw; return p;", "CS0266")]
    [InlineData("Plain p = raw; return p;", "CS0266")]
    [InlineData("Outer p = raw; return p;", "CS0266")]
    [InlineData("Price p = (Price)raw; Cheap c = p; return c;", "CS0266")]
    [InlineData("return IdsFunctions.Read(raw);", "CS1503")]
    [InlineData("return new Line(raw);", "CS1503")]
    [InlineData("var line = new Line((Price)raw); return line with { Unit = raw };", "CS0266")]
    [InlineData("Price p = (Price)raw; p = p + 1m; return p;", "CS0266")]
    public void ABaseValue_DoesNotEnterAnAliasWithoutACast(string body, string code)
    {
        var error = Assert.Single(Compile(body).Compilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);

        Assert.Equal((code, "Host.cs"), (error.Id, error.Location.SourceTree?.FilePath));
    }

    [Theory]
    [InlineData("return ((Price)raw).Value;")]
    [InlineData("return new Price(raw).Value;")]
    [InlineData("return Price.Create(raw).Value.Value;")]
    [InlineData("return ((Cheap)raw).Value.Value;")]
    [InlineData("return ((Cheap)(Price)raw).Value.Value;")]
    [InlineData("return ((Outer)raw).Value.Value;")]
    [InlineData("decimal read = (Price)raw; return read;")]
    [InlineData("decimal read = (Cheap)raw; return read;")]
    [InlineData("Price read = (Cheap)raw; return read.Value;")]
    [InlineData("return IdsFunctions.Read((Cheap)raw);")]
    public void AStatedEntryAndAReadAtTheBase_KeepTheValue(string body) =>
        Assert.Equal(2.5m, Run(body, 2.5m));

    [Theory]
    [InlineData("return (Price)raw;", -1, "Host.Ids.Price.NotPositive")]
    [InlineData("return (Cheap)raw;", -1, "Host.Ids.Price.NotPositive")]
    [InlineData("return (Cheap)raw;", 12, "Host.Ids.Cheap.TooDear")]
    public void ACastThatFailsACheck_ThrowsItsRejection(string body, int raw, string rejection) =>
        Assert.Equal(rejection, Assert.Throws<Trulic.Runtime.AliasValidationException>(() => Run(body, raw)).RejectionKind);

    /// <summary>A plain number no longer enters the alias for the comparison, where the check threw on 0.</summary>
    [Theory]
    [InlineData("p == 0m", false)]
    [InlineData("p != 0m", true)]
    [InlineData("0m == p", false)]
    [InlineData("p > 0m", true)]
    [InlineData("p <= -1m", false)]
    [InlineData("(Cheap)raw == 12m", false)]
    [InlineData("(Cheap)raw < 12m", true)]
    [InlineData("(Cheap)raw == p", true)]
    [InlineData("p == (Price)raw", true)]
    public void AComparisonWithAPlainNumber_ComparesAtTheBase(string comparison, bool expected) =>
        Assert.Equal(expected, Run($"var p = (Price)raw; return {comparison};", 2.5m));
}
