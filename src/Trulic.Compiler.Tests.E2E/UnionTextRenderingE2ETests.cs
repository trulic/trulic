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
/// payload-carrying cell has no population: no
/// built-in union carries a payload, which
/// <see cref="NoBuiltInVariant_CarriesAPayload"/> derives from the runtime so
/// the cell fails the day one does. The user-declared side is also crossed
/// over the two emitted forms of a union (a record hierarchy, and the wrapper
/// of a union with a type case), a generic union, and the containers that
/// render through the same owner. Those forms are hand-kept, not derived: an
/// emitted variant record a form missing here produces is one no cell renders.
/// </para>
/// </summary>
public class UnionTextRenderingE2ETests
{
    private const string Module = """
        module Test.UnionText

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
          rejects Fault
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
        ("user", "free", "UserNestedFree", "return Outer.Wraps(Status.Active).Text;", "Wraps(Active)"),
        ("user", "free", "GenericFree", "return Emptied().Text;", "Empty"),
        ("user", "free", "TypeUnionFree", "let t: Tender = Voucher; return t.Text;", "Voucher"),
        ("user", "payload", "UserPayload", "return Status.Ready(\"a\").Text;", "Ready(\"a\")"),
        ("user", "payload", "UserPayloadEscaped", """return Status.Ready("say \"hi\"\n\\").Text;""", """Ready("say \"hi\"\n\\")"""),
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

    private static readonly Assembly Compiled = Compile(out _);

    public static TheoryData<string, string, string, string> Grid()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var row in Rows)
            data.Add(row.Origin, row.Payload, row.Function, row.Text);
        return data;
    }

    [Theory]
    [MemberData(nameof(Grid))]
    public void AVariantsText_IsItsNameAndPayloadInConstructorSpelling(
        string origin, string payload, string function, string expected)
    {
        _ = (origin, payload);
        var functions = Compiled.GetType("Test.UnionText.UnionTextFunctions")!;
        var text = functions.GetMethod(function, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null);
        Assert.Equal(expected, text);
    }

    /// <summary>Each populated cell of origin × payload holds rows, and the
    /// empty one is the built-in payload-carrying cell.</summary>
    [Fact]
    public void TheGrid_PopulatesEveryCellButTheBuiltInPayloadOne()
    {
        var cells = Grid()
            .Select(row => ((string)row[0], (string)row[1]))
            .GroupBy(cell => cell)
            .ToDictionary(g => $"{g.Key.Item1}×{g.Key.Item2}", g => g.Count());
        Assert.Equal(
            new Dictionary<string, int> { ["built-in×free"] = 3, ["user×free"] = 4, ["user×payload"] = 10, ["error×free"] = 1, ["error×payload"] = 2 },
            cells);
    }

    /// <summary>A built-in variant renders by its name alone, which would
    /// collapse two values of a payload-carrying one; none carries a payload,
    /// so the grid's built-in payload cell is empty, not skipped.</summary>
    [Fact]
    public void NoBuiltInVariant_CarriesAPayload()
    {
        var withPayload = typeof(Trulic.Runtime.Locale).Assembly.GetTypes()
            .Where(t => t.IsAbstract && t.GetInterface("IBuiltInVariant") is not null)
            .SelectMany(union => union.GetNestedType("Variants")!.GetNestedTypes())
            .Where(variant => variant.GetConstructors().Any(c => c.GetParameters().Length > 0
                && c.GetParameters()[0].ParameterType != variant))
            .Select(variant => variant.Name)
            .ToList();
        Assert.Empty(withPayload);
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
    [InlineData("a rejection where a value was expected", "Blocked(\"a\")", "<value>")]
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
        var module = TrulicParser.Parse((Module + functions).ReplaceLineEndings("\n"));
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "fixture failed analysis:\n" + string.Join("\n", errors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).Concat(ManifestEmitter.Emit(module)).ToList();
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
