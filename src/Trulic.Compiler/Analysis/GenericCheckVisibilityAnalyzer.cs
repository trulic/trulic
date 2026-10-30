using System.Collections.Generic;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Enforces the parametricity rule for <c>check</c> clauses on generic
/// <c>shape</c> / <c>entity</c> declarations (#399 case 1). A generic envelope
/// is "data, not logic" (§3.9.1): a value whose declared type is one of the
/// declaration's type parameters — a <em>bare</em> <c>T</c> — is <em>opaque</em>
/// inside a check. Parametricity permits only type-agnostic operations on it:
/// equality (<c>==</c> / <c>!=</c>, per §3.7.5) and passing it as an
/// argument. Container operations such as <c>Items.length</c> are unaffected
/// because their receiver is <c>List&lt;T&gt;</c> / <c>Option&lt;T&gt;</c>, not a
/// bare <c>T</c>, and their result is <c>T</c>-free.
///
/// <para>Any <em>type-specific</em> operation on a bare-<c>T</c> value assumes a
/// capability <c>T</c> is not known to have and is rejected as
/// <see cref="DiagnosticCodes.TypeParamCheckOperation"/> (TRULIC2089):</para>
/// <list type="bullet">
///   <item>ordering — <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&gt;=</c>;</item>
///   <item>arithmetic — <c>+</c>, <c>-</c>, <c>*</c>, <c>/</c>, <c>%</c>;</item>
///   <item>member access / method call on the value (<c>t.Field</c>, <c>t.foo()</c>);</item>
///   <item>indexing (<c>t[i]</c>).</item>
/// </list>
///
/// <para>So <c>Page&lt;T&gt;</c>'s <c>PageNumber &gt;= 1</c> and
/// <c>Items.length &lt;= PageSize</c> stay legal, while <c>Range&lt;T&gt;</c>'s
/// <c>Start &lt;= End</c> (where <c>Start</c> / <c>End</c> are <c>T</c>) is
/// rejected. This is the load-bearing rule that makes a generic envelope's
/// verification obligation dischargeable <em>once per declaration</em> with
/// <c>T</c> encoded as a single uninterpreted sort (#399 case 4): no check can
/// observe <c>T</c>'s structure, so the proof is instantiation-independent.
/// There is no constraint system (<c>T: Comparable</c>) in v1; loosening later
/// is non-breaking.</para>
///
/// <para>This analyzer decides what ANALYSIS accepts, not what emits. C# gives
/// an unconstrained type parameter no <c>==</c> of its own. So
/// <c>ExpressionEmitter</c> routes equality through the runtime helper
/// (#738).</para>
///
/// <para>Opaque-<c>T</c> tracking covers the two ways a bare-<c>T</c> value is
/// named in a check: a field whose declared type is a bare type parameter
/// (referenced bare, fields-as-locals), and a lambda parameter bound to the
/// element of a <c>List&lt;T&gt;</c> / <c>Option&lt;T&gt;</c> field in a
/// higher-order call (<c>Items.all(x =&gt; x &lt;= End)</c>). For ordering and
/// arithmetic, an operand the binder types as a type parameter is opaque too,
/// such as <c>kv.Value</c> over a <c>Map&lt;String, T&gt;</c> field
/// (<see cref="BoundOpaque"/>). A <c>T</c> value reached by projecting through
/// another generic shape's field is not tracked in v1.</para>
/// </summary>
public static class GenericCheckVisibilityAnalyzer
{
    private static readonly HashSet<string> OrderingOperators =
        new(System.StringComparer.Ordinal) { "<", "<=", ">", ">=" };

    private static readonly HashSet<string> ArithmeticOperators =
        new(System.StringComparer.Ordinal) { "+", "-", "*", "/", "%" };

    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module) =>
        Analyze(module, module is null ? null : ModuleAnalysis.Build(module, [module]));

    internal static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, ModuleAnalysis? analysis)
    {
        if (module is null) throw new System.ArgumentNullException(nameof(module));

        var diagnostics = new List<Diagnostic>();
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case ShapeDecl s when s.TypeParams.Count > 0 && s.Checks.Count > 0:
                    CheckDeclaration("shape", s.Name, s.TypeParams, s.Fields, s.Checks,
                        BoundOpaque(module, s, s.Name, analysis), diagnostics);
                    break;
                case EntityDecl e when e.TypeParams.Count > 0 && e.Checks.Count > 0:
                    CheckDeclaration("entity", e.Name, e.TypeParams, e.Fields, e.Checks,
                        BoundOpaque(module, e, e.Name, analysis), diagnostics);
                    break;
            }
        }
        return diagnostics;
    }

    /// <summary>
    /// The operands of an ordering or arithmetic operator in the declaration's
    /// checks that the binder types as one of its type parameters, by span.
    /// The names above track a bare-<c>T</c> field and the element of a
    /// <c>List&lt;T&gt;</c> or <c>Option&lt;T&gt;</c> field. The binder also
    /// types a field of a map entry (<c>kv.Value</c> over a
    /// <c>Map&lt;String, T&gt;</c>), at any depth of callbacks (#1149).
    /// </summary>
    private static Dictionary<(SourceLocation, SourceLocation?), string> BoundOpaque(
        ModuleDecl module, AstNode decl, string name, ModuleAnalysis? analysis)
    {
        var opaque = new Dictionary<(SourceLocation, SourceLocation?), string>();
        if (analysis is null) return opaque;
        foreach (var root in CodeRootEnumerator.Enumerate(module, decl, analysis.BuiltOver))
        {
            if (root.Kind is not (CodeRootKind.CheckCondition or CodeRootKind.TransitionGuard or CodeRootKind.RejectionPayload)) continue;
            foreach (var site in BoundSites.Collect(root, analysis, node => node is BinaryExpr binary
                         && (OrderingOperators.Contains(binary.Operator)
                             || ArithmeticOperators.Contains(binary.Operator))))
            {
                var binary = (BinaryExpr)site.Node;
                foreach (var operand in new[] { binary.Left, binary.Right })
                {
                    if (ExpressionTypes.Read(
                            operand, site.Scope, site.Types, site.BoundTypes, analysis, site.Binders)
                        is { Identity: BoundTypeIdentity.TypeParameter parameter }
                        && parameter.DeclarationName == name)
                    {
                        opaque[(operand.Location, operand.End)] = parameter.Name;
                    }
                }
            }
        }
        return opaque;
    }

    private static void CheckDeclaration(
        string kind,
        string name,
        IReadOnlyList<string> typeParams,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<CheckClause> checks,
        Dictionary<(SourceLocation, SourceLocation?), string> boundOpaque,
        List<Diagnostic> diagnostics)
    {
        var typeParamSet = new HashSet<string>(typeParams, System.StringComparer.Ordinal);

        // Names bound to a bare-T value → the type-parameter name they carry.
        // Fields whose declared type is a bare type parameter are referenced bare
        // (fields-as-locals) inside a check.
        var opaque = new Dictionary<string, string>(System.StringComparer.Ordinal);
        // Fields whose type is a single-arg container of a bare type parameter
        // (List<T> / Option<T>) → that element type-parameter name: a higher-order
        // lambda over one of these binds its parameter to a bare-T element.
        var elementContainers = new Dictionary<string, string>(System.StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (IsBareTypeParam(field.Type, typeParamSet))
                opaque[field.Name] = field.Type.Name;
            else if (IsElementContainerOfTypeParam(field.Type, typeParamSet))
                elementContainers[field.Name] = field.Type.TypeArgs[0].Name;
        }

        if (opaque.Count == 0 && elementContainers.Count == 0 && boundOpaque.Count == 0)
            return;

        foreach (var check in checks)
        {
            var ctx = new Context(kind, name, elementContainers, boundOpaque, diagnostics);
            Walk(check.Condition, opaque, ctx);
            Walk(check.RejectsExpr, opaque, ctx);
        }
    }

    private sealed record Context(
        string Kind,
        string DeclName,
        IReadOnlyDictionary<string, string> ElementContainers,
        IReadOnlyDictionary<(SourceLocation, SourceLocation?), string> BoundOpaque,
        List<Diagnostic> Diagnostics);

    /// <summary>
    /// Walk <paramref name="node"/> reporting every type-specific operation on an
    /// opaque-<c>T</c> value. <paramref name="opaque"/> maps each name bound to a
    /// bare-<c>T</c> value in the current scope (the declaration's bare-T fields,
    /// extended inside a higher-order lambda by its element parameter) to the
    /// type-parameter name it carries.
    /// </summary>
    private static void Walk(AstNode? node, IReadOnlyDictionary<string, string> opaque, Context ctx)
    {
        if (node is null)
            return;

        switch (node)
        {
            case BinaryExpr bin when OrderingOperators.Contains(bin.Operator):
                ReportIfOpaque(ctx, node, $"ordering operator `{bin.Operator}`", bin.Left, bin.Right, opaque);
                Walk(bin.Left, opaque, ctx);
                Walk(bin.Right, opaque, ctx);
                return;

            case BinaryExpr bin when ArithmeticOperators.Contains(bin.Operator):
                ReportIfOpaque(ctx, node, $"arithmetic operator `{bin.Operator}`", bin.Left, bin.Right, opaque);
                Walk(bin.Left, opaque, ctx);
                Walk(bin.Right, opaque, ctx);
                return;

            case IndexExpr idx:
                if (OpaqueParam(idx.Collection, opaque) is { } idxParam)
                    Report(ctx, node, "indexing", idxParam);
                Walk(idx.Collection, opaque, ctx);
                Walk(idx.Index, opaque, ctx);
                return;

            // A method call `recv.method(args)`. When the receiver is an opaque-T
            // value the call is a type-specific member operation. Two parse shapes
            // reach here: a lowercase-headed receiver parses the target as a
            // MemberAccessExpr, while a PascalCase field receiver (the common case,
            // e.g. `Items.all(...)`) parses it as a qualified identifier. Both are
            // handled — reporting a call on an opaque-T value and binding a
            // higher-order lambda's parameter to the bare-T element when the
            // receiver is a List<T>/Option<T> field — so the call and its target are
            // not double-reported via the leaf arms below.
            case CallExpr { Target: MemberAccessExpr member } call:
                if (OpaqueParam(member.Object, opaque) is { } callParam)
                    Report(ctx, node, $"member operation `.{member.MemberName}`", callParam);
                Walk(member.Object, opaque, ctx);
                WalkCallArguments(call, ReceiverName(member.Object), opaque, ctx);
                return;

            case CallExpr { Target: QualifiedIdentifierExpr qt } call when qt.Parts.Count >= 2:
                if (opaque.TryGetValue(qt.Parts[0], out var qtCallParam))
                    Report(ctx, node, $"member operation `.{qt.Parts[^1]}`", qtCallParam);
                WalkCallArguments(call, qt.Parts[0], opaque, ctx);
                return;

            case MemberAccessExpr member:
                if (OpaqueParam(member.Object, opaque) is { } memberParam)
                    Report(ctx, node, $"member access `.{member.MemberName}`", memberParam);
                Walk(member.Object, opaque, ctx);
                return;

            // A dotted access whose head is a capitalized field parses as a
            // qualified identifier (e.g. `Value.Field`), not a MemberAccessExpr.
            // Projecting a member out of an opaque-T value is a type-specific
            // operation just the same.
            case QualifiedIdentifierExpr qualified when qualified.Parts.Count >= 2
                    && opaque.TryGetValue(qualified.Parts[0], out var qualifiedParam):
                Report(ctx, node, $"member access `.{qualified.Parts[1]}`", qualifiedParam);
                return;
        }

        // Equality (==, !=), logical connectives, and every other form are
        // type-agnostic (or contain no opaque-T operand of their own); recurse so
        // nested violations are still reported.
        foreach (var child in AstWalk.Children(node))
            Walk(child, opaque, ctx);
    }

    private static void ReportIfOpaque(
        Context ctx, AstNode at, string operation, AstNode left, AstNode right,
        IReadOnlyDictionary<string, string> opaque)
    {
        if ((OpaqueParam(left, opaque) ?? OpaqueParam(right, opaque)
                ?? BoundParam(left, ctx) ?? BoundParam(right, ctx)) is { } param)
            Report(ctx, at, operation, param);
    }

    /// <summary>
    /// Walk a call's arguments, binding a higher-order lambda's parameter to the
    /// bare-<c>T</c> element when the call's receiver is a <c>List&lt;T&gt;</c> /
    /// <c>Option&lt;T&gt;</c> field (<c>Items.all(x =&gt; …)</c> — <c>x</c> is a
    /// <c>T</c> element inside the lambda body). Non-lambda arguments and lambdas
    /// over a non-element-container receiver are walked in the enclosing scope.
    /// </summary>
    private static void WalkCallArguments(
        CallExpr call, string? receiverName, IReadOnlyDictionary<string, string> opaque, Context ctx)
    {
        foreach (var arg in call.Arguments)
        {
            if (arg is LambdaExpr lambda
                && receiverName is not null
                && ctx.ElementContainers.TryGetValue(receiverName, out var elementParam))
            {
                var extended = new Dictionary<string, string>(System.StringComparer.Ordinal);
                foreach (var kv in opaque)
                    extended[kv.Key] = kv.Value;
                extended[lambda.Parameter] = elementParam;
                Walk(lambda.Body, extended, ctx);
            }
            else
            {
                Walk(arg, opaque, ctx);
            }
        }
    }

    /// <summary>The bare receiver name of a call target, or null when the receiver
    /// is not a simple identifier.</summary>
    private static string? ReceiverName(AstNode receiver) =>
        receiver is IdentifierExpr id ? id.Name : null;

    /// <summary>The type-parameter name an operand carries when it is a bare-T
    /// value in scope, else null.</summary>
    private static string? OpaqueParam(AstNode node, IReadOnlyDictionary<string, string> opaque) =>
        node is IdentifierExpr id && opaque.TryGetValue(id.Name, out var param) ? param : null;

    /// <summary>The type-parameter name the binder gives an operand, else
    /// null (<see cref="BoundOpaque"/>).</summary>
    private static string? BoundParam(AstNode node, Context ctx) =>
        ctx.BoundOpaque.TryGetValue((node.Location, node.End), out var param) ? param : null;

    private static bool IsBareTypeParam(TypeRef type, HashSet<string> typeParams) =>
        type.TypeArgs.Count == 0 && typeParams.Contains(type.Name);

    private static bool IsElementContainerOfTypeParam(TypeRef type, HashSet<string> typeParams) =>
        (type.Name is "List" or "Option")
        && type.TypeArgs.Count == 1
        && IsBareTypeParam(type.TypeArgs[0], typeParams);

    private static void Report(Context ctx, AstNode at, string operation, string typeParam)
    {
        var rendered = Formatter.FormatExpression(at);
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TypeParamCheckOperation,
            $"{ctx.Kind} '{ctx.DeclName}' applies {operation} to a value of type parameter "
                + $"'{typeParam}' in `{rendered}`; a type-parameter value is opaque — only type-agnostic "
                + "operations (equality, and container operations like `.length` whose result is "
                + "type-parameter-free) are allowed, not ordering, arithmetic, member access, or indexing",
            DiagnosticSeverity.Error,
            at.Location)
        {
            Help = "generic envelopes are data, not logic (§3.9.1): a check may not assume a capability "
                + "the type parameter is not known to have. Constrain the operation to a concrete field "
                + "type, or move the logic to a function over a concrete instantiation.",
        });
    }
}
