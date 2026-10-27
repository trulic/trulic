using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The C# host axis (#1241, D7, AC3, AC9): the emitted code of a union with
/// inline cases is a <c>closed</c> record on C# 15 and the abstract record
/// before it, a union with type cases is a C# <c>union</c> declaration on
/// C# 15 and the wrapper struct before it, a trait case included, with one
/// wire form on all, and every program that passes check
/// compiles on every host. On C# 15 a host switch over every variant or
/// every case needs no <c>_</c>; on <c>net10.0</c> the emitted code carries
/// the attribute a closed record needs and the two types a union declaration
/// needs. A pull request runs the
/// programs that declare a union or an error, the only declarations whose
/// emitted code the host changes; main runs every program on every host
/// (<see cref="GridSample"/>).
/// </summary>
public class CSharpHostAxisTests
{
    private const string Module = """
        module Test.Axis

        union Status {
          Pending
          Done(At: Integer)
        }

        shape Card {
          Number: Integer
        }

        shape Invoice {
          Total: Integer
        }

        union Tender(Card, Invoice) {
          Cash(Amount: Integer)
        }

        pure Number(t: Tender): Integer
          verify "each case" {
            (Card { Number: 3 }) == 3
            (Invoice { Total: 4 }) == 4
            (Cash(5)) == 5
          }
        {
          return match t {
            Card c => c.Number
            Invoice { Total: total } => total
            Cash(amount) => amount
          };
        }
        """;

    /// <summary>C# a project writes against the emitted types: a switch over
    /// every variant of the inline union without <c>_</c>, and a card at a
    /// slot of the type union through the wrapper's implicit conversion.</summary>
    private const string Consumer = """
        namespace Axis.Consumer
        {
            public static class Use
            {
                public static long Exhaustive(global::Test.Axis.Status s) => s switch
                {
                    global::Test.Axis.Status.Variants.Pending => 0,
                    global::Test.Axis.Status.Variants.Done d => d.At,
                };

                public static long Through(global::Test.Axis.Card card)
                {
                    global::Test.Axis.Tender tender = card;
                    return global::Test.Axis.AxisFunctions.Number(tender);
                }
            }
        }
        """;

    /// <summary>C# only a C# 15 project can write: a switch over every case
    /// of the type union, without <c>_</c>, as over any C# union.</summary>
    private const string ConsumerOnCSharp15 = """
        namespace Axis.Consumer
        {
            public static class UseTheUnion
            {
                public static long Exhaustive(global::Test.Axis.Tender t) => t switch
                {
                    global::Test.Axis.Card c => c.Number,
                    global::Test.Axis.Invoice i => i.Total,
                    global::Test.Axis.Tender.Variants.Cash k => k.Amount,
                };
            }
        }
        """;

    public static TheoryData<string> Hosts()
    {
        var data = new TheoryData<string>();
        foreach (var host in CSharpHostAxis.All)
            data.Add(host.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void TheGenerator_ChoosesEachHostsForm(string name)
    {
        var host = CSharpHostAxis.Named(name);

        Assert.Equal(host.Expected, host.Host);
    }

    /// <summary>
    /// The generator asks the compiler whether each feature compiles at the
    /// project's effective version (review N1): in the Roslyn the tests run,
    /// <c>closed</c> and <c>union</c> are keywords it knows but features it
    /// has only at <c>preview</c> (<c>closed</c> parses at C# 14 and is a
    /// binding error there, CS8652), so every other version, the newest
    /// released ones included, reads as C# 14 on a runtime of either kind.
    /// </summary>
    [Theory]
    [InlineData(LanguageVersion.Latest)]
    [InlineData(LanguageVersion.Default)]
    [InlineData(LanguageVersion.LatestMajor)]
    [InlineData(LanguageVersion.CSharp14)]
    [InlineData(LanguageVersion.CSharp12)]
    public void AVersionWhereNeitherFeatureParses_IsCSharp14(LanguageVersion language)
    {
        foreach (var references in new[] { CSharpHostAxis.Net10CSharp15.References, CSharpHostAxis.Net11CSharp15.References })
        {
            var host = Trulic.SourceGenerator.TrulicGenerator.HostOf(new CSharpParseOptions(language), CSharpCompilation.Create(
                "Host", [], references, RoslynReferences.NrtStrictOptions));

            Assert.Equal(CSharpHost.CSharp14, host);
        }
    }

    [Theory]
    [MemberData(nameof(Hosts))]
    public void AnInlineUnionAndATypeUnion_BuildOnEachHost_AndASwitchNeedsNoWildcardOnCSharp15(string name)
    {
        var host = CSharpHostAxis.Named(name);
        var (compilation, emitted) = Build(host);

        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, $"{name}:\n" + string.Join("\n", errors.Take(10)));
        var notExhaustive = compilation.GetDiagnostics().Where(d => d.Id == "CS8509").ToList();
        if (host.Host.ClosedTypes)
        {
            Assert.Empty(notExhaustive);
            Assert.Contains(emitted, file => file.SourceText.Contains("public closed record Status", StringComparison.Ordinal));
        }
        else
        {
            // The abstract record leaves the C# switch open, as before.
            Assert.Single(notExhaustive);
            Assert.Contains(emitted, file => file.SourceText.Contains("public abstract record Status", StringComparison.Ordinal));
        }
        Assert.Contains(emitted, file => file.SourceText.Contains(
            host.Host.UnionTypes ? TenderDeclaration : "public readonly struct Tender", StringComparison.Ordinal));
        Assert.Equal(
            host.Host.NeedsClosedTypeAttribute,
            emitted.Any(file => file.HintName == CSharpHost.ClosedTypeAttributeHintName));
        Assert.Equal(
            host.Host.NeedsUnionSupport,
            emitted.Any(file => file.HintName == CSharpHost.UnionSupportHintName));
    }

    /// <summary>The type union as a C# 15 host declares it.</summary>
    private const string TenderDeclaration = "public union Tender(Card, Invoice, Tender.Variants.Cash)";

    /// <summary>
    /// The build itself: the real generator, run in a compilation of the
    /// host, emits the host's form, and the project with its own C# beside
    /// the generated code compiles.
    /// </summary>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void TheGeneratorInTheHostsBuild_EmitsItsForm_AndTheProjectCompiles(string name)
    {
        var host = CSharpHostAxis.Named(name);
        var project = CSharpCompilation.Create(
            "AxisBuild_" + Guid.NewGuid().ToString("N"),
            ConsumersOf(host).Select(consumer => CSharpSyntaxTree.ParseText(consumer.Text, host.ParseOptions, path: consumer.Path)),
            host.References,
            RoslynReferences.NrtStrictOptions);
        var driver = CSharpGeneratorDriver.Create(
            generators: [new Trulic.SourceGenerator.TrulicGenerator().AsSourceGenerator()],
            additionalTexts: [new TrulicFile("Axis.trulic", Module)],
            parseOptions: host.ParseOptions);

        driver.RunGeneratorsAndUpdateCompilation(project, out var built, out _);

        var generated = built.SyntaxTrees.Where(tree => !tree.FilePath.StartsWith("Consumer", StringComparison.Ordinal))
            .Select(tree => tree.ToString()).ToList();
        Assert.Contains(generated, text => text.Contains(
            $"public {(host.Expected.ClosedTypes ? "closed" : "abstract")} record Status", StringComparison.Ordinal));
        Assert.Contains(generated, text => text.Contains(
            host.Expected.UnionTypes ? TenderDeclaration : "public readonly struct Tender", StringComparison.Ordinal));
        Assert.Equal(host.Expected.NeedsClosedTypeAttribute,
            generated.Any(text => text.Contains("internal sealed class IsClosedTypeAttribute", StringComparison.Ordinal)));
        Assert.Equal(host.Expected.NeedsUnionSupport,
            generated.Any(text => text.Contains("internal sealed class UnionAttribute", StringComparison.Ordinal)));
        var errors = built.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, $"{name}:\n" + string.Join("\n", errors.Take(10)));
    }

    /// <summary>
    /// A C# 15 project on <c>net10.0</c> that already declares one of the
    /// types a union declaration or a closed record needs (its own polyfill)
    /// gets only the ones it lacks: each type is looked up on its own, so the
    /// generated copy never sits beside the project's (CS0101), and a union
    /// declaration still finds the other.
    /// </summary>
    [Theory]
    [InlineData("UnionAttribute")]
    [InlineData("IUnion")]
    [InlineData("IsClosedTypeAttribute")]
    public void AHostThatDeclaresOneSupportType_GetsOnlyTheOthers(string declared)
    {
        var host = CSharpHostAxis.Net10CSharp15;
        var own = declared switch
        {
            "UnionAttribute" =>
                "[global::System.AttributeUsage(global::System.AttributeTargets.Class | global::System.AttributeTargets.Struct, AllowMultiple = false)]\n"
                + "internal sealed class UnionAttribute : global::System.Attribute { }",
            "IUnion" => "internal interface IUnion { object? Value { get; } }",
            _ => "[global::System.AttributeUsage(global::System.AttributeTargets.Class, Inherited = false)]\n"
                + "internal sealed class IsClosedTypeAttribute : global::System.Attribute { }",
        };
        var project = CSharpCompilation.Create(
            "AxisOwnSupport_" + Guid.NewGuid().ToString("N"),
            ConsumersOf(host)
                .Append(("ConsumerSupport.cs", "#nullable enable\nnamespace System.Runtime.CompilerServices\n{\n" + own + "\n}\n"))
                .Select(consumer => CSharpSyntaxTree.ParseText(consumer.Item2, host.ParseOptions, path: consumer.Item1)),
            host.References,
            RoslynReferences.NrtStrictOptions);
        var driver = CSharpGeneratorDriver.Create(
            generators: [new Trulic.SourceGenerator.TrulicGenerator().AsSourceGenerator()],
            additionalTexts: [new TrulicFile("Axis.trulic", Module)],
            parseOptions: host.ParseOptions);

        driver.RunGeneratorsAndUpdateCompilation(project, out var built, out _);

        var generated = built.SyntaxTrees.Where(tree => !tree.FilePath.StartsWith("Consumer", StringComparison.Ordinal))
            .Select(tree => tree.ToString()).ToList();
        Assert.Contains(generated, text => text.Contains(TenderDeclaration, StringComparison.Ordinal));
        Assert.Equal(declared != "UnionAttribute",
            generated.Any(text => text.Contains("internal sealed class UnionAttribute", StringComparison.Ordinal)));
        Assert.Equal(declared != "IUnion",
            generated.Any(text => text.Contains("internal interface IUnion", StringComparison.Ordinal)));
        Assert.Equal(declared != "IsClosedTypeAttribute",
            generated.Any(text => text.Contains("internal sealed class IsClosedTypeAttribute", StringComparison.Ordinal)));
        var errors = built.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, $"{declared}:\n" + string.Join("\n", errors.Take(10)));
    }

    private sealed class TrulicFile(string path, string content) : AdditionalText
    {
        private readonly Microsoft.CodeAnalysis.Text.SourceText _text =
            Microsoft.CodeAnalysis.Text.SourceText.From(content, System.Text.Encoding.UTF8);

        public override string Path { get; } = path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }

    /// <summary>The inline union differs by its one word, and every other
    /// file but the type union's is the same: the patterns the functions
    /// match the type union with are the one other difference.</summary>
    [Fact]
    public void TheTwoInlineForms_DifferByOneModifier()
    {
        var before = Build(CSharpHostAxis.Net10CSharp14).Emitted;
        var closed = Build(CSharpHostAxis.Net11CSharp15).Emitted;

        static bool Shared((string HintName, string SourceText) file) =>
            file.HintName is not ("Tender.g.cs" or "AxisFunctions.g.cs");
        Assert.Equal(
            before.Where(Shared).Select(file => (file.HintName, Text: file.SourceText.Replace(
                "public abstract record Status", "public closed record Status", StringComparison.Ordinal))),
            closed.Where(Shared).Select(file => (file.HintName, Text: file.SourceText)));
        Assert.Equal(before.Select(file => file.HintName), closed.Select(file => file.HintName));
    }

    /// <summary>
    /// The functions match the type union by its tag on C# 14 and by the
    /// case's type on C# 15, where a pattern over a union matches its value.
    /// </summary>
    [Fact]
    public void AMatchOverTheTypeUnion_ReadsTheTag_BeforeCSharp15_AndTheValue_On15()
    {
        var before = Build(CSharpHostAxis.Net10CSharp14).Emitted.Single(file => file.HintName == "AxisFunctions.g.cs").SourceText;
        var on15 = Build(CSharpHostAxis.Net10CSharp15).Emitted.Single(file => file.HintName == "AxisFunctions.g.cs").SourceText;

        Assert.Contains("{ Value: global::Test.Axis.Card c }", before, StringComparison.Ordinal);
        Assert.DoesNotContain("Case:", on15, StringComparison.Ordinal);
        Assert.Contains("global::Test.Axis.Card c", on15, StringComparison.Ordinal);
    }

    /// <summary>
    /// A union whose case is a trait is a union declaration on C# 15 too
    /// (#1241, D7, D8b): no case's type is a subtype of another's
    /// (TRULIC2166), so the held value's type names its case on every host.
    /// A card and a bill held by the <c>Totalled</c> case match
    /// <c>Totalled t</c>, an invoice matches <c>Invoice i</c>, and two trait
    /// cases no shape declares both of are told apart in either arm order.
    /// </summary>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void AUnionWithATraitCase_IsAUnionDeclarationOnCSharp15_AndTheHeldValueDecides(string name)
    {
        var host = CSharpHostAxis.Named(name);
        var (compilation, emitted) = Build(host, TraitModule, []);

        var pay = emitted.Single(file => file.HintName == "Pay.g.cs").SourceText;
        Assert.Contains(host.Expected.UnionTypes ? "public union Pay(" : "public readonly struct Pay", pay, StringComparison.Ordinal);
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, $"{name} did not build");
        if (!host.Runs)
            return;
        var assembly = Assembly.Load(pe.ToArray());
        object Make(string type, object value) => Activator.CreateInstance(assembly.GetType($"Test.Held.{type}")!, value)!;
        var functions = assembly.GetType("Test.Held.HeldFunctions")!;
        long Call(string function, object argument) => (long)functions.GetMethod(function)!.Invoke(null, [argument])!;
        Assert.Equal(3L, Call("OfATotal", Make("Card", 3L)));
        Assert.Equal(4L, Call("OfATotal", Make("Bill", 4L)));
        Assert.Equal(40L, Call("OfAnInvoice", Make("Invoice", 40L)));
        Assert.Equal(10L, Call("EitherOfATotal", Make("Card", 5L)));
        Assert.Equal(0L, Call("EitherOfANamed", Make("Badge", "x")));
    }

    /// <summary>
    /// A union with type cases and a <c>transitions</c> block (#744, #1241
    /// D8; review S1) builds and runs on each host: the struct reads a state
    /// through its <c>Value</c> and the union declaration reads it as a
    /// pattern over its value, in the entry's switch, the guarded arrow, the
    /// fallthrough and <c>IsTerminal</c>, and the host API the block
    /// generates runs on both (the creation <c>Replay</c> keeps no
    /// <c>T?</c>, which is <c>Nullable&lt;T&gt;</c> for the struct).
    /// </summary>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void AUnionWithTypeCases_RunsItsTransitions_OnEachHost(string name)
    {
        var host = CSharpHostAxis.Named(name);
        var (compilation, emitted) = Build(host, MachineModule, []);

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, $"{name} did not build");
        if (!host.Runs)
            return;
        var assembly = Assembly.Load(pe.ToArray());
        var transitions = assembly.GetType("Test.Machine.PostTransitions")!;
        object Ok(object result)
        {
            Assert.True((bool)result.GetType().GetProperty("IsOk")!.GetValue(result)!, $"{result}");
            return result.GetType().GetProperty("Value")!.GetValue(result)!;
        }
        string CaseOf(object post) => (string)post.GetType().GetProperty("Case")!.GetValue(post)!;
        object Call(string entry, params object[] args) => transitions.GetMethod(entry)!.Invoke(null, args)!;

        var draft = Ok(Call("Write"));
        Assert.Equal("Draft", CaseOf(draft));
        Assert.Equal("Draft", CaseOf(Ok(Call("Publish", draft, 0L))));
        var published = Ok(Call("Publish", draft, 1L));
        Assert.Equal("Published", CaseOf(published));
        Assert.True((bool)Call("IsTerminal", published));
        Assert.False((bool)Call("IsTerminal", draft));
        var refused = Call("Publish", published, 1L);
        Assert.False((bool)refused.GetType().GetProperty("IsOk")!.GetValue(refused)!);

        // The host API of the block (#744) on each host: the question, the
        // nested command union, Apply, and Replay from the creation command.
        Assert.True((bool)Call("CanPublish", draft, 1L));
        Assert.False((bool)Call("CanPublish", published, 1L));
        var commands = assembly.GetType("Test.Machine.Post")!.GetNestedType("Command")!;
        object Command(string entry, params object[] args) => Activator.CreateInstance(commands.GetNestedType(entry)!, args)!;
        Assert.Equal("Published", CaseOf(Ok(Call("Apply", draft, Command("Publish", 1L)))));
        var queue = Array.CreateInstance(commands, 2);
        queue.SetValue(Command("Write"), 0);
        queue.SetValue(Command("Publish", 1L), 1);
        Assert.Equal("Published", CaseOf(Ok(Call("Replay", queue))));
    }

    /// <summary>
    /// An inline case a pattern narrowed fills its union on each host
    /// (#1241, D16): the struct converts the case's record to the union, and
    /// the union declaration lists the record as a case, so its compiler
    /// writes the conversion.
    /// </summary>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void ANarrowedInlineCase_FillsItsUnion_OnEachHost(string name)
    {
        var host = CSharpHostAxis.Named(name);
        var (compilation, emitted) = Build(host, PurseModule, []);

        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, $"{name} did not build");
        if (!host.Runs)
            return;
        var assembly = Assembly.Load(pe.ToArray());
        var functions = assembly.GetType("Test.Narrowed.NarrowedFunctions")!;
        var cash = assembly.GetType("Test.Narrowed.Purse")!.GetMethod("Cash")!.Invoke(null, [6L])!;
        Assert.Equal(6L, functions.GetMethod("Kept")!.Invoke(null, [cash]));
    }

    private const string PurseModule = """
        module Test.Narrowed

        shape Card {
          Number: Integer
        }

        union Purse(Card) {
          Cash(Amount: Integer)
        }

        pure Worth(p: Purse): Integer
          verify "a card" { (Card { Number: 3 }) == 3 }
        {
          return match p {
            Card c => c.Number
            Cash(amount) => amount
          };
        }

        pure Kept(p: Purse): Integer
          verify "cash passed on" { (Purse.Cash(6)) == 6 }
        {
          return match p {
            Cash c => Worth(c)
            Card k => 0
          };
        }
        """;

    private const string MachineModule = """
        module Test.Machine

        shape Card {
          Number: Integer
        }

        union Post(Card) {
          Draft
          Published

          transitions {
            Write: init => Draft
            Publish(n: Integer) {
              Draft => Published when n > 0
              Draft => Draft
            }

            verify "publish" {
              Publish(Draft, 1) == Published
              Publish(Draft, 0) == Draft
              Publish(Published, 1) rejects NotAllowed
            }
          }
        }
        """;

    private const string TraitModule = """
        module Test.Held

        trait Totalled {
          Number: Integer
        }

        trait Named {
          Label: String
        }

        shape Card : Totalled {
          Number: Integer
        }

        shape Bill : Totalled {
          Number: Integer
        }

        shape Badge : Named {
          Label: String
        }

        shape Invoice {
          Total: Integer
        }

        union Pay(Totalled, Invoice)

        union Either(Totalled, Named)

        pure Amount(p: Pay): Integer
          verify "an invoice" { (Invoice { Total: 40 }) == 40 }
        {
          return match p {
            Invoice i => i.Total
            Totalled t => t.Number
          };
        }

        pure NamedFirst(e: Either): Integer
          verify "a named" { (Badge { Label: "x" }) == 0 }
        {
          return match e {
            Named n => 0
            Totalled t => t.Number
          };
        }

        pure TotalledFirst(e: Either): Integer
          verify "a named last" { (Badge { Label: "x" }) == 0 }
        {
          return match e {
            Totalled t => t.Number
            Named n => 0
          };
        }

        pure OfATotal(t: Totalled): Integer
          verify "a card" { (Card { Number: 3 }) == 3 }
        {
          return Amount(t);
        }

        pure OfAnInvoice(invoice: Invoice): Integer
          verify "an invoice" { (Invoice { Total: 40 }) == 40 }
        {
          return Amount(invoice);
        }

        pure EitherOfATotal(t: Totalled): Integer
          verify "a total" { (Card { Number: 5 }) == 10 }
        {
          return NamedFirst(t) + TotalledFirst(t);
        }

        pure EitherOfANamed(badge: Badge): Integer
          verify "a badge" { (Badge { Label: "x" }) == 0 }
        {
          return NamedFirst(badge) + TotalledFirst(badge);
        }
        """;

    /// <summary>
    /// The type union on each host that this process can run: a card goes in
    /// through the implicit conversion, the match reads it, and each case
    /// round-trips through the tagged wire form from <c>Parse</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(Hosts))]
    public void TheTypeUnion_ConvertsMatchesAndRoundTripsTheWireForm(string name)
    {
        var host = CSharpHostAxis.Named(name);
        var (compilation, emitted) = Build(host);
        if (!host.Runs)
        {
            // A net11.0 assembly does not load in this net10.0 process; the
            // cell builds it to the image, which is what a net11.0 host does.
            using var image = new MemoryStream();
            RoslynCompilationAssert.EmitOrFail(compilation, image, emitted, $"{name} did not build");
            Assert.True(image.Length > 0);
            return;
        }
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, $"{name} did not build");
        var assembly = Assembly.Load(pe.ToArray());

        var card = Activator.CreateInstance(assembly.GetType("Test.Axis.Card")!, 7L)!;
        var use = assembly.GetType("Axis.Consumer.Use")!;
        Assert.Equal(7L, use.GetMethod("Through")!.Invoke(null, [card]));

        var tender = assembly.GetType("Test.Axis.Tender")!;
        foreach (var (input, json) in new (Dictionary<string, object?> Input, string Json)[]
        {
            (new() { ["case"] = "Card", ["value"] = new Dictionary<string, object?> { ["Number"] = 5L } },
                """{"case":"Card","value":{"Number":5}}"""),
            (new() { ["case"] = "Cash", ["value"] = new Dictionary<string, object?> { ["Amount"] = 3L } },
                """{"case":"Cash","value":{"Amount":3}}"""),
        })
        {
            var parsed = Parse(tender, input);
            Assert.Equal(json, JsonSerializer.Serialize(parsed, tender));
            Assert.Equal(parsed, JsonSerializer.Deserialize(json, tender));
        }
    }

    public static IEnumerable<object[]> Programs()
    {
        foreach (var name in EmittedProgramCorpus.Names())
        {
            if (GridSample.Sampled && !DeclaresAUnionOrAnError(name))
                continue;
            // C# 14 on net10.0 is the inference gate's own host, which builds
            // every program already.
            yield return [name, CSharpHostAxis.Net10CSharp15.Name];
            yield return [name, CSharpHostAxis.Net11CSharp15.Name];
        }
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public void EveryProgramThatPassesCheck_CompilesOnTheHost(string program, string host)
    {
        var compilation = EmittedProgramCorpus.Compile(program, CSharpHostAxis.Named(host));

        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    /// <summary>The sample a pull request takes is not empty, and it holds
    /// every program that declares a union or an error.</summary>
    [Fact]
    public void TheSample_KeepsEveryProgramTheHostChanges()
    {
        var changed = EmittedProgramCorpus.Names().Where(DeclaresAUnionOrAnError).ToList();

        Assert.True(changed.Count >= 20, $"only {changed.Count} corpus programs declare a union or an error");
        Assert.Contains("examples", changed);
    }

    private static bool DeclaresAUnionOrAnError(string program) =>
        EmittedProgramCorpus.Sources(program).Any(source => TrulicParser.Parse(source.Source).Declarations
            .Any(declaration => declaration is UnionDecl or ErrorDecl));

    /// <summary>The C# the project writes beside the generated code: the
    /// consumer every host compiles, and on C# 15 the switch over the type
    /// union.</summary>
    private static IEnumerable<(string Path, string Text)> ConsumersOf(HostCell host)
    {
        yield return ("Consumer.cs", Consumer);
        if (host.Expected.UnionTypes)
            yield return ("ConsumerOnCSharp15.cs", ConsumerOnCSharp15);
    }

    private static (CSharpCompilation Compilation, List<(string HintName, string SourceText)> Emitted) Build(HostCell host) =>
        Build(host, Module, ConsumersOf(host));

    private static (CSharpCompilation Compilation, List<(string HintName, string SourceText)> Emitted) Build(
        HostCell host, string module, IEnumerable<(string Path, string Text)> consumers)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Diagnostics.DiagnosticSeverity.Error);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Axis.trulic"], config: null, host: host.Host).ToList();
        var trees = emitted
            .Select(file => CSharpSyntaxTree.ParseText(file.SourceText, host.ParseOptions, path: file.HintName))
            .Concat(consumers.Select(consumer => CSharpSyntaxTree.ParseText(consumer.Text, host.ParseOptions, path: consumer.Path)));
        var compilation = CSharpCompilation.Create(
            "Axis_" + Guid.NewGuid().ToString("N"), trees, host.References, RoslynReferences.NrtStrictOptions);
        return (compilation, emitted);
    }

    private static object Parse(Type type, IReadOnlyDictionary<string, object?> input)
    {
        var result = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [input])!;
        var errors = ((IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!).Cast<object>().ToList();
        Assert.True((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!, string.Join("; ", errors));
        return result.GetType().GetProperty("Value")!.GetValue(result)!;
    }
}
