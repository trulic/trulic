using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The two rules of the <c>private</c> modifier (#1247) that another
/// owner does not already state:
/// <list type="bullet">
///   <item><see cref="DiagnosticCodes.PrivateDeclarationImported"/> for a name
///   in this module that the typing pass resolved to another module's private
///   declaration. The symbol table imports no private declaration, and an
///   undefined name it hid already says why (<see cref="SymbolTable.PrivateDeclarationSpelled"/>);
///   this rule refuses the spellings other resolvers reach, such as
///   <c>Lib.Helper(n)</c> under <c>import Probe.Lib</c>.</item>
///   <item><see cref="DiagnosticCodes.InconsistentVisibility"/> for a
///   declaration another module can reach whose surface names a private type
///   of its module.</item>
/// </list>
/// </summary>
internal static class VisibilityAnalyzer
{
    /// <summary>The TRULIC2176 findings of <paramref name="module"/>, less any
    /// at a place in <paramref name="refusedAt"/>, where an error already
    /// stands.</summary>
    public static IReadOnlyList<Diagnostic> PrivateReferences(
        ModuleDecl module, ModuleAnalysis analysis, HashSet<SourceLocation> refusedAt)
    {
        var typed = analysis.Typed;
        var found = new Dictionary<SourceLocation, Diagnostic>();
        void Refuse(SourceLocation at, string declaringModule, string name, ReferenceKind kind = ReferenceKind.Type)
        {
            if (string.Equals(declaringModule, module.Name, StringComparison.Ordinal)
                || refusedAt.Contains(at)
                || found.ContainsKey(at)
                || !IsPrivate(analysis.ModuleNamed(declaringModule), name, kind))
                return;
            found[at] = SymbolTable.PrivateReference(name, declaringModule, at);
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
        // The check or the `reject` of a function with no clause names an
        // alias's or a record's rejection, bare or under its owner, with no
        // typed symbol. A `reject` head the binder reads as a value names none
        // (ModuleAnalysis.ClauseFreeReject).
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

    /// <summary>The TRULIC2177 findings of <paramref name="module"/>: one at
    /// each place where a declaration other modules can reach names a private
    /// type of this module.</summary>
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
            if (reference.Domain is { } domain && domain.DeclaringModule == module.Name && IsPrivate(module, domain.Name))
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
            // A payload that reads a value names the error the value has, not
            // the owner its spelling looks like.
            foreach (var payload in TransitionRejections.RejectionPayloads(block))
                yield return new(declaration, payload, "transition rejection", TransitionRejections.ErrorOf(payload, analysis));
            // The channel a union lends is the declaration its module judged,
            // whatever this module names so.
            if (TransitionRejections.LentError(block, analysis) is { } lent)
                yield return new(declaration, block, "transition rejection", lent);
            // A group's channel is the error its deciding check rejects with.
            foreach (var group in block.Handles)
                if (TransitionRejections.FactChannelPayload(group, analysis.Typed) is { } decides)
                    yield return new(declaration, decides, "fact rejection", TransitionRejections.FactError(group, analysis));
        }
    }

    /// <summary>Each private type of <paramref name="module"/> that
    /// <paramref name="type"/> names, at any depth of its type arguments, by
    /// its name and the place the reference stands.</summary>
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
                && IsPrivate(module, declared.Name))
                yield return (declared.Name, next.Type.Location);
            for (var i = next.TypeArguments.Count - 1; i >= 0; i--)
                pending.Push(next.TypeArguments[i]);
        }
    }

    private enum ReferenceKind { Type, Function, Declaration }

    private static bool IsPrivate(ModuleDecl? module, string name, ReferenceKind kind = ReferenceKind.Type)
    {
        if (module is null) return false;

        // A resolved declaration name can denote either a function or a type.
        // Cross-module resolution gives an importable declaration precedence.
        var declarations = module.Declarations.Where(declaration => string.Equals(
            (kind, declaration) switch
            {
                (ReferenceKind.Type, FunctionDecl) => null,
                (_, FunctionDecl function) => function.Name,
                (ReferenceKind.Function, _) => null,
                _ => VariantDomains.DeclaredTypeName(declaration),
            }, name, StringComparison.Ordinal)).ToList();
        return declarations.Any(declaration => VisibilityRules.Of(declaration) == Visibility.Private)
            && (kind != ReferenceKind.Declaration || !declarations.Any(VisibilityRules.IsImportable));
    }
}
