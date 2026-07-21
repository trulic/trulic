using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Resolves and validates the identity field(s) for every entity declaration.
/// Implements the three-step identity resolution algorithm:
/// 1. Explicit parenthesized clause → validate each field exists.
/// 2. Convention: single field named "Id" or "{EntityName}Id".
/// 3. Emit a diagnostic when resolution fails or the result is invalid.
/// </summary>
public static class EntityIdentityAnalyzer
{
    private static readonly HashSet<string> CollectionTypeNames = new(StringComparer.Ordinal)
    {
        "List", "Map"
    };

    /// <summary>
    /// Analyze all entity declarations in <paramref name="module"/> and return diagnostics.
    /// Successfully resolved identity fields are returned via <paramref name="resolved"/>.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module,
        out Dictionary<string, IReadOnlyList<string>> resolved)
    {
        var diagnostics = new List<Diagnostic>();
        resolved = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        foreach (var decl in module.Declarations.OfType<EntityDecl>())
        {
            var identity = ResolveIdentity(decl, diagnostics);
            if (identity is not null)
                resolved[decl.Name] = identity;
        }

        return diagnostics;
    }

    /// <summary>
    /// Resolve and validate identity fields for a single entity. Returns the resolved
    /// identity field name list, or null when resolution failed.
    /// </summary>
    internal static IReadOnlyList<string>? ResolveIdentity(
        EntityDecl decl, List<Diagnostic> diagnostics)
    {
        // Group-first so a duplicate field name (reported separately by the type
        // checker) doesn't crash identity resolution.
        var fieldNames = decl.Fields
            .GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // Step 1: explicit clause
        if (decl.ExplicitIdentityFields is not null)
        {
            var ok = true;
            foreach (var name in decl.ExplicitIdentityFields)
            {
                if (!fieldNames.ContainsKey(name))
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.EntityIdentityFieldNotFound,
                        $"entity '{decl.Name}' declares identity field '{name}', but no field '{name}' is defined in its body",
                        DiagnosticSeverity.Error,
                        decl.Location));
                    ok = false;
                }
            }

            if (!ok)
                return null;

            // Validate each resolved field
            return ValidateIdentityFields(decl, decl.ExplicitIdentityFields, fieldNames, diagnostics)
                ? decl.ExplicitIdentityFields
                : null;
        }

        // Step 2: convention
        var entityNameBase = StripTypeParams(decl.Name);
        var candidates = decl.Fields
            .Where(f => string.Equals(f.Name, "Id", StringComparison.Ordinal)
                     || string.Equals(f.Name, entityNameBase + "Id", StringComparison.Ordinal))
            .ToList();

        if (candidates.Count == 0)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.EntityNoIdentityField,
                BuildNoIdentityMessage(decl, entityNameBase),
                DiagnosticSeverity.Error,
                decl.Location));
            return null;
        }

        if (candidates.Count >= 2)
        {
            var names = string.Join(", ", candidates.Select(f => $"'{f.Name}'"));
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.EntityAmbiguousIdentity,
                $"entity '{decl.Name}' has both {names} fields; identity cannot be inferred. Specify explicitly: 'entity {decl.Name}({candidates[0].Name})' or 'entity {decl.Name}({candidates[1].Name})'",
                DiagnosticSeverity.Error,
                decl.Location));
            return null;
        }

        var conventionField = new[] { candidates[0].Name };
        return ValidateIdentityFields(decl, conventionField, fieldNames, diagnostics)
            ? conventionField
            : null;
    }

    private static bool ValidateIdentityFields(
        EntityDecl decl,
        IReadOnlyList<string> identityNames,
        Dictionary<string, FieldDecl> fieldMap,
        List<Diagnostic> diagnostics)
    {
        var ok = true;
        foreach (var name in identityNames)
        {
            if (!fieldMap.TryGetValue(name, out var field))
                continue; // already reported as not-found

            var typeName = field.Type.Name;

            if (string.Equals(typeName, "Option", StringComparison.Ordinal))
            {
                var inner = field.Type.TypeArgs.Count > 0 ? field.Type.TypeArgs[0].Name : "?";
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.EntityOptionalIdentityField,
                    $"entity '{decl.Name}' identity field '{name}' must be non-optional; found 'Option<{inner}>'",
                    DiagnosticSeverity.Error,
                    field.Location));
                ok = false;
            }
            else if (CollectionTypeNames.Contains(typeName))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.EntityCollectionIdentityField,
                    $"entity '{decl.Name}' identity field '{name}' must not be a collection type",
                    DiagnosticSeverity.Error,
                    field.Location));
                ok = false;
            }
            else if (field.Type.TypeArgs.Count > 0)
            {
                // A generic envelope as identity — e.g. `Id: Wrapper<Uuid>`
                // (#399 case 3). Option and the collection containers are handled
                // above with their own dedicated messages; any other
                // type-argument-bearing type is a generic envelope. Identity must
                // stay a scalar or alias key: a composite envelope key lands on
                // the unresolved entity-vs-structural equality algebra (#367) and
                // has no host persistence story. Loosening later is non-breaking.
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.GenericIdentityField,
                    $"entity '{decl.Name}' identity field '{name}' must not be a generic type; "
                        + $"found '{RenderType(field.Type)}'. Identity must be a scalar or alias key.",
                    DiagnosticSeverity.Error,
                    field.Location));
                ok = false;
            }
        }

        return ok;
    }

    /// <summary>
    /// Builds the "no identity field" diagnostic. Explains the exact-match
    /// convention and, when the body contains substring near-misses (a field that
    /// looks like it was meant to be the identity but doesn't match exactly, e.g.
    /// <c>EnrollmentIdentifier</c> for entity <c>Enrollment</c>), lists them and
    /// suggests declaring one via the explicit identity clause.
    /// </summary>
    private static string BuildNoIdentityMessage(EntityDecl decl, string entityNameBase)
    {
        // Display name carries the type params so the suggested explicit-identity
        // clause is valid to paste for a generic entity: `entity Page<T>(...)`.
        var displayName = decl.Name + FormatTypeParams(decl.TypeParams);

        var nearMisses = decl.Fields
            .Select(f => f.Name)
            .Where(name => IsIdentityNearMiss(name, entityNameBase))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (nearMisses.Count == 0)
        {
            return $"entity '{displayName}' has no identity field. Identity is matched by exact "
                + $"field name: declare 'Id' or '{entityNameBase}Id', or specify it explicitly "
                + $"with 'entity {displayName}(FieldName)'.";
        }

        var prefix = $"entity '{displayName}' has no identity field. Identity is matched by exact "
            + $"field name ('Id' or '{entityNameBase}Id'). ";
        var suggestion = $"'entity {displayName}({nearMisses[0]})'";

        if (nearMisses.Count == 1)
        {
            return prefix + $"Field '{nearMisses[0]}' is a near-miss; declare it explicitly with "
                + $"{suggestion}, or rename it.";
        }

        var listed = string.Join(", ", nearMisses.Select(n => $"'{n}'"));
        return prefix + $"Fields {listed} are near-misses; declare one explicitly with "
            + $"{suggestion}, or rename it.";
    }

    /// <summary>
    /// Whether a non-matching field name looks like it was intended as the entity's
    /// identity — matched by token/segment, not blanket substring, so mid-word
    /// letters (<c>Valid</c>, <c>Grid</c>, <c>Middle</c>) are never flagged. A field
    /// is a near-miss when its final camelCase/snake_case segment is an identity
    /// token (<c>Id</c>/<c>ID</c>/<c>Identifier</c>, case-insensitive — catching
    /// casing slips like <c>enrollmentId</c>/<c>UserID</c>), or when it starts with
    /// the entity's base name at a segment boundary (<c>EnrollmentIdentifier</c>,
    /// <c>enrollment_key</c>). Exact convention matches are filtered out before this
    /// runs, so only genuine near-misses reach it.
    /// </summary>
    private static bool IsIdentityNearMiss(string fieldName, string entityNameBase)
    {
        var segments = SplitSegments(fieldName);
        if (segments.Count > 0)
        {
            var last = segments[^1];
            if (last.Equals("Id", StringComparison.OrdinalIgnoreCase)
                || last.Equals("Identifier", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return StartsWithEntityBase(fieldName, entityNameBase);
    }

    /// <summary>
    /// True when <paramref name="fieldName"/> begins with <paramref name="entityNameBase"/>
    /// (case-insensitive) and the base aligns to a segment boundary — i.e. more name
    /// follows, starting with an underscore, an uppercase letter, or a digit. This
    /// flags <c>EnrollmentIdentifier</c>/<c>enrollment_key</c> for <c>Enrollment</c>
    /// without flagging a same-prefixed single word like <c>Ordering</c> for <c>Order</c>.
    /// </summary>
    private static bool StartsWithEntityBase(string fieldName, string entityNameBase)
    {
        if (entityNameBase.Length == 0 || fieldName.Length <= entityNameBase.Length)
            return false;
        if (!fieldName.StartsWith(entityNameBase, StringComparison.OrdinalIgnoreCase))
            return false;

        var next = fieldName[entityNameBase.Length];
        return next == '_' || char.IsUpper(next) || char.IsDigit(next);
    }

    /// <summary>
    /// Splits an identifier into camelCase / PascalCase / snake_case segments. A new
    /// segment starts at an underscore or at a lowercase→uppercase transition; runs
    /// of uppercase stay together (<c>UserID</c> → <c>User</c>, <c>ID</c>).
    /// </summary>
    private static List<string> SplitSegments(string name)
    {
        var segments = new List<string>();
        var current = new System.Text.StringBuilder();

        foreach (var ch in name)
        {
            if (ch == '_')
            {
                if (current.Length > 0)
                {
                    segments.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            if (char.IsUpper(ch) && current.Length > 0 && !char.IsUpper(current[^1]))
            {
                segments.Add(current.ToString());
                current.Clear();
            }

            current.Append(ch);
        }

        if (current.Length > 0)
            segments.Add(current.ToString());

        return segments;
    }

    /// <summary>
    /// Every local name bound anywhere in the entity's <c>check</c> clauses and
    /// transitions — transition parameters, <c>let</c> bindings, lambda parameters,
    /// and match/pattern payload bindings. Tooling (LSP rename) uses this to detect
    /// when an identity field name is shadowed by a nested binding, in which case
    /// the field's bare reads (recorded as fields-as-locals) can't be renamed
    /// unambiguously. AST-based so it covers binding kinds the symbol graph records
    /// without a definition (transition parameters), not just those it does.
    /// </summary>
    public static ISet<string> CollectCheckAndTransitionBindingNames(EntityDecl entity)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var check in entity.Checks)
            CollectCheckBindings(check, names);

        if (entity.Transitions is { } transitions)
        {
            foreach (var entry in transitions.Entries)
            {
                foreach (var param in entry.Params)
                    names.Add(param.Name);

                foreach (var arrow in entry.Arrows)
                {
                    CollectBindings(arrow.TargetVariant, names);
                    foreach (var check in arrow.Checks)
                        CollectCheckBindings(check, names);
                    foreach (var update in arrow.WithUpdates)
                        CollectBindings(update, names);
                }
            }
        }

        return names;
    }

    private static void CollectCheckBindings(CheckClause check, ISet<string> names)
    {
        CollectBindings(check.Condition, names);
        CollectBindings(check.RejectsExpr, names);
    }

    /// <summary>
    /// Adds every name introduced by a binding construct in <paramref name="node"/>'s
    /// subtree, recursing over <see cref="AstWalk.Children"/> so a new expression
    /// form is covered once it is added there.
    /// </summary>
    private static void CollectBindings(AstNode node, ISet<string> names)
    {
        switch (node)
        {
            case LetStatement let:
                names.Add(let.Name);
                break;
            case LambdaExpr lambda:
                names.Add(lambda.Parameter);
                break;
            case MatchExpr match:
                foreach (var arm in match.Arms)
                    CollectPatternBindings(arm.Pattern, names);
                break;
        }

        foreach (var child in AstWalk.Children(node))
            CollectBindings(child, names);
    }

    /// <summary>Adds the payload binding names of a match pattern (e.g. <c>Closed(reason)</c>).</summary>
    private static void CollectPatternBindings(AstNode pattern, ISet<string> names)
    {
        if (pattern is CallExpr { Target: IdentifierExpr } call)
        {
            foreach (var arg in call.Arguments)
            {
                if (arg is IdentifierExpr id)
                {
                    if (id.Name != "_")
                        names.Add(id.Name);
                }
                else
                {
                    CollectPatternBindings(arg, names);
                }
            }
        }
    }

    /// <summary>Render a type reference including its generic arguments (<c>Wrapper&lt;Uuid&gt;</c>).</summary>
    private static string RenderType(TypeRef type) =>
        type.TypeArgs.Count == 0
            ? type.Name
            : $"{type.Name}<{string.Join(", ", type.TypeArgs.Select(RenderType))}>";

    /// <summary>Render an entity's type parameters as <c>&lt;T, U&gt;</c> (empty when none).</summary>
    private static string FormatTypeParams(IReadOnlyList<string> typeParams) =>
        typeParams.Count == 0 ? string.Empty : "<" + string.Join(", ", typeParams) + ">";

    /// <summary>Strip generic type parameters from entity name for convention matching.</summary>
    private static string StripTypeParams(string name)
    {
        var idx = name.IndexOf('<');
        return idx >= 0 ? name[..idx] : name;
    }

    /// <summary>
    /// Resolve identity fields for code generation without producing diagnostics.
    /// Applies the same algorithm as <see cref="ResolveIdentity"/>: explicit clause first,
    /// then convention (<c>Id</c> or <c>{EntityName}Id</c>). Returns an empty list when
    /// resolution is impossible (no identity field, ambiguous convention, etc.) —
    /// in that case the semantic analyzer will have already reported the error and
    /// code generation should omit identity-dependent output (e.g., equality overrides).
    /// This is the single source of truth for identity resolution across the pipeline.
    /// </summary>
    public static IReadOnlyList<string> ResolveForCodeGen(EntityDecl decl)
    {
        if (decl.ExplicitIdentityFields is not null)
        {
            var fieldNames = new HashSet<string>(decl.Fields.Select(f => f.Name), StringComparer.Ordinal);
            return decl.ExplicitIdentityFields.All(fieldNames.Contains)
                ? decl.ExplicitIdentityFields
                : Array.Empty<string>();
        }

        var entityNameBase = StripTypeParams(decl.Name);
        var candidates = decl.Fields
            .Where(f => string.Equals(f.Name, "Id", StringComparison.Ordinal)
                     || string.Equals(f.Name, entityNameBase + "Id", StringComparison.Ordinal))
            .Select(f => f.Name)
            .ToList();

        return candidates.Count == 1 ? candidates : Array.Empty<string>();
    }
}
