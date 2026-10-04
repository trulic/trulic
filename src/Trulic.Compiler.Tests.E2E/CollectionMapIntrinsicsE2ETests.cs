using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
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

    /// <summary>
    /// The twin of <see cref="ContainsKey_ReturnsTrueWhenKeyPresent"/>, on a
    /// member a map does carry (#810). <c>contains</c> is the ELEMENT test and
    /// a map's element is an ENTRY, so the entry form RUNS — this executes it
    /// rather than reasoning about it, because the receiver-typed rule admits
    /// the pair on the strength of exactly this program.
    /// </summary>
    [Fact]
    public void Contains_OnAMap_AnswersForAnEntry()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure EveryEntryIsItsOwn(m: Map<String, Int32>): Boolean
            {
              return m.any(kv => m.contains(kv));
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "EveryEntryIsItsOwn");

        Assert.True((bool)method.Invoke(null, [TrulicMap.Of(("a", 1), ("b", 2))])!);
    }

    /// <summary>
    /// The half the receiver axis cannot take, and the reason. A KEY-shaped
    /// argument names no operation on a map, and separating it from the entry
    /// form above reads the ARGUMENT — so this one stays the host's, as CS1929
    /// (<c>probes/979-map-contains-passes-check</c>).
    /// </summary>
    [Fact]
    public void Contains_OnAMapWithAKey_IsNotRefusedHere()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.Coll
            pure Has(m: Map<String, Int32>, k: String): Boolean
            {
              return m.contains(k);
            }
            """)]).Diagnostics;

        Assert.DoesNotContain(
            diagnostics, d => d.Code == DiagnosticCodes.IntrinsicMemberReceiver);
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
    public void MapRemove_IsImmutableTotalAndKeepsRemainingKeyOrder()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Remove(m: Map<String, Int32>, k: String): Map<String, Int32>
            {
              return m.remove(k);
            }

            pure EmptySummary(m: Map<String, Int32>): Integer
            {
              let empty = m.remove("only");
              return empty.keys.fold(0, acc => _ => acc + 1) + empty.values.length + empty.length;
            }
            """);

        var remove = GetFunction(asm, "Test.Coll", "Remove");
        var input = TrulicMap.Of(("c", 3), ("a", 1), ("b", 2));
        var removed = (TrulicMap<string, int>)remove.Invoke(null, [input, "b"])!;
        var absent = (TrulicMap<string, int>)remove.Invoke(null, [input, "missing"])!;

        Assert.Equal(new[] { "a", "c" }, removed.Select(pair => pair.Key));
        Assert.Equal(input, absent);
        Assert.True(input.ContainsKey("b"));
        Assert.Equal(0L, GetFunction(asm, "Test.Coll", "EmptySummary")
            .Invoke(null, [TrulicMap.Of(("only", 1))]));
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

    [Fact]
    public void Last_ReturnsFinalElementAndMirrorsHeadForSingleton()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure TakeLast(items: List<Int32>): Option<Int32>
            {
              return items.last;
            }

            pure TakeHead(items: List<Int32>): Option<Int32>
            {
              return items.head;
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "TakeLast");
        var singleton = (Option<int>)method.Invoke(null, [TrulicList.Of(42)])!;
        var many = (Option<int>)method.Invoke(null, [TrulicList.Of(42, 7, 1)])!;
        var empty = (Option<int>)method.Invoke(null, [TrulicList.Empty<int>()])!;
        var singletonHead = (Option<int>)GetFunction(asm, "Test.Coll", "TakeHead")
            .Invoke(null, [TrulicList.Of(42)])!;

        Assert.Equal(Option.Some(42), singleton);
        Assert.Equal(singletonHead, singleton);
        Assert.Equal(Option.Some(1), many);
        Assert.Equal(Option.None<int>(), empty);
    }

    [Fact]
    public void Distinct_UsesDeclaredEqualityAndKeepsFirstOccurrenceOrder()
    {
        var asm = CompileToAssembly("""
            module Test.Coll

            shape Point {
              X: Integer
            }

            entity Customer {
              Id: String
              Name: String
            }

            pure Stable(items: List<Integer>): List<Integer>
            {
              return items.distinct();
            }

            pure PointCount(items: List<Point>): Integer
            {
              return items.distinct().length;
            }

            pure CustomerCount(items: List<Customer>): Integer
            {
              return items.distinct().length;
            }
            """);

        var stable = GetFunction(asm, "Test.Coll", "Stable");
        Assert.Equal(
            TrulicList.Of(3L, 1L, 2L),
            (TrulicList<long>)stable.Invoke(null, [TrulicList.Of(3L, 1L, 3L, 2L, 1L)])!);

        var pointType = asm.GetType("Test.Coll.Point")!;
        var points = TrulicListOf(pointType,
            Activator.CreateInstance(pointType, 1L)!,
            Activator.CreateInstance(pointType, 1L)!);
        Assert.Equal(1L, GetFunction(asm, "Test.Coll", "PointCount").Invoke(null, [points]));

        var customerType = asm.GetType("Test.Coll.Customer")!;
        var customers = TrulicListOf(customerType,
            Activator.CreateInstance(customerType, "C-1", "Ada")!,
            Activator.CreateInstance(customerType, "C-1", "Grace")!);
        Assert.Equal(1L, GetFunction(asm, "Test.Coll", "CustomerCount").Invoke(null, [customers]));
    }

    [Fact]
    public void Flatten_CollapsesOneListLevelInOuterThenInnerOrder()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Flatten(items: List<List<Int32>>): List<Int32>
            {
              return items.flatten;
            }
            """);
        var method = GetFunction(asm, "Test.Coll", "Flatten");

        Assert.Equal(
            TrulicList.Of(1, 2, 3),
            (TrulicList<int>)method.Invoke(null,
                [TrulicList.Of(TrulicList.Of(1, 2), TrulicList.Empty<int>(), TrulicList.Of(3))])!);
        Assert.Equal(
            TrulicList.Empty<int>(),
            (TrulicList<int>)method.Invoke(null, [TrulicList.Empty<TrulicList<int>>()])!);
        Assert.Equal(
            TrulicList.Empty<int>(),
            (TrulicList<int>)method.Invoke(null,
                [TrulicList.Of(TrulicList.Empty<int>(), TrulicList.Empty<int>())])!);
    }

    [Fact]
    public void CollectionAliases_CompileAndExecuteThroughIntrinsicLowering()
    {
        const string source = """
            module Test.AliasCollections

            type Numbers: List<Int32>
            type Batches: List<Numbers>
            type Index: Map<String, Int32>

            pure Final(values: Numbers): Option<Int32>
              verify "final" { ([1]) == Some(1) }
            { return values.last; }

            pure Unique(values: Numbers): List<Int32>
              verify "unique" { ([1, 1]) == [1] }
            { return values.distinct(); }

            pure Flat(values: Batches): List<Int32>
              verify "flat" { ([]) == [] }
            { return values.flatten; }

            pure Without(values: Index): Map<String, Int32>
              verify "without" { (Map<String, Int32> { }) == Map<String, Int32> { } }
            { return values.remove("x"); }
            """;
        var module = TrulicParser.Parse(source);
        var errors = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);

        var asm = CompileToAssembly(source);
        var numbersType = asm.GetType("Test.AliasCollections.Numbers")!;
        var batchesType = asm.GetType("Test.AliasCollections.Batches")!;
        var indexType = asm.GetType("Test.AliasCollections.Index")!;
        var numbers = Activator.CreateInstance(numbersType, TrulicList.Of(3, 1, 3))!;
        var second = Activator.CreateInstance(numbersType, TrulicList.Of(2, 4))!;
        var batches = Activator.CreateInstance(
            batchesType, TrulicListOf(numbersType, numbers, second))!;
        var index = Activator.CreateInstance(
            indexType, TrulicMap.Of(("x", 1), ("y", 2)))!;

        Assert.Equal(Option.Some(3), GetFunction(asm, "Test.AliasCollections", "Final")
            .Invoke(null, [numbers]));
        Assert.Equal(TrulicList.Of(3, 1), GetFunction(asm, "Test.AliasCollections", "Unique")
            .Invoke(null, [numbers]));
        Assert.Equal(TrulicList.Of(3, 1, 3, 2, 4), GetFunction(asm, "Test.AliasCollections", "Flat")
            .Invoke(null, [batches]));
        Assert.Equal(TrulicMap.Of(("y", 2)), GetFunction(asm, "Test.AliasCollections", "Without")
            .Invoke(null, [index]));
    }

    [Fact]
    public void GenericCallResultsAndNumericSlots_CompileAndExecute()
    {
        var asm = CompileToAssembly("""
            module Test.IntrinsicComposition

            pure Items(): List<Int32>
              verify "items" { () == [3, 1, 3] }
            { return [3, 1, 3]; }

            pure Index(): Map<String, Int32>
              verify "index" { () == Map<String, Int32> { "x": 1 } }
            { return Map<String, Int32> { "x": 1 }; }

            pure Final(): Option<Int32>
              verify "final" { () == Some(3) }
            { return Items().last; }

            pure Unique(): List<Int32>
              verify "unique" { () == [3, 1] }
            { return Items().distinct(); }

            pure Without(): Map<String, Int32>
              verify "without" { () == Map<String, Int32> { } }
            { return Index().remove("x"); }

            pure WideRemove(values: Map<Integer, String>, key: Int32): Map<Integer, String>
              verify "wide key" { (Map<Integer, String> { 1: "x" }, 1) == Map<Integer, String> { } }
            { return values.remove(key); }
            """);

        Assert.Equal(Option.Some(3), GetFunction(asm, "Test.IntrinsicComposition", "Final")
            .Invoke(null, []));
        Assert.Equal(TrulicList.Of(3, 1), GetFunction(asm, "Test.IntrinsicComposition", "Unique")
            .Invoke(null, []));
        Assert.Equal(TrulicMap.Empty<string, int>(), GetFunction(asm, "Test.IntrinsicComposition", "Without")
            .Invoke(null, []));
        Assert.Equal(TrulicMap.Empty<long, string>(), GetFunction(asm, "Test.IntrinsicComposition", "WideRemove")
            .Invoke(null, [TrulicMap.Of((1L, "x")), 1]));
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
            pure Size(items: List<Int32>): Integer
            {
              return items.length;
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Size");

        Assert.Equal(0, (long)method.Invoke(null, [TrulicList.Empty<int>()])!);
        Assert.Equal(3, (long)method.Invoke(null, [TrulicList.Of(1, 2, 3)])!);
    }

    [Fact]
    public void Length_OnMap_ReturnsEntryCount()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Size(m: Map<String, Int32>): Integer
            {
              return m.length;
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Size");

        Assert.Equal(0, (long)method.Invoke(null, [TrulicMap.Empty<string, int>()])!);
        Assert.Equal(2, (long)method.Invoke(null, [TrulicMap.Of(("a", 1), ("b", 2))])!);
    }

    /// <summary>
    /// <c>.length</c> over a list-producing intrinsic's result — the #728 shape.
    /// The grid pins that these COMPILE; this pins the count they return, so a
    /// materialization that loses or duplicates elements fails here rather than
    /// passing as "it compiles now".
    /// </summary>
    [Theory]
    [InlineData("items.filter(x => x > 0)", 2)]
    [InlineData("items.map(x => x + 1)", 3)]
    [InlineData("items.sort(x => x)", 3)]
    [InlineData("items.filter(x => x > 0).map(x => x + 1)", 2)]
    public void Length_OnListProducingIntrinsicResult_ReturnsElementCount(
        string receiver, int expected)
    {
        var asm = CompileToAssembly($$"""
            module Test.Coll
            pure Direct(items: List<Int32>): Integer
            {
              return {{receiver}}.length;
            }

            pure Bound(items: List<Int32>): Integer
            {
              let ys = {{receiver}};
              return ys.length;
            }

            pure CallForm(items: List<Int32>): Integer
            {
              return {{receiver}}.length();
            }
            """);

        var input = TrulicList.Of(-1, 2, 3);

        foreach (var name in new[] { "Direct", "Bound", "CallForm" })
            Assert.Equal(expected, (long)GetFunction(asm, "Test.Coll", name).Invoke(null, [input])!);
    }

    /// <summary>
    /// One list type appears in the emitted surface — #728's second acceptance
    /// criterion, stated as a property over the emitted text.
    /// <para>
    /// Asserting the RETURNED value's type cannot state this: a declared return
    /// type applies the implicit conversion, so the call hands back a
    /// <c>TrulicList</c> whichever type the intrinsic produced. The type split
    /// is only observable where no declared type coerces it — an intermediate
    /// <c>var</c> binding — and it is the emitted text that says so.
    /// <c>ImmutableDictionary</c> stays legal: the boundary parsers emit it, and
    /// no intrinsic dispatches on it.
    /// </para>
    /// </summary>
    [Fact]
    public void EmittedSurface_CarriesNoImmutableList()
    {
        var emitted = CSharpEmitter.Emit(TrulicParser.Parse("""
            module Test.Coll
            pure Bound(items: List<Int32>): Int32
            {
              let ys = items.filter(x => x > 0);
              let zs = ys.map(x => x + 1);
              let ws = zs.sort(x => x);
              return ws.length;
            }

            pure Nested(items: List<Int32>): List<Int32>
            {
              return items.filter(x => x > 0).map(x => x + 1).sort(x => x);
            }
            """)).ToList();

        Assert.NotEmpty(emitted);
        foreach (var file in emitted)
        {
            Assert.DoesNotContain("ImmutableList", file.SourceText, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The CALL spelling of <c>.length</c> on each receiver the member accepts.
    /// <c>ExpressionEmitter</c> has carried a branch for this form throughout,
    /// but <c>length</c> was absent from <c>IntrinsicMemberCalls</c>, so the
    /// unknown-member-call analyzer refused the program before the branch could
    /// run (#728).
    /// </summary>
    [Fact]
    public void LengthCallForm_OnEveryReceiver_ReturnsTheSameCountAsTheMemberForm()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure ListSize(items: List<Int32>): Integer
            {
              return items.length();
            }

            pure MapSize(m: Map<String, Int32>): Integer
            {
              return m.length();
            }

            pure TextSize(s: String): Integer
            {
              return s.length();
            }
            """);

        Assert.Equal(3, (long)GetFunction(asm, "Test.Coll", "ListSize")
            .Invoke(null, [TrulicList.Of(1, 2, 3)])!);
        Assert.Equal(2, (long)GetFunction(asm, "Test.Coll", "MapSize")
            .Invoke(null, [TrulicMap.Of(("a", 1), ("b", 2))])!);
        Assert.Equal(4, (long)GetFunction(asm, "Test.Coll", "TextSize")
            .Invoke(null, ["café"])!);
    }

    /// <summary>
    /// `.text` is the other built-in projection (#724), and it carried the same
    /// vocabulary split as `.length`: the emitter lowers both spellings, but
    /// `text` was absent from <c>IntrinsicMemberCalls</c>, so the analyzer
    /// refused the CALL form on every receiver — and suggested `get`, which
    /// renders nothing. Both spellings must produce the one rendering.
    /// </summary>
    [Fact]
    public void TextCallForm_MatchesTheMemberForm()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure ListMember(items: List<Int32>): String
            {
              return items.text;
            }

            pure ListCall(items: List<Int32>): String
            {
              return items.text();
            }

            pure NumberCall(n: Integer): String
            {
              return n.text();
            }

            pure FlagCall(b: Boolean): String
            {
              return b.text();
            }
            """);

        var input = TrulicList.Of(1, 2, 3);
        var member = (string)GetFunction(asm, "Test.Coll", "ListMember").Invoke(null, [input])!;
        var call = (string)GetFunction(asm, "Test.Coll", "ListCall").Invoke(null, [input])!;

        Assert.Equal(member, call);
        Assert.Equal("[1, 2, 3]", call);
        Assert.Equal("-1234", (string)GetFunction(asm, "Test.Coll", "NumberCall")
            .Invoke(null, [-1234L])!);
        // Trulic's spelling, not the host's `True` (§3.1.2).
        Assert.Equal("true", (string)GetFunction(asm, "Test.Coll", "FlagCall")
            .Invoke(null, [true])!);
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

    /// <summary>
    /// `take` and `drop` are documented total, so the count is unrestricted and
    /// the boundaries are the claim: past the length, at zero, and negative.
    /// A `Take(int)` lowering would not survive the first row — an `Integer`
    /// emits as `long` (#729).
    /// </summary>
    [Theory]
    [InlineData(2L, new[] { 10, 20 })]
    [InlineData(3L, new[] { 10, 20, 30 })]
    [InlineData(99L, new[] { 10, 20, 30 })]
    [InlineData(0L, new int[0])]
    [InlineData(-1L, new int[0])]
    [InlineData(long.MaxValue, new[] { 10, 20, 30 })]
    public void Take_ClampsAtBothEnds(long count, int[] expected)
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure First(items: List<Int32>, n: Integer): List<Int32>
            {
              return items.take(n);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "First");
        var result = (TrulicList<int>)method.Invoke(null, [TrulicList.Of(10, 20, 30), count])!;

        Assert.Equal(TrulicList.Of(expected), result);
    }

    [Theory]
    [InlineData(1L, new[] { 20, 30 })]
    [InlineData(3L, new int[0])]
    [InlineData(99L, new int[0])]
    [InlineData(0L, new[] { 10, 20, 30 })]
    [InlineData(-1L, new[] { 10, 20, 30 })]
    [InlineData(long.MaxValue, new int[0])]
    public void Drop_ClampsAtBothEnds(long count, int[] expected)
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Rest(items: List<Int32>, n: Integer): List<Int32>
            {
              return items.drop(n);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Rest");
        var result = (TrulicList<int>)method.Invoke(null, [TrulicList.Of(10, 20, 30), count])!;

        Assert.Equal(TrulicList.Of(expected), result);
    }

    /// <summary>
    /// `sort` then `reverse` is the descending rank #729 needs. A negated key
    /// gives it for a number and cannot for a `String`, which is why `reverse`
    /// exists rather than a descending flag on `sort`.
    /// </summary>
    [Fact]
    public void Reverse_ComposesWithSort_ForDescendingRankOnAStringKey()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Ranked(items: List<String>): List<String>
            {
              return items.sort(s => s).reverse();
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Ranked");
        var input = TrulicList.Of("pear", "apple", "fig");
        var result = (TrulicList<string>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of("pear", "fig", "apple"), result);
    }

    [Fact]
    public void Reverse_OnTheEmptyList_IsTheEmptyList()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Flip(items: List<Int32>): List<Int32>
            {
              return items.reverse();
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Flip");
        var result = (TrulicList<int>)method.Invoke(null, [TrulicList.Of<int>()])!;

        Assert.Equal(TrulicList.Of<int>(), result);
    }

    /// <summary>
    /// §3.12 promises `keys` in ASCENDING KEY ORDER, so the written order must
    /// not reach the result. The literal here is written c, a, b for that
    /// reason — an insertion-ordered store would pass a sorted-input test
    /// (#431, #729).
    /// </summary>
    [Fact]
    public void Keys_AscendByKey_NotByWrittenOrder()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Ks(): List<String>
            {
              return Map<String, Int32> { "c": 3, "a": 1, "b": 2 }.keys;
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Ks");
        var result = (TrulicList<string>)method.Invoke(null, [])!;

        Assert.Equal(TrulicList.Of("a", "b", "c"), result);
    }

    /// <summary>`values` follows the SAME order, so a key and its value stay
    /// aligned across the two projections — the only way to read a pair back
    /// while `entries` is deferred for want of a tuple type (ADR-0027).</summary>
    [Fact]
    public void Values_FollowTheirKeys_NotTheWrittenOrder()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Vs(): List<Int32>
            {
              return Map<String, Int32> { "c": 3, "a": 1, "b": 2 }.values;
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Vs");
        var result = (TrulicList<int>)method.Invoke(null, [])!;

        Assert.Equal(TrulicList.Of(1, 2, 3), result);
    }

    [Fact]
    public void KeysAndValues_OnTheEmptyMap_AreEmpty()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Ks(m: Map<String, Int32>): List<String>
            {
              return m.keys;
            }
            pure Vs(m: Map<String, Int32>): List<Int32>
            {
              return m.values;
            }
            """);

        var empty = new TrulicMap<string, int>();
        Assert.Equal(TrulicList.Of<string>(),
            (TrulicList<string>)GetFunction(asm, "Test.Coll", "Ks").Invoke(null, [empty])!);
        Assert.Equal(TrulicList.Of<int>(),
            (TrulicList<int>)GetFunction(asm, "Test.Coll", "Vs").Invoke(null, [empty])!);
    }

    /// <summary>Both spellings of each zero-argument Map member, since the
    /// parenless one reached a verbatim member access before #729.</summary>
    [Fact]
    public void KeysAndValues_CarryBothSpellings()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure KsProp(m: Map<String, Int32>): List<String>
            {
              return m.keys;
            }
            pure KsCall(m: Map<String, Int32>): List<String>
            {
              return m.keys();
            }
            """);

        var input = new TrulicMap<string, int>().Set("a", 1).Set("b", 2);
        var expected = TrulicList.Of("a", "b");

        Assert.Equal(expected, (TrulicList<string>)GetFunction(asm, "Test.Coll", "KsProp").Invoke(null, [input])!);
        Assert.Equal(expected, (TrulicList<string>)GetFunction(asm, "Test.Coll", "KsCall").Invoke(null, [input])!);
    }

    /// <summary>
    /// The rule #729 was filed for: a fold into a map, read back as a list.
    /// The issue's claim was that grouping had "no expression in the language
    /// at all", because no empty-map seed existed to fold into.
    /// </summary>
    [Fact]
    public void FoldIntoAMap_ThenReadItBack_ExpressesGrouping()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Distinct(ms: List<String>): List<String>
            {
              return ms.fold(Map<String, Int32> { }, acc => m => acc.set(m, 1)).keys;
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Distinct");
        var input = TrulicList.Of("b", "a", "b", "c", "a");
        var result = (TrulicList<string>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of("a", "b", "c"), result);
    }

    [Fact]
    public void FoldAndReduce_BindEveryCurriedParameterAndReturnTheAggregateType()
    {
        var asm = CompileToAssembly("""
            module Test.Aggregates

            pure Folded(values: List<String>): String {
              return values.fold("seed", acc => item => acc.slice(0, 1) + item.slice(0, 1)).slice(0, 3);
            }
            pure Reduced(values: List<String>): String {
              return values.reduce(left => right => left.slice(0, 1) + right.slice(0, 1)).slice(0, 2);
            }
            """);

        var values = TrulicList.Of("alpha", "beta", "charlie");
        Assert.Equal("sc", (string)GetFunction(asm, "Test.Aggregates", "Folded").Invoke(null, [values])!);
        Assert.Equal("ac", (string)GetFunction(asm, "Test.Aggregates", "Reduced").Invoke(null, [values])!);
    }

    [Fact]
    public void MapValues_PropertyAndCallComposeWithElementIntrinsics()
    {
        var asm = CompileToAssembly("""
            module Test.MapValues

            pure Property(values: Map<String, String>): List<String> {
              return values.values.map(value => value.slice(0, 1));
            }
            pure Call(values: Map<String, String>): List<String> {
              return values.values().map(value => value.slice(0, 1));
            }
            """);

        var values = new TrulicMap<string, string>().Set("b", "beta").Set("a", "alpha");
        var expected = TrulicList.Of("a", "b");
        Assert.Equal(expected, GetFunction(asm, "Test.MapValues", "Property").Invoke(null, [values]));
        Assert.Equal(expected, GetFunction(asm, "Test.MapValues", "Call").Invoke(null, [values]));
    }

    [Fact]
    public void MapLiteral_LastWriteWinsOnADuplicateKey()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Dup(): Int32
            {
              return Map<String, Int32> { "a": 1, "a": 2 }.get("a").Value;
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Dup");

        Assert.Equal(2, (int)method.Invoke(null, [])!);
    }

    /// <summary>
    /// The locale is an ARGUMENT, so the same input under two locales gives two
    /// answers on one machine — which is the whole point: ambient culture is
    /// banned, a named one is an ordinary input (#729, ADR-0026).
    /// </summary>
    [Theory]
    [InlineData("Invariant", "I", "i")]
    [InlineData("Turkic", "I", "\u0131")]
    [InlineData("Lithuanian", "I", "i")]
    [InlineData("Invariant", "AFTONBLADET.SE", "aftonbladet.se")]
    public void ToLower_TakesItsLocaleFromTheArgument(string locale, string input, string expected)
    {
        var asm = CompileToAssembly($$"""
            module Test.Case
            pure Fold(s: String): String
            {
              return s.toLower(Locale.{{locale}});
            }
            """);

        var method = GetFunction(asm, "Test.Case", "Fold");

        Assert.Equal(expected, (string)method.Invoke(null, [input])!);
    }

    /// <summary>
    /// The documented LIMIT of a case mapping. ADR-0026 says it does not merge
    /// `ß` with `ss` and does not decompose `ﬀ`, because Trulic offers no case
    /// fold. A future "fix" that swapped in a folding table would fail here,
    /// which is the point: the limit is a decision, not an oversight.
    /// </summary>
    [Theory]
    [InlineData("stra\u00dfe", "STRA\u00dfE")]
    [InlineData("\ufb00", "\ufb00")]
    public void ToUpper_IsACaseMapping_NotACaseFold(string input, string expected)
    {
        var asm = CompileToAssembly("""
            module Test.Case
            pure Up(s: String): String
            {
              return s.toUpper(Locale.Invariant);
            }
            """);

        var method = GetFunction(asm, "Test.Case", "Up");

        Assert.Equal(expected, (string)method.Invoke(null, [input])!);
    }

    /// <summary>
    /// The #729 grouping key: fold case-insensitively, so two spellings of one
    /// media name land in one bucket. This is the rule the issue could not
    /// write, in miniature.
    /// </summary>
    [Fact]
    public void CaseInsensitiveGrouping_MergesTwoSpellingsIntoOneKey()
    {
        var asm = CompileToAssembly("""
            module Test.Case
            pure Merge(ms: List<String>): List<String>
            {
              return ms.fold(Map<String, Int32> { }, acc => m => acc.set(m.toLower(Locale.Invariant), 1)).keys;
            }
            """);

        var method = GetFunction(asm, "Test.Case", "Merge");
        var input = TrulicList.Of("Aftonbladet.se", "AFTONBLADET.SE", "expressen.se");
        var result = (TrulicList<string>)method.Invoke(null, [input])!;

        Assert.Equal(TrulicList.Of("aftonbladet.se", "expressen.se"), result);
    }

    private static object TrulicListOf(Type elementType, params object[] elements)
    {
        var array = Array.CreateInstance(elementType, elements.Length);
        for (var i = 0; i < elements.Length; i++) array.SetValue(elements[i], i);
        return typeof(TrulicList).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "Of")
            .MakeGenericMethod(elementType)
            .Invoke(null, [array])!;
    }
}
