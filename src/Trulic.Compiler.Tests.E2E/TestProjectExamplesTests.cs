using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Trulic.SourceGenerator;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>A test project that asks for the examples of a domain library gets each one as a typed value of the
/// library's release build (ADR-0113).</summary>
public sealed class TestProjectExamplesTests
{
    private const string Money = """
        module Lib.Money

        /// What a customer pays.
        type Amount: Decimal
          check value > 0 rejects NotPositive

          verify "positive" {
            (1) == 1
            (0) rejects NotPositive
          }

        shape Price {
          NetAmount: Amount
          TaxRate: Rational

          example Usual {
            NetAmount: Amount(12.50)
            TaxRate: 1.0 / 4
          }
        }
        """;

    private const string Orders = """
        module Shop.Orders

        import Lib.Money

        type OrderId: Integer
          check value > 0 rejects InvalidOrderId

          verify "positive" {
            (1) == 1
            (0) rejects InvalidOrderId
          }

        enum Channel {
          Web as "web shop"
          Phone
        }

        union Status {
          Draft
          Paid(BankReference: String)
        }

        union Contact(Uuid) {
          Mail(Address: String)
        }

        shape Point {
          X: Integer
          Y: Integer
        }

        shape Everything {
          Id: OrderId
          Channel: Channel
          Other: Channel
          Status: Status
          Contact: Contact
          Mail: Contact
          Price: Price
          Pairs: List<Point>
          Note: Option<String>
          Reason: Option<String>
          ByName: Map<String, Amount>
          ById: Map<OrderId, Boolean>
          ByPoint: Map<Point, String>
          Placed: Instant
          Day: Date
          At: Time
          Civil: LocalDateTime
          Wait: Duration
          Key: Bytes
          Text: String
          Ratio: Rational

          example Full {
        FIELDS
          }
        }

        pure Stated(): Everything
        {
          return Everything {
        FIELDS
          }

          verify "states the example" {
            () == Everything.Full
          }
        }
        """;

    private const string Fields = """
            Id: OrderId(7)
            Channel: Channel.Web
            Other: Channel.Phone
            Status: Status.Paid("p-1")
            Contact: Uuid("7d444840-9dc0-11d1-b245-5ffdce74fad2")
            Mail: Contact.Mail("a@b.se")
            Price: Price { NetAmount: Amount(12.50), TaxRate: 1.0 / 4 }
            Pairs: [Point { X: 1, Y: -2 }, Point { X: 3, Y: 4 }]
            Note: Some("call first")
            Reason: None
            ByName: Map<String, Amount> { "a": 1.10, "b": 2 }
            ById: Map<OrderId, Boolean> { 3: true }
            ByPoint: Map<Point, String> { Point { X: 1, Y: 2 }: "here" }
            Placed: Instant("2026-03-01T10:00:00.1234567+02:00")
            Day: Date("2026-03-01")
            At: Time("10:30:15")
            Civil: LocalDateTime("2026-03-01T10:00:00")
            Wait: Duration("1.02:03:04")
            Key: Bytes.FromHex("00ff10")
            Text: "a \"b\" \\ < å \n"
            Ratio: 2.0 / 3
        """;

    // The library cannot name an example in its own code (TRULIC2199), so the function states the same fields and the
    // compiled C# computes them.
    private static readonly string Everything = Orders.Replace("FIELDS", Fields, StringComparison.Ordinal);

    [Fact]
    public void EachKindOfValue_IsTheValueTheLibraryItselfComputes()
    {
        var lib = new Project("Lib", "{}", ("Money.trulic", Money));
        var shop = new Project(
            "Shop", """{ "references": ["../Lib"], "boundary": { "casing": "camel" }, "namespace_prefix": "Acme" }""", ("Orders.trulic", Everything));
        byte[][] libraries = [Build(lib), Build(shop, lib)];
        var tests = ExamplesOf(shop, lib);

        Assert.Empty(tests.Diagnostics);
        Assert.Equal(["Acme.Shop.Orders.Examples.g.cs", "__TrulicExamples.g.cs"], tests.Sources.Select(source => source.Hint).Order(StringComparer.Ordinal));
        Assert.Equal("same", Run(tests, """
            var stated = Acme.Shop.Orders.OrdersFunctions.Stated();
            var example = Acme.Shop.Orders.EverythingExamples.Full;
            return stated.Equals(example) ? "same" : stated + "\n" + example;
            """, libraries));
    }

    /// <summary>The library's own build reports no failed check that only a call finds, so the test project does.</summary>
    [Fact]
    public void AnExampleThatTheBuildCannotGive_IsAnErrorOrAMemberThatNoTestCanUse()
    {
        var shop = new Project("Shop", "{}", ("Boxes.trulic", """
            module Shop.Boxes

            type Size: Integer
              check value > 0 rejects TooSmall

              verify "positive" {
                (1) == 1
                (0) rejects TooSmall
              }

            private pure Less(size: Integer): Integer
            {
              return size - 5

              verify "takes five" {
                (7) == 2
              }
            }

            shape Box<T> {
              Item: T
              Size: Size

              /// Holds < one "item".
              example One: Box<String> {
                Item: "a\"b"
                Size: Size(Less(6))
              }

              example Negative: Box<Integer> {
                Item: 1
                Size: Size(Less(2))
              }

              example Chosen: Box<Integer> {
                Item: Less(6) > 0 ? 1 : 2
                Size: Size(1)
              }
            }

            private shape Hidden {
              Id: Integer

              example One {
                Id: 1
              }
            }
            """));
        var library = Build(shop);

        var tests = ExamplesOf(shop);

        Assert.Equal(
            ["Error TRULIC2173 Boxes.trulic(30): The example Box.Negative holds no valid Size: it fails `value > 0` (Size.TooSmall)."],
            tests.Diagnostics);
        const string Remarks = "    /// <remarks>The example states this value. It is not evidence that a transition reaches the value.</remarks>\n";
        Assert.Equal(
            """
            // <auto-generated/>
            #nullable enable

            namespace Shop.Boxes;

            /// <summary>The examples of <c>Box</c>, as values for a test.</summary>
            internal static class BoxExamples
            {
                /// <summary>
                /// Holds &lt; one &quot;item&quot;.
                /// </summary>
            REMARKS    public static global::Shop.Boxes.Box<string> One => global::Trulic.Generated.TrulicExamples.Restore<global::Shop.Boxes.Box<string>>("Box.One", "{\"Item\":\"a\\\"b\",\"Size\":1}");

            REMARKS    [global::System.Obsolete("The example Box.Negative holds no valid Size: it fails `value > 0` (Size.TooSmall).", error: true)]
                public static global::Shop.Boxes.Box<long> Negative => throw new global::System.NotSupportedException();

            REMARKS    [global::System.Obsolete("The build cannot compute the example Box.Chosen. Write its values without a branch, a lambda or an extern call, or build the value in the test. Reason: the example Shop.Boxes.Box.Chosen needs a function's context when it is first read at line 20, column 1.", error: true)]
                public static global::Shop.Boxes.Box<long> Chosen => throw new global::System.NotSupportedException();
            }

            """.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("REMARKS", Remarks, StringComparison.Ordinal),
            Assert.Single(tests.Sources, source => source.Hint == "Shop.Boxes.Examples.g.cs").Text);
        Assert.Equal("a\"b 1", Run(tests, "var box = Shop.Boxes.BoxExamples.One; return box.Item + \" \" + box.Size;", library));
    }

    /// <summary>A build log is no place for a protected value.</summary>
    [Fact]
    public void AFailedExample_NamesTheCheckWithoutTheValue()
    {
        var tests = ExamplesOf(new Project("Shop", "{}", ("Accounts.trulic", """
            module Shop.Accounts

            tag Secret redacts

            type Password: String
              check value.Length > 20 rejects TooShort

              verify "long" {
                ("123456789012345678901") == "123456789012345678901"
                ("12345678901234567890") rejects TooShort
              }

            private pure Text(): String
            {
              return "private42"

              verify "text" {
                () == "private42"
              }
            }

            shape Signup {
              @Secret
              Code: Password
              Age: Integer

              check Age > 17 rejects TooYoung

              example Weak {
                Code: Password(Text())
                Age: 20
              }

              example Young {
                Code: Password("123456789012345678901")
                Age: Text().Length
              }
            }
            """)));

        Assert.Equal(
            [
                "Error TRULIC2173 Accounts.trulic(29): The example Signup.Weak holds no valid Password: it fails `value.Length > 20` (Password.TooShort).",
                "Error TRULIC2173 Accounts.trulic(34): The example Signup.Young holds no valid Signup: it fails `Age > 17` (Signup.TooYoung).",
            ],
            tests.Diagnostics);
        Assert.DoesNotContain("private42", string.Concat(tests.Sources.Select(source => source.Text)));
    }

    /// <summary>JSON has one null for two levels of an option.</summary>
    [Fact]
    public void AnExampleThatJsonCannotState_IsAMemberThatNoTestCanUse()
    {
        var shop = new Project("Shop", "{}", ("Notes.trulic", """
            module Shop.Notes

            shape Note {
              Text: Option<Option<String>>

              example Full {
                Text: Some(Some("a"))
              }

              example Empty {
                Text: None
              }

              example Cleared {
                Text: Some(None)
              }
            }
            """));
        var tests = ExamplesOf(shop);

        Assert.Empty(tests.Diagnostics);
        Assert.Contains("Reason: it holds `Some(None)`, which JSON writes as `None`.\", error: true)]\n    public static global::Shop.Notes.Note Cleared", tests.Sources.Single(source => source.Hint == "Shop.Notes.Examples.g.cs").Text);
        Assert.Equal("Some(Some(\"a\")) None", Run(tests, "return Shop.Notes.NoteExamples.Full.Text + \" \" + Shop.Notes.NoteExamples.Empty.Text;", Build(shop)));
    }

    /// <summary>The C# of a private type is not public, so a member in the test project cannot have that type.</summary>
    [Fact]
    public void AnExampleOfAPrivateType_IsAMemberThatNoTestCanUse()
    {
        var shop = new Project("Shop", "{}", ("Boxes.trulic", """
            module Shop.Boxes

            private shape Secret {
              Id: Integer
            }

            // A function can have the name of a type.
            pure Secret(id: Integer): Integer
            {
              return id

              verify "same" {
                (1) == 1
              }
            }

            shape Box<T> {
              Items: List<T>

              example Hidden: Box<Option<Secret>> {
                Items: [Some(Secret { Id: 1 })]
              }

              example Shown: Box<Integer> {
                Items: [1, 2]
              }
            }
            """));
        var tests = ExamplesOf(shop);

        Assert.Empty(tests.Diagnostics);
        Assert.Contains(
            """
                [global::System.Obsolete("The example Box.Hidden holds a value of Secret, which is not public. Build the value in the test, or make the type public.", error: true)]
                public static object Hidden => throw new global::System.NotSupportedException();
            """.Replace("\r\n", "\n", StringComparison.Ordinal), tests.Sources.Single(source => source.Hint == "Shop.Boxes.Examples.g.cs").Text);
        Assert.Equal("2", Run(tests, "return Shop.Boxes.BoxExamples.Shown.Items.Length.ToString();", Build(shop)));
    }

    /// <summary>The reader takes each depth that the writer gives.</summary>
    [Fact]
    public void ADeepExample_IsRestored()
    {
        const int Depth = 60;
        var examples = Enumerable.Range(0, Depth + 1).Select(at => $$"""

              example Depth{{at}} {
                Nested: [{{(at == 0 ? "" : $"Box.Depth{at - 1}")}}]
              }
            """);
        var shop = new Project("Shop", "{}", ("Boxes.trulic", $$"""
            module Shop.Boxes

            shape Box {
              Nested: List<Box>
            {{string.Concat(examples)}}
            }
            """));

        Assert.Equal($"{Depth}", Run(ExamplesOf(shop), """
            var depth = 0;
            for (var box = Shop.Boxes.BoxExamples.Depth60; box.Nested.Length > 0; box = box.Nested[0]) depth++;
            return depth.ToString();
            """, Build(shop)));
    }

    /// <summary>A map key with parts is JSON text in the JSON, and the DLL reads that text with a limit of its own.</summary>
    [Fact]
    public void AMapKeyThatIsTooDeep_IsAMemberThatNoTestCanUse()
    {
        static string Key(int levels) => $"{string.Concat(Enumerable.Repeat("Key.More(", levels - 1))}Key.End{new string(')', levels - 1)}";
        var shop = new Project("Shop", "{}", ("Tables.trulic", $$"""
            module Shop.Tables

            union Key {
              End
              More(Next: Key)
            }

            shape Table {
              Rows: Map<Key, String>

              example Deep {
                Rows: Map<Key, String> { {{Key(64)}}: "a" }
              }

              example TooDeep {
                Rows: Map<Key, String> { {{Key(65)}}: "a" }
              }
            }
            """));
        var tests = ExamplesOf(shop);

        Assert.Empty(tests.Diagnostics);
        Assert.Contains("Reason: it holds a value with more than 64 levels.\", error: true)]\n    public static global::Shop.Tables.Table TooDeep", tests.Sources.Single(source => source.Hint == "Shop.Tables.Examples.g.cs").Text);
        Assert.Equal("1", Run(tests, "return Shop.Tables.TableExamples.Deep.Rows.Length.ToString();", Build(shop)));
    }

    [Fact]
    public void AnExampleOrATypeWithTheNameOfTheClass_KeepsItsName()
    {
        var shop = new Project("Shop", "{}", ("Carts.trulic", """
            module Shop.Carts

            shape Cart {
              Size: Integer

              example CartExamples {
                Size: 1
              }
            }

            shape Box {
              Size: Integer

              example One {
                Size: 2
              }
            }

            shape BoxExamples {
              Size: Integer

              example One {
                Size: 3
              }
            }
            """));

        Assert.Equal("1 2 3", Run(ExamplesOf(shop), "return $\"{Shop.Carts.CartExamples.CartExamples_.Size} {Shop.Carts.BoxExamples_.One.Size} {Shop.Carts.BoxExamplesExamples.One.Size}\";", Build(shop)));
    }

    [Fact]
    public void AProjectWithAnError_GivesNoExample_AndItsOwnBuildReportsTheError()
    {
        var tests = ExamplesOf(new Project("Shop", "{}", ("Orders.trulic", """
            module Shop.Orders

            shape Order {
              Id: Integer

              example First {
                Id: missing
              }
            }
            """)));

        Assert.Empty(tests.Diagnostics);
        Assert.Equal(["__TrulicExamples.g.cs"], tests.Sources.Select(source => source.Hint));
    }

    // ---------------------------------------------------------------------

    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "trulic-examples"));

    private sealed record Project(string Name, string Config, params (string Name, string Text)[] Modules)
    {
        public string Folder => Path.Combine(Root, Name) + Path.DirectorySeparatorChar;

        public IEnumerable<AdditionalText> Files =>
            Modules.Append(("trulic.json", Config)).Select(file => new Text(Folder + file.Item1, file.Item2));
    }

    private sealed record Generated(IReadOnlyList<string> Diagnostics, IReadOnlyList<(string Hint, string Text)> Sources);

    private static Generated ExamplesOf(Project project, params Project[] reached) =>
        Generate(
            Path.Combine(Root, "Shop.Tests"), references: null,
            [
                .. project.Files, .. reached.SelectMany(each => each.Files),
                new Text(Path.Combine(Root, "Shop.Tests", "obj", "TrulicBuildContext.g.txt"), string.Join('\n',
                    [$"ExamplesOf={project.Folder}", .. reached.Append(project).Select(each => $"ExampleFolder={each.Folder}")])),
            ]);

    private static Generated Generate(string folder, string? references, IEnumerable<AdditionalText> files)
    {
        var options = new Dictionary<string, string>
        {
            ["build_property.ProjectDir"] = folder,
            ["build_property.TrulicProductionEmit"] = "true",
        };
        if (references is not null)
            options["build_property.TrulicProjectReferences"] = references;
        var result = CSharpGeneratorDriver
            .Create([new TrulicGenerator().AsSourceGenerator()], files, new CSharpParseOptions(LanguageVersion.Latest), new OptionsProvider(options))
            .RunGenerators(CSharpCompilation.Create("Host", [], [], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)))
            .GetRunResult().Results.Single();
        Assert.True(result.Exception is null, "generator threw: " + result.Exception);
        return new Generated(
            [.. result.Diagnostics.Select(found => $"{found.Severity} {found.Id} {Path.GetFileName(found.Location.GetLineSpan().Path)}({found.Location.GetLineSpan().StartLinePosition.Line + 1}): {found.GetMessage()}")],
            [.. result.GeneratedSources.Select(source => (source.HintName, source.SourceText.ToString()))]);
    }

    /// <summary>The release build of a domain library.</summary>
    private static byte[] Build(Project project, params Project[] references)
    {
        var built = Generate(project.Folder, string.Join('|', references.Select(reference => reference.Folder)), [.. project.Files, .. references.SelectMany(each => each.Files)]);
        Assert.Empty(built.Diagnostics);
        return Compile(project.Name, built.Sources, [.. references.Select(reference => Build(reference))]);
    }

    private static byte[] Compile(string name, IReadOnlyList<(string Hint, string Text)> sources, params byte[][] references)
    {
        var compilation = CSharpCompilation.Create(
            name, sources.Select(source => CSharpSyntaxTree.ParseText(source.Text, path: source.Hint)),
            [.. RoslynReferences.Shared, .. references.Select(image => MetadataReference.CreateFromImage(image))],
            RoslynReferences.NrtStrictOptions);
        using var image = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, image, sources, $"{name} does not compile");
        return image.ToArray();
    }

    /// <summary>What <paramref name="body"/> returns in a test project with the generated examples.</summary>
    private static string Run(Generated tests, string body, params byte[][] libraries)
    {
        var image = Compile("Shop.Tests", [.. tests.Sources, ("Test.cs", $"public static class Test {{ public static string Run() {{ {body} }} }}")], libraries);
        var context = new AssemblyLoadContext(null, isCollectible: true);
        foreach (var library in libraries)
            context.LoadFromStream(new MemoryStream(library));
        try { return (string)context.LoadFromStream(new MemoryStream(image)).GetType("Test")!.GetMethod("Run")!.Invoke(null, null)!; }
        finally { context.Unload(); }
    }

    private sealed class Text(string path, string content) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content, Encoding.UTF8);
    }

    private sealed class OptionsProvider(Dictionary<string, string> global) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(global);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Options([]);

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Options([]);
    }

    private sealed class Options(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
    }
}
