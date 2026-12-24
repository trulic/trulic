using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Syntax.Views;
using Policy = Trulic.Lsp.MutationFeedbackPolicy;

namespace Trulic.Lsp.Verification;

internal sealed record ActionableCodeLens(
    int Line,
    int Column,
    string Title,
    string Command,
    object[] Arguments);

/// <summary>Produces concise CodeLenses above functions when live/build mutation has surviving variants
/// or active checking, or when exploration has confirmed failures, available drafts, or a possible local defect.
/// Clean declarations with zero survivors and no exploration findings produce no extra lens.</summary>
internal static class MutationAndExplorationCodeLensProvider
{
    public const string ExploreRuleCommand = "trulic.exploreRule";

    public static IReadOnlyList<ActionableCodeLens> GetCodeLenses(
        TrulicWorkspace workspace,
        string uri,
        ModuleSyntax syntax,
        string moduleName,
        VerificationStateStore? states,
        LiveMutationCoordinator? liveMutation)
    {
        var lenses = new List<ActionableCodeLens>();
        var buildExploration = ExplorationStatus.Build(workspace, uri);

        foreach (var fn in syntax.Declarations.OfType<FunctionDeclarationSyntax>())
        {
            if (fn.Name is not { Length: > 0 } name || fn.Body is null)
                continue;

            var target = moduleName + "." + name;
            var measured = MutationStatus.Find(workspace, moduleName, name, MutationSubjectKind.Function);
            var live = liveMutation?.GetLiveEvidence(workspace, moduleName, name, states, MutationSubjectKind.Function);
            if (measured is { Current: true }
                && (live?.State is Policy.LiveEvidenceState.Variants.UnavailableNoRoot
                    or Policy.LiveEvidenceState.Variants.UnavailableFolderModuleNames
                    or Policy.LiveEvidenceState.Variants.UnavailableClosureErrors
                    or Policy.LiveEvidenceState.Variants.UnavailableOwnRowsFailed
                    || liveMutation?.IsBuildResultSuperseded(workspace, moduleName, name) == true))
            {
                measured = measured with { Current = false };
            }

            if (MutationLensTitle(measured, live) is { } mutationTitle)
            {
                lenses.Add(new ActionableCodeLens(
                    fn.Location.Line,
                    fn.Location.Column,
                    mutationTitle,
                    "trulic.showObligationDetails",
                    [target]));
            }

            if (ExplorationLensTitle(buildExploration?.Report, target, live?.Exploration) is { } explorationTitle)
            {
                var (lspLine, lspChar) = LspPositionConverter.ToLsp(fn.Location.Line, fn.Location.Column);
                lenses.Add(new ActionableCodeLens(
                    fn.Location.Line,
                    fn.Location.Column,
                    explorationTitle,
                    ExploreRuleCommand,
                    [uri, lspLine, lspChar]));
            }
        }

        return lenses;
    }

    private static string? MutationLensTitle(MutationStatus.Measured? measured, LiveMutationSnapshot? live)
    {
        if (measured is { Current: true, Verdicts.Survivors: > 0 } build)
            return $"mutation: {build.Verdicts.Survivors} survived";
        if (live?.State is Policy.LiveEvidenceState.Variants.Checking)
            return "mutation: checking…";
        if (live is { State: Policy.LiveEvidenceState.Variants.Current, Counts.Survivors: > 0 })
            return $"mutation: {live.Counts.Survivors} not told apart by rows";
        return null;
    }

    private static string? ExplorationLensTitle(
        Trulic.Verification.Smt.ExplorationFeedback.Report? report,
        string target,
        string? localExploration)
    {
        if (report is not null)
        {
            var failed = report.Questions.Count(q => q.Target == target && q.Failed);
            var drafts = report.Drafts.Count(d => d.Target == target);
            if (failed > 0 && drafts > 0)
                return $"exploration: {failed} failed · {drafts} draft(s)";
            if (failed > 0)
                return failed == 1 ? "exploration: 1 confirmed failure" : $"exploration: {failed} confirmed failures";
            if (drafts > 0)
                return drafts == 1 ? "exploration: 1 draft available" : $"exploration: {drafts} drafts available";
        }
        if (localExploration is not null && localExploration.Contains("possible ", StringComparison.Ordinal))
            return "exploration: possible defect (confirm with build)";
        return null;
    }
}
