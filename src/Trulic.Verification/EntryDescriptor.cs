namespace Trulic.Verification;

public enum EntryKind
{
    Verify,

    Forall,

    ModuleVc,

    DeadOutcomes,
}

public sealed record EntryDescriptor(
    string Name,
    string SourceFile,
    int Line,
    int Column,
    string TargetFunction,
    EntryKind Kind,
    VcTier Tier,
    ulong LogicHash,
    ModuleVcClaim Claim = ModuleVcClaim.None);
