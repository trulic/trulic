using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class VisibilityAnalyzer
{
    public static IReadOnlyList<Diagnostic> PrivateReferences(
        ModuleDecl module, ModuleAnalysis analysis, HashSet<SourceLocation> refusedAt,
        IReadOnlyDictionary<string, ProjectBoundaries.Project>? projectOf = null)
    {
        var typed = analysis.Facts;
        var found = new Dictionary<SourceLocation, Diagnostic>();
        ProjectBoundaries.Project? ownProject = null;
        projectOf?.TryGetValue(module.Name, out ownProject);
        void Refuse(SourceLocation at, string declaringModule, string name, ReferenceKind kind = ReferenceKind.Type)
        {
            if (string.Equals(declaringModule, module.Name, StringComparison.Ordinal)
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
        void RefuseType(AstNode node, BoundType? type)
        {
            switch (type?.Identity)
            {
                case BoundTypeIdentity.Declared declared:
                    Refuse(node.Location, declared.ModuleName, declared.Name);
                    break;
                case BoundTypeIdentity.Case @case:
                    Refuse(node.Location, @case.ModuleName, @case.UnionName);
                    break;
            }
        }

        foreach (var (node, symbol) in typed.ResolvedNames)
        {
            switch (symbol)
            {
                case Symbol.Declaration declaration when node is CallExpr call:
                    if (analysis.AliasCall(call.Target) is { } alias)
                        RefuseType(call.Target, alias.AliasType);
                    else
                        Refuse(call.Target.Location, declaration.Module, declaration.Name, ReferenceKind.Function);
                    break;
                case Symbol.Declaration declaration:
                    Refuse(node.Location, declaration.Module, declaration.Name, ReferenceKind.Declaration);
                    break;
                case Symbol.Variant variant:
                    RefuseType(node, variant.Owner);
                    break;
                case Symbol.Example example:
                    RefuseType(node, example.Owner);
                    break;
                case Symbol.Member { ExampleOwner: { } exampleOwner }:
                    RefuseType(node, exampleOwner);
                    break;
            }
        }
        foreach (var (node, type) in typed.TypedConstructions)
            RefuseType(node, type);
        foreach (var reference in RejectionOwners(module, analysis))
            if (reference.Domain is { DeclaringModule: { } owner } domain)
                Refuse(reference.Written.Location, owner, domain.Name);
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            var judged = RejectionHeads.UnclosedHeads(function, analysis)
                .Select(h => (h.Head, Judged: (HeadJudgment?)RejectionHeads.JudgeUnclosed(h.Form, analysis.RejectionScope)));
            if (ExternContracts.GetEffectiveRejects(function) is null && function.Body is not null)
                judged = judged.Concat(RejectionSites.FindRejectStatements(function.Body)
                    .Select(r => (Head: r.Error, analysis.ClauseFreeReject(r.Error).Judged)));
            foreach (var (head, verdict) in judged)
                if (verdict is { Verdict: HeadVerdict.Resolved, Kind.Group: { DeclaringModule: { } owner } group })
                    Refuse(TypeChecker.BareVariantNameLocation(head), owner, group.Name);
        }
        return [.. found.Values.OrderBy(d => d.Location.Line).ThenBy(d => d.Location.Column)];
    }

    public static IReadOnlyList<Diagnostic> InconsistentVisibility(ModuleDecl module, ModuleAnalysis analysis)
    {
        var diagnostics = new List<Diagnostic>();
        var scope = RejectionScope.For(module, analysis.VisibleModules.ToList());
        void Report(AstNode declaration, string name, string position, string named, SourceLocation at)
        {
            if (VisibilityRules.Of(declaration) is not { } visibility || !visibility.IsImportable())
                return;
            diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.InconsistentVisibility,
                    $"'{name}' is {visibility.DocName()}, but its {position} names the private type '{named}': "
                    + $"a module that reaches '{name}' cannot name '{named}'",
                    DiagnosticSeverity.Error,
                    at)
                {
                    Help = $"write `private` on '{name}' too, or drop `private` from '{named}'",
                });
        }
        void Check(AstNode declaration, string name, string position, TypeRef? type)
        {
            if (type is not null)
                foreach (var (named, at) in OwnPrivateTypes(module, analysis, type))
                    Report(declaration, name, position, named, at);
        }
        void CheckTransitions(AstNode declaration, string name, TransitionsBlock? block)
        {
            if (block is null) return;
            foreach (var entry in block.Entries)
                foreach (var parameter in entry.Params)
                    Check(declaration, name, $"transition '{entry.Name}' parameter '{parameter.Name}'", parameter.Type);
            foreach (var group in block.Handles)
                Check(declaration, name, "fact parameter", group.Union);
        }

        void CheckFields(AstNode declaration, string name, IReadOnlyList<FieldDecl> fields, string? variant = null)
        {
            foreach (var field in fields)
                Check(declaration, name,
                    variant is null ? $"field '{field.Name}'" : $"case '{variant}' field '{field.Name}'",
                    field.Type);
        }

        foreach (var declaration in module.Declarations)
        {
            switch (declaration)
            {
                case FunctionDecl f:
                    foreach (var parameter in f.Params)
                        Check(f, f.Name, $"parameter '{parameter.Name}'", parameter.Type);
                    Check(f, f.Name, "return type", f.ReturnType);
                    foreach (var channel in RejectionChannels.Of(f, scope.Domains).Entries)
                    {
                        foreach (var argument in channel.Written.TypeArgs)
                            Check(f, f.Name, "rejects clause", argument);
                    }
                    break;
                case TypeAliasDecl t:
                    Check(t, t.Name, "base type", t.BaseType);
                    break;
                case ShapeDecl s:
                    CheckFields(s, s.Name, s.Fields);
                    CheckTransitions(s, s.Name, s.Transitions);
                    break;
                case EntityDecl e:
                    CheckFields(e, e.Name, e.Fields);
                    CheckTransitions(e, e.Name, e.Transitions);
                    break;
                case TraitDecl tr:
                    CheckFields(tr, tr.Name, tr.Fields);
                    break;
                case UnionDecl u:
                    foreach (var typeCase in u.TypeCases)
                        Check(u, u.Name, "type case", typeCase);
                    foreach (var variant in u.Variants)
                        CheckFields(u, u.Name, variant.Fields, variant.Name);
                    CheckTransitions(u, u.Name, u.Transitions);
                    break;
                case ErrorDecl er:
                    foreach (var variant in er.Variants)
                        CheckFields(er, er.Name, variant.Fields, variant.Name);
                    break;
            }
        }
        foreach (var reference in RejectionOwners(module, analysis))
            if (reference.Domain is { } domain && domain.DeclaringModule == module.Name && IsHidden(module, domain.Name, ReferenceKind.Type, v => v == Visibility.Private))
                Report(reference.Declaration,
                    VariantDomains.DeclaredTypeName(reference.Declaration) ?? ((FunctionDecl)reference.Declaration).Name,
                    reference.Position, domain.Name, reference.Written.Location);
        return diagnostics;
    }

    private readonly record struct RejectionReference(AstNode Declaration, AstNode Written, string Position, VariantDomain? Domain);

    private static IEnumerable<RejectionReference> RejectionOwners(ModuleDecl module, ModuleAnalysis analysis)
    {
        var scope = RejectionScope.For(module, analysis.VisibleModules.ToList());
        foreach (var declaration in module.Declarations)
        {
            if (declaration is FunctionDecl function)
                foreach (var channel in RejectionChannels.Of(function, scope.Domains).Entries)
                    yield return new(declaration, channel.Written, "rejects clause", channel.Group);
            var checkedType = declaration is TypeAliasDecl alias ? CheckedType.Of(alias) : CheckedType.OfRecord(declaration);
            if (checkedType is not null)
                foreach (var check in checkedType.Checks)
                    yield return new(declaration, check.RejectsExpr, "check rejection",
                        AliasRejectionKinds.KindOf(check, module.Name, checkedType, scope)?.Group);
            var block = declaration switch
            {
                ShapeDecl shape => shape.Transitions,
                EntityDecl entity => entity.Transitions,
                UnionDecl union => union.Transitions,
                _ => null,
            };
            if (block is null) continue;
            foreach (var payload in TransitionRejections.RejectionPayloads(block))
                yield return new(declaration, payload, "transition rejection", TransitionRejections.ErrorOf(payload, analysis));
            if (TransitionRejections.LentError(block, analysis) is { } lent)
                yield return new(declaration, block, "transition rejection", lent);
            // A group's channel is the error its deciding check rejects with.
            foreach (var group in block.Handles)
                if (TransitionRejections.FactChannelPayload(group, analysis.Facts) is { } decides)
                    yield return new(declaration, decides, "fact rejection", TransitionRejections.FactError(group, analysis));
        }
    }

    private static IEnumerable<(string Name, SourceLocation At)> OwnPrivateTypes(
        ModuleDecl module, ModuleAnalysis analysis, TypeRef type)
    {
        var pending = new Stack<BoundType>();
        if (analysis.BindType(type) is { } bound) pending.Push(bound);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            if (next.Identity is BoundTypeIdentity.Declared declared
                && string.Equals(declared.ModuleName, module.Name, StringComparison.Ordinal)
                && IsHidden(module, declared.Name, ReferenceKind.Type, v => v == Visibility.Private))
                yield return (declared.Name, next.Type.Location);
            for (var i = next.TypeArguments.Count - 1; i >= 0; i--)
                pending.Push(next.TypeArguments[i]);
        }
    }

    private enum ReferenceKind { Type, Function, Declaration }

    /// <summary>Whether <paramref name="module"/> exports a declaration named <paramref name="name"/>: one that
    /// emits public, so a module of another project may use it (ADR-0050).</summary>
    internal static bool Exports(ModuleDecl module, string name) =>
        !IsHidden(module, name, ReferenceKind.Declaration, v => !v.EmitsPublic());

    /// <summary>Whether a declaration of that name in <paramref name="module"/> has a visibility that
    /// <paramref name="hidden"/> holds, and for a value reference no namesake reaches past it.</summary>
    private static bool IsHidden(ModuleDecl? module, string name, ReferenceKind kind, Func<Visibility, bool> hidden)
    {
        if (module is null) return false;

        var declarations = module.Declarations.Where(declaration => string.Equals(
            (kind, declaration) switch
            {
                (ReferenceKind.Type, FunctionDecl) => null,
                (_, FunctionDecl function) => function.Name,
                (ReferenceKind.Function, _) => null,
                _ => VariantDomains.DeclaredTypeName(declaration),
            }, name, StringComparison.Ordinal)).ToList();
        return declarations.Any(declaration => VisibilityRules.Of(declaration) is { } v && hidden(v))
            && (kind != ReferenceKind.Declaration
                || !declarations.Any(declaration => VisibilityRules.Of(declaration) is not { } v || !hidden(v)));
    }
}
