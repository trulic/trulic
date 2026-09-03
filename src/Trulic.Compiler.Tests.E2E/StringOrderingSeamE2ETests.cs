using System.Globalization;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Verification;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Round-trip pins for <c>String</c> ordering (#906, #907, #896). Every
/// spelling of <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c> and <c>&gt;=</c> over
/// text lowers to one comparison, that comparison answers the same on every
/// machine, and it answers in the unit §3.1.2 states.
/// <para>
/// Two discriminators, and they need different text. For the MACHINE
/// question, an ordinal order and every linguistic order disagree in ASCII:
/// the ordinal one puts <c>"B"</c> (0x42) below <c>"a"</c> (0x61), and every
/// culture — including the invariant one — puts <c>"a"</c> below <c>"B"</c>.
/// For the UNIT question, only a supplementary character separates the two
/// answers, which is what
/// <see cref="AstralText_SortsAboveTheBmpTail_AtEveryOrderingSite"/> carries.
/// </para>
/// </summary>
public sealed class StringOrderingSeamE2ETests
{
    /// <summary>
    /// The cultures each ordering runs under. A verdict that moves between
    /// them is the defect in #906: <c>Comparer&lt;string&gt;.Default</c> is
    /// <c>string.CompareTo</c>, which reads <c>CurrentCulture</c>.
    /// </summary>
    public static TheoryData<string> Cultures() => new() { "en-US", "sv-SE", "" };

    [Theory]
    [MemberData(nameof(Cultures))]
    public void VerifyRow_OrderingTwoStrings_ReportsTheOrdinalVerdict_UnderEveryCulture(
        string culture)
    {
        // Both rows state the ordinal order. A culture-sensitive comparer
        // reverses both, so the row that carries the evidence changes verdict
        // with the machine's locale.
        var entries = CompileManifest("""
            module Test.OrderingRow

            pure Code(s: String): String
              verify "an upper-case letter is below a lower-case one" {
                ("B") < "a"
              }
              verify "a lower-case letter is above an upper-case one" {
                ("a") > "B"
              }
            {
              return s;
            }
            """);

        Assert.Equal(2, entries.Count);
        UnderCulture(culture, () => AssertAllPass(entries));
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public void RawStringOrdering_EveryOperator_CompilesAndRunsOrdinally(string culture)
    {
        var functions = LoadFunctions("""
            module Test.RawOrdering

            pure Below(a: String, b: String): Boolean
              verify "B is below a" { ("B", "a") == true }
            {
              return a < b;
            }

            pure BelowOrSame(a: String, b: String): Boolean
              verify "a is not above a" { ("a", "a") == true }
            {
              return a <= b;
            }

            pure Above(a: String, b: String): Boolean
              verify "a is above B" { ("a", "B") == true }
            {
              return a > b;
            }

            pure AboveOrSame(a: String, b: String): Boolean
              verify "a is not below a" { ("a", "a") == true }
            {
              return a >= b;
            }
            """, "Test.RawOrdering.RawOrderingFunctions");

        UnderCulture(culture, () =>
        {
            Assert.False(Order(functions, "Below", "a", "B"));
            Assert.True(Order(functions, "Below", "B", "a"));
            Assert.False(Order(functions, "Below", "a", "a"));

            Assert.False(Order(functions, "BelowOrSame", "a", "B"));
            Assert.True(Order(functions, "BelowOrSame", "B", "a"));
            Assert.True(Order(functions, "BelowOrSame", "a", "a"));

            Assert.True(Order(functions, "Above", "a", "B"));
            Assert.False(Order(functions, "Above", "B", "a"));
            Assert.False(Order(functions, "Above", "a", "a"));

            Assert.True(Order(functions, "AboveOrSame", "a", "B"));
            Assert.False(Order(functions, "AboveOrSame", "B", "a"));
            Assert.True(Order(functions, "AboveOrSame", "a", "a"));
        });
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public void AliasAgainstLiteral_EveryOperator_CompilesAndRunsOrdinally(string culture)
    {
        // A constrained alias on one side and a bare literal on the other:
        // the rewriter unwraps the alias to its text, so this pair lands on
        // the raw-String lowering rather than on the alias's own operators.
        var assembly = LoadAssembly("""
            module Test.AliasOrdering

            type Sku: String
              check value.length > 0 rejects InvalidSku("must be non-empty")

            pure Below(code: Sku): Boolean
              verify "B is below M" { ("B") == true }
            {
              return code < "M";
            }

            pure BelowOrSame(code: Sku): Boolean
              verify "M is not above M" { ("M") == true }
            {
              return code <= "M";
            }

            pure Above(code: Sku): Boolean
              verify "a is above M" { ("a") == true }
            {
              return code > "M";
            }

            pure AboveOrSame(code: Sku): Boolean
              verify "M is not below M" { ("M") == true }
            {
              return code >= "M";
            }
            """);

        var functions = assembly.GetType("Test.AliasOrdering.AliasOrderingFunctions")!;
        var skuType = assembly.GetType("Test.AliasOrdering.Sku")!;
        var fromString = skuType
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "op_Implicit"
                && m.ReturnType == skuType
                && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(string));
        object Sku(string text) => fromString.Invoke(null, new object[] { text })!;

        UnderCulture(culture, () =>
        {
            // "a" (0x61) is above "M" (0x4D) ordinally, below it under every
            // culture — the same discriminator the raw pair carries.
            Assert.True(Invoke(functions, "Below", Sku("B")));
            Assert.False(Invoke(functions, "Below", Sku("a")));
            Assert.False(Invoke(functions, "Below", Sku("M")));

            Assert.True(Invoke(functions, "BelowOrSame", Sku("B")));
            Assert.False(Invoke(functions, "BelowOrSame", Sku("a")));
            Assert.True(Invoke(functions, "BelowOrSame", Sku("M")));

            Assert.False(Invoke(functions, "Above", Sku("B")));
            Assert.True(Invoke(functions, "Above", Sku("a")));
            Assert.False(Invoke(functions, "Above", Sku("M")));

            Assert.False(Invoke(functions, "AboveOrSame", Sku("B")));
            Assert.True(Invoke(functions, "AboveOrSame", Sku("a")));
            Assert.True(Invoke(functions, "AboveOrSame", Sku("M")));
        });
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public void AliasChainAgainstLiteral_EveryOperator_CompilesAndRunsOrdinally(string culture)
    {
        // An alias over an alias over String. The rewriter unwraps the operand
        // once per hop, so the emitted operand is `code.Value.Value`, and the
        // site must still lower to the seam.
        var assembly = LoadAssembly("""
            module Test.ChainOrdering

            type Mid: String
              check value.length > 0 rejects InvalidMid("must be non-empty")

            type Sku: Mid
              check value.length < 8 rejects InvalidSku("at most 7 code points")

            pure Below(code: Sku): Boolean
              verify "B is below M" { ("B") == true }
            {
              return code < "M";
            }

            pure BelowOrSame(code: Sku): Boolean
              verify "M is not above M" { ("M") == true }
            {
              return code <= "M";
            }

            pure Above(code: Sku): Boolean
              verify "a is above M" { ("a") == true }
            {
              return code > "M";
            }

            pure AboveOrSame(code: Sku): Boolean
              verify "M is not below M" { ("M") == true }
            {
              return code >= "M";
            }
            """);

        var functions = assembly.GetType("Test.ChainOrdering.ChainOrderingFunctions")!;
        var skuType = assembly.GetType("Test.ChainOrdering.Sku")!;
        var fromString = skuType
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "op_Implicit"
                && m.ReturnType == skuType
                && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(string));
        object Sku(string text) => fromString.Invoke(null, new object[] { text })!;

        UnderCulture(culture, () =>
        {
            Assert.True(Invoke(functions, "Below", Sku("B")));
            Assert.False(Invoke(functions, "Below", Sku("a")));

            Assert.True(Invoke(functions, "BelowOrSame", Sku("M")));
            Assert.False(Invoke(functions, "BelowOrSame", Sku("a")));

            Assert.True(Invoke(functions, "Above", Sku("a")));
            Assert.False(Invoke(functions, "Above", Sku("B")));

            Assert.True(Invoke(functions, "AboveOrSame", Sku("M")));
            Assert.False(Invoke(functions, "AboveOrSame", Sku("B")));
        });
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public void AnAliasTypedFieldNamedValue_CompilesAndRunsOrdinally(string culture)
    {
        // A shape field named `Value`, typed by an alias over String. The
        // emitted operand carries the authored field and the rewriter's
        // unwrap on top of it, and only the second one is an unwrap.
        var assembly = LoadAssembly("""
            module Test.FieldOrdering

            type Sku: String
              check value.length > 0 rejects InvalidSku("must be non-empty")

            shape Listing {
              Value: Sku
            }

            pure Below(listing: Listing): Boolean
              verify "B is below M" { (Listing { Value: "B" }) == true }
            {
              return listing.Value < "M";
            }
            """);

        var functions = assembly.GetType("Test.FieldOrdering.FieldOrderingFunctions")!;
        var listingType = assembly.GetType("Test.FieldOrdering.Listing")!;
        var skuType = assembly.GetType("Test.FieldOrdering.Sku")!;
        var fromString = skuType
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "op_Implicit"
                && m.ReturnType == skuType
                && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(string));
        object Listing(string text) => listingType
            .GetConstructor(new[] { skuType })!
            .Invoke(new[] { fromString.Invoke(null, new object[] { text })! });

        UnderCulture(culture, () =>
        {
            Assert.True(Invoke(functions, "Below", Listing("B")));
            Assert.False(Invoke(functions, "Below", Listing("a")));
            Assert.False(Invoke(functions, "Below", Listing("M")));
        });
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public void AVerifyRow_WhoseExpectedSideIsNotALiteral_OrdersTheBoxedPair(string culture)
    {
        // The expected side is an expression rather than a literal, so the row
        // has no primitive to cast to and both sides box. The emitted
        // comparison is `Compare<object?>`, and it must still read the values:
        // "a" is above "AB" by code point and below it under every culture,
        // where case folds before length decides.
        var entries = CompileManifest("""
            module Test.BoxedRow

            pure Pick(x: String): String
              verify "a lower-case letter is above an upper-case one" {
                ("a") > "A" + "B"
              }
            {
              return x;
            }
            """);

        Assert.Single(entries);
        UnderCulture(culture, () => AssertAllPass(entries));
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public void AstralText_SortsAboveTheBmpTail_AtEveryOrderingSite(string culture)
    {
        // #896's discriminator, through one compiled module. U+1F600 is code
        // point 128,512 and U+FFFF is 65,535, so the emoji sorts last. Its
        // UTF-16 lead unit D83D is 55,357, which says the opposite. So each
        // site below answers the unit question, and the four must agree.
        var assembly = LoadAssembly("""
            module Test.AstralOrdering

            pure Ascending(items: List<String>): List<String>
              verify "a supplementary character sorts after U+FFFF" {
                (["😀", "￿"]) == ["￿", "😀"]
              }
            {
              return items.sort(s => s);
            }

            pure KeyOrder(totals: Map<String, Integer>): List<String>
              verify "a map orders its keys the same way" {
                (Map<String, Integer> { "😀": 1, "￿": 2 })
                  == ["￿", "😀"]
              }
            {
              return totals.keys;
            }

            pure Below(a: String, b: String): Boolean
              verify "a supplementary character is not below U+FFFF" {
                ("😀", "￿") == false
              }
              verify "U+FFFF is below a supplementary character" {
                ("￿", "😀") == true
              }
            {
              return a < b;
            }

            pure Echo(s: String): String
              verify "the row's own ordering operator agrees" {
                ("￿") < "😀"
              }
            {
              return s;
            }
            """, withManifest: true);

        var functions = assembly.GetType("Test.AstralOrdering.AstralOrderingFunctions")!;
        var entries = EmittedManifest.EntriesIn(assembly);
        Assert.Equal(5, entries.Count);

        UnderCulture(culture, () =>
        {
            // The `.sort` key order, read as a list rather than as a verdict.
            var sorted = functions.GetMethod("Ascending", BindingFlags.Public | BindingFlags.Static)!
                .Invoke(null, [TrulicList.Of("😀", "￿")])!;
            Assert.Equal(TrulicList.Of("￿", "😀"), sorted);

            // The raw `<` on two String locals.
            Assert.False(Order(functions, "Below", "😀", "￿"));
            Assert.True(Order(functions, "Below", "￿", "😀"));

            // The map's key order and the two verify rows above, run.
            AssertAllPass(entries);
        });
    }

    [Fact]
    public void BytesOrdering_InAVerifyRow_StaysRefused()
    {
        // The seam answers String ordering only. Bytes has no order
        // (ADR-0020), and the refusal must survive the seam (#906, #907).
        var module = TrulicParser.Parse("""
            module Test.BytesOrdering

            pure Digest(b: Bytes): Bytes
              verify "bytes do not order" {
                (Bytes.FromHex("00ff")) < Bytes.FromHex("0100")
              }
            {
              return b;
            }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();

        // A row reports the code its `where` twin reports (#908): the row is
        // lowered to the comparison it states, so the rule that owns the
        // operand pair answers it. TRULIC2055 was the row's own code and is
        // retired.
        var refusal = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.UndefinedScalarArithmetic, refusal.Code);
        Assert.Contains("Bytes", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("<", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(5, refusal.Location.Line);
        Assert.Equal(5, refusal.Location.Column);
    }

    [Fact]
    public void BytesOrdering_InAFunctionBody_StaysRefused()
    {
        // The other half of the fence: the seam gives an expression `<` a
        // lowering for text, and Bytes must not reach it.
        var module = TrulicParser.Parse("""
            module Test.BytesExpression

            pure Below(a: Bytes, b: Bytes): Boolean
              verify "bytes do not order" { (Bytes.Empty, Bytes.Empty) == false }
            {
              return a < b;
            }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();

        var refusal = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.UndefinedScalarArithmetic, refusal.Code);
        Assert.Equal(
            "`Bytes < Bytes` is not an operation this language defines. A `Bytes` is not a "
            + "quantity. A `Bytes` compares with `==` and `!=` and nothing else.",
            refusal.Message);
        Assert.Equal(6, refusal.Location.Line);
        Assert.Equal(10, refusal.Location.Column);
    }

    // -----------------------------------------------------------------------

    private static bool Order(Type functions, string name, string left, string right) =>
        (bool)functions.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, new object[] { left, right })!;

    private static bool Invoke(Type functions, string name, object argument) =>
        (bool)functions.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, new[] { argument })!;

    private static void UnderCulture(string name, Action body)
    {
        var previous = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = name.Length == 0
                ? CultureInfo.InvariantCulture
                : CultureInfo.GetCultureInfo(name);
            body();
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    private static void AssertAllPass(IReadOnlyList<VerifyEntry> entries)
    {
        var failures = new List<string>();
        foreach (var entry in entries)
        {
            var ctx = new RecordingRunContext();
            entry.Run(ctx);
            if (ctx.Outcome != VerifyOutcome.Pass)
                failures.Add($"{entry.Name}: {ctx}");
        }
        Assert.True(failures.Count == 0,
            $"Verify rows did not all pass under {CultureInfo.CurrentCulture.Name}:\n"
            + string.Join("\n", failures));
    }

    private static Type LoadFunctions(string source, string functionsTypeName)
    {
        var functions = LoadAssembly(source).GetType(functionsTypeName);
        Assert.NotNull(functions);
        return functions!;
    }

    private static IReadOnlyList<VerifyEntry> CompileManifest(string source) =>
        EmittedManifest.EntriesIn(LoadAssembly(source, withManifest: true));

    private static Assembly LoadAssembly(string source, bool withManifest = false)
    {
        var module = TrulicParser.Parse(source);
        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module)
            .Concat(withManifest ? ManifestEmitter.Emit(module) : [])
            .ToList();
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "StringOrdering_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted,
            "String ordering emitted C# that does not compile");
        return Assembly.Load(peStream.ToArray());
    }
}
