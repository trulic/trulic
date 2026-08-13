using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// End-to-end coverage for the collection and map intrinsics defined in
/// <c>ExpressionEmitter</c> (NativeMethodMap, CollectionLinqMap,
/// ScalarLinqMap, OptionWrappedMethods, plus the <c>.length</c> member).
/// <c>.map</c> and <c>.filter</c> already have coverage in
/// <see cref="CodeGenExecutionTests"/>; this file covers the remaining ops.
/// </summary>
public class CollectionMapIntrinsicsE2ETests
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
            "TrulicCollExec_" + Guid.NewGuid().ToString("N"),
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

    // -----------------------------------------------------------------
    // NativeMethodMap — direct delegation to TrulicList/TrulicMap.
    // -----------------------------------------------------------------

    [Fact]
    public void Add_AppendsItemToList()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Append(items: List<Int32>, x: Int32): List<Int32>
            {
              return items.add(x);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Append");
        var input = TrulicList.Of(1, 2, 3);
        var result = (TrulicList<int>)method.Invoke(null, [input, 4])!;

        Assert.Equal(TrulicList.Of(1, 2, 3, 4), result);
    }

    [Fact]
    public void Contains_ReturnsTrueWhenPresent()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Has(items: List<Int32>, x: Int32): Boolean
            {
              return items.contains(x);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Has");
        var input = TrulicList.Of(1, 2, 3);

        Assert.True((bool)method.Invoke(null, [input, 2])!);
        Assert.False((bool)method.Invoke(null, [input, 42])!);
    }

    [Fact]
    public void ContainsKey_ReturnsTrueWhenKeyPresent()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Has(m: Map<String, Int32>, k: String): Boolean
            {
              return m.containsKey(k);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Has");
        var input = TrulicMap.Of(("a", 1), ("b", 2));

        Assert.True((bool)method.Invoke(null, [input, "a"])!);
        Assert.False((bool)method.Invoke(null, [input, "missing"])!);
    }

    [Fact]
    public void ListGet_ReturnsOptionForHitAndOutOfRange()
    {
        // `.get` is the symmetric Option-returning lookup on both collection
        // kinds (#393): list index miss and map key miss both surface as None.
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Lookup(items: List<Int32>, i: Integer): Option<Int32>
            {
              return items.get(i);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Lookup");
        var input = TrulicList.Of(10, 20, 30);

        var hit = (Option<int>)method.Invoke(null, [input, 1L])!;
        var missHigh = (Option<int>)method.Invoke(null, [input, 3L])!;
        var missNegative = (Option<int>)method.Invoke(null, [input, -1L])!;

        Assert.True(hit.IsSome);
        Assert.Equal(20, hit.Value);
        Assert.False(missHigh.IsSome);
        Assert.False(missNegative.IsSome);
    }

    [Fact]
    public void ListIndex_ReturnsElement_AndThrowsOnOutOfRange()
    {
        // `[i]` stays the checked-throw defect path (§3.11): a hit returns the
        // element directly; an out-of-bounds index throws rather than reject.
        var asm = CompileToAssembly("""
            module Test.Coll
            pure At(items: List<Int32>, i: Integer): Int32
            {
              return items[i];
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "At");
        var input = TrulicList.Of(10, 20, 30);

        Assert.Equal(20, (int)method.Invoke(null, [input, 1L])!);

        var thrown = Assert.Throws<TargetInvocationException>(
            () => method.Invoke(null, [input, 3L]));
        Assert.IsType<ArgumentOutOfRangeException>(thrown.InnerException);
    }

    [Fact]
    public void MapGet_ReturnsOptionForMissingAndPresentKeys()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Lookup(m: Map<String, Int32>, k: String): Option<Int32>
            {
              return m.get(k);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Lookup");
        var input = TrulicMap.Of(("a", 1), ("b", 2));

        var hit = (Option<int>)method.Invoke(null, [input, "a"])!;
        var miss = (Option<int>)method.Invoke(null, [input, "missing"])!;

        Assert.True(hit.IsSome);
        Assert.Equal(1, hit.Value);
        Assert.False(miss.IsSome);
    }

    [Fact]
    public void MapSet_ReturnsNewMapWithKeyAssigned()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Put(m: Map<String, Int32>, k: String, v: Int32): Map<String, Int32>
            {
              return m.set(k, v);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Put");
        var input = TrulicMap.Of(("a", 1));
        var result = (TrulicMap<string, int>)method.Invoke(null, [input, "b", 2])!;

        Assert.True(result.ContainsKey("a"));
        Assert.True(result.ContainsKey("b"));
        Assert.Equal(2, result.Get("b").Value);
    }

    [Fact]
    public void ListSet_ReplacesAtIndex_AndThrowsOnOutOfRange()
    {
        // `.set` on a List replaces at an index that must exist (#577): the
        // hit returns a new list, the original is untouched. An out-of-range
        // index is the checked-throw defect path (§3.11), matching `[]` —
        // unlike `Map.set`, which inserts an absent key, a list cannot extend.
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Put(items: List<Int32>, i: Integer, v: Int32): List<Int32>
            {
              return items.set(i, v);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Put");
        var input = TrulicList.Of(10, 20, 30);

        var result = (TrulicList<int>)method.Invoke(null, [input, 1L, 99])!;
        Assert.Equal(TrulicList.Of(10, 99, 30), result);
        Assert.Equal(TrulicList.Of(10, 20, 30), input);

        var thrown = Assert.Throws<TargetInvocationException>(
            () => method.Invoke(null, [input, 3L, 99]));
        Assert.IsType<ArgumentOutOfRangeException>(thrown.InnerException);
    }

    // -----------------------------------------------------------------
    // CollectionLinqMap — .sort. (.map, .filter already covered.)
    // -----------------------------------------------------------------

    [Fact]
    public void Sort_OrdersAscendingByKey()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Asc(items: List<Int32>): List<Int32>
            {
              return items.sort(x => x);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Asc");
        var input = TrulicList.Of(3, 1, 4, 1, 5, 9, 2, 6);
        var result = (TrulicList<int>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of(1, 1, 2, 3, 4, 5, 6, 9), result);
    }

    [Theory]
    [InlineData("items.filter(x => x > 0)", 2, 2)]
    [InlineData("items.map(x => x + 1)", 3, 4)]
    [InlineData("items.sort(x => x)", 3, 2)]
    public void Intrinsics_OnCollectionIntrinsicReceivers_CompileAndExecute(
        string receiver,
        int expectedLength,
        int valuePresent)
    {
        var asm = CompileToAssembly($$"""
            module Test.Coll
            pure Size(items: List<Int32>): Int32
            {
              return {{receiver}}.length;
            }

            pure HasValue(items: List<Int32>): Boolean
            {
              return {{receiver}}.contains({{valuePresent}});
            }

            pure AnyPositive(items: List<Int32>): Boolean
            {
              return {{receiver}}.any(x => x > 0);
            }

            pure Take(items: List<Int32>): Option<Int32>
            {
              return {{receiver}}.firstOrNone();
            }
            """);

        var input = TrulicList.Of(-1, 2, 3);

        var size = GetFunction(asm, "Test.Coll", "Size");
        var hasValue = GetFunction(asm, "Test.Coll", "HasValue");
        var anyPositive = GetFunction(asm, "Test.Coll", "AnyPositive");
        var first = GetFunction(asm, "Test.Coll", "Take");

        Assert.Equal(expectedLength, (int)size.Invoke(null, [input])!);
        Assert.True((bool)hasValue.Invoke(null, [input])!);
        Assert.True((bool)anyPositive.Invoke(null, [input])!);

        var firstValue = (Option<int>)first.Invoke(null, [input])!;
        Assert.True(firstValue.IsSome);
    }

    // -----------------------------------------------------------------
    // ScalarLinqMap — fold/reduce + any/all and their aliases.
    // -----------------------------------------------------------------

    [Fact]
    public void Fold_AccumulatesWithSeed()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure SumWithBase(items: List<Int32>): Int32
            {
              return items.fold(100, acc => x => acc + x);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "SumWithBase");
        var input = TrulicList.Of(1, 2, 3, 4);
        var result = (int)method.Invoke(null, [input])!;

        Assert.Equal(110, result);
    }

    [Fact]
    public void Reduce_AccumulatesWithoutSeed()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Sum(items: List<Int32>): Int32
            {
              return items.reduce(acc => x => acc + x);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Sum");
        var input = TrulicList.Of(1, 2, 3, 4);
        var result = (int)method.Invoke(null, [input])!;

        Assert.Equal(10, result);
    }

    [Fact]
    public void Fold_IntegerLiteralSeed_OverIntegerList_CompilesAndExecutes()
    {
        // Fold-seed width: `xs.fold(0, …)` over List<Integer> emitted
        // `Aggregate(0, …)` — the bare `int` seed fixed TAccumulate=int
        // against `long` elements, failing HOST compile (CS0266/CS1662).
        // The declared Integer return targets the seed at `long` through
        // EmitCoerced, the scalar sibling of the untargeted list-literal
        // width pin (55775a9).
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Sum(items: List<Integer>): Integer
            {
              return items.fold(0, acc => x => acc + x);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Sum");
        var input = TrulicList.Of(1L, 2L, 3L);
        var result = (long)method.Invoke(null, [input])!;

        Assert.Equal(6L, result);
    }

    [Fact]
    public void Fold_NegatedLiteralSeed_OverIntegerList_CompilesAndExecutes()
    {
        // A negated seed parses as UnaryExpr("-", literal) — the same shape
        // ManifestEmitter.LiteralCastType sees through (322cbf0); the width
        // pin must see through it too.
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Sum(items: List<Integer>): Integer
            {
              return items.fold(-5, acc => x => acc + x);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Sum");
        var input = TrulicList.Of(1L, 2L, 3L);
        var result = (long)method.Invoke(null, [input])!;

        Assert.Equal(1L, result);
    }

    [Fact]
    public void Fold_IntegerLiteralSeed_OverDecimalList_CompilesAndExecutes()
    {
        // The Decimal variant: an integer-literal seed in a Decimal fold
        // fixed TAccumulate=int against `decimal` elements. The declared
        // Decimal return targets the seed at `decimal`; a decimal-literal
        // seed needs no pin (it already carries the `m` suffix).
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Total(xs: List<Decimal>): Decimal
            {
              return xs.fold(0, acc => x => acc + x);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Total");
        var input = TrulicList.Of(1.5m, 2.5m);
        var result = (decimal)method.Invoke(null, [input])!;

        Assert.Equal(4.0m, result);
    }

    [Theory]
    [InlineData("any")]
    [InlineData("exists")]
    [InlineData("some")]
    public void Any_AndAliases_ReturnTrueWhenPredicateMatches(string opName)
    {
        var asm = CompileToAssembly($$"""
            module Test.Coll
            pure HasPositive(items: List<Int32>): Boolean
            {
              return items.{{opName}}(x => x > 0);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "HasPositive");

        Assert.True((bool)method.Invoke(null, [TrulicList.Of(-1, 2, -3)])!);
        Assert.False((bool)method.Invoke(null, [TrulicList.Of(-1, -2, -3)])!);
    }

    [Theory]
    [InlineData("all")]
    [InlineData("forall")]
    [InlineData("every")]
    public void All_AndAliases_ReturnTrueOnlyWhenAllMatch(string opName)
    {
        var asm = CompileToAssembly($$"""
            module Test.Coll
            pure AllPositive(items: List<Int32>): Boolean
            {
              return items.{{opName}}(x => x > 0);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "AllPositive");

        Assert.True((bool)method.Invoke(null, [TrulicList.Of(1, 2, 3)])!);
        Assert.False((bool)method.Invoke(null, [TrulicList.Of(1, -2, 3)])!);
    }

    // -----------------------------------------------------------------
    // OptionWrappedMethods — empty and non-empty list cases.
    // -----------------------------------------------------------------

    [Fact]
    public void Head_ReturnsSomeForNonEmptyAndNoneForEmpty()
    {
        // Function named `Take` instead of `First` to avoid colliding with
        // the C# LINQ `First()` call the emitter uses internally when
        // expanding `.head()`. The name-collision case itself is a known
        // codegen gap; see follow-up issue.
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Take(items: List<Int32>): Option<Int32>
            {
              return items.head();
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Take");

        var nonEmpty = (Option<int>)method.Invoke(null, [TrulicList.Of(42, 7, 1)])!;
        var empty = (Option<int>)method.Invoke(null, [TrulicList.Empty<int>()])!;

        Assert.True(nonEmpty.IsSome);
        Assert.Equal(42, nonEmpty.Value);
        Assert.False(empty.IsSome);
    }

    [Fact]
    public void FirstOrNone_ReturnsSomeForNonEmptyAndNoneForEmpty()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Take(items: List<Int32>): Option<Int32>
            {
              return items.firstOrNone();
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Take");

        var nonEmpty = (Option<int>)method.Invoke(null, [TrulicList.Of(42, 7, 1)])!;
        var empty = (Option<int>)method.Invoke(null, [TrulicList.Empty<int>()])!;

        Assert.True(nonEmpty.IsSome);
        Assert.Equal(42, nonEmpty.Value);
        Assert.False(empty.IsSome);
    }

    // -----------------------------------------------------------------
    // .length — list and map member; lowered to TrulicString.Length, whose
    // overloads keep element count for collections (#375).
    // -----------------------------------------------------------------

    [Fact]
    public void Length_OnList_ReturnsElementCount()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Size(items: List<Int32>): Int32
            {
              return items.length;
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Size");

        Assert.Equal(0, (int)method.Invoke(null, [TrulicList.Empty<int>()])!);
        Assert.Equal(3, (int)method.Invoke(null, [TrulicList.Of(1, 2, 3)])!);
    }

    [Fact]
    public void Length_OnMap_ReturnsEntryCount()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Size(m: Map<String, Int32>): Int32
            {
              return m.length;
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Size");

        Assert.Equal(0, (int)method.Invoke(null, [TrulicMap.Empty<string, int>()])!);
        Assert.Equal(2, (int)method.Invoke(null, [TrulicMap.Of(("a", 1), ("b", 2))])!);
    }

    // -----------------------------------------------------------------
    // List.Repeat — count-driven list construction.
    // -----------------------------------------------------------------

    [Fact]
    public void ListRepeat_BuildsCountSizedList()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure EqualWeights(n: Integer): List<Decimal>
            {
              return List.Repeat(1.0, n);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "EqualWeights");

        Assert.Equal(TrulicList.Of(1.0m, 1.0m, 1.0m), (TrulicList<decimal>)method.Invoke(null, [3L])!);
        Assert.Equal(TrulicList.Empty<decimal>(), (TrulicList<decimal>)method.Invoke(null, [0L])!);
    }

    [Fact]
    public void ListRepeat_ZeroCount_SeedsTypedEmptyFold()
    {
        // `List.Repeat(_, 0)` is the idiom for a typed empty fold seed —
        // the `[]` literal cannot infer its element type on its own.
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Total(xs: List<Decimal>): Decimal
            {
              let doubled = xs.fold(List.Repeat(0.0, 0), acc => x => acc.add(x * 2.0));
              return doubled.fold(0.0, acc => x => acc + x);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Total");

        Assert.Equal(12.0m, (decimal)method.Invoke(null, [TrulicList.Of(1.0m, 2.0m, 3.0m)])!);
    }
}
