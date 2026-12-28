using Trulic.Compiler.Syntax.Views;

namespace Trulic.Lsp.Refactoring;

public sealed record RenameEdit(string Uri, int Line, int Column, int Length, string NewText);

public sealed record RenameRefusal(string Code, string Message, string Uri, int Line, int Column);

public sealed record RenameRange(int Line, int Column, int Length, string Placeholder);

public sealed record FileRename(string OldUri, string NewUri);

public sealed record PrepareRenameOutcome(RenameRange? Range, RenameRefusal? Refusal);

public sealed record RenameOutcome(
    IReadOnlyList<RenameEdit>? Edits,
    RenameRefusal? Refusal,
    IReadOnlyDictionary<string, int?> DocumentVersions,
    SymbolKey? Symbol,
    string? OldName,
    string? NewName)
{
    public IReadOnlyList<FileRename> FileRenames { get; init; } = [];

    public static RenameOutcome Refused(RenameRefusal refusal) =>
        new(null, refusal, new Dictionary<string, int?>(), null, null, null);

    public static RenameOutcome NotASymbol() =>
        new(null, null, new Dictionary<string, int?>(), null, null, null);
}

public static class RenameEngine
{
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

    public static RenameOutcome Rename(
        TrulicWorkspace workspace, string uri, int line, int column, string newName)
    {
        var outcome = RenameCore(workspace, uri, line, column, newName);
        // A referenced project's module is read-only (ADR-0050): a rename that would edit one is refused.
        var touched = (outcome.Edits ?? []).Select(e => e.Uri).Concat(outcome.FileRenames.Select(f => f.OldUri));
        if (touched.FirstOrDefault(workspace.IsReadOnly) is { } readOnly)
            return RenameOutcome.Refused(new RenameRefusal(
                DiagnosticCodes.RenameOutsideWorkspace,
                $"Renaming '{outcome.OldName}' would edit '{readOnly}', a module of a referenced project, which is read-only.",
                uri, line, column));
        if (outcome.Edits is not { Count: > 0 })
            return outcome;
        var edits = outcome.Edits.Select(e => new RangeEdit(e.Uri, e.Line, e.Column, e.Line, e.Column + e.Length, e.NewText)
        {
            Version = outcome.DocumentVersions.GetValueOrDefault(e.Uri),
        });
        return RefactorCheck.Refusal(workspace, [.. edits], $"rename '{outcome.OldName}' to '{outcome.NewName}'", uri, line, column, outcome.FileRenames,
                before: workspace.GetSymbolGraph())
            is { } refusal ? RenameOutcome.Refused(refusal) : outcome;
    }

    private static RenameOutcome RenameCore(
        TrulicWorkspace workspace, string uri, int line, int column, string newName)
    {
        var graph = workspace.GetSymbolGraph();
        var occurrence = graph.FindOccurrenceAt(uri, line, column);
        if (occurrence is null)
            return RenameOutcome.NotASymbol();

        newName = TrulicIdentifier.Canonicalize(newName);

        var key = occurrence.Key;

        var together = graph.NamedTogether(key);
        var refusal = together.Select(named => CheckRenameable(workspace, graph, occurrence with { Key = named })).FirstOrDefault(r => r is not null)
            ?? CheckNewName(graph, key, newName, occurrence)
            ?? (newName == key.Name
                ? null
                : together.Select(named => CheckConflicts(workspace, graph, named, newName, occurrence)).FirstOrDefault(r => r is not null)
                    ?? CheckIdentityFieldCollision(graph, key, newName, occurrence)
                    ?? CheckIdentityFieldShadow(graph, key, occurrence));

        if (refusal is not null)
            return RenameOutcome.Refused(refusal);

        if (newName == key.Name)
            return new RenameOutcome([], null, new Dictionary<string, int?>(), key, key.Name, newName);

        // Collect every span to rewrite: the definition plus all references
        var spans = together.Select(graph.GetDefinition).OfType<SymbolDefinition>().Select(definition => definition.NameSpan).ToList();
        foreach (var reference in together.SelectMany(graph.GetReferences))
        {
            if (reference.Usage == UsageKind.SubjectKeyword)
                continue;
            spans.Add(reference.Span);
        }

        var primaryEdits = spans
            .GroupBy(s => (s.Uri, s.Line, s.Column))
            .Select(g => g.First())
            .Select(s => new RenameEdit(s.Uri, s.Line, s.Column, s.Length, newName));

        var edits = primaryEdits
            .Concat(ComputeIdentityFieldEdits(graph, key, newName))
            .OrderBy(e => e.Uri).ThenBy(e => e.Line).ThenBy(e => e.Column)
            .ToList();

        var versions = edits
            .Select(e => e.Uri)
            .Distinct()
            .ToDictionary(u => u, workspace.GetDocumentVersion);

        return new RenameOutcome(edits, null, versions, key, key.Name, newName)
        {
            FileRenames = ComputeFileRenames(graph, key, newName),
        };
    }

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

        if (!string.Equals(currentFileName, expectedFileName, PathComparison.ForPaths))
            return [];

        var newUri = oldUri[..(slashIndex + 1)] + newLastSegment + ".trulic";
        return [new FileRename(oldUri, newUri)];
    }

    private static List<RenameEdit> ComputeIdentityFieldEdits(
        SymbolGraph graph, SymbolKey key, string newName)
    {
        if (key.Kind != SymbolKind.Type)
            return [];

        if (graph.GetDefinition(key)?.BoundDeclaration is not BoundEntityDecl entity)
            return [];

        if (entity.IdentityFields is not null)
            return [];

        var oldFieldName = key.Name + "Id";
        var newFieldName = newName + "Id";

        var fieldKey = new SymbolKey(SymbolKind.Field, key.Module, key.Name, oldFieldName);
        var fieldDefinition = graph.GetDefinition(fieldKey);
        if (fieldDefinition is null || graph.HasAmbiguousDefinitions(fieldKey))
            return [];

        var targetKey = new SymbolKey(SymbolKind.Field, key.Module, key.Name, newFieldName);
        if (graph.GetDefinition(targetKey) is not null)
            return [];

        var spans = new List<SymbolSpan> { fieldDefinition.NameSpan };
        foreach (var reference in graph.GetReferences(fieldKey))
            spans.Add(reference.Span);

        var localKey = new SymbolKey(SymbolKind.Local, key.Module, key.Name, oldFieldName);
        foreach (var reference in graph.GetReferences(localKey))
            spans.Add(reference.Span);

        return spans
            .GroupBy(s => (s.Uri, s.Line, s.Column))
            .Select(g => g.First())
            .Select(s => new RenameEdit(s.Uri, s.Line, s.Column, s.Length, newFieldName))
            .ToList();
    }

    private static RenameRefusal? CheckIdentityFieldCollision(
        SymbolGraph graph, SymbolKey key, string newName, SymbolOccurrence occurrence)
    {
        if (key.Kind != SymbolKind.Type)
            return null;
        if (graph.GetDefinition(key)?.BoundDeclaration is not BoundEntityDecl entity)
            return null;
        if (entity.IdentityFields is not null)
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

    private static RenameRefusal? CheckIdentityFieldShadow(
        SymbolGraph graph, SymbolKey key, SymbolOccurrence occurrence)
    {
        if (key.Kind != SymbolKind.Type)
            return null;
        if (graph.GetDefinition(key)?.BoundDeclaration is not BoundEntityDecl entity)
            return null;
        if (entity.IdentityFields is not null)
            return null;

        var oldFieldName = key.Name + "Id";
        var fieldKey = new SymbolKey(SymbolKind.Field, key.Module, key.Name, oldFieldName);
        if (graph.GetDefinition(fieldKey) is null || graph.HasAmbiguousDefinitions(fieldKey))
            return null;

        if (!CollectCheckAndTransitionBindingNames(entity).Contains(oldFieldName))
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

    private static RenameRefusal? CheckRenameable(
        TrulicWorkspace workspace, SymbolGraph graph, SymbolOccurrence occurrence)
    {
        var key = occurrence.Key;
        var span = occurrence.Span;

        if (graph.HasHiddenUses(key))
            return new RenameRefusal(DiagnosticCodes.RenameConflict,
                "Cannot rename this symbol because some references are unavailable.", span.Uri, span.Line, span.Column);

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

        // `value` in a check of an alias, or another name the language binds.
        if (definition is null && key.Kind == SymbolKind.Local)
        {
            return new RenameRefusal(
                DiagnosticCodes.RenameBuiltInSymbol,
                $"'{key.Name}' is a name that the language gives, so it cannot be renamed.",
                span.Uri, span.Line, span.Column);
        }

        // Without a reachable definition the rename cannot be applied safely
        if (definition is null)
        {
            return new RenameRefusal(
                DiagnosticCodes.RenameOutsideWorkspace,
                $"The definition of '{key.Name}' is not part of this workspace and cannot be renamed.",
                span.Uri, span.Line, span.Column);
        }

        if (definition is not null &&
            workspace.RootPath is not null &&
            !workspace.IsInWorkspaceRoot(definition.NameSpan.Uri))
        {
            return new RenameRefusal(
                DiagnosticCodes.RenameOutsideWorkspace,
                $"'{key.Name}' is defined outside the workspace root ({definition.NameSpan.Uri}) and is read-only.",
                span.Uri, span.Line, span.Column);
        }

        if (key.Kind == SymbolKind.Module && definition is not null && !workspace.ProjectParses(definition.NameSpan.Uri))
            return new RenameRefusal(DiagnosticCodes.RenameConflict,
                "Fix the syntax errors in this project before you rename a module.", span.Uri, span.Line, span.Column);

        if (graph.HasAmbiguousDefinitions(key))
        {
            return new RenameRefusal(
                DiagnosticCodes.RenameAmbiguousSymbol,
                $"Cannot rename '{key.Name}': it has more than one declaration with the same name, so the rename cannot tell them apart. Resolve the duplicate declarations first.",
                span.Uri, span.Line, span.Column);
        }

        if (graph.TransitionParameterScope(key) is { Shared: true })
        {
            return new RenameRefusal(
                DiagnosticCodes.RenameAmbiguousSymbol,
                $"Cannot rename '{key.Name}': a decorating block reads it in a clause that decorates more than one overload of its transition, so the rename cannot tell the overloads' parameters apart. Rename it in every overload by hand.",
                span.Uri, span.Line, span.Column);
        }

        return null;
    }

    private static RenameRefusal? CheckNewName(SymbolGraph graph, SymbolKey key, string newName, SymbolOccurrence occurrence)
    {
        var span = occurrence.Span;

        string? problem = null;

        if (string.IsNullOrEmpty(newName))
        {
            problem = "the new name is empty";
        }
        else if (key.Kind == SymbolKind.Decision)
        {
            if (!DecisionEdits.ValidName(newName))
                problem = DecisionEdits.NameRule;
            else if (DecisionEdits.IsNumber(newName))
            {
                var uses = graph.GetReferences(key);
                if (uses.Any(r => r.QualifiedDecision) ||
                    uses.Count(r => r.Usage == UsageKind.DecisionTarget) != 1)
                    problem = "a numbered decision must have one target and only unqualified references";
            }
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
            problem = $"'{newName}' is not a valid {LabelOf(graph, key)} name (must start with {expectedCase} letter and contain only letters, digits, and underscores)";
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
            case SymbolKind.Decision:
                if (workspace.DecisionsFor(span.Uri).Index.NameInUse(key.Module, newName))
                    return new RenameRefusal(DiagnosticCodes.RenameConflict,
                        "The module already uses that decision name.", span.Uri, span.Line, span.Column);
                break;
            case SymbolKind.Type:
            case SymbolKind.Function:
            case SymbolKind.Tag:
            {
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

                    var message = existing.IsBuiltIn
                        ? $"Cannot rename '{key.Name}' to '{newName}': '{newName}' is a built-in type."
                        : $"Cannot rename '{key.Name}' to '{newName}': '{newName}' is already declared in module '{existing.ModuleName}' at line {existing.Location.Line}.";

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
                if (graph.GetDefinition(key)?.BoundDeclaration is BoundParameter)
                {
                    var function = workspace.GetAllSources()
                        .FirstOrDefault(module => module.Name == key.Module) is { } source
                        ? ModuleSyntax.Of(source.Tree)?.Declarations.OfType<FunctionDeclarationSyntax>()
                            .FirstOrDefault(candidate => candidate.Name == key.Container)
                        : null;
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

                if (graph.TransitionParameterScope(key) is { } scope && scope.Names.Contains(newName))
                {
                    return new RenameRefusal(
                        DiagnosticCodes.RenameConflict,
                        $"Cannot rename '{key.Name}' to '{newName}': its transition already uses the name '{newName}', so the renamed parameter would collide with it or change what its reads name.",
                        span.Uri, span.Line, span.Column);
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
                var destination = key.ModulePrefix + newName;
                var definition = graph.GetDefinition(key)!;
                var decisions = workspace.DecisionsFor(definition.NameSpan.Uri).Index;
                if (decisions.HasUnresolvedQualifier(key.FullName, destination))
                    return new RenameRefusal(DiagnosticCodes.RenameConflict,
                        "Resolve the decision references to these module names before the rename.", span.Uri, span.Line, span.Column);

                var existing = graph.AllDefinitions.FirstOrDefault(d =>
                    d.Key.Kind == SymbolKind.Module && d.Key.Project == key.Project && d.Key.FullName == destination);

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

    private static bool IsValidIdentifier(string name, bool requireUppercase)
    {
        if (string.IsNullOrEmpty(name))
            return false;

        if (requireUppercase != char.IsUpper(name[0]))
            return false;

        return TrulicIdentifier.IsValid(name);
    }

    /// <summary>What <paramref name="key"/> is to an author. A constant has the symbol kind of a function.</summary>
    internal static string LabelOf(SymbolGraph graph, SymbolKey key) =>
        graph.GetDefinition(key)?.BoundDeclaration is BoundConstDecl ? "constant" : KindLabel(key.Kind);

    private static string KindLabel(SymbolKind kind) => kind switch
    {
        SymbolKind.Decision => "decision",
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

    private static HashSet<string> CollectCheckAndTransitionBindingNames(BoundEntityDecl entity)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        void CollectBindings(BoundNode? root)
        {
            if (root is null)
                return;
            foreach (var node in HirWalk.DescendantsAndSelf(root))
            {
                switch (node)
                {
                    case BoundLet let:
                        names.Add(let.Name);
                        break;
                    case BoundLambda lambda:
                        foreach (var parameter in lambda.ParameterNames)
                            names.Add(parameter);
                        break;
                    case BoundPattern pattern:
                        foreach (var binder in pattern.Binders)
                            names.Add(binder.Name);
                        break;
                }
            }
        }

        foreach (var check in entity.Checks)
        {
            CollectBindings(check.Condition);
            CollectBindings(check.Rejects);
        }

        if (entity.Transitions is { } transitions)
        {
            foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
            {
                foreach (var param in entry.Parameters)
                    names.Add(param.Name);
                if (entry.Binding is { } binding)
                    names.Add(binding);
                if (entry.HeadPattern is { } head)
                    foreach (var binder in head.Binders)
                        names.Add(binder.Name);
                if (entry.Clauses is { } clauses)
                {
                    foreach (var check in clauses.Checks)
                    {
                        CollectBindings(check.Condition);
                        CollectBindings(check.Rejects);
                    }
                    foreach (var update in clauses.Updates)
                        CollectBindings(update);
                }

                CollectBindings(entry.OtherwiseRejects);
                foreach (var arrow in entry.Arrows)
                {
                    foreach (var source in arrow.SourcePatterns)
                        foreach (var binder in source.Binders)
                            names.Add(binder.Name);
                    if (!arrow.Inherited)
                        CollectBindings(arrow.Target);
                    CollectBindings(arrow.Guard);
                    foreach (var check in arrow.Checks)
                    {
                        CollectBindings(check.Condition);
                        CollectBindings(check.Rejects);
                    }
                    foreach (var update in arrow.Updates)
                        CollectBindings(update);
                }
            }
        }

        return names;
    }
}
