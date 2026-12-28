using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Verification.Fixes;

/// <summary>An edit that answers a diagnostic.</summary>
/// <param name="Automatic"><c>trulic compile fix</c> makes this fix. An author chooses any other one: it leaves a blank
/// to fill, takes away something the author wrote, or is one of several answers.</param>
internal sealed record DiagnosticFix(string Title, bool Automatic, IReadOnlyList<FixEdit> Edits)
{
    /// <summary>The editor may apply the fix without a choice.</summary>
    public bool Preferred { get; init; } = Automatic;

    public bool Equals(DiagnosticFix? other) =>
        other is not null && Title == other.Title && Automatic == other.Automatic && Edits.SequenceEqual(other.Edits);

    public override int GetHashCode() => HashCode.Combine(Title, Automatic, Edits.Count);
}

/// <param name="Module">The index in <see cref="FixScope.Modules"/> of the module whose text changes.</param>
internal readonly record struct FixEdit(int Module, TextChange Change);

/// <param name="Hir">The typed module, or null when no analysis bound it.</param>
/// <param name="Diagnostics">What the analysis reports in the module.</param>
internal sealed record FixModule(SourceModule Source, BoundModule? Hir, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>The modules of one analysis, in its order.</summary>
internal sealed record FixScope(IReadOnlyList<FixModule> Modules, TrulicProjectConfig? Config)
{
    /// <summary>The project of each module by name, or null when one project holds them all.</summary>
    public IReadOnlyDictionary<string, ProjectBoundaries.Project>? ProjectOf { get; init; }

    public Func<Diagnostic, DeadOutcomeRule.Finding?> DeadOutcomeOf { get; init; } = static _ => null;

    private IReadOnlyList<IReadOnlyList<MissingImport>>? _addedImports;

    /// <summary>Whether <c>trulic compile fix</c> adds the import. Of two imports that would close a cycle together, it
    /// adds the first.</summary>
    public bool Adds(int module, MissingImport import)
    {
        if (Modules.Any(m => m.Hir is null))
            return true;
        _addedImports ??= MissingImportRewriter.Added([.. Modules.Select(m => m.Hir!)], ProjectOf,
            [.. Modules.Select(m => (IReadOnlyList<MissingImport>)[.. m.Diagnostics.Select(d => d.MissingImport).OfType<MissingImport>()])]);
        return _addedImports[module].Contains(import);
    }
}

/// <summary>The one source of the fixes for a diagnostic. The language server offers them and
/// <c>trulic compile --report diagnostics</c> writes them.</summary>
internal static partial class DiagnosticFixes
{
    /// <summary>The fixes for <paramref name="diagnostic"/>, which the module at <paramref name="module"/> raises.</summary>
    public static IReadOnlyList<DiagnosticFix> For(FixScope scope, int module, Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(diagnostic);
        var place = new Place(scope, module, diagnostic);
        IEnumerable<DiagnosticFix?> byCode = diagnostic.Code switch
        {
            DiagnosticCodes.SameTypedRowInputsShouldBeLabelled => [RowLabels(place)],
            DiagnosticCodes.ForallParameterNotBound => [ForallBinding(place)],
            DiagnosticCodes.PascalCaseValueName => [ValueName(place)],
            DiagnosticCodes.MemberSpelling => [MemberSpelling(place)],
            DiagnosticCodes.ForeignUnionVariantPattern or DiagnosticCodes.QualifiedPatternOverNonUnion => [RejectionMatch(place)],
            DiagnosticCodes.UnreachableOutcome => [DeadOutcome(place)],
            DiagnosticCodes.UntakenOutcome or DiagnosticCodes.IndistinguishableMutationVariant => [SuggestedRow(place)],
            DiagnosticCodes.NonExhaustiveVariantMatch => [MissingCases(place)],
            DiagnosticCodes.MissingHappyPathVerification or DiagnosticCodes.MissingRejectionVerification => [BlankRow(place)],
            DiagnosticCodes.NonExhaustiveProjection => [MissingFact(place)],
            DiagnosticCodes.UnprovenLanding => Landing(place),
            _ => [],
        };
        return [.. byCode.Prepend(MissingImport(place)).Prepend(Written(place)).OfType<DiagnosticFix>().Where(fix => fix.Edits.Count > 0)];
    }

    private readonly record struct Place(FixScope Scope, int Module, Diagnostic Diagnostic)
    {
        public FixModule Own => Scope.Modules[Module];

        public SyntaxTree Tree => Own.Source.Tree;

        public BoundModule? Hir => Own.Hir;

        public ModuleSyntax? Syntax => ModuleSyntax.Of(Tree);

        public DiagnosticFix Fix(string title, bool automatic, params IEnumerable<TextChange> changes)
        {
            var module = Module;
            return new DiagnosticFix(title, automatic, [.. changes.Select(change => new FixEdit(module, change))]);
        }
    }

    /// <summary>The fix that the diagnostic carries. A fix that removes a rejection keeps the commas and the comments of
    /// its clause.</summary>
    private static DiagnosticFix? Written(Place place)
    {
        if (place.Diagnostic.Fix is not { } fix)
            return null;
        var code = place.Diagnostic.Code;
        var rejection = code is DiagnosticCodes.DeadContractMember or DiagnosticCodes.UnknownVariantPattern;
        var automatic = !fix.OptIn && code is DiagnosticCodes.DeclaredMethodCall or DiagnosticCodes.VariantsHolderSpelling
            or DiagnosticCodes.UndefinedSymbol or DiagnosticCodes.UndefinedType or DiagnosticCodes.UnusedImport
            or DiagnosticCodes.VerificationBeforeBody or DiagnosticCodes.RowLeadingSubject or DiagnosticCodes.RetiredIsComparison
            or DiagnosticCodes.RetiredTableKeyword or DiagnosticCodes.MissingCapabilityLabel
            or DiagnosticCodes.CapabilityLabelCaseMismatch or DiagnosticCodes.FileNotFormatted;
        return place.Fix(fix.Title, automatic, rejection ? RejectionEdits(fix, place.Tree) : Changes(fix, place.Tree)) with
        {
            Preferred = !rejection && !fix.OptIn,
        };
    }

    private static DiagnosticFix? MissingImport(Place place)
    {
        if (place.Diagnostic.MissingImport is not { } import)
            return null;
        var modules = place.Scope.Modules.Select(m => m.Hir).OfType<BoundModule>().ToList();
        if (!MissingImportRewriter.Allows(modules, place.Scope.ProjectOf, place.Hir?.Name ?? place.Own.Source.Name, import))
            return null;
        var insertions = MissingImportRewriter.Plan(place.Tree, [import]);
        if (insertions.Count == 0)
            return null;
        var joinsAList = !insertions[0].NewText.Contains("import ", StringComparison.Ordinal);
        return place.Fix(
            joinsAList ? $"Add `{import.Name}` to the import of `{import.Module}`" : $"Add `import {import.Module} {{ {import.Name} }}`",
            automatic: place.Scope.Adds(place.Module, import), insertions);
    }

    private static DiagnosticFix? RowLabels(Place place)
    {
        var tree = place.Tree;
        foreach (var function in place.Hir?.DeclarationsOf<BoundFunctionDecl>() ?? [])
            foreach (var row in function.Verify.SelectMany(block => block.Rows).Concat(function.Forall.SelectMany(block => block.Rows)))
            {
                var labels = VerifyRowLabelFixPlan.Suffix(row, place.Diagnostic.Location)
                    .Select(edit => (edit.Label, Input: tree.FindToken(edit.Location)))
                    .Where(edit => edit.Input is not null)
                    .Select(edit => TextChange.Insert(edit.Input!.Span.Start, edit.Label + ": "))
                    .ToList();
                if (labels.Count > 0)
                    return place.Fix("Label this verify-row input and its suffix", automatic: true, labels);
            }
        return null;
    }

    private static DiagnosticFix? ForallBinding(Place place)
    {
        var at = place.Diagnostic.Location;
        return ForallBindingRewriter.Plans(place.Tree, place.Own.Diagnostics)
                .FirstOrDefault(plan => plan.ReadLocations.Contains(at)) is not { } plan
            ? null
            : place.Fix(
                plan.Names.Count == 1 ? $"Add '{plan.Names[0]}' to the forall bindings" : "Add missing parameters to the forall bindings",
                automatic: true, plan.Change);
    }

    private static DiagnosticFix? ValueName(Place place)
    {
        var modules = place.Scope.Modules;
        if (modules.Any(m => m.Hir is null))
            return null;
        var at = place.Diagnostic.Location;
        return ValueNameCaseRewriter.Renamings([.. modules.Select(m => m.Hir!)], place.Module)
                .FirstOrDefault(renaming => renaming.Declared.Contains(at)) is not { } found
            ? null
            : new DiagnosticFix($"Rename '{found.From}' to '{found.To}'", Automatic: true,
                [.. modules.SelectMany((m, i) => ValueNameCaseRewriter.Changes(found, i, m.Source.Tree).Select(change => new FixEdit(i, change)))]);
    }

    private static DiagnosticFix? MemberSpelling(Place place) =>
        MemberSpellingRewriter.Plan(place.Tree, place.Diagnostic) is { } change
            ? place.Fix($"Write `{change.NewText}`", automatic: true, change)
            : null;

    private static DiagnosticFix? RejectionMatch(Place place)
    {
        var at = place.Diagnostic.Location;
        return place.Hir is { } hir
            && LetMatchRejectionRewriter.Plans(place.Tree, hir).FirstOrDefault(plan => plan.Arms.Contains(at)) is { } plan
                ? place.Fix("Match the call itself, so its rejections are cases", automatic: true, plan.Changes)
                : null;
    }

    private static DiagnosticFix? DeadOutcome(Place place)
    {
        if (!DeadOutcomeRemoval.Removes(place.Scope.Config)
            || place.Scope.DeadOutcomeOf(place.Diagnostic) is not { } finding
            || DeadOutcomeRemoval.Plan(place.Tree, finding.Key, finding.IsTransitionOwner) is not { } removal)
            return null;
        var source = place.Own.Source.Text;
        var others = place.Scope.Modules.Where((_, i) => i != place.Module).Select(m => m.Source.Module).ToList();
        if (!DeadOutcomeRemoval.KeepsAnalysis(source, DeadOutcomeRemoval.Apply(source, removal), others, place.Scope.Config))
            return null;
        var start = place.Tree.GetOffset(removal.Start);
        var what = Regex.Match(place.Diagnostic.Message, @"^[^:]+: (.+?) is unreachable");
        return place.Fix(what.Success ? $"Remove {what.Groups[1].Value}" : "Remove the dead outcome", automatic: true,
            new TextChange(new SourceSpan(start, place.Tree.GetOffset(removal.End) - start), removal.Text));
    }

    /// <summary>The row that the diagnostic suggests. <c>trulic compile fix</c> adds one for an untaken outcome. A
    /// surviving variant's row states what the code does, which the author must first judge.</summary>
    private static DiagnosticFix? SuggestedRow(Place place)
    {
        if (place.Diagnostic.SuggestedRow is not var (name, row))
            return null;
        var untaken = place.Diagnostic.Code == DiagnosticCodes.UntakenOutcome;
        var function = place.Syntax?.Declarations.OfType<FunctionDeclarationSyntax>().FirstOrDefault(f => f.Name == name);
        var change = !untaken && function is not null
            ? VerifyRowInsertion.For(place.Tree, function, row)
            : SuggestedRowEdit(place.Tree, place.Own.Source.Module, name, row, place.Scope.Config?.Formatting);
        return change is { } insertion
            ? place.Fix($"Add verify row `{row}` to {CheckOwners.DeclarationTarget(name)}, then state the result", untaken, insertion)
            : null;
    }

    /// <summary>Adds the cases a <c>match</c> does not cover after its last arm, in the order the union declares
    /// them, each with the blank for its result. The arms already written, and their guards, stay as they are.</summary>
    private static DiagnosticFix? MissingCases(Place place)
    {
        if (place.Hir is not { } module)
            return null;
        var analysis = module.Analysis;
        var lineBreak = place.Tree.Lines.LineBreak;
        var found = place.Diagnostic.Location;
        var match = module.AllNodes().OfType<BoundMatch>().FirstOrDefault(candidate =>
            SyntaxView.Of(candidate.Syntax) is MatchExpressionSyntax { Location: var at } && at.Line == found.Line && at.Column == found.Column);
        if (match is null || SyntaxView.Of(match.Syntax) is not MatchExpressionSyntax written
            || HirBinder.Unwrap(match.Subject).Type is not { } subject
            || analysis.VariantDomainOf(subject, analysis.VariantInjectionScope()) is not { } domain
            || written.Node.LastToken() is not { Kind: TokenKind.RBrace } close
            || !SyntaxEdits.StartsLine(close) || !SyntaxEdits.EndsLine(close))
            return null;
        var covered = MatchArmSubsumption.CoveredVariants(written, payloadOf: null, analysis)
            .Select(domain.CaseName).ToHashSet(StringComparer.Ordinal);
        var missing = domain.EffectiveVariants.Where(variant => !covered.Contains(variant.Name)).ToList();
        if (missing.Count == 0)
            return null;
        var indent = written.Arms.Count > 0 ? SyntaxEdits.Indentation(written.Arms[^1].Node) : SyntaxEdits.Indentation(close) + "  ";
        // ADR-0013: a case with one payload field is matched by position, and one with more names each field.
        var arms = missing.Select(variant =>
            (domain.TypeCaseOf(variant.Name) is not null ? variant.Name : domain.PayloadOf(variant.Name) switch
            {
                { Count: 1 } => $"{variant.Name}(_)",
                { Count: > 1 } fields => $"{variant.Name} {{ {string.Join(", ", fields.Select(field => $"{field.Name}: _"))} }}",
                _ => variant.Name,
            }) + $" => {TrulicIdentifier.RowBlank}");
        var names = string.Join(", ", missing.Select(variant => $"`{variant.Name}`"));
        return place.Fix(
            missing.Count == 1 ? $"Add the missing case {names}, then state its result" : $"Add the missing cases {names}, then state their results",
            automatic: false,
            SyntaxEdits.InsertLineBefore(close, string.Join(lineBreak + indent, arms), indent)!.Value);
    }

    /// <summary>A row for a function with no happy-path row (TRULIC3001) or no row for a rejection it raises
    /// (TRULIC3002). The row names each parameter and declared capability and leaves every value blank: the
    /// contract names the rejection, but only the author knows an input that should meet it.</summary>
    private static DiagnosticFix? BlankRow(Place place)
    {
        string? kind = null;
        if (place.Diagnostic.Code == DiagnosticCodes.MissingRejectionVerification)
        {
            // The message spells the kind as a row's `rejects` names it.
            if (MissingRejection.Match(place.Diagnostic.Message) is not { Success: true } found)
                return null;
            kind = found.Groups[1].Value;
        }
        var at = place.Diagnostic.Location;
        if (place.Syntax?.Declarations.OfType<FunctionDeclarationSyntax>()
                .FirstOrDefault(f => f.Location.Line == at.Line && f.Location.Column == at.Column) is not { Name: { } name } function
            || function.Params.Any(p => p.Name is null))
            return null;
        var blank = TrulicIdentifier.RowBlank;
        var inputs = function.Params.Select(p => p.Name!).Concat(function.Capabilities).Select(label => $"{label}: {blank}");
        var row = $"({string.Join(", ", inputs)}) " + (kind is null ? $"== {blank}" : $"rejects {kind}");
        if (VerifyRowInsertion.For(place.Tree, function, row, name) is not { } edit)
            return null;
        var title = (function.VerifyBlocks.Count == 0 ? $"Add a verify block to {name} with the row `{row}`" : $"Add verify row `{row}` to {name}")
            + (kind is null ? ", then state its inputs and result" : ", then state its inputs");
        return place.Fix(title, automatic: false, edit);
    }

    private static readonly Regex MissingRejection =
        new("^Rejection '([^']+)' is used in function '[^']+' but has no verification$", RegexOptions.CultureInvariant);

    private static DiagnosticFix? MissingFact(Place place)
    {
        if (Regex.Match(place.Diagnostic.Message, @"does not handle fact '([^']+)' of '") is not { Success: true } named)
            return null;
        var variant = named.Groups[1].Value;
        var at = place.Diagnostic.Location;
        var found = (place.Syntax?.Declarations ?? [])
            .Select(declaration => declaration switch
            {
                RecordDeclarationSyntax record => record.Transitions,
                UnionDeclarationSyntax union => union.Transitions,
                _ => null,
            })
            .OfType<TransitionsBlockSyntax>()
            .SelectMany(block => block.Handles.Select(group => (Block: block, Group: group)))
            .FirstOrDefault(x => x.Group.Union is { } union && union.Location.Line == at.Line && union.Location.Column == at.Column);
        if (found.Group?.Union?.Name is not { } unionName || found.Block.Entries.Any(e => e.Name == variant))
            return null;
        // The group's `}` stands alone on its line, and the new fact goes on the line before it.
        var groupNode = found.Group.Node;
        if (groupNode.LastToken() is not { Kind: TokenKind.RBrace } close
            || !SyntaxEdits.StartsLine(close) || !SyntaxEdits.EndsLine(close))
            return null;
        var lastFact = groupNode.ChildNodes(SyntaxKind.Fact).LastOrDefault();
        var indent = lastFact is not null ? SyntaxEdits.Indentation(lastFact) : SyntaxEdits.Indentation(close) + "  ";
        var text = $"{variant}: _ => unchanged";
        var symbols = place.Hir is { } hir ? SymbolTable.ForModule(hir.Syntax, hir.Analysis.ModuleLookup) : null;
        var member = TransitionFacts.IsTypeCase(symbols?.ResolveType(unionName), variant)
            ? $"`{variant}` of `{unionName}`" : $"`{unionName}.{variant}`";
        return place.Fix($"Take {member} in every state it is not taken: `{text}`", automatic: false,
            SyntaxEdits.InsertLineBefore(close, text, indent)!.Value);
    }

    private static IEnumerable<DiagnosticFix?> Landing(Place place)
    {
        var message = place.Diagnostic.Message;
        if (LandingQuickFixes.Read(message) is not { } reading)
            yield break;
        var (line, column) = (place.Diagnostic.Location.Line, place.Diagnostic.Location.Column);
        var function = place.Syntax?.Declarations.OfType<FunctionDeclarationSyntax>()
            .FirstOrDefault(f => f.Body is { } body && body.Statements.Any(statement => HoldsNodeAt(statement.Node, line, column)));
        if (function is not null && $"{message}\n{place.Diagnostic.Help}".Contains("declare the rejection", StringComparison.Ordinal)
            && LandingQuickFixes.DeclareRejection(place.Tree, function, reading) is { } declared)
            yield return place.Fix(declared.Title, automatic: false, declared.Edits);
        if (LandingQuickFixes.WrapInMatch(place.Tree, place.Own.Source, line, column, reading, place.Hir) is { } wrapped)
            yield return place.Fix(wrapped.Title, automatic: false, wrapped.Edits);
    }

    /// <summary>Whether a construct inside <paramref name="root"/> starts at the position, as the Ast starts it.</summary>
    private static bool HoldsNodeAt(SyntaxNode root, int line, int column) =>
        root.DescendantNodesAndSelf().Any(node =>
            SyntaxView.Of(node) is { Location: var start } && start.Line == line && start.Column == column);
}
