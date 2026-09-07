using System;
using System.IO;
using Trulic.Cli.Commands;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Turnstile pin for #979: <c>compile verify --logger trx</c> writes NO
/// artifact when analysis fails. The run exits non-zero, so a CI job's verify
/// step goes red — and then its publish step fails a second time, for a
/// different reason, on a file that was never written. The audit records this
/// and the remediation plan's Phase 0 item 4 is the fix.
///
/// <para>Retire it there: assert the artifact EXISTS and carries the analysis
/// failure as a failed suite, so a CI publisher sees a red suite instead of
/// no suite. PR #987 carries that change.</para>
///
/// <para>The pin is taken at the command, not at the logger: the writer works
/// — <see cref="TrxArtifact_IsWritten_WhenAnalysisSucceeds"/> is the positive
/// control in this class — and what the finding is about is the abort path
/// returning before the writer is reached.</para>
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
    public void TrxArtifact_IsNotWritten_WhenAnalysisFails()
    {
        File.WriteAllText(Path.Combine(_dir, "abort.trulic"), AnalysisFails);
        var loggerFile = Path.Combine(_dir, "results.trx");

        var (exit, _) = CliCommandHarness.Run<CompileVerifyCommand>(
            "verify", "--input", _dir, "--no-cache", "--logger", "trx", "--logger-file", loggerFile);

        Assert.NotEqual(0, exit);
        Assert.False(File.Exists(loggerFile));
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
