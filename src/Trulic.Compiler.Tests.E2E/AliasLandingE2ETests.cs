using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A landing is a call that can reject (#751, ADR-0041), run in the host. One
/// module covers each runtime rule: a landing under a clause that carries its
/// rejection returns it as the error, a landing elsewhere throws, a function
/// of several owners returns its generated union, a callee's rejection
/// propagates by set inclusion, the handling form answers in place (also in a
/// lambda), and <c>Create</c>, the constructor and <c>default</c> keep their
/// contracts.
/// </summary>
public class AliasLandingE2ETests
{
    private const string Source = """
        module Al.Run

        error MathError {
          DivideByZero
          Overflow
        }

        type WireId: Integer
          check value >= 0 rejects OutOfRange("a wire id is not negative")

        type Positive: Integer
          check value > 0 rejects NotPositive("a positive number is above zero")

        type Money: Decimal
          check value >= 0.0 rejects MathError.Overflow

        type Mixed: Integer
          check value >= 0 rejects Negative("a mixed value is not negative")
          check value <= 100 rejects MathError.Overflow

        pure Make(i: Integer): WireId
          rejects WireId.OutOfRange
          verify "lands or rejects" {
            (5) == 5
            (-1) rejects WireId.OutOfRange
          }
        {
          let wire: WireId = i;
          return wire;
        }

        pure Throws(i: Integer): Integer
          verify "lands" {
            (5) == 5
          }
        {
          let wire: WireId = i;
          return wire.Value;
        }

        pure Both(i: Integer, d: Integer): WireId
          rejects MathError.DivideByZero | WireId.OutOfRange
          verify "both" {
            (4, 2) == 2
            (4, 0) rejects MathError.DivideByZero
            (-4, 2) rejects WireId.OutOfRange
          }
        {
          if (d == 0) {
            reject MathError.DivideByZero;
          }
          let w: WireId = i - d;
          return w;
        }

        pure Chain(i: Integer): Integer
          rejects MathError.DivideByZero | WireId.OutOfRange
          verify "chain" {
            (4) == 4
            (-1) rejects WireId.OutOfRange
            (0) rejects MathError.DivideByZero
          }
        {
          let w = Both(i, i);
          let m = Make(i);
          return m.Value;
        }

        pure Direct(i: Integer): Integer
          verify "direct" {
            (5) == 5
            (-1) == -100
          }
        {
          return match WireId(i) {
            WireId.OutOfRange => -100
            w => w.Value
          };
        }

        pure InLambda(xs: List<Integer>): List<Integer>
          verify "lambda" {
            ([1, -2]) == [1, 0]
          }
        {
          return xs.map(x => match WireId(x) {
            WireId.OutOfRange => 0
            w => w.Value
          });
        }

        pure BareReject(i: Integer): Integer
          rejects OutOfRange
          verify "bare reject" {
            (1) == 1
            (-1) rejects OutOfRange
          }
        {
          if (i < 0) {
            reject OutOfRange;
          }
          return i;
        }

        pure Price(d: Decimal): Money
          rejects MathError
          verify "price" {
            (1.5) == 1.5
            (-1.0) rejects MathError.Overflow
            (0.0) rejects MathError.DivideByZero
          }
        {
          if (d == 0.0) {
            reject MathError.DivideByZero;
          }
          return d;
        }
        """;

    private static readonly Lazy<Assembly> Loaded = new(() => CompileAndLoad(Source));

    private static Type TypeNamed(string name) =>
        Loaded.Value.GetTypes().Single(t => t.Name == name && t.DeclaringType is null);

    private static object? Call(string function, params object[] arguments) =>
        CallIn(Loaded.Value, function, arguments);

    /// <summary>Calls <paramref name="function"/> of <paramref name="assembly"/>,
    /// rethrowing what the call throws.</summary>
    internal static object? CallIn(Assembly assembly, string function, params object[] arguments)
    {
        var functions = assembly.GetTypes().Single(t => t.Name.EndsWith("Functions", StringComparison.Ordinal)
            && t.GetMethod(function, BindingFlags.Public | BindingFlags.Static) is not null);
        try
        {
            return functions.GetMethod(function, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, arguments);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            throw e.InnerException;
        }
    }

    internal static (bool IsOk, object? Payload) Outcome(object? result)
    {
        Assert.NotNull(result);
        var type = result!.GetType();
        var isOk = (bool)type.GetProperty("IsOk")!.GetValue(result)!;
        return (isOk, type.GetProperty(isOk ? "Value" : "Error")!.GetValue(result));
    }

    private static long AliasValue(object? alias) =>
        Convert.ToInt64(alias!.GetType().GetProperty("Value")!.GetValue(alias), System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void ALanding_UnderItsClause_ReturnsTheAliasRejectionAsTheError()
    {
        var accepted = Outcome(Call("Make", 5L));
        Assert.True(accepted.IsOk);
        Assert.Equal(5L, AliasValue(accepted.Payload));

        var rejected = Outcome(Call("Make", -1L));
        Assert.False(rejected.IsOk);
        Assert.Equal("OutOfRange", rejected.Payload!.GetType().Name);
        Assert.Equal("WireId", rejected.Payload.GetType().DeclaringType!.DeclaringType!.Name);
    }

    [Fact]
    public void ALanding_WithoutAClause_ThrowsTheTypedRejectionAndItsMessage()
    {
        Assert.Equal(5L, Call("Throws", 5L));

        var thrown = Assert.Throws<AliasValidationException>(() => Call("Throws", -1L));
        Assert.Equal("OutOfRange", thrown.Rejection!.GetType().Name);
        Assert.Contains("a wire id is not negative", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SeveralOwners_ReturnTheGeneratedUnion_ForEitherChannel()
    {
        var accepted = Outcome(Call("Both", 4L, 2L));
        Assert.True(accepted.IsOk);
        Assert.Equal(2L, AliasValue(accepted.Payload));

        var divide = Outcome(Call("Both", 4L, 0L));
        Assert.False(divide.IsOk);
        Assert.Equal("BothRejection", divide.Payload!.GetType().BaseType!.Name);
        Assert.Contains("DivideByZero", divide.Payload.ToString(), StringComparison.Ordinal);

        var landed = Outcome(Call("Both", -4L, 2L));
        Assert.False(landed.IsOk);
        Assert.Contains("OutOfRange", landed.Payload!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ACallee_WhoseChannelsAreIncluded_PropagatesThroughTheCallersUnion()
    {
        var accepted = Outcome(Call("Chain", 4L));
        Assert.True(accepted.IsOk);
        Assert.Equal(4L, accepted.Payload);

        Assert.Contains("OutOfRange", Outcome(Call("Chain", -1L)).Payload!.ToString(), StringComparison.Ordinal);
        Assert.Contains("DivideByZero", Outcome(Call("Chain", 0L)).Payload!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheHandlingForm_AnswersInPlace_AlsoInALambda()
    {
        Assert.Equal(5L, Call("Direct", 5L));
        Assert.Equal(-100L, Call("Direct", -1L));

        var mapped = Call("InLambda", TrulicList.Of(1L, -2L));
        Assert.Equal(new[] { 1L, 0L }, ((System.Collections.Generic.IEnumerable<long>)mapped!).ToArray());
    }

    [Fact]
    public void ABareReject_ReturnsTheAliasRejection()
    {
        Assert.Equal(1L, Outcome(Call("BareReject", 1L)).Payload);
        var rejected = Outcome(Call("BareReject", -1L));
        Assert.False(rejected.IsOk);
        Assert.Equal("OutOfRange", rejected.Payload!.GetType().Name);
    }

    [Fact]
    public void ACheckNamingADeclaredMember_RejectsOnThatErrorsChannel()
    {
        var accepted = Outcome(Call("Price", 1.5m));
        Assert.True(accepted.IsOk);

        var overflow = Outcome(Call("Price", -1.0m));
        Assert.False(overflow.IsOk);
        Assert.Contains("Overflow", overflow.Payload!.ToString(), StringComparison.Ordinal);

        var divide = Outcome(Call("Price", 0.0m));
        Assert.Contains("DivideByZero", divide.Payload!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Create_ReturnsAResult_AndTheConstructorThrows()
    {
        var wireId = TypeNamed("WireId");
        var create = wireId.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!;

        var accepted = Outcome(create.Invoke(null, [3L]));
        Assert.True(accepted.IsOk);
        Assert.Equal(3L, AliasValue(accepted.Payload));

        var rejected = Outcome(create.Invoke(null, [-3L]));
        Assert.False(rejected.IsOk);
        Assert.Equal("OutOfRange", rejected.Payload!.GetType().Name);

        var thrown = Assert.Throws<TargetInvocationException>(() => Activator.CreateInstance(wireId, -3L));
        var failure = Assert.IsType<AliasValidationException>(thrown.InnerException);
        Assert.Equal("OutOfRange", failure.Rejection!.GetType().Name);
        Assert.Contains("a wire id is not negative", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_StaysTheOneUncheckedConstruction()
    {
        var positive = TypeNamed("Positive");
        var unchecked_ = Activator.CreateInstance(positive);
        Assert.Equal(0L, AliasValue(unchecked_));
    }

    [Fact]
    public void Create_OverChecksOfTwoOwners_ReturnsTheCreateRejectionUnion()
    {
        var mixed = TypeNamed("Mixed");
        var create = mixed.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!;

        var negative = Outcome(create.Invoke(null, [-1L]));
        Assert.False(negative.IsOk);
        Assert.Equal("CreateRejection", negative.Payload!.GetType().BaseType!.Name);
        Assert.Contains("Negative", negative.Payload.ToString(), StringComparison.Ordinal);

        var overflow = Outcome(create.Invoke(null, [101L]));
        Assert.Contains("Overflow", overflow.Payload!.ToString(), StringComparison.Ordinal);
    }

    internal static Assembly CompileAndLoad(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var compilation = CSharpCompilation.Create(
            "AliasLandingAssembly_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        return Assembly.Load(peStream.ToArray());
    }
}
