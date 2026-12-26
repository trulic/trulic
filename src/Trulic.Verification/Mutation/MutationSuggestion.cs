using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Mutation;

internal static class MutationSuggestion
{
    /// <summary>The draft of <paramref name="row"/>, which tells a surviving variant of <paramref name="target"/> apart,
    /// or null when the row has no draft or the target takes no row of its own.</summary>
    public static SuggestedVerifyRow? For(string target, MutationSubjectKind kind, string row)
    {
        var name = target[(target.LastIndexOf('.') + 1)..];
        return RowDraft.Of(row) is not { } draft ? null : kind switch
        {
            MutationSubjectKind.Function => new SuggestedVerifyRow(name, draft),
            MutationSubjectKind.TypeAlias => new SuggestedVerifyRow("check:" + name, draft),
            _ => null,
        };
    }
}
