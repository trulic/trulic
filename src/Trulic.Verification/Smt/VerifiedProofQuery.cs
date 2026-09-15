namespace Trulic.Verification.Smt;

internal sealed record VerifiedProofQuery(
    string ModuleName,
    string FunctionName,
    string ProofName,
    ulong ClaimKey,
    string SmtQuery);
