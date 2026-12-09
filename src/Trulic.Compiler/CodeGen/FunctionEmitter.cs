using System;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

public static class FunctionEmitter
{
    public static string Emit(FunctionDecl decl,
        IReadOnlyDictionary<string, string>? rejectingFunctions = null,
        IReadOnlyDictionary<string, string>? inferredEmits = null,
        EmitContext? context = null,
        string? moduleName = null,
        string? sourceFile = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities = null,
        IReadOnlyDictionary<string, string>? docCrefs = null) =>
        Emit(decl, rejectingFunctions, inferredEmits, context, moduleName, sourceFile, calleeCapabilities, docCrefs,
            new CodeGenSession());

    internal static string Emit(FunctionDecl decl,
        IReadOnlyDictionary<string, string>? rejectingFunctions,
        IReadOnlyDictionary<string, string>? inferredEmits,
        EmitContext? context,
        string? moduleName,
        string? sourceFile,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities,
        IReadOnlyDictionary<string, string>? docCrefs,
        CodeGenSession session)
    {
        var sb = new StringBuilder();
        var returnType = BuildReturnType(session, decl, inferredEmits, context, out var emitsType);
        var paramStr = string.Join(", ", BuildParameterList(session, decl, context));

        var capabilityDocs = decl.Kind == FunctionKind.Contextual
            ? decl.Capabilities
            : Array.Empty<string>();
        sb.Append(CommonEmitter.EmitFunctionXmlDoc(
            decl.Doc, indent: "    ", capabilities: capabilityDocs, crefs: docCrefs));

        var entryChecked = session.Expressions.EntryCheckedParams(decl.Params);
        var bodyName = entryChecked.Count > 0 ? ExpressionEmitSession.EntryBodyName(decl.Name) : decl.Name;
        var bodyParamStr = entryChecked.Count > 0
            ? string.Join(", ", BuildParameterList(session, decl, context, receiver: false))
            : paramStr;
        if (entryChecked.Count > 0)
        {
            sb.AppendLine($"    {decl.Visibility.CSharpAccessibility()} static {returnType} {decl.Name}({paramStr})");
            sb.AppendLine("    {");
            EmitEntryCheck(session, sb, decl, entryChecked, emitsType is not null, context, "        ");
            var args = FunctionArguments(decl).Select(argument => argument.Kind == FunctionArgumentKind.Parameter
                ? CommonEmitter.EscapeCSharpIdentifier(decl.Params[argument.Index].Name)
                : CommonEmitter.CapabilityReference(decl.Capabilities[argument.Index]));
            sb.AppendLine($"        return {bodyName}({string.Join(", ", args)});");
            sb.AppendLine("    }");
            sb.AppendLine();
        }

        if (decl.Kind == FunctionKind.Extern)
        {
            var access = entryChecked.Count > 0 ? "internal" : decl.Visibility.CSharpAccessibility();
            var implReturnType = session.Common.ResolveType(decl.ReturnType, context);
            var implName = ImplName(decl);
            sb.AppendLine($"    private static partial {implReturnType} {implName}({paramStr});");
            sb.AppendLine();
            sb.AppendLine($"    {access} static {returnType} {bodyName}({bodyParamStr})");
            sb.AppendLine("    {");
            session.Expressions.SetRejectsSourceName(ExternContracts.GetEffectiveRejects(decl)?.Name);
            session.Expressions.SetCallerChannels(ChannelsOf(session, decl), isUnion: false);
            session.Expressions.SetOwnEmits(inferredEmits);
            session.Expressions.SetIntentsBagInScope(true);
            try { EmitExternWrapperBody(session, sb, decl, implName, implReturnType, "        ", context, moduleName, rejectingFunctions); }
            finally
            {
                session.Expressions.SetRejectsSourceName(null);
                session.Expressions.SetCallerChannels(null, isUnion: false);
                session.Expressions.SetOwnEmits(null);
                session.Expressions.SetIntentsBagInScope(false);
            }
            sb.AppendLine("    }");
            return sb.ToString();
        }

        sb.AppendLine(entryChecked.Count > 0
            ? $"    internal static {returnType} {bodyName}({bodyParamStr})"
            : $"    {decl.Visibility.CSharpAccessibility()} static {returnType} {decl.Name}({paramStr})");
        sb.AppendLine("    {");

        session.Branches.BeginFunction();
        session.Expressions.SetCapabilityContext(
            calleeCapabilities,
            decl.Kind == FunctionKind.Contextual ? decl.Capabilities : null);
        session.Expressions.SetOwnEmits(inferredEmits);
        session.Expressions.SetIntentsBagInScope(emitsType is not null);
        try
        {
            EmitFunctionBody(session, sb, decl, "        ", rejectingFunctions, emitsType, context, sourceFile,
                returnType, TargetFqn(decl, moduleName));
        }
        finally
        {
            session.Branches.EndFunction(TargetFqn(decl, moduleName));
            session.Expressions.SetCapabilityContext(null, null);
            session.Expressions.SetOwnEmits(null);
            session.Expressions.SetIntentsBagInScope(false);
        }

        sb.AppendLine("    }");
        return sb.ToString();
    }

    private static List<string> BuildParameterList(CodeGenSession session, FunctionDecl decl, EmitContext? context, bool receiver = true)
    {
        var parameters = new List<string>();
        var emitsThis = receiver && EmitsAsExtensionMethod(session, decl, context);
        var isFirstParam = true;
        foreach (var argument in FunctionArguments(decl))
        {
            if (argument.Kind == FunctionArgumentKind.Capability)
            {
                parameters.Add(CommonEmitter.CapabilityParameter(decl.Capabilities[argument.Index]));
                continue;
            }
            var p = decl.Params[argument.Index];
            var paramType = session.Common.ResolveType(p.Type, context);
            var thisPrefix = isFirstParam && emitsThis ? "this " : "";
            var tagAttrs = session.Common.EmitParameterTagAttributes(p.Tags, context?.TagDecls);
            parameters.Add($"{tagAttrs}{thisPrefix}{paramType} {CommonEmitter.EscapeCSharpIdentifier(p.Name)}");
            isFirstParam = false;
        }

        return parameters;
    }

    internal enum FunctionArgumentKind { Parameter, Capability }

    internal static IEnumerable<(FunctionArgumentKind Kind, int Index)> FunctionArguments(FunctionDecl decl)
    {
        for (var i = 0; i < decl.Params.Count; i++)
            yield return (FunctionArgumentKind.Parameter, i);
        if (decl.Kind == FunctionKind.Contextual)
            for (var i = 0; i < decl.Capabilities.Count; i++)
                yield return (FunctionArgumentKind.Capability, i);
    }

    internal static bool EmitsParameterlessMethod(FunctionDecl decl) => !FunctionArguments(decl).Any();

    private static string BuildReturnType(
        CodeGenSession session,
        FunctionDecl decl,
        IReadOnlyDictionary<string, string>? inferredEmits,
        EmitContext? context,
        out string? emitsType)
    {
        emitsType = inferredEmits is not null && inferredEmits.TryGetValue(decl.Name, out var et) ? et : null;
        return ReturnTypeOf(session, decl, emitsType is not null, context);
    }

    internal static string ReturnTypeOf(
        CodeGenSession session,
        FunctionDecl decl, bool emits, EmitContext? context,
        VariantDomainIndex? index = null, string? moduleName = null)
    {
        var t = session.Common.ResolveType(ExternContracts.GetSuccessType(decl), context);
        if (emits)
            t = $"{EmittedTypeNames.DomainOutcome}<{t}>";
        if (ErrorTypeOf(session, decl, context, index, moduleName) is { } rejectsCs)
            t = $"{EmittedTypeNames.Result}<{t}, {rejectsCs}>";
        return t;
    }

    internal static string? ErrorTypeOf(
        CodeGenSession session,
        FunctionDecl decl, EmitContext? context, VariantDomainIndex? index = null, string? moduleName = null)
    {
        if (ExternContracts.GetEffectiveRejects(decl) is not { } rejectsType)
            return null;
        if (decl.Kind == FunctionKind.Extern && !ExternContracts.TryGetExternResultErrorType(decl, out _))
            return EmittedTypeNames.ExternFault;
        if (ChannelsOf(session, decl, index) is { } channels)
        {
            if (channels.Groups.Count == 1)
                return session.Expressions.GroupTypeName(channels.Groups[0], context);
            var module = moduleName ?? session.Expressions.EmittingModuleName;
            return module is null
                ? RejectionUnionName(decl)
                : $"{session.Expressions.FunctionsClassSpelling(module)}.{RejectionUnionName(decl)}";
        }
        return session.Common.ResolveType(rejectsType, context);
    }

    internal static string RejectionUnionName(FunctionDecl decl) => decl.Name + "Rejection";

    private static string ImplName(FunctionDecl decl) => decl.Name + "__Impl";

    internal static IEnumerable<string> EmittedMemberNames(FunctionDecl decl)
    {
        yield return decl.Name;
        yield return ExpressionEmitSession.EntryBodyName(decl.Name);
        if (decl.Kind == FunctionKind.Extern)
            yield return ImplName(decl);
        yield return RejectionUnionName(decl);
    }

    internal static ChannelSet? ChannelsOf(CodeGenSession session, FunctionDecl decl, VariantDomainIndex? index = null)
    {
        if ((index ?? session.Expressions.EmittingDomains) is not { } scope)
            return null;
        var channels = RejectionChannels.Of(decl, scope);
        return channels is { HasProblem: false, Groups.Count: > 0 } ? channels : null;
    }

    private static void EmitEntryCheck(
        CodeGenSession session,
        StringBuilder sb,
        FunctionDecl decl,
        IReadOnlyList<(ParamDecl Param, Analysis.BoundType Type)> entryChecked,
        bool emits,
        EmitContext? context,
        string indent)
    {
        string Walks(string at) => string.Concat(entryChecked.Select(entry => session.Expressions.EntryWalk(
            entry.Type, CommonEmitter.EscapeCSharpIdentifier(entry.Param.Name), at)));

        var channels = decl.Rejects is null ? null : ChannelsOf(session, decl);
        var errorType = decl.Rejects is null ? null : ErrorTypeOf(session, decl, context);
        var accepted = channels is null
            ? []
            : channels.Kinds.Select(session.Expressions.KindPatternType).Distinct(StringComparer.Ordinal).ToList();
        if (accepted.Count == 0 || errorType is null)
        {
            sb.Append(Walks(indent));
            return;
        }

        var okType = session.Common.ResolveType(ExternContracts.GetSuccessType(decl), context);
        if (emits)
            okType = $"{EmittedTypeNames.DomainOutcome}<{okType}>";
        var kind = channels is { Groups.Count: > 1 }
            ? $"{errorType}.From(__kind)"
            : $"({errorType})__kind";
        sb.AppendLine($"{indent}try");
        sb.AppendLine($"{indent}{{");
        sb.Append(Walks(indent + "    "));
        sb.AppendLine($"{indent}}}");
        EmitCatch(EmittedTypeNames.RecordValidationException);
        if (entryChecked.Any(entry => session.Expressions.CarriesAliasChecks(entry.Type)))
            EmitCatch(EmittedTypeNames.AliasValidationException);

        void EmitCatch(string exception)
        {
            sb.AppendLine($"{indent}catch ({exception} __entry) when (__entry.Rejection is {{ }} __kind && (__kind is {string.Join(" or ", accepted)}))");
            sb.AppendLine($"{indent}{{");
            sb.AppendLine($"{indent}    return {EmittedTypeNames.Result}.Error<{okType}, {errorType}>({kind});");
            sb.AppendLine($"{indent}}}");
        }
    }

    private static void EmitExternWrapperBody(
        CodeGenSession session,
        StringBuilder sb,
        FunctionDecl decl,
        string implName,
        string implReturnType,
        string indent,
        EmitContext? context,
        string? moduleName,
        IReadOnlyDictionary<string, string>? rejectingFunctions)
    {
        var args = string.Join(", ", decl.Params.Select(p => CommonEmitter.EscapeCSharpIdentifier(p.Name)));
        var externName = CommonEmitter.EscapeStringLiteral(
            string.IsNullOrEmpty(moduleName) ? decl.Name : $"{moduleName}.{decl.Name}");
        var resultWalk = session.Expressions.TypeAnalysis?.BindType(decl.ReturnType) is { } resultType
            ? session.Expressions.EntryWalk(resultType, "__result", indent + "    ")
            : string.Empty;

        if (ExternContracts.TryGetExternResultErrorType(decl, out var errorType))
        {
            var successType = session.Common.ResolveType(ExternContracts.GetSuccessType(decl), context);
            var resolvedErrorType = session.Common.ResolveType(errorType, context);
            foreach (var check in decl.Checks)
            {
                var condition = session.Expressions.EmitCheckCondition(check.Condition);
                sb.AppendLine($"{indent}if (!({condition}))");
                sb.AppendLine($"{indent}{{");
                sb.AppendLine($"{indent}    {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainIntent}> __intents = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainIntent}>();");
                var counter = 0;
                sb.Append(session.Expressions.EmitStatement(new RejectStatement(check.RejectsExpr, check.Location),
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
                sb.AppendLine($"{indent}    {implReturnType} __result = {implName}({args});");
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

        sb.AppendLine($"{indent}try");
        sb.AppendLine($"{indent}{{");
        if (resultWalk.Length == 0)
        {
            sb.AppendLine($"{indent}    return {EmittedTypeNames.Result}.Ok<{implReturnType}, {EmittedTypeNames.ExternFault}>({implName}({args}));");
        }
        else
        {
            sb.AppendLine($"{indent}    {implReturnType} __result = {implName}({args});");
            sb.Append(resultWalk);
            sb.AppendLine($"{indent}    return {EmittedTypeNames.Result}.Ok<{implReturnType}, {EmittedTypeNames.ExternFault}>(__result);");
        }
        sb.AppendLine($"{indent}}}");
        sb.AppendLine($"{indent}catch ({EmittedFrameworkTypeNames.Exception} __ex)");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}    return {EmittedTypeNames.Result}.Error<{implReturnType}, {EmittedTypeNames.ExternFault}>({EmittedTypeNames.ExternFault}.Unexpected(\"{externName}\", __ex.GetType().FullName ?? __ex.GetType().Name, __ex.Message));");
        sb.AppendLine($"{indent}}}");
    }

    private static string TargetFqn(FunctionDecl decl, string? moduleName) =>
        string.IsNullOrEmpty(moduleName) ? decl.Name : $"{moduleName}.{decl.Name}";

    private static void EmitFunctionBody(CodeGenSession session, StringBuilder sb, FunctionDecl decl,
        string indent, IReadOnlyDictionary<string, string>? rejectingFunctions,
        string? emitsType, EmitContext? context, string? sourceFile,
        string returnType, string targetFqn)
    {
        var trackBranches = decl.Body is not null && !session.IsProductionEmit;
        session.Expressions.SetBranchTrackingEnabled(trackBranches);
        if (trackBranches && !session.Expressions.BranchIdSessionActive)
            session.Expressions.ResetBranchCounter();
        var trackBindings = trackBranches && decl.VerifyBlocks.Count > 0;
        session.Expressions.SetBindingTrackingEnabled(trackBindings);
        if (trackBindings) session.Expressions.ResetBindingCounter();
        session.Expressions.SetSourceFile(sourceFile);

        var successType = ExternContracts.GetSuccessType(decl);
        session.Expressions.SetSuccessReturnType(successType);
        session.Expressions.SetRejectsSourceName(decl.Rejects?.Name);

        try
        {
            if (decl.Rejects is null && decl.Checks.Count > 0)
            {
                var target = CommonEmitter.EscapeStringLiteral(targetFqn);
                sb.AppendLine($"{indent}object? __checkSubject = {EmittedTypeNames.VerificationContext}.EnterThrowingCheck(\"{target}\");");
            }
            if (trackBranches)
            {
                var exitOpen = EmitCallRecordFrameOpen(session, sb, decl, indent, context, returnType, targetFqn, emitsType is not null);
                session.Expressions.SetStatementLineRecording(true);
                try
                {
                    EmitFunctionBodyCore(session, sb, decl, indent + "    ", rejectingFunctions, emitsType, context, exitOpen);
                }
                finally
                {
                    session.Expressions.SetStatementLineRecording(false);
                }
                EmitCallRecordFrameClose(sb, indent);
            }
            else
            {
                EmitFunctionBodyCore(session, sb, decl, indent, rejectingFunctions, emitsType, context, exitOpen: null);
            }
        }
        finally
        {
            session.Expressions.SetBranchTrackingEnabled(false);
            session.Expressions.SetBindingTrackingEnabled(false);
            session.Expressions.SetSourceFile(null);
            session.Expressions.SetSuccessReturnType(null);
            session.Expressions.SetRejectsSourceName(null);
        }
    }

    private static void EmitParameterBindings(CodeGenSession session, StringBuilder sb, FunctionDecl decl, string indent, EmitContext? context)
    {
        foreach (var p in decl.Params)
        {
            var csharpName = CommonEmitter.EscapeCSharpIdentifier(p.Name);
            var pii = p.Tags.Any(t => string.Equals(t.Name, "PII", StringComparison.Ordinal));
            sb.Append(session.Expressions.EmitBindingRecord(
                csharpName, session.Common.ResolveType(p.Type, context), p.Name, pii, indent));
        }
    }

    private static string EmitCallRecordFrameOpen(
        CodeGenSession session, StringBuilder sb, FunctionDecl decl, string indent, EmitContext? context,
        string returnType, string targetFqn, bool emits)
    {
        const string vc = EmittedTypeNames.VerificationContext;
        sb.Append(session.Expressions.ResetLineMapping(indent));
        EmitParameterNormalization(sb, decl, indent);
        var arguments = decl.Params.Count == 0
            ? "global::System.Array.Empty<object?>()"
            : $"new object?[] {{ {string.Join(", ", decl.Params.Select(p => CommonEmitter.EscapeCSharpIdentifier(p.Name)))} }}";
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
        if (ErrorTypeOf(session, decl, context) is { } error)
        {
            var ok = session.Common.ResolveType(ExternContracts.GetSuccessType(decl), context);
            if (emits)
                ok = $"{EmittedTypeNames.DomainOutcome}<{ok}>";
            return $"{vc}.Exited<{ok}, {error}>(__call, __stage, __line, ";
        }
        return $"{vc}.Exited<{returnType}>(__call, __stage, __line, ";
    }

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

    private static void EmitParameterNormalization(StringBuilder sb, FunctionDecl decl, string indent)
    {
        sb.Append(CommonEmitter.EmitInstantParameterNormalization(decl.Params, indent));
        if (decl.Kind == FunctionKind.Contextual)
            sb.Append(CommonEmitter.EmitCapabilityInstantNormalization(decl.Capabilities, indent));
    }

    private static void EmitFunctionBodyCore(CodeGenSession session, StringBuilder sb, FunctionDecl decl,
        string indent, IReadOnlyDictionary<string, string>? rejectingFunctions,
        string? emitsType, EmitContext? context, string? exitOpen)
    {
        var recordsCall = exitOpen is not null;
        // A return that leaves the function itself, through the record call.
        string Leave(string value) => exitOpen is null ? value : $"{exitOpen}{value})";

        sb.Append(session.Expressions.ResetLineMapping(indent));
        // A frame that records the call has normalized the parameters already.
        if (!recordsCall)
            EmitParameterNormalization(sb, decl, indent);
        EmitParameterBindings(session, sb, decl, indent, context);

        if (emitsType is not null)
        {
            sb.AppendLine($"{indent}{EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainIntent}> __intents = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainIntent}>();");
        }

        string? resultReturnType = null;
        string? resultErrorType = null;
        var channels = decl.Rejects is null ? null : ChannelsOf(session, decl);
        if (decl.Rejects is not null)
        {
            resultReturnType = session.Common.ResolveType(decl.ReturnType, context);
            resultErrorType = ErrorTypeOf(session, decl, context);
        }
        var isUnion = channels is { Groups.Count: > 1 };
        session.Expressions.SetCallerChannels(channels, isUnion);
        string LandingCatch(string body, string bodyIndent, string? okType, bool leaves)
        {
            if (!session.Expressions.TakeLandingEmitted() || okType is null || resultErrorType is null)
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

        var guardReturnType = resultReturnType is not null && emitsType is not null
            ? $"{EmittedTypeNames.DomainOutcome}<{resultReturnType}>"
            : resultReturnType;
        session.Expressions.SetStatementLineRecording(false);
        var guards = new StringBuilder();
        var guardCounter = 0;
        for (var clause = 0; clause < decl.Checks.Count; clause++)
        {
            var check = decl.Checks[clause];
            if (recordsCall && clause > 0)
                guards.AppendLine($"{indent}__stage = {clause};");
            var condition = session.Expressions.EmitCheckCondition(check.Condition);
            guards.AppendLine($"{indent}if (!({condition}))");
            guards.AppendLine($"{indent}{{");
            if (resultReturnType is null)
            {
                // No rejects clause: the check throws the rejection it names.
                guards.AppendLine($"{indent}    {session.Expressions.EmitUnclosedCheckRejection(check.RejectsExpr)};");
            }
            else
            {
                session.Expressions.SetReturnExit(exitOpen);
                try
                {
                    guards.Append(session.Expressions.EmitStatement(new RejectStatement(check.RejectsExpr, check.Location),
                        indent + "    ", guardReturnType, resultErrorType, rejectingFunctions, ref guardCounter, mapSource: false));
                }
                finally { session.Expressions.SetReturnExit(null); }
            }
            guards.AppendLine($"{indent}}}");
        }
        if (recordsCall && decl.Checks.Count > 0)
            guards.AppendLine($"{indent}__stage = {decl.Checks.Count};");
        sb.Append(LandingCatch(guards.ToString(), indent, guardReturnType, leaves: true));
        session.Expressions.SetStatementLineRecording(recordsCall);

        if (emitsType is not null)
        {
            var innerReturnType = resultReturnType ?? session.Common.ResolveType(decl.ReturnType, context);
            if (decl.Rejects is not null)
                innerReturnType = $"{EmittedTypeNames.Result}<{innerReturnType}, {resultErrorType}>";

            sb.Append(session.Expressions.ResetLineMapping(indent));
            sb.AppendLine($"{indent}{innerReturnType} __Inner()");
            sb.AppendLine($"{indent}{{");
            // The body's returns leave `__Inner`, not the function.
            sb.Append(LandingCatch(
                session.Expressions.EmitBlock(decl.Body!, indent + "    ", resultReturnType, resultErrorType, rejectingFunctions, firstTemp: guardCounter),
                indent + "    ", resultReturnType, leaves: false));
            sb.AppendLine($"{indent}}}");
            sb.AppendLine();
            sb.Append(session.Expressions.ResetLineMapping(indent));
            sb.AppendLine($"{indent}{innerReturnType} __result = __Inner();");
            if (decl.Rejects is not null)
            {
                var t = session.Common.ResolveType(decl.ReturnType, context);
                var e = resultErrorType;
                sb.AppendLine($"{indent}return {Leave($"__result.IsOk\n{indent}    ? {EmittedTypeNames.Result}.Ok<{EmittedTypeNames.DomainOutcome}<{t}>, {e}>(new {EmittedTypeNames.DomainOutcome}<{t}>(__result.Value, __intents))\n{indent}    : {EmittedTypeNames.Result}.Error<{EmittedTypeNames.DomainOutcome}<{t}>, {e}>(__result.Error)")};");
            }
            else
            {
                var t = session.Common.ResolveType(decl.ReturnType, context);
                sb.AppendLine($"{indent}return {Leave($"new {EmittedTypeNames.DomainOutcome}<{t}>(__result, __intents)")};");
            }
        }
        else
        {
            session.Expressions.SetReturnExit(exitOpen);
            string body;
            try
            {
                body = session.Expressions.EmitBlock(decl.Body!, indent, resultReturnType, resultErrorType, rejectingFunctions, firstTemp: guardCounter);
            }
            finally
            {
                session.Expressions.SetReturnExit(null);
            }
            sb.Append(LandingCatch(body, indent, resultReturnType, leaves: true));
        }
        session.Expressions.SetCallerChannels(null, isUnion: false);

        sb.Append(session.Expressions.ResetLineMapping(indent));
    }

    public static bool EmitsAsExtensionMethod(FunctionDecl decl, EmitContext? context = null) =>
        EmitsAsExtensionMethod(session: null, decl, context);

    private static bool EmitsAsExtensionMethod(CodeGenSession? session, FunctionDecl decl, EmitContext? context) =>
        decl.Kind != FunctionKind.Extern
        && decl.Params.Count > 0
        && IsEligibleForThisModifier((session?.Common ?? CommonEmitContext.Empty).ResolveType(decl.Params[0].Type, context));

    private static bool IsEligibleForThisModifier(string resolvedCSharpType) =>
        !CommonEmitter.IsHostScalarType(resolvedCSharpType);
}
