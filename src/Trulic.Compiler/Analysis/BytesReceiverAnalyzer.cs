using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class BytesReceiverAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
        => Analyze(module, ModuleAnalysis.Build(module, allModules));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (analysis is null) throw new System.ArgumentNullException(nameof(analysis));

        var diagnostics = new List<Diagnostic>();
        foreach (var entry in BytesMembers.Collect(module, analysis))
        {
            if (!entry.Value.Refused) continue;
            if (entry.Value.Member is { Arity: 0 } value && IntrinsicMemberCalls.ZeroArgument(value.Name)) continue;
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.BytesMemberReceiver,
                Message(entry.Value),
                DiagnosticSeverity.Error,
                entry.Key.Location));
        }
        return diagnostics;
    }

    private static string Message(BytesMembers.Found site) =>
        site.Member is { } member
            ? $"'{member.Name}' on a 'Bytes' takes {Arguments(member.Arity)}; "
                + $"this spelling passes {Arguments(site.Arguments)}."
            : $"'{site.Name}' is not a member of 'Bytes'. A byte string is a binary value, "
                + $"not a sequence to work through; it carries {Members()}.";

    private static string Arguments(int count) =>
        count == 1 ? "1 argument" : $"{count} arguments";

    private static string Members() =>
        string.Join(", ", BytesMembers.Names.OrderBy(n => n, System.StringComparer.Ordinal));
}
