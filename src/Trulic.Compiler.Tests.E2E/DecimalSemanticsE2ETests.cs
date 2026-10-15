using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Ratification pins for the canonical Decimal equality model (#373): equality
/// is <b>value-based and scale-insignificant</b> — <c>1.0 == 1.00</c> — and
/// scale is presentation-only. These tests were green before #373 (the C#
/// <c>decimal</c> operators and <c>GetHashCode</c> are already value-based);
/// they pin the now-contractual behavior end-to-end so a change to emitted
/// comparison, map-keying, or match-dispatch code cannot silently reintroduce
/// scale sensitivity. Each test emits real C#, compiles it with Roslyn, and
/// executes it. The host-side arguments are constructed with distinct stored
/// scales (<c>1.0m</c> vs <c>1.00m</c> differ in representation), so the pins
/// exercise genuinely different bit patterns, not one literal twice.
/// </summary>
public sealed class DecimalSemanticsE2ETests
{
    [Fact]
    public void Equality_IsValueBased_ScaleInsignificant()
    {
        var assembly = LoadAssembly("""
            module Test.DecEq

            pure Eq(a: Decimal, b: Decimal): Boolean
              verify "scale-insignificant equality" { (1.0, 1.00) == true }
            {
              return a == b;
            }

            pure LiteralEq(flag: Boolean): Boolean
              verify "mixed-scale literals compare equal" { (true) == true }
            {
              return 1.0 == 1.00;
            }
            """);
        var functions = assembly.GetType("Test.DecEq.DecEqFunctions")!;
        var eq = functions.GetMethod("Eq", BindingFlags.Public | BindingFlags.Static)!;

        // 1.0m and 1.00m carry different stored scales but the same value.
        Assert.True((bool)eq.Invoke(null, new object[] { 1.0m, 1.00m })!);
        Assert.True((bool)eq.Invoke(null, new object[] { 0.5m, 0.50m })!);
        // Distinct values do NOT collide (the rule is value equality, not fuzz).
        Assert.False((bool)eq.Invoke(null, new object[] { 1.0m, 1.01m })!);

        var literalEq = functions.GetMethod("LiteralEq", BindingFlags.Public | BindingFlags.Static)!;
        Assert.True((bool)literalEq.Invoke(null, new object[] { true })!);
    }

    [Fact]
    public void MatchDispatch_SelectsArmByValue_NotScale()
    {
        // A `1.0 =>` literal pattern must catch a runtime `1.00m`: match
        // dispatch follows the same value-based equality as `==`.
        var classify = LoadFunction("""
            module Test.DecMatch

            pure Classify(d: Decimal): String
              verify "dispatch is scale-insensitive" { (1.00) == "one" }
            {
              return match d {
                1.0 => "one"
                2.0 => "two"
                _   => "other"
              };
            }
            """, "Test.DecMatch.DecMatchFunctions", "Classify");

        Assert.Equal("one", (string)classify.Invoke(null, new object[] { 1.00m })!);
        Assert.Equal("one", (string)classify.Invoke(null, new object[] { 1.0m })!);
        Assert.Equal("two", (string)classify.Invoke(null, new object[] { 2.00m })!);
        // A genuinely different value falls through to the wildcard.
        Assert.Equal("other", (string)classify.Invoke(null, new object[] { 1.01m })!);
    }

    [Fact]
    public void MapKeys_MixedScaleInsertions_AreOneEntry()
    {
        // Inserting under 0.5 and then 0.50 updates ONE entry: map keys
        // compare by value (Comparer<decimal>.Default is scale-insensitive),
        // so the second set overwrites.
        var setTwo = LoadFunction("""
            module Test.DecMap

            pure SetTwo(m: Map<Decimal, Integer>, k1: Decimal, k2: Decimal): Map<Decimal, Integer>
            {
              let first = m.set(k1, 1);
              return first.set(k2, 2);
            }
            """, "Test.DecMap.DecMapFunctions", "SetTwo");

        var empty = TrulicMap.Empty<decimal, long>();

        var collapsed = (TrulicMap<decimal, long>)setTwo.Invoke(
            null, new object[] { empty, 0.5m, 0.50m })!;
        Assert.Equal(1, collapsed.Length);
        // Both spellings of the key find the surviving (overwritten) entry.
        Assert.Equal(2L, collapsed.Get(0.5m).Value);
        Assert.Equal(2L, collapsed.Get(0.50m).Value);

        // Distinct values stay distinct entries — no false collapse.
        var distinct = (TrulicMap<decimal, long>)setTwo.Invoke(
            null, new object[] { empty, 0.5m, 0.51m })!;
        Assert.Equal(2, distinct.Length);
        Assert.Equal(1L, distinct.Get(0.5m).Value);
        Assert.Equal(2L, distinct.Get(0.51m).Value);
    }

    [Fact]
    public void ListContains_FindsMixedScaleValue()
    {
        var has = LoadFunction("""
            module Test.DecList

            pure Has(items: List<Decimal>, d: Decimal): Boolean
              verify "membership is by value" { ([0.5], 0.50) == true }
            {
              return items.contains(d);
            }
            """, "Test.DecList.DecListFunctions", "Has");

        var items = TrulicList.Of(0.5m);
        Assert.True((bool)has.Invoke(null, new object[] { items, 0.50m })!);
        Assert.True((bool)has.Invoke(null, new object[] { items, 0.5m })!);
        // Distinct value: not a member.
        Assert.False((bool)has.Invoke(null, new object[] { items, 0.51m })!);
    }

    private static MethodInfo LoadFunction(string source, string functionsTypeName, string methodName)
    {
        var assembly = LoadAssembly(source);
        var functionsType = assembly.GetType(functionsTypeName);
        Assert.NotNull(functionsType);
        var method = functionsType!.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);
        return method!;
    }

    private static Assembly LoadAssembly(string source)
    {
        var module = TrulicParser.Parse(source);
        // TRULIC3001 (missing happy-path verification) is excluded only for
        // sources with a Map parameter: a `Map<Decimal, _>` parameter cannot
        // be constructed in a verify row (maps are supplied by the host
        // boundary; there is no map literal), so the map-keyed pin cannot
        // carry one — the same reason CollectionMapIntrinsicsE2ETests skips
        // analysis entirely. Non-Map pins keep the obligation, and every
        // other analysis error stays fatal.
        var usesMap = source.Contains("Map<", StringComparison.Ordinal);
        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error
                && !(usesMap && d.Code == Diagnostics.DiagnosticCodes.MissingHappyPathVerification))
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "DecimalSemanticsAssembly_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        var emitResult = CompilationCache.Emit(compilation, peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        return Assembly.Load(peStream.ToArray());
    }
}
