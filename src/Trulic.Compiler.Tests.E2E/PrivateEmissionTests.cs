using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

public class PrivateEmissionTests
{
    [Theory]
    [InlineData("private const Limit: Integer = 2", false)]
    [InlineData("private pure Read(): Integer { return 2 }", false)]
    [InlineData("private pure Read(): Integer { return 2 }\nconst Limit: Integer = 2", true)]
    [InlineData("private const Limit: Integer = 2\npure Read(): Integer { return Limit\nverify \"read\" { () == 2 } }", true)]
    public void FunctionClassFollowsItsPublicMembers(string declarations, bool exported)
    {
        var assembly = Compile(["module Test.Policy\n" + declarations]);
        Assert.Equal(exported, assembly.GetType("Test.Policy.PolicyFunctions", true)!.IsPublic);
    }

    [Theory]
    [InlineData("", "", false, false)]
    [InlineData("public ", "public ", true, true)]
    [InlineData("", "public ", true, false)]
    public void ExternImplementationInheritsTheGeneratedAccessibility(
        string read, string write, bool publicClass, bool publicMethod)
    {
        var assembly = Compile([$$"""
            extern module Test.Lib impl "Lib.impl.cs"
            {{read}}extern Read(n: Integer): Integer
            {{write}}extern Write(n: Integer): Integer
            """], """
            namespace Test.Lib;
            static partial class LibFunctions
            {
                private static partial long Read__Impl(long n) => n;
                private static partial long Write__Impl(long n) => n;
            }
            """);
        var type = assembly.GetType("Test.Lib.LibFunctions", true)!;
        Assert.Equal(publicClass, type.IsPublic);
        var method = type.GetMethod("Read", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        Assert.Equal(publicMethod, method.IsPublic);
        Assert.Equal(3L, ((Result<long, ExternFault>)method.Invoke(null, [3L])!).Value);
    }

    [Fact]
    public void PrivatePolicyHasNoWireCodeAndKeepsEnumText()
    {
        var assembly = Compile(["""
            module Test.Policy
            private type Count: Integer
            private enum Size { Small as "S", Large as "L" }
            private shape Item<T> { Value: T }
            private trait Counted { Amount: Item<Count> }
            private entity Order : Counted { Id: Uuid, Amount: Item<Count> }
            private union Status { Ready, Waiting }
            private union Choice(String, Integer)
            private error Problem { Invalid(Amount: Count) }
            private pure Label(): String { return Size.Small.Text }
            """]);
        Assert.Empty(assembly.GetExportedTypes());
        Assert.Empty(assembly.GetTypes().Where(t => t.Name == "__TrulicParseSupport" || typeof(JsonConverter).IsAssignableFrom(t)
            || t.IsDefined(typeof(JsonConverterAttribute))));
        Assert.Empty(assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            .Where(m => m.Name is "Parse" or "ParseInput" or "ParseAt" or "__RestoreAt"));
        var label = assembly.GetType("Test.Policy.PolicyFunctions", true)!.GetMethod("Label", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.Equal("S", label.Invoke(null, []));
    }

    [Theory]
    [InlineData("Notice { Posted(Item: Payload) }")]
    [InlineData("Notice<T> { Posted(Item: T) }")]
    public void PublicEventKeepsItsPrivatePayloadButNotAnUnrelatedParser(string contract)
    {
        var assembly = Compile([$$"""
            module Test.Events
            private type Amount: Integer
            private shape Payload { Value: Amount }
            private shape Other { Value: Integer }
            private union {{contract}}
            contextual Post(n: Integer): Integer using [Moment] {
              emit Notice.Posted { Item: Payload { Value: 1 } }
              return n
              verify "post" {
                (1, Moment: "2026-01-20T12:00:00Z") == 1 emits [Notice.Posted { Item: Payload { Value: 1 } }]
              }
            }
            """]);
        var post = assembly.GetType("Test.Events.EventsFunctions", true)!.GetMethod("Post")!;
        var outcome = (DomainOutcome<long>)post.Invoke(null, [1L, DateTimeOffset.UnixEpoch])!;
        var message = Assert.Single(outcome.Events);
        Assert.Equal("""{"Item":{"Value":1}}""", JsonSerializer.Serialize(message, message.GetType()));
        if (assembly.GetType("Test.Events.Notice") is { } type)
        {
            var json = JsonSerializer.Serialize(message, type);
            Assert.Equal("""{"$type":"Posted","Item":{"Value":1}}""", json);
            Assert.Equal(message, JsonSerializer.Deserialize(json, type));
        }
        Assert.NotNull(assembly.GetType("Test.Events.Payload", true)!.GetMethod("ParseInput"));
        Assert.Null(assembly.GetType("Test.Events.Other", true)!.GetMethod("ParseInput"));
    }

    [Fact]
    public void PublicTraitPreservesTheWireFormatOfItsPrivateImplementation()
    {
        var assembly = Compile(["""
            module Test.Payments
            trait Totalled { Number: Integer }
            private type Amount: Integer
            private shape Card : Totalled { Number: Integer, Charge: Amount }
            pure Get(): Totalled {
              return Card { Number: 1, Charge: 2 }
              verify "get" { () is { Number: 1 } }
            }
            """]);
        var card = assembly.GetType("Test.Payments.PaymentsFunctions", true)!.GetMethod("Get")!.Invoke(null, []);
        Assert.Equal("""{"Number":1,"Charge":2}""", JsonSerializer.Serialize(card));
    }

    [Fact]
    public void EventKeepsPrivateTraitFieldsAndTheConcreteRecord()
    {
        var assembly = Compile(["""
            module Test.Events
            private union Level { Low(Points: Integer), High }
            private trait Rated { Level: Level }
            private shape Card : Rated { Level: Level, Number: Integer }
            private union Notice { Posted(Item: Rated) }
            contextual Post(n: Integer): Integer using [Moment] {
              emit Notice.Posted { Item: Card { Level: Level.Low { Points: 2 }, Number: n } }
              return n
              verify "post" { (1, Moment: "2026-01-20T12:00:00Z") == 1 }
            }
            """]);
        var post = assembly.GetType("Test.Events.EventsFunctions", true)!.GetMethod("Post")!;
        var outcome = (DomainOutcome<long>)post.Invoke(null, [1L, DateTimeOffset.UnixEpoch])!;
        var message = Assert.Single(outcome.Events);
        Assert.Equal("""{"Item":{"Level":{"$type":"Low","Points":2}}}""", JsonSerializer.Serialize(message, message.GetType()));
        var item = message.GetType().GetProperty("Item")!.GetValue(message);
        Assert.Equal("""{"Level":{"$type":"Low","Points":2},"Number":1}""", JsonSerializer.Serialize(item));
        Assert.True(item!.GetType().IsDefined(typeof(JsonConverterAttribute)));
    }

    [Theory]
    [InlineData("private", false)]
    [InlineData("", false)]
    [InlineData("", true)]
    public void PublicTraitPreservesConcreteTypeArguments(string access, bool imported)
    {
        var records = $$"""
            trait Totalled { Number: Integer }
            {{access}} shape Card<T> : Totalled { Number: Integer, Charge: T }
            """;
        var payments = $$"""
            module Test.Payments
            {{(imported ? "import Test.Cards" : records)}}
            private union Price { Free, Paid(Value: Integer) }
            pure Get(): Totalled {
              return Card<Price> { Number: 1, Charge: Price.Paid { Value: 2 } }
              verify "get" { () is { Number: 1 } }
            }
            """;
        var assembly = Compile(imported ? ["module Test.Cards\n" + records, payments] : [payments]);
        var card = assembly.GetType("Test.Payments.PaymentsFunctions", true)!.GetMethod("Get")!.Invoke(null, []);
        Assert.Equal("""{"Number":1,"Charge":{"$type":"Paid","Value":2}}""", JsonSerializer.Serialize(card));
    }

    [Fact]
    public void PublicParsersShareSupportIncludingCivilTime()
    {
        var assembly = Compile(["module Test.A\nshape Line { Qty: Integer }", "module Test.B\nshape Day { Start: Time }"]);
        Assert.Single(assembly.GetTypes(), t => t.Name == "__TrulicParseSupport");
        var line = assembly.GetType("Test.A.Line", true)!;
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("{}", line));
        var day = assembly.GetType("Test.B.Day", true)!;
        var value = JsonSerializer.Deserialize("""{"Start":"12:34:56"}""", day);
        Assert.Equal(new TimeOnly(12, 34, 56), day.GetProperty("Start")!.GetValue(value));
    }

    private static Assembly Compile(string[] sources, string? implementation = null)
    {
        var modules = sources.Select(TrulicParser.Parse).ToArray();
        Assert.Empty(SemanticAnalyzer.Analyze(modules).Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error));
        var emitted = CodeGenPipeline.EmitProject(modules, [.. modules.Select(m => m.Name + ".trulic")], null, EmitMode.Production).ToList();
        if (implementation is not null)
            emitted.Add(("Lib.impl.cs", implementation));
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)), nrtStrict: true);
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "Private policy failed to compile");
        return Assembly.Load(pe.ToArray());
    }
}
