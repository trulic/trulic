using Trulic.Compiler.Docs;

namespace Trulic.Verification.Smt;

internal sealed record ProofExportClaim(
    string ModuleName,
    string FunctionName,
    string ProofName,
    ulong ClaimKey,
    int Line,
    int Column,
    ClaimResult Outcome,
    PrimaryProofQuery? Query);

internal sealed record PrimaryProofQuery(string SmtQuery, QueryAssumptions Assumptions);

internal sealed record QueryAssumptions(IReadOnlyList<string> Global, IReadOnlyList<RowAssumptions> Rows);

internal sealed record RowAssumptions(int Line, int Column, IReadOnlyList<string> Digests);
