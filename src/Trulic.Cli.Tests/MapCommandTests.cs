using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Cli.Commands;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class MapCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private const string Source = """
        module Shop.Prices

        pure Old(): Integer {
          return 10
          verify "old" { () == 10 }
        }
        pure NewPrice(): Integer {
          return 15
          verify "new price" { () == 15 }
        }

        union Light {
          Off
          On
          transitions {
            Go(x: Integer): Off => On
            Go(x: String): On => Off
          }
        }
        """;

    public MapCommandTests()
    {
        File.WriteAllText(In("trulic.json"), "{}");
        File.WriteAllText(In("Prices.trulic"), Source);
    }

    private string In(string path) => Path.Combine(_root, path);
    public void Dispose() => Directory.Delete(_root, true);

    private void Build(string name, string[] sources, bool exe = false, params string[] dependencies)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Concat(dependencies.Select(In)).Select(file => MetadataReference.CreateFromFile(file));
        var compilation = CSharpCompilation.Create(name, sources.Select(s => CSharpSyntaxTree.ParseText(s)), references,
            new CSharpCompilationOptions(exe ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary));
        var result = compilation.Emit(In(name + ".dll"));
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
    }

    private void Domain(string name = "Domain", string source = Source)
    {
        var module = TrulicParser.Parse(source);
        Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error));
        var stamp = new BuildStamp(DocSystemBuilder.SourceDigest([module]), EffectiveSetting.DigestOf([]), null, TrulicVersion.Current);
        Build(name, [stamp.ToCSharp(), .. CodeGenPipeline.EmitProject([module], ["Prices.trulic"],
            TrulicProjectConfig.Empty, EmitMode.Production).Select(f => f.SourceText)]);
    }

    private JsonNode Map(params string[] args)
    {
        var (exit, output) = CliCommandHarness.RunIn<MapCommand>(_root, "map", ["--json", .. args]);
        Assert.True(exit == 0, output);
        return JsonNode.Parse(output)!;
    }

    private static JsonNode Paths(JsonNode map, string key) =>
        map["declarations"]!.AsArray().Single(d => (string?)d!["target"]!["key"] == key)!["paths"]!;

    [Fact]
    public void Lists_signatures_without_a_build_or_a_write()
    {
        var files = Directory.GetFileSystemEntries(_root).Order().ToArray();
        var (exit, output) = CliCommandHarness.RunIn<MapCommand>(_root, "map");
        Assert.Equal(0, exit);
        Assert.Equal("""
            union Shop.Prices.Light { Off, On }
            transition Shop.Prices.Light.Go(x: Integer)
            transition Shop.Prices.Light.Go(x: String)
            pure Shop.Prices.NewPrice(): Integer
            pure Shop.Prices.Old(): Integer

            """, output.ReplaceLineEndings("\n"));
        Assert.Equal(files, Directory.GetFileSystemEntries(_root).Order());
    }

    [Fact]
    public void Production_and_tests_have_independent_roots_and_revisions()
    {
        Domain();
        Build("Shop", ["""
            using Shop.Prices;
            public static class Checkout {
                static void Main() => PricesFunctions.Old();
                public static void Buy() => Discount();
                static void Discount() => PricesFunctions.NewPrice();
            }
            """], true, "Domain.dll");
        Build("Tests", ["public class Cases { public void Price() => Checkout.Buy(); }"], false, "Shop.dll");
        string[] files = ["--app", "Shop.dll", "--assembly", "Domain.dll"];
        var app = Map(files);
        var both = Map([.. files, "--test", "Tests.dll", "--test-entry", "Cases.Price"]);
        Assert.Equal((string?)app["host"]!["applicationRevision"], (string?)both["host"]!["applicationRevision"]);
        Assert.Equal("possible", (string?)Paths(both, "Old")["production"]!["status"]);
        Assert.Equal("noPathFound", (string?)Paths(both, "Old")["tests"]!["status"]);
        Assert.Equal("noPathFound", (string?)Paths(both, "NewPrice")["production"]!["status"]);
        Assert.Equal(["Tests::Cases.Price()", "Shop::Checkout.Buy()", "Shop::Checkout.Discount()", "Domain::Shop.Prices.PricesFunctions.NewPrice()"],
            Paths(both, "NewPrice")["tests"]!["call"]!.AsArray().Select(n => (string?)n));
        var changed = Map([.. files, "--entry", "Checkout.Buy"]);
        Assert.Equal(["Shop::Checkout.Buy()", "Shop::Checkout.Discount()", "Domain::Shop.Prices.PricesFunctions.NewPrice()"],
            Paths(changed, "NewPrice")["production"]!["call"]!.AsArray().Select(n => (string?)n));
        File.AppendAllText(In("Prices.trulic"), "\n// edited");
        Assert.All(Map(files)["declarations"]!.AsArray().Where(d => d!["paths"] is not null), d =>
            Assert.Equal("""{"status":"unknown","reason":"Rule revision differs."}""", d!["paths"]!["production"]!.ToJsonString()));
    }

    [Fact]
    public void A_different_library_cannot_supply_the_stamp_for_a_call()
    {
        Domain();
        Domain("Older", Source.Replace("15", "14", StringComparison.Ordinal));
        Build("Host", ["class Checkout { static void Main() => Shop.Prices.PricesFunctions.NewPrice(); }"], true, "Older.dll");
        var map = Map("--app", "Host.dll", "--assembly", "Older.dll", "--assembly", "Domain.dll");
        Assert.Equal("""{"status":"noPathFound"}""", Paths(map, "NewPrice")["production"]!.ToJsonString());
    }

    [Fact]
    public void Async_methods_and_reflection_keep_a_known_path_and_an_unknown_call()
    {
        Domain();
        Build("Host", ["""
            using System.Threading.Tasks;
            class Checkout {
                static async Task Main() {
                    await Task.Yield();
                    Shop.Prices.PricesFunctions.NewPrice();
                    typeof(Checkout).GetMethod("Buy")?.Invoke(null, null);
                }
            }
            """], true, "Domain.dll");
        var map = Map("--app", "Host.dll", "--assembly", "Domain.dll");
        Assert.Equal("possible", (string?)Paths(map, "NewPrice")["production"]!["status"]);
        Assert.Equal("unknown", (string?)Paths(map, "Old")["production"]!["status"]);
        Assert.Contains(map["host"]!["production"]!["unknown"]!.AsArray(), reason =>
            reason!.ToString().EndsWith(" — reflection", StringComparison.Ordinal));
    }

    [Fact]
    public void Invalid_input_returns_a_single_json_error()
    {
        var (exit, output) = CliCommandHarness.RunIn<MapCommand>(_root, "map", "--app", "Prices.trulic", "--json");
        Assert.Equal(1, exit);
        Assert.Equal("""{"version":1,"error":"Expected a managed assembly."}""", JsonNode.Parse(output)!.ToJsonString());
    }

    [Fact]
    public void A_question_is_not_a_command_and_dispatch_can_be_unknown()
    {
        Domain();
        Build("Host", ["""
            using Shop.Prices;
            public interface IHandler { void Run(); }
            public class Dispatch {
                public void Send(Light light, IHandler handler) {
                    LightTransitions.CanGo(light, 1L);
                    LightTransitions.Go(light, "off");
                    handler.Run();
                }
            }
            """], false, "Domain.dll");
        string[] files = ["--app", "Host.dll", "--assembly", "Domain.dll"];
        Assert.Equal("unknown", (string?)Paths(Map(files), "Old")["production"]!["status"]);
        var map = Map([.. files, "--entry", "Dispatch.Send"]);
        var check = Paths(map, "Go(Integer)")["production"]!;
        Assert.Null(check["call"]);
        Assert.Equal("Domain::Shop.Prices.LightTransitions.CanGo(Shop.Prices.Light,System.Int64)", (string?)check["check"]![1]);
        Assert.Equal("possible", (string?)Paths(map, "Go(String)")["production"]!["status"]);
        Assert.Equal("unknown", (string?)Paths(map, "NewPrice")["production"]!["status"]);
        Assert.Contains("Host::Dispatch.Send(Shop.Prices.Light,IHandler) — virtual dispatch",
            map["host"]!["production"]!["unknown"]!.AsArray().Select(n => (string?)n));
    }
}
