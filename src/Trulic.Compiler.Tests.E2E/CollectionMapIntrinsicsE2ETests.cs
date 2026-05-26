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
        var emitResult = compilation.Emit(peStream);

        if (!emitResult.Success)
        {
            var errors = string.Join(Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}"));
            var sources = string.Join(Environment.NewLine + "---" + Environment.NewLine,
                emitted.Select(e => $"// {e.HintName}\n{e.SourceText}"));
            Assert.Fail($"Emit failed:\n{errors}\n\nGenerated sources:\n{sources}");
        }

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
            pure Append(items: List<Integer>, x: Integer): List<Integer>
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
            pure Has(items: List<Integer>, x: Integer): Boolean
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
            pure Has(m: Map<String, Integer>, k: String): Boolean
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
    public void MapGet_ReturnsOptionForMissingAndPresentKeys()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Lookup(m: Map<String, Integer>, k: String): Option<Integer>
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
            pure Put(m: Map<String, Integer>, k: String, v: Integer): Map<String, Integer>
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

    // -----------------------------------------------------------------
    // CollectionLinqMap — .sort. (.map, .filter already covered.)
    // -----------------------------------------------------------------

    [Fact]
    public void Sort_OrdersAscendingByKey()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Asc(items: List<Integer>): List<Integer>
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

    [Fact(Skip = "Blocked on #287: .fold emits the curried lambda verbatim but " +
                 "LINQ Aggregate expects uncurried Func<int,int,int>. Re-enable when fixed.")]
    public void Fold_AccumulatesWithSeed()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure SumWithBase(items: List<Integer>): Integer
            {
              return items.fold(100, acc => x => acc + x);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "SumWithBase");
        var input = TrulicList.Of(1, 2, 3, 4);
        var result = (int)method.Invoke(null, [input])!;

        Assert.Equal(110, result);
    }

    [Fact(Skip = "Blocked on #287: same Aggregate signature mismatch as .fold above.")]
    public void Reduce_AccumulatesWithoutSeed()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Sum(items: List<Integer>): Integer
            {
              return items.reduce(acc => x => acc + x);
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Sum");
        var input = TrulicList.Of(1, 2, 3, 4);
        var result = (int)method.Invoke(null, [input])!;

        Assert.Equal(10, result);
    }

    [Theory]
    [InlineData("any")]
    [InlineData("exists")]
    [InlineData("some")]
    public void Any_AndAliases_ReturnTrueWhenPredicateMatches(string opName)
    {
        var asm = CompileToAssembly($$"""
            module Test.Coll
            pure HasPositive(items: List<Integer>): Boolean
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
            pure AllPositive(items: List<Integer>): Boolean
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
            pure Take(items: List<Integer>): Option<Integer>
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
            pure Take(items: List<Integer>): Option<Integer>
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
    // .length — list and map member; mapped to .Length / .Count.
    // -----------------------------------------------------------------

    [Fact]
    public void Length_OnList_ReturnsElementCount()
    {
        var asm = CompileToAssembly("""
            module Test.Coll
            pure Size(items: List<Integer>): Integer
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
            pure Size(m: Map<String, Integer>): Integer
            {
              return m.length;
            }
            """);

        var method = GetFunction(asm, "Test.Coll", "Size");

        Assert.Equal(0, (int)method.Invoke(null, [TrulicMap.Empty<string, int>()])!);
        Assert.Equal(2, (int)method.Invoke(null, [TrulicMap.Of(("a", 1), ("b", 2))])!);
    }
}
