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
        void Refuse(AstNode node, string declaringModule, string name)
        {
            if (string.Equals(declaringModule, module.Name, StringComparison.Ordinal)
                || refusedAt.Contains(node.Location)
                || found.ContainsKey(node.Location)
                || !IsPrivate(analysis.ModuleNamed(declaringModule), name))
                return;
            found[node.Location] = SymbolTable.PrivateReference(name, declaringModule, node.Location);
        }
        void RefuseType(AstNode node, BoundType? type)
        {
            switch (type?.Identity)
            {
                case BoundTypeIdentity.Declared declared:
                    Refuse(node, declared.ModuleName, declared.Name);
                    break;
                case BoundTypeIdentity.Case @case:
                    Refuse(node, @case.ModuleName, @case.UnionName);
                    break;
            }
        }

        foreach (var (node, symbol) in typed.ResolvedNames)
        {
            switch (symbol)
            {
                case Symbol.Declaration declaration:
                    Refuse(node, declaration.Module, declaration.Name);
                    break;
                case Symbol.Variant variant:
                    RefuseType(node, variant.Owner);
                    break;
                case Symbol.Example example:
                    RefuseType(node, example.Owner);
                    break;
            }
        }
        foreach (var (node, type) in typed.TypedConstructions)
            RefuseType(node, type);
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
        void CheckDomain(AstNode declaration, string name, string position, VariantDomain? domain, SourceLocation at)
        {
            if (domain?.DeclaringModule == module.Name && IsPrivate(module, domain.Name))
                Report(declaration, name, position, domain.Name, at);
        }
        void CheckChecks(AstNode declaration, string name, CheckedType type)
        {
            foreach (var check in type.Checks)
                CheckDomain(declaration, name, "check rejection",
                    AliasRejectionKinds.KindOf(check, module.Name, type, scope)?.Group, check.RejectsExpr.Location);
        }
        void CheckTransitions(AstNode declaration, string name, TransitionsBlock? block)
        {
            if (block is null) return;
            foreach (var entry in block.Entries)
                foreach (var parameter in entry.Params)
                    Check(declaration, name, $"transition '{entry.Name}' parameter '{parameter.Name}'", parameter.Type);
            foreach (var payload in TransitionRejections.RejectionPayloads(block))
                CheckDomain(declaration, name, "transition rejection",
                    RejectionForms.ResolveTarget(payload, TransitionRejections.BlockErrorType(block), scope).Domain,
                    payload.Location);
            if (block.LentErrorUnion is { } lent)
                CheckDomain(declaration, name, "transition rejection",
                    RejectionForms.ErrorDomainFor(lent, scope.Domains), block.Location);
            foreach (var group in block.Handles)
            {
                Check(declaration, name, "fact parameter", group.Union);
                if (group.Rejects is { } rejects)
                    CheckDomain(declaration, name, "fact rejection",
                        RejectionChannels.Resolve(rejects, scope.Domains).Group, rejects.Location);
            }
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
                        CheckDomain(f, f.Name, "rejects clause", channel.Group, channel.Written.Location);
                        foreach (var argument in channel.Written.TypeArgs)
                            Check(f, f.Name, "rejects clause", argument);
                    }
                    break;
                case TypeAliasDecl t:
                    Check(t, t.Name, "base type", t.BaseType);
                    CheckChecks(t, t.Name, CheckedType.Of(t));
                    break;
                case ShapeDecl s:
                    CheckFields(s, s.Name, s.Fields);
                    if (CheckedType.OfRecord(s) is { } checkedShape) CheckChecks(s, s.Name, checkedShape);
                    CheckTransitions(s, s.Name, s.Transitions);
                    break;
                case EntityDecl e:
                    CheckFields(e, e.Name, e.Fields);
                    if (CheckedType.OfRecord(e) is { } checkedEntity) CheckChecks(e, e.Name, checkedEntity);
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
        return diagnostics;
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

    private static bool IsPrivate(ModuleDecl? module, string name) =>
        module is not null
        && module.Declarations.Any(d =>
            VisibilityRules.Of(d) == Visibility.Private
            && string.Equals(VariantDomains.DeclaredTypeName(d) ?? (d as FunctionDecl)?.Name, name, StringComparison.Ordinal));
}
