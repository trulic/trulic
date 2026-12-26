using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Trulic.Cli.Commands;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary><c>trulic compile --report diagnostics=FILE</c> writes each printed diagnostic, and the edits of its fixes
/// (#1050).</summary>
public sealed class DiagnosticsReportTests : IDisposable
{
    private static readonly JsonSchema Schema = JsonSchema.FromText(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "spec", "diagnostics-report.schema.json")));

    private readonly string _root = CliCommandHarness.MakeRoot(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private (int Exit, string Output) Compile(string directory, params string[] more) =>
        CliCommandHarness.RunIn<CompileCommand>(directory, "compile", ["--no-explore", "--report", "diagnostics=out/diagnostics.json", .. more]);

    private JsonArray Reported(int exit, string? directory = null, params string[] more)
    {
        var (actual, output) = Compile(directory ?? _root, more);
        Assert.True(exit == actual, output);
        var report = JsonNode.Parse(File.ReadAllText(Path.Combine(directory ?? _root, "out", "diagnostics.json")))!;
        var evaluation = Schema.Evaluate(report, new EvaluationOptions { OutputFormat = OutputFormat.List });
        Assert.True(evaluation.IsValid, JsonSerializer.Serialize(evaluation));
        return report["diagnostics"]!.AsArray();
    }

    private static string Text(JsonNode? node) => node!.GetValue<string>();

    private static IEnumerable<JsonNode> Fixes(JsonNode? diagnostic, string applies) =>
        diagnostic!["fixes"]!.AsArray().OfType<JsonNode>().Where(fix => Text(fix["applies"]) == applies);

    /// <summary>Writes the text that the edits give, as a tool that reads only the report does.</summary>
    private void Apply(IEnumerable<JsonNode> fixes)
    {
        foreach (var file in fixes.SelectMany(fix => fix["edits"]!.AsArray().OfType<JsonNode>()).GroupBy(edit => Text(edit["file"])))
        {
            var path = Path.Combine(_root, file.Key);
            var text = File.ReadAllText(path);
            var lines = new LineMap(text);
            int At(JsonNode edit, string end) => lines.GetOffset(new(edit[end + "Line"]!.GetValue<int>(), edit[end + "Column"]!.GetValue<int>()));
            foreach (var (start, end, written) in file.Select(edit => (At(edit, "start"), At(edit, "end"), Text(edit["newText"])))
                         .Distinct().OrderByDescending(edit => edit.Item1).ThenByDescending(edit => edit.Item2))
                text = text[..start] + written + text[end..];
            File.WriteAllText(path, text);
        }
    }

    public static TheoryData<string, string> AutomaticFixes => new()
    {
        { DiagnosticCodes.UnusedImport, "module A\nimport B { Rate, Fee }\npure Two(r: Rate): Integer { return 2\n verify \"two\" { (1) == 2 } }" },
        { DiagnosticCodes.UndefinedType, "module A\npure Two(r: Rate): Integer { return 2\n verify \"two\" { (1) == 2 } }" },
        { DiagnosticCodes.PascalCaseValueName, "module A\npure Twice(Count: Integer): Integer { return Count + Count\n verify \"twice\" { (Count: 1) == 2 } }\npure Four(n: Integer): Integer { return Twice(Count: n) + 2\n verify \"four\" { (1) == 4 } }" },
        { DiagnosticCodes.SameTypedRowInputsShouldBeLabelled, "module A\npure Less(a: Integer, b: Integer): Integer { return a - b\n verify \"less\" { (3, 1) == 2 } }" },
        { DiagnosticCodes.ForallParameterNotBound, "module A\npure Less(a: Integer, b: Integer): Integer { return a - b\n verify \"less\" { (a: 3, b: 1) == 2 }\n verify \"all\" forall (a) { (a, b: b) == a - b } }" },
        { DiagnosticCodes.DeclaredMethodCall, "module A\nprivate pure Half(n: Integer): Integer { return n }\npure Two(n: Integer): Integer { return n.Half()\n verify \"two\" { (2) == 2 } }" },
        { DiagnosticCodes.VerificationBeforeBody, "module A\npure Two(n: Integer): Integer\n verify \"two\" { (2) == 2 }\n{ return n }" },
        { DiagnosticCodes.RowLeadingSubject, "module A\npure Two(n: Integer): Integer { return n\n verify \"two\" { it(2) == 2 } }" },
        { DiagnosticCodes.RetiredIsComparison, "module A\npure Two(n: Integer): Integer { return n\n verify \"two\" { (2) is 2 } }" },
        { DiagnosticCodes.RetiredTableKeyword, "module A\npure Two(n: Integer): Integer { return table (n) {\n (1) => 1\n (_) => 2\n }\n verify \"two\" {\n (1) == 1\n (2) == 2\n } }" },
        { DiagnosticCodes.MissingCapabilityLabel, "module A\ncontextual At(n: Integer): Instant using [Moment] { return Moment\n verify \"at\" { (1, \"2026-01-01T00:00:00Z\") == \"2026-01-01T00:00:00Z\" } }" },
        { DiagnosticCodes.CapabilityLabelCaseMismatch, "module A\ncontextual At(n: Integer): Instant using [Moment] { return Moment\n verify \"at\" { (n: 1, moment: \"2026-01-01T00:00:00Z\") == \"2026-01-01T00:00:00Z\" } }" },
        { DiagnosticCodes.MemberSpelling, "module A\npure Size(s: String): Integer { return s.length\n verify \"size\" { (\"ab\") == 2 } }" },
        { DiagnosticCodes.VariantsHolderSpelling, "module A\nunion Door {\n Open\n Shut\n}\npure Two(d: Door): Integer { return d == Door.Variants.Open ? 1 : 2\n verify \"two\" {\n (Door.Open) == 1\n (Door.Shut) == 2\n } }" },
        { DiagnosticCodes.QualifiedPatternOverNonUnion, "module A\nerror E { Low }\nprivate pure Half(n: Integer): Integer rejects E check n > 0 rejects E.Low { return n }\npure Two(n: Integer): Integer { let h = Half(n)\n return match h {\n E.Low => 0\n v => v\n }\n verify \"two\" {\n (2) == 2\n (0) == 0\n } }" },
        { DiagnosticCodes.UnreachableOutcome, "module A\npure Two(n: Integer): Integer { if (n > 5) { return 2 } else if (n > 7) { return 1 } else { return 0 }\n verify \"two\" {\n (6) == 2\n (5) == 0\n } }" },
        { DiagnosticCodes.UntakenOutcome, "module A\npure Two(n: Integer): Integer { return n > 5 ? 2 : 0\n verify \"two\" { (6) == 2 } }" },
        { DiagnosticCodes.FileNotFormatted, "module A\n\npure Two(n: Integer): Integer {\n    return n\n\n    verify \"two\" { (2)   ==   2 }\n}\n" },
    };

    /// <summary>A tool that applies the automatic fixes and the formatter writes what <c>trulic compile fix</c> writes.</summary>
    [Theory]
    [MemberData(nameof(AutomaticFixes))]
    public void AutomaticFixes_AreTheEditsOfCompileFix(string code, string source)
    {
        if (code != DiagnosticCodes.FileNotFormatted)
            source = Formatter.Format(source).Output ?? source;
        var path = Write("a.trulic", source);
        Write("b.trulic", Formatter.Format("module B\ntype Rate: Integer\ntype Fee: Integer").Output!);

        var reported = Reported(exit: code is DiagnosticCodes.FileNotFormatted or DiagnosticCodes.UnusedImport
            or DiagnosticCodes.SameTypedRowInputsShouldBeLabelled ? 0 : 1);
        Assert.Contains(reported, d => Text(d!["code"]) == code && Fixes(d, "automatic").Any());
        Apply(reported.SelectMany(d => Fixes(d, "automatic").Take(1)));
        var applied = Formatter.Format(File.ReadAllText(path)).Output;

        File.WriteAllText(path, source);
        var (exit, output) = CliCommandHarness.RunIn<CompileFixCommand>(_root, "fix");
        Assert.True(exit == 0, output);
        Assert.Equal(File.ReadAllText(path), applied);
    }

    [Theory]
    [InlineData(DiagnosticCodes.NonExhaustiveVariantMatch, "union Door {\n Open\n Shut\n}\npure Two(d: Door): Integer { return match d { Open => 1 }\n verify \"two\" { (Door.Open) == 1 } }")]
    [InlineData(DiagnosticCodes.IndistinguishableMutationVariant, "pure Two(n: Integer): Integer { return n > 5 ? 2 : 0\n verify \"two\" {\n (7) == 2\n (0) == 0\n } }")]
    public void AChoice_IsLeftOutOfCompileFix(string code, string declarations)
    {
        var source = Formatter.Format("module A\n" + declarations).Output!;
        var path = Write("a.trulic", source);

        var diagnostic = Assert.Single(Reported(exit: 1), d => Text(d!["code"]) == code);
        Assert.Empty(Fixes(diagnostic, "automatic"));
        var choice = Assert.Single(Fixes(diagnostic, "choice"));
        Assert.Equal((0, "Nothing to fix across 1 file(s).\n"), CliCommandHarness.RunIn<CompileFixCommand>(_root, "fix"));

        Apply([choice]);
        Assert.NotEqual(source, File.ReadAllText(path));
        Assert.DoesNotContain(Reported(exit: 1), d => Text(d!["code"]) == code);
    }

    /// <summary>A rename reaches the label of the parameter in the rows and in the calls of another module.</summary>
    [Fact]
    public void TheRenameOfAParameter_ReachesItsLabels()
    {
        Write("a.trulic", "module A\npure Twice(Count: Integer): Integer { return Count + Count\n verify \"twice\" { (Count: 1) == 2 } }");
        Write("b.trulic", "module B\nimport A { Twice }\npure Four(n: Integer): Integer { return Twice(Count: n) + 2\n verify \"four\" { (1) == 4 } }");

        var rename = Assert.Single(Reported(exit: 1).SelectMany(d => Fixes(d, "automatic")));
        Assert.Equal(["a.trulic", "b.trulic"], rename["edits"]!.AsArray().Select(edit => Text(edit!["file"])).Distinct());

        Assert.Equal(0, CliCommandHarness.RunIn<CompileFixCommand>(_root, "fix").ExitCode);
        Assert.Contains("(count: 1) == 2", File.ReadAllText(Path.Combine(_root, "a.trulic")));
        Assert.Contains("Twice(count: n)", File.ReadAllText(Path.Combine(_root, "b.trulic")));
        Assert.Empty(Reported(exit: 0));
    }

    [Fact]
    public void AFailedBuild_WritesWhatItFound()
    {
        Write("trulic.json", """{ "diagnostics": { "TRULIC2204": "none", "TRULIC6006": "info" } }""");
        Write("a.trulic", """
            module A

            pure Two(_d: Integer, n: Integer): Integer {
                return Missing(n)

                verify "two" {
                    (1, 2) == 2
                }
            }

            """);
        Write("b.trulic", "module B\n\npure Half(\n");

        var (exit, output) = Compile(_root);

        Assert.Equal(1, exit);
        Assert.Contains("Diagnostics written:", output);
        var branch = TrulicVersion.Release is { } release ? $"v{release}" : "main";
        Assert.Equal($$"""
            {
              "schemaVersion": "1.0",
              "toolchain": "{{TrulicVersion.Current}}",
              "diagnostics": [
                {
                  "code": "TRULIC4006",
                  "severity": "warning",
                  "message": "Diagnostic 'TRULIC2204' cannot be overridden (syntax, semantic, and soundness-floor diagnostics are locked). This override is ignored.",
                  "help": null,
                  "file": "trulic.json",
                  "line": null,
                  "column": null,
                  "link": "https://github.com/trulic/trulic/blob/{{branch}}/docs/diagnostic-codes.md#trulic4006",
                  "fixes": []
                },
                {
                  "code": "TRULIC1001",
                  "severity": "error",
                  "message": "expected a parameter name, found end of file",
                  "help": "parameters are written `name: Type`",
                  "file": "b.trulic",
                  "line": 4,
                  "column": 1,
                  "link": "https://github.com/trulic/trulic/blob/{{branch}}/docs/diagnostic-codes.md#trulic1001",
                  "fixes": []
                },
                {
                  "code": "TRULIC2002",
                  "severity": "error",
                  "message": "Function 'Missing' is not defined",
                  "help": null,
                  "file": "a.trulic",
                  "line": 4,
                  "column": 12,
                  "link": "https://github.com/trulic/trulic/blob/{{branch}}/docs/diagnostic-codes.md#trulic2002",
                  "fixes": []
                },
                {
                  "code": "TRULIC6006",
                  "severity": "info",
                  "message": "Parameters '_d' and 'n' have declared type 'Integer' and are passed positionally; name them",
                  "help": "write (_d: 1, n: 2)",
                  "file": "a.trulic",
                  "line": 7,
                  "column": 10,
                  "link": "https://github.com/trulic/trulic/blob/{{branch}}/docs/diagnostic-codes.md#trulic6006",
                  "fixes": [
                    {
                      "title": "Label this verify-row input and its suffix",
                      "applies": "automatic",
                      "edits": [
                        {
                          "file": "a.trulic",
                          "startLine": 7,
                          "startColumn": 10,
                          "endLine": 7,
                          "endColumn": 10,
                          "newText": "_d: "
                        },
                        {
                          "file": "a.trulic",
                          "startLine": 7,
                          "startColumn": 13,
                          "endLine": 7,
                          "endColumn": 13,
                          "newText": "n: "
                        }
                      ]
                    }
                  ]
                }
              ]
            }

            """.ReplaceLineEndings("\n"), File.ReadAllText(Path.Combine(_root, "out", "diagnostics.json")).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void AProjectError_NamesTheConfigurationFile()
    {
        Write("trulic.json", """{ "verify": { "failOn": "failed" } }""");
        Write("a.trulic", "module A\n");

        var error = Assert.Single(Reported(exit: 1));

        Assert.Equal(("TRULIC4001", "error", "trulic.json"), (Text(error!["code"]), Text(error["severity"]), Text(error["file"])));
        Assert.Null(error["line"]);
        Assert.Empty(error["fixes"]!.AsArray());
    }

    [Fact]
    public void AWorkspace_NamesEachFileFromItsFolder()
    {
        Write("trulic.json", """{ "projects": ["Fees", "Shop"] }""");
        Write("Fees/trulic.json", """{ "trackers": { "ABC": "https://one.example/{id}" } }""");
        Write("Shop/trulic.json", """{ "references": ["../Fees"], "trackers": { "ABC": "https://two.example/{id}" } }""");
        Write("Fees/fees.trulic", Formatter.Format("module Fees\ntype Rate: Integer").Output!);
        const string price = "pure Price(r: Rate): Integer { return r\n verify \"price\" { (2) == 2 } }";
        static string Place(JsonNode? node) => $"{Text(node!["code"])} {Text(node["file"])}";

        Write("Shop/shop.trulic", "module Shop\nimport Fees { Rate }\n" + price);
        Assert.Equal(["TRULIC9001 Shop/shop.trulic", "TRULIC4021 Shop/trulic.json"], Reported(exit: 1).Select(Place));

        Write("Shop/shop.trulic", "module Shop\n" + price);
        var undefined = Assert.Single(Reported(exit: 1));
        Assert.Equal("TRULIC2001 Shop/shop.trulic", Place(undefined));
        var import = Assert.Single(Fixes(undefined, "automatic"));
        Assert.Equal("Shop/shop.trulic", Text(Assert.Single(import["edits"]!.AsArray())!["file"]));
    }

    [Fact]
    public void AProtectedValue_StaysOutOfTheMessageAndTheFixes()
    {
        Write("a.trulic", """
            module A
            tag Secret propagates redacts
            pure Gate(pin: @Secret Integer): Boolean {
                return pin > 1000001
                verify "gate" {
                    (5) == false
                    (2000001) == true
                }
            }
            """);

        var survivor = Assert.Single(Reported(exit: 1), d => Text(d!["code"]) == DiagnosticCodes.IndistinguishableMutationVariant)!;

        Assert.Equal("[redacted]", Text(survivor["message"]));
        Assert.Null(survivor["help"]);
        Assert.Empty(survivor["fixes"]!.AsArray());
        Assert.DoesNotContain("1000001", survivor.ToJsonString());
    }

    /// <summary>The canonical format and a moved block write source again. The guide shows no source of a module that uses a
    /// redacting tag.</summary>
    [Theory]
    [InlineData(DiagnosticCodes.VerificationBeforeBody, 1,
        "module A\ntag Secret propagates redacts\npure Open(pin: @Secret Integer): Integer\n verify \"open\" { (1234567) == 1234567 }\n{ return pin }")]
    [InlineData(DiagnosticCodes.FileNotFormatted, 0,
        "module A\n\ntag Secret propagates redacts\n\nshape Account {\n    @Secret\n    Level: Option<Integer>\n\n    example Test {\n        Level:    None\n    }\n}\n")]
    [InlineData(DiagnosticCodes.FileNotFormatted, 0,
        "module A\n\ntag Secret propagates redacts\n\npure Open(pin: @Secret Integer): Integer {\n    return pin\n\n    verify \"open\" { (1234567) == 1234567 }\n}\n\npure Two(n: Integer): Integer {\n    return n // The pin is 1234567.  \n\n    verify \"two\" { (2) == 2 }\n}\n")]
    [InlineData(DiagnosticCodes.FileNotFormatted, 0,
        "module A\n\ntag Secret propagates redacts\n\npure Open(pin: @Secret Integer): Boolean {\n    return pin   ==   1234567\n\n    verify \"open\" { (1234567) == true }\n}\n")]
    [InlineData(DiagnosticCodes.FileNotFormatted, 0,
        "module A\n\ntag Secret propagates redacts\n\n@Secret\npure Open(pin: Integer): Boolean {\n    return pin   ==   1234567\n\n    verify \"open\" { (1234567) == true }\n}\n")]
    [InlineData(DiagnosticCodes.FileNotFormatted, 0,
        "module A\n\ntag Secret propagates redacts\n\n@Secret\nconst Key: Integer = 789123\n\npure Price(n: Integer): Integer {\n    let _fee =   Key + 567811\n    return n\n\n    verify \"prices\" { (1) == 1 }\n}\n")]
    [InlineData(DiagnosticCodes.FileNotFormatted, 0,
        "module A\n\ntag Secret propagates redacts\n\n@Secret\nconst Key: Integer = 789123\n\npure Price(n: Integer): Integer {\n    match n {\n        1 => {\n            let fee =   567811\n            return fee + n\n        }\n        _ => return 0\n    }\n\n    verify \"prices\" {\n        (1) == 567812\n        (0) == 0\n    }\n}\n")]
    [InlineData(DiagnosticCodes.FileNotFormatted, 0,
        "module A\n\ntag Secret propagates redacts\n\nunion Paid {\n    Done(OrderId: Integer)\n}\n\nunion State {\n    Draft\n    Final\n}\n\nentity Payment {\n    Id: Integer\n    @Secret\n    OrderId: Integer\n    Status: State\n\n    transitions on Status {\n        Pay: Draft => Final\n            emits Paid.Done(OrderId)\n\n        verify \"pay\" {\n            Pay(Payment { Id: 2, OrderId: 918274, Status: State.Draft }) is {\n                Status: State.Final\n            } emits [Paid.Done(918274)]\n                given [Order { Id:   918274, Status: State.Draft }]\n                expect [Order { Id:   918274, Status: State.Final }]\n        }\n    }\n}\n\nentity Order {\n    Id: Integer\n    Status: State\n\n    transitions on Status {\n        Paid by OrderId {\n            Done: Draft => Final\n            Done: _ => unchanged\n        }\n    }\n}\n")]
    public void AFixThatWritesWithheldSource_IsLeftOut(string code, int exit, string source)
    {
        Write("a.trulic", source);

        Assert.Empty(Assert.Single(Reported(exit), d => Text(d!["code"]) == code)!["fixes"]!.AsArray());
    }

    /// <summary>No analysis tells which value a tag protects in a file that does not parse.</summary>
    [Fact]
    public void AParseErrorInAFileWithTags_StatesNothingFromTheFile()
    {
        Write("a.trulic", """
            module A
            tag Secret propagates redacts
            pure Open(user: String, pin: @Secret String): String {
                return user
                verify "open" { ("alice" "PRIVATE_SAMPLE") == "alice" }
            }
            """);

        var error = Assert.Single(Reported(exit: 1));

        Assert.Equal((DiagnosticCodes.UnexpectedToken, "[redacted]", "a.trulic"), (Text(error!["code"]), Text(error["message"]), Text(error["file"])));
        Assert.Null(error["help"]);
        Assert.Empty(error["fixes"]!.AsArray());
    }

    [Fact]
    public void AParseErrorBesideAConfidentialFunction_IsReported()
    {
        Write("a.trulic", "module A\ntag Secret propagates redacts\n@Secret\npure Opens(pin: Integer): Boolean { return pin == 7\n verify \"opens\" { (1) == false } }");
        Write("b.trulic", "module B\n\npure Half(\n");

        var error = Assert.Single(Reported(exit: 1), d => Text(d!["file"]) == "b.trulic");

        Assert.Equal("expected a parameter name, found end of file", Text(error!["message"]));
    }

    private const string Landing = """
        module A

        type Quantity: Integer
          check value >= 0 rejects BelowZero

          verify "zero is a quantity" {
            (0) == 0
            (-1) rejects Quantity.BelowZero
          }

        pure Left(stock: Quantity, asked: Quantity): Quantity /* what remains */ {
          return stock - asked

          verify "the rest stays" {
            (stock: 5, asked: 2) == 3
          }
        }

        """;

    /// <summary>The fixes of a public function state its own values, also when another function holds the same value under
    /// a tag.</summary>
    [Fact]
    public void AFixOutsideAProtectedFunction_IsReported()
    {
        Write("a.trulic", Landing + """
            tag Secret propagates redacts

            private pure Conceal(token: @Secret Integer): @Secret Integer {
              return token

              verify "conceal" {
                (0) == 0
                (1) == 1
              }
            }
            """);

        var landing = Assert.Single(Reported(exit: 1), d => Text(d!["code"]) == DiagnosticCodes.UnprovenLanding);

        Assert.Equal(
            [
                "Declare `rejects Quantity.BelowZero` on Left and add the row `(0, 1) rejects Quantity.BelowZero`",
                "Handle `Quantity.BelowZero`: wrap `stock - asked` in `match Quantity(…)`",
            ], Fixes(landing, "choice").Select(fix => Text(fix["title"])));
    }

    [Fact]
    public void ARejectionDeclaredOnTheSignature_KeepsTheCommentBeforeTheBrace()
    {
        Write("a.trulic", Landing);

        var landing = Assert.Single(Reported(exit: 1), d => Text(d!["code"]) == DiagnosticCodes.UnprovenLanding);
        Apply(Fixes(landing, "choice").Take(1));

        Assert.Equal(Landing
                .Replace(" /* what remains */ {", " /* what remains */\n  rejects Quantity.BelowZero\n{", StringComparison.Ordinal)
                .Replace("(stock: 5, asked: 2) == 3", "(stock: 5, asked: 2) == 3\n    (0, 1) rejects Quantity.BelowZero", StringComparison.Ordinal),
            File.ReadAllText(Path.Combine(_root, "a.trulic")));
        Assert.DoesNotContain(Reported(exit: 0), d => Text(d!["severity"]) == "error");
    }

    /// <summary>A fix stays when it writes only words of its diagnostic or adds text, in the function with the value and in a
    /// public function beside it.</summary>
    [Theory]
    [InlineData(DiagnosticCodes.PascalCaseValueName, "Rename 'Pin' to 'pin'", "pure Two(Pin: @Secret Integer): Integer { return Pin\n verify \"two\" { (Pin: 7) == 7 } }")]
    [InlineData(DiagnosticCodes.MemberSpelling, "Write `Length`", "pure Two(pin: @Secret String): Integer { return pin.Length()\n verify \"two\" { (\"ab\") == 2 } }")]
    [InlineData(DiagnosticCodes.MissingHappyPathVerification, "Add a verify block to Two with the row `(n: ___) == ___`, then state its inputs and result", "pure Two(n: Integer): Integer {\n    return n\n}\n")]
    [InlineData(DiagnosticCodes.PascalCaseValueName, "Rename 'N' to 'n'", "pure Two(N: @Secret Integer, b: Boolean): Integer {\n    return match (N, b) { (_, _, _) => 5 }\n\n    verify \"two\" { (1, true) == 5 }\n}\n")]
    public void AFixBesideAProtectedValue_IsReported(string code, string title, string source)
    {
        Write("a.trulic", "module A\n\ntag Secret propagates redacts\n\npure Open(pin: @Secret Integer): Integer {\n    return pin\n\n    verify \"open\" { (7) == 7 }\n}\n\n" + source);

        var (_, output) = Compile(_root);
        var reported = JsonNode.Parse(File.ReadAllText(Path.Combine(_root, "out", "diagnostics.json")))!["diagnostics"]!.AsArray();

        var diagnostic = reported.FirstOrDefault(d => Text(d!["code"]) == code);
        Assert.True(diagnostic is not null, output);
        Assert.Contains(title, diagnostic["fixes"]!.AsArray().Select(fix => Text(fix!["title"])));
    }

    /// <summary>Two modules that each lack an import of the other cannot both get it: imports form no cycle.</summary>
    [Fact]
    public void ImportsThatExcludeEachOther_AreAutomaticAsFarAsCompileFixAddsThem()
    {
        var sources = new Dictionary<string, string>
        {
            ["a.trulic"] = "module A\ntype Alpha: Integer\npure One(b: Beta): Integer { return 1\n verify \"one\" { (1) == 1 } }",
            ["b.trulic"] = "module B\ntype Beta: Integer\npure Two(a: Alpha): Integer { return 2\n verify \"two\" { (1) == 2 } }",
        }.ToDictionary(file => file.Key, file => Formatter.Format(file.Value).Output!);
        foreach (var (name, source) in sources)
            Write(name, source);

        var reported = Reported(exit: 1);
        Assert.Equal("Add `import A { Alpha }`", Text(Assert.Single(reported.SelectMany(d => Fixes(d, "choice")))["title"]));
        Assert.Equal("Add `import B { Beta }`", Text(Assert.Single(reported.SelectMany(d => Fixes(d, "automatic")))["title"]));
        Apply(reported.SelectMany(d => Fixes(d, "automatic")));
        var applied = sources.Keys.ToDictionary(name => name, name => File.ReadAllText(Path.Combine(_root, name)));

        foreach (var (name, source) in sources)
            Write(name, source);
        CliCommandHarness.RunIn<CompileFixCommand>(_root, "fix");
        Assert.Equal(applied, sources.Keys.ToDictionary(name => name, name => File.ReadAllText(Path.Combine(_root, name))));
    }

    /// <summary>The example that <c>docs/explanations/TRULIC3020.md</c> explains has a fix for each of its corrections
    /// that an edit can write.</summary>
    [Fact]
    public void AValueThatMayFailItsChecks_HasBothFixes()
    {
        var path = Write("a.trulic", """
            module A

            type Quantity: Integer
              check value >= 0 rejects BelowZero

              verify "zero is a quantity" {
                (0) == 0
                (-1) rejects Quantity.BelowZero
              }

            pure Left(stock: Quantity, asked: Quantity): Quantity {
              return stock - asked

              verify "the rest stays" {
                (stock: 5, asked: 2) == 3
              }
            }
            """);
        var source = File.ReadAllText(path);

        var landing = Assert.Single(Reported(exit: 1), d => Text(d!["code"]) == DiagnosticCodes.UnprovenLanding);
        Assert.Empty(Fixes(landing, "automatic"));
        var choices = Fixes(landing, "choice").ToList();
        Assert.Equal(
            ["Declare `rejects Quantity.BelowZero` on Left and add the row `(0, 1) rejects Quantity.BelowZero`",
             "Handle `Quantity.BelowZero`: wrap `stock - asked` in `match Quantity(…)`"],
            choices.Select(fix => Text(fix["title"])));
        Assert.All(choices, choice =>
        {
            File.WriteAllText(path, source);
            Apply([choice]);
            Assert.DoesNotContain(Compile(_root).Output, DiagnosticCodes.UnprovenLanding);
        });
    }

    [Fact]
    public void AReportThatCannotBeWritten_FailsTheBuild()
    {
        Write("a.trulic", Formatter.Format("module A\npure One(n: Integer): Integer { return n\n verify \"one\" { (1) == 1 } }").Output!);
        Write("out", "a file where the folder must be");

        var (exit, output) = Compile(_root);

        Assert.Equal(1, exit);
        Assert.Contains("Cannot write diagnostics:", output);
    }
}
