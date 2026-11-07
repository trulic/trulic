using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The first-class aggregates of §3.12 (#750): <c>sum</c>, <c>count</c>,
/// <c>min</c> and <c>max</c>, compiled through Roslyn and RUN, so each
/// semantic the reference states — the empty case, the width of an
/// <c>Integer</c> total, the first-wins tie, the code-point key order — is
/// a measurement and not a reading of the lowering.
/// </summary>
public class AggregateIntrinsicsE2ETests
{
    private static Assembly CompileToAssembly(string trulicSource)
    {
        var module = TrulicParser.Parse(trulicSource);
        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var syntaxTrees = emitted
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "TrulicAggregateExec_" + Guid.NewGuid().ToString("N"),
            syntaxTrees,
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "Emit failed");

        peStream.Seek(0, SeekOrigin.Begin);
        return Assembly.Load(peStream.ToArray());
    }

    private static MethodInfo GetFunction(Assembly asm, string moduleName, string functionName)
    {
        var className = moduleName.Split('.').Last() + "Functions";
        var fullTypeName = $"{moduleName}.{className}";
        var type = asm.GetType(fullTypeName)
            ?? throw new InvalidOperationException($"Type '{fullTypeName}' not found in emitted assembly");
        return type.GetMethod(functionName, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Method '{functionName}' not found on '{fullTypeName}'");
    }

    private const string Module = """
        module Test.Aggregate

        type Money: Decimal
        type Fare: Money
        type Tally: Integer
        type Score: Tally
        type Flag: Boolean
        type Live: Flag

        shape Entry {
          Label: String
          Spent: Decimal
          Units: Integer
          Price: Money
          Tier: Fare
          Score: Score
          Live: Live
        }

        pure Spent(entries: List<Entry>): Rational
        {
          return entries.sum(e => e.Spent);
        }

        pure Units(entries: List<Entry>): Integer
        {
          return entries.sum(e => e.Units);
        }

        pure Priced(entries: List<Entry>): Rational
        {
          return entries.sum(e => e.Price);
        }

        pure Tiered(entries: List<Entry>): Rational
        {
          return entries.sum(e => e.Tier);
        }

        pure Scored(entries: List<Entry>): Integer
        {
          return entries.sum(e => e.Score);
        }

        pure Lively(entries: List<Entry>): Integer
        {
          return entries.count(e => e.Live);
        }

        pure Billions(entries: List<Entry>): Integer
        {
          return entries.sum(e => 1000000000);
        }

        pure Expensive(entries: List<Entry>): Integer
        {
          return entries.count(e => e.Spent > 1.0);
        }

        pure Cheapest(entries: List<Entry>): Option<Entry>
        {
          return entries.min(e => e.Spent);
        }

        pure Dearest(entries: List<Entry>): Option<Entry>
        {
          return entries.max(e => e.Spent);
        }

        pure FirstLabel(entries: List<Entry>): Option<Entry>
        {
          return entries.min(e => e.Label);
        }

        pure Chained(entries: List<Entry>): Rational
        {
          return entries.filter(e => e.Units > 1).sum(e => e.Spent);
        }
        """;

    private static object Entry(Assembly asm, string label, decimal spent, long units)
    {
        var entryType = asm.GetType("Test.Aggregate.Entry")
            ?? throw new InvalidOperationException("Entry shape not emitted");
        var moneyType = asm.GetType("Test.Aggregate.Money")
            ?? throw new InvalidOperationException("Money alias not emitted");
        var money = moneyType.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [spent])!;
        var fareType = asm.GetType("Test.Aggregate.Fare")
            ?? throw new InvalidOperationException("Fare alias not emitted");
        var fare = fareType.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [money])!;
        var score = Chained(asm, "Tally", "Score", units);
        var live = Chained(asm, "Flag", "Live", units > 1);
        return Activator.CreateInstance(entryType, label, spent, units, money, fare, score, live)!;
    }

    // Constructs a two-hop alias (`type Outer: Inner`, `type Inner: base`)
    // the way generated code does: each hop through its own Create.
    private static object Chained(Assembly asm, string inner, string outer, object value)
    {
        var innerValue = asm.GetType($"Test.Aggregate.{inner}")!
            .GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [value])!;
        return asm.GetType($"Test.Aggregate.{outer}")!
            .GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [innerValue])!;
    }

    private static object EntryList(Assembly asm, params object[] entries)
    {
        var entryType = asm.GetType("Test.Aggregate.Entry")!;
        var of = typeof(TrulicList).GetMethod("Of")!.MakeGenericMethod(entryType);
        var array = Array.CreateInstance(entryType, entries.Length);
        for (var i = 0; i < entries.Length; i++) array.SetValue(entries[i], i);
        return of.Invoke(null, [array])!;
    }

    private static (Assembly Asm, object Full, object Empty) Fixture()
    {
        var asm = CompileToAssembly(Module);
        var full = EntryList(asm,
            Entry(asm, "b", 2.5m, 2),
            Entry(asm, "B", 0.5m, 1),
            Entry(asm, "a", 2.5m, 3));
        return (asm, full, EntryList(asm));
    }

    private static string Label(object entry) =>
        (string)entry.GetType().GetProperty("Label")!.GetValue(entry)!;

    [Fact]
    public void Sum_TotalsADecimalSelector_AndAnEmptyListIsZero()
    {
        var (asm, full, empty) = Fixture();
        var spent = GetFunction(asm, "Test.Aggregate", "Spent");

        Assert.Equal(Rational.FromDecimal(5.5m), (Rational)spent.Invoke(null, [full])!);
        Assert.Equal(default(Rational), (Rational)spent.Invoke(null, [empty])!);
    }

    [Fact]
    public void Sum_OverAWholeNumberSelector_IsASixtyFourBitTotal()
    {
        var (asm, full, _) = Fixture();

        Assert.Equal(6L, (long)GetFunction(asm, "Test.Aggregate", "Units").Invoke(null, [full])!);
        // Three billion does not fit an `int`: a LINQ `Sum` over the host's
        // own inference would overflow here, and `Integer` is 64-bit.
        Assert.Equal(3_000_000_000L,
            (long)GetFunction(asm, "Test.Aggregate", "Billions").Invoke(null, [full])!);
    }

    [Fact]
    public void Sum_OverAnAliasSelector_TotalsTheBase()
    {
        var (asm, full, _) = Fixture();

        Assert.Equal(Rational.FromDecimal(5.5m), (Rational)GetFunction(asm, "Test.Aggregate", "Priced").Invoke(null, [full])!);
        // An alias of an alias totals the same way: the emitted struct
        // converts to every type in its chain, not only its direct base.
        Assert.Equal(Rational.FromDecimal(5.5m), (Rational)GetFunction(asm, "Test.Aggregate", "Tiered").Invoke(null, [full])!);
        // The whole-number overload and a predicate meet the same conversion.
        Assert.Equal(6L, (long)GetFunction(asm, "Test.Aggregate", "Scored").Invoke(null, [full])!);
        Assert.Equal(2L, (long)GetFunction(asm, "Test.Aggregate", "Lively").Invoke(null, [full])!);
    }

    [Fact]
    public void Sum_ComposesWithFilter()
    {
        var (asm, full, _) = Fixture();

        Assert.Equal(new Rational(5, 1), (Rational)GetFunction(asm, "Test.Aggregate", "Chained").Invoke(null, [full])!);
    }

    [Fact]
    public void Count_CountsTheMatchingElements_AndAnEmptyListIsZero()
    {
        var (asm, full, empty) = Fixture();
        var expensive = GetFunction(asm, "Test.Aggregate", "Expensive");

        Assert.Equal(2L, (long)expensive.Invoke(null, [full])!);
        Assert.Equal(0L, (long)expensive.Invoke(null, [empty])!);
    }

    [Fact]
    public void MinAndMax_AreNoneOnAnEmptyList()
    {
        var (asm, _, empty) = Fixture();

        var cheapest = GetFunction(asm, "Test.Aggregate", "Cheapest").Invoke(null, [empty])!;
        var dearest = GetFunction(asm, "Test.Aggregate", "Dearest").Invoke(null, [empty])!;

        Assert.False((bool)cheapest.GetType().GetProperty("IsSome")!.GetValue(cheapest)!);
        Assert.False((bool)dearest.GetType().GetProperty("IsSome")!.GetValue(dearest)!);
    }

    [Fact]
    public void MinAndMax_KeepTheFirstOfEqualKeys()
    {
        var (asm, full, _) = Fixture();

        var cheapest = GetFunction(asm, "Test.Aggregate", "Cheapest").Invoke(null, [full])!;
        var dearest = GetFunction(asm, "Test.Aggregate", "Dearest").Invoke(null, [full])!;

        Assert.Equal("B", Label(cheapest.GetType().GetProperty("Value")!.GetValue(cheapest)!));
        // "b" and "a" both spend 2.5; the first one in sequence order wins.
        Assert.Equal("b", Label(dearest.GetType().GetProperty("Value")!.GetValue(dearest)!));
    }

    [Fact]
    public void Min_OverAStringKey_OrdersByCodePoint()
    {
        var (asm, full, _) = Fixture();

        var first = GetFunction(asm, "Test.Aggregate", "FirstLabel").Invoke(null, [full])!;

        // "B" (U+0042) is below "a" (U+0061) by code point; a culture order
        // would put "a" first.
        Assert.Equal("B", Label(first.GetType().GetProperty("Value")!.GetValue(first)!));
    }
}
