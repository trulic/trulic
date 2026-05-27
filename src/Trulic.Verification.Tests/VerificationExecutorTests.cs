using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Tests for the in-process executor (#264). Skipped placeholders pin
/// the substrate that subsequent commits in this PR fill in:
/// <list type="bullet">
///   <item>Roslyn host loads emitted manifest assembly</item>
///   <item>Executor walks <c>__TrulicVerificationManifest.VerifyEntries</c></item>
///   <item>Each entry's <c>Run</c> delegate receives an <c>IVerificationRunContext</c></item>
///   <item>Four-state result is collected per entry</item>
///   <item>Trace hashes (#42) are collected from <c>RecordBranch</c> calls</item>
/// </list>
/// </summary>
public class VerificationExecutorTests
{
    [Fact(Skip = "Requires #264: Roslyn host loader for emitted manifest")]
    public void Executor_Loads_Manifest_From_Emitted_Assembly()
    {
        // Pending: compile a fixture .trulic file → emit C# → compile with Roslyn
        // → load assembly → invoke executor → assert it discovers the manifest's
        // VerifyEntries array.
    }

    [Fact(Skip = "Requires #264: in-process Run delegate invocation")]
    public void Executor_Invokes_Run_Delegate_With_RunContext()
    {
        // Pending: assert that each VerifyEntry.Run is called once with an
        // IVerificationRunContext whose Now/CauseId/Seed match CapabilityDefaults.
    }

    [Fact(Skip = "Requires #264+#42: trace hash collection per entry")]
    public void Executor_Collects_Trace_Hashes_Per_Entry()
    {
        // Pending: assert that calls to ctx.RecordBranch(branchId, outcomeId)
        // during a Run invocation are accumulated into a single ulong trace
        // hash (xxHash64) attached to the resulting VerificationResult.
    }
}
