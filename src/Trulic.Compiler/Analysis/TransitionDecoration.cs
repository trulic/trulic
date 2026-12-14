using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class TransitionDecoration
{
    private readonly record struct SyntaxModuleInfo(string Name, ModuleSyntax Syntax);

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
        var diagnostics = new List<ModuleDiagnostic>(
            Refusals(modules, new UnionAnalyses(modules)).Select(refusal => new ModuleDiagnostic(refusal.Governor.Module.Name, refusal.Diagnostic)));

        if (TryCollectSyntax(modules) is { } syntaxes)
        {
            diagnostics.AddRange(UndecoratedClauses(syntaxes));
            diagnostics.AddRange(UngovernedGraphFields(syntaxes));
            diagnostics.AddRange(InheritedCapabilityParameters(syntaxes));
            return diagnostics;
        }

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
            syntaxes.Add(new SyntaxModuleInfo(module.Name, syntax));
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

    private static Dictionary<string, SyntaxModuleInfo> BuildSyntaxLookup(List<SyntaxModuleInfo> modules)
    {
        var lookup = new Dictionary<string, SyntaxModuleInfo>(modules.Count, StringComparer.Ordinal);
        foreach (var module in modules)
            if (!lookup.ContainsKey(module.Name))
                lookup[module.Name] = module;
        return lookup;
    }

    private static string? SyntaxDeclaredTypeName(DeclarationSyntax declaration) => declaration switch
    {
        ShapeDeclarationSyntax s => s.Name,
        EntityDeclarationSyntax e => e.Name,
        UnionDeclarationSyntax u => u.Name,
        EnumDeclarationSyntax en => en.Name,
        ErrorDeclarationSyntax er => er.Name,
        TraitDeclarationSyntax t => t.Name,
        TypeAliasDeclarationSyntax a => a.Name,
        TagDeclarationSyntax g => g.Name,
        _ => null,
    };

    private static SyntaxModuleInfo? SyntaxTypeDeclaringModule(
        SyntaxModuleInfo owner, string name, Dictionary<string, SyntaxModuleInfo> moduleLookup)
    {
        foreach (var decl in owner.Syntax.Declarations)
            if (string.Equals(SyntaxDeclaredTypeName(decl), name, StringComparison.Ordinal))
                return owner;

        SyntaxModuleInfo? recovery = null;
        var visible = new HashSet<ModuleSyntax>();
        SyntaxModuleInfo? singleVisible = null;
        var inaccessible = new HashSet<ModuleSyntax>();
        SyntaxModuleInfo? singleInaccessible = null;

        foreach (var import in owner.Syntax.Imports)
        {
            if (import.ModulePath is not { } path
                || !moduleLookup.TryGetValue(path, out var imported)
                || ReferenceEquals(imported.Syntax, owner.Syntax)
                || (import.TypeList.Count > 0 && !import.TypeList.Contains(name, StringComparer.Ordinal)))
            {
                continue;
            }
            foreach (var declaration in imported.Syntax.Declarations)
            {
                if (!string.Equals(SyntaxDeclaredTypeName(declaration), name, StringComparison.Ordinal))
                    continue;
                recovery ??= imported;
                if (declaration.Visibility.IsImportable())
                {
                    if (visible.Add(imported.Syntax))
                        singleVisible = imported;
                }
                else
                {
                    if (inaccessible.Add(imported.Syntax))
                        singleInaccessible = imported;
                }
            }
        }

        if (visible.Count == 1) return singleVisible;
        if (visible.Count > 1) return recovery;
        return inaccessible.Count == 1 ? singleInaccessible : recovery;
    }

    private static (SyntaxModuleInfo Module, UnionDeclarationSyntax Union)? SyntaxUnionNamed(
        SyntaxModuleInfo module, string typeName, Dictionary<string, SyntaxModuleInfo> moduleLookup)
    {
        var dot = typeName.LastIndexOf('.');
        var simple = dot >= 0 ? typeName.Substring(dot + 1) : typeName;
        if (SyntaxTypeDeclaringModule(module, simple, moduleLookup) is not { } declaring)
            return null;
        foreach (var decl in declaring.Syntax.Declarations)
            if (string.Equals(SyntaxDeclaredTypeName(decl), simple, StringComparison.Ordinal))
                return decl is UnionDeclarationSyntax union ? (declaring, union) : null;
        return null;
    }

    private static Dictionary<string, List<SyntaxGovernor>> SyntaxGovernors(List<SyntaxModuleInfo> modules)
    {
        var lookup = BuildSyntaxLookup(modules);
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
                    || SyntaxUnionNamed(module, typeName, lookup) is not { } governed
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

    private static IEnumerable<ModuleDiagnostic> UngovernedGraphFields(List<SyntaxModuleInfo> modules)
    {
        var lookup = BuildSyntaxLookup(modules);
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
                        || SyntaxUnionNamed(module, typeName, lookup) is not { } held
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
            var simple = typeName.Contains('.') ? typeName[(typeName.LastIndexOf('.') + 1)..] : typeName;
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
                    var what = $"`rejects {SpellPayload(payload, syntaxPayload)}`";
                    if (TransitionRejections.ErrorUnionOf(payload) is { } name)
                        yield return (entry, what, name, null);
                    else if (TransitionRejections.ErrorOf(payload, analyses.For(unionModule)) is { DeclaringModule: { } module } error)
                        yield return (entry, what, error.Name, module);
                }
            }
            if (entry.OtherwiseRejects is { } otherwise)
            {
                var what = $"`rejects {SpellPayload(otherwise, syntaxEntry?.OtherwiseRejects)}`";
                if (TransitionRejections.ErrorUnionOf(otherwise) is { } name)
                    yield return (entry, what, name, null);
                else if (TransitionRejections.ErrorOf(otherwise, analyses.For(unionModule)) is { DeclaringModule: { } module } error)
                    yield return (entry, what, error.Name, module);
            }
        }
    }

    private static string SpellPayload(AstNode payload, SyntaxView? syntaxPayload) =>
        syntaxPayload is not null && syntaxPayload.Location == payload.Location
            ? SyntaxSpelling.Spell(syntaxPayload)
            : Syntax.TrulicExpressionFormatter.Format(payload);

    private sealed class UnionAnalyses(IReadOnlyList<ModuleDecl> modules)
    {
        private readonly Dictionary<ModuleDecl, ModuleAnalysis> _built = new(ModuleReference.Instance);

        public ModuleAnalysis For(ModuleDecl module)
        {
            if (!_built.TryGetValue(module, out var analysis))
                _built[module] = analysis = ModuleAnalysis.Build(module, modules);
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

    /// <summary>Folds each decorating block of <paramref name="modules"/> into the block it decorates. For the modules
    /// an analysis was passed, this is the fold the analysis typed (<see cref="Remember"/>), so a reader that folds
    /// them reads the nodes the analysis' facts are keyed on.</summary>
    public static IReadOnlyList<ModuleDecl> Expand(IReadOnlyList<ModuleDecl> modules) =>
        Analysed(modules) ?? Expand(modules, shareWrittenClauses: false);

    // The fold an analysis typed, keyed on the first module it was passed.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ModuleDecl, AnalysedFold> Folds = new();

    private sealed record AnalysedFold(ModuleDecl[] Written, IReadOnlyList<ModuleDecl> Expanded);

    /// <summary>Records <paramref name="expanded"/> as the fold of <paramref name="written"/> that an analysis typed.</summary>
    internal static void Remember(IReadOnlyList<ModuleDecl> written, IReadOnlyList<ModuleDecl> expanded)
    {
        if (written.Count == 0 || ReferenceEquals(written, expanded) || written.Count != expanded.Count)
            return;
        var fold = new AnalysedFold([.. written], expanded);
        lock (Folds)
        {
            Folds.Remove(written[0]);
            Folds.Add(written[0], fold);
        }
    }

    private static IReadOnlyList<ModuleDecl>? Analysed(IReadOnlyList<ModuleDecl> modules)
    {
        if (modules.Count == 0 || !Folds.TryGetValue(modules[0], out var fold) || fold.Written.Length != modules.Count)
            return null;
        for (var i = 0; i < modules.Count; i++)
            if (!ReferenceEquals(fold.Written[i], modules[i]))
                return null;
        return fold.Expanded;
    }

    /// <summary>How each decorating block of <paramref name="modules"/> folds into the block it decorates.</summary>
    public static TransitionFold Fold(IReadOnlyList<ModuleDecl> modules) =>
        !AnyUnionWithTransitions(modules) ? EmptyFold : Fold(modules, new UnionAnalyses(modules));

    private static readonly TransitionFold EmptyFold = new([]);

    private static TransitionFold Fold(IReadOnlyList<ModuleDecl> modules, UnionAnalyses analyses)
    {
        var refused = new HashSet<AstNode>(Refusals(modules, analyses).Select(r => r.Governor.Host), ByReference.Instance);
        return new TransitionFold([.. Decorations(modules)
            .Where(decorated => !decorated.Union.Transitions!.Decorated)
            .Select(decorated => new TransitionFold.Union(decorated.Union, [.. decorated.Governors.Select(governor =>
            {
                var block = TransitionOwnership.BlockOf(governor.Host)!;
                var isRefused = refused.Contains(governor.Host);
                return new TransitionFold.Decoration(governor, block, isRefused,
                    isRefused ? [] : TransitionFold.LentTransitions(decorated.Union.Transitions!, block));
            })]))]);
    }

    private static bool AnyUnionWithTransitions(IReadOnlyList<ModuleDecl> modules)
    {
        for (var i = 0; i < modules.Count; i++)
        {
            var decls = modules[i].Declarations;
            for (var j = 0; j < decls.Count; j++)
                if (decls[j] is UnionDecl { Transitions: not null })
                    return true;
        }
        return false;
    }

    /// <summary>Folds each decorating block into the block it decorates. With <paramref name="shareWrittenClauses"/>,
    /// the first arrow an entry's clauses decorate holds the written clause nodes themselves rather than copies, so a
    /// typing pass over the result types the clauses as written.</summary>
    internal static IReadOnlyList<ModuleDecl> Expand(IReadOnlyList<ModuleDecl> modules, bool shareWrittenClauses)
    {
        if (!AnyUnionWithTransitions(modules))
            return modules;
        var analyses = new UnionAnalyses(modules);
        var replacements = new Dictionary<AstNode, AstNode>(ByReference.Instance);
        foreach (var folded in Fold(modules, analyses).Unions)
        {
            var union = folded.Decl;
            replacements[union] = union with { Transitions = union.Transitions! with { Decorated = true } };
            var lends = TransitionRejections.Rejects(union.Transitions!);
            var lent = lends
                ? TransitionRejections.BlockError(union.Transitions!, analyses.For(folded.Decorations[0].Governor.UnionModule))
                : null;
            foreach (var decoration in folded.Decorations)
            {
                var governor = decoration.Governor;
                var block = decoration.Block;
                var written = new HashSet<AstNode>(ByReference.Instance);
                // The substitution is read only for a transition the block takes over, as a union's own block may
                // repeat a type parameter that a later pass reports.
                var instance = decoration.Refused || decoration.Transitions.IsEmpty
                    ? null
                    : InstanceArguments(union, governor.Host, block);
                var kept = decoration.Refused ? null : block with
                {
                    Decorating = true,
                    InitState = union.Transitions!.InitState,
                    LentErrorUnion = lends ? lent?.Name ?? "" : null,
                    LentErrorModule = lent?.DeclaringModule,
                    Never = [],
                    Capabilities = [.. union.Transitions.Capabilities.Concat(block.Capabilities).Distinct(StringComparer.Ordinal)],
                    WrittenCapabilities = block.Capabilities,
                    Entries = [.. decoration.Transitions.Select(taken => Inherit(
                        taken.Declared, taken.At, taken.Decoration, instance!, written, shareWrittenClauses))],
                };
                replacements[governor.Host] = governor.Host switch
                {
                    ShapeDecl shape => shape with { Transitions = kept },
                    EntityDecl entity => entity with { Transitions = kept },
                    _ => governor.Host,
                };
            }
        }
        if (replacements.Count == 0)
            return modules;
        return [.. modules.Select(module => module.Declarations.Any(replacements.ContainsKey)
            ? module with
            {
                Declarations = [.. module.Declarations.Select(d => replacements.TryGetValue(d, out var r) ? r : d)],
            }
            : module)];
    }

    public static bool Decorates(TransitionsBlock block) => block.Decorating;

    public static IReadOnlyDictionary<string, IReadOnlyList<(SourceLocation Start, SourceLocation End)>> CopiedClauseSpans(
        IReadOnlyList<ModuleDecl> modules)
    {
        var spans = new Dictionary<string, IReadOnlyList<(SourceLocation, SourceLocation)>>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            var own = new List<(SourceLocation, SourceLocation)>();
            foreach (var block in module.Declarations.Select(TransitionOwnership.BlockOf))
            {
                if (block is not { Decorating: true })
                    continue;
                foreach (var entry in block.Entries)
                {
                    if (!entry.Arrows.Any(arrow => arrow.ClauseCopy))
                        continue;
                    var clauses = entry.Arrows.SelectMany(ClauseNodes).ToList();
                    var end = clauses.Select(node => node.End ?? node.Location)
                        .Aggregate(entry.End ?? entry.Location, (latest, at) => Later.Compare(at, latest) > 0 ? at : latest);
                    own.Add((entry.Location, end));
                }
            }
            if (own.Count > 0)
                spans[module.Name] = own;
        }
        return spans;

        static IEnumerable<AstNode> ClauseNodes(TransitionArrow arrow) =>
            [.. arrow.Checks, .. arrow.WithUpdates];
    }

    private static readonly Comparer<SourceLocation> Later = Comparer<SourceLocation>.Create(
        (a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column));

    public static bool Within(SourceLocation at, IReadOnlyList<(SourceLocation Start, SourceLocation End)> spans) =>
        spans.Any(span => Later.Compare(span.Start, at) <= 0 && Later.Compare(at, span.End) <= 0);

    public static SourceLocation SiteOf(TransitionsBlock block, TransitionEntry entry, TransitionArrow arrow) =>
        !arrow.Inherited ? arrow.Location
        : entry.Arrows.Any(a => a.Checks.Count > 0 || a.WithUpdates.Count > 0 || a.Fulfills.Count > 0) ? entry.Location
        : block.Location;

    private static TransitionEntry Inherit(
        TransitionEntry declared, int at, TransitionEntry? decoration, IReadOnlyDictionary<string, TypeRef> instance,
        HashSet<AstNode> written, bool shareWrittenClauses)
    {
        var clauses = decoration?.Clauses;
        var first = decoration is not null && written.Add(decoration);
        T Copy<T>(T clause, int index) where T : AstNode => shareWrittenClauses && first && index == 0 ? clause : AstClone.Deep(clause);
        var arrows = declared.Arrows
            .Select((arrow, index) => new TransitionArrow(
                arrow.SourceVariants,
                arrow.TargetVariant is { } target ? AstClone.Deep(target) : null,
                [.. (clauses?.Checks ?? []).Select(check => Copy(check, index))],
                [.. (clauses?.WithUpdates ?? []).Select(update => Copy(update, index))],
                clauses?.Fulfills ?? [],
                arrow.Location)
            {
                End = arrow.End,
                FromInit = arrow.FromInit,
                WithTrailingComma = clauses?.WithTrailingComma ?? false,
                Inherited = true,
                ClauseCopy = decoration is not null && !(first && index == 0),
                StatedRationale = arrow.StatedRationale,
            })
            .ToList();
        return new TransitionEntry(
            declared.Name,
            [.. declared.Params.Select(p => AstClone.Deep(p) with { Type = Substitute(p.Type, instance) }), .. decoration?.Params ?? []],
            arrows,
            decoration?.Location ?? declared.Location)
        {
            Doc = decoration?.Doc ?? declared.Doc,
            End = decoration?.End ?? declared.End,
            LentFrom = at,
            LentParameters = declared.Params.Count,
            StatedRationale = declared.StatedRationale,
        };
    }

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

    private static TypeRef Substitute(TypeRef type, IReadOnlyDictionary<string, TypeRef> instance)
    {
        if (instance.Count == 0)
            return type;
        if (type.TypeArgs.Count == 0 && instance.TryGetValue(type.Name, out var argument))
            return AstClone.Deep(argument) with { Location = type.Location };
        return type with { TypeArgs = [.. type.TypeArgs.Select(t => Substitute(t, instance))] };
    }

    public static TransitionEntry? LentEntry(TransitionEntry entry, UnionDecl stateUnion) =>
        entry.LentFrom is { } at && stateUnion.Transitions?.Entries is { } entries && at < entries.Count
            ? entries[at]
            : null;

    public static TransitionsBlock Displayed(TransitionsBlock block, UnionDecl? stateUnion, bool creation = false)
    {
        if (!Decorates(block) || stateUnion?.Transitions is not { } own || ReferenceEquals(own, block))
            return block;
        var shapeEntries = block.Entries.Where(e => e.LentFrom is not null)
            .ToDictionary(e => e.LentFrom!.Value);
        var entries = new List<TransitionEntry>();
        for (var at = 0; at < own.Entries.Count; at++)
        {
            var declared = own.Entries[at];
            if (declared.IsCreation)
            {
                if (creation)
                    entries.Add(declared);
                continue;
            }
            if (!shapeEntries.TryGetValue(at, out var entry))
                continue;
            entries.Add(entry with
            {
                Arrows = [.. declared.Arrows.Select((arrow, index) =>
                    index < entry.Arrows.Count && entry.Arrows[index] is var mine
                        ? arrow with
                        {
                            Checks = [.. arrow.Checks, .. mine.Checks],
                            WithUpdates = mine.WithUpdates,
                            Fulfills = [.. arrow.Fulfills, .. mine.Fulfills],
                        }
                        : arrow)],
                OtherwiseRejects = declared.OtherwiseRejects,
                OtherwiseLocation = declared.OtherwiseLocation,
            });
        }
        return block with { Entries = entries };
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
