using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Forbids <c>==</c> / <c>!=</c> on a trait-typed operand (#397 case 4).
///
/// <para>A trait lowers to a bare C# interface (<see cref="CodeGen.TraitEmitter"/>)
/// with no declared equality, so a comparison of two trait-typed views would
/// silently degrade to reference equality — a third equality, neither the
/// entity's identity nor structural. Following the #404 fail-closed pattern
/// (<see cref="ComparisonOperatorAnalyzer"/>), the surprising emitted semantics
/// is replaced with a located diagnostic naming the operand's trait. The entity's
/// <c>Equals</c> override remains available host-side; composition must never
/// introduce an equality the author did not declare.</para>
/// </summary>
public static class TraitEqualityAnalyzer
{
    private static readonly HashSet<string> EqualityOperators =
        new(System.StringComparer.Ordinal) { "==", "!=" };

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable table) =>
        Analyze(module, table, null);

    /// <param name="analysis">The module's analysis, through which a handling
    /// form's error union is read in the module that declares it. Without
    /// one the union is resolved by name in <paramref name="table"/>.</param>
    internal static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable table, ModuleAnalysis? analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));
        if (table is null) throw new System.ArgumentNullException(nameof(table));

        var diagnostics = new List<Diagnostic>();

        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case FunctionDecl func:
                    var scope = new Dictionary<string, string>(System.StringComparer.Ordinal);
                    foreach (var p in func.Params)
                        scope[p.Name] = p.Type.Name;

                    WalkChecks(func.Checks, scope, table, diagnostics, analysis);
                    if (func.Body is not null)
                        Walk(func.Body, scope, table, diagnostics, analysis);

                    CheckVerifyRowEquality(func, table, diagnostics);
                    break;
                case TypeAliasDecl alias:
                    // A constrained alias's checks are emitted as validation; the
                    // implicit subject `value` is typed as the alias base.
                    var aliasScope = new Dictionary<string, string>(System.StringComparer.Ordinal)
                    {
                        ["value"] = alias.BaseType.Name,
                    };
                    WalkChecks(alias.Checks, aliasScope, table, diagnostics, analysis);
                    CheckVerifyRowEquality(alias.BaseType.Name, alias.VerifyBlocks, table, diagnostics);
                    break;
                case ShapeDecl shape:
                    var shapeScope = FieldScope(shape.Fields);
                    WalkChecks(shape.Checks, shapeScope, table, diagnostics, analysis);
                    WalkTransitions(shape.Transitions, shape.Name, shapeScope, table, diagnostics, analysis);
                    break;
                case EntityDecl entity:
                    var entityScope = FieldScope(entity.Fields);
                    WalkChecks(entity.Checks, entityScope, table, diagnostics, analysis);
                    WalkTransitions(entity.Transitions, entity.Name, entityScope, table, diagnostics, analysis);
                    break;
                case UnionDecl { Transitions: { } unionTransitions }:
                    WalkTransitions(unionTransitions, ((UnionDecl)decl).Name, FieldScope([]), table, diagnostics, analysis);
                    break;
            }
        }

        return diagnostics;
    }

    private static Dictionary<string, string> FieldScope(IReadOnlyList<FieldDecl> fields)
    {
        var scope = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var f in fields)
            scope[f.Name] = f.Type.Name;
        return scope;
    }

    /// <summary>
    /// Walks both emitted expressions of every <c>check</c> clause: the condition
    /// and the rejection payload (<c>rejects E.Bad(a == b)</c>). Both are emitted
    /// by FunctionEmitter / the shape-entity validators, so trait equality in
    /// either must be flagged.
    /// </summary>
    private static void WalkChecks(
        IReadOnlyList<CheckClause> checks,
        Dictionary<string, string> scope,
        SymbolTable table,
        List<Diagnostic> diagnostics,
        ModuleAnalysis? analysis)
    {
        foreach (var check in checks)
        {
            Walk(check.Condition, scope, table, diagnostics, analysis);
            Walk(check.RejectsExpr, scope, table, diagnostics, analysis);
        }
    }

    /// <summary>
    /// Walks every expression TransitionEmitter emits for a transition arrow: its
    /// <c>check</c> conditions and rejection payloads, its target-variant payload,
    /// and its <c>with</c>-update values — all lowered via <c>ExpressionEmitter</c>,
    /// so trait-typed <c>==</c>/<c>!=</c> in any of them compiles to interface
    /// reference equality just like one in a function body (#397 case 4). The scope
    /// is the declaration's fields extended with the transition entry's parameters,
    /// which shadow same-named fields — matching the emitted method signature.
    /// </summary>
    private static void WalkTransitions(
        TransitionsBlock? transitions,
        string declaration,
        Dictionary<string, string> fieldScope,
        SymbolTable table,
        List<Diagnostic> diagnostics,
        ModuleAnalysis? analysis)
    {
        if (transitions is null)
            return;

        // The record seed (#744) is built before any state exists, so it
        // reads no field and no parameter.
        foreach (var assignment in transitions.InitRecord ?? [])
            Walk(assignment.Value, new Dictionary<string, string>(System.StringComparer.Ordinal), table, diagnostics, analysis);

        // The block's state union, which an arrow's source patterns match
        // (#744, #1241 D16): the governed field's, or the union's own.
        var stateUnion = transitions.TargetField is { } governed
            ? fieldScope.TryGetValue(governed, out var governedType) ? TypeRef.Simple(governedType, transitions.Location) : null
            : transitions.WholeRecord ? null : TypeRef.Simple(declaration, transitions.Location);
        UnionDecl? UnionNamed(string union) => table.ResolveType(union)?.Declaration as UnionDecl;
        IReadOnlyList<FieldDecl>? FieldsOf(string type) => table.ResolveType(type)?.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            _ => null,
        };

        foreach (var entry in transitions.Entries)
        {
            var scope = new Dictionary<string, string>(fieldScope, System.StringComparer.Ordinal);
            foreach (var p in entry.Params)
                scope[p.Name] = p.Type.Name;
            WalkArrows(entry, null, scope, table, diagnostics, analysis, stateUnion, UnionNamed, FieldsOf);
        }

        // A fact (#744) binds its variant and reads the host's fields; its arrows lower as a command's.
        foreach (var group in transitions.Handles)
            foreach (var fact in group.Facts)
            {
                var scope = new Dictionary<string, string>(fieldScope, System.StringComparer.Ordinal);
                if (fact.Binding is { } binding)
                    // The value its case holds (TransitionPatterns.HeldBy;
                    // Codex 4405584912).
                    scope[binding] = TransitionPatterns.HeldBy(group.Union.Name, UnionNamed(group.Union.Name), fact.Name, group.Union).TypeName;
                WalkArrows(fact, group, scope, table, diagnostics, analysis, stateUnion, UnionNamed, FieldsOf);
            }
    }

    private static void WalkArrows(
        TransitionEntry entry,
        HandlesGroup? group,
        Dictionary<string, string> entryScope,
        SymbolTable table,
        List<Diagnostic> diagnostics,
        ModuleAnalysis? analysis,
        TypeRef? stateUnion,
        System.Func<string, UnionDecl?> unionNamed,
        System.Func<string, IReadOnlyList<FieldDecl>?> fieldsOf)
    {
        foreach (var arrow in entry.Arrows)
        {
            // The names the fact's head and the arrow's source bind (#744,
            // #1241 D16) shadow the fields on this arrow alone.
            var scope = entryScope;
            if (TransitionPatterns.ArrowScope(entry.HeadPattern, group, arrow.SourcePatterns, stateUnion, unionNamed, fieldsOf) is { Count: > 0 } bound)
            {
                scope = new Dictionary<string, string>(entryScope, System.StringComparer.Ordinal);
                foreach (var (binder, typeName, _) in bound)
                {
                    if (typeName is null) scope.Remove(binder);
                    else scope[binder] = typeName;
                }
            }
            Walk(arrow.Guard, scope, table, diagnostics, analysis);
            WalkChecks(arrow.Checks, scope, table, diagnostics, analysis);
            Walk(arrow.Inherited ? null : arrow.TargetVariant, scope, table, diagnostics, analysis);
            foreach (var update in arrow.WithUpdates)
                Walk(update, scope, table, diagnostics, analysis);
        }
    }

    /// <summary>
    /// Walks an expression/statement tree threading a name → type-name scope so a
    /// trait-typed <c>==</c>/<c>!=</c> operand is recognised. Scope-introducing
    /// nodes each shadow correctly: a block's <c>let</c> bindings are visible only
    /// to later statements in that block (propagating the aliased source type of
    /// an unannotated <c>let x = a</c>); a lambda parameter and a match-arm pattern
    /// binding drop any outer name of the same name, since those locals are not
    /// the outer trait-typed value.
    /// </summary>
    private static void Walk(
        AstNode? node,
        Dictionary<string, string> scope,
        SymbolTable table,
        List<Diagnostic> diagnostics,
        ModuleAnalysis? analysis)
    {
        switch (node)
        {
            case null:
                return;

            case Block block:
            {
                // Block-local scope: a `let` is visible to later statements in
                // the same block only. An annotated `let` binds its declared
                // type; an unannotated one propagates the type its initializer
                // resolves to (so `let left = a` aliases a trait-typed `a`);
                // anything else drops the name, shadowing an outer binding with
                // an unknown-typed local.
                var blockScope = new Dictionary<string, string>(scope, System.StringComparer.Ordinal);
                foreach (var stmt in block.Statements)
                {
                    if (stmt is LetStatement let)
                    {
                        Walk(let.Value, blockScope, table, diagnostics, analysis);
                        var bound = let.TypeAnnotation?.Name ?? ResolveTypeName(let.Value, blockScope, table);
                        if (bound is not null)
                            blockScope[let.Name] = bound;
                        else
                            blockScope.Remove(let.Name);
                    }
                    else
                    {
                        Walk(stmt, blockScope, table, diagnostics, analysis);
                    }
                }
                Walk(block.TrailingExpr, blockScope, table, diagnostics, analysis);
                return;
            }

            case LambdaExpr lambda:
            {
                // A lambda parameter is untyped and shadows any outer binding of
                // the same name — drop it so an outer trait-typed binding does not
                // leak a false positive (e.g. `items.any(x => x == 1)`).
                var inner = new Dictionary<string, string>(scope, System.StringComparer.Ordinal);
                inner.Remove(lambda.Parameter);
                Walk(lambda.Body, inner, table, diagnostics, analysis);
                return;
            }

            case MatchExpr match:
            {
                Walk(match.Subject, scope, table, diagnostics, analysis);
                // Resolve the matched union so a payload binding is typed by its
                // variant field, not merely dropped: a trait-typed payload
                // (`Holds(Value: <trait>)`) must still be flagged, while a
                // non-trait payload correctly shadows an outer name of the same
                // name.
                // The handling form's arms answer the error union and the
                // success value, never the success type's variants: a kind's
                // payload binding is typed by its field in the error union's
                // domain (an injected kind included), read in the module that
                // declares the union rather than by its name here, and the
                // value binding by the success type.
                var handling = RejectionSites.HandlingOf(match);
                var subjectType = handling is null ? ResolveTypeName(match.Subject, scope, table) : null;
                var variants = handling is not null
                    ? (analysis is not null
                        ? analysis.ErrorDomainOf(handling)
                        : VariantDomains.DomainOf(
                            table.ResolveType(handling.Errors.Name, includeErrorTypes: true), table))?.EffectiveVariants
                    : subjectType is null
                        ? null
                        : (table.ResolveType(subjectType)?.Declaration as UnionDecl)?.Variants;
                foreach (var arm in match.Arms)
                {
                    var armScope = new Dictionary<string, string>(scope, System.StringComparer.Ordinal);
                    BindArmPattern(arm.Pattern, variants, armScope, handling,
                        handling is null ? null : type => BoundTypeName(type, analysis));
                    if (RejectionSites.ValueBinding(handling, arm.Pattern) is { } value)
                        armScope[value.Name] = BoundTypeName(handling!.Success, analysis);
                    Walk(arm.Guard, armScope, table, diagnostics, analysis);
                    Walk(arm.Body, armScope, table, diagnostics, analysis);
                }
                return;
            }

            case TableExpr tableExpr:
            {
                // A row binds its payload names as an arm does, one column
                // at a time against that column's union, and the row result
                // reads them.
                var unions = tableExpr.InputVars
                    .Select(input => ResolveTypeName(input, scope, table) is { } columnType
                        ? (table.ResolveType(columnType)?.Declaration as UnionDecl)?.Variants
                        : null)
                    .ToList();
                foreach (var input in tableExpr.InputVars)
                    Walk(input, scope, table, diagnostics, analysis);
                foreach (var row in tableExpr.Rows)
                {
                    // A cell is evaluated in the enclosing scope, before its
                    // row binds anything.
                    foreach (var pattern in row.Patterns)
                        Walk(pattern, scope, table, diagnostics, analysis);
                    var rowScope = new Dictionary<string, string>(scope, System.StringComparer.Ordinal);
                    for (var i = 0; i < row.Patterns.Count; i++)
                        BindArmPattern(row.Patterns[i], i < unions.Count ? unions[i] : null, rowScope);
                    Walk(row.Result, rowScope, table, diagnostics, analysis);
                }
                return;
            }

            case BinaryExpr b when EqualityOperators.Contains(b.Operator):
            {
                var trait = analysis is not null
                    ? TypedTrait(b.Left, analysis) ?? TypedTrait(b.Right, analysis)
                    : TraitOperand(b.Left, scope, table) ?? TraitOperand(b.Right, scope, table);
                if (trait is not null)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticCodes.TraitOperandEquality,
                        Message(b.Operator, trait),
                        DiagnosticSeverity.Error,
                        b.Location));
                }
                Walk(b.Left, scope, table, diagnostics, analysis);
                Walk(b.Right, scope, table, diagnostics, analysis);
                return;
            }

            default:
                foreach (var child in AstWalk.Children(node))
                    Walk(child, scope, table, diagnostics, analysis);
                return;
        }
    }

    /// <summary>
    /// Scopes a match arm by its pattern bindings. Every bound name first shadows
    /// any outer binding of the same name (so an untypable local never resolves to
    /// an outer trait), then each binding whose payload field type is resolvable
    /// is re-bound to that type — so a trait-typed payload (<c>Holds(Value:
    /// &lt;trait&gt;)</c>) is still recognised as a trait operand. Positional
    /// patterns (<c>Holds(x)</c>) map arguments to variant fields by position;
    /// named-record patterns (<c>E.V { Field: x }</c>) map by field name.
    /// </summary>
    /// <param name="typeName">How a payload field's declared type is named in
    /// the scope; by default its written name.</param>
    private static void BindArmPattern(
        AstNode pattern, IReadOnlyList<UnionVariant>? variants, Dictionary<string, string> armScope,
        RejectionHandling? handling = null, System.Func<TypeRef, string>? typeName = null)
    {
        typeName ??= type => type.Name;
        foreach (var name in Binding.ExpressionTypes.ArmBoundNames(pattern, handling))
            armScope.Remove(name);

        if (variants is null)
            return;

        var variantName = ExtractVariantName(pattern);
        var variant = variantName is null
            ? null
            : variants.FirstOrDefault(v => string.Equals(v.Name, variantName, System.StringComparison.Ordinal));
        if (variant is null)
            return;

        // `Case name { … }` (#1241, D16) destructures its case's payload
        // the same way; a PascalCase name in a payload is a case, not a binder.
        switch (Binding.ExpressionTypes.CaseOf(pattern))
        {
            case CallExpr call:
                for (var i = 0; i < call.Arguments.Count && i < variant.Fields.Count; i++)
                    if (call.Arguments[i] is IdentifierExpr id && Binding.ExpressionTypes.IsBinder(id))
                        armScope[id.Name] = typeName(variant.Fields[i].Type);
                break;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                    if (assignment is FieldAssignment { Value: IdentifierExpr id } fa
                        && Binding.ExpressionTypes.IsBinder(id) && fa.Path.Count > 0
                        && variant.Fields.FirstOrDefault(f => f.Name == fa.Path[0]) is { } field)
                        armScope[id.Name] = typeName(field.Type);
                break;
        }
    }

    /// <summary>
    /// The variant name a match-arm pattern selects — bare (<c>Holds</c>),
    /// qualified (<c>Box.Holds</c>), a constructor call, or a named-record
    /// destructuring. One owner
    /// (<see cref="MatchArmSubsumption.VariantName"/>), because a second
    /// spelling of one question is where the next disagreement starts.
    /// </summary>
    private static string? ExtractVariantName(AstNode pattern) =>
        MatchArmSubsumption.VariantName(pattern);

    /// <summary>
    /// A <c>verify</c> (with or without <c>forall</c>) row's whole-value
    /// equality (<c>(inputs) == value</c>) is carried by
    /// <see cref="VerifyExpectation.ComparisonOp"/>, not a <see cref="BinaryExpr"/>,
    /// so it bypasses the expression walk. When the verified function's success
    /// type is a trait, that comparison lowers to interface reference equality
    /// exactly like a body <c>==</c> — flag it at the row. Only the whole-value
    /// comparison form is affected; an <c>is { … }</c> field-pattern row projects
    /// individual fields and is left alone.
    /// </summary>
    private static void CheckVerifyRowEquality(
        FunctionDecl func, SymbolTable table, List<Diagnostic> diagnostics)
    {
        var successType = ExternContracts.GetSuccessType(func).Name;
        if (table.ResolveType(successType)?.Declaration is not TraitDecl)
            return;

        void CheckRows(IReadOnlyList<VerifyAssertion> assertions)
        {
            foreach (var assertion in assertions)
            {
                var expected = assertion.Expected;
                if (expected.EqualityValue is null || !EqualityOperators.Contains(expected.ComparisonOp))
                    continue;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TraitOperandEquality,
                    Message(expected.ComparisonOp, successType),
                    DiagnosticSeverity.Error,
                    assertion.Location));
            }
        }

        foreach (var block in func.VerifyBlocks)
            CheckRows(block.Assertions);
        foreach (var block in func.ForallBlocks)
            CheckRows(block.Assertions);
    }

    private static void CheckVerifyRowEquality(
        string successType, IReadOnlyList<VerifyBlock> blocks,
        SymbolTable table, List<Diagnostic> diagnostics)
    {
        if (table.ResolveType(successType)?.Declaration is not TraitDecl)
            return;

        void CheckRows(IReadOnlyList<VerifyAssertion> assertions)
        {
            foreach (var assertion in assertions)
            {
                var expected = assertion.Expected;
                if (expected.EqualityValue is null || !EqualityOperators.Contains(expected.ComparisonOp))
                    continue;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TraitOperandEquality,
                    Message(expected.ComparisonOp, successType),
                    DiagnosticSeverity.Error,
                    assertion.Location));
            }
        }

        foreach (var block in blocks)
            CheckRows(block.Assertions);
    }

    /// <summary>
    /// The TRULIC2079 message. A trait can be implemented by a shape or an
    /// entity, so it points at the implementing declaration generally rather than
    /// assuming an entity.
    /// </summary>
    private static string Message(string op, string trait) =>
        $"operator `{op}` is not defined on trait-typed operand (trait `{trait}`) — " +
        "a trait is a structural view with no declared equality, so `==`/`!=` would fall back to " +
        "reference equality. Compare the implementing declaration (the shape or entity) instead";

    /// <summary>
    /// The trait an operand's type is, read from the typed table (#1121): a
    /// parameter, a field path, a call, and a binder of a pattern, a lambda or
    /// a <c>let</c> alike. Null for any other type, or for no type.
    /// </summary>
    private static string? TypedTrait(AstNode operand, ModuleAnalysis analysis) =>
        analysis.Typed.TypeOf(operand) is { } type
        && analysis.ResolvedDeclarationOf(type)?.Declaration is TraitDecl trait
            ? trait.Name
            : null;

    /// <summary>
    /// The trait name of a trait-typed operand — a bare identifier or a
    /// field/member access chain whose resolved type is a trait — or null.
    /// </summary>
    private static string? TraitOperand(AstNode node, Dictionary<string, string> scope, SymbolTable table)
    {
        var typeName = ResolveTypeName(node, scope, table);
        if (typeName is null)
            return null;
        if (typeName.StartsWith(BoundTraitPrefix, System.StringComparison.Ordinal))
            return typeName[BoundTraitPrefix.Length..];
        return table.ResolveType(typeName)?.Declaration is TraitDecl ? typeName : null;
    }

    /// <summary>
    /// Marks a scope entry whose type the module's analysis bound to a trait,
    /// in the module that wrote the type. A type name holds no space, so the
    /// mark cannot be a declared name, and this module's table, which may not
    /// see the trait or may name a different type by it, is not asked.
    /// </summary>
    private const string BoundTraitPrefix = "trait ";

    /// <summary>
    /// The scope name of a type the handling form reads from another
    /// declaration (the callee's success type, an error union's payload
    /// field): marked when the analysis binds it to a trait, else as written.
    /// </summary>
    private static string BoundTypeName(TypeRef type, ModuleAnalysis? analysis) =>
        analysis?.BindType(type) is { } bound
        && analysis.ResolvedDeclarationOf(bound)?.Declaration is TraitDecl trait
            ? BoundTraitPrefix + trait.Name
            : type.Name;

    private static string? ResolveTypeName(AstNode node, Dictionary<string, string> scope, SymbolTable table)
    {
        switch (node)
        {
            case IdentifierExpr id:
                return scope.TryGetValue(id.Name, out var t) ? t : null;
            case MemberAccessExpr member:
            {
                var objectType = ResolveTypeName(member.Object, scope, table);
                if (objectType is null)
                    return null;
                // Trait-typed receivers count too: a trait can carry a
                // trait-typed field, so `a.View` off a trait-typed `a` must
                // resolve through TraitDecl.Fields, not only shapes/entities.
                var fields = table.ResolveType(objectType)?.Declaration switch
                {
                    ShapeDecl s => s.Fields,
                    EntityDecl e => e.Fields,
                    TraitDecl tr => tr.Fields,
                    _ => null
                };
                return fields?.FirstOrDefault(f => f.Name == member.MemberName)?.Type.Name;
            }
            case CallExpr call:
            {
                // A call operand's type is the callee's success (return) type —
                // e.g. `GetAudit(a) == GetAudit(b)` where `GetAudit(): Auditable`.
                var callee = ResolveCallee(call.Target, table);
                return callee is null ? null : ExternContracts.GetSuccessType(callee).Name;
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// Resolves a call target to its declaring function. A bare name resolves
    /// directly; a qualified target tries the alias-qualified form
    /// (<c>qualifier.name</c>) then the bare last segment, mirroring
    /// <see cref="TypeChecker"/>'s <c>ResolveCallee</c>. Member-access targets
    /// carry no resolvable function (UFCS lowers them to bare/qualified static
    /// calls before this analyzer runs).
    /// </summary>
    private static FunctionDecl? ResolveCallee(AstNode target, SymbolTable table)
    {
        switch (target)
        {
            case IdentifierExpr id:
                return table.ResolveFunction(id.Name)?.Declaration as FunctionDecl;
            case QualifiedIdentifierExpr qid when qid.Parts.Count >= 2:
                var name = qid.Parts[^1];
                var qualifier = qid.Parts[^2];
                return (table.ResolveFunction(qualifier + "." + name)?.Declaration as FunctionDecl)
                    ?? (table.ResolveFunction(name)?.Declaration as FunctionDecl);
            default:
                return null;
        }
    }
}
