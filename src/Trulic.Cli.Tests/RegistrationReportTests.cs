using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Testing;
using Trulic.Cli.Commands;
using Trulic.Verification;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class RegistrationReportTests
{
    [Fact]
    public void Init_MissingName_RefusesWithoutWritingItsExplicitTarget()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "trulic-registration-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        try
        {
            var result = Run(directory, "init", directory, "--name");
            Assert.Equal(-1, result.Exit);
            Assert.Equal(
                "\nError: Option 'name' is defined but no value has been provided.\n\n       init "
                    + directory
                    + " --name\n"
                    + new string(' ', 13 + directory.Length)
                    + "^^^^^^ No value provided\n\n",
                result.Output
            );
            Assert.Empty(Directory.GetFileSystemEntries(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static readonly string[] Kinds = ["junit", "trx", "cobertura", "proofs"];

    private const string Module = """
        module Test.Registration

        pure Identity(n: Integer): Integer
          verify "row" { (3) == 3 }
          verify "identity" forall (n) { (n) == n }
        {
          return n;
        }
        """;

    [Fact]
    public void DeclaredOptions_AndRegistrationPopulation_AreComplete()
    {
        var actual = typeof(CliApp)
            .Assembly.GetTypes()
            .SelectMany(t =>
                t.GetProperties(
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly
                )
            )
            .Select(p => (Property: p, Option: p.GetCustomAttribute<CommandOptionAttribute>()))
            .Where(x => x.Option is not null)
            .Select(x =>
                $"{x.Property.DeclaringType!.DeclaringType!.Name}.{x.Property.Name}:{x.Property.PropertyType.Name}:{string.Join(',', x.Option!.LongNames)}:{string.Join(',', x.Option.ShortNames)}:{x.Option.ValueName}:{x.Option.ValueIsOptional}:{x.Option.IsRequired}:{x.Option.IsHidden}"
            )
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            new[]
            {
                "CompileCommand.Reports:String[]:report::KIND=PATH:False:False:False",
                "CompileCommand.UpdateBaseline:Boolean:update-baseline:::False:False:False",
                "CompileCommand.Verbose:Boolean:verbose:v::False:False:False",
                "CompileFixCommand.Check:Boolean:check:::False:False:False",
                "InitCommand.Force:Boolean:force:::False:False:False",
                "InitCommand.Name:String:name::NAME:False:False:False",
                "InitCommand.NoCsproj:Boolean:no-csproj:::False:False:False",
            },
            actual
        );
        var registrations = new List<CommandRegistration>();
        new CommandApp().Configure(c => CliApp.Configure(c, registrations));
        Assert.Equal(
            new[]
            {
                "compile fix:CompileFixCommand",
                "compile:CompileCommand",
                "init:InitCommand",
                "lsp:LspCommand",
            },
            registrations
                .Select(r => r.Spelling + ":" + r.CommandType.Name)
                .Order(StringComparer.Ordinal)
        );
        Assert.Equal(16, InvalidReports().Count());
        Assert.Equal(64, ValidReports().Count());
        Assert.Equal(690, HelpReports().Count());
    }

    public static IEnumerable<object[]> ValidReports()
    {
        foreach (var cell in InvalidReports())
        foreach (var kind in Kinds)
            yield return [cell[0], cell[1], cell[2], kind];
    }

    private static readonly string[] ProofMetadataFields =
    [
        "schemaVersion",
        "status",
        "module",
        "function",
        "proof",
        "queryFile",
        "proofLogFile",
    ];

    public static IEnumerable<object[]> ProofArtifactOracleCases()
    {
        foreach (var newline in new[] { "\n", "\r\n" })
        {
            foreach (
                var fault in new[]
                {
                    "valid",
                    "bad-count",
                    "truncated-proof",
                    "altered-proof",
                    "altered-query",
                    "extra-metadata",
                    "extra-artifact",
                    "missing/check-result.json",
                    "missing/proof.smt2",
                    "missing/query.smt2",
                }
            )
                yield return [newline, fault];
            foreach (var field in ProofMetadataFields)
                yield return [newline, "metadata/" + field];
        }
        // LF's canonical count equals its raw count, so it cannot express this refusal.
        yield return ["\r\n", "canonical-count-as-raw"];
    }

    [Fact]
    public void ProofArtifactOracle_PopulationIsComplete()
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Snapshot("check-result.json")));
        Assert.Equal(
            ProofMetadataFields.Append("proofLogBytes").Order(StringComparer.Ordinal),
            json.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal)
        );
        Assert.All(
            ProofMetadataFields,
            field =>
                Assert.Equal(JsonValueKind.String, json.RootElement.GetProperty(field).ValueKind)
        );
        Assert.Equal(JsonValueKind.Number, json.RootElement.GetProperty("proofLogBytes").ValueKind);
        var cells = ProofArtifactOracleCases().ToArray();
        Assert.Equal(35, cells.Length);
        Assert.Equal(35, cells.Select(c => ((string)c[0], (string)c[1])).Distinct().Count());
        Assert.Equal(2, cells.Count(c => (string)c[1] == "valid"));
        Assert.Equal(33, cells.Count(c => (string)c[1] != "valid"));
        Assert.Equal(
            new[] { "CRLF=18", "LF=17" },
            cells
                .GroupBy(c => (string)c[0])
                .Select(g => (g.Key == "\n" ? "LF" : "CRLF") + "=" + g.Count())
                .Order(StringComparer.Ordinal)
        );
    }

    [Fact]
    public void ProofMetadataGolden_UsesCanonicalProofByteCount()
    {
        var proof = File.ReadAllText(Snapshot("proof.smt2"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        using var json = JsonDocument.Parse(File.ReadAllText(Snapshot("check-result.json")));
        Assert.Equal(
            Encoding.UTF8.GetByteCount(proof),
            json.RootElement.GetProperty("proofLogBytes").GetInt64()
        );
    }

    [Theory]
    [MemberData(nameof(ProofArtifactOracleCases))]
    public void ProofArtifactOracle_AcceptsNewlinesAndRefusesDrift(string newline, string fault)
    {
        Assert.True(newline is "\n" or "\r\n");
        var directory = Path.Combine(
            Path.GetTempPath(),
            "trulic-proof-oracle-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        try
        {
            var proof = File.ReadAllText(Snapshot("proof.smt2"))
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace("\n", newline, StringComparison.Ordinal);
            var query = File.ReadAllText(Snapshot("query.smt2"))
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace("\n", newline, StringComparison.Ordinal);
            var json = JsonNode.Parse(File.ReadAllText(Snapshot("check-result.json")))!.AsObject();
            if (fault == "truncated-proof")
                proof = proof[..^3];
            else if (fault == "altered-proof")
            {
                var changed = proof.Replace("(infer rup)", "(infer euf)", StringComparison.Ordinal);
                Assert.NotEqual(proof, changed);
                proof = changed;
            }
            else if (fault == "altered-query")
            {
                var changed = query.Replace("(= n n)", "(= n 0)", StringComparison.Ordinal);
                Assert.NotEqual(query, changed);
                query = changed;
            }
            json["proofLogBytes"] = Encoding.UTF8.GetByteCount(proof);
            if (fault == "bad-count")
                json["proofLogBytes"] = Encoding.UTF8.GetByteCount(proof) + 1;
            else if (fault == "canonical-count-as-raw")
                json["proofLogBytes"] = Encoding.UTF8.GetByteCount(
                    proof.Replace("\r\n", "\n", StringComparison.Ordinal)
                );
            else if (fault.StartsWith("metadata/", StringComparison.Ordinal))
            {
                var field = fault["metadata/".Length..];
                Assert.Contains(field, ProofMetadataFields);
                json[field] = "changed";
            }
            else if (fault == "extra-metadata")
                json["unexpected"] = true;
            File.WriteAllText(Path.Combine(directory, "proof.smt2"), proof);
            File.WriteAllText(Path.Combine(directory, "query.smt2"), query);
            File.WriteAllText(
                Path.Combine(directory, "check-result.json"),
                json.ToJsonString(ProofJsonOptions)
            );
            if (fault == "extra-artifact")
                File.WriteAllText(Path.Combine(directory, "unexpected.txt"), "extra");
            else if (fault.StartsWith("missing/", StringComparison.Ordinal))
                File.Delete(Path.Combine(directory, fault["missing/".Length..]));
            if (fault == "valid")
                AssertProofArtifacts(directory);
            else
                Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertProofArtifacts(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static readonly JsonSerializerOptions ProofJsonOptions = new() { WriteIndented = true };

    [Theory]
    [MemberData(nameof(ValidReports))]
    public void ValidReports_RunClaims_AndWriteEveryRequestedArtifact(
        string leading,
        int count,
        bool equals,
        string kind
    )
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "trulic-registration-" + Guid.NewGuid().ToString("N")
        );
        CliCommandHarness.MakeRoot(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "Module.trulic"), Module);
            var requested =
                count == 1
                    ? new[] { kind }
                    : new[] { kind, Kinds[(Array.IndexOf(Kinds, kind) + 1) % Kinds.Length] };
            var args = new List<string> { "compile" };
            if (leading.Length != 0)
                args.Add(leading);
            foreach (var request in requested)
            {
                var value = request + "=" + Path.Combine(directory, "reports", request);
                if (equals)
                    args.Add("--report=" + value);
                else
                    args.AddRange(["--report", value]);
            }
            var result = Run(directory, [.. args]);
            Assert.Equal(0, result.Exit);
            Assert.Equal(
                requested.Order(StringComparer.Ordinal),
                Directory
                    .GetFileSystemEntries(Path.Combine(directory, "reports"))
                    .Select(Path.GetFileName)
                    .Order(StringComparer.Ordinal)
            );
            foreach (var request in requested)
                AssertArtifact(directory, request);
            var console = CompileCommandTests
                .WithTableCells(result.Output)
                .Replace(directory, "ROOT", StringComparison.Ordinal);
            foreach (var request in requested)
            {
                var line = request switch
                {
                    "trx" => "TRX written: ROOT"
                        + Path.DirectorySeparatorChar
                        + "reports"
                        + Path.DirectorySeparatorChar
                        + "trx\n",
                    "junit" => "JUnit XML written: ROOT"
                        + Path.DirectorySeparatorChar
                        + "reports"
                        + Path.DirectorySeparatorChar
                        + "junit\n",
                    "cobertura" => "Coverage report written to ROOT"
                        + Path.DirectorySeparatorChar
                        + "reports"
                        + Path.DirectorySeparatorChar
                        + "cobertura.\n",
                    "proofs" => "Checked proof artifacts written to ROOT"
                        + Path.DirectorySeparatorChar
                        + "reports"
                        + Path.DirectorySeparatorChar
                        + "proofs.\n",
                    _ => throw new InvalidOperationException(request),
                };
                Assert.Equal(1, console.Split(line, StringSplitOptions.None).Length - 1);
                console = console.Replace(line, "", StringComparison.Ordinal);
            }
            var snapshot = leading switch
            {
                "--verbose" or "-v" => "build-verbose",
                "--update-baseline" => "build-update-baseline",
                _ => "build",
            };
            GoldenFile.AssertMatches(
                Snapshot(snapshot),
                console.Replace('\\', '/'),
                "Full build output changed."
            );
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void AssertArtifact(string directory, string kind)
    {
        var path = Path.Combine(directory, "reports", kind);
        if (kind == "proofs")
        {
            var obligation = Assert.Single(Directory.GetDirectories(path));
            AssertProofArtifacts(obligation);
            return;
        }
        var document = XDocument.Load(path);
        var root = document.Root!;
        if (kind == "trx")
        {
            Assert.True(Guid.TryParse((string?)root.Attribute("id"), out _));
            Assert.True(
                System.DateTime.TryParseExact(
                    ((string)root.Attribute("name")!)[14..],
                    "O",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out _
                )
            );
            root.SetAttributeValue("id", "RUN_ID");
            root.SetAttributeValue("name", "RUN_TIME");
            var ns = root.Name.Namespace;
            var rows = root.Element(ns + "Results")!.Elements().ToArray();
            Assert.Equal(2, rows.Length);
            Assert.All(rows, row => Assert.Equal("Passed", (string?)row.Attribute("outcome")));
            Assert.Equal(
                new[] { "total=2", "passed=2", "failed=0", "notExecuted=0" },
                root.Element(ns + "ResultSummary")!
                    .Element(ns + "Counters")!
                    .Attributes()
                    .Select(a => a.Name + "=" + a.Value)
            );
            Assert.Equal(
                "Passed",
                (string?)root.Element(ns + "ResultSummary")!.Attribute("outcome")
            );
        }
        else if (kind == "junit")
        {
            Assert.True(
                System.DateTime.TryParseExact(
                    (string?)root.Attribute("timestamp"),
                    "yyyy-MM-ddTHH:mm:ss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out _
                )
            );
            root.SetAttributeValue("timestamp", "RUN_TIME");
            Assert.Equal(2, root.Elements("testcase").Count());
            Assert.Equal("2", (string?)root.Attribute("tests"));
            Assert.Equal("0", (string?)root.Attribute("failures"));
        }
        else
        {
            Assert.Equal("cobertura", kind);
            Assert.Equal(
                new[] { "1", "1", "1" },
                root.DescendantsAndSelf().Attributes("complexity").Select(a => a.Value)
            );
            Assert.Equal("1", (string?)root.Attribute("lines-covered"));
            Assert.Equal("1", (string?)root.Attribute("lines-valid"));
            Assert.Equal("0", (string?)root.Attribute("branches-valid"));
            var line = Assert.Single(root.Descendants("line"));
            Assert.Equal("2", (string?)line.Attribute("hits"));
        }
        GoldenFile.AssertMatches(
            Snapshot(kind),
            document
                .ToString()
                .Replace(directory, "ROOT", StringComparison.Ordinal)
                .Replace('\\', '/'),
            "Whole report changed."
        );
    }

    private static void AssertProofArtifacts(string obligation)
    {
        Assert.Equal(
            new[] { "check-result.json", "proof.smt2", "query.smt2" },
            Directory.GetFiles(obligation).Select(Path.GetFileName).Order(StringComparer.Ordinal)
        );
        using var json = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(obligation, "check-result.json"))
        );
        Assert.Equal("Checked", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(
            new FileInfo(Path.Combine(obligation, "proof.smt2")).Length,
            json.RootElement.GetProperty("proofLogBytes").GetInt64()
        );
        var canonicalProof = File.ReadAllText(Path.Combine(obligation, "proof.smt2"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        foreach (var file in Directory.GetFiles(obligation))
        {
            var content = File.ReadAllText(file);
            if (Path.GetFileName(file) == "check-result.json")
            {
                var display = JsonNode.Parse(content)!.AsObject();
                display["proofLogBytes"] = Encoding.UTF8.GetByteCount(canonicalProof);
                content = display.ToJsonString(ProofJsonOptions);
            }
            GoldenFile.AssertMatches(
                Snapshot(Path.GetFileName(file)),
                content,
                "Whole proof artifact changed."
            );
        }
    }

    private static string Snapshot(string name) =>
        Path.Combine(
            TestRepo.RepoRoot(),
            "src",
            "Trulic.Cli.Tests",
            "Snapshots",
            "registration-" + name + ".txt"
        );

    [Theory]
    [MemberData(nameof(HelpReports))]
    public void ReportHelp_DoesNotReadSourceOrWriteReports(
        string leading,
        int count,
        bool equals,
        string kind,
        string position,
        string help
    )
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "trulic-registration-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "trulic.json"),
                "invalid config must not be read"
            );
            var chunks = new List<string[]>();
            if (leading.Length != 0)
                chunks.Add([leading]);
            for (var i = 0; i < count; i++)
            {
                var value = kind + "=unused" + i;
                chunks.Add(equals ? ["--report=" + value] : ["--report", value]);
            }
            chunks.Insert(
                position switch
                {
                    "before" => 0,
                    "between" => 1,
                    "after" => chunks.Count,
                    _ => throw new InvalidOperationException(position),
                },
                [help]
            );
            string[] args = ["compile", .. chunks.SelectMany(c => c)];
            var result = Run(directory, [.. args]);
            Assert.Equal(0, result.Exit);
            Assert.Equal(Run(directory, "compile", "--help").Output, result.Output);
            Assert.Equal(
                new[] { "trulic.json" },
                Directory.GetFiles(directory).Select(Path.GetFileName)
            );
            Assert.Empty(Directory.GetDirectories(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public static IEnumerable<object[]> HelpReports()
    {
        foreach (var cell in InvalidReports())
        foreach (var kind in Kinds.Append("badkind"))
        foreach (var position in new[] { "before", "between", "after" })
        foreach (var help in new[] { "--help", "-h", "-?" })
        {
            if (position == "between" && (string)cell[0] == "" && (int)cell[1] == 1)
                continue;
            yield return [cell[0], cell[1], cell[2], kind, position, help];
        }
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void InitValueAndBooleanOptions_MatchDirectCommand(
        bool equals,
        bool noCsproj,
        bool force
    )
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "trulic-registration-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        try
        {
            var reference = Path.Combine(directory, "reference");
            var actual = Path.Combine(directory, "actual");
            Directory.CreateDirectory(reference);
            Directory.CreateDirectory(actual);
            File.WriteAllText(Path.Combine(reference, "trulic.json"), "sentinel");
            File.WriteAllText(Path.Combine(actual, "trulic.json"), "sentinel");
            var options = new List<string>();
            if (equals)
                options.Add("--name=Acme");
            else
                options.AddRange(["--name", "Acme"]);
            if (noCsproj)
                options.Add("--no-csproj");
            if (force)
                options.Add("--force");
            var expected = CliCommandHarness.Run<InitCommand>("init", [reference, .. options]);
            var result = Run(directory, ["init", actual, .. options]);
            Assert.Equal(0, expected.ExitCode);
            Assert.Equal(0, result.Exit);
            Assert.Equal(
                expected.Output.Replace(reference, "ROOT", StringComparison.Ordinal),
                result.Output.Replace(actual, "ROOT", StringComparison.Ordinal)
            );
            var expectedFiles = Directory
                .GetFiles(reference, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(reference, p))
                .Order(StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(noCsproj ? 4 : 5, expectedFiles.Length);
            Assert.Equal(
                expectedFiles,
                Directory
                    .GetFiles(actual, "*", SearchOption.AllDirectories)
                    .Select(p => Path.GetRelativePath(actual, p))
                    .Order(StringComparer.Ordinal)
            );
            foreach (var file in expectedFiles)
                Assert.Equal(
                    File.ReadAllText(Path.Combine(reference, file)),
                    File.ReadAllText(Path.Combine(actual, file))
                );
            Assert.Equal(
                force,
                File.ReadAllText(Path.Combine(actual, "trulic.json")) != "sentinel"
            );
            Assert.Equal(!noCsproj, File.Exists(Path.Combine(actual, "Acme.csproj")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("compile")]
    [InlineData("compile fix")]
    [InlineData("init")]
    [InlineData("lsp")]
    public void SupportedOptions_PreserveTheirCommandHelp(string route)
    {
        var path = route.Split(' ');
        string[] options = route switch
        {
            "compile" => ["--verbose", "--update-baseline"],
            "compile fix" => ["--check"],
            "init" => ["--name", "Acme", "--no-csproj", "--force"],
            "lsp" => [],
            _ => throw new InvalidOperationException(route),
        };
        var baseline = Run(Path.GetTempPath(), [.. path, "--help"]);
        var result = Run(Path.GetTempPath(), [.. path, "--help", .. options]);
        Assert.Equal(0, result.Exit);
        Assert.Equal(baseline.Output, result.Output);
    }

    [Fact]
    public void RootHelpAndVersion_KeepLibraryPrecedence()
    {
        var help = Run(Path.GetTempPath(), "--help");
        Assert.Equal(0, help.Exit);
        Assert.Equal(help, Run(Path.GetTempPath(), "--help", "--unknown"));
        foreach (var spelling in new[] { "--version", "-v" })
        {
            var version = Run(Path.GetTempPath(), spelling, "--unknown");
            Assert.Equal(0, version.Exit);
            Assert.Equal(TrulicVersion.Current + "\n", version.Output);
        }
    }

    [Fact]
    public void DefaultCompile_AndFix_ReachTheirOwnCommands()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "trulic-registration-" + Guid.NewGuid().ToString("N")
        );
        CliCommandHarness.MakeRoot(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "Module.trulic"), Module);
            var fix = Run(directory, "compile", "fix");
            Assert.Equal(0, fix.Exit);
            GoldenFile.AssertMatches(Snapshot("fix"), fix.Output, "Fix route changed.");
            var check = Run(directory, "compile", "fix", "--check");
            Assert.Equal(0, check.Exit);
            GoldenFile.AssertMatches(Snapshot("fix-check"), check.Output, "Check option changed.");
            Assert.False(Directory.Exists(Path.Combine(directory, "docs")));
            var compile = Run(directory, "compile");
            Assert.Equal(0, compile.Exit);
            GoldenFile.AssertMatches(
                Snapshot("default-compile"),
                CompileCommandTests
                    .WithTableCells(compile.Output)
                    .Replace(directory, "ROOT", StringComparison.Ordinal)
                    .Replace('\\', '/'),
                "Default compile route changed."
            );
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("", "Unexpected option", "Did you forget the command?")]
    [InlineData("compile", "Unknown option", "Unknown option")]
    [InlineData("compile fix", "Unknown option", "Unknown option")]
    [InlineData("init", "Unknown option", "Unknown option")]
    [InlineData("lsp", "Unknown option", "Unknown option")]
    public void UnknownOptions_RefuseBeforeCommandOrHelp(string route, string message, string hint)
    {
        var prefix = route.Length == 0 ? "" : route + " ";
        var args = (prefix + "--unknown --help").Split(' ');
        var result = Run(Path.GetTempPath(), args);
        Assert.Equal(-1, result.Exit);
        var diagnosticPrefix = prefix;
        Assert.Equal(
            $"\nError: {message} 'unknown'.\n\n       {diagnosticPrefix}--unknown --help\n       {new string(' ', diagnosticPrefix.Length)}^^^^^^^^^ {hint}\n\n",
            result.Output
        );
    }

    [Fact]
    public void MissingValuesAndUnsupportedCommandOptions_RefuseWithoutWrites()
    {
        string[][] cases =
        [
            ["compile", "--report"],
            ["compile", "--report="],
            ["compile", "--help", "--report"],
            ["compile", "--report", "--help"],
            ["compile", "--unknown"],
            ["compile", "--unknown=value"],
            ["compile", "--verbose=unsupported"],
            ["compile", "--version"],
            ["compile", "fix", "--report", "trx=x"],
            ["compile", "fix", "--report=trx=x"],
            ["compile", "fix", "--help", "--report", "trx=x"],
            ["compile", "fix", "--verbose"],
            ["init", "--name", "--help"],
            ["init", "--unknown", "--help"],
            ["lsp", "--unknown", "--help"],
        ];
        var directory = Path.Combine(
            Path.GetTempPath(),
            "trulic-registration-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "trulic.json"),
                "invalid config must not be read"
            );
            var output = new System.Text.StringBuilder();
            foreach (var args in cases)
            {
                var result = Run(directory, args);
                var expectedExit = -1;
                Assert.True(
                    expectedExit == result.Exit,
                    string.Join(' ', args)
                        + $": expected {expectedExit}, got {result.Exit}: {result.Output}"
                );
                output
                    .AppendLine(string.Join(' ', args) + $" (exit {expectedExit})")
                    .Append(result.Output);
            }
            GoldenFile.AssertMatches(
                Snapshot("parse-errors"),
                output.ToString(),
                "Whole parser diagnostics changed."
            );
            Assert.Equal(
                new[] { "trulic.json" },
                Directory.GetFiles(directory).Select(Path.GetFileName)
            );
            Assert.Empty(Directory.GetDirectories(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public static IEnumerable<object[]> InvalidReports()
    {
        foreach (var leading in new[] { "", "--verbose", "--update-baseline", "-v" })
        foreach (var count in new[] { 1, 2 })
        foreach (var equals in new[] { false, true })
            yield return new object[] { leading, count, equals };
    }

    [Theory]
    [MemberData(nameof(InvalidReports))]
    public void InvalidReports_RefuseBeforeReadingSource(string leading, int count, bool equals)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "trulic-registration-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "trulic.json"),
                "invalid config must not be read"
            );
            File.WriteAllText(
                Path.Combine(directory, "source.trulic"),
                "invalid source must not be read"
            );
            var args = new List<string> { "compile" };
            if (leading.Length != 0)
                args.Add(leading);
            for (var i = 0; i < count; i++)
            {
                var value = $"badkind{i}=report{i}.xml";
                if (equals)
                    args.Add("--report=" + value);
                else
                    args.AddRange(["--report", value]);
            }
            var result = Run(directory, [.. args]);
            Assert.Equal(1, result.Exit);
            Assert.Equal(
                "Error: Unknown --report kind 'badkind0'. Valid: junit, trx, cobertura, proofs.\n",
                result.Output
            );
            Assert.Equal(
                new[] { "source.trulic", "trulic.json" },
                Array.ConvertAll(Directory.GetFiles(directory), Path.GetFileName).Order()
            );
            Assert.Empty(Directory.GetDirectories(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    internal static (int Exit, string Output) Run(string directory, params string[] args)
    {
        var boundary =
            directory == Path.GetTempPath()
                ? Path.Combine(
                    Path.GetTempPath(),
                    "trulic-boundary-" + Guid.NewGuid().ToString("N")
                )
                : null;
        if (boundary is not null)
            Directory.CreateDirectory(Path.Combine(boundary, ".git"));
        var original = AnsiConsole.Console;
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        using var console = new TestConsole();
        console.Profile.Width = 200;
        console.Profile.Capabilities.Ansi = false;
        console.Profile.Capabilities.Interactive = false;
        AnsiConsole.Console = console;
        Console.SetOut(stdout);
        Console.SetError(stderr);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        try
        {
            using var start = CommandInput.StartIn(boundary ?? directory);
            var app = new CommandApp();
            app.Configure(config =>
            {
                CliApp.Configure(config);
                config.Settings.Console = console;
            });
            var exit = app.Run(args);
            return (exit, (console.Output + stdout + stderr).ReplaceLineEndings("\n"));
        }
        finally
        {
            AnsiConsole.Console = original;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
            if (boundary is not null)
                Directory.Delete(boundary, recursive: true);
        }
    }
}
