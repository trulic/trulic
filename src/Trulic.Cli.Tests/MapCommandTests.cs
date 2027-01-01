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

    private void Domain(string name = "Domain", string source = Source, string extra = "")
    {
        var module = TrulicParser.Parse(source);
        Assert.Empty(SemanticAnalyzer.Analyze([module]).Diagnostics.Where(d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error));
        var stamp = new BuildStamp(DocSystemBuilder.SourceDigest([module]), EffectiveSetting.DigestOf([]), null, TrulicVersion.Current);
        Build(name, [stamp.ToCSharp(), extra, .. CodeGenPipeline.EmitProject([module], ["Prices.trulic"],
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
    public void A_check_can_call_a_function_without_requesting_the_transition()
    {
        const string guarded = """
            module Shop.Prices
            pure Ok(x: Integer): Boolean {
              return x > 0
              verify "positive" { (1) == true }
            }
            union Light {
              Off
              On
              transitions {
                Go(x: Integer) {
                  Off => On when Ok(x)
                  Off => unchanged
                }
              }
            }
            """;
        File.WriteAllText(In("Prices.trulic"), guarded);
        Domain(source: guarded);
        Build("Host", ["""
            using Shop.Prices;
            class Checkout {
                static void Main() => LightTransitions.CanGo(null, 7L);
                public static void Buy() => LightTransitions.Go(null, 7L);
            }
            """], true, "Domain.dll");
        string[] files = ["--app", "Host.dll", "--assembly", "Domain.dll"];
        var map = Map(files);
        Assert.Equal("possible", (string?)Paths(map, "Ok")["production"]!["status"]);
        Assert.Null(Paths(map, "Go")["production"]!["call"]);
        Assert.Equal("Domain::Shop.Prices.LightTransitions.CanGo(Shop.Prices.Light,System.Int64)",
            (string?)Paths(map, "Go")["production"]!["check"]![1]);
        var both = Paths(Map([.. files, "--entry", "Checkout.Buy"]), "Go")["production"]!;
        Assert.Equal("Host::Checkout.Buy()", (string?)both["call"]![0]);
        Assert.Equal("Host::Checkout.Main()", (string?)both["check"]![0]);
    }

    [Fact]
    public void Reads_the_initializers_of_the_entry_point_and_a_static_field()
    {
        Domain();
        Build("Host", ["""
            using Shop.Prices;
            public class Prices {
                public static readonly long Current = PricesFunctions.Old();
            }
            class Checkout {
                static Checkout() => PricesFunctions.NewPrice();
                static long Read() => Prices.Current;
                static void Main() => Read();
            }
            """], true, "Domain.dll");
        var map = Map("--app", "Host.dll", "--assembly", "Domain.dll");
        Assert.Equal(["Host::Checkout.Main()", "Host::Checkout..cctor()", "Domain::Shop.Prices.PricesFunctions.NewPrice()"],
            Paths(map, "NewPrice")["production"]!["call"]?.AsArray().Select(n => (string?)n));
        Assert.Equal(["Host::Checkout.Main()", "Host::Checkout.Read()", "Host::Prices..cctor()", "Domain::Shop.Prices.PricesFunctions.Old()"],
            Paths(map, "Old")["production"]!["call"]?.AsArray().Select(n => (string?)n));
    }

    [Fact]
    public void Includes_the_module_initializer_but_skips_an_unused_type()
    {
        Domain();
        Build("Host", ["""
            using Shop.Prices;
            class Unused { static Unused() => PricesFunctions.NewPrice(); }
            class Checkout {
                [System.Runtime.CompilerServices.ModuleInitializer]
                internal static void Start() => PricesFunctions.Old();
                static void Main() { }
            }
            """], true, "Domain.dll");
        var map = Map("--app", "Host.dll", "--assembly", "Domain.dll");
        Assert.Equal(["Host::Checkout.Main()", "Host::<Module>..cctor()", "Host::Checkout.Start()", "Domain::Shop.Prices.PricesFunctions.Old()"],
            Paths(map, "Old")["production"]!["call"]?.AsArray().Select(n => (string?)n));
        Assert.Equal("""{"status":"noPathFound"}""", Paths(map, "NewPrice")["production"]!.ToJsonString());
    }

    [Fact]
    public void Resolves_a_generic_helper_and_its_delegate_across_framework_versions()
    {
        Domain();
        Build("Host", ["""
            using Shop.Prices;
            class Helper<T> {
                public static void Buy(T value) {
                    PricesFunctions.Old();
                    System.Func<long> discount = () => PricesFunctions.NewPrice();
                    discount();
                }
            }
            class Checkout { static void Main() => Helper<int>.Buy(4); }
            """], true, "Domain.dll");
        using (var host = Mono.Cecil.AssemblyDefinition.ReadAssembly(In("Host.dll"), new() { InMemory = true }))
        {
            host.MainModule.AssemblyReferences.Single(a => a.Name == "System.Private.CoreLib").Version = new Version(10, 0, 0, 0);
            host.Write(In("Host.dll"));
        }
        var map = Map("--app", "Host.dll", "--assembly", "Domain.dll");
        Assert.Equal(["possible", "possible"], new[] { "Old", "NewPrice" }.Select(k => (string?)Paths(map, k)["production"]!["status"]));
    }

    [Fact]
    public void Counts_protected_rows_and_distinguishes_creation_overloads()
    {
        File.WriteAllText(In("Prices.trulic"), """
            module Shop.Prices
            tag Secret redacts
            @Secret
            pure Old(x: Integer): Integer {
              return x
              verify "private" {
                (1) == 1
                (2) == 2
              }
            }
            union Light {
              Off
              On
              transitions {
                Go: init => Off
                Go: Off => On
              }
            }
            """);
        var declarations = Map()["declarations"]!.AsArray();
        Assert.Equal(2, (int?)declarations.Single(d => (string?)d!["target"]!["key"] == "Old")!["verificationExamples"]);
        Assert.Equal(["transition Shop.Prices.Light.Go()", "transition Shop.Prices.Light.init Go()"],
            declarations.Where(d => (string?)d!["target"]!["kind"] == "transition").Select(d => (string?)d!["signature"]));
    }

    [Fact]
    public void The_test_runner_is_not_a_test_entry()
    {
        Domain();
        Build("Host", ["class Checkout { static void Main() { } }"], true);
        Build("Tests", ["""
            class Cases {
                static void Main() { }
                public void Price() => Shop.Prices.PricesFunctions.Old();
            }
            """], true, "Domain.dll");
        string[] files = ["--app", "Host.dll", "--assembly", "Domain.dll", "--test", "Tests.dll"];
        var missing = Map(files);
        Assert.Empty(missing["host"]!["tests"]!["roots"]!.AsArray());
        Assert.Equal("""{"status":"unknown"}""", Paths(missing, "Old")["tests"]!.ToJsonString());
        var selected = Map([.. files, "--test-entry", "Cases.Price"]);
        Assert.Equal(["Tests::Cases.Price()"], selected["host"]!["tests"]!["roots"]!.AsArray().Select(n => (string?)n));
        Assert.Equal("possible", (string?)Paths(selected, "Old")["tests"]!["status"]);
    }

    [Fact]
    public void A_framework_awaiter_and_generated_event_filter_do_not_hide_an_unused_rule()
    {
        var source = Source.Replace("Off => On", "Off => On emits Notice.Start", StringComparison.Ordinal) + "\nunion Notice { Start }";
        File.WriteAllText(In("Prices.trulic"), source);
        Domain(source: source);
        Build("Host", ["""
            using Shop.Prices;
            class Checkout {
                static async System.Threading.Tasks.Task Main() {
                    await System.Threading.Tasks.Task.Delay(1);
                    LightTransitions.Go(null, 1L);
                    "text".Trim();
                }
            }
            """], true, "Domain.dll");
        var map = Map("--app", "Host.dll", "--assembly", "Domain.dll");
        Assert.Empty(map["host"]!["production"]!["unknown"]!.AsArray());
        Assert.Equal("""{"status":"noPathFound"}""", Paths(map, "Old")["production"]!.ToJsonString());
        Assert.Equal("possible", (string?)Paths(map, "Go(Integer)")["production"]!["status"]);
    }

    [Fact]
    public void A_diagnostic_promoted_to_error_stops_inspection()
    {
        File.WriteAllText(In("trulic.json"), """{"diagnostics":{"TRULIC2102":"error"}}""");
        File.WriteAllText(In("Prices.trulic"), """
            module Shop.Prices
            pure Pick(x: Integer): Integer {
              return match x {
                1 => 1
                2 => 2
              }
              verify "pick" { (1) == 1 }
            }
            """);
        var (exit, output) = CliCommandHarness.RunIn<MapCommand>(_root, "map");
        Assert.Equal(1, exit);
        Assert.Equal("Error: Source analysis failed (TRULIC2102). Run 'trulic check --errors-only'.", output.TrimEnd());
    }

    [Fact]
    public void A_static_field_read_enters_the_other_module_even_without_a_type_initializer()
    {
        Domain();
        Build("Helper", ["""
            public static class Prices {
                public static long Current;
                [System.Runtime.CompilerServices.ModuleInitializer]
                public static void Start() => Current = Shop.Prices.PricesFunctions.Old();
            }
            """], false, "Domain.dll");
        Build("Host", ["class Checkout { static int Main() => (int)Prices.Current; }"], true, "Helper.dll");
        var map = Map("--app", "Host.dll", "--assembly", "Domain.dll", "--assembly", "Helper.dll");
        Assert.Equal(["Host::Checkout.Main()", "Helper::<Module>..cctor()", "Helper::Prices.Start()", "Domain::Shop.Prices.PricesFunctions.Old()"],
            Paths(map, "Old")["production"]!["call"]?.AsArray().Select(n => (string?)n));
    }

    [Fact]
    public void An_initializer_can_make_a_command_call_independent_of_the_check_that_enters_the_module()
    {
        Domain(extra: """
            using Shop.Prices;
            public static class Init {
                [System.Runtime.CompilerServices.ModuleInitializer]
                public static void Start() => LightTransitions.Go(null, 7L);
            }
            """);
        Build("Host", ["class Checkout { static void Main() => Shop.Prices.LightTransitions.CanGo(null, 7L); }"], true, "Domain.dll");
        var path = Paths(Map("--app", "Host.dll", "--assembly", "Domain.dll"), "Go(Integer)")["production"]!;
        Assert.Equal("Domain::Shop.Prices.LightTransitions.CanGo(Shop.Prices.Light,System.Int64)", (string?)path["check"]![1]);
        Assert.Equal(["Host::Checkout.Main()", "Domain::Shop.Prices.LightTransitions.CanGo(Shop.Prices.Light,System.Int64)",
            "Domain::<Module>..cctor()", "Domain::Init.Start()", "Domain::Shop.Prices.LightTransitions.Go(Shop.Prices.Light,System.Int64)"],
            path["call"]?.AsArray().Select(n => (string?)n));
    }

    [Fact]
    public void An_instance_entry_includes_possible_constructors()
    {
        Domain();
        Build("Host", ["""
            using Shop.Prices;
            public class Page {
                static Page() => PricesFunctions.Old();
                public Page() => PricesFunctions.NewPrice();
                public void Get() { }
            }
            """], false, "Domain.dll");
        var map = Map("--app", "Host.dll", "--entry", "Page.Get", "--assembly", "Domain.dll");
        Assert.Equal(["Host::Page.Get()", "Host::Page..ctor()", "Domain::Shop.Prices.PricesFunctions.NewPrice()"],
            Paths(map, "NewPrice")["production"]!["call"]?.AsArray().Select(n => (string?)n));
        Assert.Equal(["Host::Page.Get()", "Host::Page..cctor()", "Domain::Shop.Prices.PricesFunctions.Old()"],
            Paths(map, "Old")["production"]!["call"]?.AsArray().Select(n => (string?)n));
    }

    [Fact]
    public void A_decorated_check_is_also_a_check_on_the_underlying_union()
    {
        var source = Source + """

            shape Lamp {
              State: Light
              example Dark { State: Light.Off }
              transitions on State {
                verify "go" { Go(Lamp.Dark, 1) is { State: Light.On } }
              }
            }
            """;
        File.WriteAllText(In("Prices.trulic"), source);
        Domain(source: source);
        Build("Host", ["class Checkout { static void Main() => Shop.Prices.LampTransitions.CanGo(null, 7L); }"], true, "Domain.dll");
        var map = Map("--app", "Host.dll", "--assembly", "Domain.dll");
        var (exit, output) = CliCommandHarness.RunIn<ShowCommand>(_root, "show", "Go", "--json");
        Assert.Equal(1, exit);
        Assert.Equal("Ambiguous target. Choose one of transition:Shop.Prices.Lamp.Go(Integer), transition:Shop.Prices.Lamp.Go(String), " +
            "transition:Shop.Prices.Light.Go(Integer), transition:Shop.Prices.Light.Go(String).", (string?)JsonNode.Parse(output)!["error"]);
        JsonNode Review(string target)
        {
            var result = CliCommandHarness.RunIn<ShowCommand>(_root, "show", target, "--review", "--app", "Host.dll",
                "--assembly", "Domain.dll", "--json");
            Assert.True(result.ExitCode == 0, result.Output);
            return JsonNode.Parse(result.Output)!;
        }
        File.WriteAllText(In("trulic.json"), """{"docs":{"formats":["markdown","json"]}}""");
        var build = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(build.ExitCode == 0, build.Output);
        var light = Review("transition:Shop.Prices.Light.Go(Integer)");
        Assert.Equal(["transition:Shop.Prices.Lamp.Go(Integer)"],
            light["callers"]!.AsArray().Select(c => (string?)c!["selector"]));
        Assert.Empty(light["examples"]!.AsArray());
        var lamp = Review("Shop.Prices.Lamp.Go(Integer)");
        Assert.Single(lamp["examples"]!.AsArray());
        Assert.Equal(1, (int?)lamp["obligations"]!["coverage"]!["byExample"]);
        var other = Review("Shop.Prices.Lamp.Go(String)");
        Assert.Empty(other["examples"]!.AsArray());
        Assert.Equal(0, (int?)other["obligations"]!["coverage"]!["byExample"]);
        Assert.True(JsonNode.DeepEquals(map["declarations"]!.AsArray().Single(d => (string?)d!["target"]!["selector"] == "transition:Shop.Prices.Lamp.Go(Integer)")!["paths"], lamp["paths"]));
        var paths = map["declarations"]!.AsArray().Where(d => (string?)d!["target"]!["key"] == "Go(Integer)")
            .Select(d => d!["paths"]!["production"]!).ToArray();
        Assert.Equal(2, paths.Length);
        Assert.All(paths, path =>
        {
            Assert.Null(path["call"]);
            Assert.Equal("Domain::Shop.Prices.LampTransitions.CanGo(Shop.Prices.Lamp,System.Int64)", (string?)path["check"]![1]);
        });
    }

    [Fact]
    public void A_host_test_belongs_to_one_application_rule_and_guide()
    {
        const string source = """
            module Shop.Prices
            union Light {
              Off
              On
              transitions {
                init Off
                Go: Off => On
                Stop: On => Off
                verify "cycle" {
                  Go(Light.Off) == Light.On
                  then Stop() == Light.Off
                }
              }
            }
            """;
        File.WriteAllText(In("Prices.trulic"), source);
        File.WriteAllText(In("trulic.json"), """{"docs":{"formats":["markdown","json"]}}""");
        Domain(source: source);
        Build("Shop", ["class Checkout { static void Main() => Shop.Prices.LightTransitions.Go(null); }"], true, "Domain.dll");
        string[] files = ["--app", "Shop.dll", "--assembly", "Domain.dll"];
        string[] args = [.. files, "--host-report", "checkout.json"];
        var build = CliCommandHarness.RunIn<CompileCommand>(_root, "compile");
        Assert.True(build.ExitCode == 0, build.Output);
        var page = In("docs/generated/Shop.Prices.md");
        var before = File.ReadAllText(page);
        var domain = Digest.Of(File.ReadAllBytes(In("Domain.dll")));
        var app = Digest.Of(File.ReadAllBytes(In("Shop.dll")));
        var record = $$$"""
            {
              "version":1,"test":"Checkout.Retry","application":["{{{domain}}}","{{{app}}}"],"domain":"{{{domain}}}",
              "cases":[
                {"result":"differs","steps":[
                  {"command":{"module":"Shop.Prices","owner":"Light","key":"Go"},"result":"agrees","compared":["answers"],"ignored":["events","Light"],"difference":null},
                  {"command":{"module":"Shop.Prices","owner":"Light","key":"Stop"},"result":"differs","compared":["Light"],"ignored":["events","answers"],"difference":"Light"},
                  {"command":{"module":"Shop.Prices","owner":"Light","key":"Go"},"result":"notRun","compared":[],"ignored":[],"difference":null}
                ]},
                {"result":"noVerdict","steps":[
                  {"command":{"module":"Shop.Prices","owner":"Light","key":"Go"},"result":"noVerdict","compared":[],"ignored":[],"difference":null}
                ]}
              ]
            }
            """;
        static JsonNode Reports(JsonNode result) => result["host"]!["observations"]!["reports"]!;
        JsonNode Show(string target)
        {
            var run = CliCommandHarness.RunIn<ShowCommand>(_root, "show", [target, "--json", .. args]);
            Assert.True(run.ExitCode == 0, run.Output);
            return JsonNode.Parse(run.Output)!;
        }
        var absent = Map(files);
        Assert.Equal("""[{"status":"absent"}]""", Reports(absent).ToJsonString());
        Assert.True(JsonNode.DeepEquals(absent, Map(args)));
        File.WriteAllText(In("checkout.json"), record);
        var map = Map(args);
        Assert.True(JsonNode.DeepEquals(absent["declarations"], map["declarations"]));
        Assert.Equal("possible", (string?)Paths(map, "Go")["production"]!["status"]);
        Assert.True(JsonNode.DeepEquals(Reports(map), Reports(Show("Go"))));
        Assert.Single(Reports(Show("Stop"))[0]!["cases"]!.AsArray());
        var expected = $$$"""
            [{"status":"current","test":"Checkout.Retry","applicationRevision":"{{{Digest.OfParts([domain, app])}}}","domainRevision":"{{{domain}}}",
              "cases":[
                {"number":1,"result":"differs","steps":[
                  {"rule":"transition:Shop.Prices.Light.Go","result":"agrees","compared":["answers"],"ignored":["events","Light"],"guide":"docs/generated/Shop.Prices.md#/unions/Light/command/Go"},
                  {"rule":"transition:Shop.Prices.Light.Stop","result":"differs","compared":["Light"],"ignored":["events","answers"],"difference":"Light","guide":"docs/generated/Shop.Prices.md#/unions/Light/command/Stop"},
                  {"rule":"transition:Shop.Prices.Light.Go","result":"notRun"}
                ]},
                {"number":2,"result":"noVerdict","steps":[{"rule":"transition:Shop.Prices.Light.Go","result":"noVerdict"}]}
              ]}]
            """;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), Reports(map)), Reports(map).ToString());
        var text = CliCommandHarness.RunIn<MapCommand>(_root, "map", args);
        Assert.Equal(0, text.ExitCode);
        var lines = text.Output.ReplaceLineEndings("\n");
        Assert.Equal($"""
            Host test Checkout.Retry — current
              Application {Digest.OfParts([domain, app])}  Domain {domain}
              Case 1 — differs
                1. transition:Shop.Prices.Light.Go — agrees
                  Compared — answers
                  Ignored — events, Light
                  Guide — docs/generated/Shop.Prices.md#/unions/Light/command/Go
                2. transition:Shop.Prices.Light.Stop — differs
                  First difference — Light
                  Compared — Light
                  Ignored — events, answers
                  Guide — docs/generated/Shop.Prices.md#/unions/Light/command/Stop
                3. transition:Shop.Prices.Light.Go — not run
              Case 2 — no verdict
                1. transition:Shop.Prices.Light.Go — no verdict

            """, lines[lines.IndexOf("Host test ", StringComparison.Ordinal)..lines.IndexOf("union Shop.Prices", StringComparison.Ordinal)]);
        Assert.Equal(before, File.ReadAllText(page));
        var index = In("docs/generated/docs.json");
        var artifact = File.ReadAllText(index);
        var broken = JsonNode.Parse(artifact)!;
        var pages = broken["files"]!.AsArray();
        pages.Add(pages.Single(p => (string?)p!["name"] == "Shop.Prices.md")!.DeepClone());
        File.WriteAllText(index, broken.ToJsonString());
        var retained = Reports(Show("Go"))[0]!;
        Assert.Equal("current", (string?)retained["status"]);
        Assert.Null(retained["cases"]![0]!["steps"]![0]!["guide"]);
        File.WriteAllText(index, artifact);
        var mixed = JsonNode.Parse(record)!;
        mixed["cases"]![0]!["steps"]![2]!["command"] = null;
        File.WriteAllText(In("checkout.json"), mixed.ToJsonString());
        var failed = Reports(Show("Go"))[0]!["cases"]![0]!;
        Assert.Equal("differs", (string?)failed["result"]);
        Assert.Equal("""{"result":"notRun","match":"unresolved"}""", failed["steps"]![2]!.ToJsonString());
        File.WriteAllText(In("checkout.json"), record);
        File.AppendAllText(page, "edited");
        Assert.Null(Reports(Show("Go"))[0]!["cases"]![0]!["steps"]![0]!["guide"]);
        File.WriteAllText(In("checkout.json"), record.Replace(app, new string('0', 64), StringComparison.Ordinal));
        var stale = Reports(Map(args))[0]!;
        Assert.Equal("staleApplication", (string?)stale["status"]);
        Assert.Null(stale["cases"]);
        File.WriteAllText(In("checkout.json"), record);
        File.AppendAllText(In("Prices.trulic"), "\n// new revision");
        stale = Reports(Show("Go"))[0]!;
        Assert.Equal("staleRule", (string?)stale["status"]);
        Assert.Null(stale["cases"]);
    }

    [Fact]
    public void An_unresolved_step_and_an_invalid_report_give_no_rule_credit()
    {
        Domain();
        var domain = Digest.Of(File.ReadAllBytes(In("Domain.dll")));
        var record = $$$"""
            {"version":1,"test":"Checkout`1.Custom","application":["{{{domain}}}"],"domain":"{{{domain}}}",
             "cases":[{"result":"agrees","steps":[{"command":null,"result":"agrees","compared":["answers"],"ignored":[],"difference":null}]}]}
            """;
        File.WriteAllText(In("custom.json"), record);
        var failed = record.Replace("agrees", "differs", StringComparison.Ordinal)
            .Replace("answers", "events", StringComparison.Ordinal)
            .Replace("\"difference\":null", "\"difference\":\"events[1].Amount\"", StringComparison.Ordinal);
        File.WriteAllText(In("custom-failure.json"), failed);
        File.WriteAllText(In("wrong.json"), record.Replace("answers", "private@example.com", StringComparison.Ordinal));
        File.WriteAllText(In("invalid.json"), record.Replace("agrees", "differs", StringComparison.Ordinal));
        File.WriteAllText(In("new.json"), record.Replace("version\":1", "version\":2", StringComparison.Ordinal));
        var result = Map("--app", "Domain.dll", "--host-report", "custom.json", "--host-report", "wrong.json",
            "--host-report", "invalid.json", "--host-report", "new.json", "--host-report", "missing.json",
            "--host-report", "custom-failure.json");
        var reports = result["host"]!["observations"]!["reports"]!;
        Assert.Equal(["unresolved", "unavailable", "unavailable", "unavailable", "absent", "unresolved"],
            reports.AsArray().Select(r => (string?)r!["status"]));
        Assert.Equal("""[{"number":1,"result":"agrees","steps":[{"result":"agrees","compared":["answers"],"ignored":[],"match":"unresolved"}]}]""", reports[0]!["cases"]!.ToJsonString());
        Assert.Equal("""[{"number":1,"result":"differs","steps":[{"result":"differs","compared":["events"],"ignored":[],"difference":"events[1].Amount","match":"unresolved"}]}]""", reports[5]!["cases"]!.ToJsonString());
        Assert.DoesNotContain("private", reports.ToJsonString());
        var error = CliCommandHarness.RunIn<ShowCommand>(_root, "show", "Old", "--host-report", "custom.json", "--json");
        Assert.Equal(1, error.ExitCode);
        Assert.Equal("""{"version":1,"error":"Select the application with --app."}""", JsonNode.Parse(error.Output)!.ToJsonString());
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
