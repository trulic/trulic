using System;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits pure, contextual, and extern function declarations as static methods.
/// </summary>
public static class FunctionEmitter
{
    public static string Emit(FunctionDecl decl,
        IReadOnlyDictionary<string, string>? rejectingFunctions = null,
        IReadOnlyDictionary<string, string>? inferredEmits = null,
        EmitContext? context = null,
        string? moduleName = null,
        string? sourceFile = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null)
    {
        var sb = new StringBuilder();
        var returnType = BuildReturnType(decl, inferredEmits, context, out var emitsType);
        var paramStr = string.Join(", ", BuildParameterList(decl, context));

        // Only contextual functions receive injected capability parameters
        // (#414), so only they get the `<param>` docs for them (#418).
        var capabilityDocs = decl.Kind == FunctionKind.Contextual
            ? decl.Capabilities
            : Array.Empty<string>();
        sb.Append(CommonEmitter.EmitFunctionXmlDoc(
            decl.Doc, decl.VerifyBlocks, indent: "    ", capabilities: capabilityDocs));

        // Extern functions emit a wrapper plus a renamed partial
        // implementation so no exception can escape the boundary.
        if (decl.Kind == FunctionKind.Extern)
        {
            var access = decl.IsPublic ? "public" : "internal";
            var implReturnType = CommonEmitter.ResolveType(decl.ReturnType, context);
            var implName = $"{decl.Name}__Impl";
            sb.AppendLine($"    private static partial {implReturnType} {implName}({paramStr});");
            sb.AppendLine();
            sb.AppendLine($"    {access} static {returnType} {decl.Name}({paramStr})");
            sb.AppendLine("    {");
            EmitExternWrapperBody(sb, decl, implName, "        ", context, moduleName);
            sb.AppendLine("    }");
            return sb.ToString();
        }

        sb.AppendLine($"    public static {returnType} {decl.Name}({paramStr})");
        sb.AppendLine("    {");

        // Emit body, gathering the branchId → source-span table for coverage
        // (no-op unless a BranchTableCollector session is active). Keyed by
        // the same Module.Function FQN VerifyEntry.TargetFunction uses.
        BranchTableCollector.BeginFunction();
        // Capability threading is per BODY: what a call site may pass depends on
        // the capabilities THIS function declares, and only a contextual
        // function has any.
        ExpressionEmitter.SetCapabilityContext(
            calleeCapabilities,
            decl.Kind == FunctionKind.Contextual ? decl.Capabilities : null);
        try
        {
            EmitFunctionBody(sb, decl, "        ", rejectingFunctions, emitsType, context, sourceFile);
        }
        finally
        {
            BranchTableCollector.EndFunction(
                string.IsNullOrEmpty(moduleName) ? decl.Name : $"{moduleName}.{decl.Name}");
            ExpressionEmitter.SetCapabilityContext(null, null);
        }

        sb.AppendLine("    }");
        return sb.ToString();
    }

    /// <summary>
    /// Builds the C# parameter list for a function declaration, prefixing the
    /// first parameter with <c>this</c> when it is eligible for extension-method
    /// receiver emission, and appending required host-supplied capability
    /// params (ADR-0011) for contextual functions.
    /// </summary>
    private static List<string> BuildParameterList(FunctionDecl decl, EmitContext? context)
    {
        var parameters = new List<string>();
        // The `this` modifier is not decided here: this site ASKS
        // `EmitsAsExtensionMethod`, which owns the rule, so the signature this
        // emits and the lowering `UfcsRewriter` chooses cannot state it
        // differently (#658 one level up — see that method's remarks).
        var emitsThis = EmitsAsExtensionMethod(decl, context);
        var isFirstParam = true;
        foreach (var p in decl.Params)
        {
            var paramType = CommonEmitter.ResolveType(p.Type, context);
            var thisPrefix = isFirstParam && emitsThis ? "this " : "";
            // #417: governance tags on the parameter (e.g. `@PII`) emit the
            // same attribute(s) as the equivalent field tags, so a host can
            // reflect over parameter-level governance exactly as it does over
            // shape fields. The `param:` target is applied before the
            // `this`-prefix so the attribute binds to the parameter.
            var tagAttrs = CommonEmitter.EmitParameterTagAttributes(p.Tags, context?.TagDecls);
            // #465: emit the parameter with its source spelling, keyword-escaped
            // — the same mangling body references get (ExpressionEmitter
            // .EmitIdentifier), so a PascalCase param (`Amount`) and a
            // keyword-named param (`event`) both bind and resolve consistently.
            // Renaming to camelCase here diverged from references and produced
            // CS0103; leaving the site un-escaped produced uncompilable C#.
            parameters.Add($"{tagAttrs}{thisPrefix}{paramType} {CommonEmitter.EscapeCSharpIdentifier(p.Name)}");
            isFirstParam = false;
        }

        // Contextual functions get capability parameters as required,
        // non-nullable host-supplied arguments (ADR-0011); no default is injected.
        if (decl.Kind == FunctionKind.Contextual)
        {
            foreach (var cap in decl.Capabilities)
                parameters.Add(CommonEmitter.CapabilityParameter(cap));
        }

        return parameters;
    }

    /// <summary>
    /// Builds the C# return type for a function. The intent-capable cases
    /// (function has any <c>emit</c>) wrap the result in <c>DomainOutcome&lt;T&gt;</c>.
    /// When the function also rejects, the wrap is <c>Result&lt;DomainOutcome&lt;T&gt;, E&gt;</c> —
    /// rejections are intent-free by construction.
    /// </summary>
    private static string BuildReturnType(
        FunctionDecl decl,
        IReadOnlyDictionary<string, string>? inferredEmits,
        EmitContext? context,
        out string? emitsType)
    {
        emitsType = inferredEmits is not null && inferredEmits.TryGetValue(decl.Name, out var et) ? et : null;
        var t = CommonEmitter.ResolveType(ExternContracts.GetSuccessType(decl), context);
        if (emitsType is not null)
            t = $"DomainOutcome<{t}>";
        var rejectsType = ExternContracts.GetEffectiveRejects(decl);
        if (rejectsType is not null)
            t = $"Result<{t}, {CommonEmitter.ResolveType(rejectsType, context)}>";
        return t;
    }

    private static void EmitExternWrapperBody(
        StringBuilder sb,
        FunctionDecl decl,
        string implName,
        string indent,
        EmitContext? context,
        string? moduleName)
    {
        var args = string.Join(", ", decl.Params.Select(p => CommonEmitter.EscapeCSharpIdentifier(p.Name)));
        var externName = CommonEmitter.EscapeStringLiteral(
            string.IsNullOrEmpty(moduleName) ? decl.Name : $"{moduleName}.{decl.Name}");

        if (ExternContracts.TryGetExternResultErrorType(decl, out var errorType))
        {
            var successType = CommonEmitter.ResolveType(ExternContracts.GetSuccessType(decl), context);
            var resolvedErrorType = CommonEmitter.ResolveType(errorType, context);
            // Precondition guards (check ... rejects ...) run before the
            // try/catch so a rejected input never reaches the host impl.
            // Only the Result<T, E> form can carry checks (TRULIC2064).
            foreach (var check in decl.Checks)
            {
                var condition = ExpressionEmitter.Emit(check.Condition);
                var rejectExpr = ExpressionEmitter.EmitResultError(check.RejectsExpr, successType, resolvedErrorType);
                sb.AppendLine($"{indent}if (!({condition}))");
                sb.AppendLine($"{indent}{{");
                sb.AppendLine($"{indent}    return {rejectExpr};");
                sb.AppendLine($"{indent}}}");
            }
            sb.AppendLine($"{indent}try");
            sb.AppendLine($"{indent}{{");
            sb.AppendLine($"{indent}    return {implName}({args});");
            sb.AppendLine($"{indent}}}");
            sb.AppendLine($"{indent}catch (Exception __ex)");
            sb.AppendLine($"{indent}{{");
            sb.AppendLine($"{indent}    return Result.Error<{successType}, {resolvedErrorType}>({resolvedErrorType}.Unexpected(\"{externName}\", __ex.GetType().FullName ?? __ex.GetType().Name, __ex.Message));");
            sb.AppendLine($"{indent}}}");
            return;
        }

        var bareSuccessType = CommonEmitter.ResolveType(decl.ReturnType, context);
        sb.AppendLine($"{indent}try");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}    return Result.Ok<{bareSuccessType}, ExternFault>({implName}({args}));");
        sb.AppendLine($"{indent}}}");
        sb.AppendLine($"{indent}catch (Exception __ex)");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}    return Result.Error<{bareSuccessType}, ExternFault>(ExternFault.Unexpected(\"{externName}\", __ex.GetType().FullName ?? __ex.GetType().Name, __ex.Message));");
        sb.AppendLine($"{indent}}}");
    }

    private static void EmitFunctionBody(StringBuilder sb, FunctionDecl decl,
        string indent = "        ", IReadOnlyDictionary<string, string>? rejectingFunctions = null,
        string? emitsType = null, EmitContext? context = null, string? sourceFile = null)
    {
        // #42 branch instrumentation: enabled for any function with verify
        // blocks (a function under verification, where trace fingerprinting
        // matters). Inside a project emission (CodeGenPipeline.EmitProject)
        // the id counter runs continuously so ids are unique project-wide —
        // required for coverage attribution when instrumented functions call
        // each other. Outside a session (direct emission, tests) ids stay
        // stable 0-based per function.
        var trackBranches = decl.VerifyBlocks.Count > 0 && decl.Body is not null;
        ExpressionEmitter.SetBranchTrackingEnabled(trackBranches);
        if (trackBranches && !ExpressionEmitter.BranchIdSessionActive)
            ExpressionEmitter.ResetBranchCounter();
        // #344: binding instrumentation is enabled for the same set (functions
        // under verification) so a failed entry can be re-run to capture values.
        ExpressionEmitter.SetBindingTrackingEnabled(trackBranches);
        if (trackBranches) ExpressionEmitter.ResetBindingCounter();
        // #344: source mapping for this body. Statement emission emits
        // `#line N "path"`; synthetic scaffolding below emits `#line default`.
        ExpressionEmitter.SetSourceFile(sourceFile);

        // #359: a `rounded ... to 0` whole-number result casts to the function's
        // integer return width. Only int/long targets matter; for any other
        // return type the cast defaults to the 64-bit `Integer`.
        var successType = ExternContracts.GetSuccessType(decl);
        var successCs = CommonEmitter.ResolveType(successType, context);
        ExpressionEmitter.SetIntegerResultType(successCs is "int" or "long" ? successCs : null);
        // #502: return values coerce to the declared success type (empty/typed
        // list literals, date/uuid string literals).
        ExpressionEmitter.SetSuccessReturnType(successType);

        try
        {
            EmitFunctionBodyCore(sb, decl, indent, rejectingFunctions, emitsType, context);
        }
        finally
        {
            ExpressionEmitter.SetBranchTrackingEnabled(false);
            ExpressionEmitter.SetBindingTrackingEnabled(false);
            ExpressionEmitter.SetSourceFile(null);
            ExpressionEmitter.SetIntegerResultType(null);
            ExpressionEmitter.SetSuccessReturnType(null);
        }
    }

    /// <summary>
    /// Emits binding-record calls for the function's parameters at body entry
    /// (#344) so the failure trace shows the inputs, not just the `let`
    /// bindings. Parameters that directly carry an <c>@PII</c> tag are flagged
    /// for awareness; the value is still captured in clear (verify inputs are
    /// synthetic). Capability parameters (Moment/CauseId) are not recorded.
    /// </summary>
    private static void EmitParameterBindings(StringBuilder sb, FunctionDecl decl, string indent)
    {
        foreach (var p in decl.Params)
        {
            var csharpName = CommonEmitter.EscapeCSharpIdentifier(p.Name);
            var pii = p.Tags.Any(t => string.Equals(t.Name, "PII", StringComparison.Ordinal));
            sb.Append(ExpressionEmitter.EmitBindingRecord(csharpName, p.Name, pii, indent));
        }
    }

    private static void EmitFunctionBodyCore(StringBuilder sb, FunctionDecl decl,
        string indent, IReadOnlyDictionary<string, string>? rejectingFunctions,
        string? emitsType, EmitContext? context)
    {
        // Extern functions never reach here: `Emit` emits a body-less partial
        // declaration for them (ADR-0005) and returns before any body is built.

        // If function emits, declare the intents bag (typed as the marker
        // base, not the specific event union) so future intent kinds can
        // share the same list without changing this declaration. Reserved
        // identifier prefix `__` keeps it out of reach of user `let` bindings.
        // #344: the intents bag, precondition guards, and DomainOutcome
        // plumbing below are compiler-synthesized — reset them to #line default
        // so they claim no .trulic location. User statements re-assert #line N.
        sb.Append(ExpressionEmitter.ResetLineMapping(indent));
        // The offset comes from the value, never from the machine (#724): a
        // parameter is a generated ingress, so it is normalized before the body
        // — and before the binding records, which then trace the value the body
        // actually reads.
        sb.Append(CommonEmitter.EmitInstantParameterNormalization(decl.Params, indent));
        if (decl.Kind == FunctionKind.Contextual)
            sb.Append(CommonEmitter.EmitCapabilityInstantNormalization(decl.Capabilities, indent));
        // #344: record the input parameters first (binding ids 0..n-1) so the
        // failure trace shows what the function was called with.
        EmitParameterBindings(sb, decl, indent);

        // ADR-0011: capabilities are required host-supplied parameters — the
        // body references them directly. Codegen injects no default; the host
        // wrapper owns "what now is" / "a fresh cause id".

        if (emitsType is not null)
        {
            sb.AppendLine($"{indent}var __intents = new List<IDomainIntent>();");
        }

        string? resultReturnType = null;
        string? resultErrorType = null;
        if (decl.Rejects is not null)
        {
            resultReturnType = CommonEmitter.ResolveType(decl.ReturnType, context);
            resultErrorType = CommonEmitter.ResolveType(decl.Rejects, context);
        }

        // Emit precondition guards (check ... rejects ...) before the body.
        // For emit-capable rejecting functions the outer return type is
        // Result<DomainOutcome<T>, E> — guards must produce that shape, and
        // crucially must NOT include the intents bag (rejections are
        // intent-free by design).
        var guardReturnType = resultReturnType is not null && emitsType is not null
            ? $"DomainOutcome<{resultReturnType}>"
            : resultReturnType;
        // Check guards are preconditions, not body decisions: TCC does not
        // count them, the coverage walker does not gate on them, and the
        // rejects-row heuristic relies on "no recorded branches ⇒ the body
        // never ran" — a decision expression inside a check must therefore
        // not be branch-instrumented, or a check-tripped row would carry
        // branch evidence and credit body lines that never executed.
        var bodyTracking = ExpressionEmitter.BranchTrackingEnabled;
        ExpressionEmitter.SetBranchTrackingEnabled(false);
        foreach (var check in decl.Checks)
        {
            var condition = ExpressionEmitter.Emit(check.Condition);
            var rejectExpr = ExpressionEmitter.EmitResultError(check.RejectsExpr, guardReturnType, resultErrorType);
            sb.AppendLine($"{indent}if (!({condition}))");
            sb.AppendLine($"{indent}{{");
            if (resultReturnType is null)
            {
                // No rejects clause: EmitResultError returns a throw expression; emit it as a statement.
                sb.AppendLine($"{indent}    {rejectExpr};");
            }
            else
            {
                sb.AppendLine($"{indent}    return {rejectExpr};");
            }
            sb.AppendLine($"{indent}}}");
        }
        ExpressionEmitter.SetBranchTrackingEnabled(bodyTracking);

        if (emitsType is not null)
        {
            // Wrap body in a local function whose return type matches the
            // pre-DomainOutcome shape — that way the inner code (which uses
            // `return` / `reject` over the unwrapped T or Result<T,E>) does
            // not need to know about the outer DomainOutcome wrapping.
            var innerReturnType = resultReturnType ?? CommonEmitter.ResolveType(decl.ReturnType, context);
            if (decl.Rejects is not null)
                innerReturnType = $"Result<{innerReturnType}, {CommonEmitter.ResolveType(decl.Rejects, context)}>";

            sb.Append(ExpressionEmitter.ResetLineMapping(indent));
            sb.AppendLine($"{indent}{innerReturnType} __Inner()");
            sb.AppendLine($"{indent}{{");
            sb.Append(ExpressionEmitter.EmitBlock(decl.Body!, indent + "    ", resultReturnType, resultErrorType, rejectingFunctions));
            sb.AppendLine($"{indent}}}");
            sb.AppendLine();
            sb.Append(ExpressionEmitter.ResetLineMapping(indent));
            sb.AppendLine($"{indent}var __result = __Inner();");
            if (decl.Rejects is not null)
            {
                // Reject path drops intents entirely — atomic outbox commit
                // depends on intents only being observable when the function
                // succeeds.
                var t = CommonEmitter.ResolveType(decl.ReturnType, context);
                var e = CommonEmitter.ResolveType(decl.Rejects, context);
                sb.AppendLine($"{indent}return __result.IsOk");
                sb.AppendLine($"{indent}    ? Result.Ok<DomainOutcome<{t}>, {e}>(new DomainOutcome<{t}>(__result.Value, __intents))");
                sb.AppendLine($"{indent}    : Result.Error<DomainOutcome<{t}>, {e}>(__result.Error);");
            }
            else
            {
                var t = CommonEmitter.ResolveType(decl.ReturnType, context);
                sb.AppendLine($"{indent}return new DomainOutcome<{t}>(__result, __intents);");
            }
        }
        else
        {
            sb.Append(ExpressionEmitter.EmitBlock(decl.Body!, indent, resultReturnType, resultErrorType, rejectingFunctions));
        }

        // #344: seal the body so the method's closing brace and any following
        // member don't inherit the last statement's .trulic mapping.
        sb.Append(ExpressionEmitter.ResetLineMapping(indent));
    }

    /// <summary>
    /// Whether the signature emitted for <paramref name="decl"/> carries
    /// <c>this</c> on its first parameter — i.e. whether <c>x.F()</c> is
    /// already a valid C# call and needs no lowering. THE single answer to
    /// that question: <c>UfcsRewriter</c> asks it rather than deciding
    /// separately, because the two rules disagreeing is what left a
    /// <c>contextual</c> callee over a primitive receiver neither lowered nor
    /// emitted as an extension method — CS1061 on an analysis-clean program
    /// (#658).
    /// <para>
    /// <paramref name="context"/> is the emitter's, and it CHANGES THE ANSWER —
    /// the earlier claim that it could not was wrong, and measurably so. A
    /// trait resolves to its emitted interface only with a context
    /// (<c>Billable</c> → <c>IBillable</c>, always eligible); without one the
    /// bare name goes through the scalar table instead, so a trait whose name
    /// shadows a built-in scalar — <c>trait Integer</c>, which the language
    /// permits and <c>ModuleAnalysis.RebindsBuiltInName</c> exists to track —
    /// resolves to <c>long</c> and is REFUSED. Measured on
    /// <c>probes/658-trait-shadows-scalar/</c>: the emitted signature is
    /// <c>ViaShadowed(this IInteger x, …)</c> while the context-free answer is
    /// <see langword="false"/>.
    /// </para>
    /// <para>
    /// The divergence is one-directional and the safe direction. Adding a
    /// context can only move a name from the scalar table to an <c>I</c>-prefixed
    /// interface, so the context-ful eligible set is a SUPERSET: this can
    /// under-report but never over-report. Under-reporting costs
    /// <c>UfcsRewriter</c> only a lowering it did not need — <c>F(x, …)</c>
    /// instead of <c>x.F(…)</c>, both legal C# for an extension method — whereas
    /// over-reporting would name an extension that was never emitted (CS1061,
    /// #658). The rewriter has no <see cref="EmitContext"/> and so passes none;
    /// <c>ExtensionReceiverCorrespondenceTests</c> pins both the agreement under
    /// a context and the shape of the residual gap without one.
    /// </para>
    /// </summary>
    public static bool EmitsAsExtensionMethod(FunctionDecl decl, EmitContext? context = null) =>
        decl.Kind != FunctionKind.Extern
        && decl.Params.Count > 0
        && IsEligibleForThisModifier(CommonEmitter.ResolveType(decl.Params[0].Type, context));

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="resolvedCSharpType"/> is eligible
    /// as an extension-method receiver. That is everything the scalar ABI does
    /// NOT lower a built-in name to. Asking the ABI's image rather than
    /// restating it means a scalar that gains a row stops being a receiver in
    /// the same commit. The list this replaced had to be edited by hand.
    /// </summary>
    private static bool IsEligibleForThisModifier(string resolvedCSharpType) =>
        !CommonEmitter.IsHostScalarType(resolvedCSharpType);
}
