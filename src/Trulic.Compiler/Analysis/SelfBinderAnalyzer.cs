using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// <c>self</c> names the host whose field <c>self.Field</c> reads, so no binder takes the name: a parameter, a
/// <c>let</c>, a lambda parameter, an arm binding or a <c>forall</c> binding named <c>self</c> is
/// <see cref="DiagnosticCodes.ReservedSelfBinder"/> at its declaration. <c>self.Field</c> then has one meaning
/// wherever it is written. A binder another rule already reports keeps that report: a parameter of a transition that
/// takes a state (<see cref="DiagnosticCodes.ReservedTransitionReceiverParameter"/>), and a source's or a fact head's
/// binder (<see cref="DiagnosticCodes.DuplicateDeclaration"/>).
/// </summary>
internal static class SelfBinderAnalyzer
{
    public const string Self = "self";

    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module)
    {
        HashSet<SourceLocation>? reported = null;
        foreach (var site in ValueNameCase.Sites(module))
        {
            if (site.Name != Self)
                continue;
            reported ??= ReportedElsewhere(module);
            if (reported.Contains(site.Location))
                continue;
            yield return new Diagnostic(
                DiagnosticCodes.ReservedSelfBinder,
                $"{Article(site.Kind)} {site.Kind} cannot be named `self`: `self` names the host, and `self.Field` reads the host's field wherever it is written",
                DiagnosticSeverity.Error,
                site.Location)
            {
                Help = $"rename the {site.Kind}",
            };
        }
    }

    private static string Article(string kind) => "aeiou".Contains(kind[0]) ? "An" : "A";

    private static HashSet<SourceLocation> ReportedElsewhere(ModuleDecl module)
    {
        var reported = new HashSet<SourceLocation>();
        foreach (var block in module.Declarations.Select(TransitionOwnership.BlockOf).OfType<TransitionsBlock>())
        {
            foreach (var entry in block.Entries)
            {
                if (TransitionSurface.EntryArguments(entry, block.Capabilities)
                    .Any(argument => argument.Kind == TransitionSurface.EntryArgumentKind.State))
                    foreach (var parameter in entry.Params)
                        reported.Add(parameter.Location);
            }
            foreach (var entry in block.Entries.Concat(block.Handles.SelectMany(group => group.Facts)))
            {
                foreach (var binder in TransitionPatterns.Binders(entry.HeadPattern))
                    reported.Add(binder.Location);
                foreach (var arrow in entry.Arrows)
                    foreach (var binder in TransitionPatterns.AllSourceBinders(arrow))
                        reported.Add(binder.Location);
            }
        }
        return reported;
    }
}
