using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class TransitionDecoration
{
    private readonly record struct SyntaxModuleInfo(string Name, ModuleSyntax Syntax, ParsedModule? Decl = null);

    private readonly record struct SyntaxGovernor(
        SyntaxModuleInfo Module,
        RecordDeclarationSyntax Host,
        string HostName,
        SyntaxModuleInfo UnionModule,
        UnionDeclarationSyntax Union);

    private static IEnumerable<(UnionDeclarationSyntax Union, IReadOnlyList<TransitionOwnership.Governor> Governors)> Decorations(
        IReadOnlyList<ParsedModule> modules) =>
        TransitionOwnership.Governors(modules).Values
            .Where(governors => governors[0].Union.Transitions is not null)
            .Select(governors => (governors[0].Union, governors));

    public static IReadOnlyList<ModuleDiagnostic> Check(IReadOnlyList<ParsedModule> modules)
    {
        var analyses = new UnionAnalyses(modules);
        var syntaxes = CollectSyntax(modules);
        var diagnostics = new List<ModuleDiagnostic>(
            Refusals(syntaxes, analyses).Select(refusal => new ModuleDiagnostic(refusal.Governor.Module.Name, refusal.Diagnostic)));
        diagnostics.AddRange(UndecoratedClauses(syntaxes));
        diagnostics.AddRange(UngovernedGraphFields(syntaxes));
        diagnostics.AddRange(InheritedCapabilityParameters(syntaxes));
        return diagnostics;
    }

    internal static IEnumerable<ModuleDiagnostic> UndecoratedClauses(IReadOnlyList<ModuleSyntax> modules) =>
        UndecoratedClauses(ToSyntaxInfos(modules));

    internal static IEnumerable<ModuleDiagnostic> InheritedCapabilityParameters(IReadOnlyList<ModuleSyntax> modules) =>
        InheritedCapabilityParameters(ToSyntaxInfos(modules));

    internal static IEnumerable<ModuleDiagnostic> UngovernedGraphFields(IReadOnlyList<ModuleSyntax> modules) =>
        UngovernedGraphFields(ToSyntaxInfos(modules));

    private static List<SyntaxModuleInfo> CollectSyntax(IReadOnlyList<ParsedModule> modules)
    {
        var syntaxes = new List<SyntaxModuleInfo>(modules.Count);
        for (var i = 0; i < modules.Count; i++)
        {
            var module = modules[i];
            if (VariantDomains.TryModuleSyntax(module) is { } syntax)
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

    private static IEnumerable<(SyntaxGovernor Governor, Diagnostic Diagnostic)> Refusals(
        List<SyntaxModuleInfo> modules, UnionAnalyses analyses)
    {
        var (syntaxLookup, bySyntax) = BuildSyntaxLookups(modules);
        foreach (var (union, governors) in SyntaxDecorations(modules))
            for (var index = 0; index < governors.Count; index++)
                foreach (var diagnostic in Refusals(union, governors, index, syntaxLookup, bySyntax, analyses))
                    yield return (governors[index], diagnostic);
    }

    private static IEnumerable<Diagnostic> Refusals(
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
        foreach (var (entryName, what, typeName, lentFrom) in LentTypeNames(graph.Entries, analyses, governor.UnionModule))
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

    private static IEnumerable<(string EntryName, string What, string TypeName, string? LentFrom)> LentTypeNames(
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
                        && TransitionRejections.ErrorOf(payload, analyses.For(unionDecl)) is { DeclaringModule: { } module } error)
                        yield return (entryName, what, error.Name, module);
                }
            if (entry.OtherwiseRejects is { } otherwise)
            {
                var what = $"`rejects {SyntaxSpelling.Spell(otherwise)}`";
                if (TransitionRejections.ErrorUnionOf(otherwise) is { } name)
                    yield return (entryName, what, name, null);
                else if (unionModule.Decl is { } unionDecl
                    && TransitionRejections.ErrorOf(otherwise, analyses.For(unionDecl)) is { DeclaringModule: { } module } error)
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

    private sealed class UnionAnalyses(IReadOnlyList<ParsedModule> modules)
    {
        private readonly Dictionary<ParsedModule, ModuleAnalysis> _built = new(ModuleReference.Instance);

        public ModuleAnalysis For(ParsedModule module)
        {
            if (!_built.TryGetValue(module, out var analysis))
                _built[module] = analysis = ModuleAnalysis.BuildWithoutFold(module, modules);
            return analysis;
        }

        private sealed class ModuleReference : IEqualityComparer<ParsedModule>
        {
            public static readonly ModuleReference Instance = new();
            public bool Equals(ParsedModule? x, ParsedModule? y) => ReferenceEquals(x, y);
            public int GetHashCode(ParsedModule obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }
    }

    /// <summary>How each decorating block of <paramref name="modules"/> folds into the block it decorates.</summary>
    public static TransitionFold Fold(IReadOnlyList<ParsedModule> modules) =>
        !AnyUnionWithTransitions(modules) ? TransitionFold.Empty : Fold(modules, new UnionAnalyses(modules));

    private static TransitionFold Fold(IReadOnlyList<ParsedModule> modules, UnionAnalyses analyses)
    {
        var refused = new HashSet<RecordDeclarationSyntax>(
            Refusals(CollectSyntax(modules), analyses).Select(r => r.Governor.Host));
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
                    var block = governor.Host.Transitions!;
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

    private static bool AnyUnionWithTransitions(IReadOnlyList<ParsedModule> modules)
    {
        for (var i = 0; i < modules.Count; i++)
        {
            if (VariantDomains.TryModuleSyntax(modules[i]) is not { } syntax)
                continue;
            var syntaxDecls = syntax.Declarations;
            for (var j = 0; j < syntaxDecls.Count; j++)
                if (syntaxDecls[j] is UnionDeclarationSyntax { Transitions: not null })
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
                var counts = new Dictionary<TransitionSyntax, int>();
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
                    var end = clauses.Checks.Cast<SyntaxView>().Concat(clauses.WithUpdates).Concat(clauses.Events)
                        .Select(node => node.End)
                        .Aggregate(entry.End, (latest, at) => Later.Compare(at, latest) > 0 ? at : latest);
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

    private static Dictionary<string, WrittenType> InstanceArguments(
        UnionDeclarationSyntax union, RecordDeclarationSyntax host, TransitionsBlockSyntax block)
    {
        var held = host.Fields.FirstOrDefault(f => string.Equals(f.Name, block.TargetField, StringComparison.Ordinal))?.Type;
        if (union.TypeParams.Count == 0 || held is null || held.TypeArgs.Count != union.TypeParams.Count)
            return new Dictionary<string, WrittenType>(StringComparer.Ordinal);
        var instance = new Dictionary<string, WrittenType>(union.TypeParams.Count, StringComparer.Ordinal);
        for (var i = 0; i < union.TypeParams.Count; i++)
            instance[union.TypeParams[i]] = WrittenType.Of(held.TypeArgs[i]);
        return instance;
    }

    private static string KindOf(RecordDeclarationSyntax host) => host is EntityDeclarationSyntax ? "entity" : "shape";
}
