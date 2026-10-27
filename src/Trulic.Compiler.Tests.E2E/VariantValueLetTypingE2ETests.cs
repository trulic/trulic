using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Round-trip pins for the un-annotated <c>let</c> initialized from a variant
/// value: <c>let c = Channel.RowFailure; return match c { … }</c> failed host
/// compile (CS0103) because both <c>UfcsRewriter.TryResolveExprType</c> and
/// <c>ExpressionTypes.TypeNameOf</c> declined a
/// <c>QualifiedIdentifierExpr</c> variant VALUE — the let never typed, the
/// match subject's variant domain never resolved, and the arm patterns stayed
/// bare. The owner now types a two-segment head that positively names a
/// visible union/error whose next segment is one of its variants; a payload
/// variant CONSTRUCTION (<c>Channel.Defect(7)</c>) types the same way via its
/// call shape.
/// <para>
/// Every fixture executes and asserts VALUES, and the silence fixtures pin
/// that a head which is a value in scope — a lambda parameter or a match-arm
/// payload binding named like the union — keeps its member-path meaning.
/// </para>
/// </summary>
public class VariantValueLetTypingE2ETests
{
    private const string ModuleName = "Test.VariantValueLet";

    private const string Source = """
        module Test.VariantValueLet

        union Channel {
          RowFailure
          Defect(Code: Integer)
        }

        pure OverLet(flag: Boolean): Integer
          verify "let-bound variant value" {
            (true) == 1
            (false) == 7
          }
        {
          let c = if (flag) { Channel.RowFailure } else { Channel.Defect(7) };
          return match c {
            RowFailure => 1
            Defect(code) => code
          };
        }

        pure BareValueSubject(n: Integer): Integer
          verify "bare nullary subject" {
            (5) == 1
          }
        {
          return match Channel.RowFailure {
            RowFailure => 1
            Defect(code) => code
          };
        }

        pure BareConstructionSubject(n: Integer): Integer
          verify "bare construction subject" {
            (5) == 5
          }
        {
          return match Channel.Defect(n) {
            RowFailure => 0
            Defect(code) => code
          };
        }
        """;

    private static readonly Lazy<Assembly> Compiled = new(() => CompileToAssembly(Source));

    [Fact]
    public void UnannotatedLet_FromVariantValue_TypesAndQualifiesItsMatch()
    {
        Assert.Equal(1L, Invoke("OverLet", true));
        Assert.Equal(7L, Invoke("OverLet", false));
    }

    [Fact]
    public void BareVariantValueSubject_TypesAndQualifiesItsMatch()
    {
        Assert.Equal(1L, Invoke("BareValueSubject", 5L));
    }

    [Fact]
    public void BareVariantConstructionSubject_TypesAndQualifiesItsMatch()
    {
        Assert.Equal(5L, Invoke("BareConstructionSubject", 5L));
        Assert.Equal(9L, Invoke("BareConstructionSubject", 9L));
    }

    // -----------------------------------------------------------------------
    // Silence corpus: a head that is a VALUE spelled like the union, less
    // its case (a value name starts lowercase, #1241 D16), must keep its
    // member-path meaning: the widening declines, and the emitted code reads
    // the binding's field, never the union's factory.
    // -----------------------------------------------------------------------

    private const string SilenceSource = """
        module Test.VariantValueLetSilence

        union Channel {
          RowFailure
          Defect(Code: Integer)
        }

        shape Probe {
          RowFailure: Integer
        }

        union Holder {
          Holds(P: Probe)
          Missed
        }

        pure OverArmBinding(h: Holder): Integer
          verify "arm binding shadows the union" {
            (Holder.Holds { P: Probe { RowFailure: 9 } }) == 9
            (Holder.Missed) == 0
          }
        {
          return match h {
            Holds(channel) => channel.RowFailure
            Missed => 0
          };
        }

        pure OverLambdaParameter(xs: List<Probe>): Boolean
          verify "lambda parameter shadows the union" {
            ([Probe { RowFailure: 9 }]) == true
            ([Probe { RowFailure: 4 }]) == false
          }
        {
          return xs.map(channel => channel.RowFailure).contains(9);
        }
        """;

    private static readonly Lazy<Assembly> SilenceCompiled = new(() => CompileToAssembly(SilenceSource));

    [Fact]
    public void ArmBindingNamedLikeTheUnion_KeepsItsMemberPathMeaning()
    {
        var functions = SilenceCompiled.Value.GetType(
            "Test.VariantValueLetSilence.VariantValueLetSilenceFunctions")!;
        var probe = SilenceCompiled.Value.GetType("Test.VariantValueLetSilence.Probe")!;
        var holder = SilenceCompiled.Value.GetType("Test.VariantValueLetSilence.Holder")!;

        var probeValue = Activator.CreateInstance(probe, 9L)!;
        var holds = holder.GetMethod("Holds", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [probeValue])!;
        var missed = holder.GetField("Missed", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;

        var overArmBinding = functions.GetMethod("OverArmBinding", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(9L, overArmBinding.Invoke(null, [holds]));
        Assert.Equal(0L, overArmBinding.Invoke(null, [missed]));
    }

    [Fact]
    public void LambdaParameterNamedLikeTheUnion_KeepsItsMemberPathMeaning()
    {
        var functions = SilenceCompiled.Value.GetType(
            "Test.VariantValueLetSilence.VariantValueLetSilenceFunctions")!;
        var probe = SilenceCompiled.Value.GetType("Test.VariantValueLetSilence.Probe")!;

        var ofMethod = typeof(Trulic.Runtime.TrulicList).GetMethod("Of")!.MakeGenericMethod(probe);
        object ListOf(params long[] values)
        {
            var array = Array.CreateInstance(probe, values.Length);
            for (var i = 0; i < values.Length; i++)
                array.SetValue(Activator.CreateInstance(probe, values[i]), i);
            return ofMethod.Invoke(null, [array])!;
        }

        var overLambda = functions.GetMethod("OverLambdaParameter", BindingFlags.Public | BindingFlags.Static)!;
        // The lambda parameter `channel` is no union: the body reads the
        // Probe's RowFailure FIELD (4, 5, 9), never the union's factory value.
        Assert.Equal(false, overLambda.Invoke(null, [ListOf(4, 5)]));
        Assert.Equal(true, overLambda.Invoke(null, [ListOf(4, 9)]));
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private static object Invoke(string function, params object[] args)
    {
        var typeName = $"{ModuleName}.VariantValueLetFunctions";
        var type = Compiled.Value.GetType(typeName)
            ?? throw new InvalidOperationException($"Type '{typeName}' not found");
        var method = type.GetMethod(function, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Method '{function}' not found");
        return method.Invoke(null, args)!;
    }

    private static Assembly CompileToAssembly(string trulicSource)
    {
        ModuleDecl module = TrulicParser.Parse(trulicSource);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Unexpected analysis errors:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        var compilation = CSharpCompilation.Create(
            "VariantValueLet_" + Guid.NewGuid().ToString("N"),
            trees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted,
            "An un-annotated let bound from a variant value emitted C# that does not compile");
        pe.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(pe.ToArray());
    }
}
