using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// The retired turnstile pin from #979, now asserting the behaviour PR #987
/// shipped. It held the defect: <c>compile verify --logger trx</c> wrote NO
/// artifact when analysis failed, so a CI job's verify step went red and its
/// publish step then failed a second time, for a different reason, on a file
/// that was never written. The abort now writes the suite, so this class
/// asserts that instead — the same command and the same tree, turned around.
///
/// <para>The pin stays taken at the command, not at the logger: the writer
/// always worked — <see cref="TrxArtifact_IsWritten_WhenAnalysisSucceeds"/> is
/// the positive control in this class — and what the finding was about is the
/// abort path returning before the writer was reached. The abort entry's
/// shape (one <c>Unverified</c> row that counts as a failure, carrying the
/// aborting diagnostics and pointing where they point) is pinned in detail by
/// <c>CompileVerifyCommandTests</c>; this class pins the turn itself.</para>
/// </summary>
[Collection("CliConsole")]
public sealed class AuditTrxAbortPinTests : IDisposable
{
    private readonly string _dir;

    public AuditTrxAbortPinTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-trx-pin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private const string Analysable = """
        module Audit.TrxClean

        pure Double(n: Integer): Integer
          verify "twice" { (2) == 4 }
        {
          return n * 2;
        }
        """;

    /// <summary>
    /// The module names a type nothing declares, so the run aborts in
    /// analysis rather than failing a row.
    /// </summary>
    private const string AnalysisFails = """
        module Audit.TrxAbort

        pure Widen(n: Nonexistent): Integer
          verify "twice" { (2) == 4 }
        {
          return 1;
        }
        """;

    [Fact]
    public void TrxArtifact_CarriesTheFailure_WhenAnalysisFails()
    {
        File.WriteAllText(Path.Combine(_dir, "abort.trulic"), AnalysisFails);
        var loggerFile = Path.Combine(_dir, "results.trx");

        var (exit, _) = CliCommandHarness.Run<CompileVerifyCommand>(
            "verify", "--input", _dir, "--no-cache", "--logger", "trx", "--logger-file", loggerFile);

        Assert.NotEqual(0, exit);
        Assert.True(File.Exists(loggerFile), $"no TRX written to {loggerFile}");

        // The file existing is not the claim; a publisher must read a FAILING
        // suite from it. Counters and the row are asserted together, because
        // either alone passes on a suite that disagrees with itself.
        var doc = XDocument.Parse(File.ReadAllText(loggerFile));
        var ns = doc.Root!.Name.Namespace;
        var result = Assert.Single(doc.Descendants(ns + "UnitTestResult"));
        Assert.Equal("Failed", (string?)result.Attribute("outcome"));

        var counters = doc.Descendants(ns + "Counters").Single();
        Assert.Equal("1", (string?)counters.Attribute("total"));
        Assert.Equal("1", (string?)counters.Attribute("failed"));
        Assert.Equal("0", (string?)counters.Attribute("passed"));
        Assert.Equal("Failed", (string?)doc.Descendants(ns + "ResultSummary").Single().Attribute("outcome"));

        // Unverified rather than Failed: no claim was attempted, so nothing
        // was false. Both states render as TRX "Failed", so the state itself
        // reaches the artifact only through StdOut.
        var stdOut = doc.Descendants(ns + "StdOut").Single().Value;
        Assert.Contains("State: Unverified", stdOut, StringComparison.Ordinal);
        Assert.Contains("abort.trulic", stdOut, StringComparison.Ordinal);
    }

    /// <summary>
    /// The positive control: the same command, the same flags, over a tree
    /// that analyses. Without it a green pin above could mean the logger
    /// stopped writing anything at all.
    /// </summary>
    [Fact]
    public void TrxArtifact_IsWritten_WhenAnalysisSucceeds()
    {
        File.WriteAllText(Path.Combine(_dir, "clean.trulic"), Analysable);
        var loggerFile = Path.Combine(_dir, "results.trx");

        var (exit, _) = CliCommandHarness.Run<CompileVerifyCommand>(
            "verify", "--input", _dir, "--no-cache", "--logger", "trx", "--logger-file", loggerFile);

        Assert.Equal(0, exit);
        Assert.True(File.Exists(loggerFile));
    }
}
