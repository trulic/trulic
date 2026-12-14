using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Compiler.Analysis;

internal static class OptionOrdering
{
    public sealed record Judgement(BoundType? Shared, string Left, string Right, string? Reason);

    public static bool IsOption(BoundType? type, ModuleAnalysis analysis) =>
        type is not null && Payload(type, analysis) is not null;

    private static BoundType? Payload(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base is
        {
            Identity: BoundTypeIdentity.BuiltIn { Name: "Option" },
            TypeArguments: [var payload],
        }
            ? payload
            : null;
}
