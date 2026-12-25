using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp.Refactoring;

public sealed record RangeEdit(
    string Uri, int StartLine, int StartColumn, int EndLine, int EndColumn, string NewText)
{
    /// <summary>The version of the document the edit was planned against, or null when the client gave none.</summary>
    public int? Version { get; init; }

    internal static RangeEdit From(string uri, LineMap lines, TextChange change, int? version)
    {
        var start = lines.GetLocation(change.Span.Start);
        var end = lines.GetLocation(change.Span.End);
        return new RangeEdit(uri, start.Line, start.Column, end.Line, end.Column, change.NewText) { Version = version };
    }
}

public sealed record CreatedFile(string Uri, string Content);

public sealed record MoveOutcome(
    IReadOnlyList<RangeEdit>? Edits,
    RenameRefusal? Refusal,
    CreatedFile? NewFile)
{
    public static MoveOutcome Refused(RenameRefusal refusal) => new(null, refusal, null);

    public static MoveOutcome NotADeclaration() => new(null, null, null);
}

public static class MoveEngine
{
    public static MoveOutcome Move(
        TrulicWorkspace workspace,
        string sourceUri, int line, int column,
        string targetModuleName,
        string? newModuleUri = null)
    {
        var outcome = MoveCore(workspace, sourceUri, line, column, targetModuleName, newModuleUri);
        // A referenced project's module is read-only (ADR-0050): a move that would edit one is refused.
        var touched = (outcome.Edits ?? []).Select(e => e.Uri).Append(sourceUri)
            .Concat(outcome.NewFile is { } created ? [created.Uri] : []);
        if (outcome.Edits is null)
            return outcome;
        if (touched.FirstOrDefault(workspace.IsReadOnly) is { } readOnly)
            return MoveOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.RenameOutsideWorkspace,
                $"The move would edit '{readOnly}', a module of a referenced project, which is read-only.",
                sourceUri, line, column));
        return RefactorCheck.Refusal(workspace, outcome.Edits, $"move the declaration to '{targetModuleName}'", sourceUri, line, column,
            created: outcome.NewFile) is { } refusal ? MoveOutcome.Refused(refusal) : outcome;
    }

    private static MoveOutcome MoveCore(
        TrulicWorkspace workspace,
        string sourceUri, int line, int column,
        string targetModuleName,
        string? newModuleUri)
    {
        // Every document is read from this one snapshot, so the trees, the target and the import graph are of one
        // moment, and each edit names the version it was planned against.
        if (workspace.Snapshot(sourceUri) is not { } snapshot)
            return MoveOutcome.NotADeclaration();
        var plan = new EditPlan(snapshot);
        if (plan.Tree(sourceUri) is not { } sourceTree
            || ModuleSyntax.Of(sourceTree) is not { Name: { } sourceName } sourceModule)
            return MoveOutcome.NotADeclaration();

        // 1. The declaration under the cursor
        if (FindTopLevelDeclarationAt(sourceModule, sourceTree, line, column) is not var (declaration, span))
            return MoveOutcome.NotADeclaration();

        // A projection has no name a move can carry.
        if (declaration is ProjectionDeclarationSyntax || declaration.Name is not { } declName)
            return MoveOutcome.NotADeclaration();

        // 2. The target module
        var creatingNew = newModuleUri is not null;
        string? targetUri = null;
        ModuleSyntax? targetModule = null;

        if (!creatingNew)
        {
            targetUri = snapshot.Documents.FirstOrDefault(d => d.Source.Name == targetModuleName)?.Uri;
            targetModule = targetUri is null || plan.Tree(targetUri) is not { } tree
                ? null
                : ModuleSyntax.Of(tree);

            if (targetModule is null)
            {
                return MoveOutcome.Refused(new RenameRefusal(
                    DiagnosticCodes.UndefinedSymbol,
                    $"Cannot move '{declName}': target module '{targetModuleName}' does not exist in this workspace.",
                    sourceUri, line, column));
            }

            if (targetModule.IsExtern)
            {
                return MoveOutcome.Refused(new RenameRefusal(
                    DiagnosticCodes.MoveTargetIsExternModule,
                    $"Cannot move '{declName}' into '{targetModuleName}': it is an extern module whose body is host-implemented.",
                    sourceUri, line, column));
            }
        }

        // 3. Dependency analysis via the symbol graph
        var graph = workspace.GetSymbolGraph();
        bool InSpan(SymbolSpan reference) =>
            reference.Uri == sourceUri
            && sourceTree.GetOffset(new SourceLocation(reference.Line, reference.Column)) is var offset
            && offset >= span.Start && offset < span.End;

        // What the moved declaration needs (references inside its span)
        var dependsOnSource = new HashSet<string>();
        var dependsOnOthers = new Dictionary<string, HashSet<string>>();

        foreach (var reference in graph.AllReferences)
        {
            if (!InSpan(reference.Span))
                continue;

            var key = ImportedFor(reference);
            if (key.Kind is not (SymbolKind.Type or SymbolKind.Function or SymbolKind.Tag))
                continue;
            if (key.Module == "builtin" || key.Name == declName)
                continue;

            if (key.Module == sourceName)
            {
                dependsOnSource.Add(key.Name);
            }
            else if (key.Module != targetModuleName && key.Module.Length > 0)
            {
                if (!dependsOnOthers.TryGetValue(key.Module, out var names))
                    dependsOnOthers[key.Module] = names = new HashSet<string>();
                names.Add(key.Name);
            }
        }

        // Who needs the moved declaration (references outside its span)
        var declKey = KeyOf(declaration, declName, sourceName);
        var externalRefs = graph.AllReferences.Where(r => ImportedFor(r) == declKey && !InSpan(r.Span)).ToList();

        var sourceStillUses = externalRefs.Any(r => r.Span.Uri == sourceUri && r.Usage != UsageKind.Import);
        var referencingUris = externalRefs
            .Where(r => r.Span.Uri != sourceUri && (creatingNew || r.Span.Uri != targetUri))
            .Select(r => r.Span.Uri)
            .Distinct()
            .ToList();

        // 4. Cycle detection: simulate the import graph after the move
        var refusal = CheckForCycle(
            snapshot, sourceName, targetModuleName, dependsOnSource, sourceStillUses,
            sourceUri, line, column, declName);
        if (refusal is not null)
            return MoveOutcome.Refused(refusal);

        // 5. Build the edits
        plan.Add(sourceUri, span.Removal());
        var imports = new ImportRewrites();

        if (sourceStillUses)
            EnsureImport(plan, imports, sourceUri, sourceTree, sourceModule, targetModuleName, [declName]);

        foreach (var import in sourceModule.Imports)
        {
            var path = import.ModulePath ?? "";
            var stillUsed = graph.AllReferences.Any(r =>
                r.Span.Uri == sourceUri &&
                !InSpan(r.Span) &&
                r.Usage != UsageKind.Import &&
                r.Key.Module == path);

            var usedByMovedDeclaration = dependsOnOthers.ContainsKey(path) ||
                path == targetModuleName;

            var mergedBy6b = sourceStillUses && path == targetModuleName;

            if (!stillUsed && usedByMovedDeclaration && !mergedBy6b)
                imports.Set(sourceUri, import, null);
        }

        var neededImports = new List<(string Module, IReadOnlyCollection<string> Names)>();
        if (dependsOnSource.Count > 0)
            neededImports.Add((sourceName, dependsOnSource));
        foreach (var (module, names) in dependsOnOthers.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            neededImports.Add((module, names));

        CreatedFile? newFile = null;
        if (creatingNew)
        {
            var lineBreak = sourceTree.Lines.LineBreak;
            var importLines = neededImports
                .Select(im => FormatSelectiveImport(im.Module, null, im.Names.OrderBy(n => n, StringComparer.Ordinal)))
                .ToList();
            var importBlock = importLines.Count > 0 ? string.Join(lineBreak, importLines) + lineBreak + lineBreak : "";
            newFile = new CreatedFile(
                newModuleUri!,
                $"module {targetModuleName}{lineBreak}{lineBreak}{importBlock}{span.TextWith(lineBreak)}{lineBreak}");
        }
        else if (plan.Tree(targetUri!) is { } targetTree)
        {
            var invalidImport = targetModule!.Imports.FirstOrDefault(
                i => i.ModulePath == sourceName && i.TypeList.Contains(declName));
            if (invalidImport is not null)
                RewriteWithout(imports, targetUri!, invalidImport, declName);

            foreach (var (module, names) in neededImports)
                EnsureImport(plan, imports, targetUri!, targetTree, targetModule!, module, names);

            plan.Add(targetUri!, RefactorSpan.Content(targetTree).InsertAfter(span.TextWith(targetTree.Lines.LineBreak)));
        }
        else
        {
            return MoveOutcome.NotADeclaration();
        }

        // 5e. Referencing modules: re-point their imports at the new home
        foreach (var referencingUri in referencingUris)
        {
            if (plan.Tree(referencingUri) is not { } referencingTree
                || ModuleSyntax.Of(referencingTree) is not { } referencingModule)
                continue;

            var sourceImport = referencingModule.Imports
                .FirstOrDefault(i => i.ModulePath == sourceName);
            var alreadyImportsTarget = referencingModule.Imports.Any(i => i.ModulePath == targetModuleName);

            var selectivelyImportsDecl = sourceImport is not null && sourceImport.TypeList.Contains(declName);

            if (selectivelyImportsDecl && alreadyImportsTarget)
            {
                RewriteWithout(imports, referencingUri, sourceImport!, declName);
                EnsureImport(plan, imports, referencingUri, referencingTree, referencingModule, targetModuleName, [declName]);
            }
            else if (selectivelyImportsDecl)
            {
                var remaining = sourceImport!.TypeList.Where(n => n != declName).ToList();
                // Two imports cannot share an alias, so the new one takes it only from an import that goes away.
                var newImportText = FormatSelectiveImport(targetModuleName, remaining.Count > 0 ? null : sourceImport.Alias, [declName]);
                var node = sourceImport.Node;
                if (remaining.Count > 0)
                {
                    imports.Set(referencingUri, sourceImport, remaining);
                    plan.AddLineAfter(referencingUri, node, newImportText);
                }
                else
                {
                    plan.Add(referencingUri, RewriteImport(node, newImportText), node);
                }
            }
            else
            {
                EnsureImport(plan, imports, referencingUri, referencingTree, referencingModule, targetModuleName, [declName]);
            }
        }

        imports.AddTo(plan);

        if (plan.Unlocated)
            return MoveOutcome.NotADeclaration();
        if (plan.DroppedComment is var (droppedUri, droppedLine))
        {
            return MoveOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.RefactorWouldDropComment,
                $"Cannot move '{declName}': the edit of '{droppedUri}' would drop the comment on line {droppedLine}.",
                sourceUri, line, column));
        }

        return new MoveOutcome(
            plan.ToRangeEdits().OrderBy(e => e.Uri).ThenBy(e => e.StartLine).ThenBy(e => e.StartColumn)
                .ThenBy(e => e.EndLine).ThenBy(e => e.EndColumn).ToList(), null, newFile);
    }

    /// <summary>The declaration a module must see for <paramref name="reference"/> to resolve: the union of a case that
    /// is written as a value, else the referenced symbol. A case in a pattern takes its union from the subject.</summary>
    private static SymbolKey ImportedFor(SymbolReference reference) =>
        reference is { Key: { Kind: SymbolKind.Variant } variant, Usage: not UsageKind.InPattern }
            ? new SymbolKey(SymbolKind.Type, variant.Module, "", variant.Container)
            : reference.Key;

    private static RenameRefusal? CheckForCycle(
        DocumentSnapshot snapshot, string sourceName, string targetModuleName,
        HashSet<string> dependsOnSource, bool sourceStillUses,
        string sourceUri, int line, int column, string declName)
    {
        var edges = new Dictionary<string, HashSet<string>>();

        foreach (var module in snapshot.Documents.Select(d => d.Source))
        {
            if (!edges.TryGetValue(module.Name, out var imports))
                edges[module.Name] = imports = new HashSet<string>();
            foreach (var import in module.Imports)
                imports.Add(import);
        }

        if (!edges.ContainsKey(targetModuleName))
            edges[targetModuleName] = new HashSet<string>();

        if (dependsOnSource.Count > 0)
            edges[targetModuleName].Add(sourceName);
        if (sourceStillUses)
        {
            if (!edges.TryGetValue(sourceName, out var sourceImports))
                edges[sourceName] = sourceImports = new HashSet<string>();
            sourceImports.Add(targetModuleName);
        }

        // A cycle exists when the target can reach itself through the new edges
        var path = FindCycle(edges, targetModuleName);
        if (path is null)
            return null;

        return new RenameRefusal(
            DiagnosticCodes.MoveCreatesImportCycle,
            $"Cannot move '{declName}' to '{targetModuleName}': the move would create an import cycle ({string.Join(" -> ", path)}).",
            sourceUri, line, column);
    }

    private static List<string>? FindCycle(Dictionary<string, HashSet<string>> edges, string start)
    {
        var path = new List<string> { start };
        var visited = new HashSet<string>();

        bool Dfs(string node)
        {
            if (!edges.TryGetValue(node, out var next))
                return false;

            foreach (var neighbor in next)
            {
                if (neighbor == start)
                {
                    path.Add(neighbor);
                    return true;
                }
                if (!visited.Add(neighbor))
                    continue;

                path.Add(neighbor);
                if (Dfs(neighbor))
                    return true;
                path.RemoveAt(path.Count - 1);
            }
            return false;
        }

        return Dfs(start) ? path : null;
    }

    private static (DeclarationSyntax Declaration, RefactorSpan Span)? FindTopLevelDeclarationAt(
        ModuleSyntax module, SyntaxTree tree, int line, int column)
    {
        var spans = module.Declarations
            .Select(d => (Declaration: d, Span: RefactorSpan.OfDeclaration(d)))
            .ToList();
        var at = RefactorPositions.IndexAt(spans.Select(c => c.Span).ToList(), RefactorPositions.Offset(tree, line, column));
        if (at >= 0)
            return spans[at];
        foreach (var candidate in spans)
        {
            if (line >= candidate.Span.StartLine && line <= candidate.Span.EndLine)
                return candidate;
        }
        return null;
    }

    private static SymbolKey KeyOf(DeclarationSyntax declaration, string name, string moduleName)
    {
        var kind = declaration switch
        {
            FunctionDeclarationSyntax or ConstDeclarationSyntax => SymbolKind.Function,
            TagDeclarationSyntax => SymbolKind.Tag,
            _ => SymbolKind.Type,
        };
        return new SymbolKey(kind, moduleName, "", name);
    }

    /// <summary>Adds the line of a new import after the last import, or after the module header.</summary>
    private static void InsertImport(EditPlan plan, string uri, SyntaxTree tree, string text)
    {
        var module = tree.Root.ChildNode(SyntaxKind.Module);
        var anchor = module?.ChildNodes(SyntaxKind.Import).LastOrDefault() ?? module?.ChildNode(SyntaxKind.ModuleHeader);
        if (anchor is null)
            plan.Add(uri, null, null);
        else
            plan.AddLineAfter(uri, anchor, text);
    }

    /// <summary>Replaces the import <paramref name="node"/> with <paramref name="text"/>, or null when a comment
    /// inside the import would be lost.</summary>
    private static TextChange? RewriteImport(SyntaxNode node, string text) =>
        SyntaxEdits.CommentIn(node.Tree, node.Span.Start, node.Span.End) is null ? SyntaxEdits.Replace(node, text) : null;

    private static void EnsureImport(
        EditPlan plan, ImportRewrites imports, string uri, SyntaxTree tree, ModuleSyntax module,
        string moduleName, IEnumerable<string> names)
    {
        var wanted = names.Where(n => n.Length > 0).ToList();
        if (wanted.Count == 0)
            return;

        // A whole-module import (`import Mod`) already brings every name.
        if (module.Imports.Any(i => i.ModulePath == moduleName && i.TypeList.Count == 0))
            return;

        var existing = module.Imports.FirstOrDefault(
            i => i.ModulePath == moduleName && i.TypeList.Count > 0);
        if (existing is not null)
        {
            var kept = imports.NamesOf(existing);
            var merged = (kept ?? [])
                .Concat(wanted)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
            if (kept is not null && merged.Count == kept.Count)
                return; // every wanted name is already imported

            imports.Set(uri, existing, merged);
            return;
        }

        InsertImport(plan, uri, tree,
            FormatSelectiveImport(moduleName, null, wanted.OrderBy(n => n, StringComparer.Ordinal)));
    }

    private static void RewriteWithout(ImportRewrites imports, string uri, ImportSyntax import, string name)
    {
        var remaining = (imports.NamesOf(import) ?? []).Where(n => n != name).ToList();
        imports.Set(uri, import, remaining.Count > 0 ? remaining : null);
    }

    /// <summary>The names each changed selective import keeps, or null for an import the move removes. Every change
    /// to one import goes into one edit, so two changes of one import never overlap.</summary>
    private sealed class ImportRewrites
    {
        private readonly Dictionary<SyntaxNode, (string Uri, ImportSyntax Import, IReadOnlyList<string>? Names)> _changed = [];

        public IReadOnlyList<string>? NamesOf(ImportSyntax import) =>
            _changed.TryGetValue(import.Node, out var changed) ? changed.Names : import.TypeList;

        public void Set(string uri, ImportSyntax import, IReadOnlyList<string>? names) =>
            _changed[import.Node] = (uri, import, names);

        public void AddTo(EditPlan plan)
        {
            foreach (var (uri, import, names) in _changed.Values)
            {
                if (names is not null && names.SequenceEqual(import.TypeList, StringComparer.Ordinal))
                    continue;
                var node = import.Node;
                plan.Add(uri, names is null
                    ? SyntaxEdits.Remove(node)
                    : RewriteImport(node, FormatSelectiveImport(import.ModulePath ?? "", import.Alias, names)), node);
            }
        }
    }

    private static string FormatSelectiveImport(string modulePath, string? alias, IEnumerable<string> names)
    {
        var aliasClause = string.IsNullOrEmpty(alias) ? "" : $" as {alias}";
        return $"import {modulePath}{aliasClause} {{ {string.Join(", ", names)} }}";
    }
}
