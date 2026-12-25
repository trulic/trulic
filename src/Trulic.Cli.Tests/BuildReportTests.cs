using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

[Collection("CliConsole")]
public sealed class BuildReportTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("trulic-reports-").FullName;
    private const string Minimum = """{"verify":{"failOn":[]}}""";
    private const string Rush = """
        module Shipping.Rates
        pure Fee(rush: Boolean): Integer
        {
          return rush ? 12 : 5

          verify "fees" { (false) == 5 }
        }
        """;
    private const string Ok = """
        module Other
        pure Id(x: Integer): Integer
        {
          return x

          verify "identity" { (2) == 2 }
        }
        """;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string file, string body) => File.WriteAllText(Path.Combine(_root, file), body);

    private string Compile(int expected, params string[] extra)
    {
        var (exit, output) = CliCommandHarness.RunIn<CompileCommand>(_root, "compile",
            ["--report", "junit=cases.xml", "--report", "trx=cases.trx", .. extra]);
        Assert.True(exit == expected, output);
        return output;
    }

    internal static void Check(string root, params (string Name, string Outcome)[] expected)
    {
        var junit = XElement.Load(Path.Combine(root, "cases.xml"));
        var trx = XElement.Load(Path.Combine(root, "cases.trx"));
        var ns = trx.Name.Namespace;
        var summary = trx.Element(ns + "ResultSummary")!;
        var counters = summary.Element(ns + "Counters")!;
        var definitions = trx.Descendants(ns + "UnitTest").ToDictionary(e => (string)e.Attribute("id")!);
        Assert.Equal(expected.Length, definitions.Count);
        var results = trx.Descendants(ns + "UnitTestResult").ToArray();
        Assert.Equal(expected.Length, results.Length);
        var cases = junit.Elements("testcase").ToArray();
        Assert.Equal(expected.Length, cases.Length);
        foreach (var (name, outcome) in expected)
        {
            var result = Assert.Single(results, r => (string?)r.Attribute("testName") == name);
            Assert.Equal(outcome, (string?)result.Attribute("outcome"));
            var definition = definitions[(string)result.Attribute("testId")!];
            Assert.Equal(name, (string?)definition.Attribute("name"));
            var item = Assert.Single(cases, r => (string?)r.Attribute("name") == name);
            Assert.Equal(outcome switch
            {
                "Failed" => "failure", "Error" => "error", "NotExecuted" => "skipped", _ => null,
            }, item.Elements().SingleOrDefault()?.Name.LocalName);
            if ((string?)item.Attribute("classname") == "Trulic.Build")
                Assert.Equal(outcome switch
                {
                    "NotExecuted" => "Excluded",
                    "Error" => "Infrastructure",
                    _ when name == "trulic compile (aborted)" => "Unverified",
                    _ => "Build",
                }, (string?)item.Elements().Single().Attribute("type"));
            Assert.StartsWith((string)item.Attribute("file")!, definition.Element(ns + "Description")!.Value);
        }
        var failed = expected.Count(x => x.Outcome == "Failed");
        var errors = expected.Count(x => x.Outcome == "Error");
        var skipped = expected.Count(x => x.Outcome == "NotExecuted");
        Assert.Equal(expected.Length, (int)junit.Attribute("tests")!);
        Assert.Equal(expected.Length, (int)counters.Attribute("total")!);
        Assert.Equal(failed, (int)junit.Attribute("failures")!);
        Assert.Equal(failed, (int)counters.Attribute("failed")!);
        Assert.Equal(errors, (int)junit.Attribute("errors")!);
        Assert.Equal(errors, (int?)counters.Attribute("error") ?? 0);
        Assert.Equal(skipped, (int)junit.Attribute("skipped")!);
        Assert.Equal(skipped, (int)counters.Attribute("notExecuted")!);
        Assert.Equal(expected.Length - failed - errors - skipped, (int)counters.Attribute("passed")!);
        Assert.Equal(failed + errors > 0 ? "Failed" : "Passed", (string?)summary.Attribute("outcome"));
    }

    /// <summary>XML has no form for a control character, and a console obeys one. Two values that differ in a space
    /// at the end must not look alike.</summary>
    [Fact]
    public void AValueThatDoesNotShow_IsALiteralInTheConsoleAndInEachReport()
    {
        Write("trulic.json", Minimum);
        Write("Echo.trulic", """
            module Shop.Echo
            pure Echo(s: String): String
            {
              return s

              verify "bell \u0007" {
                ("a ") == "a"
                ("x\u0002") == "x\u001b[31m"
              }
            }
            """);

        var output = Compile(1).ReplaceLineEndings("\n");

        Assert.Contains("Echo \"bell \\u0007\" row 1 (s = \"a \")\n       expected a\n       actual   \"a \"\n", output, StringComparison.Ordinal);
        Assert.Contains("row 2 (s = \"x\\u0002\")\n       expected \"x\\u001B[31m\"\n       actual   \"x\\u0002\"\n", output, StringComparison.Ordinal);
        Assert.Equal(
            ["actual: \"a \"; expected: a", "actual: \"x\\u0002\"; expected: \"x\\u001B[31m\""],
            XElement.Load(Path.Combine(_root, "cases.xml")).Descendants("failure").Select(f => (string)f.Attribute("message")!)
                .Where(message => message.StartsWith("actual", StringComparison.Ordinal)));
        var trx = XElement.Load(Path.Combine(_root, "cases.trx"));
        Assert.Equal(2, trx.Descendants(trx.Name.Namespace + "StdOut").Count(text => text.Value.Contains("Actual: \"", StringComparison.Ordinal)));
    }

    [Fact]
    public void AWorkspaceKeepsOtherMembersWhenTheRushFeeFailsOrAborts()
    {
        Write("trulic.json", """{"projects":["Standard","Rush"],"verify":{"failOn":[]}}""");
        foreach (var folder in new[] { "Standard", "Rush" })
        {
            Directory.CreateDirectory(Path.Combine(_root, folder));
            Write(folder + "/trulic.json", "{}");
        }
        Write("Standard/Module.trulic", Ok);
        Write("Rush/Module.trulic", Rush);
        for (var i = 0; i < 2; i++)
        {
            Compile(1);
            Check(_root, ("Id_identity", "Passed"), ("Fee_fees", "Passed"),
                ("TRULIC3005 Shipping.Rates.Fee (4,17)", "Failed"));
            foreach (var file in new[] { "cases.xml", "cases.trx" })
                Assert.Contains("Rush/Module.trulic(4,17)", File.ReadAllText(Path.Combine(_root, file)).Replace('\\', '/'));
        }
        Write("Rush/Module.trulic", Rush.Replace("== 5", "== 5\n    (true) == 12", StringComparison.Ordinal));
        Compile(0);
        Check(_root, ("Id_identity", "Passed"), ("Fee_fees_Case1", "Passed"), ("Fee_fees_Case2", "Passed"));
        Write("Rush/Module.trulic", "module Shipping.Rates\npure Broken(");
        Compile(1);
        Check(_root, ("Id_identity", "Passed"), ("trulic compile (aborted)", "Failed"));
    }

    [Fact]
    public void OnlyTheFunctionHasASurvivorWhileTheAliasFails()
    {
        Write("trulic.json", """{"verify":{"failOn":[]},"diagnostics":{"TRULIC3017":"none"}}""");
        const string source = """
            module Examples.SkipOwner
            error Fault { Bad }
            type Item: Integer check value > 0 rejects Fault.Bad
             verify "alias" { (1) == 1
             (2) == 3
             (0) rejects Fault.Bad }
            pure Item(n: Integer): Integer
            {
              return n > 20 ? 12 : 5

              verify "function" { (30) == 12
                (10) == 5 }
            }
            """;
        (string, string)[] common = [("type_Item_alias_Case1", "Passed"), ("type_Item_alias_Case3", "Passed"),
            ("Item_function_Case1", "Passed"), ("Item_function_Case2", "Passed"), ("vc.check.Item", "Passed")];
        var survivor = ("TRULIC3017 Examples.SkipOwner.Item (9,10)", "Failed");
        Write("Module.trulic", source);
        Compile(1);
        Check(_root, [.. common, ("type_Item_alias_Case2", "Failed"),
            ("Mutation skipped check:Examples.SkipOwner.Item", "Failed"), survivor]);
        var fixedAlias = source.Replace("(2) == 3", "(2) == 2", StringComparison.Ordinal);
        Write("Module.trulic", fixedAlias);
        Compile(1);
        Check(_root, [.. common, ("type_Item_alias_Case2", "Passed"), survivor]);
        Write("Module.trulic", fixedAlias.Replace("== 5", "== 5\n    (20) == 5", StringComparison.Ordinal));
        Compile(0);
        Check(_root, [.. common, ("type_Item_alias_Case2", "Passed"), ("Item_function_Case3", "Passed")]);
    }

    [Fact]
    public void OnlyMeasuredEditsCanSurvive()
    {
        Write("trulic.json", Minimum);
        const string source = """
            module Test.Limits
            pure Over(x: Integer): Boolean
            {
              return x > 10

              verify "limit" { (20) == true
                (0) == false
                (5) == true }
            }
            """;
        Write("Module.trulic", source);
        Compile(1);
        Check(_root, ("Over_limit_Case1", "Passed"), ("Over_limit_Case2", "Passed"),
            ("Over_limit_Case3", "Failed"), ("Mutation skipped Test.Limits.Over", "Failed"));
        var fixedRow = source.Replace("(5) == true", "(5) == false", StringComparison.Ordinal);
        Write("Module.trulic", fixedRow);
        Compile(1);
        Check(_root, ("Over_limit_Case1", "Passed"), ("Over_limit_Case2", "Passed"),
            ("Over_limit_Case3", "Passed"), ("TRULIC3017 Test.Limits.Over (4,10)", "Failed"));
        Write("Module.trulic", fixedRow.Replace("(5) == false", "(5) == false\n    (10) == false", StringComparison.Ordinal));
        Compile(0);
        Check(_root, ("Over_limit_Case1", "Passed"), ("Over_limit_Case2", "Passed"),
            ("Over_limit_Case3", "Passed"), ("Over_limit_Case4", "Passed"));
    }

    [Theory]
    [InlineData("refused", "Half_concrete_case", "forall_Half_refused__neither_tier_answers", "NotExecuted")]
    [InlineData("sampled", "Id_concrete_case", "forall_Id_halves", "Passed")]
    public void AStricterSettingKeepsTheClaim(string state, string row, string claim, string outcome)
    {
        Write("trulic.json", "{}");
        Write("Module.trulic", state == "refused" ? CompileCommandTests.RefusedModule : CompileCommandTests.CleanSampledModule);
        Compile(0);
        Check(_root, (row, "Passed"), (claim, outcome));
        Write("trulic.json", $$$"""{"verify":{"failOn":["{{{state}}}"]}}""");
        Compile(1);
        Check(_root, (row, "Passed"), (claim, outcome), ($"verify.failOn {state} {claim}", "Failed"));

        var (code, owner) = state == "refused" ? ("TRULIC3008", "Test.Verify.Refused.Half") : ("TRULIC3006", "Test.Verify.Clean.Id");
        Write("trulic.json", $$$"""{"diagnostics":{"{{{code}}}":"error"},"verify":{"failOn":["{{{state}}}"]}}""");
        Compile(1);
        Check(_root, (row, "Passed"), (claim, outcome), ($"{code} {owner} (10,3)", "Failed"));
    }

    [Fact]
    public void AStricterTransitionDiagnosticKeepsBothRefusedArrows()
    {
        Write("trulic.json", """{"diagnostics":{"TRULIC3006":"error"},"verify":{"failOn":[]}}""");
        Write("Module.trulic", DocsTransitionCoverageTests.Module);
        Compile(1);
        Check(_root, ("Door_shutting_Case1", "Passed"), ("Door_shutting_Case2", "Passed"),
            ("Door_shutting_Case3", "Passed"), ("Door_shutting_Case4", "Passed"),
            ("vc.arrow.Door.Shut.Open.0", "NotExecuted"), ("vc.arrow.Door.Shut.Open.1", "NotExecuted"),
            ("vc.arrow.Door.Lock.Closed.0", "Passed"), ("vc.arrow.Door.Lock.Closed.1", "Passed"),
            ("TRULIC3006 Test.Docs.Coverage.Door.Shut (9,5)", "Failed"));
        foreach (var file in new[] { "cases.xml", "cases.trx" })
            Assert.Contains("Module.trulic(9,5)", File.ReadAllText(Path.Combine(_root, file)));
    }

    [Fact]
    public void ARefusedCoverageCheckFailsOnceAndKeepsTheOptionalRefusals()
    {
        Write("trulic.json", Minimum);
        Write("Module.trulic", """
            module Audit.Bands
            pure Fees(ks: List<Integer>): List<Integer>
            {
              return ks.filter(k => k != 20).map(k => match k { < 20 => 5, > 20 => 12 })

              verify "rates" { ([19, 21, 20]) == [5, 12] }
            }
            """);
        Compile(1);
        Check(_root, ("Fees_rates", "Passed"), ("vc.table.reach.Fees.4_53", "NotExecuted"),
            ("vc.table.reach.Fees.4_64", "NotExecuted"), ("TRULIC3027 Audit.Bands.Fees (4,43)", "Failed"));
        foreach (var file in new[] { "cases.xml", "cases.trx" })
        {
            var xml = File.ReadAllText(Path.Combine(_root, file));
            Assert.Contains("(Refused): Cannot establish decision coverage. The verifier cannot determine which inputs reach this decision.", xml);
            Assert.DoesNotContain("k = 20", xml);
        }
    }

    [Fact]
    public void MissingRowsAreSeparateObligationsEvenAtTheSameLocation()
    {
        Write("trulic.json", Minimum);
        Write("Module.trulic", RejectionObligationExitCodeTests.Undemonstrated
            + "\n\npure Price(n: Integer): Integer { return n }");
        Compile(1);
        Check(_root, ("TRULIC3002 Test.Billing.StartOfBillingDay (3,1)", "Failed"),
            ("TRULIC3002 Test.Billing.StartOfBillingDay (3,1) #2", "Failed"),
            ("TRULIC3001 Test.Billing.Price (13,1)", "Failed"));
        foreach (var file in new[] { "cases.xml", "cases.trx" })
        {
            var xml = File.ReadAllText(Path.Combine(_root, file));
            Assert.Contains("SkippedByDaylightSaving", xml);
            Assert.Contains("AmbiguousByDaylightSaving", xml);
        }
    }

    [Fact]
    public void ACancelledMeasurementReplacesAPassAndKeepsTheCompletedExamples()
    {
        Write("trulic.json", Minimum);
        Write("Module.trulic", Ok);
        Compile(0);
        Check(_root, ("Id_identity", "Passed"));
        Write("Module.trulic", MutationGateTests.StrengthenedSource);
        using var cancellation = new System.Threading.CancellationTokenSource();
        using var observer = Build.MutationGate.Observe(new MutationGateTests.CancelAtFirstRun(cancellation));
        var result = CliCommandHarness.RunCapturingStreamsIn<CompileCommand>(_root, "compile",
            ["--report", "junit=cases.xml", "--report", "trx=cases.trx"], cancellation.Token);
        Assert.Equal(130, result.ExitCode);
        Check(_root, ("ParcelFee_Bulk_and_standard_rates_Case1", "Passed"),
            ("ParcelFee_Bulk_and_standard_rates_Case2", "Passed"),
            ("ParcelFee_Bulk_and_standard_rates_Case3", "Passed"), ("Build cancelled", "Error"));
    }

    [Fact]
    public void AReportWriteFailureAlsoFailsTheProofManifest()
    {
        Write("trulic.json", Minimum);
        Write("Module.trulic", """
            module Test.Simple
            pure Id(n: Integer): Integer
            {
              return n

              verify "row" { (1) == 1 }
              verify "identity" forall (n) { (n) == n }
            }
            """);
        Directory.CreateDirectory(Path.Combine(_root, "cases.xml"));
        Compile(1, "--report", "proofs=out");
        using var manifest = System.Text.Json.JsonDocument.Parse(
            File.ReadAllText(Path.Combine(_root, "out", "trulic-proofs", "current.json")));
        Assert.Equal("failed", manifest.RootElement.GetProperty("buildStatus").GetString());
        var trx = XElement.Load(Path.Combine(_root, "cases.trx"));
        Assert.Equal("Failed", (string?)trx.Element(trx.Name.Namespace + "ResultSummary")!.Attribute("outcome"));
    }

    [Fact]
    public void ProofFailureReplacesBothSuccessfulReports()
    {
        Write("trulic.json", Minimum);
        Write("Module.trulic", Ok);
        Compile(0);
        Compile(1, "--report", "proofs=out");
        Check(_root, ("Id_identity", "Passed"), ("Proof artifact failed", "Error"));
        Write("occupied", "file");
        Compile(1, "--report", "proofs=occupied");
        Check(_root, ("Proof artifact failed", "Error"));
    }

    [Fact]
    public void UnreadableBaselineReplacesAPassWithAnError()
    {
        Write("trulic.json", "{}");
        Write("Module.trulic", Ok);
        Compile(0);
        Write("mutation-baseline.json", "invalid");
        Compile(1);
        Check(_root, ("Id_identity", "Passed"), ("Mutation analysis failed", "Error"));
    }

    [Fact]
    public void UnwritableTrxFailsTheBuildAndTheWritableReport()
    {
        Write("trulic.json", "{}");
        Write("Module.trulic", Ok);
        Compile(0);
        File.Delete(Path.Combine(_root, "cases.trx"));
        Directory.CreateDirectory(Path.Combine(_root, "cases.trx"));
        Compile(1);
        var junit = XElement.Load(Path.Combine(_root, "cases.xml"));
        Assert.Equal(1, (int)junit.Attribute("errors")!);
        Assert.Equal("Cannot write trx", (string?)Assert.Single(junit.Descendants("error")).Parent!.Attribute("name"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("@Secret ")]
    public void AnAbortExplainsAnInvalidValueUnlessItIsProtected(string tag)
    {
        Write("trulic.json", Minimum);
        Write("Module.trulic", $$"""
            module Store
            tag Secret propagates redacts
            error Fault { Bad }
            type Qty: Integer check value > 0 rejects Fault.Bad
              verify "valid" { (1) == 1
                (0) rejects Fault.Bad }
            pure Double(q: {{tag}}Qty): Integer
            {
              return q * 2

              verify "bad" { (-7234567) == 0 }
            }
            """);
        Compile(1);
        Check(_root, ("trulic compile (aborted)", "Failed"));
        var message = tag.Length == 0
            ? "-7234567 is not a valid Qty: it fails `value > 0` (Fault.Bad). The input fails before `Double` runs, so no rejection of `Double` can answer it."
            : "[redacted]";
        foreach (var file in new[] { "cases.xml", "cases.trx" })
        {
            var xml = File.ReadAllText(Path.Combine(_root, file));
            Assert.Contains($"TRULIC2173: {message} Module.trulic(11,19)", XElement.Parse(xml).Value);
            if (tag.Length > 0) Assert.DoesNotContain("7234567", xml);
        }
    }

    [Fact]
    public void ProtectedRowAndMutationValuesStayOutOfBothReports()
    {
        Write("trulic.json", Minimum);
        Write("Module.trulic", """
            module Access
            tag Secret propagates redacts
            pure Gate(pin: @Secret Integer): Boolean
            {
              return pin > 1000001

              verify "gate" { (5) == false
                (2000001) == true }
            }
            pure Id(n: @Secret Integer): Integer
            {
              return n

              verify "secret" { (987654) == 987655 }
            }
            pure Opens(code: @Secret String): Boolean
            {
              return code == "sesame"

              verify "code" { ("sesame") == true }
              verify "never" forall (code: String) { (code) == false }
            }
            """);
        var output = Compile(1);
        Assert.Contains("a `String` literal is refused: [redacted]", output);
        Assert.DoesNotContain("sesame", output);
        foreach (var file in new[] { "cases.xml", "cases.trx" })
        {
            var xml = File.ReadAllText(Path.Combine(_root, file));
            Assert.Contains("TRULIC3017", xml);
            Assert.Contains("[redacted]", xml);
            Assert.DoesNotMatch("987654|987655|1000001|sesame", xml);
        }
    }
}
