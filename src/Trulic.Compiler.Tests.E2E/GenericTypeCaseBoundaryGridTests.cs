using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A union's type case follows the field rule of the boundary parser
/// (TRULIC2052): a case over a generic declaration whose type argument is a
/// container has no element parser, so the declaration is
/// refused at the case, where the generated parser used to stop the host
/// build with an <c>#error</c>. The grid crosses the PAYLOAD of the case
/// (a generic shape over the union's <c>T</c>, over <c>Integer</c>, over
/// <c>List&lt;T&gt;</c> and over <c>List&lt;Integer&gt;</c>, an alias over
/// <c>Pair&lt;Integer&gt;</c>, an alias over <c>Pair&lt;List&lt;Integer&gt;&gt;</c>,
/// and a plain shape), the UNION (type cases only, and type cases beside an
/// inline case) and the MODULE (the union and its uses in one module, and
/// the uses in a module that imports the union).
/// <para>
/// Every cell builds the payload case and a <c>List&lt;T&gt;</c> case at a
/// <c>Lo&lt;Integer&gt;</c> slot and matches both, and the inline case where
/// the union has one. A refused cell reports exactly one error, at the case,
/// or at the alias for the alias over a nested container, which is refused
/// there already; its uses add nothing. A legal cell analyses clean,
/// compiles, and passes every row. The axes are hand-kept: they are the
/// spellings <c>BoundaryParserTypeAnalyzer</c> tells apart for a type case.
/// </para>
/// </summary>
public class GenericTypeCaseBoundaryGridTests
{
    internal static readonly string[] Payloads = ["overT", "overConcrete", "nested", "nestedConcrete", "alias", "aliasNested", "plain"];
    internal static readonly string[] Unions = ["typeCases", "mixed"];
    internal static readonly string[] Modules = ["local", "imported"];

    public static IEnumerable<object[]> Cells() =>
        from payload in Payloads
        from union in Unions
        from module in Modules
        select new object[] { payload, union, module };

    [Fact]
    public void TheGrid_HasEveryCell() =>
        Assert.Equal(Payloads.Length * Unions.Length * Modules.Length, Cells().Count());

    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_HasItsOutcome(string payload, string union, string module)
    {
        var sources = Sources(payload, union, module);
        Assert.Equal(Expected(sources[0], payload, union), Outcome(sources));
    }

    /// <summary>The case as the union lists it, the case at
    /// <c>Lo&lt;Integer&gt;</c>, a value of it built from <c>n</c>, the arm
    /// body, and the arm's result for <c>n = 3</c>.</summary>
    private static (string Case, string AtInteger, string Value, string Read, int Result) Payload(string payload) => payload switch
    {
        "overT" => ("Pair<T>", "Pair<Integer>", "Pair { V: n }", "p.V", 3),
        "overConcrete" => ("Pair<Integer>", "Pair<Integer>", "Pair { V: n }", "p.V", 3),
        "nested" => ("Pair<List<T>>", "Pair<List<Integer>>", "Pair { V: [n] }", "p.V.Length", 1),
        "nestedConcrete" => ("Pair<List<Integer>>", "Pair<List<Integer>>", "Pair { V: [n] }", "p.V.Length", 1),
        "alias" => ("IntPair", "IntPair", "Pair { V: n }", "p.V", 3),
        "aliasNested" => ("ListPair", "ListPair", "Pair { V: [n] }", "p.V.Length", 1),
        "plain" => ("Card", "Card", "Card { N: n }", "p.N", 3),
        _ => throw new ArgumentOutOfRangeException(nameof(payload)),
    };

    /// <summary>The module that declares the union first, then the module
    /// that uses it where that is another one.</summary>
    private static string[] Sources(string payload, string union, string module)
    {
        var (caseType, atInteger, value, read, result) = Payload(payload);
        var mixed = union == "mixed";
        var types = $$"""
            shape Pair<T> {
              V: T
            }

            shape Card {
              N: Integer
            }

            type IntPair: Pair<Integer>
            {{(payload == "aliasNested" ? "\ntype ListPair: Pair<List<Integer>>\n" : "")}}
            union Lo<T>({{caseType}}, List<T>){{(mixed ? " {\n  Nothing\n}" : "")}}
            """;
        var nothingArm = mixed ? "\n    Lo.Nothing => -1" : "";
        var nothingFunction = mixed
            ? """


            pure OfNothing(n: Integer): Integer
              verify "nothing" {
                (3) == -1
              }
            {
              return Size(Lo.Nothing);
            }
            """
            : "";
        var uses = $$"""
            pure Size(l: Lo<Integer>): Integer
              verify "list" {
                ([1, 2]) == 2
              }
            {
              return match l {
                {{atInteger}} p => {{read}}
                List<Integer> xs => xs.Length{{nothingArm}}
              };
            }

            pure OfPayload(n: Integer): Integer
              verify "payload" {
                (3) == {{result}}
              }
            {
              let x: {{atInteger}} = {{value}};
              return Size(x);
            }{{nothingFunction}}
            """;
        return module == "local"
            ? [$"module Gt.Local\n\n{types}\n\n{uses}\n"]
            :
            [
                $"module Gt.Lib\n\n{types}\n",
                $"module Gt.App\n\nimport Gt.Lib {{ Lo, Pair, Card, IntPair{(payload == "aliasNested" ? ", ListPair" : "")} }}\n\n{uses}\n",
            ];
    }

    /// <summary>
    /// A case over <c>Pair</c> with a list as its argument is
    /// TRULIC2052 at the case, naming the case, the union and the argument.
    /// An alias over <c>Pair&lt;List&lt;Integer&gt;&gt;</c> is TRULIC2052 at
    /// the alias, and its case is not reported again. Every other cell runs
    /// its two rows, and the row of the inline case beside them.
    /// </summary>
    private static string Expected(string declaring, string payload, string union)
    {
        var lines = declaring.Split('\n');
        var caseType = Payload(payload).Case;
        string At(string prefix, string text)
        {
            var line = Array.FindIndex(lines, l => l.StartsWith(prefix, StringComparison.Ordinal));
            return $"{line + 1}:{lines[line].IndexOf(text, StringComparison.Ordinal) + 1}";
        }
        const string Reason = " is a container, which is not composable as an element parser.";
        return payload switch
        {
            "nested" or "nestedConcrete" =>
                $"refused TRULIC2052@{At("union Lo", caseType)} Case '{caseType}' of union 'Lo' has a type whose boundary parser cannot be generated: "
                + $"the generic type argument '{caseType[5..^1]}'{Reason}",
            "aliasNested" =>
                $"refused TRULIC2052@{At("type ListPair", "type")} Alias 'ListPair' has base type 'Pair<List<Integer>>', whose boundary parser cannot be generated: "
                + $"the generic type argument 'List<Integer>'{Reason}",
            _ => union == "mixed" ? "run 3" : "run 2",
        };
    }

    [Theory]
    [InlineData("Wrap<T>", "value.V")]
    [InlineData("Wrap<Wrap<T>>", "value.V.V")]
    [InlineData("List<Wrap<T>>", "value[0].V")]
    [InlineData("Option<Wrap<T>>", "value.V")]
    [InlineData("Map<String, Wrap<T>>", "value[\"key\"].V")]
    public void TheBoundaryParser_PassesItsElementParserThroughTheCase(string typeCase, string path)
    {
        var source = $$"""
            module Gt.Delegates

            shape Wrap<T> {
              V: T
            }

            union Box<T>({{typeCase}}) {
              Nothing
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Delegates.trulic"], config: null).ToList();
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "The fixture did not compile");
        var box = Assembly.Load(pe.ToArray()).GetType("Gt.Delegates.Box`1")!.MakeGenericType(typeof(long));
        var parse = box.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!;

        static Dictionary<string, object?> Fields(string name, object? value) => new() { [name] = value };
        object Parse(object input)
        {
            var value = Fields("V", input);
            object payload = typeCase switch
            {
                "Wrap<Wrap<T>>" => Fields("V", value),
                "List<Wrap<T>>" => new[] { value },
                "Map<String, Wrap<T>>" => Fields("key", value),
                _ => value,
            };
            Func<object?, string, bool, ParseResult<long>> parseInteger = (raw, location, _) =>
                raw is long n ? ParseResult.Success(n)
                    : ParseResult.Failure<long>([new ParseError(location, "InvalidFormat")]);
            return parse.Invoke(null,
                [new Dictionary<string, object?> { ["case"] = typeCase, ["value"] = payload }, parseInteger])!;
        }

        var good = Parse(41L);
        var resultType = good.GetType();
        Assert.Empty((IReadOnlyList<ParseError>)resultType.GetProperty("Errors")!.GetValue(good)!);
        var parsed = resultType.GetProperty("Value")!.GetValue(good)!;
        static object Member(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value)!;
        static object OnlyItem(object value) => Assert.Single(((System.Collections.IEnumerable)value).Cast<object>());
        var parsedPayload = Member(parsed, "Value");
        var wrapped = typeCase switch
        {
            "Wrap<Wrap<T>>" => Member(parsedPayload, "V"),
            "List<Wrap<T>>" => OnlyItem(parsedPayload),
            "Map<String, Wrap<T>>" => Member(OnlyItem(parsedPayload), "Value"),
            "Option<Wrap<T>>" => Member(parsedPayload, "Value"),
            _ => parsedPayload,
        };
        Assert.Equal(41L, Member(wrapped, "V"));
        var bad = Parse("invalid");
        Assert.Equal([new ParseError(path, "InvalidFormat")],
            (IReadOnlyList<ParseError>)resultType.GetProperty("Errors")!.GetValue(bad)!);
    }

    /// <summary>
    /// <c>refused</c> and each error with its position and message; else
    /// <c>run</c> and the number of rows, where the project compiles and every
    /// row passes; else the host's error ids or the rows that did not pass.
    /// </summary>
    private static string Outcome(string[] sources)
    {
        var analysis = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}@{d.Location.Line}:{d.Location.Column} {d.Message}")
            .OrderBy(error => error, StringComparer.Ordinal)
            .ToList();
        if (errors.Count > 0)
            return "refused " + string.Join(" | ", errors);
        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config: null)
            .ToList();
        Assert.DoesNotContain(emitted, e => e.SourceText.Contains("#error", StringComparison.Ordinal));
        var compilation = CSharpCompilation.Create(
            "GenericTypeCase_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        var host = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .Select(d => d.Id)
            .Distinct()
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
        if (host.Count > 0)
            return "host " + string.Join(" ", host);
        using var pe = new MemoryStream();
        Assert.True(compilation.Emit(pe).Success);
        var rows = EmittedManifest.EntriesIn(Assembly.Load(pe.ToArray()))
            .Select(entry =>
            {
                var context = new RecordingRunContext();
                entry.Run(context);
                return (entry.Name, context.Outcome);
            })
            .ToList();
        var failed = rows.Where(row => row.Outcome != VerifyOutcome.Pass).Select(row => $"{row.Name}:{row.Outcome}").ToList();
        return failed.Count == 0 ? $"run {rows.Count}" : "rows " + string.Join(" ", failed);
    }

    /// <summary>
    /// The legal cases read and write the tagged wire form: a
    /// <c>Lo&lt;Integer&gt;</c> held by a union that is no generic, so
    /// <c>JsonSerializer</c> reads it through the generated parser of each
    /// case, a generic shape at <c>Integer</c>, an alias over one, and a plain
    /// shape, and writes it back unchanged.
    /// </summary>
    [Fact]
    public void TheLegalCases_RoundTripThroughTheTaggedWireForm()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Gt.Wire

            shape Pair<T> {
              V: T
            }

            shape Card {
              N: Integer
            }

            type IntPair: Pair<Integer>

            union Lo<T>(Pair<Integer>, IntPair, Card, List<T>) {
              Nothing
            }

            union Holder(Lo<Integer>)
            """)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Wire.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "GenericTypeCaseWire_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "The fixture did not compile");
        var holder = Assembly.Load(pe.ToArray()).GetType("Gt.Wire.Holder") ?? throw new InvalidOperationException("Holder not emitted");
        var unescaped = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        foreach (var json in new[]
        {
            """{"case":"Lo<Integer>","value":{"case":"Pair<Integer>","value":{"V":3}}}""",
            """{"case":"Lo<Integer>","value":{"case":"IntPair","value":{"V":4}}}""",
            """{"case":"Lo<Integer>","value":{"case":"Card","value":{"N":5}}}""",
            """{"case":"Lo<Integer>","value":{"case":"List<T>","value":[1,2]}}""",
        })
        {
            var read = JsonSerializer.Deserialize(json, holder);
            Assert.Equal(json, JsonSerializer.Serialize(read, holder, unescaped));
        }
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"case":"Lo<Integer>","value":{"case":"Pair<Integer>","value":{"V":"x"}}}""", holder));
    }

    /// <summary>
    /// <c>Duration</c> and <c>Rational</c> have scalar parsers, so a field
    /// <c>Pair&lt;Duration&gt;</c> or <c>Pair&lt;Rational&gt;</c> and a type
    /// case over either compose: the module analyses clean and compiles, the
    /// union reads JSON text of each case through the case's parser (an ISO
    /// and a .NET duration, a rational) and refuses a calendar span, and the
    /// shape's <c>Parse</c> reads both fields through <c>Pair</c>'s parser.
    /// </summary>
    [Fact]
    public void AScalarArgumentTheParserReads_ComposesInAFieldAndACase()
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Gt.Scalars

            shape Pair<T> {
              V: T
            }

            shape Holder {
              D: Pair<Duration>
              R: Pair<Rational>
            }

            union Lo(Pair<Duration>, Pair<Rational>)
            """)]);
        Assert.DoesNotContain(analysis.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, ["Scalars.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "GenericTypeCaseScalars_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var pe = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, pe, emitted, "The fixture did not compile");
        var assembly = Assembly.Load(pe.ToArray());
        var holder = assembly.GetType("Gt.Scalars.Holder") ?? throw new InvalidOperationException("Holder not emitted");
        var lo = assembly.GetType("Gt.Scalars.Lo") ?? throw new InvalidOperationException("Lo not emitted");
        object Held(object union) => union.GetType().GetProperty("Value")!.GetValue(union)!;
        object V(object pair) => pair.GetType().GetProperty("V")!.GetValue(pair)!;

        foreach (var (json, expected) in new (string, object)[]
        {
            ("""{"case":"Pair<Duration>","value":{"V":"PT2M"}}""", TimeSpan.FromMinutes(2)),
            ("""{"case":"Pair<Duration>","value":{"V":"1.02:00:00"}}""", TimeSpan.FromHours(26)),
            ("""{"case":"Pair<Rational>","value":{"V":"1/3"}}""", "1/3"),
        })
        {
            var read = JsonSerializer.Deserialize(json, lo)!;
            Assert.Equal(expected, expected is string ? V(Held(read)).ToString() : V(Held(read)));
            Assert.Equal(read, JsonSerializer.Deserialize(JsonSerializer.Serialize(read, lo), lo));
        }
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"case":"Pair<Duration>","value":{"V":"P1M"}}""", lo));

        var result = holder.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!.Invoke(null,
        [
            new Dictionary<string, object?>
            {
                ["D"] = new Dictionary<string, object?> { ["V"] = TimeSpan.FromMinutes(2) },
                ["R"] = new Dictionary<string, object?> { ["V"] = "1/3" },
            },
        ])!;
        Assert.True((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!);
        var value = result.GetType().GetProperty("Value")!.GetValue(result)!;
        object Field(object record, string name) => record.GetType().GetProperty(name)!.GetValue(record)!;
        Assert.Equal(TimeSpan.FromMinutes(2), Field(Field(value, "D"), "V"));
        Assert.Equal("1/3", Field(Field(value, "R"), "V").ToString());
    }
}
