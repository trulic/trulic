using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Verification;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// How a union variant renders, by EXECUTION of compiled Trulic (#825,
/// §3.1.2): the variant name, and a payload in Trulic's constructor spelling.
/// <para>
/// The grid crosses payload-free × payload-carrying with three origins: built
/// in, a declared <c>union</c>, and a declared <c>error</c>. The built-in
/// payload-carrying cell is <c>ExternFault.Unexpected</c>, the one runtime
/// kind with a payload, which <see cref="EveryRuntimeVariantWithAPayload_CarriesIDeclaredVariant"/>
/// finds by scanning the runtime. The user-declared side is also crossed over
/// the two emitted forms of a union (a record hierarchy, and the wrapper of a
/// union with a type case, including a <c>String</c> case), a generic union,
/// a field typed by a <c>String</c> alias and by an alias of one, each string
/// escape, and the containers that render through the same owner. Those forms
/// are hand-kept, not derived: an emitted variant record a form missing here
/// produces is one no cell renders.
/// </para>
/// </summary>
public class UnionTextRenderingE2ETests
{
    /// <summary>A module the grid imports a two-hop <c>String</c> alias
    /// from.</summary>
    private const string SharedModule = """
        module Test.UnionTextShared

        type Code0: String

        type Code1: Code0
        """;

    private const string Module = """
        module Test.UnionText

        import Test.UnionTextShared

        union Status {
          Active
          Ready(Label: String)
          Sized(Count: Integer, Label: String)
          Payload(Value: Integer)
        }

        union Outer {
          Wraps(Inner: Status)
          Carry(Payload: String)
        }

        union Box<T> {
          Full(Item: T)
          Empty
        }

        shape Card { Number: String }

        error Fault {
          Denied
          Blocked(Reason: String)
          Limited(Max: Integer, Reason: String)
        }

        union Tender(Card) {
          Cash(Amount: Decimal)
          Voucher
        }

        union Code(String) {
          Unknown
        }

        type Label: String

        type Tag: Label

        union Named {
          Labelled(L: Label)
          Tagged(T: Tag)
          Held(C: Code1)
        }

        pure Filled(): Box<Integer>
          verify "filled" { () == Box.Full(3) }
        { return Box.Full(3); }

        pure Emptied(): Box<Integer>
          verify "emptied" { () == Box.Empty }
        { return Box.Empty; }

        pure Pick(reason: String): Fault
          verify "two kinds that differ only in payload" {
            ("a") == Fault.Blocked("b")
          }
        { return Fault.Blocked(reason); }

        pure Gate(reason: String): Integer
          rejects Fault.Blocked
          verify "an empty reason passes" { ("") == 0 }
          verify "a reason rejects" { ("b") rejects Fault.Blocked("b") }
          verify "a rejection where a value was expected" { ("a") == 1 }
        {
          if (reason == "") { return 0; }
          reject Fault.Blocked(reason);
        }

        pure Ready(label: String): Status
          verify "two variants that differ only in payload" {
            ("a") == Status.Ready("b")
          }
        { return Status.Ready(label); }
        """;

    /// <summary>(origin, payload, function, body, rendering). The axes the
    /// grid crosses are the first two columns. Each row becomes a function
    /// with a row of its own, because analysis wants one.</summary>
    private static readonly (string Origin, string Payload, string Function, string Body, string Text)[] Rows =
    [
        ("built-in", "free", "BuiltInFree", "return DayOfWeek.Sunday.Text;", "Sunday"),
        ("built-in", "free", "BuiltInFreeLocale", "return Locale.Turkic.Text;", "Turkic"),
        ("built-in", "free", "BuiltInInList", "return [DayOfWeek.Sunday].Text;", "[Sunday]"),
        ("user", "free", "UserFree", "return Status.Active.Text;", "Active"),
        ("user", "free", "GenericFree", "return Emptied().Text;", "Empty"),
        ("user", "free", "TypeUnionFree", "let t: Tender = Voucher; return t.Text;", "Voucher"),
        ("user", "free", "StringCaseVariant", "return Code.Unknown.Text;", "Unknown"),
        ("user", "payload", "NestedPayloadFreeValue", "return Outer.Wraps(Status.Active).Text;", "Wraps(Active)"),
        ("user", "payload", "UserPayload", "return Status.Ready(\"a\").Text;", "Ready(\"a\")"),
        ("user", "payload", "UserPayloadEscaped", """return Status.Ready("say \"hi\"\n\\").Text;""", """Ready("say \"hi\"\n\\")"""),
        ("user", "payload", "EscapedReturn", """return Status.Ready("a\rb").Text;""", """Ready("a\rb")"""),
        ("user", "payload", "EscapedTab", """return Status.Ready("a\tb").Text;""", """Ready("a\tb")"""),
        ("user", "payload", "EscapedNul", """return Status.Ready("a\0b").Text;""", """Ready("a\0b")"""),
        ("user", "payload", "EscapedControl", """return Status.Ready("a\u0001b").Text;""", """Ready("a\u0001b")"""),
        ("user", "payload", "Supplementary", """return Status.Ready("a😀b").Text;""", """Ready("a😀b")"""),
        ("user", "payload", "StringCase", """let c: Code = "Unknown"; return c.Text;""", "\"Unknown\""),
        ("user", "payload", "StringAliasField", """return Named.Labelled("Active").Text;""", """Labelled("Active")"""),
        ("user", "payload", "EmptyStringAliasField", """return Named.Labelled("").Text;""", """Labelled("")"""),
        ("user", "payload", "AliasOfStringAliasField", """return Named.Tagged("x").Text;""", """Tagged("x")"""),
        ("user", "payload", "ImportedAliasField", """return Named.Held("x").Text;""", """Held("x")"""),
        ("user", "payload", "GenericOfString", """let s: String = "a"; let b: Box<String> = Box.Full(s); return b.Text;""", """Full("a")"""),
        ("user", "payload", "GenericOfAlias", """let s: Label = "a"; let b: Box<Label> = Box.Full(s); return b.Text;""", """Full("a")"""),
        ("user", "payload", "GenericOfImportedAlias", """let s: Code1 = "a"; let b: Box<Code1> = Box.Full(s); return b.Text;""", """Full("a")"""),
        ("user", "payload", "NestedGenericOfAlias", """let s: Label = "a"; let inner: Box<Label> = Box.Full(s); let b: Box<Box<Label>> = Box.Full(inner); return b.Text;""", """Full(Full("a"))"""),
        ("user", "payload", "UserTwoFields", "return Status.Sized { Count: -2, Label: \"b\" }.Text;", "Sized { Count: -2, Label: \"b\" }"),
        ("user", "payload", "UserNested", "return Outer.Wraps(Status.Ready(\"a\")).Text;", "Wraps(Ready(\"a\"))"),
        ("user", "payload", "GenericPayload", "return Filled().Text;", "Full(3)"),
        ("user", "payload", "TypeUnionPayload", "let t: Tender = Cash(1.5); return t.Text;", "Cash(1.5)"),
        ("user", "payload", "NamedLikeTheMember", "return Status.Payload(1).Text;", "Payload(1)"),
        ("user", "payload", "FieldNamedLikeTheMember", "return Outer.Carry(\"p\").Text;", "Carry(\"p\")"),
        ("user", "payload", "InSome", "return Some(Status.Ready(\"a\")).Text;", "Some(Ready(\"a\"))"),
        ("user", "payload", "InList", "return [Status.Active, Status.Ready(\"a\")].Text;", "[Active, Ready(\"a\")]"),
        ("error", "free", "ErrorFree", "return Fault.Denied.Text;", "Denied"),
        ("error", "payload", "ErrorPayload", "return Fault.Blocked(\"x\").Text;", "Blocked(\"x\")"),
        ("error", "payload", "ErrorTwoFields", "return Fault.Limited { Max: 3, Reason: \"y\" }.Text;", "Limited { Max: 3, Reason: \"y\" }"),
    ];

    /// <summary>The built-in payload-carrying cell. <c>ExternFault</c> is the
    /// one built-in kind with a payload, and only a failing extern produces
    /// one, so its row runs a compiled extern whose host body throws.</summary>
    private static readonly (string Origin, string Payload, string Function, string Text)[] ExternRows =
    [
        ("built-in", "payload", "ExternFaultUnexpected",
            "Unexpected { Extern: \"Test.UnionTextExtern.Fail\", ExceptionType: \"System.InvalidOperationException\", Detail: \"boom \\\"x\\\"\" }"),
    ];

    private const string ExternModule = """
        extern module Test.UnionTextExtern impl "Fail.impl.cs"

        public extern Fail(n: Integer): Integer
        """;

    private const string ExternImpl = """
        using System;
        namespace Test.UnionTextExtern;
        public static partial class UnionTextExternFunctions
        {
            private static partial long Fail__Impl(long n) => throw new InvalidOperationException("boom \"x\"");
        }
        """;

    private static readonly Assembly Compiled = Compile(out _);

    public static TheoryData<string, string, string, string> Grid()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var row in Rows)
            data.Add(row.Origin, row.Payload, row.Function, row.Text);
        foreach (var row in ExternRows)
            data.Add(row.Origin, row.Payload, row.Function, row.Text);
        return data;
    }

    [Theory]
    [MemberData(nameof(Grid))]
    public void AVariantsText_IsItsNameAndPayloadInConstructorSpelling(
        string origin, string payload, string function, string expected)
    {
        _ = (origin, payload);
        if (ExternRows.Any(row => row.Function == function))
        {
            Assert.Equal(expected, Trulic.Runtime.TrulicText.Of(ExternFaultOfAFailingCall()));
            return;
        }
        var functions = Compiled.GetType("Test.UnionText.UnionTextFunctions")!;
        var text = functions.GetMethod(function, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
        Assert.Equal(expected, text);
    }

    /// <summary>Every cell of origin × payload holds rows, in these exact
    /// numbers.</summary>
    [Fact]
    public void TheGrid_PopulatesEveryCell()
    {
        var cells = Grid()
            .Select(row => ((string)row[0], (string)row[1]))
            .GroupBy(cell => cell)
            .ToDictionary(g => $"{g.Key.Item1}×{g.Key.Item2}", g => g.Count());
        Assert.Equal(
            new Dictionary<string, int>
            {
                ["built-in×free"] = 3, ["built-in×payload"] = 1, ["user×free"] = 4, ["user×payload"] = 25,
                ["error×free"] = 1, ["error×payload"] = 2,
            },
            cells);
    }

    /// <summary>A variant marked <c>IBuiltInVariant</c> renders by its name
    /// alone, which would collapse two values that carry a payload, so none
    /// may carry one.</summary>
    [Fact]
    public void NoIBuiltInVariant_CarriesAPayload()
    {
        Assert.Empty(RuntimeVariants()
            .Where(v => v.Union.GetInterface("IBuiltInVariant") is not null && CarriesAPayload(v.Variant))
            .Select(v => v.Variant.Name));
    }

    /// <summary>The complement: every variant the runtime declares with a
    /// payload renders that payload, so it carries <c>IDeclaredVariant</c>.
    /// The scan reads every <c>Variants</c> holder in the runtime, not only
    /// the marked unions.</summary>
    [Fact]
    public void EveryRuntimeVariantWithAPayload_CarriesIDeclaredVariant()
    {
        var withPayload = RuntimeVariants().Where(v => CarriesAPayload(v.Variant)).ToList();
        Assert.Equal(["Unexpected"], withPayload.Select(v => v.Variant.Name));
        Assert.All(withPayload, v => Assert.NotNull(v.Variant.GetInterface("IDeclaredVariant")));
    }

    private static IEnumerable<(Type Union, Type Variant)> RuntimeVariants() =>
        typeof(Trulic.Runtime.Locale).Assembly.GetTypes()
            .Where(t => t.IsAbstract && t.GetNestedType("Variants") is not null)
            .SelectMany(union => union.GetNestedType("Variants")!.GetNestedTypes()
                .Where(union.IsAssignableFrom)
                .Select(variant => (union, variant)));

    private static bool CarriesAPayload(Type variant) =>
        variant.GetConstructors().Any(c => c.GetParameters().Length > 0 && c.GetParameters()[0].ParameterType != variant);

    private static object ExternFaultOfAFailingCall()
    {
        var module = TrulicParser.Parse(ExternModule.ReplaceLineEndings("\n"));
        var emitted = CSharpEmitter.Emit(module).ToList();
        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)).ToList();
        trees.Add(CSharpSyntaxTree.ParseText(ExternImpl, path: "Fail.impl.cs"));
        var compilation = CSharpCompilation.Create(
            "UnionTextExtern_" + Guid.NewGuid().ToString("N"), trees, RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "The extern fixture emitted C# that does not compile");
        var functions = Assembly.Load(pe.ToArray()).GetType("Test.UnionTextExtern.UnionTextExternFunctions")!;
        var result = functions.GetMethod("Fail", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [1L])!;
        Assert.True((bool)result.GetType().GetProperty("IsError")!.GetValue(result)!);
        return result.GetType().GetProperty("Error")!.GetValue(result)!;
    }

    /// <summary>
    /// A failing verify row's actual and expected, for two values that differ
    /// only in payload: a <c>union</c> variant and an <c>error</c> kind, each
    /// compared by <c>==</c>. A rendering of the name alone would print the
    /// same text on both sides of a failure.
    /// </summary>
    [Theory]
    [InlineData("two variants that differ only in payload", "Ready(\"a\")", "Ready(\"b\")")]
    [InlineData("two kinds that differ only in payload", "Blocked(\"a\")", "Blocked(\"b\")")]
    [InlineData("a rejection where a value was expected", "rejects Blocked(\"a\")", "<value>")]
    public void AFailingRow_RendersBothValuesWithTheirPayloads(string block, string actual, string expected)
    {
        Compile(out var entries);
        var ctx = new RecordingRunContext();
        entries.Single(entry => entry.Block == block).Run(ctx);

        Assert.Equal(VerifyOutcome.Fail, ctx.Outcome);
        Assert.Equal(actual, ctx.Actual);
        Assert.Equal(expected, ctx.Expected);
    }

    private static Assembly Compile(out IReadOnlyList<VerifyEntry> entries)
    {
        var functions = string.Concat(Rows.Select(row => $$"""


            pure {{row.Function}}(): String
              verify "{{row.Function}}" { () == "{{row.Text.Replace("\\", "\\\\").Replace("\"", "\\\"")}}" }
            { {{row.Body}} }
            """));
        var shared = TrulicParser.Parse(SharedModule.ReplaceLineEndings("\n"));
        var module = TrulicParser.Parse((Module + functions).ReplaceLineEndings("\n"));
        var errors = SemanticAnalyzer.Analyze([shared, module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "fixture failed analysis:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CodeGenPipeline.EmitProject([shared, module], ["Shared.trulic", "UnionText.trulic"]).ToList();
        var compilation = CSharpCompilation.Create(
            "UnionText_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "The union-text fixture emitted C# that does not compile");
        var assembly = Assembly.Load(pe.ToArray());
        entries = EmittedManifest.EntriesIn(assembly);
        return assembly;
    }
}
