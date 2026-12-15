using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Docs;

/// <summary>Redacts diagnostic text before it enters generated documentation so values bound to
/// <c>@Secret</c> or any <c>blocks [...]</c> tag never appear in failed-build pages or <c>docs.json</c>.</summary>
public sealed class DocDiagnosticRedaction
{
    private readonly DocTaggedFields? _taggedFields;
    private readonly Dictionary<string, List<ProtectedDecl>> _protectedByModule = new(StringComparer.Ordinal);

    private sealed record ProtectedDecl(string Name, SourceLocation Start, SourceLocation? End);

    public DocDiagnosticRedaction(IReadOnlyList<ModuleDecl> modules)
    {
        if (modules is null || modules.Count == 0)
            return;

        var bound = HirBinder.Bind(modules);
        var redacting = DocRedaction.CollectRedactingTagNames(bound);
        _taggedFields = DocTaggedFields.Of(bound, redacting);
        foreach (var module in bound)
        {
            var list = new List<ProtectedDecl>();
            foreach (var fn in module.DeclarationsOf<BoundFunctionDecl>())
            {
                if (DocRowDisclosure.RedactsResult(fn, redacting)
                    || fn.Parameters.Any(p => DocRedaction.ShouldRedact(p.Tags, redacting)))
                {
                    list.Add(new ProtectedDecl(fn.Name, fn.Location, fn.End));
                }
            }
            foreach (var record in module.DeclarationsOf<BoundRecordDecl>())
            {
                if (record.Fields.Any(f => DocRedaction.ShouldRedact(f.Tags, redacting)))
                    list.Add(new ProtectedDecl(record.Name, record.Location, record.End));
            }
            if (list.Count > 0)
                _protectedByModule[module.Name] = list;
        }
    }

    public DocBuildDiagnostic ToDocDiagnostic(
        Diagnostic diagnostic,
        string? moduleName,
        string? relativeFile)
    {
        var severity = diagnostic.Severity switch
        {
            DiagnosticSeverity.Error => DocDiagnosticSeverity.Error,
            DiagnosticSeverity.Warning => DocDiagnosticSeverity.Warning,
            _ => DocDiagnosticSeverity.Info,
        };
        var line = diagnostic.Location.Line > 0 ? diagnostic.Location.Line : (int?)null;
        var column = diagnostic.Location.Column > 0 ? diagnostic.Location.Column : (int?)null;
        var file = relativeFile?.Replace('\\', '/');

        var redactMessage = ShouldRedact(diagnostic, diagnostic.Message, moduleName);
        var message = redactMessage ? DocRedaction.Placeholder : diagnostic.Message;
        var help = diagnostic.Help is null ? null
            : (redactMessage || ShouldRedact(diagnostic, diagnostic.Help, moduleName)) ? null
            : diagnostic.Help;

        return new DocBuildDiagnostic(
            diagnostic.Code,
            severity,
            message,
            moduleName,
            file,
            line,
            column,
            help);
    }

    private bool ShouldRedact(Diagnostic diagnostic, string text, string? moduleName)
    {
        if (_taggedFields is not null && _taggedFields.Renders(text))
            return true;

        if (!CarriesValueText(diagnostic.Code))
            return false;

        if (moduleName is null || !_protectedByModule.TryGetValue(moduleName, out var protectedDecls))
            return false;

        foreach (var decl in protectedDecls)
        {
            if (Contains(decl.Start, decl.End, diagnostic.Location))
                return true;
            if (text.StartsWith(decl.Name + ":", StringComparison.Ordinal)
                || text.StartsWith("`" + decl.Name + "_", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static bool CarriesValueText(string code) =>
        code is DiagnosticCodes.UntakenOutcome
            or DiagnosticCodes.VerifyFailed
            or DiagnosticCodes.IndistinguishableMutationVariant
            or DiagnosticCodes.UnprovenLanding
            or DiagnosticCodes.SureLandingFailure
            or DiagnosticCodes.LandingSoundnessAlarm
            or DiagnosticCodes.ProofUndischarged
            or DiagnosticCodes.ToolchainDisagreement
            or DiagnosticCodes.EmptyClaimDomain;

    private static bool Contains(SourceLocation start, SourceLocation? end, SourceLocation point)
    {
        if (point.Line <= 0)
            return false;
        if (point.Line < start.Line || (point.Line == start.Line && point.Column < start.Column))
            return false;
        if (end is not { Line: > 0 } stop)
            return point.Line == start.Line;
        return point.Line < stop.Line || (point.Line == stop.Line && point.Column <= stop.Column);
    }
}
