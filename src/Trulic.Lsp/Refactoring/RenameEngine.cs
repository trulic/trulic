namespace Trulic.Lsp.Refactoring;

/// <summary>A single text replacement. Positions are 1-based (Trulic convention).</summary>
public sealed record RenameEdit(string Uri, int Line, int Column, int Length, string NewText);

/// <summary>
/// A rename refusal: the edit is withheld entirely and this diagnostic explains
/// why, pointing at the symbol occurrence the request started from.
/// </summary>
public sealed record RenameRefusal(string Code, string Message, string Uri, int Line, int Column);

/// <summary>The renameable range and current name, for prepareRename.</summary>
public sealed record RenameRange(int Line, int Column, int Length, string Placeholder);

/// <summary>
/// A file rename that accompanies a module rename: the .trulic file follows the
/// module's new last segment. Applied only when the client supports
/// workspaceEdit.resourceOperations.
/// </summary>
public sealed record FileRename(string OldUri, string NewUri);

/// <summary>Outcome of prepareRename: a range, a refusal, or neither (not a symbol).</summary>
public sealed record PrepareRenameOutcome(RenameRange? Range, RenameRefusal? Refusal);

/// <summary>
/// Outcome of a rename: either Edits (success — possibly empty for a no-op) or
/// Refusal. Document versions accompany the edits so the client can refuse
/// stale applications.
/// </summary>
public sealed record RenameOutcome(
    IReadOnlyList<RenameEdit>? Edits,
    RenameRefusal? Refusal,
    IReadOnlyDictionary<string, int?> DocumentVersions,
    SymbolKey? Symbol,
    string? OldName,
    string? NewName)
{
    /// <summary>File renames accompanying a module rename (empty otherwise).</summary>
    public IReadOnlyList<FileRename> FileRenames { get; init; } = [];

    public static RenameOutcome Refused(RenameRefusal refusal) =>
        new(null, refusal, new Dictionary<string, int?>(), null, null, null);

    public static RenameOutcome NotASymbol() =>
        new(null, null, new Dictionary<string, int?>(), null, null, null);
}

/// <summary>
/// Pure rename logic: prepareRename refusal vocabulary, workspace edit
/// generation, conflict detection, and name validation.
/// </summary>
public static class RenameEngine
{
    /// <summary>Determines whether the symbol at the position can be renamed.</summary>
    public static PrepareRenameOutcome PrepareRename(
        TrulicWorkspace workspace, string uri, int line, int column)
    {
        var graph = workspace.GetSymbolGraph();
        var occurrence = graph.FindOccurrenceAt(uri, line, column);
        if (occurrence is null)
            return new PrepareRenameOutcome(null, null);

        var refusal = CheckRenameable(workspace, graph, occurrence);
        if (refusal is not null)
            return new PrepareRenameOutcome(null, refusal);

        var span = occurrence.Span;
        return new PrepareRenameOutcome(
            new RenameRange(span.Line, span.Column, span.Length, occurrence.Key.Name), null);
    }

    /// <summary>
    /// Computes the workspace edits renaming the symbol at the position to
    /// <paramref name="newName"/>, or a refusal.
    /// </summary>
    public static RenameOutcome Rename(
        TrulicWorkspace workspace, string uri, int line, int column, string newName)
    {
        var graph = workspace.GetSymbolGraph();
        var occurrence = graph.FindOccurrenceAt(uri, line, column);
        if (occurrence is null)
            return RenameOutcome.NotASymbol();

        // Identifiers canonicalize to NFC at lex time (#579), so a new name the
        // client sends in a decomposed form is the SAME name once written. Fold
        // it here, before validation and conflict detection, so the checks and
        // the emitted edits all speak the canonical spelling — otherwise a
        // legal NFD name is refused as invalid and a "rename" to the equivalent
        // spelling is treated as a change.
        newName = TrulicIdentifier.Canonicalize(newName);

        var key = occurrence.Key;

        var refusal = CheckRenameable(workspace, graph, occurrence)
            ?? CheckNewName(key, newName, occurrence)
            ?? (newName == key.Name
                ? null
                : CheckConflicts(workspace, graph, key, newName, occurrence)
                    ?? CheckIdentityFieldCollision(graph, key, newName, occurrence)
                    ?? CheckIdentityFieldShadow(graph, key, occurrence));

        if (refusal is not null)
            return RenameOutcome.Refused(refusal);

        if (newName == key.Name)
            return new RenameOutcome([], null, new Dictionary<string, int?>(), key, key.Name, newName);

        // Collect every span to rewrite: the definition plus all references
        var spans = new List<SymbolSpan>();
        if (graph.GetDefinition(key) is { } definition)
            spans.Add(definition.NameSpan);
        foreach (var reference in graph.GetReferences(key))
        {
            // The verify subject keyword `it` (ADR-0012) is a reference for
            // find-references but not a rename target — rewriting the fixed
            // keyword to the new name leaves an unparsable verify row.
            if (reference.Usage == UsageKind.SubjectKeyword)
                continue;
            spans.Add(reference.Span);
        }

        // Dedup: a span can surface through multiple walks (e.g. qualified
        // names); rename must touch each location exactly once
        var primaryEdits = spans
            .GroupBy(s => (s.Uri, s.Line, s.Column))
            .Select(g => g.First())
            .Select(s => new RenameEdit(s.Uri, s.Line, s.Column, s.Length, newName));

        // Renaming an entity carries its conventional identity field {Name}Id
        // along (Product -> Item also renames ProductId -> ItemId) so the
        // convention that drives equality/hashing doesn't break invisibly (#386).
        var edits = primaryEdits
            .Concat(ComputeIdentityFieldEdits(graph, key, newName))
            .OrderBy(e => e.Uri).ThenBy(e => e.Line).ThenBy(e => e.Column)
            .ToList();

        if (CheckHostMemberName(workspace, edits, key, newName, occurrence) is { } hostRefusal)
            return RenameOutcome.Refused(hostRefusal);

        var versions = edits
            .Select(e => e.Uri)
            .Distinct()
            .ToDictionary(u => u, workspace.GetDocumentVersion);

        return new RenameOutcome(edits, null, versions, key, key.Name, newName)
        {
            FileRenames = ComputeFileRenames(graph, key, newName),
        };
    }

    /// <summary>
    /// A rename to a name the host type cannot carry (TRULIC2169) is refused
    /// with the analyzer's own message. Every document is read again with all
    /// of the rename's edits applied, and both programs, before and after, go
    /// through the analysis the compiler runs (<see cref="SemanticAnalyzer.Analyze"/>),
    /// so the rename and the build judge alike: a union a shape decorates, or
    /// one a shape in another module governs, is read as the compiler reads
    /// it. The rename is refused when the result carries a refusal the program
    /// did not carry before, even where another one goes. A refusal is the
    /// same one before and after when it is in the same document, at the same
    /// place once the edits move it, under the same rule: what is refused is
    /// read as data, never from the message, so an unchanged refusal always
    /// matches itself.
    /// </summary>
    private static RenameRefusal? CheckHostMemberName(
        TrulicWorkspace workspace, IReadOnlyList<RenameEdit> edits, SymbolKey key, string newName,
        SymbolOccurrence occurrence)
    {
        var editsByUri = edits.GroupBy(e => e.Uri).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var documents = new List<(string Uri, ModuleDecl Before, ModuleDecl After)>();
        foreach (var uri in workspace.GetAllDocumentUris())
        {
            if (workspace.GetDocumentModule(uri) is not { } before)
                continue;
            var after = before;
            if (editsByUri.ContainsKey(uri))
            {
                // A document the rename edits but that does not read again
                // cannot be judged, and the rename's other checks own it.
                if (workspace.GetDocumentContent(uri) is not { } text
                    || TrulicParser.TryParse(Applied(text, editsByUri[uri])).Module is not { } parsed)
                    return null;
                after = parsed;
            }
            documents.Add((uri, before, after));
        }

        var uriBefore = UrisByModule(documents.Select(d => (d.Before.Name, d.Uri)));
        var uriAfter = UrisByModule(documents.Select(d => (d.After.Name, d.Uri)));
        var carried = SemanticAnalyzer.Analyze([.. documents.Select(d => d.Before)]).HostMemberNameRefusals
            .Where(r => uriBefore.ContainsKey(r.Module))
            .Select(r =>
            {
                var uri = uriBefore[r.Module];
                IReadOnlyList<RenameEdit> moved = editsByUri.TryGetValue(uri, out var own) ? own : Array.Empty<RenameEdit>();
                return (uri, Moved(r.Refusal.Diagnostic.Location, moved), r.Refusal.Rule);
            })
            .ToHashSet();
        var introduced = SemanticAnalyzer.Analyze([.. documents.Select(d => d.After)]).HostMemberNameRefusals
            .FirstOrDefault(r => uriAfter.TryGetValue(r.Module, out var uri)
                                 && !carried.Contains((uri, r.Refusal.Diagnostic.Location, r.Refusal.Rule)));
        if (introduced.Refusal is null)
            return null;
        var span = occurrence.Span;
        return new RenameRefusal(
            DiagnosticCodes.HostMemberName,
            $"Cannot rename '{key.Name}' to '{newName}': {introduced.Refusal.Diagnostic.Message}",
            span.Uri, span.Line, span.Column);
    }

    /// <summary>The document each module name is read from; the first
    /// document wins where two declare one module.</summary>
    private static Dictionary<string, string> UrisByModule(IEnumerable<(string Module, string Uri)> documents)
    {
        var uris = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (module, uri) in documents)
            uris.TryAdd(module, uri);
        return uris;
    }

    /// <summary>Where <paramref name="at"/> lands once <paramref name="edits"/>
    /// are applied: an edit earlier on its line moves it by the change in
    /// length. A name never spans a line, so no line moves.</summary>
    private static SourceLocation Moved(SourceLocation at, IReadOnlyList<RenameEdit> edits) =>
        new(at.Line, at.Column + edits
            .Where(e => e.Line == at.Line && e.Column < at.Column)
            .Sum(e => e.NewText.Length - e.Length));

    /// <summary>The text with the edits applied, each a 1-based line and
    /// column under the lexer's line model (<see cref="Lexer.LineStarts"/>),
    /// applied right to left so an edit does not move the next one.</summary>
    private static string Applied(string text, IEnumerable<RenameEdit> edits)
    {
        var starts = Lexer.LineStarts(text);
        var builder = new System.Text.StringBuilder(text);
        foreach (var (edit, offset) in edits
                     .Select(e => (Edit: e, Offset: starts[e.Line - 1] + e.Column - 1))
                     .OrderByDescending(e => e.Offset))
            builder.Remove(offset, edit.Length).Insert(offset, edit.NewText);
        return builder.ToString();
    }

    /// <summary>
    /// A module rename also renames the file when the file follows the
    /// last-segment naming convention (Acme.Shared lives in Shared.trulic).
    /// Files with unconventional names are left alone.
    /// </summary>
    private static IReadOnlyList<FileRename> ComputeFileRenames(
        SymbolGraph graph, SymbolKey key, string newName)
    {
        if (key.Kind != SymbolKind.Module)
            return [];

        var definition = graph.GetDefinition(key);
        if (definition is null)
            return [];

        var oldLastSegment = key.Name.Split('.')[^1];
        var newLastSegment = newName.Split('.')[^1];
        if (oldLastSegment == newLastSegment)
            return [];

        var oldUri = definition.NameSpan.Uri;
        var expectedFileName = oldLastSegment + ".trulic";
        var slashIndex = oldUri.LastIndexOf('/');
        var currentFileName = slashIndex >= 0 ? oldUri[(slashIndex + 1)..] : oldUri;

        // Windows and macOS file systems are case-insensitive: a file named
        // "shared.trulic" still follows the convention for module ...Shared
        if (!string.Equals(currentFileName, expectedFileName, PathComparison.ForPaths))
            return [];

        var newUri = oldUri[..(slashIndex + 1)] + newLastSegment + ".trulic";
        return [new FileRename(oldUri, newUri)];
    }

    /// <summary>
    /// When an entity is renamed, its conventional identity field <c>{Name}Id</c>
    /// is renamed to <c>{NewName}Id</c> in the same workspace edit — the field's
    /// definition, its ordinary references, and its bare reads inside the entity's
    /// own <c>check</c>/transition expressions (which the graph records as
    /// fields-as-locals, not field references). The bare <c>Id</c> field is
    /// entity-name-independent and left alone. A target-name collision is refused
    /// earlier by <see cref="CheckIdentityFieldCollision"/>; the target-exists guard
    /// below therefore remains only as a defensive safety net (unreachable in the
    /// normal flow). Ambiguous field declarations are skipped.
    /// </summary>
    private static List<RenameEdit> ComputeIdentityFieldEdits(
        SymbolGraph graph, SymbolKey key, string newName)
    {
        if (key.Kind != SymbolKind.Type)
            return [];

        if (graph.GetDefinition(key)?.Declaration is not EntityDecl entity)
            return [];

        // An explicit identity clause opts out of the {Name}Id convention: the
        // identity field is pinned to its explicit name, so an entity rename must
        // not touch it (renaming the field without rewriting the clause would break
        // identity resolution, and rewriting the author's explicit choice is wrong).
        if (entity.ExplicitIdentityFields is not null)
            return [];

        var oldFieldName = key.Name + "Id";
        var newFieldName = newName + "Id";

        var fieldKey = new SymbolKey(SymbolKind.Field, key.Module, key.Name, oldFieldName);
        var fieldDefinition = graph.GetDefinition(fieldKey);
        if (fieldDefinition is null || graph.HasAmbiguousDefinitions(fieldKey))
            return [];

        // A field already named {NewName}Id would collide — leave the convention
        // field untouched rather than emit a conflicting edit.
        var targetKey = new SymbolKey(SymbolKind.Field, key.Module, key.Name, newFieldName);
        if (graph.GetDefinition(targetKey) is not null)
            return [];

        var spans = new List<SymbolSpan> { fieldDefinition.NameSpan };
        foreach (var reference in graph.GetReferences(fieldKey))
            spans.Add(reference.Span);

        // Bare reads of the identity field inside the entity's own check /
        // transition expressions are recorded as fields-as-locals (container = the
        // entity name), not field references, so they'd be missed above and left
        // dangling. Carry them too. A nested binding (let / lambda / match-pattern /
        // transition parameter) sharing the name conflates the reads under one key,
        // and that case is refused upstream by CheckIdentityFieldShadow — so here the
        // collected local reads are unambiguously the field's.
        var localKey = new SymbolKey(SymbolKind.Local, key.Module, key.Name, oldFieldName);
        foreach (var reference in graph.GetReferences(localKey))
            spans.Add(reference.Span);

        return spans
            .GroupBy(s => (s.Uri, s.Line, s.Column))
            .Select(g => g.First())
            .Select(s => new RenameEdit(s.Uri, s.Line, s.Column, s.Length, newFieldName))
            .ToList();
    }

    /// <summary>
    /// Refuses an entity rename that would silently shift its conventional identity.
    /// When the entity's conventional identity field <c>{OldName}Id</c> exists and a
    /// field of the target name <c>{NewName}Id</c> already exists, the sync cannot
    /// carry the identity over: applying only the entity-name rename would orphan
    /// <c>{OldName}Id</c> and re-resolve the <c>{Name}Id</c> convention onto the
    /// pre-existing field — silently moving equality/hashing to a different field
    /// (the #386 footgun). Refuse rather than apply a partial, identity-shifting edit.
    /// </summary>
    private static RenameRefusal? CheckIdentityFieldCollision(
        SymbolGraph graph, SymbolKey key, string newName, SymbolOccurrence occurrence)
    {
        if (key.Kind != SymbolKind.Type)
            return null;
        if (graph.GetDefinition(key)?.Declaration is not EntityDecl entity)
            return null;
        if (entity.ExplicitIdentityFields is not null)
            return null;

        var oldFieldName = key.Name + "Id";
        var newFieldName = newName + "Id";

        var fieldKey = new SymbolKey(SymbolKind.Field, key.Module, key.Name, oldFieldName);
        if (graph.GetDefinition(fieldKey) is null || graph.HasAmbiguousDefinitions(fieldKey))
            return null;

        var targetKey = new SymbolKey(SymbolKind.Field, key.Module, key.Name, newFieldName);
        if (graph.GetDefinition(targetKey) is null)
            return null;

        var span = occurrence.Span;
        return new RenameRefusal(
            DiagnosticCodes.RenameConflict,
            $"Cannot rename '{key.Name}' to '{newName}': the conventional identity field "
            + $"'{oldFieldName}' would be orphaned and identity would shift to the existing field "
            + $"'{newFieldName}'. Rename or remove '{newFieldName}', or declare an explicit "
            + $"identity, first.",
            span.Uri, span.Line, span.Column);
    }

    /// <summary>
    /// Refuses an entity rename when its conventional identity field name is also
    /// bound as a local — a <c>let</c>, lambda parameter, match-pattern binding, or
    /// transition parameter — anywhere in the entity's <c>check</c>/transition
    /// expressions. Those bindings and the field's bare reads are recorded under one
    /// and the same local key (container = the entity name), so they cannot be told
    /// apart per occurrence: renaming the field would either miss a genuine field
    /// read or rewrite the shadowing binding. Detection is AST-based (via
    /// <see cref="EntityIdentityAnalyzer.CollectCheckAndTransitionBindingNames"/>) so
    /// it covers binding kinds the graph records without a definition (transition
    /// parameters), not just those it does. Refuse rather than emit a corrupting
    /// partial edit. Rare, and poor style anyway.
    /// </summary>
    private static RenameRefusal? CheckIdentityFieldShadow(
        SymbolGraph graph, SymbolKey key, SymbolOccurrence occurrence)
    {
        if (key.Kind != SymbolKind.Type)
            return null;
        if (graph.GetDefinition(key)?.Declaration is not EntityDecl entity)
            return null;
        if (entity.ExplicitIdentityFields is not null)
            return null;

        var oldFieldName = key.Name + "Id";
        var fieldKey = new SymbolKey(SymbolKind.Field, key.Module, key.Name, oldFieldName);
        if (graph.GetDefinition(fieldKey) is null || graph.HasAmbiguousDefinitions(fieldKey))
            return null;

        if (!EntityIdentityAnalyzer.CollectCheckAndTransitionBindingNames(entity).Contains(oldFieldName))
            return null;

        var span = occurrence.Span;
        return new RenameRefusal(
            DiagnosticCodes.RenameConflict,
            $"Cannot rename '{key.Name}': its identity field '{oldFieldName}' is also bound as a "
            + $"local (a let, lambda parameter, match-pattern binding, or transition parameter) "
            + $"inside a check or transition, so its reads cannot be renamed unambiguously. "
            + $"Resolve the name shadowing, or rename '{oldFieldName}' manually, first.",
            span.Uri, span.Line, span.Column);
    }

    // -------------------------------------------------------------------------
    // Refusal checks
    // -------------------------------------------------------------------------

    private static RenameRefusal? CheckRenameable(
        TrulicWorkspace workspace, SymbolGraph graph, SymbolOccurrence occurrence)
    {
        var key = occurrence.Key;
        var span = occurrence.Span;

        if (key.Kind == SymbolKind.FulfillsId)
        {
            return new RenameRefusal(
                DiagnosticCodes.RenameInformationalSymbol,
                $"'{key.Name}' is an external spec ID. It can be found across the workspace but is owned by an external system and cannot be renamed from here.",
                span.Uri, span.Line, span.Column);
        }

        if (key.Module == "builtin")
        {
            return new RenameRefusal(
                DiagnosticCodes.RenameBuiltInSymbol,
                $"'{key.Name}' is a built-in type and cannot be renamed.",
                span.Uri, span.Line, span.Column);
        }

        var definition = graph.GetDefinition(key);

        // Without a reachable definition the rename cannot be applied safely
        if (definition is null && key.Kind != SymbolKind.Local)
        {
            return new RenameRefusal(
                DiagnosticCodes.RenameOutsideWorkspace,
                $"The definition of '{key.Name}' is not part of this workspace and cannot be renamed.",
                span.Uri, span.Line, span.Column);
        }

        // Read-only by provenance: definitions outside the workspace root
        // (stdlib resolved from an installed path, vendored libraries)
        if (definition is not null &&
            workspace.RootPath is not null &&
            !workspace.IsInWorkspaceRoot(definition.NameSpan.Uri))
        {
            return new RenameRefusal(
                DiagnosticCodes.RenameOutsideWorkspace,
                $"'{key.Name}' is defined outside the workspace root ({definition.NameSpan.Uri}) and is read-only.",
                span.Uri, span.Line, span.Column);
        }

        // More than one declaration collides on this key (duplicate declarations
        // mid-edit, or same-named bindings in sibling scopes). Only one definition
        // span survives in the graph, so renaming would silently skip the others —
        // refuse rather than partially apply.
        if (graph.HasAmbiguousDefinitions(key))
        {
            return new RenameRefusal(
                DiagnosticCodes.RenameAmbiguousSymbol,
                $"Cannot rename '{key.Name}': it has more than one declaration with the same name, so the rename cannot tell them apart. Resolve the duplicate declarations first.",
                span.Uri, span.Line, span.Column);
        }

        return null;
    }

    private static RenameRefusal? CheckNewName(SymbolKey key, string newName, SymbolOccurrence occurrence)
    {
        var span = occurrence.Span;

        string? problem = null;

        if (string.IsNullOrEmpty(newName))
        {
            problem = "the new name is empty";
        }
        else if (key.Kind == SymbolKind.Module)
        {
            // Dotted module path: every segment must be a valid uppercase identifier
            var segments = newName.Split('.');
            if (segments.Any(s => !IsValidIdentifier(s, requireUppercase: true)))
                problem = $"'{newName}' is not a valid dotted module name";
        }
        else if (!IsValidIdentifier(newName, requireUppercase: key.Kind != SymbolKind.Local))
        {
            var expectedCase = key.Kind == SymbolKind.Local ? "lowercase" : "an uppercase";
            problem = $"'{newName}' is not a valid {KindLabel(key.Kind)} name (must start with {expectedCase} letter and contain only letters, digits, and underscores)";
        }

        return problem is null
            ? null
            : new RenameRefusal(
                DiagnosticCodes.RenameInvalidName,
                $"Cannot rename '{key.Name}': {problem}.",
                span.Uri, span.Line, span.Column);
    }

    private static RenameRefusal? CheckConflicts(
        TrulicWorkspace workspace, SymbolGraph graph, SymbolKey key, string newName, SymbolOccurrence occurrence)
    {
        var span = occurrence.Span;

        switch (key.Kind)
        {
            case SymbolKind.Type:
            case SymbolKind.Function:
            case SymbolKind.Tag:
            {
                // Check every scope where the symbol or its references are visible:
                // the defining module's table plus each referencing document's table
                var affectedUris = new HashSet<string>();
                if (graph.GetDefinition(key) is { } def)
                    affectedUris.Add(def.NameSpan.Uri);
                foreach (var reference in graph.GetReferences(key))
                    affectedUris.Add(reference.Span.Uri);

                foreach (var affectedUri in affectedUris)
                {
                    var table = workspace.GetSymbolTable(affectedUri);
                    if (table is null)
                        continue;

                    var existing = table.ResolveType(newName, includeErrorTypes: true)
                        ?? table.ResolveFunction(newName);
                    if (existing is null)
                        continue;

                    var message = existing.Declaration is BuiltInMarker
                        ? $"Cannot rename '{key.Name}' to '{newName}': '{newName}' is a built-in type."
                        : $"Cannot rename '{key.Name}' to '{newName}': '{newName}' is already declared in module '{existing.ModuleName}' at line {existing.Declaration.Location.Line}.";

                    return new RenameRefusal(
                        DiagnosticCodes.RenameConflict, message, span.Uri, span.Line, span.Column);
                }
                break;
            }

            case SymbolKind.Field:
            case SymbolKind.Variant:
            case SymbolKind.Example:
            {
                // Conflict with a sibling in the same container
                var sibling = graph.AllDefinitions.FirstOrDefault(d =>
                    d.Key.Kind == key.Kind &&
                    d.Key.Module == key.Module &&
                    d.Key.Container == key.Container &&
                    d.Key.Name == newName);

                if (sibling is not null)
                {
                    return new RenameRefusal(
                        DiagnosticCodes.RenameConflict,
                        $"Cannot rename '{key.Name}' to '{newName}': '{key.Container}' already declares '{newName}' at line {sibling.NameSpan.Line}.",
                        span.Uri, span.Line, span.Column);
                }
                break;
            }

            case SymbolKind.Local:
            {
                if (graph.GetDefinition(key)?.Declaration is ParamDecl)
                {
                    var function = workspace.GetAllModules()
                        .FirstOrDefault(module => module.Name == key.Module)?
                        .Declarations.OfType<FunctionDecl>()
                        .FirstOrDefault(candidate => candidate.Name == key.Container);
                    var conflictingBinding = function?.ForallBlocks
                        .SelectMany(block => block.Bindings
                            .Where(binding => binding.Name == newName
                                && (binding.Type is null
                                    || block.Bindings.Any(candidate => candidate.Name == key.Name))))
                        .FirstOrDefault();
                    if (conflictingBinding is not null)
                    {
                        return new RenameRefusal(
                            DiagnosticCodes.RenameConflict,
                            $"Cannot rename '{key.Name}' to '{newName}': '{newName}' is already bound by a forall claim at line {conflictingBinding.Location.Line}.",
                            span.Uri, span.Line, span.Column);
                    }
                }

                var sibling = graph.AllDefinitions.FirstOrDefault(d =>
                    d.Key.Kind == SymbolKind.Local &&
                    d.Key.Module == key.Module &&
                    d.Key.Container == key.Container &&
                    d.Key.Name == newName);

                if (sibling is not null)
                {
                    return new RenameRefusal(
                        DiagnosticCodes.RenameConflict,
                        $"Cannot rename '{key.Name}' to '{newName}': '{newName}' is already in scope in '{key.Container}' at line {sibling.NameSpan.Line}.",
                        span.Uri, span.Line, span.Column);
                }
                break;
            }

            case SymbolKind.Module:
            {
                var existing = graph.AllDefinitions.FirstOrDefault(d =>
                    d.Key.Kind == SymbolKind.Module && d.Key.Name == newName);

                if (existing is not null)
                {
                    return new RenameRefusal(
                        DiagnosticCodes.RenameConflict,
                        $"Cannot rename module '{key.Name}' to '{newName}': a module with that name already exists ({existing.NameSpan.Uri}).",
                        span.Uri, span.Line, span.Column);
                }
                break;
            }
        }

        return null;
    }

    // -------------------------------------------------------------------------
    // Name validation
    // -------------------------------------------------------------------------

    private static bool IsValidIdentifier(string name, bool requireUppercase)
    {
        if (string.IsNullOrEmpty(name))
            return false;

        // The start rule belongs to TrulicIdentifier.IsValid below — `_name` is
        // a legal identifier (only `__` is reserved), so re-deriving it here as
        // `char.IsLetter` would refuse a name the lexer accepts. Casing is a
        // separate question: it is what splits type names from value names, and
        // an underscore is neither upper nor lower, so `_Foo` is a value name.
        if (requireUppercase != char.IsUpper(name[0]))
            return false;

        // Delegate the character rule to the lexer's owner (#579) so a new name
        // typed in a decomposed form is not refused as illegal source. The name
        // is canonicalized before it reaches here, so `IsValid` judges it in
        // exactly the spelling the lexer would store.
        return TrulicIdentifier.IsValid(name);
    }

    private static string KindLabel(SymbolKind kind) => kind switch
    {
        SymbolKind.Type => "type",
        SymbolKind.Function => "function",
        SymbolKind.Field => "field",
        SymbolKind.Variant => "variant",
        SymbolKind.Tag => "tag",
        SymbolKind.Example => "example",
        SymbolKind.Module => "module",
        SymbolKind.Local => "local",
        _ => "symbol",
    };
}
