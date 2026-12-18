namespace Trulic.Verification;

internal enum BuildProblemKind { Failure, Error, Excluded, Aborted }

/// <summary>A CI result that cannot supply evidence for a Trulic declaration.</summary>
internal sealed record BuildProblem(
    string Name, string File, int Line, int Column, string Message, BuildProblemKind Kind = BuildProblemKind.Failure)
{
    internal string Location => Line > 0 ? $"{File}({Line},{Column})" : File;
}
