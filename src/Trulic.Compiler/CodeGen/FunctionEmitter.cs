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
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null,
        IReadOnlyDictionary<string, string>? docCrefs = null)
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
            decl.Doc, indent: "    ", capabilities: capabilityDocs, crefs: docCrefs));

        // A host may hand in a record its own C# `with` broke (§3.6, Q1 = B):
        // the public entry re-checks every record its arguments hold, then
        // runs the body, which a call from Trulic reaches directly.
        var entryChecked = ExpressionEmitter.EntryCheckedParams(decl.Params);
        var bodyName = entryChecked.Count > 0 ? ExpressionEmitter.EntryBodyName(decl.Name) : decl.Name;
        var bodyParamStr = entryChecked.Count > 0
            ? string.Join(", ", BuildParameterList(decl, context, receiver: false))
            : paramStr;
        if (entryChecked.Count > 0)
        {
            var access = decl.Kind == FunctionKind.Extern && !decl.IsPublic ? "internal" : "public";
            sb.AppendLine($"    {access} static {returnType} {decl.Name}({paramStr})");
            sb.AppendLine("    {");
            EmitEntryCheck(sb, decl, entryChecked, emitsType is not null, context, "        ");
            var args = decl.Params.Select(p => CommonEmitter.EscapeCSharpIdentifier(p.Name));
            if (decl.Kind == FunctionKind.Contextual)
                args = args.Concat(decl.Capabilities.Select(CommonEmitter.CapabilityReference));
            sb.AppendLine($"        return {bodyName}({string.Join(", ", args)});");
            sb.AppendLine("    }");
            sb.AppendLine();
        }

        // Extern functions emit a wrapper plus a renamed partial
        // implementation so no exception can escape the boundary.
        if (decl.Kind == FunctionKind.Extern)
        {
            var access = entryChecked.Count > 0 ? "internal" : decl.IsPublic ? "public" : "internal";
            var implReturnType = CommonEmitter.ResolveType(decl.ReturnType, context);
            var implName = $"{decl.Name}__Impl";
            sb.AppendLine($"    private static partial {implReturnType} {implName}({paramStr});");
            sb.AppendLine();
            sb.AppendLine($"    {access} static {returnType} {bodyName}({bodyParamStr})");
            sb.AppendLine("    {");
            EmitExternWrapperBody(sb, decl, implName, "        ", context, moduleName);
            sb.AppendLine("    }");
            return sb.ToString();
        }

        sb.AppendLine(entryChecked.Count > 0
            ? $"    internal static {returnType} {bodyName}({bodyParamStr})"
            : $"    public static {returnType} {decl.Name}({paramStr})");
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
        // The call-site lowering (#694) reads the same map this signature was
        // shaped from, and merges a callee's intents only into a bag this body
        // declares.
        ExpressionEmitter.SetOwnEmits(inferredEmits);
        ExpressionEmitter.SetIntentsBagInScope(emitsType is not null);
        try
        {
            EmitFunctionBody(sb, decl, "        ", rejectingFunctions, emitsType, context, sourceFile);
        }
        finally
        {
            BranchTableCollector.EndFunction(
                string.IsNullOrEmpty(moduleName) ? decl.Name : $"{moduleName}.{decl.Name}");
            ExpressionEmitter.SetCapabilityContext(null, null);
            ExpressionEmitter.SetOwnEmits(null);
            ExpressionEmitter.SetIntentsBagInScope(false);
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
    private static List<string> BuildParameterList(FunctionDecl decl, EmitContext? context, bool receiver = true)
    {
        var parameters = new List<string>();
        // The `this` modifier is not decided here: this site ASKS
        // `EmitsAsExtensionMethod`, which owns the rule, so the signature this
        // emits and the lowering `UfcsRewriter` chooses cannot state it
        // differently (#658 one level up — see that method's remarks). The
        // body method behind a re-checking entry is no receiver member.
        var emitsThis = receiver && EmitsAsExtensionMethod(decl, context);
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
        return ReturnTypeOf(decl, emitsType is not null, context);
    }

    /// <summary>The C# type a call to <paramref name="decl"/> returns: the
    /// success type, in <c>DomainOutcome&lt;T&gt;</c> when it
    /// <paramref name="emits"/>, in <c>Result&lt;…, E&gt;</c> when it rejects.</summary>
    internal static string ReturnTypeOf(
        FunctionDecl decl, bool emits, EmitContext? context,
        VariantDomainIndex? index = null, string? moduleName = null)
    {
        var t = CommonEmitter.ResolveType(ExternContracts.GetSuccessType(decl), context);
        if (emits)
            t = $"{EmittedTypeNames.DomainOutcome}<{t}>";
        if (ErrorTypeOf(decl, context, index, moduleName) is { } rejectsCs)
            t = $"{EmittedTypeNames.Result}<{t}, {rejectsCs}>";
        return t;
    }

    /// <summary>
    /// The C# type <paramref name="decl"/> rejects with, or null when it does
    /// not reject (#751): the owner's type when every channel is one owner's
    /// (an alias's own rejections are <c>Alias.Rejection</c>), and the union
    /// <see cref="RejectionUnionName"/> emitted beside the function when the
    /// channels name more than one owner. <paramref name="index"/> is the
    /// declaring module's scope; the module under emission answers without one.
    /// </summary>
    internal static string? ErrorTypeOf(
        FunctionDecl decl, EmitContext? context, VariantDomainIndex? index = null, string? moduleName = null)
    {
        if (ExternContracts.GetEffectiveRejects(decl) is not { } rejectsType)
            return null;
        if (decl.Kind == FunctionKind.Extern && !ExternContracts.TryGetExternResultErrorType(decl, out _))
            return EmittedTypeNames.ExternFault;
        if (ChannelsOf(decl, index) is { } channels)
        {
            if (channels.Groups.Count == 1)
                return ExpressionEmitter.GroupTypeName(channels.Groups[0], context);
            var module = moduleName ?? ExpressionEmitter.EmittingModuleName;
            return module is null
                ? RejectionUnionName(decl)
                : $"{ExpressionEmitter.FunctionsClassSpelling(module)}.{RejectionUnionName(decl)}";
        }
        return CommonEmitter.ResolveType(rejectsType, context);
    }

    /// <summary>The union a function whose channels name several owners
    /// rejects with, nested in its module's functions class.</summary>
    internal static string RejectionUnionName(FunctionDecl decl) => decl.Name + "Rejection";

    /// <summary>The resolved channels of <paramref name="decl"/>, or null
    /// where they do not resolve to one or more owners (an extern's fault
    /// channel, or a clause the analysis refuses).</summary>
    internal static ChannelSet? ChannelsOf(FunctionDecl decl, VariantDomainIndex? index = null)
    {
        if ((index ?? ExpressionEmitter.EmittingDomains) is not { } scope)
            return null;
        var channels = RejectionChannels.Of(decl, scope);
        return channels is { HasProblem: false, Groups.Count: > 0 } ? channels : null;
    }

    /// <summary>
    /// The entry re-check (§3.6, Q1 = B): every record the arguments hold runs
    /// its checks again, fail-fast. Where the function's clause carries the
    /// rejection the failing check names, the entry returns it, as a landing
    /// does; any other failure throws <c>RecordValidationException</c>.
    /// </summary>
    private static void EmitEntryCheck(
        StringBuilder sb,
        FunctionDecl decl,
        IReadOnlyList<(ParamDecl Param, Analysis.BoundType Type)> entryChecked,
        bool emits,
        EmitContext? context,
        string indent)
    {
        string Walks(string at) => string.Concat(entryChecked.Select(entry => ExpressionEmitter.EntryWalk(
            entry.Type, CommonEmitter.EscapeCSharpIdentifier(entry.Param.Name), at)));

        var channels = decl.Rejects is null ? null : ChannelsOf(decl);
        var errorType = decl.Rejects is null ? null : ErrorTypeOf(decl, context);
        var accepted = channels is null
            ? []
            : channels.Kinds.Select(ExpressionEmitter.KindPatternType).Distinct(StringComparer.Ordinal).ToList();
        if (accepted.Count == 0 || errorType is null)
        {
            sb.Append(Walks(indent));
            return;
        }

        var okType = CommonEmitter.ResolveType(ExternContracts.GetSuccessType(decl), context);
        if (emits)
            okType = $"{EmittedTypeNames.DomainOutcome}<{okType}>";
        var kind = channels is { Groups.Count: > 1 }
            ? $"{errorType}.From(__kind)"
            : $"({errorType})__kind";
        sb.AppendLine($"{indent}try");
        sb.AppendLine($"{indent}{{");
        sb.Append(Walks(indent + "    "));
        sb.AppendLine($"{indent}}}");
        sb.AppendLine($"{indent}catch ({EmittedTypeNames.RecordValidationException} __entry) when (__entry.Rejection is {{ }} __kind && (__kind is {string.Join(" or ", accepted)}))");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}    return {EmittedTypeNames.Result}.Error<{okType}, {errorType}>({kind});");
        sb.AppendLine($"{indent}}}");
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
        // The host builds the result, and its C# `with` copies a record
        // without running a check, so the result is a host entry (#751,
        // review B1): every record it holds is re-checked before Trulic reads
        // it, and a failed check throws inside the `try`, which answers it
        // as the extern's `Unexpected`.
        var resultWalk = ExpressionEmitter.TypeAnalysis?.BindType(decl.ReturnType) is { } resultType
            ? ExpressionEmitter.EntryWalk(resultType, "__result", indent + "    ")
            : string.Empty;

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
            if (resultWalk.Length == 0)
            {
                sb.AppendLine($"{indent}    return {implName}({args});");
            }
            else
            {
                sb.AppendLine($"{indent}    var __result = {implName}({args});");
                sb.Append(resultWalk);
                sb.AppendLine($"{indent}    return __result;");
            }
            sb.AppendLine($"{indent}}}");
            sb.AppendLine($"{indent}catch ({EmittedFrameworkTypeNames.Exception} __ex)");
            sb.AppendLine($"{indent}{{");
            sb.AppendLine($"{indent}    return {EmittedTypeNames.Result}.Error<{successType}, {resolvedErrorType}>({resolvedErrorType}.Unexpected(\"{externName}\", __ex.GetType().FullName ?? __ex.GetType().Name, __ex.Message));");
            sb.AppendLine($"{indent}}}");
            return;
        }

        var bareSuccessType = CommonEmitter.ResolveType(decl.ReturnType, context);
        sb.AppendLine($"{indent}try");
        sb.AppendLine($"{indent}{{");
        if (resultWalk.Length == 0)
        {
            sb.AppendLine($"{indent}    return {EmittedTypeNames.Result}.Ok<{bareSuccessType}, {EmittedTypeNames.ExternFault}>({implName}({args}));");
        }
        else
        {
            sb.AppendLine($"{indent}    var __result = {implName}({args});");
            sb.Append(resultWalk);
            sb.AppendLine($"{indent}    return {EmittedTypeNames.Result}.Ok<{bareSuccessType}, {EmittedTypeNames.ExternFault}>(__result);");
        }
        sb.AppendLine($"{indent}}}");
        sb.AppendLine($"{indent}catch ({EmittedFrameworkTypeNames.Exception} __ex)");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}    return {EmittedTypeNames.Result}.Error<{bareSuccessType}, {EmittedTypeNames.ExternFault}>({EmittedTypeNames.ExternFault}.Unexpected(\"{externName}\", __ex.GetType().FullName ?? __ex.GetType().Name, __ex.Message));");
        sb.AppendLine($"{indent}}}");
    }

    private static void EmitFunctionBody(StringBuilder sb, FunctionDecl decl,
        string indent = "        ", IReadOnlyDictionary<string, string>? rejectingFunctions = null,
        string? emitsType = null, EmitContext? context = null, string? sourceFile = null)
    {
        // #42 branch instrumentation: enabled for any function with verify
        // blocks (a function under verification, where trace fingerprinting
        // matters). A `verify … forall` claim is a verify block as a row is:
        // a function verified only by claims needs its decisions tabled too,
        // or coverage cannot keep a claim's proof or sample credit per
        // outcome and credits every line of the body instead (#1276, Codex
        // 4430721018). Inside a project emission (CodeGenPipeline.EmitProject)
        // the id counter runs continuously so ids are unique project-wide —
        // required for coverage attribution when instrumented functions call
        // each other. Outside a session (direct emission, tests) ids stay
        // stable 0-based per function.
        var trackBranches = (decl.VerifyBlocks.Count > 0 || decl.ForallBlocks.Count > 0) && decl.Body is not null;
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

        // #502: return values coerce to the declared success type (empty/typed
        // list literals, date/uuid string literals, and the width of a whole
        // rounded result, #359).
        var successType = ExternContracts.GetSuccessType(decl);
        ExpressionEmitter.SetSuccessReturnType(successType);
        ExpressionEmitter.SetRejectsSourceName(decl.Rejects?.Name);

        try
        {
            EmitFunctionBodyCore(sb, decl, indent, rejectingFunctions, emitsType, context);
        }
        finally
        {
            ExpressionEmitter.SetBranchTrackingEnabled(false);
            ExpressionEmitter.SetBindingTrackingEnabled(false);
            ExpressionEmitter.SetSourceFile(null);
            ExpressionEmitter.SetSuccessReturnType(null);
            ExpressionEmitter.SetRejectsSourceName(null);
        }
    }

    /// <summary>
    /// Emits binding-record calls for the function's parameters at body entry
    /// (#344) so the failure trace shows the inputs, not just the `let`
    /// bindings. Parameters that directly carry an <c>@PII</c> tag are flagged
    /// for awareness; the value is still captured in clear (verify inputs are
    /// synthetic). Capability parameters (Moment/CauseId) are not recorded.
    /// </summary>
    private static void EmitParameterBindings(StringBuilder sb, FunctionDecl decl, string indent, EmitContext? context)
    {
        foreach (var p in decl.Params)
        {
            var csharpName = CommonEmitter.EscapeCSharpIdentifier(p.Name);
            var pii = p.Tags.Any(t => string.Equals(t.Name, "PII", StringComparison.Ordinal));
            sb.Append(ExpressionEmitter.EmitBindingRecord(
                csharpName, CommonEmitter.ResolveType(p.Type, context), p.Name, pii, indent));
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
        EmitParameterBindings(sb, decl, indent, context);

        // ADR-0011: capabilities are required host-supplied parameters — the
        // body references them directly. Codegen injects no default; the host
        // wrapper owns "what now is" / "a fresh cause id".

        if (emitsType is not null)
        {
            sb.AppendLine($"{indent}{EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainIntent}> __intents = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainIntent}>();");
        }

        string? resultReturnType = null;
        string? resultErrorType = null;
        var channels = decl.Rejects is null ? null : ChannelsOf(decl);
        if (decl.Rejects is not null)
        {
            resultReturnType = CommonEmitter.ResolveType(decl.ReturnType, context);
            resultErrorType = ErrorTypeOf(decl, context);
        }
        // A landing whose rejection the clause carries leaves the body as that
        // rejection (#751); the body's catch converts the kind Land raised.
        var isUnion = channels is { Groups.Count: > 1 };
        ExpressionEmitter.SetCallerChannels(channels, isUnion);
        // `okType` is the success type the wrapped code's `return` builds: the
        // body's, or the outer one the check guards return through.
        string LandingCatch(string body, string bodyIndent, string? okType)
        {
            if (!ExpressionEmitter.TakeLandingEmitted() || okType is null || resultErrorType is null)
                return body;
            var kind = isUnion
                ? $"{resultErrorType}.From(__landing.Kind)"
                : $"({resultErrorType})__landing.Kind";
            var wrapped = new StringBuilder();
            wrapped.AppendLine($"{bodyIndent}try");
            wrapped.AppendLine($"{bodyIndent}{{");
            foreach (var line in body.Split('\n'))
            {
                if (line.Length == 0)
                    continue;
                wrapped.AppendLine(line.TrimStart().StartsWith("#", StringComparison.Ordinal) ? line : "    " + line);
            }
            wrapped.AppendLine($"{bodyIndent}}}");
            wrapped.AppendLine($"{bodyIndent}catch ({EmittedTypeNames.LandingRejectionException} __landing)");
            wrapped.AppendLine($"{bodyIndent}{{");
            wrapped.AppendLine($"{bodyIndent}    return {EmittedTypeNames.Result}.Error<{okType}, {resultErrorType}>({kind});");
            wrapped.AppendLine($"{bodyIndent}}}");
            return wrapped.ToString();
        }

        // Emit precondition guards (check ... rejects ...) before the body.
        // For emit-capable rejecting functions the outer return type is
        // Result<DomainOutcome<T>, E> — guards must produce that shape, and
        // crucially must NOT include the intents bag (rejections are
        // intent-free by design).
        var guardReturnType = resultReturnType is not null && emitsType is not null
            ? $"{EmittedTypeNames.DomainOutcome}<{resultReturnType}>"
            : resultReturnType;
        // Check guards are preconditions, not body decisions: TCC does not
        // count them, the coverage walker does not gate on them, and the
        // rejects-row heuristic relies on "no recorded branches ⇒ the body
        // never ran" — a decision expression inside a check must therefore
        // not be branch-instrumented, or a check-tripped row would carry
        // branch evidence and credit body lines that never executed.
        var bodyTracking = ExpressionEmitter.BranchTrackingEnabled;
        ExpressionEmitter.SetBranchTrackingEnabled(false);
        // A landing in a check's condition rejects on the clause as one in
        // the body does (#751), so the guards get the body's catch too.
        var guards = new StringBuilder();
        foreach (var check in decl.Checks)
        {
            var condition = ExpressionEmitter.Emit(check.Condition);
            var rejectExpr = ExpressionEmitter.EmitResultError(check.RejectsExpr, guardReturnType, resultErrorType);
            guards.AppendLine($"{indent}if (!({condition}))");
            guards.AppendLine($"{indent}{{");
            if (resultReturnType is null)
            {
                // No rejects clause: EmitResultError returns a throw expression; emit it as a statement.
                guards.AppendLine($"{indent}    {rejectExpr};");
            }
            else
            {
                guards.AppendLine($"{indent}    return {rejectExpr};");
            }
            guards.AppendLine($"{indent}}}");
        }
        sb.Append(LandingCatch(guards.ToString(), indent, guardReturnType));
        ExpressionEmitter.SetBranchTrackingEnabled(bodyTracking);

        if (emitsType is not null)
        {
            // Wrap body in a local function whose return type matches the
            // pre-DomainOutcome shape — that way the inner code (which uses
            // `return` / `reject` over the unwrapped T or Result<T,E>) does
            // not need to know about the outer DomainOutcome wrapping.
            var innerReturnType = resultReturnType ?? CommonEmitter.ResolveType(decl.ReturnType, context);
            if (decl.Rejects is not null)
                innerReturnType = $"{EmittedTypeNames.Result}<{innerReturnType}, {resultErrorType}>";

            sb.Append(ExpressionEmitter.ResetLineMapping(indent));
            sb.AppendLine($"{indent}{innerReturnType} __Inner()");
            sb.AppendLine($"{indent}{{");
            sb.Append(LandingCatch(
                ExpressionEmitter.EmitBlock(decl.Body!, indent + "    ", resultReturnType, resultErrorType, rejectingFunctions),
                indent + "    ", resultReturnType));
            sb.AppendLine($"{indent}}}");
            sb.AppendLine();
            sb.Append(ExpressionEmitter.ResetLineMapping(indent));
            sb.AppendLine($"{indent}{innerReturnType} __result = __Inner();");
            if (decl.Rejects is not null)
            {
                // Reject path drops intents entirely — atomic outbox commit
                // depends on intents only being observable when the function
                // succeeds.
                var t = CommonEmitter.ResolveType(decl.ReturnType, context);
                var e = resultErrorType;
                sb.AppendLine($"{indent}return __result.IsOk");
                sb.AppendLine($"{indent}    ? {EmittedTypeNames.Result}.Ok<{EmittedTypeNames.DomainOutcome}<{t}>, {e}>(new {EmittedTypeNames.DomainOutcome}<{t}>(__result.Value, __intents))");
                sb.AppendLine($"{indent}    : {EmittedTypeNames.Result}.Error<{EmittedTypeNames.DomainOutcome}<{t}>, {e}>(__result.Error);");
            }
            else
            {
                var t = CommonEmitter.ResolveType(decl.ReturnType, context);
                sb.AppendLine($"{indent}return new {EmittedTypeNames.DomainOutcome}<{t}>(__result, __intents);");
            }
        }
        else
        {
            sb.Append(LandingCatch(
                ExpressionEmitter.EmitBlock(decl.Body!, indent, resultReturnType, resultErrorType, rejectingFunctions),
                indent, resultReturnType));
        }
        ExpressionEmitter.SetCallerChannels(null, isUnion: false);

        // #344: seal the body so the method's closing brace and any following
        // member don't inherit the last statement's .trulic mapping.
        sb.Append(ExpressionEmitter.ResetLineMapping(indent));
    }

    /// <summary>
    /// Whether the emitted signature carries <c>this</c> on its first parameter.
    /// Supply <paramref name="context"/> when deciding receiver membership:
    /// a rejected same-named trait remains bound as a trait for stable output.
    /// <c>ExtensionReceiverCorrespondenceTests</c> checks agreement with emission.
    /// <para>
    /// Context-free under-reporting is safe only for UFCS lowering, where a
    /// static call can still invoke an extension method. It is not safe for
    /// rejecting receiver members; see <see cref="UfcsRewriter.MembersResolvingOn"/>
    /// and <c>probes/1002-transition-self-shadowed-trait</c>.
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
