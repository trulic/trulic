using System.Collections.Generic;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// Pins <see cref="VerificationStateStore.RetainForFile"/> reconciliation.
/// Since #311 enumerates module VCs as descriptors, RetainForFile prunes
/// module-VC rows exactly like verify / proof / conjecture rows — the old
/// <c>Claim != None</c> exemption is gone — so a deleted VC subject stops
/// republishing its stale last result on the next edit.
/// </summary>
public class VerificationStateStoreTests
{
    private static VerificationResult Row(string entryName, ModuleVcClaim claim) =>
        new(
            EntryName: entryName,
            SourceFile: "a.trulic",
            Line: 1,
            Column: 1,
            State: VerificationState.Verified,
            TargetFunction: "M.A",
            Claim: claim);

    [Fact]
    public void RetainForFile_PrunesModuleVcRow_WhenSubjectGone()
    {
        var store = new VerificationStateStore();
        store.Update(Row("vc.reject.F.Bad", ModuleVcClaim.RejectionCompleteness));
        store.Update(Row("F_ok", ModuleVcClaim.None));

        // The VC's subject was deleted this edit: only the verify row stays live.
        var removed = store.RetainForFile("a.trulic", new HashSet<string> { "F_ok" });

        Assert.True(removed);
        Assert.Null(store.TryGet("a.trulic", "vc.reject.F.Bad"));
        Assert.NotNull(store.TryGet("a.trulic", "F_ok"));
    }

    [Fact]
    public void RetainForFile_KeepsModuleVcRow_WhileSubjectLive()
    {
        var store = new VerificationStateStore();
        store.Update(Row("vc.reject.F.Bad", ModuleVcClaim.RejectionCompleteness));

        // The VC descriptor is still enumerated, so its name is in the live set.
        var removed = store.RetainForFile("a.trulic", new HashSet<string> { "vc.reject.F.Bad" });

        Assert.False(removed);
        Assert.NotNull(store.TryGet("a.trulic", "vc.reject.F.Bad"));
    }
}
