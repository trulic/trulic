using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class VisibilityAnalyzer
{
    public static IReadOnlyList<Diagnostic> PrivateReferences(
        BoundModule hir, HashSet<SourceLocation> refusedAt,
        IReadOnlyDictionary<string, ProjectBoundaries.Project>? projectOf = null)
    {
        var analysis = hir.Analysis;
        var moduleName = hir.Name;
        var typed = analysis.Facts;
        var found = new Dictionary<SourceLocation, Diagnostic>();
        ProjectBoundaries.Project? ownProject = null;
        projectOf?.TryGetValue(moduleName, out ownProject);
        void Refuse(SourceLocation at, string declaringModule, string name, ReferenceKind kind = ReferenceKind.Type)
        {
            if (string.Equals(declaringModule, moduleName, StringComparison.Ordinal)
                || refusedAt.Contains(at)
                || found.ContainsKey(at))
                return;
            var declaring = analysis.ModuleNamed(declaringModule);
            if (IsHidden(declaring, name, kind, v => v == Visibility.Private))
                found[at] = SymbolTable.PrivateReference(name, declaringModule, at);
            else if (ownProject is not null
                && projectOf!.TryGetValue(declaringModule, out var other)
                && !ReferenceEquals(other, ownProject)
                && IsHidden(declaring, name, kind, v => !v.EmitsPublic()))
                found[at] = new Diagnostic(
                    DiagnosticCodes.DeclarationNotExported,
                    $"'{name}' is internal to the project '{other.Name}': a module of the project '{ownProject.Name}' cannot use it",
                    DiagnosticSeverity.Error,
                    at)
                {
                    Help = $"only what '{other.Name}' exports crosses a project; write `public` on `{name}` in '{declaringModule}' to export it",
                };
        }
        void RefuseType(SourceLocation at, BoundType? type)
        {
            switch (type?.Identity)
            {
                case BoundTypeIdentity.Declared declared:
                    Refuse(at, declared.ModuleName, declared.Name);
                    break;
                case BoundTypeIdentity.Case @case:
                    Refuse(at, @case.ModuleName, @case.UnionName);
                    break;
            }
        }

        foreach (var (node, symbol) in typed.ResolvedNames)
        {
            switch (symbol)
            {
                case Symbol.Declaration declaration when SyntaxView.Of(node) is CallExpressionSyntax { Target: { } target }:
                    if (analysis.AliasCall(target) is { } alias)
                        RefuseType(target.Location, alias.AliasType);
                    else
                        Refuse(target.Location, declaration.Module, declaration.Name, ReferenceKind.Function);
                    break;
                case Symbol.Declaration declaration:
                    Refuse(node.Location, declaration.Module, declaration.Name, ReferenceKind.Declaration);
                    break;
                case Symbol.Variant variant:
                    RefuseType(node.Location, variant.Owner);
                    break;
                case Symbol.Example example:
                    RefuseType(node.Location, example.Owner);
                    break;
                case Symbol.Member { ExampleOwner: { } exampleOwner }:
                    RefuseType(node.Location, exampleOwner);
                    break;
            }
        }
        foreach (var (node, type) in typed.TypedConstructions)
            RefuseType(node.Location, type);
        foreach (var reference in RejectionOwners(hir))
            if (reference.Domain is { DeclaringModule: { } owner } domain)
                Refuse(reference.Location, owner, domain.Name);
        foreach (var function in hir.TargetDeclarationsOf<BoundFunctionDecl>())
        {
            if (function.EffectiveRejects is not null)
                continue;
            var heads = function.Checks.SelectMany(check => Binding.ResultFlow.Leaves(check.Rejects))
                .Concat(function.Body is { } body ? HirWalk.DescendantsAndSelf(body).OfType<BoundReject>().Select(r => r.Error) : []);
            var judged = heads.Select(head => (Location: TypeChecker.BareVariantNameLocation(head), RejectionHeads.ReadClauseFreeReject(head, analysis).Judged));
            foreach (var (location, verdict) in judged)
                if (verdict is { Verdict: HeadVerdict.Resolved, Kind.Group: { DeclaringModule: { } owner } group })
                    Refuse(location, owner, group.Name);
        }
        return [.. found.Values.OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column)];
    }

    public static IReadOnlyList<Diagnostic> InconsistentVisibility(BoundModule hir)
    {
        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;
        var moduleName = hir.Name;
        var ownPrivateTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var decl in hir.Declarations)
            if (decl is not BoundFunctionDecl && decl.Visibility == Visibility.Private)
                ownPrivateTypes.Add(decl.Name);

        void Report(BoundDecl declaration, string position, string named, SourceLocation at)
        {
            if (!declaration.Visibility.IsImportable())
                return;
            diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InconsistentVisibility,
                    $"'{declaration.Name}' is {declaration.Visibility.DocName()}, but its {position} names the private type '{named}': "
                    + $"a module that reaches '{declaration.Name}' cannot name '{named}'",
                    DiagnosticSeverity.Error,
                    at)
                {
                    Help = $"write `private` on '{declaration.Name}' too, or drop `private` from '{named}'",
                });
        }
        void Check(BoundDecl declaration, string position, BoundTypeRef? typeRef)
        {
            if (typeRef?.Type is not { } bound)
                return;
            var pending = new Stack<BoundType>();
            pending.Push(bound);
            while (pending.Count > 0)
            {
                var next = pending.Pop();
                if (next.Identity is BoundTypeIdentity.Declared declared
                    && string.Equals(declared.ModuleName, moduleName, StringComparison.Ordinal)
                    && ownPrivateTypes.Contains(declared.Name))
                    Report(declaration, position, declared.Name, next.Location);
                for (var i = next.TypeArguments.Count - 1; i >= 0; i--)
                    pending.Push(next.TypeArguments[i]);
            }
        }
        void CheckTransitions(BoundDecl declaration, BoundTransitions? block)
        {
            if (block is null) return;
            foreach (var entry in block.Entries)
                foreach (var parameter in entry.Parameters)
                    Check(declaration, $"transition '{entry.Name}' parameter '{parameter.Name}'", parameter.Type);
            foreach (var lent in block.Lent)
                foreach (var parameter in lent.BoundParameters)
                    Check(declaration, $"transition '{lent.Name}' parameter '{parameter.Name}'", parameter.Type);
            foreach (var group in block.Handles)
                Check(declaration, "fact parameter", group.Union);
        }

        void CheckFields(BoundDecl declaration, IEnumerable<BoundField> fields, string? variant = null)
        {
            foreach (var field in fields)
                Check(declaration,
                    variant is null ? $"field '{field.Name}'" : $"case '{variant}' field '{field.Name}'",
                    field.Type);
        }

        foreach (var declaration in hir.TargetDeclarations)
        {
            switch (declaration)
            {
                case BoundFunctionDecl f:
                    foreach (var parameter in f.Parameters)
                        Check(f, $"parameter '{parameter.Name}'", parameter.Type);
                    Check(f, "return type", f.ReturnType);
                    foreach (var channel in f.Rejects)
                        foreach (var argument in channel.Arguments)
                            Check(f, "rejects clause", argument);
                    break;
                case BoundTypeAliasDecl t:
                    Check(t, "base type", t.Base);
                    break;
                case BoundRecordDecl r:
                    CheckFields(r, r.Fields);
                    CheckTransitions(r, r.Transitions);
                    break;
                case BoundTraitDecl tr:
                    CheckFields(tr, tr.Fields);
                    break;
                case BoundUnionDecl u:
                    foreach (var typeCase in u.TypeCases)
                        Check(u, "type case", typeCase);
                    foreach (var variant in u.Variants)
                        CheckFields(u, variant.Fields, variant.Name);
                    CheckTransitions(u, u.Transitions);
                    break;
                case BoundErrorDecl er:
                    foreach (var variant in er.Variants)
                        CheckFields(er, variant.Fields, variant.Name);
                    break;
            }
        }
        foreach (var reference in RejectionOwners(hir))
            if (reference.Domain is { } domain && domain.DeclaringModule == moduleName && ownPrivateTypes.Contains(domain.Name))
                Report(reference.Declaration, reference.Position, domain.Name, reference.Location);
        return diagnostics;
    }

    private readonly record struct RejectionReference(BoundDecl Declaration, SourceLocation Location, string Position, VariantDomain? Domain);

    private static IEnumerable<RejectionReference> RejectionOwners(BoundModule hir)
    {
        var analysis = hir.Analysis;
        var scope = analysis.RejectionScope;
        foreach (var declaration in hir.TargetDeclarations)
        {
            if (declaration is BoundFunctionDecl function)
                foreach (var channel in function.ChannelsIn(scope.Domains).Entries)
                    yield return new(declaration, channel.Written.Location, "rejects clause", channel.Group);
            if (declaration is BoundTypeAliasDecl alias)
                foreach (var check in alias.Checks)
                    yield return new(declaration, check.Rejects.Location, "check rejection",
                        AliasRejectionKinds.KindOf(check, hir.Name, alias, scope)?.Group);
            else if (declaration is BoundRecordDecl record && record.Checks.Length > 0)
                foreach (var check in record.Checks)
                    yield return new(declaration, check.Rejects.Location, "check rejection",
                        AliasRejectionKinds.KindOf(check, hir.Name, record, scope)?.Group);
            var block = declaration switch
            {
                BoundRecordDecl record => record.Transitions,
                BoundUnionDecl union => union.Transitions,
                _ => null,
            };
            if (block is null || block.RefusedDecoration) continue;
            foreach (var payload in TransitionRejections.RejectionPayloads(block))
                yield return new(declaration, payload.Location, "transition rejection", TransitionRejections.ErrorOf(payload, analysis));
            if (block.LentErrorIn(analysis) is { } lent)
                yield return new(declaration, block.Location, "transition rejection", lent);
            foreach (var group in block.Handles)
                if (TransitionRejections.FactChannelPayload(group) is { } decides)
                    yield return new(declaration, decides.Location, "fact rejection", TransitionRejections.FactError(group, analysis));
        }
    }

    private enum ReferenceKind { Type, Function, Declaration }

    /// <summary>Whether <paramref name="module"/> exports a declaration named <paramref name="name"/>: one that
    /// emits public, so a module of another project may use it (ADR-0050).</summary>
    internal static bool Exports(ParsedModule module, string name) =>
        !IsHidden(module, name, ReferenceKind.Declaration, v => !v.EmitsPublic());

    /// <summary>Whether <paramref name="module"/> exports a type named <paramref name="name"/>.</summary>
    internal static bool ExportsType(ParsedModule module, string name) =>
        !IsHidden(module, name, ReferenceKind.Type, v => !v.EmitsPublic());

    internal static bool IsPrivateType(ParsedModule? module, string name) =>
        IsHidden(module, name, ReferenceKind.Type, v => v == Visibility.Private);

    /// <summary>Whether a declaration of that name in <paramref name="module"/> has a visibility that
    /// <paramref name="hidden"/> holds, and for a value reference no namesake reaches past it.</summary>
    private static bool IsHidden(ParsedModule? module, string name, ReferenceKind kind, Func<Visibility, bool> hidden)
    {
        if (module is null || VariantDomains.TryModuleSyntax(module) is not { } syntax) return false;

        var declarations = syntax.Declarations.Where(declaration => string.Equals(
            (kind, declaration) switch
            {
                (ReferenceKind.Type, FunctionDeclarationSyntax) => null,
                (_, FunctionDeclarationSyntax function) => function.Name,
                (ReferenceKind.Function, _) => null,
                _ => VariantDomains.DeclaredTypeName(declaration),
            }, name, StringComparison.Ordinal)).ToList();
        return declarations.Any(declaration => VisibilityOf(declaration) is { } v && hidden(v))
            && (kind != ReferenceKind.Declaration
                || !declarations.Any(declaration => VisibilityOf(declaration) is not { } v || !hidden(v)));
    }

    private static Visibility? VisibilityOf(DeclarationSyntax declaration) => declaration switch
    {
        FunctionDeclarationSyntax or TypeAliasDeclarationSyntax or ShapeDeclarationSyntax or EntityDeclarationSyntax
            or UnionDeclarationSyntax or EnumDeclarationSyntax or ErrorDeclarationSyntax or TraitDeclarationSyntax
            => declaration.Visibility,
        _ => null,
    };
}
