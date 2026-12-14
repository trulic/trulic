using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class TransitionDecoration
{
    private readonly record struct SyntaxModuleInfo(string Name, ModuleSyntax Syntax, ModuleDecl? Decl = null);

    private readonly record struct SyntaxGovernor(
        SyntaxModuleInfo Module,
        RecordDeclarationSyntax Host,
        string HostName,
        SyntaxModuleInfo UnionModule,
        UnionDeclarationSyntax Union);

    private static IEnumerable<(UnionDecl Union, IReadOnlyList<TransitionOwnership.Governor> Governors)> Decorations(
        IReadOnlyList<ModuleDecl> modules) =>
        TransitionOwnership.Governors(modules).Values
            .Where(governors => governors[0].Union.Transitions is not null)
            .Select(governors => (governors[0].Union, governors));

    public static IReadOnlyList<ModuleDiagnostic> Check(IReadOnlyList<ModuleDecl> modules)
    {
        var analyses = new UnionAnalyses(modules);
        if (TryCollectSyntax(modules) is { } syntaxes)
        {
            var syntaxDiagnostics = new List<ModuleDiagnostic>(
                RefusalsSyntax(syntaxes, analyses).Select(refusal => new ModuleDiagnostic(refusal.Governor.Module.Name, refusal.Diagnostic)));
            syntaxDiagnostics.AddRange(UndecoratedClauses(syntaxes));
            syntaxDiagnostics.AddRange(UngovernedGraphFields(syntaxes));
            syntaxDiagnostics.AddRange(InheritedCapabilityParameters(syntaxes));
            return syntaxDiagnostics;
        }

        var diagnostics = new List<ModuleDiagnostic>(
            Refusals(modules, analyses).Select(refusal => new ModuleDiagnostic(refusal.Governor.Module.Name, refusal.Diagnostic)));

        var decorated = new HashSet<AstNode>(
            Decorations(modules).SelectMany(d => d.Governors).Select(g => g.Host), ByReference.Instance);
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
            {
                if (decorated.Contains(declaration) || TransitionOwnership.BlockOf(declaration) is not { TargetField: not null } block)
                    continue;
                foreach (var entry in block.Entries.Where(e => e.Clauses is not null))
                    diagnostics.Add(new ModuleDiagnostic(module.Name, new Diagnostic(
                        DiagnosticCodes.UndefinedSymbol,
                        $"transition '{entry.Name}' declares clauses and no arrow, but the type of field '{block.TargetField}' declares no graph of its own to add them to",
                        DiagnosticSeverity.Error,
                        entry.Location)
                    {
                        Help = $"declare the arrows here, `{entry.Name}: From => To`, or give the field's union a `transitions` block",
                    }));
            }
        diagnostics.AddRange(UngovernedGraphFields(modules));
        diagnostics.AddRange(InheritedCapabilityParameters(modules));
        return diagnostics;
    }

    internal static IEnumerable<ModuleDiagnostic> UndecoratedClauses(IReadOnlyList<ModuleSyntax> modules) =>
        UndecoratedClauses(ToSyntaxInfos(modules));

    internal static IEnumerable<ModuleDiagnostic> InheritedCapabilityParameters(IReadOnlyList<ModuleSyntax> modules) =>
        InheritedCapabilityParameters(ToSyntaxInfos(modules));

    internal static IEnumerable<ModuleDiagnostic> UngovernedGraphFields(IReadOnlyList<ModuleSyntax> modules) =>
        UngovernedGraphFields(ToSyntaxInfos(modules));

    private static List<SyntaxModuleInfo>? TryCollectSyntax(IReadOnlyList<ModuleDecl> modules)
    {
        var syntaxes = new List<SyntaxModuleInfo>(modules.Count);
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            if (module.SyntaxTree is not { } tree
                || (tree.Module is not null
                    && (!ReferenceEquals(module.Declarations, tree.Module.Declarations)
                        || !ReferenceEquals(module.Imports, tree.Module.Imports)))
                || ModuleSyntax.Of(tree) is not { } syntax)
            {
                return null;
            }
            for (var j = 0; j < module.Declarations.Count; j++)
                if (module.Declarations[j] is UnionDecl { Transitions.Decorated: true })
                    return null;
            syntaxes.Add(new SyntaxModuleInfo(module.Name, syntax, module));
        }
        return syntaxes;
    }

    private static List<SyntaxModuleInfo> ToSyntaxInfos(IReadOnlyList<ModuleSyntax> modules)
    {
        var result = new List<SyntaxModuleInfo>(modules.Count);
        for (var i = 0; i < modules.Count; i++)
            result.Add(new SyntaxModuleInfo(modules[i].Name ?? "", modules[i]));
        return result;
    }

    private static (Dictionary<string, ModuleSyntax> ByName, Dictionary<ModuleSyntax, SyntaxModuleInfo> BySyntax) BuildSyntaxLookups(
        List<SyntaxModuleInfo> modules)
    {
        var byName = new Dictionary<string, ModuleSyntax>(modules.Count, StringComparer.Ordinal);
        var bySyntax = new Dictionary<ModuleSyntax, SyntaxModuleInfo>(modules.Count);
        foreach (var module in modules)
        {
            if (!byName.ContainsKey(module.Name))
                byName[module.Name] = module.Syntax;
            if (!bySyntax.ContainsKey(module.Syntax))
                bySyntax[module.Syntax] = module;
        }
        return (byName, bySyntax);
    }

    private static (SyntaxModuleInfo Module, UnionDeclarationSyntax Union)? SyntaxUnionNamed(
        SyntaxModuleInfo module,
        string typeName,
        Dictionary<string, ModuleSyntax> syntaxLookup,
        Dictionary<ModuleSyntax, SyntaxModuleInfo> bySyntax)
    {
        var dot = typeName.LastIndexOf('.');
        var simple = dot >= 0 ? typeName.Substring(dot + 1) : typeName;
        if (TransitionOwnership.TypeDeclaringModule(module.Syntax, simple, syntaxLookup) is not { } declaring
            || !bySyntax.TryGetValue(declaring, out var declaringInfo))
            return null;
        foreach (var decl in declaring.Declarations)
            if (string.Equals(TransitionOwnership.DeclaredTypeName(decl), simple, StringComparison.Ordinal))
                return decl is UnionDeclarationSyntax union ? (declaringInfo, union) : null;
        return null;
    }

    private static Dictionary<string, List<SyntaxGovernor>> SyntaxGovernors(List<SyntaxModuleInfo> modules)
    {
        var (syntaxLookup, bySyntax) = BuildSyntaxLookups(modules);
        var byUnion = new Dictionary<string, List<SyntaxGovernor>>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            foreach (var declaration in module.Syntax.Declarations)
            {
                if (declaration is not RecordDeclarationSyntax record
                    || record.Name is not { } hostName
                    || record.Transitions is not { TargetField: { } targetField })
                {
                    continue;
                }
                var field = record.Fields.FirstOrDefault(f => string.Equals(f.Name, targetField, StringComparison.Ordinal));
                if (field?.Type?.Name is not { Length: > 0 } typeName
                    || SyntaxUnionNamed(module, typeName, syntaxLookup, bySyntax) is not { } governed
                    || governed.Union.Name is not { } unionName)
                {
                    continue;
                }
                var key = governed.Module.Name + "." + unionName;
                if (!byUnion.TryGetValue(key, out var list))
                    byUnion[key] = list = [];
                list.Add(new SyntaxGovernor(module, record, hostName, governed.Module, governed.Union));
            }
        }
        return byUnion;
    }

    private static IEnumerable<(UnionDeclarationSyntax Union, List<SyntaxGovernor> Governors)> SyntaxDecorations(
        List<SyntaxModuleInfo> modules)
    {
        foreach (var governors in SyntaxGovernors(modules).Values)
            if (governors[0].Union.Transitions is not null)
                yield return (governors[0].Union, governors);
    }

    private static IEnumerable<ModuleDiagnostic> UndecoratedClauses(List<SyntaxModuleInfo> modules)
    {
        var decorated = new HashSet<RecordDeclarationSyntax>(
            SyntaxDecorations(modules).SelectMany(d => d.Governors).Select(g => g.Host));
        foreach (var module in modules)
            foreach (var declaration in module.Syntax.Declarations)
            {
                if (declaration is not RecordDeclarationSyntax record
                    || decorated.Contains(record)
                    || record.Transitions is not { TargetField: not null } block)
                {
                    continue;
                }
                foreach (var entry in block.Entries)
                {
                    if (entry.Clauses is null)
                        continue;
                    var entryName = entry.Name ?? "";
                    yield return new ModuleDiagnostic(module.Name, new Diagnostic(
                        DiagnosticCodes.UndefinedSymbol,
                        $"transition '{entryName}' declares clauses and no arrow, but the type of field '{block.TargetField}' declares no graph of its own to add them to",
                        DiagnosticSeverity.Error,
                        entry.Location)
                    {
                        Help = $"declare the arrows here, `{entryName}: From => To`, or give the field's union a `transitions` block",
                    });
                }
            }
    }

    // Keep the block so later passes can report its other errors.
    private static IEnumerable<ModuleDiagnostic> InheritedCapabilityParameters(List<SyntaxModuleInfo> modules)
    {
        foreach (var (union, governors) in SyntaxDecorations(modules))
        {
            var graph = union.Transitions!;
            var unionName = union.Name ?? "";
            var governor = governors[0];
            var block = governor.Host.Transitions!;
            var capabilities = graph.Capabilities.Except(block.Capabilities, StringComparer.Ordinal)
                .ToLookup(CSharpSpelling.CapabilityReference, StringComparer.Ordinal);

            foreach (var entry in block.Entries)
            {
                if (entry.Clauses is null || entry.Name is not { } entryName
                    || !graph.Entries.Any(d => string.Equals(d.Name, entryName, StringComparison.Ordinal) && !d.IsCreation))
                {
                    continue;
                }
                foreach (var parameters in entry.Params.Where(p => p.Name is not null).GroupBy(p => p.Name!, StringComparer.Ordinal))
                {
                    var name = CSharpSpelling.EscapeCSharpIdentifier(parameters.Key);
                    foreach (var capability in capabilities[name])
                        yield return new ModuleDiagnostic(governor.Module.Name, new Diagnostic(
                            DiagnosticCodes.DuplicateDeclaration,
                            $"Transition '{entryName}' already takes the capability '{capability}' of union '{unionName}' as '{name}'. Rename this parameter.",
                            DiagnosticSeverity.Error,
                            parameters.First().Location));
                }
            }

            var addedCapabilities = block.Capabilities.Where(Capabilities.Declared.Contains)
                .Except(graph.Capabilities, StringComparer.Ordinal)
                .ToLookup(CSharpSpelling.CapabilityReference, StringComparer.Ordinal);
            if (addedCapabilities.Count > 0)
            {
                var reported = new HashSet<(string Entry, string Name, string Capability)>();
                foreach (var entry in graph.Entries)
                {
                    if (entry.IsCreation || entry.Name is not { } entryName)
                        continue;
                    foreach (var parameters in entry.Params.Where(p => p.Name is not null).GroupBy(p => p.Name!, StringComparer.Ordinal))
                    {
                        var name = CSharpSpelling.EscapeCSharpIdentifier(parameters.Key);
                        foreach (var capability in addedCapabilities[name])
                            if (reported.Add((entryName, name, capability)))
                                yield return new ModuleDiagnostic(governor.UnionModule.Name, new Diagnostic(
                                    DiagnosticCodes.DuplicateDeclaration,
                                    $"Transition '{entryName}' of union '{unionName}' already takes a parameter named '{parameters.Key}', "
                                        + $"which collides with the capability '{capability}' of {KindOf(governor.Host)} '{governor.HostName}' as '{name}'. Rename this parameter.",
                                    DiagnosticSeverity.Error,
                                    parameters.First().Location));
                    }
                }
            }
        }
    }

    private static IEnumerable<(SyntaxGovernor Governor, Diagnostic Diagnostic)> RefusalsSyntax(
        List<SyntaxModuleInfo> modules, UnionAnalyses analyses)
    {
        var (syntaxLookup, bySyntax) = BuildSyntaxLookups(modules);
        foreach (var (union, governors) in SyntaxDecorations(modules))
            for (var index = 0; index < governors.Count; index++)
                foreach (var diagnostic in RefusalsSyntax(union, governors, index, syntaxLookup, bySyntax, analyses))
                    yield return (governors[index], diagnostic);
    }

    private static IEnumerable<Diagnostic> RefusalsSyntax(
        UnionDeclarationSyntax union,
        List<SyntaxGovernor> governors,
        int index,
        Dictionary<string, ModuleSyntax> syntaxLookup,
        Dictionary<ModuleSyntax, SyntaxModuleInfo> bySyntax,
        UnionAnalyses analyses)
    {
        static Diagnostic Error(string code, string message, SourceLocation location, string? help = null) =>
            new(code, message, DiagnosticSeverity.Error, location) { Help = help };

        var graph = union.Transitions!;
        var unionName = union.Name ?? "";
        var governor = governors[index];
        var block = governor.Host.Transitions!;
        var owner = $"{KindOf(governor.Host)} '{governor.HostName}'";
        if (index > 0)
        {
            yield return Error(DiagnosticCodes.DuplicateDeclaration,
                $"union '{unionName}' is already decorated by {KindOf(governors[0].Host)} '{governors[0].HostName}'; "
                    + $"the `transitions on {block.TargetField}` block of {owner} adds clauses to the same graph a second time",
                block.Location,
                "keep one shape's or entity's block over the union, and move these clauses there");
            yield break;
        }
        var transitions = graph.Entries
            .Where(e => e.Name is not null)
            .GroupBy(e => e.Name!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        if (block.InitState is not null)
            yield return Error(DiagnosticCodes.DuplicateDeclaration,
                $"`init` in the `transitions on {block.TargetField}` block of {owner}: union '{unionName}' declares its graph, entry included, in its own `transitions` block, so this block adds clauses only",
                block.Node.ChildNode(SyntaxKind.InitState)?.Location ?? block.Location,
                $"declare the entry in union '{unionName}'");
        foreach (var claim in block.Never)
            yield return Error(DiagnosticCodes.DuplicateDeclaration,
                $"`never` in the `transitions on {block.TargetField}` block of {owner}: union '{unionName}' declares its graph in its own `transitions` block, so this block adds clauses only",
                claim.Node.Parent?.Kind == SyntaxKind.NeverBlock ? claim.Node.Parent.Location : claim.Location,
                $"state the claim in union '{unionName}'");
        foreach (var group in block.Handles)
            foreach (var fact in group.Facts)
            {
                var factName = TransitionPatterns.StateName(fact.HeadPattern) ?? "";
                var groupUnion = group.Union?.Format() ?? "";
                foreach (var arrow in fact.Arrows.Where(arrow => arrow.TargetVariant is not null))
                    yield return Error(DiagnosticCodes.DuplicateDeclaration,
                        $"fact '{factName}' of `{groupUnion}` in the `transitions on {block.TargetField}` block of {owner} enters a state, "
                            + $"but union '{unionName}' declares its graph in its own `transitions` block; this block adds clauses only, "
                            + "and a fact that enters a state is an arrow of that graph",
                        arrow.Location,
                        $"keep the state here (`=> unchanged`, or `=> with {{ ... }}`), or give union '{unionName}' a transition "
                            + "for the move and call it from the code that takes the fact");
            }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in block.Entries)
        {
            var entryName = entry.Name ?? "";
            if (entry.Clauses is null)
            {
                yield return Error(DiagnosticCodes.DuplicateDeclaration,
                    $"transition '{entryName}' in the `transitions on {block.TargetField}` block of {owner} declares an arrow, "
                        + $"but union '{unionName}' declares its graph in its own `transitions` block; this block adds clauses only",
                    entry.Location,
                    $"write `{entryName}` with its `check` and `with` clauses and no arrow, or move the arrow to union '{unionName}'");
                continue;
            }
            if (!seen.Add(entryName))
            {
                yield return Error(DiagnosticCodes.DuplicateDeclaration,
                    $"transition '{entryName}' is given clauses twice in the `transitions on {block.TargetField}` block of {owner}",
                    entry.Location,
                    "merge the two into one");
                continue;
            }
            if (!transitions.TryGetValue(entryName, out var declared))
            {
                yield return Error(DiagnosticCodes.UndefinedSymbol,
                    $"'{entryName}' names no transition of union '{unionName}', whose block declares "
                        + (graph.Entries.Count == 0 ? "none" : string.Join(", ", transitions.Keys.Select(n => $"`{n}`"))),
                    entry.Location);
                continue;
            }
            if (declared.All(overload => overload.IsCreation))
            {
                yield return Error(DiagnosticCodes.CreationArrowNotAllowed,
                    $"transition '{entryName}' of union '{unionName}' enters from `init`, and a shape's or an entity's block holds no creation transition; "
                        + $"{owner} gives it no clauses",
                    entry.Location);
                continue;
            }
            foreach (var parameter in entry.Params.Where(p => p.Name is not null
                && declared.Any(overload => !overload.IsCreation
                    && overload.Params.Any(q => string.Equals(q.Name, p.Name, StringComparison.Ordinal)))))
                yield return Error(DiagnosticCodes.DuplicateDeclaration,
                    $"parameter '{parameter.Name}' of transition '{entryName}' is already a parameter of the transition in union '{unionName}'; "
                        + "the shape's parameters follow the union's, so each name is taken once",
                    parameter.Location,
                    "rename the shape's parameter");
        }

        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (entryName, what, typeName, lentFrom) in LentTypeNamesSyntax(graph.Entries, analyses, governor.UnionModule))
        {
            var dot = typeName.LastIndexOf('.');
            var simple = dot >= 0 ? typeName.Substring(dot + 1) : typeName;
            var declaringName = lentFrom;
            if (declaringName is null)
            {
                var unionOwn = TransitionOwnership.ResolveTypeOwnership(governor.UnionModule.Syntax, simple, syntaxLookup);
                if (unionOwn.IsAccessible && unionOwn.Declaring is { } unionDeclaring
                    && bySyntax.TryGetValue(unionDeclaring, out var declaringInfo))
                    declaringName = declaringInfo.Name;
            }
            if (declaringName is null)
                continue;
            var ownership = TransitionOwnership.ResolveTypeOwnership(governor.Module.Syntax, simple, syntaxLookup);
            if (ownership.HasVisibleContest)
                continue;
            var seenThere = ownership.IsAccessible && ownership.Declaring is { } seenSyntax
                && bySyntax.TryGetValue(seenSyntax, out var seenInfo)
                ? seenInfo.Name
                : null;
            if (seenThere == declaringName || lentFrom is not null && seenThere is null || !reported.Add(simple))
                continue;
            yield return Error(DiagnosticCodes.UndefinedType,
                $"the `transitions on {block.TargetField}` block of {owner} takes over transition '{entryName}' of union '{unionName}', "
                    + $"whose {what} {(lentFrom is null ? "names" : "rejects with")} '{simple}' of module '{declaringName}'; "
                    + (seenThere is null
                        ? $"module '{governor.Module.Name}' does not import it, and the shape's entries name it"
                        : $"in module '{governor.Module.Name}' '{simple}' is the one module '{seenThere}' declares"),
                block.Location,
                lentFrom is null
                    ? $"import it: `import {declaringName} {{ {simple} }}`"
                    : seenThere == governor.Module.Name
                        ? $"rename the '{simple}' module '{governor.Module.Name}' declares"
                        : $"import only the names you use from '{seenThere}', leaving out '{simple}'");
        }
    }

    private static IEnumerable<(string EntryName, string What, string TypeName, string? LentFrom)> LentTypeNamesSyntax(
        IReadOnlyList<TransitionSyntax> entries,
        UnionAnalyses analyses,
        SyntaxModuleInfo unionModule)
    {
        static IEnumerable<string> Names(TypeReferenceSyntax type)
        {
            if (type.Name is { Length: > 0 } name)
                yield return name;
            foreach (var arg in type.TypeArgs)
                foreach (var nested in Names(arg))
                    yield return nested;
        }
        foreach (var entry in entries)
        {
            var entryName = entry.Name ?? "";
            if (!entry.IsCreation)
                foreach (var parameter in entry.Params)
                    if (parameter.Type is { } paramType)
                        foreach (var name in Names(paramType))
                            yield return (entryName, $"parameter '{parameter.Name ?? ""}'", name, null);
            foreach (var arrow in entry.Arrows)
                foreach (var check in arrow.Checks)
                {
                    if (check.RejectsExpr is not { } payload)
                        continue;
                    var what = $"`rejects {SyntaxSpelling.Spell(payload)}`";
                    if (TransitionRejections.ErrorUnionOf(payload) is { } name)
                        yield return (entryName, what, name, null);
                    else if (unionModule.Decl is { } unionDecl
                        && unionDecl.SyntaxTree?.AstMap?.AstOf(payload.Node) is { } astPayload
                        && TransitionRejections.ErrorOf(astPayload, analyses.For(unionDecl)) is { DeclaringModule: { } module } error)
                        yield return (entryName, what, error.Name, module);
                }
            if (entry.OtherwiseRejects is { } otherwise)
            {
                var what = $"`rejects {SyntaxSpelling.Spell(otherwise)}`";
                if (TransitionRejections.ErrorUnionOf(otherwise) is { } name)
                    yield return (entryName, what, name, null);
                else if (unionModule.Decl is { } unionDecl
                    && unionDecl.SyntaxTree?.AstMap?.AstOf(otherwise.Node) is { } astOtherwise
                    && TransitionRejections.ErrorOf(astOtherwise, analyses.For(unionDecl)) is { DeclaringModule: { } module } error)
                    yield return (entryName, what, error.Name, module);
            }
        }
    }

    private static IEnumerable<ModuleDiagnostic> UngovernedGraphFields(List<SyntaxModuleInfo> modules)
    {
        var (syntaxLookup, bySyntax) = BuildSyntaxLookups(modules);
        var decorated = new HashSet<string>(SyntaxGovernors(modules).Keys, StringComparer.Ordinal);
        foreach (var module in modules)
            foreach (var declaration in module.Syntax.Declarations)
            {
                if (declaration is not RecordDeclarationSyntax record)
                    continue;
                var block = record.Transitions;
                foreach (var field in record.Fields)
                {
                    if (field.Name is not { } fieldName
                        || field.Type is not { TypeArgs.Count: 0, Name: { Length: > 0 } typeName }
                        || string.Equals(fieldName, block?.TargetField, StringComparison.Ordinal)
                        || SyntaxUnionNamed(module, typeName, syntaxLookup, bySyntax) is not { } held
                        || held.Union.Transitions is null
                        || held.Union.Name is not { } unionName
                        || decorated.Contains(held.Module.Name + "." + unionName))
                    {
                        continue;
                    }
                    yield return new ModuleDiagnostic(module.Name, new Diagnostic(
                        DiagnosticCodes.UngovernedGraphField,
                        $"field '{fieldName}' of {KindOf(record)} '{record.Name ?? ""}' holds union '{unionName}', "
                            + $"whose `transitions` block declares its graph, but no `transitions on {fieldName}` block governs it: "
                            + "a `with` update can set it to any state",
                        DiagnosticSeverity.Info,
                        field.Location)
                    {
                        Help = $"add `transitions on {fieldName} {{ }}`: the field then moves only along the union's arrows, "
                            + "and the block may add `check` and `with` clauses to them",
                    });
                }
            }
    }

    // Keep the block so later passes can report its other errors.
    private static IEnumerable<ModuleDiagnostic> InheritedCapabilityParameters(IReadOnlyList<ModuleDecl> modules)
    {
        foreach (var (union, governors) in Decorations(modules))
        {
            var graph = union.Transitions!;
            if (graph.Decorated)
                continue;
            var governor = governors[0];
            var block = TransitionOwnership.BlockOf(governor.Host)!;
            var capabilities = graph.Capabilities.Except(block.Capabilities, StringComparer.Ordinal)
                .ToLookup(CSharpSpelling.CapabilityReference, StringComparer.Ordinal);

            foreach (var entry in block.Entries.Where(e => e.Clauses is not null
                && graph.Entries.Any(d => d.Name == e.Name && !d.IsCreation)))
                foreach (var parameters in entry.Params.GroupBy(p => p.Name, StringComparer.Ordinal))
                {
                    var name = CSharpSpelling.EscapeCSharpIdentifier(parameters.Key);
                    foreach (var capability in capabilities[name])
                        yield return new ModuleDiagnostic(governor.Module.Name, new Diagnostic(
                            DiagnosticCodes.DuplicateDeclaration,
                            $"Transition '{entry.Name}' already takes the capability '{capability}' of union '{union.Name}' as '{name}'. Rename this parameter.",
                            DiagnosticSeverity.Error,
                            parameters.First().Location));
                }

            var addedCapabilities = block.Capabilities.Where(Capabilities.Declared.Contains)
                .Except(graph.Capabilities, StringComparer.Ordinal)
                .ToLookup(CSharpSpelling.CapabilityReference, StringComparer.Ordinal);
            if (addedCapabilities.Count > 0)
            {
                var reported = new HashSet<(string Entry, string Name, string Capability)>();
                foreach (var entry in graph.Entries.Where(d => !d.IsCreation))
                    foreach (var parameters in entry.Params.GroupBy(p => p.Name, StringComparer.Ordinal))
                    {
                        var name = CSharpSpelling.EscapeCSharpIdentifier(parameters.Key);
                        foreach (var capability in addedCapabilities[name])
                            if (reported.Add((entry.Name, name, capability)))
                                yield return new ModuleDiagnostic(governor.UnionModule.Name, new Diagnostic(
                                    DiagnosticCodes.DuplicateDeclaration,
                                    $"Transition '{entry.Name}' of union '{union.Name}' already takes a parameter named '{parameters.Key}', "
                                        + $"which collides with the capability '{capability}' of {KindOf(governor.Host)} '{governor.HostName}' as '{name}'. Rename this parameter.",
                                    DiagnosticSeverity.Error,
                                    parameters.First().Location));
                    }
            }
        }
    }

    private static IEnumerable<(TransitionOwnership.Governor Governor, Diagnostic Diagnostic)> Refusals(
        IReadOnlyList<ModuleDecl> modules, UnionAnalyses analyses)
    {
        var lookup = ModuleVisibility.BuildModuleLookup(modules);
        foreach (var (union, governors) in Decorations(modules))
        {
            if (union.Transitions!.Decorated)
                continue;
            for (var index = 0; index < governors.Count; index++)
                foreach (var diagnostic in Refusals(union, governors, index, lookup, analyses))
                    yield return (governors[index], diagnostic);
        }
    }

    private static IEnumerable<Diagnostic> Refusals(
        UnionDecl union,
        IReadOnlyList<TransitionOwnership.Governor> governors,
        int index,
        IReadOnlyDictionary<string, ModuleDecl> lookup,
        UnionAnalyses analyses)
    {
        static Diagnostic Error(string code, string message, SourceLocation location, string? help = null) =>
            new(code, message, DiagnosticSeverity.Error, location) { Help = help };

        var graph = union.Transitions!;
        var governor = governors[index];
        var block = TransitionOwnership.BlockOf(governor.Host)!;
        var owner = $"{KindOf(governor.Host)} '{governor.HostName}'";
        if (index > 0)
        {
            yield return Error(DiagnosticCodes.DuplicateDeclaration,
                $"union '{union.Name}' is already decorated by {KindOf(governors[0].Host)} '{governors[0].HostName}'; "
                    + $"the `transitions on {block.TargetField}` block of {owner} adds clauses to the same graph a second time",
                block.Location,
                "keep one shape's or entity's block over the union, and move these clauses there");
            yield break;
        }
        var transitions = graph.Entries.GroupBy(e => e.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        if (block.InitState is not null)
            yield return Error(DiagnosticCodes.DuplicateDeclaration,
                $"`init` in the `transitions on {block.TargetField}` block of {owner}: union '{union.Name}' declares its graph, entry included, in its own `transitions` block, so this block adds clauses only",
                block.InitLocation ?? block.Location,
                $"declare the entry in union '{union.Name}'");
        foreach (var claim in block.Never)
            yield return Error(DiagnosticCodes.DuplicateDeclaration,
                $"`never` in the `transitions on {block.TargetField}` block of {owner}: union '{union.Name}' declares its graph in its own `transitions` block, so this block adds clauses only",
                claim.HeaderLocation ?? claim.Location,
                $"state the claim in union '{union.Name}'");
        foreach (var group in block.Handles)
            foreach (var fact in group.Facts)
                foreach (var arrow in fact.Arrows.Where(arrow => arrow.TargetVariant is not null))
                    yield return Error(DiagnosticCodes.DuplicateDeclaration,
                        $"fact '{fact.Name}' of `{group.Union.Format()}` in the `transitions on {block.TargetField}` block of {owner} enters a state, "
                            + $"but union '{union.Name}' declares its graph in its own `transitions` block; this block adds clauses only, "
                            + "and a fact that enters a state is an arrow of that graph",
                        arrow.Location,
                        $"keep the state here (`=> unchanged`, or `=> with {{ ... }}`), or give union '{union.Name}' a transition "
                            + "for the move and call it from the code that takes the fact");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in block.Entries)
        {
            if (entry.Clauses is null)
            {
                yield return Error(DiagnosticCodes.DuplicateDeclaration,
                    $"transition '{entry.Name}' in the `transitions on {block.TargetField}` block of {owner} declares an arrow, "
                        + $"but union '{union.Name}' declares its graph in its own `transitions` block; this block adds clauses only",
                    entry.Location,
                    $"write `{entry.Name}` with its `check` and `with` clauses and no arrow, or move the arrow to union '{union.Name}'");
                continue;
            }
            if (!seen.Add(entry.Name))
            {
                yield return Error(DiagnosticCodes.DuplicateDeclaration,
                    $"transition '{entry.Name}' is given clauses twice in the `transitions on {block.TargetField}` block of {owner}",
                    entry.Location,
                    "merge the two into one");
                continue;
            }
            if (!transitions.TryGetValue(entry.Name, out var declared))
            {
                yield return Error(DiagnosticCodes.UndefinedSymbol,
                    $"'{entry.Name}' names no transition of union '{union.Name}', whose block declares "
                        + (graph.Entries.Count == 0 ? "none" : string.Join(", ", transitions.Keys.Select(n => $"`{n}`"))),
                    entry.Location);
                continue;
            }
            if (declared.All(overload => overload.IsCreation))
            {
                yield return Error(DiagnosticCodes.CreationArrowNotAllowed,
                    $"transition '{entry.Name}' of union '{union.Name}' enters from `init`, and a shape's or an entity's block holds no creation transition; "
                        + $"{owner} gives it no clauses",
                    entry.Location);
                continue;
            }
            foreach (var parameter in entry.Params.Where(p => declared.Any(overload => !overload.IsCreation && overload.Params.Any(q => q.Name == p.Name))))
                yield return Error(DiagnosticCodes.DuplicateDeclaration,
                    $"parameter '{parameter.Name}' of transition '{entry.Name}' is already a parameter of the transition in union '{union.Name}'; "
                        + "the shape's parameters follow the union's, so each name is taken once",
                    parameter.Location,
                    "rename the shape's parameter");
        }

        var syntaxGraph = governor.UnionModule.SyntaxTree is { } unionTree
            && (unionTree.Module is null
                || ReferenceEquals(governor.UnionModule.Declarations, unionTree.Module.Declarations))
            && ModuleSyntax.Of(unionTree) is { } syntaxUnionModule
            ? syntaxUnionModule.Declarations.OfType<UnionDeclarationSyntax>()
                .FirstOrDefault(u => string.Equals(u.Name, union.Name, StringComparison.Ordinal))?.Transitions
            : null;
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (entry, what, typeName, lentFrom) in LentTypeNames(graph.Entries, analyses, governor.UnionModule, syntaxGraph))
        {
            var dot = typeName.LastIndexOf('.');
            var simple = dot >= 0 ? typeName.Substring(dot + 1) : typeName;
            var declaringName = lentFrom ?? VariantDomains.VisibleTypeDeclaringModule(governor.UnionModule, simple, lookup)?.Name;
            if (declaringName is null)
                continue;
            var ownership = VariantDomains.ResolveTypeOwnership(governor.Module, simple, lookup);
            if (ownership.HasVisibleContest)
                continue;
            var seenThere = ownership.IsAccessible ? ownership.Declaring : null;
            if (seenThere?.Name == declaringName || lentFrom is not null && seenThere is null || !reported.Add(simple))
                continue;
            yield return Error(DiagnosticCodes.UndefinedType,
                $"the `transitions on {block.TargetField}` block of {owner} takes over transition '{entry.Name}' of union '{union.Name}', "
                    + $"whose {what} {(lentFrom is null ? "names" : "rejects with")} '{simple}' of module '{declaringName}'; "
                    + (seenThere is null
                        ? $"module '{governor.Module.Name}' does not import it, and the shape's entries name it"
                        : $"in module '{governor.Module.Name}' '{simple}' is the one module '{seenThere.Name}' declares"),
                block.Location,
                lentFrom is null
                    ? $"import it: `import {declaringName} {{ {simple} }}`"
                    : seenThere!.Name == governor.Module.Name
                        ? $"rename the '{simple}' module '{governor.Module.Name}' declares"
                        : $"import only the names you use from '{seenThere.Name}', leaving out '{simple}'");
        }

    }

    private static IEnumerable<(TransitionEntry Entry, string What, string TypeName, string? LentFrom)> LentTypeNames(
        IReadOnlyList<TransitionEntry> entries,
        UnionAnalyses analyses,
        ModuleDecl unionModule,
        TransitionsBlockSyntax? syntaxGraph)
    {
        static IEnumerable<string> Names(TypeRef type) => type.TypeArgs.SelectMany(Names).Prepend(type.Name);
        for (var entryIndex = 0; entryIndex < entries.Count; entryIndex++)
        {
            var entry = entries[entryIndex];
            var syntaxEntry = syntaxGraph is not null
                && entryIndex < syntaxGraph.Entries.Count
                && string.Equals(syntaxGraph.Entries[entryIndex].Name, entry.Name, StringComparison.Ordinal)
                ? syntaxGraph.Entries[entryIndex]
                : null;
            if (!entry.IsCreation)
                foreach (var parameter in entry.Params)
                    foreach (var name in Names(parameter.Type))
                        yield return (entry, $"parameter '{parameter.Name}'", name, null);
            for (var arrowIndex = 0; arrowIndex < entry.Arrows.Count; arrowIndex++)
            {
                var arrow = entry.Arrows[arrowIndex];
                var syntaxArrow = syntaxEntry is not null && arrowIndex < syntaxEntry.Arrows.Count
                    ? syntaxEntry.Arrows[arrowIndex]
                    : null;
                for (var checkIndex = 0; checkIndex < arrow.Checks.Count; checkIndex++)
                {
                    var payload = arrow.Checks[checkIndex].RejectsExpr;
                    var syntaxPayload = syntaxArrow is not null && checkIndex < syntaxArrow.Checks.Count
                        ? syntaxArrow.Checks[checkIndex].RejectsExpr
                        : null;
                    var what = $"`rejects {SpellPayload(payload, syntaxPayload, unionModule.SyntaxTree?.AstMap)}`";
                    if (TransitionRejections.ErrorUnionOf(payload) is { } name)
                        yield return (entry, what, name, null);
                    else if (TransitionRejections.ErrorOf(payload, analyses.For(unionModule)) is { DeclaringModule: { } module } error)
                        yield return (entry, what, error.Name, module);
                }
            }
            if (entry.OtherwiseRejects is { } otherwise)
            {
                var what = $"`rejects {SpellPayload(otherwise, syntaxEntry?.OtherwiseRejects, unionModule.SyntaxTree?.AstMap)}`";
                if (TransitionRejections.ErrorUnionOf(otherwise) is { } name)
                    yield return (entry, what, name, null);
                else if (TransitionRejections.ErrorOf(otherwise, analyses.For(unionModule)) is { DeclaringModule: { } module } error)
                    yield return (entry, what, error.Name, module);
            }
        }
    }

    private static string SpellPayload(AstNode payload, SyntaxView? syntaxPayload, AstSyntaxMap? astMap) =>
        syntaxPayload is not null && syntaxPayload.Location == payload.Location
            ? SyntaxSpelling.Spell(syntaxPayload)
            : astMap is not null
              && astMap.NodeOf(payload) is { } syntaxNode
              && !astMap.IsDesugared(payload)
              && SyntaxSpelling.Spells(syntaxNode.Kind)
                ? SyntaxSpelling.Spell(syntaxNode)
                : Syntax.TrulicExpressionFormatter.Format(payload);

    private sealed class UnionAnalyses(IReadOnlyList<ModuleDecl> modules)
    {
        private readonly Dictionary<ModuleDecl, ModuleAnalysis> _built = new(ModuleReference.Instance);

        public ModuleAnalysis For(ModuleDecl module)
        {
            if (!_built.TryGetValue(module, out var analysis))
                _built[module] = analysis = ModuleAnalysis.BuildWithoutFold(module, modules);
            return analysis;
        }

        private sealed class ModuleReference : IEqualityComparer<ModuleDecl>
        {
            public static readonly ModuleReference Instance = new();
            public bool Equals(ModuleDecl? x, ModuleDecl? y) => ReferenceEquals(x, y);
            public int GetHashCode(ModuleDecl obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }
    }

    private static IEnumerable<ModuleDiagnostic> UngovernedGraphFields(IReadOnlyList<ModuleDecl> modules)
    {
        var lookup = ModuleVisibility.BuildModuleLookup(modules);
        var decorated = new HashSet<string>(TransitionOwnership.Governors(modules).Keys, StringComparer.Ordinal);
        foreach (var module in modules)
            foreach (var declaration in module.Declarations)
            {
                var (fields, block) = declaration switch
                {
                    ShapeDecl s => (s.Fields, s.Transitions),
                    EntityDecl e => (e.Fields, e.Transitions),
                    _ => (null, null),
                };
                if (fields is null)
                    continue;
                foreach (var field in fields)
                {
                    if (field.Type.TypeArgs.Count > 0 || field.Name == block?.TargetField
                        || TransitionOwnership.UnionNamed(module, field.Type.Name, lookup) is not { } held
                        || held.Union.Transitions is null
                        || decorated.Contains(TransitionOwnership.Key(held.Module, held.Union)))
                        continue;
                    yield return new ModuleDiagnostic(module.Name, new Diagnostic(
                        DiagnosticCodes.UngovernedGraphField,
                        $"field '{field.Name}' of {KindOf(declaration)} '{HostName(declaration)}' holds union '{held.Union.Name}', "
                            + $"whose `transitions` block declares its graph, but no `transitions on {field.Name}` block governs it: "
                            + "a `with` update can set it to any state",
                        DiagnosticSeverity.Info,
                        field.Location)
                    {
                        Help = $"add `transitions on {field.Name} {{ }}`: the field then moves only along the union's arrows, "
                            + "and the block may add `check` and `with` clauses to them",
                    });
                }
            }
    }

    /// <summary>How each decorating block of <paramref name="modules"/> folds into the block it decorates.</summary>
    public static TransitionFold Fold(IReadOnlyList<ModuleDecl> modules) =>
        !AnyUnionWithTransitions(modules) ? TransitionFold.Empty : Fold(modules, new UnionAnalyses(modules));

    private static TransitionFold Fold(IReadOnlyList<ModuleDecl> modules, UnionAnalyses analyses)
    {
        var refused = RefusedHosts(modules, analyses);
        return new TransitionFold([.. Decorations(modules)
            .Select(decorated =>
            {
                var union = decorated.Union;
                var unionBlock = union.Transitions!;
                var lends = TransitionRejections.Rejects(unionBlock);
                var lent = lends
                    ? TransitionRejections.BlockError(unionBlock, analyses.For(decorated.Governors[0].UnionModule))
                    : null;
                return new TransitionFold.Union(union, [.. decorated.Governors.Select(governor =>
                {
                    var block = TransitionOwnership.BlockOf(governor.Host)!;
                    var isRefused = refused.Contains(governor.Host);
                    if (isRefused)
                        return new TransitionFold.Decoration(governor, block, true, []);
                    var hasNonCreation = unionBlock.Entries.Any(e => !e.IsCreation);
                    var instance = hasNonCreation ? InstanceArguments(union, governor.Host, block) : null;
                    var transitions = TransitionFold.LentTransitions(unionBlock, block, instance);
                    return new TransitionFold.Decoration(governor, block, false, transitions)
                    {
                        CapabilitiesInForce = [.. unionBlock.Capabilities.Concat(block.Capabilities).Distinct(StringComparer.Ordinal)],
                        HasLentError = lends,
                        LentErrorUnion = lends ? lent?.Name ?? "" : null,
                        LentErrorModule = lent?.DeclaringModule,
                    };
                })]);
            })]);
    }

    private static HashSet<AstNode> RefusedHosts(IReadOnlyList<ModuleDecl> modules, UnionAnalyses analyses)
    {
        if (TryCollectSyntax(modules) is { } syntaxes)
        {
            var mapped = new HashSet<AstNode>(ByReference.Instance);
            var allMapped = true;
            foreach (var refusal in RefusalsSyntax(syntaxes, analyses))
            {
                if (refusal.Governor.Module.Decl?.SyntaxTree?.AstMap?.AstOf(refusal.Governor.Host.Node) is { } astHost)
                    mapped.Add(astHost);
                else
                {
                    allMapped = false;
                    break;
                }
            }
            if (allMapped)
                return mapped;
        }
        return new HashSet<AstNode>(Refusals(modules, analyses).Select(r => r.Governor.Host), ByReference.Instance);
    }

    private static bool AnyUnionWithTransitions(IReadOnlyList<ModuleDecl> modules)
    {
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            if (module.SyntaxTree is { } tree
                && (tree.Module is null || ReferenceEquals(module.Declarations, tree.Module.Declarations))
                && ModuleSyntax.Of(tree) is { } syntax)
            {
                var syntaxDecls = syntax.Declarations;
                for (var j = 0; j < syntaxDecls.Count; j++)
                    if (syntaxDecls[j] is UnionDeclarationSyntax { Transitions: not null })
                        return true;
                continue;
            }
            var decls = module.Declarations;
            for (var j = 0; j < decls.Count; j++)
                if (decls[j] is UnionDecl { Transitions: not null })
                    return true;
        }
        return false;
    }

    /// <summary>The source spans of decorating entries whose clauses apply to more than one union overload.</summary>
    internal static IReadOnlyDictionary<string, IReadOnlyList<(SourceLocation Start, SourceLocation End)>> OverloadedClauseSpans(
        TransitionFold fold)
    {
        var spans = new Dictionary<string, IReadOnlyList<(SourceLocation, SourceLocation)>>(StringComparer.Ordinal);
        foreach (var union in fold.Unions)
        {
            foreach (var decoration in union.Decorations)
            {
                if (decoration.Refused)
                    continue;
                var counts = new Dictionary<TransitionEntry, int>(ByReference.Instance);
                foreach (var lent in decoration.Transitions)
                    if (lent.Decoration is { Clauses: not null } entry)
                        counts[entry] = counts.TryGetValue(entry, out var c) ? c + 1 : 1;
                List<(SourceLocation, SourceLocation)>? own = null;
                foreach (var pair in counts)
                {
                    if (pair.Value <= 1)
                        continue;
                    var entry = pair.Key;
                    var clauses = entry.Clauses!;
                    var end = clauses.Checks.Cast<AstNode>().Concat(clauses.WithUpdates)
                        .Select(node => node.End ?? node.Location)
                        .Aggregate(entry.End ?? entry.Location, (latest, at) => Later.Compare(at, latest) > 0 ? at : latest);
                    own ??= [];
                    own.Add((entry.Location, end));
                }
                if (own is not null)
                {
                    if (spans.TryGetValue(decoration.Governor.Module.Name, out var existing))
                        spans[decoration.Governor.Module.Name] = [.. existing, .. own];
                    else
                        spans[decoration.Governor.Module.Name] = own;
                }
            }
        }
        return spans;
    }

    private static readonly Comparer<SourceLocation> Later = Comparer<SourceLocation>.Create(
        (a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column));

    public static bool Within(SourceLocation at, IReadOnlyList<(SourceLocation Start, SourceLocation End)> spans) =>
        spans.Any(span => Later.Compare(span.Start, at) <= 0 && Later.Compare(at, span.End) <= 0);

    public static SourceLocation SiteOf(TransitionsBlock block, TransitionEntry entry, TransitionArrow arrow) =>
        !arrow.Inherited ? arrow.Location
        : entry.Arrows.Any(a => a.Checks.Count > 0 || a.WithUpdates.Count > 0 || a.Fulfills.Count > 0) ? entry.Location
        : block.Location;

    private static Dictionary<string, TypeRef> InstanceArguments(UnionDecl union, AstNode host, TransitionsBlock block)
    {
        var fields = host switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            _ => [],
        };
        var held = fields.FirstOrDefault(f => f.Name == block.TargetField)?.Type;
        if (union.TypeParams.Count == 0 || held is null || held.TypeArgs.Count != union.TypeParams.Count)
            return new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        return union.TypeParams.Zip(held.TypeArgs, (name, argument) => (name, argument))
            .ToDictionary(pair => pair.name, pair => pair.argument, StringComparer.Ordinal);
    }

    private static string KindOf(RecordDeclarationSyntax host) => host is EntityDeclarationSyntax ? "entity" : "shape";

    private static string KindOf(AstNode host) => host is EntityDecl ? "entity" : "shape";

    private static string HostName(AstNode host) => host is EntityDecl entity ? entity.Name : ((ShapeDecl)host).Name;

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
