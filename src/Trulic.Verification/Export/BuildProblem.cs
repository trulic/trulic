using Trulic.Verification.VerificationPolicy;

namespace Trulic.Verification;

/// <summary>A CI result that cannot supply evidence for a Trulic declaration.</summary>
internal sealed record BuildProblem(
    string Name, string File, int Line, int Column, string Message, BuildProblemKind Kind)
{
    internal ReportOutcome Outcome { get; } = Kind.BuildOutcome();
    internal string Location => Line > 0 ? $"{File}({Line},{Column})" : File;
}
