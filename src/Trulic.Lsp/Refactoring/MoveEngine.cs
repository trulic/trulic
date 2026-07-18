namespace Trulic.Lsp.Refactoring;

/// <summary>
/// A range text replacement spanning whole or partial lines. Positions are
/// 1-based, end-exclusive on (EndLine, EndColumn). Used by Move and Extract,
/// whose edits delete or insert multi-line blocks.
/// </summary>
public sealed record RangeEdit(
    string Uri, int StartLine, int StartColumn, int EndLine, int EndColumn, string NewText);

/// <summary>A new file to create (moving a declaration into a new module).</summary>
public sealed record CreatedFile(string Uri, string Content);

/// <summary>
/// Outcome of a move: either Edits (plus an optional new file) or Refusal.
/// </summary>
public sealed record MoveOutcome(
    IReadOnlyList<RangeEdit>? Edits,
    RenameRefusal? Refusal,
    CreatedFile? NewFile)
{
    public static MoveOutcome Refused(RenameRefusal refusal) => new(null, refusal, null);

    public static MoveOutcome NotADeclaration() => new(null, null, null);
}

/// <summary>
/// Pure move logic: relocate a top-level declaration to another module,
/// adjusting imports across the workspace and refusing moves that would create
/// import cycles or land in extern modules.
/// </summary>
public static class MoveEngine
{
    /// <summary>
    /// Computes the workspace edits moving the top-level declaration at the
    /// given position into <paramref name="targetModuleName"/>. Pass
    /// <paramref name="newModuleUri"/> to create the target module as a new file.
    /// </summary>
    public static MoveOutcome Move(
        TrulicWorkspace workspace,
        string sourceUri, int line, int column,
        string targetModuleName,
        string? newModuleUri = null)
    {
        var sourceModule = workspace.GetDocumentModule(sourceUri);
        var sourceContent = workspace.GetDocumentContent(sourceUri);
        if (sourceModule is null || sourceContent is null)
            return MoveOutcome.NotADeclaration();

        var sourceLines = SplitLines(sourceContent);

        // 1. The declaration under the cursor
        var declaration = FindTopLevelDeclarationAt(sourceModule, sourceLines, line);
        if (declaration is null)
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

        // 3. The declaration's full text span (docs, tags, nested blocks)
        var (startLine, endLine) = GetDeclarationSpan(sourceModule, declaration, sourceLines);
        var declText = string.Join("\n", sourceLines.Skip(startLine - 1).Take(endLine - startLine + 1));

        // 4. Dependency analysis via the symbol graph
        var graph = workspace.GetSymbolGraph();

        // What the moved declaration needs (references inside its span)
        var dependsOnSource = new HashSet<string>();
        var dependsOnOthers = new Dictionary<string, HashSet<string>>();

        foreach (var reference in graph.AllReferences)
        {
            if (reference.Span.Uri != sourceUri ||
                reference.Span.Line < startLine || reference.Span.Line > endLine)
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
        var externalRefs = graph.GetReferences(declKey)
            .Where(r => !(r.Span.Uri == sourceUri && r.Span.Line >= startLine && r.Span.Line <= endLine))
            .ToList();

        var sourceStillUses = externalRefs.Any(r => r.Span.Uri == sourceUri && r.Usage != UsageKind.Import);
        var referencingUris = externalRefs
            .Where(r => r.Span.Uri != sourceUri && (creatingNew || r.Span.Uri != targetUri))
            .Select(r => r.Span.Uri)
            .Distinct()
            .ToList();

        // 5. Cycle detection: simulate the import graph after the move
        var refusal = CheckForCycle(
            workspace, sourceModule, targetModuleName, dependsOnSource, sourceStillUses,
            sourceUri, line, column, declName);
        if (refusal is not null)
            return MoveOutcome.Refused(refusal);

        // 6. Build the edits
        var edits = new List<RangeEdit>();

        // 6a. Delete the declaration from the source (whole lines, inclusive).
        // A trailing blank line is consumed too, so the cut doesn't leave a
        // doubled blank between the surrounding declarations. For the last line
        // of the file, end at that line's end instead of one line past EOF —
        // clients reject out-of-range positions.
        var deleteEnd = endLine;
        if (deleteEnd < sourceLines.Length && string.IsNullOrWhiteSpace(sourceLines[deleteEnd]))
            deleteEnd++;

        edits.Add(deleteEnd < sourceLines.Length
            ? new RangeEdit(sourceUri, startLine, 1, deleteEnd + 1, 1, "")
            : new RangeEdit(sourceUri, startLine, 1, deleteEnd, sourceLines[deleteEnd - 1].Length + 1, ""));

        var sourceTokens = workspace.GetTokens(sourceUri);

        // 6b. Source gains an import of the moved declaration if it still uses
        // it — merged into an existing selective import of the target module
        // rather than emitted as a duplicate line (#428).
        if (sourceStillUses)
        {
            var edit = EnsureImport(sourceUri, sourceModule, sourceTokens, targetModuleName, new[] { declName });
            if (edit is not null)
                edits.Add(edit);
        }

        // 6c. Strip source imports that only the moved declaration used. This
        // covers dependency modules and a pre-existing import of the target
        // module alike — anything with no references left outside the moved span.
        foreach (var import in sourceModule.Imports)
        {
            var stillUsed = graph.AllReferences.Any(r =>
                r.Span.Uri == sourceUri &&
                (r.Span.Line < startLine || r.Span.Line > endLine) &&
                r.Usage != UsageKind.Import &&
                r.Key.Module == import.ModulePath);

            var usedByMovedDeclaration = dependsOnOthers.ContainsKey(import.ModulePath) ||
                import.ModulePath == targetModuleName;

            // When the source still uses the moved declaration, 6b rewrites the
            // target-module import in place (merging the moved name in); skip it
            // here so the two edits don't collide on the same line.
            var mergedBy6b = sourceStillUses && import.ModulePath == targetModuleName;

            if (!stillUsed && usedByMovedDeclaration && !mergedBy6b)
                edits.Add(new RangeEdit(sourceUri, import.Location.Line, 1, import.Location.Line + 1, 1, ""));
        }

        // 6d. Target receives the declaration and the imports it needs.
        // For each needed module, group the names so they can merge into an
        // existing selective import (#428). dependsOnOthers already excludes the
        // target module itself.
        var neededImports = new List<(string Module, IReadOnlyCollection<string> Names)>();
        if (dependsOnSource.Count > 0)
            neededImports.Add((sourceModule.Name, dependsOnSource));
        foreach (var (module, names) in dependsOnOthers.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            neededImports.Add((module, names));

        CreatedFile? newFile = null;
        if (creatingNew)
        {
            var importLines = neededImports
                .Select(im => $"import {im.Module} {{ {string.Join(", ", im.Names.OrderBy(n => n, StringComparer.Ordinal))} }}")
                .ToList();
            var importBlock = importLines.Count > 0 ? string.Join("\n", importLines) + "\n\n" : "";
            newFile = new CreatedFile(
                newModuleUri!,
                $"module {targetModuleName}\n\n{importBlock}{declText}\n");
        }
        else
        {
            var targetContent = workspace.GetDocumentContent(targetUri!) ?? "";
            var targetLines = SplitLines(targetContent);
            var targetTokens = workspace.GetTokens(targetUri!);

            // #505 mode 1: the target may already import the moved declaration
            // from the source module (relocating a declaration to its consumer
            // is the most common move). That import is now invalid — the name is
            // declared locally and no longer exported by the source — so strip
            // the moved name from it (dropping the line when it was the only
            // name).
            var invalidImport = targetModule!.Imports.FirstOrDefault(
                i => i.ModulePath == sourceModule.Name && i.TypeList.Contains(declName));
            if (invalidImport is not null)
                edits.Add(RewriteWithout(targetUri!, invalidImport, declName));

            // Imports go right after the target's module/namespace/import header,
            // merging into existing selective imports where present.
            foreach (var (module, names) in neededImports)
            {
                var edit = EnsureImport(targetUri!, targetModule!, targetTokens, module, names);
                if (edit is not null)
                    edits.Add(edit);
            }

            // The declaration is appended after the last non-blank line
            var lastContentLine = targetLines.Length;
            while (lastContentLine > 0 && string.IsNullOrWhiteSpace(targetLines[lastContentLine - 1]))
                lastContentLine--;

            edits.Add(new RangeEdit(
                targetUri!, lastContentLine + 1, 1, lastContentLine + 1, 1,
                "\n" + declText + "\n"));
        }

        // 6e. Referencing modules: re-point their imports at the new home
        foreach (var referencingUri in referencingUris)
        {
            var referencingModule = workspace.GetDocumentModule(referencingUri);
            if (referencingModule is null)
                continue;

            var referencingTokens = workspace.GetTokens(referencingUri);

            var sourceImport = referencingModule.Imports
                .FirstOrDefault(i => i.ModulePath == sourceModule.Name);
            var alreadyImportsTarget = referencingModule.Imports.Any(i => i.ModulePath == targetModuleName);

            var selectivelyImportsDecl = sourceImport is not null && sourceImport.TypeList.Contains(declName);

            if (selectivelyImportsDecl && alreadyImportsTarget)
            {
                // The module already imports the new home: drop the moved name
                // from the source import and merge it into the existing target
                // import instead of adding a duplicate line (#428).
                edits.Add(RewriteWithout(referencingUri, sourceImport!, declName));

                var mergeEdit = EnsureImport(
                    referencingUri, referencingModule, referencingTokens, targetModuleName, new[] { declName });
                if (mergeEdit is not null)
                    edits.Add(mergeEdit);
            }
            else if (selectivelyImportsDecl)
            {
                // Selective import, no existing target import: split the moved
                // name out into its own import kept next to the source import.
                // The source import keeps its `as <Alias>` so the remaining
                // names' alias-qualified references keep resolving (#529 review).
                var remaining = sourceImport!.TypeList.Where(n => n != declName).ToList();
                var newImportText = $"import {targetModuleName} {{ {declName} }}";
                var rewritten = remaining.Count > 0
                    ? $"{FormatSelectiveImport(sourceModule.Name, sourceImport.Alias, remaining)}\n{newImportText}\n"
                    : $"{newImportText}\n";

                edits.Add(new RangeEdit(
                    referencingUri, sourceImport.Location.Line, 1, sourceImport.Location.Line + 1, 1,
                    rewritten));
            }
            else
            {
                // Full import (or none found): add a dedicated import of the new
                // home — placed after any namespace clause, merged into an
                // existing selective import when present.
                var edit = EnsureImport(
                    referencingUri, referencingModule, referencingTokens, targetModuleName, new[] { declName });
                if (edit is not null)
                    edits.Add(edit);
            }
        }

        return new MoveOutcome(
            edits.OrderBy(e => e.Uri).ThenBy(e => e.StartLine).ToList(), null, newFile);
    }

    // -------------------------------------------------------------------------
    // Cycle detection
    // -------------------------------------------------------------------------

    private static RenameRefusal? CheckForCycle(
        TrulicWorkspace workspace, ModuleDecl sourceModule, string targetModuleName,
        HashSet<string> dependsOnSource, bool sourceStillUses,
        string sourceUri, int line, int column, string declName)
    {
        // Edges after the move: existing imports of all modules, plus
        //   target -> source (when the moved declaration needs source symbols)
        //   source -> target (when source still uses the moved declaration)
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

    // -------------------------------------------------------------------------
    // Declaration spans
    // -------------------------------------------------------------------------

    private static AstNode? FindTopLevelDeclarationAt(ModuleDecl module, string[] lines, int line)
    {
        foreach (var decl in module.Declarations)
        {
            var (start, end) = GetDeclarationSpan(module, decl, lines);
            if (line >= start && line <= end)
                return decl;
        }
        return null;
    }

    /// <summary>
    /// The whole-line span of a declaration including its doc comments, tag
    /// applications, and nested blocks. AST nodes only carry start positions, so
    /// the end is derived from the next declaration's (adjusted) start.
    /// </summary>
    internal static (int StartLine, int EndLine) GetDeclarationSpan(
        ModuleDecl module, AstNode declaration, string[] lines)
    {
        var ordered = module.Declarations.OrderBy(d => d.Location.Line).ToList();
        var index = ordered.IndexOf(declaration);

        var start = AdjustedStartLine(declaration);

        int end;
        if (index >= 0 && index < ordered.Count - 1)
        {
            end = AdjustedStartLine(ordered[index + 1]) - 1;
        }
        else
        {
            end = lines.Length;
        }

        // Trim trailing blank lines off the span
        while (end > start && string.IsNullOrWhiteSpace(lines[end - 1]))
            end--;

        return (start, end);
    }

    /// <summary>The first line of a declaration including its doc comment and tags.</summary>
    private static int AdjustedStartLine(AstNode declaration)
    {
        var candidates = new List<int> { declaration.Location.Line };

        void Consider(SourceLocation? location)
        {
            if (location is { Line: > 0 })
                candidates.Add(location.Line);
        }

        switch (declaration)
        {
            case ShapeDecl shape:
                Consider(shape.Doc?.Location);
                foreach (var tag in shape.Tags) Consider(tag.Location);
                break;
            case EntityDecl entity:
                Consider(entity.Doc?.Location);
                foreach (var tag in entity.Tags) Consider(tag.Location);
                break;
            case FunctionDecl function:
                Consider(function.Doc?.Location);
                break;
            case TypeAliasDecl alias:
                Consider(alias.Doc?.Location);
                break;
            case UnionDecl union:
                Consider(union.Doc?.Location);
                break;
            case ErrorDecl error:
                Consider(error.Doc?.Location);
                break;
            case TraitDecl trait:
                Consider(trait.Doc?.Location);
                break;
        }

        return candidates.Min();
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static string? NameOf(AstNode declaration) => declaration switch
    {
        ShapeDecl shape => shape.Name,
        EntityDecl entity => entity.Name,
        UnionDecl union => union.Name,
        ErrorDecl error => error.Name,
        TraitDecl trait => trait.Name,
        TypeAliasDecl alias => alias.Name,
        FunctionDecl function => function.Name,
        TagDecl tag => tag.Name,
        ProjectionDecl projection => projection.Name,
        _ => null,
    };

    private static SymbolKey KeyOf(AstNode declaration, string name, string moduleName)
    {
        var kind = declaration switch
        {
            FunctionDecl or ProjectionDecl => SymbolKind.Function,
            TagDecl => SymbolKind.Tag,
            _ => SymbolKind.Type,
        };
        return new SymbolKey(kind, moduleName, "", name);
    }

    /// <summary>
    /// The line where a new import statement should be inserted. After the last
    /// existing import when the module has any; otherwise after the module
    /// header — and after a <c>namespace</c> clause when the file declares one,
    /// since the grammar requires <c>namespace</c> before any import. Inserting
    /// above the clause would make the file no longer parse (#505 mode 2).
    /// </summary>
    private static int ImportInsertionLine(ModuleDecl module, IReadOnlyList<Token> tokens)
    {
        if (module.Imports.Count > 0)
            return module.Imports.Max(i => i.Location.Line) + 1;

        var line = module.Location.Line;
        // A non-null NamespacePrefix means this file carries a `namespace`
        // clause (a project-wide prefix from trulic.json has no clause here).
        if (module.NamespacePrefix is not null)
        {
            var nsLine = NamespaceClauseLine(tokens);
            if (nsLine > line)
                line = nsLine;
        }
        return line + 1;
    }

    /// <summary>The 1-based line of the file's <c>namespace</c> clause, or 0 when absent.</summary>
    private static int NamespaceClauseLine(IReadOnlyList<Token> tokens)
    {
        foreach (var token in tokens)
        {
            if (token.Kind == TokenKind.Namespace)
                return token.Line;
        }
        return 0;
    }

    /// <summary>
    /// Produces the edit that ensures <paramref name="moduleName"/> is imported
    /// with <paramref name="names"/>: merges the missing names into an existing
    /// selective import of that module (sorted, deduped), returns null when a
    /// full import already covers them or nothing is missing, and otherwise
    /// inserts a fresh import line at <see cref="ImportInsertionLine"/>.
    /// </summary>
    private static RangeEdit? EnsureImport(
        string uri, ModuleDecl module, IReadOnlyList<Token> tokens,
        string moduleName, IEnumerable<string> names)
    {
        var wanted = names.Where(n => n.Length > 0).ToList();
        if (wanted.Count == 0)
            return null;

        // A whole-module import (`import Mod`) already brings every name.
        if (module.Imports.Any(i => i.ModulePath == moduleName && i.TypeList.Count == 0))
            return null;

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
                return null; // every wanted name is already imported

            // Preserve the existing import's `as <Alias>` when rewriting the
            // merged line: an aliased selective import registers both the bare
            // and the alias-qualified name, so the newly merged (bare-referenced)
            // name still resolves while existing `Alias.Name` references keep
            // working. Dropping the alias would break them (#529 review).
            return new RangeEdit(
                uri, existing.Location.Line, 1, existing.Location.Line + 1, 1,
                FormatSelectiveImport(moduleName, existing.Alias, merged) + "\n");
        }

        var line = ImportInsertionLine(module, tokens);
        return new RangeEdit(
            uri, line, 1, line, 1,
            FormatSelectiveImport(moduleName, null, wanted.OrderBy(n => n, StringComparer.Ordinal)) + "\n");
    }

    /// <summary>
    /// Rewrites a selective import with one name removed — deleting the whole
    /// line when it was the only name. Preserves any <c>as &lt;Alias&gt;</c>
    /// clause so the remaining names' alias-qualified references keep resolving
    /// (#529 review).
    /// </summary>
    private static RangeEdit RewriteWithout(string uri, ImportDecl import, string name)
    {
        var remaining = import.TypeList.Where(n => n != name).ToList();
        return remaining.Count > 0
            ? new RangeEdit(
                uri, import.Location.Line, 1, import.Location.Line + 1, 1,
                FormatSelectiveImport(import.ModulePath, import.Alias, remaining) + "\n")
            : new RangeEdit(uri, import.Location.Line, 1, import.Location.Line + 1, 1, "");
    }

    /// <summary>Renders a selective import line, preserving an optional alias.</summary>
    private static string FormatSelectiveImport(string modulePath, string? alias, IEnumerable<string> names)
    {
        var aliasClause = string.IsNullOrEmpty(alias) ? "" : $" as {alias}";
        return $"import {modulePath}{aliasClause} {{ {string.Join(", ", names)} }}";
    }

    private static string[] SplitLines(string content) =>
        content.Replace("\r\n", "\n").Split('\n');
}
