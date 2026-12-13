using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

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
        IReadOnlyDictionary<string, string>? docCrefs = null,
        ModuleDecl? module = null)
    {
        // The function lowers in the module that declares it, so a call, an error or an event it names resolves.
        var session = module is null ? CodeGenSession.ForDeclarations(null, [decl], moduleName) : CodeGenSession.ForModule(module);
        if (module is not null && session.Core?.Source is { } hir)
        {
            session.Expressions.SetTypes(hir.Analysis);
            session.Common.SetTypeAnalysis(hir.Analysis);
        }
        return Emit(session.Declared<BoundFunctionDecl>(decl.Name), rejectingFunctions, inferredEmits, context, moduleName,
            sourceFile, calleeCapabilities, docCrefs, session);
    }

    internal static string Emit(BoundFunctionDecl decl,
        IReadOnlyDictionary<string, string>? rejectingFunctions,
        IReadOnlyDictionary<string, string>? inferredEmits,
        EmitContext? context,
        string? moduleName,
        string? sourceFile,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities,
        IReadOnlyDictionary<string, string>? docCrefs,
        CodeGenSession session)
    {
        using var functionsClass = session.Expressions.InFunctionsClass();
        var writer = new IndentedCodeWriter(level: 1);
        var returnType = BuildReturnType(session, decl, inferredEmits, context, out var emitsType);
        var paramStr = string.Join(", ", BuildParameterList(session, decl, context));

        IReadOnlyList<string> capabilityDocs = decl.Kind == FunctionKind.Contextual
            ? decl.Capabilities
            : Array.Empty<string>();
        writer.WriteRendered(CommonEmitter.EmitFunctionXmlDocText(
            decl.Doc, indent: writer.CurrentIndent, capabilities: capabilityDocs, crefs: docCrefs));

        var entryChecked = session.Expressions.EntryCheckedParams(decl.Parameters);
        var bodyName = entryChecked.Count > 0 ? ExpressionEmitSession.EntryBodyName(decl.Name) : decl.Name;
        var bodyParamStr = entryChecked.Count > 0
            ? string.Join(", ", BuildParameterList(session, decl, context, receiver: false))
            : paramStr;
        if (entryChecked.Count > 0)
        {
            using (writer.Block($"{decl.Visibility.CSharpAccessibility()} static {returnType} {decl.Name}({paramStr})"))
            {
                EmitEntryCheck(session, writer, decl, entryChecked, emitsType is not null, context);
                var args = FunctionSurface.FunctionArguments(decl).Select(argument => argument.Kind == FunctionSurface.FunctionArgumentKind.Parameter
                    ? CSharpSpelling.EscapeCSharpIdentifier(decl.Parameters[argument.Index].Name)
                    : CSharpSpelling.CapabilityReference(decl.Capabilities[argument.Index]));
                writer.WriteLine($"return {bodyName}({string.Join(", ", args)});");
            }
            writer.WriteLine();
        }

        if (decl.Kind == FunctionKind.Extern)
        {
            var access = entryChecked.Count > 0 ? "internal" : decl.Visibility.CSharpAccessibility();
            var implReturnType = session.Common.ResolveType(decl.ReturnType, context);
            var implName = ImplName(decl.Name);
            writer.WriteLine($"private static partial {implReturnType} {implName}({paramStr});");
            writer.WriteLine();
            using (writer.Block($"{access} static {returnType} {bodyName}({bodyParamStr})"))
            {
                session.Expressions.SetRejectsSourceName(decl.EffectiveRejectsType?.Head);
                session.Expressions.SetCallerChannels(ChannelsOf(session, decl), isUnion: false);
                session.Expressions.SetIntentsBagInScope(true);
                try { EmitExternWrapperBody(session, writer, decl, CoreFunctionOf(session, decl), implName, implReturnType, context, moduleName, rejectingFunctions); }
                finally
                {
                    session.Expressions.SetRejectsSourceName(null);
                    session.Expressions.SetCallerChannels(null, isUnion: false);
                    session.Expressions.SetIntentsBagInScope(false);
                }
            }
            return writer.ToString();
        }

        var core = CoreFunctionOf(session, decl);
        using (writer.Block(entryChecked.Count > 0
            ? $"internal static {returnType} {bodyName}({bodyParamStr})"
            : $"{decl.Visibility.CSharpAccessibility()} static {returnType} {decl.Name}({paramStr})"))
        {
            session.Branches.BeginFunction();
            session.Expressions.SetIntentsBagInScope(emitsType is not null);
            try
            {
                EmitFunctionBody(session, CoreLocalNames.ForFunction(new CoreEmitContext(session.Core!, writer, context), core), decl, core,
                    rejectingFunctions, emitsType, context, sourceFile, returnType, TargetFqn(decl, moduleName));
            }
            finally
            {
                session.Branches.EndFunction(TargetFqn(decl, moduleName));
                session.Expressions.SetIntentsBagInScope(false);
            }
        }
        return writer.ToString();
    }

    /// <summary>The core IR of <paramref name="decl"/>, from the module the session emits.</summary>
    private static CoreFunction CoreFunctionOf(CodeGenSession session, BoundFunctionDecl decl) =>
        session.Core?.DeclarationsOf<CoreFunction>().FirstOrDefault(function => string.Equals(function.Name, decl.Name, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"function '{decl.Name}' has no core IR in the module being emitted");

    private static List<string> BuildParameterList(CodeGenSession session, BoundFunctionDecl decl, EmitContext? context, bool receiver = true)
    {
        var parameters = new List<string>();
        var emitsThis = receiver
            && FunctionSurface.EmitsAsExtensionMethod(decl, type => session.Common.ResolveType(type, context));
        var isFirstParam = true;
        foreach (var argument in FunctionSurface.FunctionArguments(decl))
        {
            if (argument.Kind == FunctionSurface.FunctionArgumentKind.Capability)
            {
                parameters.Add(CommonEmitter.CapabilityParameter(decl.Capabilities[argument.Index]));
                continue;
            }
            var p = decl.Parameters[argument.Index];
            var paramType = session.Common.ResolveType(p.Type, context);
            var thisPrefix = isFirstParam && emitsThis ? "this " : "";
            var tagAttrs = session.Common.EmitParameterTagAttributes(p.Tags, context?.TagDecls);
            parameters.Add($"{tagAttrs}{thisPrefix}{paramType} {CSharpSpelling.EscapeCSharpIdentifier(p.Name)}");
            isFirstParam = false;
        }

        return parameters;
    }

    private static string BuildReturnType(
        CodeGenSession session,
        BoundFunctionDecl decl,
        IReadOnlyDictionary<string, string>? inferredEmits,
        EmitContext? context,
        out string? emitsType)
    {
        emitsType = inferredEmits is not null && inferredEmits.TryGetValue(decl.Name, out var et) ? et : null;
        return ReturnTypeOf(session, decl, emitsType is not null, context);
    }

    internal static string ReturnTypeOf(
        CodeGenSession session,
        BoundFunctionDecl decl, bool emits, EmitContext? context,
        VariantDomainIndex? index = null, string? moduleName = null)
    {
        var t = session.Common.ResolveType(decl.SuccessType, context);
        if (emits)
            t = $"{EmittedTypeNames.DomainOutcome}<{t}>";
        if (ErrorTypeOf(session, decl, context, index, moduleName) is { } rejectsCs)
            t = $"{EmittedTypeNames.Result}<{t}, {rejectsCs}>";
        return t;
    }

    internal static string? ErrorTypeOf(
        CodeGenSession session,
        BoundFunctionDecl decl, EmitContext? context, VariantDomainIndex? index = null, string? moduleName = null)
    {
        if (decl.EffectiveRejectsType is not { } rejectsType)
            return null;
        if (decl.Kind == FunctionKind.Extern && !decl.WritesResult)
            return EmittedTypeNames.ExternFault;
        if (ChannelsOf(session, decl, index) is { } channels)
        {
            if (channels.Groups.Count == 1)
                return session.Expressions.GroupTypeName(channels.Groups[0], context);
            var module = moduleName ?? session.Expressions.EmittingModuleName;
            return module is null
                ? RejectionUnionName(decl.Name)
                : $"{session.Expressions.FunctionsClassSpelling(module)}.{RejectionUnionName(decl.Name)}";
        }
        return session.Common.ResolveType(rejectsType, context);
    }

    internal static string RejectionUnionName(string function) => function + "Rejection";

    private static string ImplName(string function) => function + "__Impl";

    internal static IEnumerable<string> EmittedMemberNames(BoundFunctionDecl decl)
    {
        yield return decl.Name;
        yield return ExpressionEmitSession.EntryBodyName(decl.Name);
        if (decl.Kind == FunctionKind.Extern)
            yield return ImplName(decl.Name);
        yield return RejectionUnionName(decl.Name);
    }

    internal static ChannelSet? ChannelsOf(CodeGenSession session, BoundFunctionDecl decl, VariantDomainIndex? index = null)
    {
        if ((index ?? session.Expressions.EmittingDomains) is not { } scope)
            return null;
        var channels = decl.ChannelsIn(scope);
        return channels is { HasProblem: false, Groups.Count: > 0 } ? channels : null;
    }

    private static void EmitEntryCheck(
        CodeGenSession session,
        IndentedCodeWriter writer,
        BoundFunctionDecl decl,
        IReadOnlyList<(BoundParameter Param, Analysis.BoundType Type)> entryChecked,
        bool emits,
        EmitContext? context)
    {
        void Walks() => writer.WriteRendered(string.Concat(entryChecked.Select(entry => session.Expressions.EntryWalk(
            entry.Type, CSharpSpelling.EscapeCSharpIdentifier(entry.Param.Name), writer.CurrentIndent))));

        var channels = decl.Rejects.IsEmpty ? null : ChannelsOf(session, decl);
        var errorType = decl.Rejects.IsEmpty ? null : ErrorTypeOf(session, decl, context);
        var accepted = channels is null
            ? []
            : channels.Kinds.Select(session.Expressions.KindPatternType).Distinct(StringComparer.Ordinal).ToList();
        if (accepted.Count == 0 || errorType is null)
        {
            Walks();
            return;
        }

        var okType = session.Common.ResolveType(decl.SuccessType, context);
        if (emits)
            okType = $"{EmittedTypeNames.DomainOutcome}<{okType}>";
        var kind = channels is { Groups.Count: > 1 }
            ? $"{errorType}.From(__kind)"
            : $"({errorType})__kind";
        using (writer.Block("try"))
            Walks();
        EmitCatch(EmittedTypeNames.RecordValidationException);
        if (entryChecked.Any(entry => session.Expressions.CarriesAliasChecks(entry.Type)))
            EmitCatch(EmittedTypeNames.AliasValidationException);

        void EmitCatch(string exception)
        {
            using (writer.Block($"catch ({exception} __entry) when (__entry.Rejection is {{ }} __kind && (__kind is {string.Join(" or ", accepted)}))"))
                writer.WriteLine($"return {EmittedTypeNames.Result}.Error<{okType}, {errorType}>({kind});");
        }
    }

    private static void EmitExternWrapperBody(
        CodeGenSession session,
        IndentedCodeWriter writer,
        BoundFunctionDecl decl,
        CoreFunction core,
        string implName,
        string implReturnType,
        EmitContext? context,
        string? moduleName,
        IReadOnlyDictionary<string, string>? rejectingFunctions)
    {
        var args = string.Join(", ", decl.Parameters.Select(p => CSharpSpelling.EscapeCSharpIdentifier(p.Name)));
        var externName = CSharpSpelling.EscapeStringLiteral(
            string.IsNullOrEmpty(moduleName) ? decl.Name : $"{moduleName}.{decl.Name}");
        var resultType = session.Expressions.TypeAnalysis is null ? null : decl.ReturnType.Type;

        void Returns(string resultWalkReturn, string directReturn)
        {
            using var body = writer.Block("try");
            var resultWalk = resultType is null ? string.Empty : session.Expressions.EntryWalk(resultType, "__result", writer.CurrentIndent);
            if (resultWalk.Length == 0)
            {
                writer.WriteLine($"return {directReturn};");
                return;
            }
            writer.WriteLine($"{implReturnType} __result = {implName}({args});");
            writer.WriteRendered(resultWalk);
            writer.WriteLine($"return {resultWalkReturn};");
        }

        if (decl.WritesResult && decl.EffectiveRejectsType is { } errorType)
        {
            var successType = session.Common.ResolveType(decl.SuccessType, context);
            var resolvedErrorType = session.Common.ResolveType(errorType, context);
            var body = CoreLocalNames.ForFunction(new CoreEmitContext(session.Core!, writer, context), core);
            using var inBody = session.Expressions.InBody(body);
            foreach (var check in core.Checks)
            {
                writer.WriteRenderedLine($"if (!({session.Expressions.CoreGuard(check.Condition, BranchSiteKind.Check)}))");
                using (writer.Block())
                {
                    writer.WriteLine($"{EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainIntent}> __intents = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainIntent}>();");
                    session.Expressions.WriteCoreCheckRejection(
                        writer, check.Rejects, new ExpressionEmitSession.StatementFrame(successType, resolvedErrorType, rejectingFunctions));
                }
            }
            Returns("__result", $"{implName}({args})");
            using (writer.Block($"catch ({EmittedFrameworkTypeNames.Exception} __ex)"))
                writer.WriteLine($"return {EmittedTypeNames.Result}.Error<{successType}, {resolvedErrorType}>({resolvedErrorType}.Unexpected(\"{externName}\", __ex.GetType().FullName ?? __ex.GetType().Name, __ex.Message));");
            return;
        }

        Returns(
            $"{EmittedTypeNames.Result}.Ok<{implReturnType}, {EmittedTypeNames.ExternFault}>(__result)",
            $"{EmittedTypeNames.Result}.Ok<{implReturnType}, {EmittedTypeNames.ExternFault}>({implName}({args}))");
        using (writer.Block($"catch ({EmittedFrameworkTypeNames.Exception} __ex)"))
            writer.WriteLine($"return {EmittedTypeNames.Result}.Error<{implReturnType}, {EmittedTypeNames.ExternFault}>({EmittedTypeNames.ExternFault}.Unexpected(\"{externName}\", __ex.GetType().FullName ?? __ex.GetType().Name, __ex.Message));");
    }

    private static string TargetFqn(BoundFunctionDecl decl, string? moduleName) =>
        string.IsNullOrEmpty(moduleName) ? decl.Name : $"{moduleName}.{decl.Name}";

    private static void EmitFunctionBody(CodeGenSession session, CoreEmitContext body, BoundFunctionDecl decl, CoreFunction core,
        IReadOnlyDictionary<string, string>? rejectingFunctions,
        string? emitsType, EmitContext? context, string? sourceFile,
        string returnType, string targetFqn)
    {
        var writer = body.Writer;
        var trackBranches = decl.Body is not null && !session.IsProductionEmit;
        session.Expressions.SetBranchTrackingEnabled(trackBranches);
        if (trackBranches && !session.Expressions.BranchIdSessionActive)
            session.Expressions.ResetBranchCounter();
        var trackBindings = trackBranches && decl.Verify.Length > 0;
        session.Expressions.SetBindingTrackingEnabled(trackBindings);
        if (trackBindings) session.Expressions.ResetBindingCounter();
        session.Expressions.SetSourceFile(sourceFile);

        session.Expressions.SetRejectsSourceName(decl.RejectsName);

        try
        {
            if (decl.Rejects.IsEmpty && decl.Checks.Length > 0)
            {
                var target = CSharpSpelling.EscapeStringLiteral(targetFqn);
                writer.WriteLine($"object? __checkSubject = {EmittedTypeNames.VerificationContext}.EnterThrowingCheck(\"{target}\");");
            }
            if (trackBranches)
            {
                const string vc = EmittedTypeNames.VerificationContext;
                var exitOpen = EmitCallRecordFrameOpen(session, writer, decl, context, returnType, targetFqn, emitsType is not null);
                using (writer.Block("try"))
                {
                    session.Expressions.SetStatementLineRecording(true);
                    try
                    {
                        EmitFunctionBodyCore(session, body, decl, core, rejectingFunctions, emitsType, context, exitOpen);
                    }
                    finally
                    {
                        session.Expressions.SetStatementLineRecording(false);
                    }
                }
                // The body sealed its line mapping (#line default) already.
                using (writer.Block($"catch ({EmittedFrameworkTypeNames.Exception} __thrown) when ({vc}.Threw(__call, __stage, __line, __thrown))"))
                    writer.WriteLine("throw;");
            }
            else
            {
                EmitFunctionBodyCore(session, body, decl, core, rejectingFunctions, emitsType, context, exitOpen: null);
            }
        }
        finally
        {
            session.Expressions.SetBranchTrackingEnabled(false);
            session.Expressions.SetBindingTrackingEnabled(false);
            session.Expressions.SetSourceFile(null);
            session.Expressions.SetRejectsSourceName(null);
        }
    }

    private static void EmitParameterBindings(CodeGenSession session, IndentedCodeWriter writer, BoundFunctionDecl decl, EmitContext? context)
    {
        foreach (var p in decl.Parameters)
        {
            var csharpName = CSharpSpelling.EscapeCSharpIdentifier(p.Name);
            var pii = p.Tags.Any(t => string.Equals(t.Name, "PII", StringComparison.Ordinal));
            writer.WriteRendered(session.Expressions.EmitBindingRecord(
                csharpName, session.Common.ResolveType(p.Type, context), p.Name, pii, writer.CurrentIndent));
        }
    }

    /// <summary>Writes the frame that records the call up to its <c>try</c>, and returns how a value leaves it.</summary>
    private static string EmitCallRecordFrameOpen(
        CodeGenSession session, IndentedCodeWriter writer, BoundFunctionDecl decl, EmitContext? context,
        string returnType, string targetFqn, bool emits)
    {
        const string vc = EmittedTypeNames.VerificationContext;
        writer.WriteRendered(session.Expressions.ResetLineMapping(writer.CurrentIndent));
        EmitParameterNormalization(writer, decl);
        var arguments = decl.Parameters.Length == 0
            ? "global::System.Array.Empty<object?>()"
            : $"new object?[] {{ {string.Join(", ", decl.Parameters.Select(p => CSharpSpelling.EscapeCSharpIdentifier(p.Name)))} }}";
        var capabilities = decl.Kind == FunctionKind.Contextual && decl.Capabilities.Length > 0
            ? $", new string[] {{ {string.Join(", ", decl.Capabilities.Select(c => $"\"{CSharpSpelling.EscapeStringLiteral(c)}\""))} }}"
              + $", new object?[] {{ {string.Join(", ", decl.Capabilities.Select(CSharpSpelling.CapabilityReference))} }}"
            : "";
        writer.WriteLine($"long __call = {vc}.IsActive ? {vc}.EnterCall(\"{CSharpSpelling.EscapeStringLiteral(targetFqn)}\", {decl.Checks.Length}, {arguments}{capabilities}) : -1;");
        writer.WriteLine("long __stage = 0;");
        writer.WriteLine("long __line = 0;");
        // Explicit type arguments (#1241): the value is target-typed by them.
        if (ErrorTypeOf(session, decl, context) is { } error)
        {
            var ok = session.Common.ResolveType(decl.SuccessType, context);
            if (emits)
                ok = $"{EmittedTypeNames.DomainOutcome}<{ok}>";
            return $"{vc}.Exited<{ok}, {error}>(__call, __stage, __line, ";
        }
        return $"{vc}.Exited<{returnType}>(__call, __stage, __line, ";
    }

    private static void EmitParameterNormalization(IndentedCodeWriter writer, BoundFunctionDecl decl)
    {
        writer.WriteRendered(CommonEmitter.EmitInstantParameterNormalization(decl.Parameters, writer.CurrentIndent));
        if (decl.Kind == FunctionKind.Contextual)
            writer.WriteRendered(CommonEmitter.EmitCapabilityInstantNormalization(decl.Capabilities, writer.CurrentIndent));
    }

    /// <summary>Writes the checks and the body of <paramref name="decl"/>. Each runs in a frame that turns a landing's
    /// rejection into the function's error result when its core IR says a landing in it rejects through the caller.</summary>
    private static void EmitFunctionBodyCore(CodeGenSession session, CoreEmitContext body, BoundFunctionDecl decl, CoreFunction core,
        IReadOnlyDictionary<string, string>? rejectingFunctions,
        string? emitsType, EmitContext? context, string? exitOpen)
    {
        var writer = body.Writer;
        var recordsCall = exitOpen is not null;
        // A return that leaves the function itself, through the record call.
        string Leave(string value) => exitOpen is null ? value : $"{exitOpen}{value})";

        writer.WriteRendered(session.Expressions.ResetLineMapping(writer.CurrentIndent));
        // A frame that records the call has normalized the parameters already.
        if (!recordsCall)
            EmitParameterNormalization(writer, decl);
        EmitParameterBindings(session, writer, decl, context);

        if (emitsType is not null)
            writer.WriteLine($"{EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainIntent}> __intents = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainIntent}>();");

        string? resultReturnType = null;
        string? resultErrorType = null;
        var channels = decl.Rejects.IsEmpty ? null : ChannelsOf(session, decl);
        if (!decl.Rejects.IsEmpty)
        {
            resultReturnType = session.Common.ResolveType(decl.ReturnType, context);
            resultErrorType = ErrorTypeOf(session, decl, context);
        }
        var isUnion = channels is { Groups.Count: > 1 };
        session.Expressions.SetCallerChannels(channels, isUnion);
        CoreEmitContext Framed(string? okType, bool leaves) =>
            okType is null || resultErrorType is null
                ? body
                : body.WithLandingFrame(new LandingFrame(okType, resultErrorType, isUnion, leaves ? Leave : null));

        var guardReturnType = resultReturnType is not null && emitsType is not null
            ? $"{EmittedTypeNames.DomainOutcome}<{resultReturnType}>"
            : resultReturnType;
        session.Expressions.SetStatementLineRecording(false);
        var guardFrame = new ExpressionEmitSession.StatementFrame(guardReturnType, resultErrorType, rejectingFunctions);
        Framed(guardReturnType, leaves: true).WriteLandingCatch(core.ChecksNeedLandingCatch, framed =>
        {
            using var inBody = session.Expressions.InBody(framed);
            for (var clause = 0; clause < core.Checks.Length; clause++)
            {
                var check = core.Checks[clause];
                if (recordsCall && clause > 0)
                    writer.WriteLine($"__stage = {clause};");
                writer.WriteRenderedLine($"if (!({session.Expressions.CoreGuard(check.Condition, BranchSiteKind.Check)}))");
                using (writer.Block())
                {
                    if (resultReturnType is null)
                    {
                        // No rejects clause: the check throws the rejection it names.
                        writer.WriteRenderedLine($"{session.Expressions.CoreUnclosedCheckRejection(check.Rejects)};");
                        continue;
                    }
                    session.Expressions.SetReturnExit(exitOpen);
                    try
                    {
                        session.Expressions.WriteCoreCheckRejection(writer, check.Rejects, guardFrame);
                    }
                    finally { session.Expressions.SetReturnExit(null); }
                }
            }
            if (recordsCall && decl.Checks.Length > 0)
                writer.WriteLine($"__stage = {decl.Checks.Length};");
        });
        session.Expressions.SetStatementLineRecording(recordsCall);
        var coreBody = core.Body ?? throw new InvalidOperationException($"function '{decl.Name}' has no core IR body");
        var bodyFrame = new ExpressionEmitSession.StatementFrame(
            resultReturnType, resultErrorType, rejectingFunctions, firstTemp: guardFrame.Temps);
        void WriteBody(CoreEmitContext framed) => session.Expressions.WriteCoreBlock(framed, coreBody.Block, bodyFrame);

        if (emitsType is not null)
        {
            var innerReturnType = resultReturnType ?? session.Common.ResolveType(decl.ReturnType, context);
            if (!decl.Rejects.IsEmpty)
                innerReturnType = $"{EmittedTypeNames.Result}<{innerReturnType}, {resultErrorType}>";

            writer.WriteRendered(session.Expressions.ResetLineMapping(writer.CurrentIndent));
            using (writer.Block($"{innerReturnType} __Inner()"))
            {
                // The body's returns leave `__Inner`, not the function.
                Framed(resultReturnType, leaves: false).WriteLandingCatch(coreBody.NeedsLandingCatch, WriteBody);
            }
            writer.WriteLine();
            writer.WriteRendered(session.Expressions.ResetLineMapping(writer.CurrentIndent));
            writer.WriteLine($"{innerReturnType} __result = __Inner();");
            var t = session.Common.ResolveType(decl.ReturnType, context);
            if (!decl.Rejects.IsEmpty)
            {
                var e = resultErrorType;
                writer.WriteLine($"return {exitOpen}__result.IsOk");
                using (writer.Indent())
                {
                    writer.WriteLine($"? {EmittedTypeNames.Result}.Ok<{EmittedTypeNames.DomainOutcome}<{t}>, {e}>(new {EmittedTypeNames.DomainOutcome}<{t}>(__result.Value, __intents))");
                    writer.WriteLine($": {EmittedTypeNames.Result}.Error<{EmittedTypeNames.DomainOutcome}<{t}>, {e}>(__result.Error){(exitOpen is null ? "" : ")")};");
                }
            }
            else
            {
                writer.WriteLine($"return {Leave($"new {EmittedTypeNames.DomainOutcome}<{t}>(__result, __intents)")};");
            }
        }
        else
        {
            session.Expressions.SetReturnExit(exitOpen);
            try
            {
                Framed(resultReturnType, leaves: true).WriteLandingCatch(coreBody.NeedsLandingCatch, WriteBody);
            }
            finally
            {
                session.Expressions.SetReturnExit(null);
            }
        }
        session.Expressions.SetCallerChannels(null, isUnion: false);

        writer.WriteRendered(session.Expressions.ResetLineMapping(writer.CurrentIndent));
    }

    // The manifest emitter still reads the written function (#1651).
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
                ? RejectionUnionName(decl.Name)
                : $"{session.Expressions.FunctionsClassSpelling(module)}.{RejectionUnionName(decl.Name)}";
        }
        return session.Common.ResolveType(rejectsType, context);
    }

    internal static ChannelSet? ChannelsOf(CodeGenSession session, FunctionDecl decl, VariantDomainIndex? index = null)
    {
        if ((index ?? session.Expressions.EmittingDomains) is not { } scope)
            return null;
        var channels = RejectionChannels.Of(decl, scope);
        return channels is { HasProblem: false, Groups.Count: > 0 } ? channels : null;
    }
}
