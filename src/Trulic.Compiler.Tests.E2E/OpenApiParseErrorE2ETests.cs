using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>The error schema of the <c>openapi</c> documentation format (#352) against the parsers that C# runs. Each
/// valid input is broken at one place at a time: the schema has each path and code that a parser returns, and some
/// input gives each path and code that the schema has.</summary>
public sealed class OpenApiParseErrorE2ETests
{
    private static readonly string[] Values =
    [
        "null", "true", "\"x\"", "\"\"", "\"a@b\"", "-1", "0", "1", "100", "1.5", "[]", "[null]", "{}", "\"2026-01-01T00:00:00\"",
        """{ "$type": "Closed" }""", """{ "$type": "TooHigh" }""", """{ "case": "Order" }""", """{ "case": "Cash" }""", """{ "case": "Cash", "value": 5 }""",
    ];

    private static readonly string[] Keys = ["null", "x", "", "0", "-1", "a\"b\\c", "{}", """{"Sku":1,"Count":0}""", """{"Sku":"s"}""", """{"Count":"x"}"""];

    private const string Common = """
        module Shop

        tag Secret propagates redacts

        type OrderId: Integer
          check value > 0 rejects OutOfRange

        type Email: String
          check value.contains("@") rejects InvalidEmail

        type Note: Option<Email>

        enum Currency { Eur = 1, Sek = 2 }

        shape Line {
          Sku: String
          Count: Integer
          check Count > 0 rejects InvalidCount
        }


        """;

    public static TheoryData<string, string, string, string[]> Types => new()
    {
        { "", "OrderId", "pascal", ["1"] },
        { "", "Note", "pascal", ["null", "\"a@b\""] },
        { "", "Currency", "pascal", ["\"Eur\"", "1"] },
        {
            """
            shape Order {
              Id: OrderId
              BuyerMail: Email
              Comment: Note
              Contact: Option<Email>
              Total: Integer
              Paid: Integer
              At: Instant
              In: Currency
              check Paid <= Total rejects Overpaid
              check Total < 50 rejects TooLarge
            }
            """, "Order", "camel",
            ["""{ "id": 1, "buyerMail": "a@b", "comment": "a@b", "contact": "a@b", "total": 9, "paid": 3, "at": "2026-01-01T00:00:00Z", "in": "Eur" }"""]
        },
        {
            """
            shape Order {
              Lines: List<Integer>
              Nick: String
              check Lines.Length > 0 rejects NoLines
              check Nick.Length == 1 rejects NotOneLetter
            }
            """, "Order", "pascal",
            ["""{ "Lines": [1], "Nick": "x" }"""]
        },
        {
            """
            shape Order {
              Lines: List<Line>
              Notes: List<List<Note>>
              Prices: Map<String, Decimal>
              Owners: Map<OrderId, Email>
              Rates: Map<String, Map<String, Integer>>
              Stock: Map<Line, OrderId>
              Named: Map<Item, Option<Integer>>
            }
            type Item: Line
            """, "Order", "pascal",
            ["""{ "Lines": [{ "Sku": "s", "Count": 1 }], "Notes": [["a@b"]], "Prices": { "p": 1.5 }, "Owners": { "1": "a@b" }, "Rates": { "e": { "r": 1 } }, "Stock": { "{\"Sku\":\"s\",\"Count\":1}": 1 }, "Named": { "{\"Sku\":\"s\",\"Count\":1}": 1 } }"""]
        },
        {
            """
            shape Box<T> { @Secret Item: T, Open: T }
            shape Order { Stock: Map<String, Box<Instant>>, Held: Map<String, Box<Line>> }
            """, "Order", "pascal",
            ["""{ "Stock": { "k": { "Item": "2026-01-01T00:00:00Z", "Open": "2026-01-01T00:00:00Z" } }, "Held": { "k": { "Item": { "Sku": "s", "Count": 1 }, "Open": { "Sku": "s", "Count": 1 } } } }"""]
        },
        {
            """
            type Label: String
              check value.Length > 0 rejects EmptyLabel
            shape Node { @Secret Name: Label, Created: Instant, Next: Option<Node> }
            shape Order { Stock: Map<String, Node> }
            """, "Order", "pascal",
            ["""{ "Stock": { "k": { "Name": "n", "Created": "2026-01-01T00:00:00Z", "Next": { "Name": "n", "Created": "2026-01-01T00:00:00Z", "Next": null } } } }"""]
        },
        {
            """
            shape Order {
              @Secret Codes: Map<OrderId, List<Email>>
              @Secret Held: Vault
            }
            shape Vault { Lines: Map<String, Line>, Pin: OrderId }
            """, "Order", "camel",
            ["""{ "codes": { "1": ["a@b"] }, "held": { "lines": { "k": { "sku": "s", "count": 1 } }, "pin": 1 } }"""]
        },
        {
            """
            union Payment { Card(Number: OrderId, Until: Option<Instant>), Cash }
            error Refused { TooHigh(By: OrderId), Low }
            shape Order { Pay: Payment, Why: Refused }
            """, "Order", "camel",
            ["""{ "pay": { "$type": "Card", "number": 1, "until": "2026-01-01T00:00:00Z" }, "why": { "$type": "TooHigh", "by": 1 } }"""]
        },
        {
            """
            shape Card { Number: OrderId }
            union Payment(Card, List<Line>, Option<Email>) { Cash(Amount: OrderId), Free }
            """, "Payment", "pascal",
            [
                """{ "case": "Card", "value": { "Number": 1 } }""",
                """{ "case": "List<Line>", "value": [{ "Sku": "s", "Count": 1 }] }""",
                """{ "case": "Option<Email>", "value": "a@b" }""",
                """{ "case": "Cash", "value": { "Amount": 1 } }""",
            ]
        },
        {
            """
            shape Box<T> { Item: T, More: List<T> }
            shape Two<A, B> { Left: Box<A>, Right: Option<B> }
            shape Order { Boxed: Two<Email, Box<Line>> }
            """, "Order", "pascal",
            ["""{ "Boxed": { "Left": { "Item": "a@b", "More": ["a@b"] }, "Right": { "Item": { "Sku": "s", "Count": 1 }, "More": [{ "Sku": "s", "Count": 1 }] } } }"""]
        },
        {
            """
            shape Node {
              Name: Email
              Kids: Map<String, Node>
              Next: Option<Node>
            }
            """, "Node", "pascal",
            ["""{ "Name": "a@b", "Kids": { "k": { "Name": "a@b", "Kids": {}, "Next": null } }, "Next": { "Name": "a@b", "Kids": {}, "Next": null } }"""]
        },
        {
            """
            shape Tree {
              Root: OrderId
              @Secret Inner: Option<Branch>
            }
            shape Branch { Names: Map<String, Email>, Up: List<Tree> }
            """, "Tree", "pascal",
            [
                """{ "Root": 1, "Inner": { "Names": { "k": "a@b" }, "Up": [{ "Root": 1, "Inner": { "Names": { "k": "a@b" }, "Up": [] } }] } }""",
            ]
        },
        {
            """
            union Status { Open, Closed }
            entity Order {
              Id: OrderId
              Status: Status

              transitions on Status {
                init Open
                Close { Open => Closed }
              }
            }
            """, "Order", "camel",
            ["""{ "id": 1, "status": { "$type": "Open" } }"""]
        },
        {
            """
            union Status {
              Open
              Closed(By: Email)

              transitions {
                init Open
                Close(by: Email) { Open => Closed(by) }
              }
            }
            """, "Status", "pascal",
            ["""{ "$type": "Open" }"""]
        },
        {
            """
            union Stage(Order) {
              Live

              transitions {
                init Live
              }
            }
            shape Order { Item: Stage, Time: Option<Instant> }
            """, "Order", "pascal",
            ["""{ "Item": { "case": "Live" }, "Time": "2026-01-01T00:00:00Z" }"""]
        },
    };

    [Theory]
    [MemberData(nameof(Types))]
    public void TheSchema_HasExactlyTheErrorsThatTheParserReturns(string declarations, string type, string casing, string[] inputs) =>
        Compare(library: null, declarations, type, casing, inputs);

    /// <summary>A referenced project has its own compiled parsers. Each starts its paths at its own root, where a tag cannot
    /// cut the map key of the project that calls it, and reads the tags that its own project sees.</summary>
    [Theory]
    [InlineData("Box, Entry, Node, Secret",
        """
        module Lib

        tag Secret propagates redacts

        type Stamp: Instant

        shape Entry { @Secret Time: Stamp, Times: Map<String, Stamp> }

        shape Box<T> { @Secret Item: T }

        shape Node { @Secret Time: Stamp, Next: Option<Node> }
        """,
        """
        shape Mail { @Secret To: Email }
        shape Order {
          Stock: Map<String, Entry>
          Boxed: Map<String, Box<Mail>>
          Nodes: Map<String, Node>
          @Secret Held: Map<String, Entry>
          @Secret Entry: Entry
        }
        """,
        """{ "Stock": { "k": { "Time": "2026-01-01T00:00:00Z", "Times": { "t": "2026-01-01T00:00:00Z" } } }, "Boxed": { "k": { "Item": { "To": "a@b" } } }, "Nodes": { "k": { "Time": "2026-01-01T00:00:00Z", "Next": { "Time": "2026-01-01T00:00:00Z", "Next": null } } }, "Held": { "k": { "Time": "2026-01-01T00:00:00Z", "Times": { "t": "2026-01-01T00:00:00Z" } } }, "Entry": { "Time": "2026-01-01T00:00:00Z", "Times": { "t": "2026-01-01T00:00:00Z" } } }""")]
    [InlineData("Entry",
        """
        module Lib

        tag Internal

        shape Entry { @Internal Values: Map<String, Instant> }
        """,
        """
        tag Internal propagates redacts

        shape Order { Item: Entry, @Internal Own: Map<String, Instant> }
        """,
        """{ "Item": { "Values": { "k": "2026-01-01T00:00:00Z" } }, "Own": { "k": "2026-01-01T00:00:00Z" } }""")]
    [InlineData("Data, Entry, Node",
        """
        module Lib

        tag Secret propagates redacts

        type Stamp: Instant

        shape Data { @Secret Time: Stamp }

        shape Node<T> { Item: Option<T>, Kids: Option<Map<String, Node<T>>> }

        shape Entry { Tree: Node<Data> }
        """,
        "shape Order { Local: Entry, Tree: Node<Data> }",
        """{ "Local": { "Tree": { "Item": { "Time": "2026-01-01T00:00:00Z" }, "Kids": { "k": { "Item": { "Time": "2026-01-01T00:00:00Z" }, "Kids": {} } } } }, "Tree": { "Item": { "Time": "2026-01-01T00:00:00Z" }, "Kids": { "k": { "Item": { "Time": "2026-01-01T00:00:00Z" }, "Kids": {} } } } }""")]
    public void TheSchema_FollowsTheParsersOfAReferencedProject(string imports, string library, string declarations, string input) =>
        Compare(library, declarations, "Order", "pascal", [input], imports);

    private static void Compare(string? library, string declarations, string type, string casing, string[] inputs, string imports = "")
    {
        var (config, problems) = TrulicProjectConfigLoader.Parse(
            $$"""{ "boundary": { "casing": "{{casing}}" }, "docs": { "formats": ["markdown", "openapi"] } }""", "trulic.json");
        Assert.Empty(problems);
        var shop = library is null ? Common + declarations
            : Common.Replace("module Shop\n", $"module Shop\n\nimport Lib {{ {imports} }}\n")
                .Replace("tag Secret propagates redacts\n\n", library.Contains("tag Secret") ? "" : "tag Secret propagates redacts\n\n") + declarations;
        ParsedModule[] modules = library is null ? [TrulicParser.Parse(shop)] : [TrulicParser.Parse(library), TrulicParser.Parse(shop)];
        string[] paths = [.. modules.Select(module => module.Name + "/" + module.Name + ".trulic")];
        if (library is not null)
            config = new ProjectBoundaries([new("Shop", config!, [paths[1]], ["Lib"]), new("Lib", TrulicProjectConfig.Empty, [paths[0]], [])])
                .WithReferencePrefixes(config, modules, paths);
        var analysis = SemanticAnalyzer.Analyze(modules, config);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var schema = ErrorsOf(JsonNode.Parse(DocumentationOpenApiEmitter.Emit(DocSystemBuilder.Build(analysis.Modules, analysis, config: config).System))!, "Shop." + type);
        var parse = Parser(analysis, config!, "Shop." + type);

        var refused = new Dictionary<(string Path, string Code), string>();
        var accepted = 0;
        foreach (var input in inputs.SelectMany(valid => Broken(JsonNode.Parse(valid)).Prepend(valid)))
        {
            var errors = parse(input);
            if (errors.Count == 0) accepted++;
            foreach (var (path, codes) in errors)
                foreach (var code in codes)
                    refused.TryAdd((path, code), input);
        }
        Assert.NotEqual(0, accepted);

        var unknown = refused.Where(error => schema.Count(entry => entry.Matches(error.Key.Path) && entry.Codes.Contains(error.Key.Code)) != 1
            || schema.Count(entry => entry.Matches(error.Key.Path)) != 1);
        Assert.Equal("", string.Join("\n", unknown.Select(error => $"{error.Key.Path} {error.Key.Code} for {error.Value}")));
        var never = schema.SelectMany(entry => entry.Codes.Where(code => !refused.Keys.Any(error => error.Code == code && entry.Matches(error.Path)))
            .Select(code => $"{entry.Path} {code}"));
        Assert.Equal("", string.Join("\n", never));
    }

    private sealed record Entry(string Path, bool IsPattern, string[] Codes)
    {
        // JSON Schema reads a pattern as ECMA-262 does.
        public bool Matches(string path) => IsPattern ? Regex.IsMatch(path, Path, RegexOptions.ECMAScript) : path == Path;
    }

    private static List<Entry> ErrorsOf(JsonNode document, string type)
    {
        var response = document["components"]!["responses"]![type]!["content"]!["application/problem+json"]!["schema"]!["$ref"]!.GetValue<string>();
        var errors = document["components"]!["schemas"]![response["#/components/schemas/".Length..]]!["properties"]!["errors"]!;
        Assert.False(errors["additionalProperties"]!.GetValue<bool>());
        List<Entry> Of(string keyword, bool isPattern) => [.. (errors[keyword]?.AsObject() ?? []).Select(entry =>
            new Entry(entry.Key, isPattern, [.. entry.Value!["items"]!["enum"]!.AsArray().Select(code => code!.GetValue<string>())]))];
        return [.. Of("properties", isPattern: false), .. Of("patternProperties", isPattern: true)];
    }

    /// <summary>The input with one value replaced, one member removed or one key changed.</summary>
    private static IEnumerable<string> Broken(JsonNode? valid)
    {
        foreach (var value in Values)
            yield return value;
        for (var i = 0; ; i++)
        {
            var place = Places(valid).ElementAtOrDefault(i);
            if (place is null) yield break;
            foreach (var value in Values)
                yield return Changed(valid!, i, (parent, name, at) =>
                {
                    if (parent is JsonArray list) list[at] = JsonNode.Parse(value);
                    else parent[name!] = JsonNode.Parse(value);
                });
            if (place.Name is null) continue;
            yield return Changed(valid!, i, (parent, name, _) => parent.AsObject().Remove(name!));
            foreach (var key in Keys)
                yield return Changed(valid!, i, (parent, name, _) =>
                {
                    var moved = parent[name!];
                    parent.AsObject().Remove(name!);
                    parent[key] = moved;
                });
        }
    }

    private sealed record Place(JsonNode Parent, string? Name, int At);

    private static IEnumerable<Place> Places(JsonNode? node) => node switch
    {
        JsonObject members => members.ToList().SelectMany(member => Places(member.Value).Prepend(new Place(members, member.Key, -1))),
        JsonArray list => list.ToList().SelectMany((item, i) => Places(item).Prepend(new Place(list, null, i))),
        _ => [],
    };

    private static string Changed(JsonNode valid, int place, Action<JsonNode, string?, int> change)
    {
        var copy = valid.DeepClone();
        var (parent, name, at) = Places(copy).ElementAt(place);
        change(parent, name, at);
        return copy.ToJsonString();
    }

    private static Func<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> Parser(AnalysisResult analysis, TrulicProjectConfig config, string type)
    {
        var context = new AssemblyLoadContext(name: null);
        MetadataReference? reference = null;
        if (analysis.Modules is [var library, _])
            (_, reference) = Load(context, [library], TrulicProjectConfig.Empty, "Lib", null);
        var (assembly, _) = Load(context, analysis.Modules, config, "Shop", reference);
        var parse = (assembly.GetType(type + "Boundary") ?? assembly.GetType(type))!.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])!;
        Func<ParseError, string> code = error => error.Code;
        return input =>
        {
            var result = parse.Invoke(null, [JsonSerializer.Deserialize<JsonElement>(input)])!;
            return (IReadOnlyDictionary<string, IReadOnlyList<string>>)result.GetType().GetMethod("ToErrorMap")!.Invoke(result, [code])!;
        };
    }

    private static (Assembly, MetadataReference) Load(
        AssemblyLoadContext context, IReadOnlyList<ParsedModule> modules, TrulicProjectConfig config, string module, MetadataReference? reference)
    {
        var emitted = CodeGenPipeline.EmitProject(modules, [.. modules.Select(m => m.Name + ".trulic")], config,
            EmitMode.Production, new HashSet<string>(StringComparer.Ordinal) { module }).ToList();
        var compilation = CSharpCompilation.Create(
            "OpenApiParseError_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            reference is null ? RoslynReferences.Shared : [.. RoslynReferences.Shared, reference],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, image, emitted, "The generated parsers did not compile");
        image.Position = 0;
        return (context.LoadFromStream(image), MetadataReference.CreateFromImage(image.ToArray()));
    }
}
