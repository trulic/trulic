using System.Diagnostics;
using System.Text;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Formatting;
using Trulic.Lsp.Refactoring;
using Trulic.Lsp.Verification;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp.Handlers;

public record HoverResult(string Markdown);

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
        ArgumentNullException.ThrowIfNull(workspace);
        // Every step reads this one snapshot: the symbol, its declaring module and its typed module come from one
        // analysis of one version.
        if (workspace.Snapshot(uri) is not { } snapshot)
            return null;
        var source = snapshot.Source;
        var module = snapshot.Module;
        if (module is not null && IsOnModuleName(snapshot, module, line, column))
            return new HoverResult(FormatModule(source!.Name, module).ReplaceLineEndings("\n"));
        if (MemberHover(snapshot, line, column) is { } memberHover)
            return memberHover;

        var result = SymbolFinder.FindSymbolAtPosition(snapshot, line, column);
        if (result is null)
            return AliasRejectionHover(workspace, snapshot, line, column)
                ?? InferredTypeProvider.HoverAt(snapshot, line, column);

        // The module that declares the symbol, found by the identity of the declaration in the scope of the analysis
        // that resolved it, so a module name that two projects declare names the one this document reads.
        var declaring = snapshot.Declaring(result.Symbol);
        var sourceUri = declaring?.Uri;
        var declaration = DeclaringView(declaring, result.Symbol);
        var markdown = FormatSymbol(result.Symbol, declaration, declaring?.Bound);
        if (markdown is null)
            return InferredTypeProvider.HoverAt(snapshot, line, column);

        if (result.Symbol.IsUnion && module is not null && IsOnFactGroupHead(module, line, column))
            markdown = AppendStatus(markdown,
                $"Facts: every state needs an unguarded arrow for each variant of `{result.Symbol.Name}` (`TRULIC2029`). " +
                    "A handler can reject a fact with its own `check … rejects`.");

        var parts = states is not null && sourceUri is not null && declaration is not null
            ? StatusParts(declaration, sourceUri, states)
            : [];
        if (result.Symbol.MeasuredName is { } name)
        {
            var kind = MutationStatus.SubjectKindOf(result.Symbol.Syntax);
            var measured = MutationStatus.Find(workspace, result.Symbol.ModuleName, name, kind);
            var live = liveMutation?.GetLiveEvidence(workspace, result.Symbol.ModuleName, name, states, kind);
            if (measured is { Current: true }
                && (live?.State is Trulic.Lsp.MutationFeedbackPolicy.LiveEvidenceState.Variants.UnavailableNoRoot
                    or Trulic.Lsp.MutationFeedbackPolicy.LiveEvidenceState.Variants.UnavailableFolderModuleNames
                    or Trulic.Lsp.MutationFeedbackPolicy.LiveEvidenceState.Variants.UnavailableClosureErrors
                    or Trulic.Lsp.MutationFeedbackPolicy.LiveEvidenceState.Variants.UnavailableOwnRowsFailed
                    || liveMutation?.IsBuildResultSuperseded(workspace, result.Symbol.ModuleName, name) == true))
            {
                measured = measured with { Current = false };
            }

            if (kind == Trulic.Compiler.Analysis.Mutation.MutationSubjectKind.Function && sourceUri is not null)
            {
                if (ExplorationStatus.Build(workspace, sourceUri) is { } build)
                    foreach (var description in ExplorationStatus.Describe(build.Report, build.Module + "." + name))
                        markdown = AppendStatus(markdown, description);
                if (live?.Exploration is { } local && workspace.ScopeForDocument(sourceUri) is { } project
                    && ReferenceEquals(workspace.GetAnalyzedScope(result.Symbol.ModuleName), project.Modules)
                    && workspace.IsCurrent(sourceUri, project))
                    markdown = AppendStatus(markdown, local);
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

    private static HoverResult? MemberHover(DocumentSnapshot snapshot, int line, int column)
    {
        var token = snapshot.Tokens.FirstOrDefault(t => t.Line == line
            && t.Column <= column && t.EndLine == line && column < t.EndColumn);
        if (token is null || snapshot.Hir is not { } module) return null;
        if (token.Value is "FirstOrNone" or "LastOrNone" or "any" or "all" or "get"
            && MemberSurfaceAnalyzer.BuiltInReceiverAt(module, token.Value, new SourceLocation(line, token.Column)) is { } type)
        {
            var signature = token.Value switch
            {
                "get" when type.Name.Head == "List" && type.TypeArguments is [var element] =>
                    $"get(index: Integer): Option<{element.Name.Format()}>",
                "any" or "all" => $"{token.Value}(predicate): Boolean",
                "FirstOrNone" or "LastOrNone" when type.TypeArguments is [var element] =>
                    $"{token.Value}: Option<{element.Name.Format()}>",
                _ => null,
            };
            if (signature is null) return null;
            return new HoverResult($"```trulic\n{type.Name.Format()}.{signature}\n```");
        }
        if (!TemporalMembers.CallNames.Contains(token.Value)) return null;

        return module.TemporalCallEndingAt(token.Value, new SourceLocation(token.EndLine, token.EndColumn)) is var (member, description)
            ? new HoverResult($"```trulic\n{member.Receiver}{TemporalMembers.Spelling(member)}: {member.Result}\n```\n\n{description}")
            : null;
    }

    private static bool IsOnFactGroupHead(ModuleSyntax module, int line, int column) =>
        module.Declarations
            .Select(declaration => declaration switch
            {
                UnionDeclarationSyntax u => u.Transitions,
                RecordDeclarationSyntax r => r.Transitions,
                _ => null,
            })
            .SelectMany(block => block?.Handles ?? [])
            .Select(group => group.Union)
            .Any(head => head is not null && head.Location.Line == line
                && column >= head.Location.Column
                && column <= (head.End.Line == line ? head.End.Column : head.Location.Column + (head.Name?.Length ?? 0)));

    private static HoverResult? AliasRejectionHover(TrulicWorkspace workspace, DocumentSnapshot snapshot, int line, int column)
    {
        // Own-rejections are PascalCase TypeIdentifiers; skip building the workspace SymbolGraph for everything else.
        var token = SymbolFinder.FindTokenAtPosition(snapshot.Tokens, line, column);
        if (token is not { Kind: TokenKind.TypeIdentifier })
            return null;
        var hasMatchingRejection = snapshot.SymbolTable?.AllTypes
            .Any(t => t.OwnRejections?.Any(r => string.Equals(r.Variant, token.Value, StringComparison.Ordinal)) == true) ?? false;
        if (!hasMatchingRejection)
            return null;
        if (workspace.GetSymbolGraph().FindSymbolAt(snapshot.Uri, line, column) is not { Kind: SymbolKind.Variant } key)
            return null;
        // An alias's, a shape's or an entity's own rejection, in the modules the document's analysis read.
        var owner = (snapshot.Scope.Count > 0 ? snapshot.Scope : snapshot.Documents)
            .Where(m => string.Equals(m.Source.Name, key.Module, StringComparison.Ordinal))
            .SelectMany(m => ModuleSyntax.Of(m.Source.Tree)?.Declarations ?? [])
            .Select(d => d switch
            {
                TypeAliasDeclarationSyntax a => (Name: a.Name, Checks: a.Checks),
                RecordDeclarationSyntax r => (Name: r.Name, Checks: r.Checks),
                _ => ((string? Name, IReadOnlyList<CheckClauseSyntax> Checks)?)null,
            })
            .FirstOrDefault(o => o is { } found && string.Equals(found.Name, key.Container, StringComparison.Ordinal));
        var check = owner?.Checks.FirstOrDefault(c =>
            RejectionForms.ResolveWritten(c.RejectsExpr) is { Owner: null } form
            && string.Equals(form.Variant, key.Name, StringComparison.Ordinal));
        if (owner is not { } type || check is null)
            return null;
        var sb = new StringBuilder();
        sb.Append("```trulic\n(rejection) ").Append(type.Name).Append('.').AppendLine(key.Name);
        sb.AppendLine("```");
        sb.Append("Raised when `").Append(SyntaxSpelling.Spell(check.Condition))
          .Append("` does not hold for a `").Append(type.Name).Append("`.");
        if (AliasRejectionKinds.MessageOf(check) is { } message)
        {
            sb.AppendLine();
            sb.AppendLine("---");
            sb.Append(message);
        }
        return new HoverResult(sb.ToString().ReplaceLineEndings("\n"));
    }

    private static bool IsOnModuleName(DocumentSnapshot snapshot, ModuleSyntax module, int line, int column)
    {
        if (line != module.Location.Line)
            return false;
        var token = SymbolFinder.FindTokenAtPosition(snapshot.Tokens, line, column);
        if (token is not { Kind: TokenKind.Identifier or TokenKind.TypeIdentifier }
            || token.Column <= module.Location.Column)
            return false;
        var cstKind = snapshot.Tree?.FindToken(new SourceLocation(token.Line, token.Column))?.Kind;
        return cstKind != TokenKind.ImplKeyword;
    }

    private static string FormatModule(string name, ModuleSyntax module)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\n").Append(module.IsExtern ? "extern module " : "module ").AppendLine(name);
        sb.Append("```");
        if (module.Rationale is { } rationale && !string.IsNullOrWhiteSpace(rationale.Text))
        {
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine(rationale.Text.Trim());
        }

        return sb.ToString();
    }

    /// <summary>The written declaration of <paramref name="symbol"/> in <paramref name="declaring"/>, the module that
    /// holds it; null for a built-in type. The view and the symbol come from one parse, so a miss is a defect: it
    /// asserts in a debug build and gives no hover in a release build.</summary>
    private static DeclarationSyntax? DeclaringView(ScopeModule? declaring, SymbolEntry symbol)
    {
        if (declaring is null)
            return null;
        var view = ModuleSyntax.Of(declaring.Source.Tree)?.Declarations.FirstOrDefault(d => d.Location == symbol.Location);
        Debug.Assert(view is not null,
            $"No declaration of the tree of {declaring.Source.Name} starts at {symbol.Location.Line}:{symbol.Location.Column}, where `{symbol.Name}` is declared.");
        return view;
    }

    private static string? FormatSymbol(SymbolEntry symbol, DeclarationSyntax? declaration, BoundModule? declaring)
    {
        if (symbol.IsBuiltIn)
            return $"```trulic\n(built-in) {symbol.Name}\n```";
        return declaration switch
        {
            ShapeDeclarationSyntax s => FormatShape(s),
            EntityDeclarationSyntax e => FormatEntity(e),
            UnionDeclarationSyntax u => FormatUnion(symbol, u, declaring),
            EnumDeclarationSyntax en => FormatEnum(en),
            ErrorDeclarationSyntax e => FormatError(e),
            TraitDeclarationSyntax t => FormatTrait(t),
            TypeAliasDeclarationSyntax a => FormatTypeAlias(a),
            FunctionDeclarationSyntax f => FormatFunction(f),
            ConstDeclarationSyntax c => FormatConstant(c),
            TagDeclarationSyntax tag => FormatTag(tag),
            _ => null,
        };
    }

    private static List<string> StatusParts(DeclarationSyntax declaration, string sourceUri, VerificationStateStore states)
    {
        IReadOnlyList<VerificationResult?> rows;
        IReadOnlyList<VerificationResult?> claims = [];
        switch (declaration)
        {
            case FunctionDeclarationSyntax fn:
                rows = [.. fn.VerifyBlocks.SelectMany(v => Enumerable.Range(0, v.Assertions.Count)
                    .Select(i => states.TryGet(
                        sourceUri, VerifyEntryNaming.EntryName(fn.Name ?? "", v.Name ?? "", i, v.Assertions.Count))))];
                claims = [
                    .. fn.ForallBlocks.Select(f => states.TryGet(
                        sourceUri, VerifyEntryNaming.ClaimEntryName(ClaimKind.Forall, fn.Name ?? "", f.Name ?? ""))),
                ];
                break;
            case TypeAliasDeclarationSyntax alias:
                rows = [.. alias.VerifyBlocks.SelectMany(v => Enumerable.Range(0, v.Assertions.Count)
                    .Select(i => states.TryGet(
                        sourceUri, VerifyEntryNaming.AliasEntryName(alias.Name ?? "", v.Name ?? "", i, v.Assertions.Count))))];
                break;
            default:
                return [];
        }

        var parts = new List<string>();
        if (rows.Count > 0) parts.Add("rows " + Count(rows));
        if (claims.Count > 0) parts.Add("forall " + Badges(claims));
        return parts;
    }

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

    private static string FormatEntity(EntityDeclarationSyntax e)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nentity ").Append(e.Name);

        if (e.ExplicitIdentityFields is { Count: > 0 } identity)
            sb.Append('(').Append(string.Join(", ", identity)).Append(')');

        if (e.TraitImpls.Count > 0)
            sb.Append(" : ").Append(string.Join(", ", e.TraitImpls.Select(t => t.Name)));

        sb.AppendLine();

        foreach (var field in e.Fields)
            sb.Append("  ").Append(field.Name).Append(": ").AppendLine(field.Type?.Name);

        sb.Append("```");
        AppendDocComment(sb, e.Doc);
        return sb.ToString();
    }

    private static string FormatShape(ShapeDeclarationSyntax s)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nshape ").Append(s.Name);

        if (s.TraitImpls.Count > 0)
            sb.Append(" : ").Append(string.Join(", ", s.TraitImpls.Select(t => t.Name)));

        sb.AppendLine();

        foreach (var field in s.Fields)
            sb.Append("  ").Append(field.Name).Append(": ").AppendLine(field.Type?.Name);

        sb.Append("```");
        AppendDocComment(sb, s.Doc);
        return sb.ToString();
    }

    private static string FormatUnion(SymbolEntry symbol, UnionDeclarationSyntax u, BoundModule? declaring)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nunion ").AppendLine(u.Name);

        AppendVariants(sb, u.Variants);

        if (u.Transitions is { } transitions)
            AppendTransitions(sb, symbol, transitions, declaring);
        else
            sb.Append("```");
        AppendDocComment(sb, u.Doc);
        return sb.ToString();
    }

    private static void AppendVariants(StringBuilder sb, IReadOnlyList<UnionVariantSyntax> variants)
    {
        foreach (var v in variants)
        {
            sb.Append("  ").Append(v.Name);
            if (v.Fields.Count > 0)
                sb.Append('(').Append(string.Join(", ",
                    v.Fields.Select(f => $"{f.Name}: {f.Type?.Name}"))).Append(')');
            sb.AppendLine();
        }
    }

    /// <summary>Lists the arrows of the union's own block as written. The error an <c>otherwise</c> rejects with comes
    /// from <paramref name="declaring"/>, the typed module that declares the union, when there is one. The view and the
    /// typed module come from one analysis, so an <c>otherwise</c> it does not hold is a defect: it asserts in a debug
    /// build and leaves the error out in a release build.</summary>
    private static void AppendTransitions(
        StringBuilder sb, SymbolEntry union, TransitionsBlockSyntax transitions, BoundModule? declaring)
    {
        var otherwise = declaring?.AllNodes().OfType<BoundTransitionEntry>()
            .Select(entry => entry.OtherwiseRejects).OfType<BoundExpr>()
            .GroupBy(payload => payload.Location).ToDictionary(group => group.Key, group => group.First());
        sb.AppendLine("```");
        sb.AppendLine("Transitions, summarized (clauses left out):");
        sb.AppendLine();
        if (transitions.InitState is { } init)
            sb.Append("- ").AppendLine(CodeSpan("init " + init));
        foreach (var entry in transitions.Entries)
        {
            var head = entry.Params.Count == 0
                ? entry.Name
                : $"{entry.Name}({string.Join(", ", entry.Params.Select(p => $"{p.Name}: {SyntaxSpelling.Spell(p.Type)}"))})";
            foreach (var arrow in entry.Arrows)
            {
                var sourceVariants = TransitionPatterns.SourceStates(arrow);
                var sources = arrow.FromInit
                    ? "init"
                    : sourceVariants.Count == 1
                        ? sourceVariants[0]
                        : $"[{string.Join(", ", sourceVariants)}]";
                var target = arrow.TargetVariant is { } t ? SyntaxSpelling.Spell(t) : "unchanged";
                // A guard (#744) tells the arrows of one chain apart.
                var guard = arrow.Guard is { } g ? " when " + SyntaxSpelling.Spell(g) : "";
                sb.Append("- ").AppendLine(CodeSpan($"{head}: {sources} => {target}{guard}"));
            }
            if (entry.OtherwiseRejects is { } rejects)
            {
                var payload = otherwise?.GetValueOrDefault(rejects.Location);
                Debug.Assert(otherwise is null || payload is not null,
                    $"The typed module holds no `otherwise` at {rejects.Location.Line}:{rejects.Location.Column}.");
                var error = payload is null ? null : declaring!.ValueErrorSpelling(payload);
                sb.Append("- ").AppendLine(CodeSpan(
                    $"{head}: otherwise rejects {SyntaxSpelling.Spell(rejects)}" + (error is null ? "" : $": {error}")));
            }
        }
        foreach (var claim in transitions.Never)
        {
            var sources = claim.SourceVariants.Count == 1 && !claim.FromInit
                ? claim.SourceVariants[0]
                : $"[{string.Join(", ", (claim.FromInit ? claim.SourceVariants.Prepend("init") : claim.SourceVariants))}]";
            sb.Append("- ").AppendLine(CodeSpan($"{(claim.Ever ? "never ever " : "never ")}{sources} => {claim.TargetVariant}"));
        }

        var cases = declaring is null ? null : TransitionTargets.EnteredCasesOf(declaring.Analysis);
        // TransitionGraph still reads the Ast (phase 3 of #1651).
        // The view and the symbol come from one parse, so the symbol declares a union with this block.
        var graph = TransitionGraph.OfOwnTransitions(union, cases);
        Debug.Assert(graph is not null, $"`{union.Name}` declares no union with a transitions block.");
        if (graph is null)
            return;
        var parts = new List<string>();
        if (graph.StartStates.Count > 0)
            parts.Add("Starts as " + string.Join(", ", graph.StartStates.Select(state => $"`{state}`")));
        if (graph.FinalStates.Count > 0)
            parts.Add("Final states " + string.Join(", ", graph.FinalStates.Select(state => $"`{state}`")));
        if (parts.Count > 0)
            sb.AppendLine().Append(string.Join(" · ", parts));
    }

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

    private static string FormatEnum(EnumDeclarationSyntax en)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nenum ").AppendLine(en.Name);

        foreach (var m in en.Members)
        {
            sb.Append("  ").Append(m.Name);
            if (m.Discriminant is { } discriminant)
                sb.Append(" = ").Append(discriminant.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (m.Alias is not null)
                sb.Append(" as ").Append(TreeDocBuilder.Quote(m.Alias));
            sb.AppendLine();
        }

        sb.Append("```");
        AppendDocComment(sb, en.Doc);
        return sb.ToString();
    }

    private static string FormatError(ErrorDeclarationSyntax e)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\nerror ").AppendLine(e.Name);

        AppendVariants(sb, e.Variants);

        sb.Append("```");
        AppendDocComment(sb, e.Doc);
        return sb.ToString();
    }

    private static string FormatTrait(TraitDeclarationSyntax t)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\ntrait ").AppendLine(t.Name);

        foreach (var field in t.Fields)
            sb.Append("  ").Append(field.Name).Append(": ").AppendLine(field.Type?.Name);

        sb.Append("```");
        AppendDocComment(sb, t.Doc);
        return sb.ToString();
    }

    private static string FormatTypeAlias(TypeAliasDeclarationSyntax a)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\ntype ").Append(a.Name).Append(": ").AppendLine(a.BaseType?.Name);
        sb.Append("```");
        AppendDocComment(sb, a.Doc);
        return sb.ToString();
    }

    private static string FormatFunction(FunctionDeclarationSyntax f)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\n");
        sb.Append(f.FunctionKind.ToString().ToLowerInvariant()).Append(' ').Append(f.Name);
        sb.Append('(');
        sb.Append(string.Join(", ", f.Params.Select(p => $"{p.Name}: {p.Type?.Name}")));
        sb.Append("): ").Append(f.ReturnType?.Name);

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

    private static string FormatConstant(ConstDeclarationSyntax c)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\n");
        if (c.Visibility == Visibility.Private) sb.Append("private ");
        sb.Append("const ").Append(c.Name).Append(": ").Append(c.Type?.Name)
          .Append(" = ").Append(c.Value is { } value ? Trulic.Compiler.Formatting.Formatter.FormatExpressionNode(value.Node) : "");
        sb.AppendLine();
        sb.Append("```");
        AppendDocComment(sb, c.Doc);
        return sb.ToString();
    }

    private static string FormatTag(TagDeclarationSyntax tag)
    {
        var sb = new StringBuilder();
        sb.Append("```trulic\ntag ").Append(tag.Name);

        if (tag.Propagates)
            sb.Append(" propagates");

        if (tag.Redacts)
            sb.Append(" redacts");

        if (tag.Destinations is { Count: > 0 } destinations)
            sb.Append(" blocks [").Append(string.Join(", ", destinations.Select(d => d.Value))).Append(']');

        sb.AppendLine();
        sb.Append("```");
        return sb.ToString();
    }

    private static void AppendDocComment(StringBuilder sb, DocCommentSyntax? doc)
    {
        if (doc is not null)
        {
            sb.AppendLine();
            sb.AppendLine("---");
            sb.AppendLine(doc.Text.Trim());
        }
    }
}
