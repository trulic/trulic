using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax.Parsing;

namespace Trulic.Compiler.Analysis;

public static class IntrinsicReceiverAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => module is null
            ? []
            : Analyze(module, ModuleAnalysis.Build(module, allModules ?? [module]));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        foreach (var entry in IntrinsicReceivers.Collect(module, analysis))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.IntrinsicMemberReceiver,
                Message(entry.Value),
                DiagnosticSeverity.Error,
                entry.Key.Location));
        }
        return diagnostics;
    }

    private static string Message(IntrinsicReceivers.Refusal refusal)
    {
        // A map's entry has no spelling (§3.12), so it is described in words.
        var entry = MapEntry.DescribeName(refusal.Declared, '\'');
        var subject = entry
            ?? (string.Equals(refusal.Declared, refusal.Receiver, StringComparison.Ordinal)
                ? $"'{refusal.Receiver}'"
                : $"'{refusal.Declared}', an alias over '{refusal.Receiver}'");
        var carried = IntrinsicReceivers.MembersOf(refusal.Receiver);
        if (carried.Count == 0)
        {
            return $"'{refusal.Member}' is not a member of {subject}. "
                + (entry is null ? $"'{refusal.Receiver}'" : "An entry")
                + " carries no intrinsic member; every value carries 'Text'.";
        }

        var suggestion = Suggestion(refusal.Member, carried);
        var migration = IntrinsicReceivers.MigrationFor(refusal.Receiver, refusal.Member);
        return $"'{refusal.Member}' is not a member of {subject}. "
            + $"'{refusal.Receiver}' carries {Carried(carried)}."
            + (migration is not null ? $" {migration}"
                : suggestion is null ? "" : $" Did you mean '{suggestion}'?");
    }

    private const int NamedCarriers = 6;

    private static string Carried(IReadOnlyList<string> carried) =>
        carried.Count <= NamedCarriers
            ? string.Join(", ", carried)
            : string.Join(", ", carried.Take(NamedCarriers))
                + $" and {carried.Count - NamedCarriers} more (the reference lists them)";

    private static string? Suggestion(string written, IReadOnlyList<string> carried) =>
        Suggestions.ClosestKeyword(written, [.. carried])
        ?? carried.FirstOrDefault(name => SharesAStem(written, name));

    private static bool SharesAStem(string written, string carried) =>
        written.Length != carried.Length
        && (written.Length > carried.Length
            ? written.StartsWith(carried, StringComparison.Ordinal)
            : carried.StartsWith(written, StringComparison.Ordinal));
}
