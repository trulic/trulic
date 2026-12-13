using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Lsp.Refactoring;

public sealed record RangeEdit(
    string Uri, int StartLine, int StartColumn, int EndLine, int EndColumn, string NewText)
{
    internal static RangeEdit From(string uri, LineMap lines, TextChange change)
    {
        var start = lines.GetLocation(change.Span.Start);
        var end = lines.GetLocation(change.Span.End);
        return new RangeEdit(uri, start.Line, start.Column, end.Line, end.Column, change.NewText);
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
        return outcome.Edits is not null && touched.FirstOrDefault(workspace.IsReadOnly) is { } readOnly
            ? MoveOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.RenameOutsideWorkspace,
                $"The move would edit '{readOnly}', a module of a referenced project, which is read-only.",
                sourceUri, line, column))
            : outcome;
    }

    private static MoveOutcome MoveCore(
        TrulicWorkspace workspace,
        string sourceUri, int line, int column,
        string targetModuleName,
        string? newModuleUri)
    {
        var sourceModule = workspace.GetDocumentModule(sourceUri);
        var trees = new SourceTrees(workspace);
        if (sourceModule is null || trees.Get(sourceUri) is not { } sourceTree)
            return MoveOutcome.NotADeclaration();

        // 1. The declaration under the cursor
        if (FindTopLevelDeclarationAt(sourceModule, sourceTree, line, column) is not var (declaration, span))
            return MoveOutcome.NotADeclaration();

        var declName = NameOf(declaration);
        if (declName is null)
            return MoveOutcome.NotADeclaration();

        // 2. The target module
        var creatingNew = newModuleUri is not null;
        string? targetUri = null;
        ModuleDecl? targetModule = null;

        if (!creatingNew)
        {
            targetUri = workspace.GetUriForModule(targetModuleName);
            targetModule = targetUri is null ? null : workspace.GetDocumentModule(targetUri);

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

            var key = reference.Key;
            if (key.Kind is not (SymbolKind.Type or SymbolKind.Function or SymbolKind.Tag))
                continue;
            if (key.Module == "builtin" || key.Name == declName)
                continue;

            if (key.Module == sourceModule.Name)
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
        var declKey = KeyOf(declaration, declName, sourceModule.Name);
        var externalRefs = graph.GetReferences(declKey).Where(r => !InSpan(r.Span)).ToList();

        var sourceStillUses = externalRefs.Any(r => r.Span.Uri == sourceUri && r.Usage != UsageKind.Import);
        var referencingUris = externalRefs
            .Where(r => r.Span.Uri != sourceUri && (creatingNew || r.Span.Uri != targetUri))
            .Select(r => r.Span.Uri)
            .Distinct()
            .ToList();

        // 4. Cycle detection: simulate the import graph after the move
        var refusal = CheckForCycle(
            workspace, sourceModule, targetModuleName, dependsOnSource, sourceStillUses,
            sourceUri, line, column, declName);
        if (refusal is not null)
            return MoveOutcome.Refused(refusal);

        // 5. Build the edits
        var plan = new EditPlan();
        plan.Add(sourceUri, span.Removal());

        if (sourceStillUses)
            EnsureImport(plan, sourceUri, sourceTree, sourceModule, targetModuleName, [declName]);

        foreach (var import in sourceModule.Imports)
        {
            var stillUsed = graph.AllReferences.Any(r =>
                r.Span.Uri == sourceUri &&
                !InSpan(r.Span) &&
                r.Usage != UsageKind.Import &&
                r.Key.Module == import.ModulePath);

            var usedByMovedDeclaration = dependsOnOthers.ContainsKey(import.ModulePath) ||
                import.ModulePath == targetModuleName;

            var mergedBy6b = sourceStillUses && import.ModulePath == targetModuleName;

            if (!stillUsed && usedByMovedDeclaration && !mergedBy6b)
            {
                var node = ImportNode(sourceTree, import);
                plan.Add(sourceUri, node is null ? null : SyntaxEdits.Remove(node), node);
            }
        }

        var neededImports = new List<(string Module, IReadOnlyCollection<string> Names)>();
        if (dependsOnSource.Count > 0)
            neededImports.Add((sourceModule.Name, dependsOnSource));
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
        else if (trees.Get(targetUri!) is { } targetTree)
        {
            var invalidImport = targetModule!.Imports.FirstOrDefault(
                i => i.ModulePath == sourceModule.Name && i.TypeList.Contains(declName));
            if (invalidImport is not null)
                RewriteWithout(plan, targetUri!, targetTree, invalidImport, declName);

            foreach (var (module, names) in neededImports)
                EnsureImport(plan, targetUri!, targetTree, targetModule!, module, names);

            plan.Add(targetUri!, RefactorSpan.Content(targetTree).InsertAfter(span.TextWith(targetTree.Lines.LineBreak)));
        }
        else
        {
            return MoveOutcome.NotADeclaration();
        }

        // 5e. Referencing modules: re-point their imports at the new home
        foreach (var referencingUri in referencingUris)
        {
            var referencingModule = workspace.GetDocumentModule(referencingUri);
            if (referencingModule is null || trees.Get(referencingUri) is not { } referencingTree)
                continue;

            var sourceImport = referencingModule.Imports
                .FirstOrDefault(i => i.ModulePath == sourceModule.Name);
            var alreadyImportsTarget = referencingModule.Imports.Any(i => i.ModulePath == targetModuleName);

            var selectivelyImportsDecl = sourceImport is not null && sourceImport.TypeList.Contains(declName);

            if (selectivelyImportsDecl && alreadyImportsTarget)
            {
                RewriteWithout(plan, referencingUri, referencingTree, sourceImport!, declName);
                EnsureImport(plan, referencingUri, referencingTree, referencingModule, targetModuleName, [declName]);
            }
            else if (selectivelyImportsDecl)
            {
                var remaining = sourceImport!.TypeList.Where(n => n != declName).ToList();
                var newImportText = FormatSelectiveImport(targetModuleName, null, [declName]);
                if (ImportNode(referencingTree, sourceImport) is not { } node)
                {
                    plan.Add(referencingUri, null, null);
                }
                else if (remaining.Count > 0)
                {
                    plan.Add(referencingUri, RewriteImport(node, FormatSelectiveImport(sourceModule.Name, sourceImport.Alias, remaining)), node);
                    plan.Add(referencingUri, InsertLineAfter(node, newImportText));
                }
                else
                {
                    plan.Add(referencingUri, RewriteImport(node, newImportText), node);
                }
            }
            else
            {
                EnsureImport(plan, referencingUri, referencingTree, referencingModule, targetModuleName, [declName]);
            }
        }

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
            plan.ToRangeEdits(trees).OrderBy(e => e.Uri).ThenBy(e => e.StartLine).ToList(), null, newFile);
    }

    private static RenameRefusal? CheckForCycle(
        TrulicWorkspace workspace, ModuleDecl sourceModule, string targetModuleName,
        HashSet<string> dependsOnSource, bool sourceStillUses,
        string sourceUri, int line, int column, string declName)
    {
        var edges = new Dictionary<string, HashSet<string>>();

        foreach (var module in workspace.GetAllModules())
        {
            if (!edges.TryGetValue(module.Name, out var imports))
                edges[module.Name] = imports = new HashSet<string>();
            foreach (var import in module.Imports)
                imports.Add(import.ModulePath);
        }

        if (!edges.ContainsKey(targetModuleName))
            edges[targetModuleName] = new HashSet<string>();

        if (dependsOnSource.Count > 0)
            edges[targetModuleName].Add(sourceModule.Name);
        if (sourceStillUses)
        {
            if (!edges.TryGetValue(sourceModule.Name, out var sourceImports))
                edges[sourceModule.Name] = sourceImports = new HashSet<string>();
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

    private static (AstNode Declaration, RefactorSpan Span)? FindTopLevelDeclarationAt(
        ModuleDecl module, SyntaxTree tree, int line, int column)
    {
        var spans = module.Declarations
            .Select(d => (Declaration: d, Span: RefactorSpan.OfDeclaration(tree, d)))
            .Where(d => d.Span is not null)
            .Select(d => (d.Declaration, Span: d.Span!))
            .ToList();
        var offset = RefactorPositions.Offset(tree, line, column);
        foreach (var candidate in spans)
        {
            if (offset >= candidate.Span.Start && offset <= candidate.Span.End)
                return candidate;
        }
        foreach (var candidate in spans)
        {
            if (line >= candidate.Span.StartLine && line <= candidate.Span.EndLine)
                return candidate;
        }
        return null;
    }

    private static string? NameOf(AstNode declaration) => declaration switch
    {
        ShapeDecl shape => shape.Name,
        EntityDecl entity => entity.Name,
        UnionDecl union => union.Name,
        EnumDecl en => en.Name,
        ErrorDecl error => error.Name,
        TraitDecl trait => trait.Name,
        TypeAliasDecl alias => alias.Name,
        FunctionDecl function => function.Name,
        TagDecl tag => tag.Name,
        _ => null,
    };

    private static SymbolKey KeyOf(AstNode declaration, string name, string moduleName)
    {
        var kind = declaration switch
        {
            FunctionDecl => SymbolKind.Function,
            TagDecl => SymbolKind.Tag,
            _ => SymbolKind.Type,
        };
        return new SymbolKey(kind, moduleName, "", name);
    }

    private static SyntaxNode? ImportNode(SyntaxTree tree, ImportDecl import) =>
        RefactorSpan.Node(tree, import.Location, SyntaxKind.Import);

    /// <summary>Adds the line of a new import after the last import, or after the module header.</summary>
    private static void InsertImport(EditPlan plan, string uri, SyntaxTree tree, string text)
    {
        var module = tree.Root.ChildNode(SyntaxKind.Module);
        var anchor = module?.ChildNodes(SyntaxKind.Import).LastOrDefault() ?? module?.ChildNode(SyntaxKind.ModuleHeader);
        if (anchor is null)
            plan.Add(uri, null, null);
        else
            plan.Add(uri, InsertLineAfter(anchor, text));
    }

    /// <summary>Adds <paramref name="text"/> as a line after <paramref name="anchor"/> and the comments after
    /// it. When code follows on the anchor's line, the new line goes between the anchor and that code.</summary>
    private static TextChange InsertLineAfter(SyntaxNode anchor, string text)
    {
        if (SyntaxEdits.InsertLineAfter(anchor, text, indentation: "") is { } change)
            return change;
        var lineBreak = anchor.Tree.Lines.LineBreak;
        var end = SyntaxEdits.CommentRunEnd(anchor);
        var code = anchor.LastToken()!.NextToken()!;
        return new TextChange(new SourceSpan(end, code.Span.Start - end), lineBreak + text + lineBreak);
    }

    /// <summary>Replaces the import <paramref name="node"/> with <paramref name="text"/>, or null when a comment
    /// inside the import would be lost.</summary>
    private static TextChange? RewriteImport(SyntaxNode node, string text) =>
        SyntaxEdits.CommentIn(node.Tree, node.Span.Start, node.Span.End) is null ? SyntaxEdits.Replace(node, text) : null;

    private static void EnsureImport(
        EditPlan plan, string uri, SyntaxTree tree, ModuleDecl module,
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
            var merged = existing.TypeList
                .Concat(wanted)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
            if (merged.Count == existing.TypeList.Count)
                return; // every wanted name is already imported

            var node = ImportNode(tree, existing);
            plan.Add(uri, node is null ? null : RewriteImport(node, FormatSelectiveImport(moduleName, existing.Alias, merged)), node);
            return;
        }

        InsertImport(plan, uri, tree,
            FormatSelectiveImport(moduleName, null, wanted.OrderBy(n => n, StringComparer.Ordinal)));
    }

    private static void RewriteWithout(EditPlan plan, string uri, SyntaxTree tree, ImportDecl import, string name)
    {
        var node = ImportNode(tree, import);
        var remaining = import.TypeList.Where(n => n != name).ToList();
        plan.Add(uri, node is null ? null
            : remaining.Count > 0 ? RewriteImport(node, FormatSelectiveImport(import.ModulePath, import.Alias, remaining))
            : SyntaxEdits.Remove(node), node);
    }

    private static string FormatSelectiveImport(string modulePath, string? alias, IEnumerable<string> names)
    {
        var aliasClause = string.IsNullOrEmpty(alias) ? "" : $" as {alias}";
        return $"import {modulePath}{aliasClause} {{ {string.Join(", ", names)} }}";
    }
}
