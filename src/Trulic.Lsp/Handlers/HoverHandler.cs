using System.Text;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Lsp.Refactoring;
using Trulic.Lsp.Verification;
using Trulic.Runtime.Verification;
using Trulic.Verification;

namespace Trulic.Lsp.Handlers;

/// <summary>Result of a hover request — Markdown-formatted info.</summary>
public record HoverResult(string Markdown);

/// <summary>
/// Produces hover documentation for the symbol at a given position: the
/// signature, the <c>///</c> summary, and for a declaration with claims or
/// measured mutants one status line from the live verification results and
/// mutation evidence (build result or live rows-only check, #922, #1463).
/// The module header shows the module's rationale; any other expression, its
/// inferred type.
/// </summary>
public static class HoverProvider
{
    public static HoverResult? GetHover(
        TrulicWorkspace workspace, string uri, int line, int column, VerificationStateStore? states = null) =>
        GetHover(workspace, uri, line, column, states, liveMutation: null);

    internal static HoverResult? GetHover(
        TrulicWorkspace workspace,
        string uri,
        int line,
        int column,
        VerificationStateStore? states,
        LiveMutationCoordinator? liveMutation)
    {
        var module = workspace.GetDocumentModule(uri);
        if (module is not null && IsOnModuleName(workspace, uri, module, line, column))
            return new HoverResult(FormatModule(module).ReplaceLineEndings("\n"));
        if (TemporalCallHover(workspace, uri, line, column) is { } timeCall)
            return timeCall;

        // A name that declares nothing here is an expression: its hover is
        // the type the typing pass gives it (#1241, D5).
        var result = SymbolFinder.FindSymbolAtPosition(workspace, uri, line, column);
        if (result is null)
            return AliasRejectionHover(workspace, uri, line, column)
                ?? InferredTypeProvider.HoverAt(workspace, uri, line, column);

        var sourceUri = module is not null && string.Equals(module.Name, result.Symbol.ModuleName, StringComparison.Ordinal)
            ? uri
            : workspace.GetUriForModule(result.Symbol.ModuleName);
        // A value a transition rejects with shows the declared error it
        // rejects with, read in the module that writes it (D38).
        Func<AstNode, string?> rejectedError = payload => sourceUri is null
            ? null
            : workspace.ReadTyped(sourceUri, (_, analysis) => TransitionRejections.ValueErrorSpelling(payload, analysis));
        var markdown = FormatSymbol(result.Symbol, rejectedError);
        if (markdown is null)
            return InferredTypeProvider.HoverAt(workspace, uri, line, column);

        // A fact group's head (#744) says what the group promises: unlike a
        // command, which a state with no arrow refuses, a fact is taken in
        // every state.
        if (result.Symbol.Declaration is UnionDecl union && module is not null && IsOnFactGroupHead(module, line, column))
            markdown = AppendStatus(markdown,
                $"Facts: every state takes every variant of `{union.Name}`. A fact has already happened, " +
                    "so a state cannot refuse it; a state with no arrow for a variant is `TRULIC2029`.");

        var parts = states is not null && sourceUri is not null
            ? StatusParts(result.Symbol.Declaration, sourceUri, states)
            : [];
        if (LogicHasher.DeclName(result.Symbol.Declaration) is { } name)
        {
            var measured = MutationStatus.Find(workspace, result.Symbol.ModuleName, name);
            var live = liveMutation?.GetLiveEvidence(workspace, result.Symbol.ModuleName, name, states);
            if (measured is { Current: true }
                && (live?.State is Trulic.Lsp.MutationFeedbackPolicy.LiveEvidenceState.Variants.UnavailableNoRoot
                    or Trulic.Lsp.MutationFeedbackPolicy.LiveEvidenceState.Variants.UnavailableFolderModuleNames
                    or Trulic.Lsp.MutationFeedbackPolicy.LiveEvidenceState.Variants.UnavailableClosureErrors
                    or Trulic.Lsp.MutationFeedbackPolicy.LiveEvidenceState.Variants.UnavailableOwnRowsFailed
                    || liveMutation?.IsBuildResultSuperseded(workspace, result.Symbol.ModuleName, name) == true))
            {
                measured = measured with { Current = false };
            }

            if (MutationStatus.Describe(
                measured,
                MutationProgressStatus.MeasuringNow(workspace, result.Symbol.ModuleName, name),
                live) is { } mutation)
            {
                parts.Add(mutation);
            }
        }
        if (parts.Count > 0)
            markdown = AppendStatus(markdown, "**Status:** " + string.Join(" · ", parts));

        return new HoverResult(markdown.ReplaceLineEndings("\n"));
    }

    private static HoverResult? TemporalCallHover(TrulicWorkspace workspace, string uri, int line, int column)
    {
        var token = workspace.GetTokens(uri).FirstOrDefault(t => t.Line == line
            && t.Column <= column && t.EndLine == line && column < t.EndColumn);
        if (token is null || !TemporalMembers.CallNames.Contains(token.Value)) return null;

        return workspace.ReadTyped(uri, (module, analysis) =>
        {
            foreach (var pair in TemporalRejectionSites.Collect(module, analysis).Decisions)
            {
                var member = pair.Value.Member;
                if (member.Name != token.Value || pair.Key.Target.End is not { } end
                    || end.Line != token.EndLine || end.Column != token.EndColumn)
                    continue;
                var description = TemporalRejectionSites.Explain(pair.Key, member, analysis);
                return new HoverResult($"```trulic\n{member.Receiver}{TemporalMembers.Spelling(member)}: {member.Result}\n```\n\n{description}");
            }
            return null;
        });
    }

    /// <summary>Whether the position is on the union name that heads one of
    /// the module's fact groups.</summary>
    private static bool IsOnFactGroupHead(ModuleDecl module, int line, int column) =>
        module.Declarations
            .Select(declaration => declaration switch
            {
                UnionDecl u => u.Transitions,
                ShapeDecl s => s.Transitions,
                EntityDecl e => e.Transitions,
                _ => null,
            })
            .SelectMany(block => block?.Handles ?? [])
            .Any(group => group.Union.Location.Line == line
                && column >= group.Union.Location.Column
                && column <= (group.Union.End is { } end && end.Line == line
                    ? end.Column
                    : group.Union.Location.Column + group.Union.Name.Length));

    /// <summary>
    /// The hover of an alias's own rejection (#751): its scoped name and the
    /// message its check states, wherever the name is written (the check, a
    /// <c>rejects</c> clause, a row, an arm, a <c>reject</c> statement).
    /// </summary>
    private static HoverResult? AliasRejectionHover(TrulicWorkspace workspace, string uri, int line, int column)
    {
        if (workspace.GetSymbolGraph().FindSymbolAt(uri, line, column) is not { Kind: SymbolKind.Variant } key)
            return null;
        // An alias's, a shape's or an entity's own rejection.
        var owner = workspace.GetAllModules()
            .Where(m => string.Equals(m.Name, key.Module, StringComparison.Ordinal))
            .SelectMany(m => m.Declarations)
            .Select(d => d switch
            {
                TypeAliasDecl a => (Name: a.Name, Checks: a.Checks),
                ShapeDecl s => (Name: s.Name, Checks: s.Checks),
                EntityDecl e => (Name: e.Name, Checks: e.Checks),
                _ => ((string Name, IReadOnlyList<CheckClause> Checks)?)null,
            })
            .FirstOrDefault(o => o is { } found && string.Equals(found.Name, key.Container, StringComparison.Ordinal));
        var check = owner?.Checks.FirstOrDefault(c =>
            RejectionForms.Resolve(c.RejectsExpr) is { Owner: null } form
            && string.Equals(form.Variant, key.Name, StringComparison.Ordinal));
        if (owner is not { } type || check is null)
            return null;
        var sb = new StringBuilder();
        sb.Append("```trulic\n(rejection) ").Append(type.Name).Append('.').AppendLine(key.Name);
        sb.AppendLine("```");
        sb.Append("Raised when `").Append(TrulicExpressionFormatter.Format(check.Condition))
          .Append("` does not hold for a `").Append(type.Name).Append("`.");
        if (AliasRejectionKinds.MessageOf(check) is { } message)
        {
            sb.AppendLine();
            sb.AppendLine("---");
            sb.Append(message);
        }
        return new HoverResult(sb.ToString().ReplaceLineEndings("\n"));
    }

    private static bool IsOnModuleName(TrulicWorkspace workspace, string uri, ModuleDecl module, int line, int column)
    {
        if (line != module.Location.Line)
            return false;
        var token = SymbolFinder.FindTokenAtPosition(workspace.GetTokens(uri), line, column);
        return token is { Kind: TokenKind.Identifier or TokenKind.TypeIdentifier }
            && token.Column > module.Location.Column;
    }

    private static string FormatModule(ModuleDecl module)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\n").Append(module.IsExtern ? "extern module " : "module ").AppendLine(module.Name);
        sb.Append("```");
        if (module.Rationale is { } rationale && !string.IsNullOrWhiteSpace(rationale.Text))
        {
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine(rationale.Text.Trim());
        }

        return sb.ToString();
    }

    private static string? FormatSymbol(SymbolEntry symbol, Func<AstNode, string?> rejectedError)
    {
        return symbol.Declaration switch
        {
            ShapeDecl s => FormatShape(s),
            EntityDecl e => FormatEntity(e),
            UnionDecl u => FormatUnion(u, rejectedError),
            EnumDecl en => FormatEnum(en),
            ErrorDecl e => FormatError(e),
            TraitDecl t => FormatTrait(t),
            TypeAliasDecl a => FormatTypeAlias(a),
            FunctionDecl f => FormatFunction(f),
            TagDecl tag => FormatTag(tag),
            BuiltInMarker b => $"```trulic\n(built-in) {b.TypeName}\n```",
            _ => null,
        };
    }

    /// <summary>
    /// The status line's counts of the declaration's verify rows and of its
    /// forall claims by outcome; empty when it declares none. A claim the
    /// scheduler has not answered yet counts as pending.
    /// </summary>
    private static List<string> StatusParts(AstNode declaration, string sourceUri, VerificationStateStore states)
    {
        IReadOnlyList<VerificationResult?> rows;
        IReadOnlyList<VerificationResult?> claims = [];
        switch (declaration)
        {
            case FunctionDecl fn:
                rows = [.. fn.VerifyBlocks.SelectMany(v => Enumerable.Range(0, v.Assertions.Count)
                    .Select(i => states.TryGet(
                        sourceUri, VerifyEntryNaming.EntryName(fn.Name, v.Name, i, v.Assertions.Count))))];
                claims = [
                    .. fn.ForallBlocks.Select(f => states.TryGet(
                        sourceUri, VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, fn.Name, f.Name))),
                ];
                break;
            case TypeAliasDecl alias:
                rows = [.. alias.VerifyBlocks.SelectMany(v => Enumerable.Range(0, v.Assertions.Count)
                    .Select(i => states.TryGet(
                        sourceUri, VerifyEntryNaming.AliasEntryName(alias.Name, v.Name, i, v.Assertions.Count))))];
                break;
            default:
                return [];
        }

        var parts = new List<string>();
        if (rows.Count > 0) parts.Add("rows " + Count(rows));
        if (claims.Count > 0) parts.Add("forall " + Badges(claims));
        return parts;
    }

    /// <summary>The forall claims counted by the badge each renders as in the
    /// docs, so <c>sampled(200)</c> is not read as proven.</summary>
    private static string Badges(IReadOnlyList<VerificationResult?> claims)
    {
        string[] order = ["proven", "sampled", "failed", "unverified", "refused", "pending"];
        var badges = claims
            .Select(r => r is null ? "pending" : DocClaimStatusMap.ForallResult(r.State, r.SampledCases).Label())
            .GroupBy(b => b, StringComparer.Ordinal)
            .OrderBy(g => Array.FindIndex(order, o => g.Key.StartsWith(o, StringComparison.Ordinal)))
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Count()} {g.Key}");
        return string.Join(", ", badges);
    }

    private static string Count(IReadOnlyList<VerificationResult?> results)
    {
        var verified = results.Count(r => r?.State == VerificationState.Verified);
        var others = new (string Label, int Count)[]
        {
            ("failed", results.Count(r => r?.State == VerificationState.Failed)),
            ("unverified", results.Count(r => r?.State == VerificationState.Unverified)),
            ("refused", results.Count(r => r?.State == VerificationState.Refused)),
            ("pending", results.Count(r => r is null)),
        }.Where(o => o.Count > 0).Select(o => $"{o.Count} {o.Label}").ToList();
        var head = $"{verified}/{results.Count} verified";
        return others.Count == 0 ? head : $"{head} ({string.Join(", ", others)})";
    }

    private static string AppendStatus(string markdown, string status) =>
        markdown.EndsWith("```", StringComparison.Ordinal)
            ? $"{markdown}\n---\n{status}\n"
            : $"{markdown}\n{status}\n";

    private static string FormatEntity(EntityDecl e)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nentity ").Append(e.Name);

        if (e.ExplicitIdentityFields is { Count: > 0 } identity)
            sb.Append('(').Append(string.Join(", ", identity)).Append(')');

        if (e.TraitImpls.Count > 0)
            sb.Append(" : ").Append(string.Join(", ", e.TraitImpls.Select(t => t.Name)));

        sb.AppendLine();

        foreach (var field in e.Fields)
            sb.Append("  ").Append(field.Name).Append(": ").AppendLine(field.Type.Name);

        sb.Append("```");
        AppendDocComment(sb, e.Doc);
        return sb.ToString();
    }

    private static string FormatShape(ShapeDecl s)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nshape ").Append(s.Name);

        if (s.TraitImpls.Count > 0)
            sb.Append(" : ").Append(string.Join(", ", s.TraitImpls.Select(t => t.Name)));

        sb.AppendLine();

        foreach (var field in s.Fields)
            sb.Append("  ").Append(field.Name).Append(": ").AppendLine(field.Type.Name);

        sb.Append("```");
        AppendDocComment(sb, s.Doc);
        return sb.ToString();
    }

    private static string FormatUnion(UnionDecl u, Func<AstNode, string?> rejectedError)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nunion ").AppendLine(u.Name);

        foreach (var v in u.Variants)
        {
            sb.Append("  ").Append(v.Name);
            if (v.Fields.Count > 0)
                sb.Append('(').Append(string.Join(", ",
                    v.Fields.Select(f => $"{f.Name}: {f.Type.Name}"))).Append(')');
            sb.AppendLine();
        }

        if (u.Transitions is { } transitions)
            AppendTransitions(sb, u, transitions, rejectedError);
        else
            sb.Append("```");
        AppendDocComment(sb, u.Doc);
        return sb.ToString();
    }

    /// <summary>
    /// A union's own transitions (#744), after the union's code fence, which
    /// this closes: a summary, not source, so it sits outside the `trulic`
    /// fence. One list line per arrow in the one-line spelling and per never
    /// claim, leaving out the clauses (using, check ... rejects, with,
    /// fulfills, because); then the states the graph starts and ends in.
    /// </summary>
    private static void AppendTransitions(
        StringBuilder sb, UnionDecl union, TransitionsBlock transitions, Func<AstNode, string?> rejectedError)
    {
        sb.AppendLine("```");
        sb.AppendLine("Transitions, summarized (clauses left out):");
        sb.AppendLine();
        if (transitions.InitState is { } init)
            sb.Append("- ").AppendLine(CodeSpan("init " + init));
        foreach (var entry in transitions.Entries)
        {
            var head = entry.Params.Count == 0
                ? entry.Name
                : $"{entry.Name}({string.Join(", ", entry.Params.Select(p => $"{p.Name}: {p.Type.Format()}"))})";
            foreach (var arrow in entry.Arrows)
            {
                var sources = arrow.FromInit
                    ? "init"
                    : arrow.SourceVariants.Count == 1
                        ? arrow.SourceVariants[0]
                        : $"[{string.Join(", ", arrow.SourceVariants)}]";
                var target = arrow.TargetVariant is { } t ? TrulicExpressionFormatter.Format(t) : "unchanged";
                // A guard (#744) tells the arrows of one chain apart.
                var guard = arrow.Guard is { } g ? " when " + TrulicExpressionFormatter.Format(g) : "";
                sb.Append("- ").AppendLine(CodeSpan($"{head}: {sources} => {target}{guard}"));
            }
            if (entry.OtherwiseRejects is { } otherwise)
                sb.Append("- ").AppendLine(CodeSpan(
                    $"{head}: otherwise rejects {TrulicExpressionFormatter.Format(otherwise)}"
                    + (rejectedError(otherwise) is { } error ? $": {error}" : "")));
        }
        foreach (var claim in transitions.Never)
        {
            var sources = claim.SourceVariants.Count == 1 && !claim.FromInit
                ? claim.SourceVariants[0]
                : $"[{string.Join(", ", (claim.FromInit ? claim.SourceVariants.Prepend("init") : claim.SourceVariants))}]";
            sb.Append("- ").AppendLine(CodeSpan($"{(claim.Ever ? "never ever " : "never ")}{sources} => {claim.TargetVariant}"));
        }

        var graph = TransitionGraph.Of(transitions, union);
        var parts = new List<string>();
        if (graph.StartStates.Count > 0)
            parts.Add("Starts as " + string.Join(", ", graph.StartStates.Select(state => $"`{state}`")));
        if (graph.FinalStates.Count > 0)
            parts.Add("Final states " + string.Join(", ", graph.FinalStates.Select(state => $"`{state}`")));
        if (parts.Count > 0)
            sb.AppendLine().Append(string.Join(" · ", parts));
    }

    /// <summary>
    /// A Markdown code span around <paramref name="text"/>: the fence is one
    /// backtick longer than the longest run inside, padded when the text
    /// starts or ends with a backtick, so a string payload cannot close it.
    /// </summary>
    private static string CodeSpan(string text)
    {
        var longest = 0;
        var run = 0;
        foreach (var c in text)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        var fence = new string('`', longest + 1);
        var pad = text.StartsWith('`') || text.EndsWith('`') ? " " : "";
        return fence + pad + text + pad + fence;
    }

    private static string FormatEnum(EnumDecl en)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nenum ").AppendLine(en.Name);

        foreach (var m in en.Members)
        {
            sb.Append("  ").Append(m.Name);
            if (m.Discriminant is { } discriminant)
                sb.Append(" = ").Append(discriminant.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (m.Alias is not null)
                sb.Append(" as \"").Append(m.Alias.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
            sb.AppendLine();
        }

        sb.Append("```");
        AppendDocComment(sb, en.Doc);
        return sb.ToString();
    }

    private static string FormatError(ErrorDecl e)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nerror ").AppendLine(e.Name);

        foreach (var v in e.Variants)
        {
            sb.Append("  ").Append(v.Name);
            if (v.Fields.Count > 0)
                sb.Append('(').Append(string.Join(", ",
                    v.Fields.Select(f => $"{f.Name}: {f.Type.Name}"))).Append(')');
            sb.AppendLine();
        }

        sb.Append("```");
        AppendDocComment(sb, e.Doc);
        return sb.ToString();
    }

    private static string FormatTrait(TraitDecl t)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\ntrait ").AppendLine(t.Name);

        foreach (var field in t.Fields)
            sb.Append("  ").Append(field.Name).Append(": ").AppendLine(field.Type.Name);

        sb.Append("```");
        AppendDocComment(sb, t.Doc);
        return sb.ToString();
    }

    private static string FormatTypeAlias(TypeAliasDecl a)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\ntype ").Append(a.Name).Append(": ").AppendLine(a.BaseType.Name);
        sb.Append("```");
        AppendDocComment(sb, a.Doc);
        return sb.ToString();
    }

    private static string FormatFunction(FunctionDecl f)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\n");
        sb.Append(f.Kind.ToString().ToLowerInvariant()).Append(' ').Append(f.Name);
        sb.Append('(');
        sb.Append(string.Join(", ", f.Params.Select(p => $"{p.Name}: {p.Type.Name}")));
        sb.Append("): ").Append(f.ReturnType.Name);

        if (f.Rejects is not null)
            sb.Append(" rejects ").Append(f.Rejects.Name);

        sb.AppendLine();
        sb.Append("```");
        AppendDocComment(sb, f.Doc);
        // #1046: what the domain relies on in an extern's host implementation.
        if (f.Because is { } because && !string.IsNullOrWhiteSpace(because))
        {
            if (f.Doc is null) sb.Append('\n');
            sb.Append("\n**Trusted because:** ").Append(because).Append('\n');
        }
        return sb.ToString();
    }

    private static string FormatTag(TagDecl tag)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\ntag ").Append(tag.Name);

        if (tag.Propagates)
            sb.Append(" propagates");

        if (tag.Blocks.Count > 0)
            sb.Append(" blocks ").Append(string.Join(", ", tag.Blocks));

        sb.AppendLine();
        sb.Append("```");
        return sb.ToString();
    }

    private static void AppendDocComment(StringBuilder sb, DocComment? doc)
    {
        if (doc is not null)
        {
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine(doc.Text.Trim());
        }
    }
}
