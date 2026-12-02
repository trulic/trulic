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
            sb.AppendLine($"    {decl.Visibility.CSharpAccessibility()} static {returnType} {decl.Name}({paramStr})");
            sb.AppendLine("    {");
            EmitEntryCheck(sb, decl, entryChecked, emitsType is not null, context, "        ");
            var args = FunctionArguments(decl).Select(argument => argument.Kind == FunctionArgumentKind.Parameter
                ? CommonEmitter.EscapeCSharpIdentifier(decl.Params[argument.Index].Name)
                : CommonEmitter.CapabilityReference(decl.Capabilities[argument.Index]));
            sb.AppendLine($"        return {bodyName}({string.Join(", ", args)});");
            sb.AppendLine("    }");
            sb.AppendLine();
        }

        // Extern functions emit a wrapper plus a renamed partial
        // implementation so no exception can escape the boundary.
        if (decl.Kind == FunctionKind.Extern)
        {
            var access = entryChecked.Count > 0 ? "internal" : decl.Visibility.CSharpAccessibility();
            var implReturnType = CommonEmitter.ResolveType(decl.ReturnType, context);
            var implName = ImplName(decl);
            sb.AppendLine($"    private static partial {implReturnType} {implName}({paramStr});");
            sb.AppendLine();
            sb.AppendLine($"    {access} static {returnType} {bodyName}({bodyParamStr})");
            sb.AppendLine("    {");
            ExpressionEmitter.SetRejectsSourceName(ExternContracts.GetEffectiveRejects(decl)?.Name);
            ExpressionEmitter.SetCallerChannels(ChannelsOf(decl), isUnion: false);
            ExpressionEmitter.SetOwnEmits(inferredEmits);
            ExpressionEmitter.SetIntentsBagInScope(true);
            try { EmitExternWrapperBody(sb, decl, implName, "        ", context, moduleName, rejectingFunctions); }
            finally
            {
                ExpressionEmitter.SetRejectsSourceName(null);
                ExpressionEmitter.SetCallerChannels(null, isUnion: false);
                ExpressionEmitter.SetOwnEmits(null);
                ExpressionEmitter.SetIntentsBagInScope(false);
            }
            sb.AppendLine("    }");
            return sb.ToString();
        }

        sb.AppendLine(entryChecked.Count > 0
            ? $"    internal static {returnType} {bodyName}({bodyParamStr})"
            : $"    {decl.Visibility.CSharpAccessibility()} static {returnType} {decl.Name}({paramStr})");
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
            EmitFunctionBody(sb, decl, "        ", rejectingFunctions, emitsType, context, sourceFile,
                returnType, TargetFqn(decl, moduleName));
        }
        finally
        {
            BranchTableCollector.EndFunction(TargetFqn(decl, moduleName));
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
        foreach (var argument in FunctionArguments(decl))
        {
            // Contextual functions get capability parameters as required,
            // non-nullable host-supplied arguments (ADR-0011); no default is injected.
            if (argument.Kind == FunctionArgumentKind.Capability)
            {
                parameters.Add(CommonEmitter.CapabilityParameter(decl.Capabilities[argument.Index]));
                continue;
            }
            var p = decl.Params[argument.Index];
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

        return parameters;
    }

    /// <summary>What one argument of the static method a function emits is.</summary>
    internal enum FunctionArgumentKind { Parameter, Capability }

    /// <summary>
    /// The arguments of the static method a function emits, in order: its
    /// parameters, then, for a contextual function, one per capability.
    /// <see cref="BuildParameterList"/> and the re-checking entry's call build
    /// their lists from it, and <see cref="EmitsParameterlessMethod"/> reads it.
    /// </summary>
    internal static IEnumerable<(FunctionArgumentKind Kind, int Index)> FunctionArguments(FunctionDecl decl)
    {
        for (var i = 0; i < decl.Params.Count; i++)
            yield return (FunctionArgumentKind.Parameter, i);
        if (decl.Kind == FunctionKind.Contextual)
            for (var i = 0; i < decl.Capabilities.Count; i++)
                yield return (FunctionArgumentKind.Capability, i);
    }

    /// <summary>Whether the static method a function emits takes no argument
    /// (<see cref="FunctionArguments"/>).</summary>
    internal static bool EmitsParameterlessMethod(FunctionDecl decl) => !FunctionArguments(decl).Any();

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

    /// <summary>The partial method an extern's host implementation fills.</summary>
    private static string ImplName(FunctionDecl decl) => decl.Name + "__Impl";

    /// <summary>
    /// The member names <paramref name="decl"/> may emit into its module's
    /// functions class: the function, the body its entry check calls, an
    /// extern's implementation and the union of a clause with several owners.
    /// Inside that class a type of the same bare name means the member.
    /// </summary>
    internal static IEnumerable<string> EmittedMemberNames(FunctionDecl decl)
    {
        yield return decl.Name;
        yield return ExpressionEmitter.EntryBodyName(decl.Name);
        if (decl.Kind == FunctionKind.Extern)
            yield return ImplName(decl);
        yield return RejectionUnionName(decl);
    }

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
        string? moduleName,
        IReadOnlyDictionary<string, string>? rejectingFunctions)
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
                var condition = ExpressionEmitter.EmitCheckCondition(check.Condition);
                sb.AppendLine($"{indent}if (!({condition}))");
                sb.AppendLine($"{indent}{{");
                sb.AppendLine($"{indent}    {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainIntent}> __intents = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainIntent}>();");
                var counter = 0;
                sb.Append(ExpressionEmitter.EmitStatement(new RejectStatement(check.RejectsExpr, check.Location),
                    indent + "    ", successType, resolvedErrorType, rejectingFunctions, ref counter, mapSource: false));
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

    /// <summary>The key a function's verify rows, branch table and body-entry
    /// record name it by: <c>Module.Function</c>.</summary>
    private static string TargetFqn(FunctionDecl decl, string? moduleName) =>
        string.IsNullOrEmpty(moduleName) ? decl.Name : $"{moduleName}.{decl.Name}";

    private static void EmitFunctionBody(StringBuilder sb, FunctionDecl decl,
        string indent, IReadOnlyDictionary<string, string>? rejectingFunctions,
        string? emitsType, EmitContext? context, string? sourceFile,
        string returnType, string targetFqn)
    {
        // #42 branch instrumentation, and the body-entry record (#1281):
        // enabled for every function with a body, since a verify row credits
        // every outcome its path takes in every function it runs, whether the
        // function declares rows of its own or not (#1278 D). Outside a
        // verification run the frame checks `VerificationContext.IsActive` once
        // and records nothing. Inside a project emission
        // (CodeGenPipeline.EmitProject) the id counter runs continuously so
        // ids are unique project-wide — required for coverage attribution when
        // instrumented functions call each other. Outside a session (direct
        // emission, tests) ids stay stable 0-based per function.
        var trackBranches = decl.Body is not null;
        ExpressionEmitter.SetBranchTrackingEnabled(trackBranches);
        if (trackBranches && !ExpressionEmitter.BranchIdSessionActive)
            ExpressionEmitter.ResetBranchCounter();
        // #344: binding instrumentation stays on the functions under
        // verification (those with verify blocks), so a failed entry of
        // theirs can be re-run to capture values.
        var trackBindings = trackBranches && decl.VerifyBlocks.Count > 0;
        ExpressionEmitter.SetBindingTrackingEnabled(trackBindings);
        if (trackBindings) ExpressionEmitter.ResetBindingCounter();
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
            if (decl.Rejects is null && decl.Checks.Count > 0)
            {
                var target = CommonEmitter.EscapeStringLiteral(targetFqn);
                sb.AppendLine($"{indent}object? __checkSubject = {EmittedTypeNames.VerificationContext}.EnterThrowingCheck(\"{target}\");");
            }
            if (trackBranches)
            {
                var exitOpen = EmitCallRecordFrameOpen(sb, decl, indent, context, returnType, targetFqn, emitsType is not null);
                ExpressionEmitter.SetStatementLineRecording(true);
                try
                {
                    EmitFunctionBodyCore(sb, decl, indent + "    ", rejectingFunctions, emitsType, context, exitOpen);
                }
                finally
                {
                    ExpressionEmitter.SetStatementLineRecording(false);
                }
                EmitCallRecordFrameClose(sb, indent);
            }
            else
            {
                EmitFunctionBodyCore(sb, decl, indent, rejectingFunctions, emitsType, context, exitOpen: null);
            }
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

    /// <summary>
    /// Opens the frame that writes a function's body-entry record (#1281):
    /// the call's arguments when it begins, and the value, rejection or
    /// exception it leaves with, with how far it got. The body runs inside
    /// the frame's <c>try</c>, in the function's own method, and each
    /// <c>return</c> that leaves the function passes its value through
    /// <c>VerificationContext.Exited</c>, whose operand the result is the
    /// opening of: a function that rejects (<see cref="ErrorTypeOf"/>)
    /// returns a <c>Result</c>, whose error is the rejection. So a stack
    /// trace shows one frame per function, under its own name, at its
    /// <c>.trulic</c> line. <see cref="EmitCallRecordFrameClose"/> closes the
    /// frame with an exception filter that records a throw without catching
    /// it. <c>__stage</c> is the <c>check</c> clause the call is at, or the
    /// clause count once the body began, and <c>__line</c> the source line of
    /// the last body statement it began. A contextual function's call also
    /// passes its capabilities, by name.
    /// </summary>
    private static string EmitCallRecordFrameOpen(
        StringBuilder sb, FunctionDecl decl, string indent, EmitContext? context,
        string returnType, string targetFqn, bool emits)
    {
        const string vc = EmittedTypeNames.VerificationContext;
        sb.Append(ExpressionEmitter.ResetLineMapping(indent));
        EmitParameterNormalization(sb, decl, indent);
        var arguments = decl.Params.Count == 0
            ? "global::System.Array.Empty<object?>()"
            : $"new object?[] {{ {string.Join(", ", decl.Params.Select(p => CommonEmitter.EscapeCSharpIdentifier(p.Name)))} }}";
        // A contextual call's capabilities are inputs too (ADR-0011): the
        // record names each with the value the call runs with, so the call
        // can be replayed from it.
        var capabilities = decl.Kind == FunctionKind.Contextual && decl.Capabilities.Count > 0
            ? $", new string[] {{ {string.Join(", ", decl.Capabilities.Select(c => $"\"{CommonEmitter.EscapeStringLiteral(c)}\""))} }}"
              + $", new object?[] {{ {string.Join(", ", decl.Capabilities.Select(CommonEmitter.CapabilityReference))} }}"
            : "";
        sb.AppendLine($"{indent}long __call = {vc}.IsActive ? {vc}.EnterCall(\"{CommonEmitter.EscapeStringLiteral(targetFqn)}\", {decl.Checks.Count}, {arguments}{capabilities}) : -1;");
        sb.AppendLine($"{indent}long __stage = 0;");
        sb.AppendLine($"{indent}long __line = 0;");
        sb.AppendLine($"{indent}try");
        sb.AppendLine($"{indent}{{");
        // Explicit type arguments (#1241): the value is target-typed by them.
        if (ErrorTypeOf(decl, context) is { } error)
        {
            var ok = CommonEmitter.ResolveType(ExternContracts.GetSuccessType(decl), context);
            if (emits)
                ok = $"{EmittedTypeNames.DomainOutcome}<{ok}>";
            return $"{vc}.Exited<{ok}, {error}>(__call, __stage, __line, ";
        }
        return $"{vc}.Exited<{returnType}>(__call, __stage, __line, ";
    }

    /// <summary>Closes the frame <see cref="EmitCallRecordFrameOpen"/>
    /// opened: the filter records the exception and returns false, so it
    /// passes on unchanged.</summary>
    private static void EmitCallRecordFrameClose(StringBuilder sb, string indent)
    {
        // The body sealed its line mapping (#line default) already.
        const string vc = EmittedTypeNames.VerificationContext;
        sb.AppendLine($"{indent}}}");
        sb.AppendLine($"{indent}catch ({EmittedFrameworkTypeNames.Exception} __thrown) when ({vc}.Threw(__call, __stage, __line, __thrown))");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}    throw;");
        sb.AppendLine($"{indent}}}");
    }

    /// <summary>
    /// The offset comes from the value, never from the machine (#724): a
    /// parameter is a generated ingress, so it is normalized before the body,
    /// before the binding records and before the body-entry record, which
    /// then hold the value the body actually reads.
    /// </summary>
    private static void EmitParameterNormalization(StringBuilder sb, FunctionDecl decl, string indent)
    {
        sb.Append(CommonEmitter.EmitInstantParameterNormalization(decl.Params, indent));
        if (decl.Kind == FunctionKind.Contextual)
            sb.Append(CommonEmitter.EmitCapabilityInstantNormalization(decl.Capabilities, indent));
    }

    /// <param name="exitOpen">The opening of the record call each
    /// <c>return</c> that leaves the function passes its value through
    /// (<see cref="EmitCallRecordFrameOpen"/>), or null when the function
    /// records no call.</param>
    private static void EmitFunctionBodyCore(StringBuilder sb, FunctionDecl decl,
        string indent, IReadOnlyDictionary<string, string>? rejectingFunctions,
        string? emitsType, EmitContext? context, string? exitOpen)
    {
        var recordsCall = exitOpen is not null;
        // A return that leaves the function itself, through the record call.
        string Leave(string value) => exitOpen is null ? value : $"{exitOpen}{value})";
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
        // A frame that records the call has normalized the parameters already.
        if (!recordsCall)
            EmitParameterNormalization(sb, decl, indent);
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
        // `leaves` is whether the wrapped code returns from the function
        // itself, rather than from the emits body's `__Inner`.
        string LandingCatch(string body, string bodyIndent, string? okType, bool leaves)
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
            var rejection = $"{EmittedTypeNames.Result}.Error<{okType}, {resultErrorType}>({kind})";
            wrapped.AppendLine($"{bodyIndent}    return {(leaves ? Leave(rejection) : rejection)};");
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
        // A landing in a check's condition rejects on the clause as one in
        // the body does (#751), so the guards get the body's catch too.
        ExpressionEmitter.SetStatementLineRecording(false);
        var guards = new StringBuilder();
        var guardCounter = 0;
        for (var clause = 0; clause < decl.Checks.Count; clause++)
        {
            var check = decl.Checks[clause];
            if (recordsCall && clause > 0)
                guards.AppendLine($"{indent}__stage = {clause};");
            var condition = ExpressionEmitter.EmitCheckCondition(check.Condition);
            guards.AppendLine($"{indent}if (!({condition}))");
            guards.AppendLine($"{indent}{{");
            if (resultReturnType is null)
            {
                // No rejects clause: the check throws the rejection it names.
                guards.AppendLine($"{indent}    {ExpressionEmitter.EmitUnclosedCheckRejection(check.RejectsExpr)};");
            }
            else
            {
                ExpressionEmitter.SetReturnExit(exitOpen);
                try
                {
                    guards.Append(ExpressionEmitter.EmitStatement(new RejectStatement(check.RejectsExpr, check.Location),
                        indent + "    ", guardReturnType, resultErrorType, rejectingFunctions, ref guardCounter, mapSource: false));
                }
                finally { ExpressionEmitter.SetReturnExit(null); }
            }
            guards.AppendLine($"{indent}}}");
        }
        if (recordsCall && decl.Checks.Count > 0)
            guards.AppendLine($"{indent}__stage = {decl.Checks.Count};");
        sb.Append(LandingCatch(guards.ToString(), indent, guardReturnType, leaves: true));
        ExpressionEmitter.SetStatementLineRecording(recordsCall);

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
            // The body's returns leave `__Inner`, not the function.
            sb.Append(LandingCatch(
                ExpressionEmitter.EmitBlock(decl.Body!, indent + "    ", resultReturnType, resultErrorType, rejectingFunctions, firstTemp: guardCounter),
                indent + "    ", resultReturnType, leaves: false));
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
                sb.AppendLine($"{indent}return {Leave($"__result.IsOk\n{indent}    ? {EmittedTypeNames.Result}.Ok<{EmittedTypeNames.DomainOutcome}<{t}>, {e}>(new {EmittedTypeNames.DomainOutcome}<{t}>(__result.Value, __intents))\n{indent}    : {EmittedTypeNames.Result}.Error<{EmittedTypeNames.DomainOutcome}<{t}>, {e}>(__result.Error)")};");
            }
            else
            {
                var t = CommonEmitter.ResolveType(decl.ReturnType, context);
                sb.AppendLine($"{indent}return {Leave($"new {EmittedTypeNames.DomainOutcome}<{t}>(__result, __intents)")};");
            }
        }
        else
        {
            // The body's returns leave the function: each passes through the
            // record call.
            ExpressionEmitter.SetReturnExit(exitOpen);
            string body;
            try
            {
                body = ExpressionEmitter.EmitBlock(decl.Body!, indent, resultReturnType, resultErrorType, rejectingFunctions, firstTemp: guardCounter);
            }
            finally
            {
                ExpressionEmitter.SetReturnExit(null);
            }
            sb.Append(LandingCatch(body, indent, resultReturnType, leaves: true));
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
