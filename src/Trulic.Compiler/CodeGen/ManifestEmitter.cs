using System;
using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Runtime.Verification;
using RowSlotKind = Trulic.Compiler.Analysis.Binding.RowSlotKind;

namespace Trulic.Compiler.CodeGen;

public static class ManifestEmitter
{
    public static IEnumerable<(string HintName, string SourceText)> Emit(ModuleDecl module) =>
        Emit(Analysis.TransitionDecoration.Expand([module])[0], Array.Empty<ModuleDecl>(), sourceFile: string.Empty);

    internal static bool HasVerifyRows(ModuleDecl module) =>
        module.Declarations.OfType<FunctionDecl>().Any(f => f.VerifyBlocks.Count > 0)
        || module.Declarations.OfType<TypeAliasDecl>().Any(a => a.VerifyBlocks.Count > 0)
        || TransitionDeclsWithVerify(module).Any();

    internal static bool EmitsManifest(ModuleDecl module, IReadOnlyList<ModuleDecl> modules) =>
        EmitsManifest(module, () => ModuleAnalysis.Build(
            module, [module, .. modules.Where(m => !string.Equals(m.Name, module.Name, StringComparison.Ordinal))]));

    private static bool EmitsManifest(ModuleDecl module, Func<ModuleAnalysis?> analysis) =>
        HasVerifyRows(module) || ClaimOwners(module).Any() || ValueJudgements(module, analysis).Any();

    private static IEnumerable<(string Owner, IReadOnlyList<ForallBlock> Blocks)> ClaimOwners(ModuleDecl module)
    {
        foreach (var declaration in module.Declarations)
        {
            var (owner, blocks) = declaration switch
            {
                FunctionDecl f => (f.Name, f.ForallBlocks),
                ShapeDecl { Transitions: { } t } s => (s.Name, t.ForallBlocks),
                EntityDecl { Transitions: { } t } e => (e.Name, t.ForallBlocks),
                UnionDecl { Transitions: { } t } u => (u.Name, t.ForallBlocks),
                _ => (null, null),
            };
            if (owner is not null && blocks is { Count: > 0 })
                yield return (owner, blocks);
        }
    }

    public static IEnumerable<(string HintName, string SourceText)> Emit(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules,
        string sourceFile = "",
        TrulicProjectConfig? config = null,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes = null,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits = null) =>
        Emit(module, importedModules, sourceFile, config, precomputedTargetHashes, calleeEmits, prepared: null);

    internal static IEnumerable<(string HintName, string SourceText)> Emit(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules,
        string sourceFile,
        TrulicProjectConfig? config,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        CSharpEmitter.PreparedModule? prepared) =>
        EnumerateWithOwnedContext(CommonEmitter.EnumerateWithOwnedContext(EmitCore(
            module, importedModules, sourceFile, config, precomputedTargetHashes, calleeEmits, prepared)));

    private static IEnumerable<(string HintName, string SourceText)> EmitCore(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules,
        string sourceFile,
        TrulicProjectConfig? config,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes,
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits,
        CSharpEmitter.PreparedModule? prepared)
    {
        var rewriteScope = importedModules.Count == 0
            ? null
            : importedModules.Any(m => ReferenceEquals(m, module))
                ? importedModules
                : [module, .. importedModules];

        if (!HasVerifyRows(module) && !ClaimOwners(module).Any())
        {
            var checkAnalysis = prepared?.SourceAnalysis ?? ModuleAnalysis.Build(module, rewriteScope ?? [module]);
            if (!ValueJudgements(module, () => checkAnalysis).Any())
                yield break;
        }

        var importLookup = prepared?.LookupForNamespaces
            ?? (rewriteScope is null ? null : CSharpEmitter.BuildModuleLookup(rewriteScope));
        var (importedFunctionClasses, aliasQualifiedFunctionClasses) = prepared is not null
            ? (prepared.ImportedFunctionClasses, prepared.AliasQualifiedFunctionClasses)
            : CSharpEmitter.BuildCrossModuleFunctionContext(
                module, rewriteScope, importLookup, config);
        var sourceIntrinsicOperations = prepared?.SourceIntrinsicOperations
            ?? IntrinsicOperations.ForEmission(module, rewriteScope ?? [module]);
        var sourceAnalysis = prepared?.SourceAnalysis
            ?? ModuleAnalysis.Build(module, rewriteScope ?? [module]);
        var sourceExpressionTypes = prepared?.SourceExpressionTypes
            ?? Analysis.Binding.ExpressionTypes.ForEmission(module, sourceAnalysis);
        var functionsClass = EmittedTypeNames.FunctionsClass(module.Name);
        _authoredPredicates = AuthoredPredicates(module);
        _emittedCases = EmittedCases(module, sourceAnalysis);
        var declaringNamespaces = prepared?.BoundTypeNamespaces
            ?? (rewriteScope ?? [module])
                .GroupBy(scoped => scoped.Name, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => EmitNamespaceResolver.Resolve(group.First(), config),
                    StringComparer.Ordinal);
        module = UfcsRewriter.RewriteModule(
            SubjectApplicationLowerer.LowerModuleForEmission(module, functionsClass),
            allModules: rewriteScope,
            moduleLookup: importLookup,
            importedFunctionClasses: importedFunctionClasses,
            aliasQualifiedFunctionClasses: aliasQualifiedFunctionClasses,
            declaringNamespaces: declaringNamespaces,
            calleeEmits: calleeEmits);

        ExpressionEmitter.ResetSeqCounter();
        var emissionImports = importedModules
            .Where(candidate => !string.Equals(candidate.Name, module.Name, StringComparison.Ordinal))
            .ToList();
        _names = RejectionScope.For(module, emissionImports);
        _aliases = ModuleAnalysis.Build(module, [module, .. emissionImports]);
        var emittedExpressionTypes = Analysis.Binding.ExpressionTypes.ForEmission(module, _aliases)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var pair in sourceExpressionTypes)
            if (Analysis.Binding.ConversionLattice.HasNumericComparisonValue(pair.Value, _aliases))
                emittedExpressionTypes[pair.Key] = pair.Value;
        ExpressionEmitter.SetExpressionTypes(_aliases, emittedExpressionTypes);
        ExpressionEmitter.SetAliasCalls(
            Analysis.Binding.ExpressionTypes.AliasCallsForEmission(module, _aliases));
        ExpressionEmitter.SetValueHeadedQualifiedNames(
            Analysis.Binding.ValueHeadedQualifiedNames.Collect(module, _aliases));
        ExpressionEmitter.SetBuiltInHeadedQualifiedNames(
            Analysis.Binding.BuiltInHeadedQualifiedNames.Collect(module, _aliases));
        var boundTypeNamespaces = emissionImports.Prepend(module)
            .GroupBy(scoped => scoped.Name, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => EmitNamespaceResolver.Resolve(group.First(), config),
                StringComparer.Ordinal);
        CommonEmitter.SetTypeAnalysis(
            _aliases, boundTypeNamespaces, qualifyCurrentModuleTypes: true);
        var fieldRegistry = new Dictionary<string, IReadOnlyList<FieldDecl>>(StringComparer.Ordinal);
        foreach (var m in emissionImports.Prepend(module))
        {
            foreach (var d in m.Declarations)
            {
                var (owner, fields) = d switch
                {
                    ShapeDecl s => (s.Name, (IReadOnlyList<FieldDecl>?)s.Fields),
                    EntityDecl e => (e.Name, e.Fields),
                    _ => (null, null),
                };
                if (owner is not null && fields is not null && !fieldRegistry.ContainsKey(owner))
                    fieldRegistry[owner] = fields;
            }
        }
        ExpressionEmitter.SetConstructFieldTypes(fieldRegistry);
        var (rowSpellings, rowOperands, rowTimeComponents, rowTimeRejections, rowBytesMembers, _) =
            Analysis.ScalarLiteralOperands.EmitMaps(module, [module, .. emissionImports]);
        ExpressionEmitter.SetScalarLiteralSpellings(rowSpellings);
        ExpressionEmitter.SetScalarLiteralOperandTypes(rowOperands);
        ExpressionEmitter.SetTemporalMemberShapes(rowTimeComponents);
        ExpressionEmitter.SetTemporalMemberRejections(rowTimeRejections);
        ExpressionEmitter.SetBytesMemberShapes(rowBytesMembers);
        ExpressionEmitter.SetIntrinsicOperations(sourceIntrinsicOperations);
        ExpressionEmitter.SetBoundTypeNamespaces(boundTypeNamespaces);
        var ownedInCSharp =
            Analysis.VariantDomains.BuiltInNamesOwnedInCSharp(
                module, Analysis.UfcsRewriter.BuildModuleLookup([module, .. emissionImports]));
        ExpressionEmitter.SetBuiltInNamesOwnedInCSharp(ownedInCSharp);
        CommonEmitter.SetBuiltInNamesOwnedInCSharp(ownedInCSharp);
        var visibleAliases = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        var declaredTypeNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (decl, _) in
                 UfcsRewriter.VisibleDeclarations(module, rewriteScope, importLookup))
        {
            var declaredName = decl switch
            {
                TypeAliasDecl typeAlias => typeAlias.Name,
                ShapeDecl shape => shape.Name,
                EntityDecl entity => entity.Name,
                _ => null,
            };
            if (declaredName is not null
                && !declaredTypeNames.ContainsKey(declaredName))
            {
                declaredTypeNames[declaredName] = CommonEmitter.ResolveTypeName(declaredName);
            }
            if (decl is TypeAliasDecl alias && !visibleAliases.ContainsKey(alias.Name))
            {
                visibleAliases[alias.Name] = alias.BaseType;
            }
        }
        foreach (var aliasName in visibleAliases.Keys)
            CommonEmitter.AddAliasReachableDeclaredTypeNames(
                declaredTypeNames, TypeRef.Simple(aliasName));
        ExpressionEmitter.SetDeclaredTypeNames(declaredTypeNames);
        ExpressionEmitter.SetLiftableAliases(
            new HashSet<string>(
                visibleAliases
                    .Where(entry =>
                        _aliases.BindType(TypeRef.Simple(entry.Key)) is { } alias
                        && _aliases.ResolveBaseType(alias) is { AliasHops: 1 })
                    .Select(entry => entry.Key),
                StringComparer.Ordinal));
        ExpressionEmitter.SetCalleeParams(ExpressionEmitter.BuildCalleeParams(
            UfcsRewriter.VisibleDeclarations(module, rewriteScope, importLookup)
                .Select(v => v.Decl)
                .OfType<FunctionDecl>()));
        var variantIndex = ExpressionEmitter.SetVariantScope(
            VariantDomains.BuildIndex(module, rewriteScope ?? [module], importLookup),
            VariantDomains.BuildIndex(rewriteScope ?? [module], owner: null),
            [module, .. emissionImports]);
        ExpressionEmitter.SetVariantOwnerCSharpNames(
            ExpressionEmitter.BuildVariantOwnerCSharpNames(variantIndex));
        ExpressionEmitter.SetImportedTypesByQualifier(
            ExpressionEmitter.BuildImportedTypesByQualifier(module, importLookup),
            ExpressionEmitter.BuildHiddenTypesByQualifier(module, importLookup));

        var inferredEmits = IntentInferrer.InferEmits(module, importedModules, importLookup);

        var functions = module.Declarations.OfType<FunctionDecl>()
            .Where(f => f.VerifyBlocks.Count > 0).ToList();

        var aliases = module.Declarations.OfType<TypeAliasDecl>()
            .Where(a => a.VerifyBlocks.Count > 0).ToList();

        var transitionsWithVerify = TransitionDeclsWithVerify(module).ToList();

        var claimOwners = ClaimOwners(module).ToList();

        var judgedValues = ValueJudgements(module, () => _aliases).ToList();

        if (!EmitsManifest(module, () => _aliases))
            yield break;

        var sb = new StringBuilder();
        EmitFileHeader(sb, module, importedModules, config);
        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"internal static class {EmittedTypeNames.ManifestClass}");
        sb.AppendLine("{");
        sb.AppendLine("    /// <summary>The bundled time zone release this manifest was built");
        sb.AppendLine("    /// against (ADR-0029).</summary>");
        sb.AppendLine(
            "    public const string ZoneDataVersion = \""
            + Runtime.Tzdb.ZoneDatabase.Version + "\";");
        sb.AppendLine();
        sb.AppendLine($"    public static readonly {EmittedFrameworkTypeNames.IReadOnlyList}<{EmittedTypeNames.VerifyEntry}> VerifyEntries = new {EmittedTypeNames.VerifyEntry}[]");
        sb.AppendLine("    {");

        var siblingCalls = SiblingCallQualifier.Context.For(
            module, variantIndex, functionsClass, _aliases is { } typed ? Analysis.TransitionTargets.CallsBy(typed) : null);

        var targetHashes = precomputedTargetHashes ?? LogicHasher.ComputeTargetHashes(importedModules);

        foreach (var func in functions)
        {
            EmitFunctionEntries(sb, func, module, importedModules, functionsClass, sourceFile, targetHashes, inferredEmits,
                siblingCalls, sourceAnalysis);
        }

        foreach (var alias in aliases)
        {
            EmitAliasEntries(sb, alias, module, sourceFile, targetHashes, siblingCalls);
        }

        foreach (var (declName, transitions) in transitionsWithVerify)
        {
            EmitTransitionEntries(sb, declName, transitions, module, importedModules, sourceFile, targetHashes, siblingCalls);
        }

        foreach (var judged in judgedValues)
        {
            EmitValueJudgementEntry(sb, judged, module, sourceFile, targetHashes);
        }

        sb.AppendLine("    };");

        sb.AppendLine();
        sb.AppendLine($"    public static readonly {EmittedFrameworkTypeNames.IReadOnlyList}<{EmittedTypeNames.ClaimDescriptor}> ClaimDescriptors = new {EmittedTypeNames.ClaimDescriptor}[]");
        sb.AppendLine("    {");
        foreach (var (owner, blocks) in claimOwners)
            EmitClaimDescriptors(sb, owner, blocks, module, sourceFile);
        sb.AppendLine("    };");
        sb.AppendLine("}");

        var hintName = $"{module.Name}.{EmittedTypeNames.ManifestClass}.g.cs";
        yield return (hintName, sb.ToString());
    }

    private sealed record ValueJudgement(string OwnerName, ExampleBlock? Example, SourceLocation At);

    private static IEnumerable<ValueJudgement> ValueJudgements(ModuleDecl module, Func<ModuleAnalysis?> analysis)
    {
        ModuleAnalysis? built = null;
        var asked = false;
        ModuleAnalysis? Analysis()
        {
            if (!asked)
            {
                built = analysis();
                asked = true;
            }
            return built;
        }

        foreach (var declaration in module.Declarations)
        {
            var (name, typeParams, examples, transitions) = declaration switch
            {
                ShapeDecl shape => (shape.Name, shape.TypeParams, shape.Examples, shape.Transitions),
                EntityDecl entity => (entity.Name, entity.TypeParams, entity.Examples, entity.Transitions),
                _ => (null, null, null, null),
            };
            if (name is null || typeParams is null || examples is null)
                continue;
            foreach (var example in examples)
                if (LandingConstantJudge.NeedsRunJudgement(declaration, example.Assignments, Analysis()))
                    yield return new ValueJudgement(name, example, example.Location);
            if (transitions?.InitRecord is { Count: > 0 } seed && typeParams.Count == 0
                && LandingConstantJudge.NeedsRunJudgement(declaration, seed, Analysis()))
                yield return new ValueJudgement(name, null, seed[0].Location);
        }
    }

    private static void EmitValueJudgementEntry(
        StringBuilder sb, ValueJudgement judged, ModuleDecl module,
        string sourceFile, IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var target = $"{module.Name}.{judged.OwnerName}";
        var entryName = judged.Example is { } example
            ? VerifyEntryNaming.ExampleEntryName(judged.OwnerName, example.Name)
            : VerifyEntryNaming.SeedEntryName(judged.OwnerName);
        EmitVerifyEntry(
            sb, entryName, judged.Example is null ? "init" : "example", sourceFile,
            judged.At.Line, judged.At.Column, target, HashFor(targetHashes, target),
            () =>
            {
                if (judged.Example is { } read)
                {
                    var owner = CommonEmitter.ResolveDeclaredTypeName(module.Name, judged.OwnerName);
                    sb.AppendLine($"                    _ = {owner}.{CommonEmitter.EscapeCSharpIdentifier(read.Name)};");
                    sb.AppendLine("                    ctx.Pass();");
                }
                else
                {
                    var transitionsType = CommonEmitter.ResolveDeclaredTypeName(
                        module.Name, EmittedTypeNames.ForTransitions(judged.OwnerName));
                    sb.AppendLine($"                    _ = {transitionsType}.Initial;");
                    sb.AppendLine("                    ctx.Pass();");
                }
            });
    }

    private static IEnumerable<(string Name, TransitionsBlock Transitions)> TransitionDeclsWithVerify(
        ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            var (name, transitions) = decl switch
            {
                ShapeDecl s => (s.Name, s.Transitions),
                EntityDecl e => (e.Name, e.Transitions),
                UnionDecl u => (u.Name, u.Transitions),
                _ => (null, null),
            };
            if (name is not null && transitions is { VerifyBlocks.Count: > 0 })
                yield return (name, transitions);
        }
    }

    private static void EmitFileHeader(
        StringBuilder sb,
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules,
        TrulicProjectConfig? config)
    {
        var emitNamespace = EmitNamespaceResolver.Resolve(module, config);
        sb.AppendLine("// <auto-generated/>");
        sb.AppendLine("#nullable enable");
        sb.AppendLine("using System.Linq;");
        sb.AppendLine("using Trulic.Runtime;");
        sb.AppendLine("using Trulic.Runtime.Verification;");
        sb.AppendLine();
        sb.AppendLine($"namespace {emitNamespace}.{EmittedTypeNames.ManifestSubNamespace};");
        sb.AppendLine();
    }

    private static ulong HashFor(IReadOnlyDictionary<string, ulong> targetHashes, string targetFunction) =>
        targetHashes.TryGetValue(targetFunction, out var h) ? h : 0UL;

    private static void EmitFunctionEntries(
        StringBuilder sb, FunctionDecl func, ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules, string functionsClass,
        string sourceFile, IReadOnlyDictionary<string, ulong> targetHashes,
        IReadOnlyDictionary<string, string> inferredEmits,
        SiblingCallQualifier.Context siblingCalls, ModuleAnalysis sourceAnalysis)
    {
        var targetFunction = $"{module.Name}.{func.Name}";
        var logicHash = HashFor(targetHashes, targetFunction);
        var emits = inferredEmits.ContainsKey(func.Name);
        // Emitted host qualifications on a rewritten call do not name a Trulic declaration.
        var throwingChecks = func.Checks.Count > 0 && ExternContracts.GetEffectiveRejects(func) is null
            && func.VerifyBlocks.Any(block => block.Assertions.Any(assertion => assertion.Expected.RejectsValue is not null))
            && sourceAnalysis.FunctionsByName.TryGetValue(func.Name, out var authored)
                ? RejectionHeads.ThrowingCheckKinds(authored, sourceAnalysis)
                : null;

        foreach (var block in func.VerifyBlocks)
        {
            for (int i = 0; i < block.Assertions.Count; i++)
            {
                var assertion = SiblingCallQualifier.RewriteRow(block.Assertions[i], siblingCalls);
                var entryName = VerifyEntryNaming.EntryName(func.Name, block.Name, i, block.Assertions.Count);

                EmitVerifyEntry(
                    sb,
                    entryName,
                    block.Name,
                    sourceFile,
                    assertion.Location.Line,
                    assertion.Location.Column,
                    targetFunction,
                    logicHash,
                    () => EmitFunctionRunBody(sb, func, assertion, module, importedModules, functionsClass, emits, throwingChecks));
            }
        }
    }

    private static void EmitTransitionEntries(
        StringBuilder sb, string declName, TransitionsBlock transitions, ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules,
        string sourceFile, IReadOnlyDictionary<string, ulong> targetHashes,
        SiblingCallQualifier.Context siblingCalls)
    {
        var targetFunction = $"{module.Name}.{declName}";
        var logicHash = HashFor(targetHashes, targetFunction);
        foreach (var block in transitions.VerifyBlocks)
        {
            for (int i = 0; i < block.Assertions.Count; i++)
            {
                var sequence = TransitionFacts.SequenceOf(block.Assertions[i]) is not null;
                var assertion = sequence
                    ? SiblingCallQualifier.RewriteRow(block.Assertions[i], siblingCalls)
                    : SiblingCallQualifier.RewriteTransitionRow(block.Assertions[i], siblingCalls);
                var entryName = VerifyEntryNaming.EntryName(declName, block.Name, i, block.Assertions.Count);

                EmitVerifyEntry(
                    sb,
                    entryName,
                    block.Name,
                    sourceFile,
                    assertion.Location.Line,
                    assertion.Location.Column,
                    // Transition verifies group under the declaring shape/entity.
                    targetFunction,
                    logicHash,
                    () =>
                    {
                        if (sequence)
                            EmitFactSequenceRunBody(sb, declName, transitions, assertion, module, importedModules);
                        else
                            EmitTransitionRunBody(sb, declName, transitions, assertion, module, importedModules);
                    });
            }
        }
    }

    private static void EmitFactSequenceRunBody(
        StringBuilder sb, string declName, TransitionsBlock transitions, VerifyAssertion assertion,
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        var sequence = TransitionFacts.SequenceOf(assertion)!;
        var group = TransitionFacts.GroupOf(transitions, sequence, _aliases, TransitionFacts.UnionsIn(module, importedModules))!;
        var transitionsType = CommonEmitter.ResolveDeclaredTypeName(module.Name, EmittedTypeNames.ForTransitions(declName));
        var eventType = ResolveDomainType(group.Union);
        var stateCs = CommonEmitter.ResolveTypeName(declName);
        var events = sequence.Elements.Select(evt => EmitFactEvent(evt, group.Union, module, importedModules));
        var eventArray = $"new {eventType}[] {{ {string.Join(", ", events)} }}";
        var replay = TransitionFacts.FromStateOf(assertion) is { } from
            ? transitions.TargetField is { } governed
                ? $"{transitionsType}.Replay({transitionsType}.Initial with {{ {CommonEmitter.EscapeCSharpIdentifier(governed)} = {EmitValue(from)} }}, {eventArray})"
                : $"{transitionsType}.Replay({EmitValue(from)}, {eventArray})"
            : $"{transitionsType}.Replay({eventArray})";
        var error = TransitionRejections.FactError(group, _aliases!);
        var errorType = error is null ? null : TransitionEmitter.ErrorTypeName(error, _aliases!);
        var call = SubjectCall(new RowCall(replay, errorType is null
            ? stateCs
            : $"{EmittedTypeNames.Result}<{stateCs}, {errorType}>"), function: null);

        if (error is not null)
        {
            if (assertion.Expected.RejectsValue is not null)
            {
                EmitRejectsCheck(sb, call, assertion.Expected.RejectsValue, error.Name, module, importedModules,
                    channels: RejectionHeads.SingleChannel(error));
                return;
            }
            sb.AppendLine($"                    {call.Type} __outcome = {call.Expression};");
            sb.AppendLine("                    if (!__outcome.IsOk)");
            sb.AppendLine("                    {");
            sb.AppendLine("                        ctx.Fail(__outcome.Error?.GetType().Name ?? \"<null>\", \"<folded state>\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
            sb.AppendLine($"                    {stateCs} __state = __outcome.Value;");
        }
        else
        {
            sb.AppendLine($"                    {stateCs} __state = {call.Expression};");
        }

        var expected = assertion.Expected;
        if (expected.PatternItems is not null)
        {
            EmitPatternItems(sb, expected.PatternItems, "__state",
                TypeRef.Simple(declName, assertion.Location), module, importedModules);
        }
        else if (expected.EqualityValue is not null)
        {
            var owns = OwnsTypeCases(module, declName, transitions);
            var expectedType = owns ? stateCs : ExpressionEmitter.EmittedTypeOf(expected.EqualityValue);
            var expectedValue = owns
                ? ExpressionEmitter.EmitAtCheckedSlot(expected.EqualityValue, TypeRef.Simple(declName))
                : EmitValue(expected.EqualityValue);
            sb.AppendLine($"                    {expectedType} __expected = {expectedValue};");
            EmitComparisonOrEqualityCheck(sb, expected.ComparisonOp, castType: null, "__state", "__expected");
        }
        else
        {
            sb.AppendLine("                    ctx.Pass();");
        }
    }

    private static void EmitAliasEntries(
        StringBuilder sb, TypeAliasDecl alias, ModuleDecl module,
        string sourceFile, IReadOnlyDictionary<string, ulong> targetHashes,
        SiblingCallQualifier.Context siblingCalls)
    {
        var target = CheckOwners.CheckTarget(module.Name, alias.Name);
        var logicHash = HashFor(targetHashes, CheckOwners.DeclarationTarget(target));
        foreach (var block in alias.VerifyBlocks)
        {
            for (int i = 0; i < block.Assertions.Count; i++)
            {
                var assertion = SiblingCallQualifier.RewriteRow(block.Assertions[i], siblingCalls);
                var entryName = VerifyEntryNaming.AliasEntryName(
                    alias.Name, block.Name, i, block.Assertions.Count);
                EmitVerifyEntry(
                    sb, entryName, block.Name, sourceFile,
                    assertion.Location.Line, assertion.Location.Column,
                    target, logicHash,
                    () => EmitAliasRunBody(sb, alias, assertion));
            }
        }
    }

    private static void EmitAliasRunBody(
        StringBuilder sb, TypeAliasDecl alias, VerifyAssertion assertion)
    {
        var input = ExpressionEmitter.EmitCoerced(assertion.Inputs[0], alias.BaseType);
        var aliasType = CommonEmitter.ResolveDeclaredTypeName(_aliases!.Module.Name, alias.Name);
        var baseType = CommonEmitter.ResolveType(alias.BaseType);
        void BeginInput(string indent)
        {
            sb.AppendLine($"{indent}{baseType} __input = {input};");
            sb.AppendLine($"{indent}{EmittedTypeNames.VerificationContext}.BeginSubject(null);");
            sb.AppendLine($"{indent}{EmittedTypeNames.VerificationContext}.ReplayBegins();");
        }
        var call = $"{EmittedTypeNames.VerificationContext}.EndSubject<{aliasType}>(true, (({aliasType})(__input)))";
        if (assertion.Expected.RejectsValue is { } rejection)
        {
            var kind = CommonEmitter.ResolveVariantName(rejection);
            var identity = AliasRejectionKinds.RowIdentity(
                rejection, AliasRejectionKinds.ChainOf(alias, _aliases!.Module, _aliases), Names()) ?? kind;
            sb.AppendLine("                    try");
            sb.AppendLine("                    {");
            BeginInput("                        ");
            sb.AppendLine($"                        _ = {call};");
            sb.AppendLine($"                        ctx.Fail(\"<value>\", \"rejects {Escape(kind)}\");");
            sb.AppendLine("                    }");
            sb.AppendLine($"                    catch ({EmittedTypeNames.AliasValidationException} __rejection)");
            sb.AppendLine("                    {");
            sb.AppendLine($"                        if (__rejection.RejectionKind == \"{Escape(identity)}\") ctx.Pass();");
            sb.AppendLine($"                        else ctx.Fail(\"rejects \" + __rejection.RejectionKind, \"rejects {Escape(identity)}\");");
            sb.AppendLine("                    }");
            return;
        }

        BeginInput("                    ");
        var expected = assertion.Expected.EqualityValue!;
        sb.AppendLine($"                    {baseType} __actual = {call}.Value;");
        sb.AppendLine($"                    {baseType} __expected = {ExpressionEmitter.EmitCoerced(expected, alias.BaseType)};");
        var castType = LiteralCastType(expected, alias.BaseType);
        EmitComparisonOrEqualityCheck(
            sb, "==", castType, "__actual", "__expected", alias.BaseType);
    }

    private static void EmitVerifyEntry(
        StringBuilder sb,
        string entryName,
        string blockTitle,
        string sourceFile,
        int line,
        int column,
        string targetFunction,
        ulong logicHash,
        Action emitRunBody)
    {
        sb.AppendLine($"        new {EmittedTypeNames.VerifyEntry}(");
        sb.AppendLine($"            Name: \"{Escape(entryName)}\",");
        sb.AppendLine($"            SourceFile: \"{Escape(sourceFile)}\",");
        sb.AppendLine($"            Line: {line},");
        sb.AppendLine($"            Column: {column},");
        sb.AppendLine($"            Block: \"{Escape(blockTitle)}\",");
        sb.AppendLine($"            LogicHash: {logicHash}UL,");
        sb.AppendLine($"            Run: ({EmittedTypeNames.VerificationRunContext} ctx) =>");
        sb.AppendLine("            {");
        sb.AppendLine($"                {EmittedTypeNames.VerificationContext}.SetCurrent(ctx);");
        sb.AppendLine("                try");
        sb.AppendLine("                {");
        emitRunBody();
        sb.AppendLine("                }");
            sb.AppendLine($"                catch ({EmittedFrameworkTypeNames.Exception} __ex) when (!{EmittedTypeNames.VerificationContext}.IsOperationalFailure(__ex))");
        sb.AppendLine("                {");
        sb.AppendLine("                    ctx.Unverified(__ex.Message);");
        sb.AppendLine("                }");
        sb.AppendLine("                finally");
        sb.AppendLine("                {");
        sb.AppendLine($"                    {EmittedTypeNames.VerificationContext}.SetCurrent(null);");
        sb.AppendLine("                }");
        sb.AppendLine("            },");
        sb.AppendLine($"            TargetFunction: \"{Escape(targetFunction)}\"),");
    }

    private static void EmitClaimDescriptors(
        StringBuilder sb, string owner, IReadOnlyList<ForallBlock> blocks, ModuleDecl module, string sourceFile)
    {
        var targetFunction = $"{module.Name}.{owner}";

        foreach (var block in blocks)
        {
            EmitClaimDescriptor(
                sb, ClaimKind.Forall, owner, block.Name, block.Location, sourceFile, targetFunction);
        }
    }

    private static void EmitClaimDescriptor(
        StringBuilder sb,
        ClaimKind kind,
        string ownerName,
        string blockTitle,
        SourceLocation location,
        string sourceFile,
        string targetFunction)
    {
        sb.AppendLine($"        new {EmittedTypeNames.ClaimDescriptor}(");
        sb.AppendLine($"            Name: \"{Escape(VerifyEntryNaming.ClaimEntryName(kind, ownerName, blockTitle))}\",");
        sb.AppendLine($"            SourceFile: \"{Escape(sourceFile)}\",");
        sb.AppendLine($"            Line: {location.Line},");
        sb.AppendLine($"            Column: {location.Column},");
        sb.AppendLine($"            Block: \"{Escape(blockTitle)}\",");
        sb.AppendLine($"            Kind: {EmittedTypeNames.ClaimKind}.{kind},");
        sb.AppendLine($"            TargetFunction: \"{Escape(targetFunction)}\"),");
    }

    private static void EmitFunctionRunBody(
        StringBuilder sb, FunctionDecl func, VerifyAssertion assertion,
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules, string functionsClass,
        bool emits, ChannelSet? throwingChecks)
    {
        var expected = assertion.Expected;
        var channels = expected.RejectsValue is null ? null : FunctionEmitter.ChannelsOf(func, Domains());
        var returnType = FunctionEmitter.ReturnTypeOf(func, emits, context: null, Domains(), module.Name);
        if (expected.RejectsValue is { } thrown && throwingChecks is not null)
        {
            var subject = new RowCall(BuildFunctionCall(sb, assertion, func, functionsClass, prepareInputs: true), returnType);
            EmitThrowingCheckRow(sb, subject, func, thrown, module, throwingChecks);
            return;
        }

        var call = SubjectCall(new RowCall(BuildFunctionCall(sb, assertion, func, functionsClass), returnType),
            $"{module.Name}.{func.Name}");
        var (returnsResult, successType) = ResolveResultShape(func);

        if (expected.RejectsValue is not null && channels is not null && NeedsChannelRow(channels))
        {
            EmitChannelRejectsCheck(sb, call, expected.RejectsValue, channels, module, importedModules);
        }
        else if (expected.RejectsValue is not null)
        {
            EmitRejectsCheck(
                sb, call, expected.RejectsValue,
                ExternContracts.GetEffectiveRejects(func) is { } rejects
                    ? rejects.Format()
                    : null,
                module, importedModules, channels: channels);
        }
        else if (expected.EmitsValues is not null)
        {
            EmitEmitsCheck(sb, call, expected, func, successType, returnsResult, module, importedModules);
        }
        else if (expected.EqualityValue is not null)
        {
            EmitEqualityCheck(sb, call, expected.EqualityValue, returnsResult, emits, successType, expected.ComparisonOp);
        }
        else if (expected.PatternItems is not null)
        {
            EmitPatternCheck(sb, call, expected.PatternItems, returnsResult, emits, successType, module, importedModules);
        }
        else
        {
            sb.AppendLine($"                    _ = {call.Expression};");
            sb.AppendLine("                    ctx.Pass();");
        }
    }

    private sealed record RowCall(string Expression, string Type);

    private static RowCall SubjectCall(RowCall call, string? function)
    {
        const string vc = EmittedTypeNames.VerificationContext;
        var named = function is null ? "null" : $"\"{Escape(function)}\"";
        return call with { Expression = $"{vc}.EndSubject<{call.Type}>({vc}.BeginSubject({named}), {call.Expression})" };
    }

    private static void EmitUnwrapSuccessValue(
        StringBuilder sb, RowCall call, TypeRef successType, bool returnsResult, bool emits, string subjectVar)
    {
        sb.AppendLine($"                    {call.Type} __result = {call.Expression};");
        string inner;
        if (returnsResult)
        {
            sb.AppendLine("                    if (__result.IsError)");
            sb.AppendLine("                    {");
            sb.AppendLine($"                        ctx.Fail(\"rejects \" + ({CommonEmitter.RuntimeRender}.Describe(__result.Error) ?? \"<error>\"), \"<value>\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
            inner = "__result.Value";
        }
        else
        {
            inner = "__result";
        }
        sb.AppendLine($"                    {CommonEmitter.ResolveType(successType)} {subjectVar} = {(emits ? $"{inner}.Result" : inner)};");
    }

    private static void EmitEmitsCheck(
        StringBuilder sb, RowCall call, VerifyExpectation expected,
        FunctionDecl func, TypeRef successType, bool returnsResult, ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules)
    {
        var successCs = CommonEmitter.ResolveType(successType);
        sb.AppendLine($"                    {call.Type} __outcome = {call.Expression};");
        if (returnsResult)
        {
            sb.AppendLine("                    if (__outcome.IsError)");
            sb.AppendLine("                    {");
            sb.AppendLine($"                        ctx.Fail(\"rejects \" + ({CommonEmitter.RuntimeRender}.Describe(__outcome.Error) ?? \"<error>\"), \"<value>\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
            sb.AppendLine($"                    {successCs} __actual = __outcome.Value.Result;");
        }
        else
        {
            sb.AppendLine($"                    {successCs} __actual = __outcome.Result;");
        }

        sb.AppendLine($"                    {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainEvent}> __events = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainEvent}>(");
        sb.AppendLine($"                        {(returnsResult ? "__outcome.Value.Events" : "__outcome.Events")});");

        if (expected.EqualityValue is not null)
        {
            var expectation = ExpectationOf(expected.EqualityValue, successType, "__expectedInput");
            var refusedFlag = EmitExpectationLocal(sb, "__expected", expectation);
            var actual = EmitComparisonActual(sb, "__actual", successType, expectation);
            var declaredType = expectation.ComparisonType?.Type ?? successType;
            var castType = expectation.ComparisonType is { } common
                ? CommonEmitter.ResolveType(common) : LiteralCastType(expected.EqualityValue, successType);
            var actualCast = castType is not null
                ? $"({castType})({ExpressionEmitter.EmitAliasHopsDown(actual, declaredType)})"
                : $"(object?){actual}";
            var expectedCast = castType is not null
                ? $"({castType})({ExpressionEmitter.EmitAliasHopsDown("__expected", declaredType)})"
                : "(object?)__expected";

            expectedCast = OrRaw(
                refusedFlag,
                expectedCast,
                castType is not null ? $"({castType})(__expectedRaw)" : "(object?)__expectedRaw");
            var expectedRender = OrRaw(
                refusedFlag,
                $"{CommonEmitter.RuntimeRender}.Describe(__expected)",
                $"{CommonEmitter.RuntimeRender}.Describe(__expectedRaw)");
            sb.AppendLine($"                    if (!{CommonEmitter.RuntimeEquality}.AreEqual<{castType ?? "object?"}>({actualCast}, {expectedCast}))");
            sb.AppendLine("                    {");
            sb.AppendLine($"                        ctx.Fail({CommonEmitter.RuntimeRender}.Describe(__actual) ?? \"null\", {expectedRender} ?? \"null\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
        }

        // Check event count + per-event variant + per-field equality.
        var emitsValues = expected.EmitsValues!;
        sb.AppendLine($"                    if (__events.Count != {emitsValues.Count})");
        sb.AppendLine("                    {");
        sb.AppendLine($"                        ctx.Fail($\"events.Count = {{__events.Count}}\", \"events.Count = {emitsValues.Count}\");");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");

        for (int i = 0; i < emitsValues.Count; i++)
        {
            var evt = emitsValues[i];
            EmittedEvent? read = null;
            _emittedCases?.TryGetValue(evt.Location, out read);
            if (read is not { Case: { } emitted })
            {
                var declined = read?.Declined ?? "names no case";
                sb.AppendLine($"                    ctx.Unverified(\"{Escape($"the `emits` expectation {i + 1} {declined}")}\");");
                sb.AppendLine("                    return;");
                return;
            }
            var caseName = emitted.Case;
            if (ExpressionEmitter.CaseHoldingPattern(emitted.Union, caseName, $"__evt{i}") is not { } holding)
            {
                sb.AppendLine($"                    ctx.Unverified(\"{Escape($"the `emits` expectation {i + 1} names no case")}\");");
                sb.AppendLine("                    return;");
                return;
            }

            var unionType = CommonEmitter.ResolveType(emitted.Union);
            sb.AppendLine($"                    if (__events[{i}] is not {holding})");
            sb.AppendLine("                    {");
            sb.AppendLine(
                $"                        ctx.Fail("
                + (emitted.Wrapped
                    ? $"__events[{i}] is {unionType} __held{i} ? __held{i}.Case : __events[{i}].GetType().Name, "
                    : $"__events[{i}].GetType().Name, ")
                + $"\"{Escape(caseName)}\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");

            // A type case holds one value, which the expectation states whole.
            if (emitted.Held is { } held)
            {
                if (evt is not CallExpr { Arguments: [{ } whole] })
                {
                    sb.AppendLine($"                    ctx.Unverified(\"{Escape($"the `emits` expectation {i + 1} names a type case without the one value it holds")}\");");
                    sb.AppendLine("                    return;");
                    return;
                }
                EmitPayloadFieldCheck(
                    sb, $"__evt{i}", BindPayloadValue(whole, held, module), held,
                    $"__evtExp{i}_0", $"events[{i}]");
                continue;
            }

            var payload = emitted.Payload;
            var stated = evt switch
            {
                ConstructExpr construct => construct.Assignments
                    .Select(field => (field.Path, field.Value)).ToList(),
                CallExpr positional => positional.Arguments
                    .Take(payload.Count)
                    .Select((argument, index) => ((IReadOnlyList<string>)[payload[index].Name], argument)).ToList(),
                _ => [],
            };
            for (var f = 0; f < stated.Count; f++)
            {
                var (path, value) = stated[f];
                var fieldType = path.Count == 1
                    ? payload.FirstOrDefault(declared => declared.Name == path[0]).Type
                    : null;
                EmitPayloadFieldCheck(
                    sb,
                    AccessPath($"__evt{i}", path),
                    BindPayloadValue(value, fieldType, module),
                    fieldType,
                    $"__evtExp{i}_{f}",
                    $"events[{i}].{string.Join(".", path)}");
            }
        }

        sb.AppendLine("                    ctx.Pass();");
    }

    private static AstNode BindPayloadValue(
        AstNode value, TypeRef? fieldType, ModuleDecl module)
    {
        var head = value switch
        {
            CallExpr { Target: IdentifierExpr callHead } => callHead,
            IdentifierExpr bare => bare,
            _ => null,
        };
        if (head is null)
            return value;

        AstNode Qualified(string qualifier)
        {
            var target = new QualifiedIdentifierExpr([qualifier, head.Name], head.Location);
            return value is CallExpr call ? call with { Target = target } : target;
        }

        var slot = fieldType is null ? null : SlotBaseName(fieldType);
        if (slot is not null
            && Domains().DomainOf(slot) is { } slotDomain
            && slotDomain.Declares(head.Name))
        {
            return Qualified(slot);
        }

        return value is CallExpr
            && module.Declarations.OfType<FunctionDecl>().Any(f => f.Name == head.Name)
            ? Qualified(EmittedTypeNames.FunctionsClass(module.Name))
            : value;
    }

    private static void EmitPayloadFieldCheck(
        StringBuilder sb, string fieldAccess, AstNode value, TypeRef? fieldType,
        string expectationLocal, string label)
    {
        var slot = fieldType is null ? "object?" : CommonEmitter.ResolveType(fieldType);
        var coerced = ExpressionEmitter.EmitCoerced(value, fieldType, typeUntypedNone: true);

        sb.AppendLine($"                    {slot} {expectationLocal} = default!;");
        sb.AppendLine("                    try");
        sb.AppendLine("                    {");
        sb.AppendLine($"                        {expectationLocal} = {coerced};");
        sb.AppendLine("                    }");
        sb.AppendLine($"                    catch ({EmittedFrameworkTypeNames.Exception} __refusal) "
            + $"when (!{EmittedTypeNames.VerificationContext}.IsOperationalFailure(__refusal))");
        sb.AppendLine("                    {");
        sb.AppendLine(
            $"                        ctx.Unverified(\"{Escape(label)} states a value the slot "
            + "refused: \" + __refusal.Message);");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");

        sb.AppendLine($"                    if (!{CommonEmitter.RuntimeEquality}.AreEqual<{slot}>({fieldAccess}, {expectationLocal}))");
        sb.AppendLine("                    {");
        sb.AppendLine($"                        ctx.Fail({CommonEmitter.RuntimeRender}.Describe({fieldAccess}) ?? \"null\", {CommonEmitter.RuntimeRender}.Describe({expectationLocal}) ?? \"null\", \"{Escape(label)}\");");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");
    }

    private static string VariantRecordType(string variantTypeName) =>
        CommonEmitter.VariantBackingType(variantTypeName);

    [System.ThreadStatic]
    private static RejectionScope? _names;

    private static RejectionScope Names() =>
        _names ?? throw new InvalidOperationException(
            "the manifest emitter's name scope is established by Emit");

    private static VariantDomainIndex Domains() => Names().Domains;

    [System.ThreadStatic]
    private static ModuleAnalysis? _aliases;

    private static string SlotBaseName(TypeRef fieldType) =>
        _aliases is null
            ? fieldType.Name
            : _aliases.BaseTypeName(fieldType);

    private static bool OwnsTypeCases(ModuleDecl module, string declName, TransitionsBlock transitions) =>
        transitions.TargetField is null
        && module.Declarations.OfType<UnionDecl>().Any(u => u.Name == declName && u.TypeCases.Count > 0);

    private static void EmitTransitionRunBody(
        StringBuilder sb, string declName, TransitionsBlock transitions,
        VerifyAssertion assertion, ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        var call = (CallExpr)assertion.Inputs[0];
        var transitionName = ((IdentifierExpr)call.Target).Name;
        var entry = transitions.EntryCalledBy(call)
            ?? transitions.Entries.FirstOrDefault(e => e.Name == transitionName);
        var emittedArgs = new List<string>();
        var providedCapabilities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var positionalIndex = 0;
        var ownedCapabilityIndex = 0;
        foreach (var arg in call.Arguments)
        {
            if (arg is FieldAssignment fa)
            {
                emittedArgs.Add(
                    $"{CapabilityArgumentName(fa.Path[0])}: "
                    + CoerceOwnedCapabilityValue(
                        sb, fa.Value, CapabilityTypeRef(fa.Path[0]), ref ownedCapabilityIndex));
                providedCapabilities.Add(fa.Path[0]);
            }
            else
            {
                var slot = RowSlotOf(arg)
                    ?? Analysis.Binding.Typer.PositionalRowSlot(declName, entry, transitions, positionalIndex);
                positionalIndex++;
                emittedArgs.Add(slot is { Kind: RowSlotKind.Capability }
                    ? CoerceOwnedCapabilityValue(sb, arg, slot.Value.Type, ref ownedCapabilityIndex)
                    : CoerceValue(arg, ExpressionEmitter.AtRowInstance(call, slot?.Type)));
                if (slot is { Kind: RowSlotKind.Capability } capability)
                    providedCapabilities.Add(capability.Name);
            }
        }
        foreach (var cap in transitions.Capabilities)
        {
            if (providedCapabilities.Contains(cap))
                continue;
            var ctxAccess = CapabilityContextAccess(cap);
            if (ctxAccess is null) continue;
            emittedArgs.Add($"{CommonEmitter.ToCamelCase(cap)}: {ctxAccess}");
        }
        var transitionsType = CommonEmitter.ResolveDeclaredTypeName(
            module.Name, EmittedTypeNames.ForTransitions(declName));
        // A generic host is the instantiation the row's subject spells.
        var ownerCs = ExpressionEmitter.EmittedTypeOf(call) is var typed and not ExpressionEmitter.UntypedFragment
            ? typed
            : CommonEmitter.ResolveTypeName(declName);
        var stateCs = TransitionEmitter.StateTypeOf(ownerCs, GovernedFields(module, declName), transitions.TargetField);
        var typeArguments = ExpressionEmitter.UnionTypeArgumentsOf(call) is { Count: > 0 } pinned
            ? $"<{string.Join(", ", pinned)}>"
            : "";
        var callExpr = SubjectCall(new RowCall(
            $"{transitionsType}.{transitionName}{typeArguments}({string.Join(", ", emittedArgs)})",
            $"{EmittedTypeNames.Result}<{ownerCs}, {TransitionEmitter.ChannelTypeOf(transitions, stateCs)}>"), function: null);

        var expected = assertion.Expected;
        if (expected.RejectsValue is { } rejectsValue && TransitionRejections.NamesNotAllowed(rejectsValue))
        {
            sb.AppendLine($"                    {callExpr.Type} __result = {callExpr.Expression};");
            sb.AppendLine("                    if (!__result.IsError || !__result.Error.IsNotAllowed)");
            sb.AppendLine("                    {");
            sb.AppendLine(
                "                        ctx.Fail(__result.IsError ? __result.Error.ToString() : \"<ok>\", "
                + $"\"{TransitionRejections.NotAllowed}\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
            sb.AppendLine("                    ctx.Pass();");
        }
        else if (expected.RejectsValue is not null)
        {
            var error = TransitionRejections.BlockError(transitions, _aliases!);
            EmitRejectsCheck(
                sb, callExpr, expected.RejectsValue,
                error?.Name,
                module, importedModules,
                errorAccess: "__result.Error.RejectedError",
                channels: error is null ? null : RejectionHeads.SingleChannel(error));
        }
        else if (expected.PatternItems is not null)
        {
            sb.AppendLine($"                    {callExpr.Type} __result = {callExpr.Expression};");
            sb.AppendLine("                    if (__result.IsError)");
            sb.AppendLine("                    {");
            sb.AppendLine($"                        ctx.Fail(\"rejects \" + ({CommonEmitter.RuntimeRender}.Describe(__result.Error) ?? \"<error>\"), \"<value>\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
            sb.AppendLine($"                    {ownerCs} __value = __result.Value;");
            EmitPatternItems(
                sb, expected.PatternItems, "__value",
                TypeRef.Simple(declName, assertion.Location), module, importedModules);
        }
        else if (expected.EqualityValue is not null)
        {
            sb.AppendLine($"                    {callExpr.Type} __result = {callExpr.Expression};");
            sb.AppendLine("                    if (__result.IsError)");
            sb.AppendLine("                    {");
            sb.AppendLine($"                        ctx.Fail(\"rejects \" + ({CommonEmitter.RuntimeRender}.Describe(__result.Error) ?? \"<error>\"), \"<value>\");");
            sb.AppendLine("                        return;");
            sb.AppendLine("                    }");
            sb.AppendLine($"                    {ownerCs} __actual = __result.Value;");
            var owns = OwnsTypeCases(module, declName, transitions);
            var expectedCode = owns
                ? ExpressionEmitter.EmitAtCheckedSlot(expected.EqualityValue, TypeRef.Simple(declName))
                : EmitValue(expected.EqualityValue);
            var expectedType = owns ? ownerCs : ExpressionEmitter.EmittedTypeOf(expected.EqualityValue);
            sb.AppendLine($"                    {expectedType} __expected = {expectedCode};");
            EmitComparisonOrEqualityCheck(sb, expected.ComparisonOp, castType: null, "__actual", "__expected");
        }
        else
        {
            sb.AppendLine($"                    _ = {callExpr.Expression};");
            sb.AppendLine("                    ctx.Pass();");
        }
    }

    private static IReadOnlyList<FieldDecl> GovernedFields(ModuleDecl module, string declName) =>
        module.Declarations.Select(d => d switch
        {
            ShapeDecl shape when shape.Name == declName => shape.Fields,
            EntityDecl entity when entity.Name == declName => entity.Fields,
            _ => null,
        }).FirstOrDefault(fields => fields is not null) ?? [];

    private static string BuildFunctionCall(
        StringBuilder sb, VerifyAssertion assertion, FunctionDecl func, string functionsClass, bool prepareInputs = false)
    {
        var args = new List<string>();
        var capabilityArgs = new List<(string Name, string Value)>();
        var providedCapabilities = new HashSet<string>(StringComparer.Ordinal);
        var ownedCapabilityIndex = 0;
        var argumentLocals = prepareInputs ? new List<string>() : null;
        var capabilityLocals = prepareInputs ? new List<string>() : null;
        var nextArgument = 0;
        string Prepare(string expression, TypeRef? type, List<string>? locals)
        {
            if (locals is null) return expression;
            var name = $"__argument{nextArgument++}";
            var declared = type is null ? "var" : CommonEmitter.ResolveType(type);
            locals.Add($"                    {declared} {name} = {expression};");
            return name;
        }

        var slots = _aliases?.Typed.WrittenRowSlotsOf(assertion) ?? [];
        foreach (var slot in slots)
        {
            switch (slot.Kind)
            {
                case RowSlotKind.Capability:
                    capabilityArgs.Add((slot.Name, Prepare(CoerceOwnedCapabilityValue(
                        sb, slot.Input, slot.Declared, ref ownedCapabilityIndex), slot.Declared, capabilityLocals)));
                    providedCapabilities.Add(slot.Name);
                    break;
                case RowSlotKind.Parameter:
                    args.Add(Prepare(CoerceValue(slot.Input, slot.Declared), slot.Declared, argumentLocals));
                    break;
            }
        }

        if (func.Kind == FunctionKind.Contextual)
        {
            foreach (var cap in func.Capabilities)
            {
                if (providedCapabilities.Contains(cap))
                    continue;
                var ctxAccess = CapabilityContextAccess(cap);
                if (ctxAccess is null) continue;
                capabilityArgs.Add((cap, Prepare(ctxAccess, Analysis.Capabilities.DeclaredType(cap), capabilityLocals)));
            }
        }

        var allArgs = new List<string>(args);
        foreach (var (name, value) in capabilityArgs)
            allArgs.Add($"{CapabilityArgumentName(name)}: {value}");

        if (argumentLocals is not null && capabilityLocals is not null)
            foreach (var local in argumentLocals.Concat(capabilityLocals))
                sb.AppendLine(local);
        var emittedFunctions = CommonEmitter.ResolveDeclaredTypeName(_aliases!.Module.Name, functionsClass);
        return $"{emittedFunctions}.{func.Name}({string.Join(", ", allArgs)})";
    }

    internal static string? CapabilityContextAccess(string capability) => capability switch
    {
        "Moment" => "ctx.Now",
        "CauseId" => "ctx.CauseId",
        "Collation" => "ctx.Collation",
        // Seed is withdrawn (ADR-0017) and is not a forwardable capability.
        _ => null,
    };

    private static (TypeRef? Type, string Name, RowSlotKind Kind)? RowSlotOf(AstNode argument) =>
        _aliases?.Typed.RowSlotOf(argument) is { } slot ? (slot.Declared, slot.Name, slot.Kind) : null;

    internal static TypeRef? CapabilityTypeRef(string capability) =>
        Analysis.Capabilities.DeclaredType(capability);

    private static string CapabilityArgumentName(string written) =>
        CommonEmitter.ToCamelCase(Analysis.Capabilities.Resolve(written) ?? written);

    private static (bool ReturnsResult, TypeRef SuccessType) ResolveResultShape(FunctionDecl func)
    {
        if (ExternContracts.ReturnsResult(func))
            return (true, ExternContracts.GetSuccessType(func));
        return (false, func.ReturnType);
    }

    private static void EmitEqualityCheck(
        StringBuilder sb, RowCall callExpr, AstNode expectedValue, bool returnsResult, bool emits, TypeRef successType,
        string comparisonOp = "==")
    {
        EmitUnwrapSuccessValue(sb, callExpr, successType, returnsResult, emits, "__actual");

        var expectation = ExpectationOf(expectedValue, successType, "__expectedInput");
        var refusedFlag = EmitExpectationLocal(sb, "__expected", expectation);
        var actual = EmitComparisonActual(sb, "__actual", successType, expectation);

        var castType = expectation.ComparisonType is { } joined
            ? CommonEmitter.ResolveType(joined) : LiteralCastType(expectedValue, successType);
        EmitComparisonOrEqualityCheck(
            sb, comparisonOp, castType, actual, "__expected", expectation.ComparisonType?.Type ?? successType, refusedFlag);
    }

    private static string EmitComparisonActual(
        StringBuilder sb, string actual, TypeRef? declaredType, Expectation expectation,
        string local = "__comparisonActual")
    {
        if (expectation.ComparisonType is not { } comparison || declaredType is null
            || _aliases?.BindType(declaredType) is not { } actualType)
            return actual;
        var converted = ExpressionEmitter.ConvertComparisonValue(actual, actualType, comparison)
            ?? throw new InvalidOperationException("The numeric comparison join has no exact operand conversion.");
        sb.AppendLine($"                    {CommonEmitter.ResolveType(comparison)} {local} = {converted};");
        return local;
    }

    private static void EmitComparisonOrEqualityCheck(
        StringBuilder sb, string comparisonOp, string? castType, string actualVar, string expectedVar,
        TypeRef? declaredType = null, string? refusedFlag = null)
    {
        var actualHops = ExpressionEmitter.EmitAliasHopsDown(actualVar, declaredType);
        var expectedHops = ExpressionEmitter.EmitAliasHopsDown(expectedVar, declaredType);
        var actualCast = castType is not null ? $"({castType})({actualHops})" : $"(object?){actualVar}";
        var expectedCast = OrRaw(
            refusedFlag,
            castType is not null ? $"({castType})({expectedHops})" : $"(object?){expectedVar}",
            castType is not null ? $"({castType})({expectedVar}Raw)" : $"(object?){expectedVar}Raw");
        var expectedRender = OrRaw(
            refusedFlag,
            $"{CommonEmitter.RuntimeRender}.Describe({expectedVar})",
            $"{CommonEmitter.RuntimeRender}.Describe({expectedVar}Raw)");
        var cmpType = castType ?? "object?";

        string condition = comparisonOp switch
        {
            "==" => $"{CommonEmitter.RuntimeEquality}.AreEqual<{cmpType}>({actualCast}, {expectedCast})",
            "!=" => $"!{CommonEmitter.RuntimeEquality}.AreEqual<{cmpType}>({actualCast}, {expectedCast})",
            "<"  => $"{CommonEmitter.OrderingCall(cmpType, actualCast, expectedCast)} < 0",
            "<=" => $"{CommonEmitter.OrderingCall(cmpType, actualCast, expectedCast)} <= 0",
            ">"  => $"{CommonEmitter.OrderingCall(cmpType, actualCast, expectedCast)} > 0",
            ">=" => $"{CommonEmitter.OrderingCall(cmpType, actualCast, expectedCast)} >= 0",
            _    => throw new InvalidOperationException($"unsupported comparison operator `{comparisonOp}`"),
        };
        var failExpected = comparisonOp == "=="
            ? $"{expectedRender} ?? \"null\""
            : $"$\"{{\"{comparisonOp}\"}} {{({expectedRender} ?? \"null\")}}\"";

        sb.AppendLine($"                    if ({condition})");
        sb.AppendLine("                        ctx.Pass();");
        sb.AppendLine("                    else");
        sb.AppendLine($"                        ctx.Fail({CommonEmitter.RuntimeRender}.Describe({actualVar}) ?? \"null\", {failExpected});");
    }

    private static string? LiteralCastType(AstNode expectedNode, TypeRef? targetType)
    {
        if (expectedNode is UnaryExpr { Operator: "-", Operand: LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal } negated })
            return LiteralCastType(negated, targetType);
        if (expectedNode is not LiteralExpr lit) return null;
        if (HoldsTypeCases(targetType)) return null;
        return lit.Kind switch
        {
            LiteralKind.Decimal => CommonEmitter.MapType("Rational"),
            LiteralKind.Integer => CommonEmitter.MapType("Rational"),
            LiteralKind.HexByte => CommonEmitter.MapType("Rational"),
            LiteralKind.Boolean => "bool",
            LiteralKind.String => CommonEmitter.StringLiteralHostType(targetType?.Name)
                ?? CommonEmitter.StringLiteralHostType(AliasBaseName(targetType))
                ?? "string",
            _ => null,
        };
    }

    private static bool HoldsTypeCases(TypeRef? type) =>
        type is not null && _aliases?.BindType(type) is { } bound
        && _aliases.ResolveBaseType(bound)?.Base is { } resolved
        && _aliases.VariantDomainOf(resolved, _aliases.VariantInjectionScope()) is { HasTypeCases: true };

    private static string? AliasBaseName(TypeRef? type) =>
        type is not null && _aliases?.BindType(type) is { } bound
        && _aliases.ResolveBaseType(bound) is { AliasHops: > 0, Base: var resolved }
            ? resolved.Type.Name
            : null;

    private static void EmitRejectsCheck(
        StringBuilder sb, RowCall callExpr, AstNode rejectsValue,
        string? declaredErrorType, ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules,
        string errorAccess = "__result.Error", ChannelSet? channels = null)
    {
        sb.AppendLine($"                    {callExpr.Type} __result = {callExpr.Expression};");
        sb.AppendLine("                    if (!__result.IsError)");
        sb.AppendLine("                    {");
        sb.AppendLine("                        ctx.Fail(\"<ok>\", \"<rejection>\");");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");

        var target = channels is not null
            ? RejectionForms.ResolveTarget(rejectsValue, channels, Names())
            : RejectionForms.ResolveTarget(rejectsValue, declaredErrorType, Names());

        if (target.Kind is RejectionTargetKind.NoForm or RejectionTargetKind.UnknownChannel)
        {
            var reason = target.Kind == RejectionTargetKind.NoForm
                ? "the `rejects` expectation names no error member"
                : "the error this call rejects with names no declared type";
            sb.AppendLine($"                    ctx.Unverified(\"{Escape(reason)}\");");
            return;
        }

        if (!target.IsResolved)
        {
            EmitRejectsMemberFailure(sb, target, declaredErrorType, errorAccess);
            return;
        }

        var form = target.Form;
        var qualifiedVariant =
            $"{CommonEmitter.ResolveDeclaredTypeName(target.Domain!.DeclaringModule!, target.Domain.Name)}.{form.Variant}";
        var payload = PayloadItems(form, target.Domain);
        var binding = payload is { Count: > 0 } ? " __rejected" : string.Empty;
        EmitRejectsMemberTest(sb, qualifiedVariant, form.Variant, binding, errorAccess);

        if (payload is not null)
        {
            for (var i = 0; i < payload.Count; i++)
            {
                var (field, value) = payload[i];
                EmitPayloadFieldCheck(
                    sb,
                    $"__rejected.{field.Name}",
                    BindPayloadValue(value, field.Type, module),
                    field.Type,
                    $"__rejExp{i}",
                    $"{form.Variant}.{field.Name}");
            }
        }

        sb.AppendLine("                    ctx.Pass();");
    }

    private static bool NeedsChannelRow(ChannelSet channels) =>
        channels.ListsChannels;

    private static void EmitChannelRejectsCheck(
        StringBuilder sb, RowCall callExpr, AstNode rejectsValue, ChannelSet channels,
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        sb.AppendLine($"                    {callExpr.Type} __result = {callExpr.Expression};");
        sb.AppendLine("                    if (!__result.IsError)");
        sb.AppendLine("                    {");
        sb.AppendLine("                        ctx.Fail(\"<ok>\", \"<rejection>\");");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");

        if (RejectionForms.Resolve(rejectsValue) is not { } form)
        {
            sb.AppendLine($"                    ctx.Unverified(\"{Escape("the `rejects` expectation names no error member")}\");");
            return;
        }
        var errorAccess = channels.Groups.Count > 1 ? "__result.Error.Kind" : "__result.Error";
        var spelled = form.Spelling;
        var judged = RejectionHeads.Judge(form, channels, Names());
        var kind = judged.Verdict == HeadVerdict.Resolved ? judged.Kind : null;
        if (kind is null)
        {
            var message = $"{spelled} is not a rejection of {channels.Spelling}, the channels this call rejects with";
            sb.AppendLine(
                $"                    ctx.Fail(({ActualRejection("__result.Error")}), \"{Escape(spelled)}\", \"{Escape(message)}\");");
            return;
        }

        EmitResolvedRejectionCheck(sb, form, kind, module, errorAccess);
    }

    private static void EmitThrowingCheckRow(
        StringBuilder sb, RowCall call, FunctionDecl func, AstNode expected, ModuleDecl module, ChannelSet channels)
    {
        var target = RejectionForms.ResolveTarget(expected, channels, Names());
        var function = Escape($"{module.Name}.{func.Name}");
        sb.AppendLine($"                    object? __thrown = {EmittedTypeNames.VerificationContext}.CaptureThrowingCheck<{call.Type}>(\"{function}\", () => {call.Expression});");
        sb.AppendLine("                    if (__thrown is null)");
        sb.AppendLine("                    {");
        sb.AppendLine("                        ctx.Fail(\"<ok>\", \"<rejection>\");");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");
        if (target is not { IsResolved: true, Domain: { } domain, Member: { } member })
        {
            sb.AppendLine($"                    ctx.Fail(__thrown.GetType().Name, \"{Escape(target.Form.Spelling)}\");");
            return;
        }
        EmitResolvedRejectionCheck(sb, target.Form, new RejectionKind(domain, member), module, "__thrown");
    }

    private static void EmitResolvedRejectionCheck(
        StringBuilder sb, RejectionForm form, RejectionKind kind, ModuleDecl module, string errorAccess)
    {
        var payload = PayloadItems(form, kind.Group);
        var binding = payload is { Count: > 0 } ? " __rejected" : string.Empty;
        sb.AppendLine($"                    if ({errorAccess} is not {ExpressionEmitter.KindPatternType(kind)}{binding})");
        sb.AppendLine("                    {");
        sb.AppendLine($"                        ctx.Fail(({errorAccess})?.GetType().Name ?? \"<null>\", \"{Escape(form.Variant)}\");");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");
        if (payload is not null)
        {
            for (var i = 0; i < payload.Count; i++)
            {
                var (field, value) = payload[i];
                EmitPayloadFieldCheck(
                    sb,
                    $"__rejected.{field.Name}",
                    BindPayloadValue(value, field.Type, module),
                    field.Type,
                    $"__rejExp{i}",
                    $"{form.Variant}.{field.Name}");
            }
        }
        sb.AppendLine("                    ctx.Pass();");
    }

    private static void EmitRejectsMemberTest(
        StringBuilder sb, string qualifiedVariant, string variant, string binding, string errorAccess)
    {
        sb.AppendLine($"                    if ({errorAccess} is not {VariantRecordType(qualifiedVariant)}{binding})");
        sb.AppendLine("                    {");
        sb.AppendLine(
            $"                        ctx.Fail({ActualRejection(errorAccess)}, "
            + $"\"{Escape(variant)}\");");
        sb.AppendLine("                        return;");
        sb.AppendLine("                    }");
    }

    private static string ActualRejection(string errorAccess) =>
        errorAccess == "__result.Error"
            ? "__result.Error?.GetType().Name ?? \"<null>\""
            : $"{errorAccess}?.GetType().Name ?? __result.Error.ToString()";

    private static void EmitRejectsMemberFailure(
        StringBuilder sb, RejectionTarget target, string? declaredErrorType, string errorAccess)
    {
        var spelled = target.Form.Owner is null
            ? target.Form.Variant
            : $"{target.Form.Owner}.{target.Form.Variant}";
        var message = declaredErrorType is null
            ? $"{spelled} is not a member of the error this call rejects with"
            : $"{spelled} is not a member of {declaredErrorType}, the error this call rejects with";
        var actual = declaredErrorType is null
            ? $"({ActualRejection(errorAccess)})"
            : $"\"{Escape(declaredErrorType)}.\" + ({ActualRejection(errorAccess)})";
        sb.AppendLine(
            $"                    ctx.Fail({actual}, \"{Escape(spelled)}\", \"{Escape(message)}\");");
    }

    private static List<(FieldDecl Field, AstNode Value)>? PayloadItems(
        RejectionForm form, VariantDomain domain)
    {
        if (!form.HasPayload)
            return null;

        var fields = domain.PayloadOf(form.Variant) ?? [];
        var items = new List<(FieldDecl Field, AstNode Value)>();

        FieldDecl? ByName(IReadOnlyList<string> path) =>
            path.Count == 1
                ? fields.FirstOrDefault(f => string.Equals(f.Name, path[0], StringComparison.Ordinal))
                : null;

        foreach (var assignment in form.NamedPayload ?? [])
            if (ByName(assignment.Path) is { } named)
                items.Add((named, assignment.Value));

        var positional = form.PositionalPayload ?? [];
        for (var i = 0; i < positional.Count && i < fields.Count; i++)
            items.Add((fields[i], positional[i]));

        return items;
    }

    private static void EmitPatternCheck(
        StringBuilder sb, RowCall callExpr, IReadOnlyList<VerifyPatternItem> items,
        bool returnsResult, bool emits, TypeRef successType, ModuleDecl module,
        IReadOnlyList<ModuleDecl> importedModules)
    {
        EmitUnwrapSuccessValue(sb, callExpr, successType, returnsResult, emits, "__value");

        EmitPatternItems(sb, items, "__value", successType, module, importedModules);
    }

    private static void EmitPatternItems(
        StringBuilder sb, IReadOnlyList<VerifyPatternItem> items,
        string subjectVar, TypeRef subjectType,
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        var localFunctions = new HashSet<string>(
            module.Declarations.OfType<FunctionDecl>().Select(f => f.Name), StringComparer.Ordinal);
        var analysisModules = importedModules.Any(candidate => ReferenceEquals(candidate, module))
            ? importedModules
            : [module, .. importedModules];
        var analysis = ModuleAnalysis.Build(module, analysisModules);
        var subjectMembers = Analysis.Binding.SubjectMemberBindings.FieldTypes(subjectType, analysis);
        sb.AppendLine("                    string? __mismatch = null;");
        for (var itemIndex = 0; itemIndex < items.Count; itemIndex++)
        {
            var item = items[itemIndex];
            if (item.Field is not null)
            {
                var field = item.Field;
                var access = EmitPatternAccess(
                    subjectVar, subjectType, field, analysis);
                var label = string.Join(".", field.Path);
                var fieldType = analysis.Typed.ComparisonSlotAt(field.Value)?.Type;
                var expectation = ExpectationOf(
                    field.Value, fieldType, $"__patExp{itemIndex}Input");
                var expectedCode = expectation.Raw;
                string? patternRefused = null;
                if (expectation.Lifts)
                {
                    expectedCode = $"__patExp{itemIndex}";
                    patternRefused = EmitExpectationLocal(sb, expectedCode, expectation);
                }
                var actual = EmitComparisonActual(sb, access, fieldType, expectation, $"__patActual{itemIndex}");
                var declaredType = expectation.ComparisonType?.Type ?? fieldType;
                var castType = expectation.ComparisonType is { } common
                    ? CommonEmitter.ResolveType(common) : LiteralCastType(field.Value, fieldType);
                string actualCast, expectedCast;
                if (castType is not null)
                {
                    actualCast = $"({castType})({ExpressionEmitter.EmitAliasHopsDown(actual, declaredType)})";
                    expectedCast = OrRaw(
                        patternRefused,
                        $"({castType})({ExpressionEmitter.EmitAliasHopsDown(expectedCode, declaredType)})",
                        $"({castType})({expectedCode}Raw)");
                }
                else
                {
                    actualCast = $"(object?){actual}";
                    expectedCast = OrRaw(
                        patternRefused, $"(object?){expectedCode}", $"(object?){expectedCode}Raw");
                }
                var cmpType = castType ?? "object?";
                sb.AppendLine($"                    if (__mismatch is null && !{CommonEmitter.RuntimeEquality}.AreEqual<{cmpType}>({actualCast}, {expectedCast}))");
                sb.AppendLine($"                        __mismatch = \"{Escape(label)}\";");
            }
            else
            {
                var subjectBindings = Analysis.Binding.SubjectMemberBindings.Collect(
                    item.Predicate!, subjectMembers, analysis, analysis.Typed);
                var rewrite = new PredicateRewrite(
                    subjectVar,
                    localFunctions,
                    EmittedTypeNames.FunctionsClass(module.Name),
                    subjectBindings);
                var rooted = RootSubjectMembers(item.Predicate!, rewrite);
                var rootedScope = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [subjectVar] = subjectType.Name,
                };
                var rootedTypes = new Dictionary<string, TypeRef>(StringComparer.Ordinal)
                {
                    [subjectVar] = subjectType,
                };
                var rootedExpression = new Analysis.Binding.ExpressionRoot(
                    rooted, rootedScope, rootedTypes);
                ExpressionEmitter.AddExpressionTypes(
                    Analysis.Binding.ExpressionTypes.ForEmission(rootedExpression, analysis));
                ExpressionEmitter.AddTemporalMemberShapes(rootedExpression, analysis);
                ExpressionEmitter.AddIntrinsicOperations(
                    Analysis.IntrinsicOperations.Collect(rootedExpression, analysis));
                ExpressionEmitter.AddBytesMemberShapes(
                    Analysis.BytesMembers.Collect(rootedExpression, analysis));
                var predicateCode = EmitValue(rooted);
                var label = TrulicExpressionFormatter.Format(
                    _authoredPredicates?.TryGetValue(item.Location, out var authored) == true ? authored : item.Predicate!);
                sb.AppendLine($"                    if (__mismatch is null && !({predicateCode}))");
                sb.AppendLine($"                        __mismatch = \"{Escape(label)}\";");
            }
        }
        sb.AppendLine("                    if (__mismatch is null) ctx.Pass();");
        sb.AppendLine("                    else ctx.Fail($\"mismatch at {__mismatch}\", \"<pattern>\");");
    }

    internal readonly record struct PredicateRewrite(
        string SubjectVar,
        ISet<string> LocalFunctions,
        string FunctionsClass,
        Analysis.Binding.SubjectMemberBindings SubjectBindings);

    private static IdentifierExpr SubjectAt(string subjectVar, SourceLocation at) =>
        new(subjectVar, at) { End = at };

    internal static AstNode RootSubjectMembers(AstNode node, PredicateRewrite ctx)
    {
        switch (node)
        {
            case IdentifierExpr id when IsSubjectMember(id, ctx):
                return new MemberAccessExpr(SubjectAt(ctx.SubjectVar, id.Location), id.Name, id.Location)
                {
                    End = id.End,
                };

            case QualifiedIdentifierExpr qid when qid.Parts.Count > 0 && IsSubjectMember(qid, ctx):
                AstNode rooted = SubjectAt(ctx.SubjectVar, qid.Location);
                var width = -1;
                for (var index = 0; index < qid.Parts.Count; index++)
                {
                    width += qid.Parts[index].Length + 1;
                    rooted = new MemberAccessExpr(rooted, qid.Parts[index], qid.Location)
                    {
                        End = (index == qid.Parts.Count - 1 ? qid.End : null)
                            ?? new SourceLocation(qid.Location.Line, qid.Location.Column + width),
                    };
                }
                return rooted;

            case BinaryExpr bin:
                return bin with
                {
                    Left = RootSubjectMembers(bin.Left, ctx),
                    Right = RootSubjectMembers(bin.Right, ctx),
                };

            case UnaryExpr un:
                return un with { Operand = RootSubjectMembers(un.Operand, ctx) };

            case CallExpr call:
                var target = call.Target is IdentifierExpr fn && ctx.LocalFunctions.Contains(fn.Name)
                    ? new QualifiedIdentifierExpr([ctx.FunctionsClass, fn.Name], fn.Location)
                    : RootSubjectMembers(call.Target, ctx);
                return call with
                {
                    Target = target,
                    Arguments = call.Arguments.Select(RootAssignment).ToList(),
                };

            case MemberAccessExpr ma:
                return ma with { Object = RootSubjectMembers(ma.Object, ctx) };

            case IndexExpr idx:
                return idx with
                {
                    Collection = RootSubjectMembers(idx.Collection, ctx),
                    Index = RootSubjectMembers(idx.Index, ctx),
                };

            case ListExpr list:
                return list with { Elements = list.Elements.Select(e => RootSubjectMembers(e, ctx)).ToList() };

            case SomeExpr some:
                return some with { Value = RootSubjectMembers(some.Value, ctx) };

            case IfExpr ife:
                return ife with
                {
                    Condition = RootSubjectMembers(ife.Condition, ctx),
                    ThenBranch = RootSubjectMembers(ife.ThenBranch, ctx),
                    ElseBranch = RootSubjectMembers(ife.ElseBranch, ctx),
                };

            case LambdaExpr lambda:
                var bodyCtx = ShadowBindings(ctx, new[] { lambda.Parameter });
                return lambda with { Body = RootSubjectMembers(lambda.Body, bodyCtx) };

            case RoundedExpr rounded:
                return rounded with { Operand = RootSubjectMembers(rounded.Operand, ctx) };

            case WithExpr withExpr:
                return withExpr with
                {
                    Base = RootSubjectMembers(withExpr.Base, ctx),
                    Assignments = withExpr.Assignments.Select(RootAssignment).ToList(),
                };

            case ConstructExpr construct:
                return construct with
                {
                    Assignments = construct.Assignments
                        .Select(a => (FieldAssignment)RootAssignment(a)).ToList(),
                };

            case MatchExpr match:
                return match with
                {
                    Subject = RootSubjectMembers(match.Subject, ctx),
                    Arms = match.Arms.Select(arm =>
                    {
                        var armCtx = ShadowBindings(
                            ctx, Analysis.Binding.ExpressionTypes.ArmBoundNames(match, arm));
                        return arm with
                        {
                            Guard = arm.Guard is null ? null : RootSubjectMembers(arm.Guard, armCtx),
                            Body = RootSubjectMembers(arm.Body, armCtx),
                        };
                    }).ToList(),
                };

            case TableExpr table:
                return table with
                {
                    InputVars = table.InputVars.Select(v => RootSubjectMembers(v, ctx)).ToList(),
                    Rows = table.Rows.Select(row =>
                    {
                        var rowCtx = ShadowBindings(ctx, row.Patterns
                            .SelectMany(pattern => Analysis.Binding.ExpressionTypes.ArmBoundNames(pattern)));
                        return row with { Result = RootSubjectMembers(row.Result, rowCtx) };
                    }).ToList(),
                };

            case ExprStatement exprStmt:
                return exprStmt with { Expression = RootSubjectMembers(exprStmt.Expression, ctx) };

            case ReturnStatement ret:
                return ret with { Value = RootSubjectMembers(ret.Value, ctx) };

            case LiteralExpr:
            case NoneExpr:
            case IdentifierExpr:
            case QualifiedIdentifierExpr:
            case ItExpr:
                return node;

            default:
                throw new InvalidOperationException(
                    $"RootSubjectMembers cannot rewrite {node.GetType().Name} in a verify "
                    + "predicate; it is not a predicate-position expression node.");
        }

        AstNode RootAssignment(AstNode assignment) => assignment switch
        {
            FieldAssignment fa => fa with { Value = RootSubjectMembers(fa.Value, ctx) },
            IndexedFieldAssignment ifa => ifa with
            {
                Segments = ifa.Segments.Select(s => s.Index is null
                    ? s
                    : s with { Index = RootSubjectMembers(s.Index, ctx) }).ToList(),
                Value = RootSubjectMembers(ifa.Value, ctx),
            },
            _ => RootSubjectMembers(assignment, ctx),
        };

        static bool IsSubjectMember(AstNode candidate, PredicateRewrite rewrite) =>
            rewrite.SubjectBindings.Contains(candidate);
    }

    private static IEnumerable<T> EnumerateWithOwnedContext<T>(IEnumerable<T> source)
    {
        try
        {
            foreach (var item in source)
                yield return item;
        }
        finally
        {
            ClearEmissionContext();
        }
    }

    internal static void ClearEmissionContext()
    {
        _names = null;
        _aliases = null;
        _authoredPredicates = null;
        _emittedCases = null;
    }

    internal static bool EmissionContextCleared =>
        _names is null && _aliases is null && _authoredPredicates is null && _emittedCases is null;

    [System.ThreadStatic]
    private static Dictionary<SourceLocation, EmittedEvent>? _emittedCases;

    private sealed record EmittedCase(
        BoundType Union, string Case, IReadOnlyList<(string Name, TypeRef Type)> Payload, TypeRef? Held, bool Wrapped);

    private sealed record EmittedEvent(EmittedCase? Case, string? Declined);

    private static Dictionary<SourceLocation, EmittedEvent> EmittedCases(ModuleDecl module, ModuleAnalysis analysis)
    {
        var cases = new Dictionary<SourceLocation, EmittedEvent>();
        var scope = analysis.VariantInjectionScope();
        foreach (var emitted in module.Declarations.OfType<FunctionDecl>()
                     .SelectMany(function => function.VerifyBlocks)
                     .SelectMany(block => block.Assertions)
                     .SelectMany(assertion => assertion.Expected.EmitsValues ?? []))
        {
            if (emitted is CallExpr { Target: var called } && analysis.CallCallee(called) is { } function)
            {
                cases[emitted.Location] = new EmittedEvent(null,
                    $"calls the function '{function.Name}', whose value the run does not compare with an event");
                continue;
            }
            var caseName = EventValueAnalyzer.CaseNameOf(emitted, analysis.Typed);
            var type = analysis.Typed.TypeOf(emitted);
            if (caseName is null
                || type is null
                || analysis.ResolveBaseType(type)?.Base is not { } union
                || analysis.VariantDomainOf(union, scope) is not { DeclaringModule: not null } domain
                || domain.PayloadOf(caseName) is not { } fields)
            {
                cases[emitted.Location] = new EmittedEvent(null, "names no case");
                continue;
            }
            // As `ExpressionEmitter.FieldTypeAt` reads a generic union's payload.
            var generic = union.TypeArguments.Count > 0 && analysis.GenericUnionOf(union) is not null;
            var payload = fields
                .Select(field => (field.Name, generic && analysis.BindType(field.Type) is { } bound
                    ? analysis.Instantiated(bound, union).Type
                    : field.Type))
                .ToList();
            var held = domain.TypeCaseOf(caseName) is not null
                ? analysis.CaseTypeOf(union, caseName, scope)?.Type
                : null;
            cases[emitted.Location] = new EmittedEvent(
                new EmittedCase(union, caseName, payload, held, domain.HasTypeCases), null);
        }
        return cases;
    }

    [System.ThreadStatic]
    private static Dictionary<SourceLocation, AstNode>? _authoredPredicates;

    private static Dictionary<SourceLocation, AstNode> AuthoredPredicates(ModuleDecl module)
    {
        var predicates = new Dictionary<SourceLocation, AstNode>();
        foreach (var item in module.Declarations.OfType<FunctionDecl>()
                     .SelectMany(function => function.VerifyBlocks)
                     .SelectMany(block => block.Assertions)
                     .SelectMany(assertion => assertion.Expected.PatternItems ?? []))
            if (item.Predicate is { } predicate)
                predicates[item.Location] = predicate;
        return predicates;
    }

    private static PredicateRewrite ShadowBindings(PredicateRewrite ctx, IEnumerable<string> boundNames)
    {
        var bound = boundNames as ICollection<string> ?? boundNames.ToList();
        var functions = ShadowSet(ctx.LocalFunctions, bound);
        if (ReferenceEquals(functions, ctx.LocalFunctions))
            return ctx;
        return ctx with { LocalFunctions = functions };
    }

    private static ISet<string> ShadowSet(ISet<string> set, ICollection<string> boundNames)
    {
        var shadowed = new HashSet<string>(
            boundNames.Where(set.Contains), StringComparer.Ordinal);
        if (shadowed.Count == 0)
            return set;
        return new HashSet<string>(set.Where(n => !shadowed.Contains(n)), StringComparer.Ordinal);
    }

    private static string EmitValue(AstNode node) => ExpressionEmitter.Emit(node);

    private static string CoerceValue(AstNode value, TypeRef? targetType) =>
        ExpressionEmitter.EmitCoerced(value, targetType);

    private static string CoerceOwnedCapabilityValue(
        StringBuilder sb, AstNode value, TypeRef? targetType, ref int index)
    {
        var emitted = CoerceValue(value, targetType);
        if (!string.Equals(targetType?.Name, "Collation", StringComparison.Ordinal))
            return emitted;
        var name = $"__collationInput{index++}";
        sb.AppendLine($"                    using {CommonEmitter.ResolveType(targetType!)} {name} = {emitted};");
        return name;
    }

    private readonly record struct Expectation(
        string Raw,
        string RawType,
        string? AliasType,
        string? Lift = null,
        IReadOnlyList<(string Type, string Expression)>? Inputs = null,
        BoundType? ComparisonType = null)
    {
        public bool Lifts => AliasType is not null;
    }

    private static Expectation ExpectationOf(
        AstNode value, TypeRef? targetType, string inputPrefix)
    {
        if (targetType is not null
            && value is ConstructExpr construct
            && ExpressionEmitter.StageConstructExpectation(
                construct, targetType, inputPrefix) is { } staged)
        {
            var rendered = TrulicExpressionFormatter.Format(value);
            return new Expectation(
                $"\"{CommonEmitter.EscapeStringLiteral(rendered)}\"",
                "string",
                CommonEmitter.ResolveType(targetType),
                staged.Lift,
                staged.Inputs);
        }
        if (targetType is not null
            && ExpressionEmitter.EmitAliasExpectation(value, targetType) is { } alias)
        {
            return new Expectation(alias.Raw, alias.RawType, alias.AliasType);
        }
        if (targetType is not null && _aliases is { } analysis
            && analysis.BindType(targetType) is { } target
            && (ExpressionEmitter.SourceTypeOf(value) ?? analysis.Typed.TypeOf(value)) is { } source
            && Analysis.Binding.ConversionLattice.HasNumericComparisonValue(source, analysis)
            && Analysis.Binding.ConversionLattice.HasNumericComparisonValue(target, analysis)
            && Analysis.Binding.ConversionLattice.ComparisonJoin(source, target, analysis) is { } common)
        {
            var converted = ExpressionEmitter.EmitComparisonValue(value, source, common, target)
                ?? throw new InvalidOperationException("The numeric comparison join has no exact expectation conversion.");
            return new Expectation(converted, CommonEmitter.ResolveType(common), null, ComparisonType: common);
        }
        var raw = ExpressionEmitter.EmitCoerced(value, targetType, typeUntypedNone: true);
        var lifted = ExpressionEmitter.EmitAliasLift(raw, targetType);
        return string.Equals(lifted, raw, StringComparison.Ordinal)
            ? new Expectation(raw, targetType is null || !ExpressionEmitter.FillsSlot(value, targetType)
                ? ExpressionEmitter.EmittedTypeOf(value)
                : CommonEmitter.ResolveType(targetType), null)
            : new Expectation(raw, ExpressionEmitter.EmittedTypeOf(value), CommonEmitter.ResolveType(targetType!));
    }

    private static string? EmitExpectationLocal(
        StringBuilder sb, string local, Expectation expectation)
    {
        if (!expectation.Lifts)
        {
            sb.AppendLine($"                    {expectation.RawType} {local} = {expectation.Raw};");
            return null;
        }

        if (expectation.Inputs is not null)
        {
            for (var i = 0; i < expectation.Inputs.Count; i++)
                sb.AppendLine($"                    {expectation.Inputs[i].Type} {local}Input{i} = {expectation.Inputs[i].Expression};");
        }
        sb.AppendLine($"                    {expectation.RawType} {local}Raw = {expectation.Raw};");
        sb.AppendLine($"                    {expectation.AliasType} {local} = default!;");
        sb.AppendLine($"                    bool {local}Refused = false;");
        sb.AppendLine("                    try");
        sb.AppendLine("                    {");
        var lifted = expectation.Lift ?? $"({expectation.AliasType})({local}Raw)";
        sb.AppendLine($"                        {local} = {lifted};");
        sb.AppendLine("                    }");
        sb.AppendLine($"                    catch ({EmittedFrameworkTypeNames.Exception} __refusal) "
            + $"when (!{EmittedTypeNames.VerificationContext}.IsOperationalFailure(__refusal))");
        sb.AppendLine("                    {");
        sb.AppendLine($"                        {local}Refused = true;");
        sb.AppendLine("                    }");
        return $"{local}Refused";
    }

    private static string OrRaw(string? refusedFlag, string lifted, string raw) =>
        refusedFlag is null ? lifted : $"({refusedFlag} ? {raw} : {lifted})";

    private static string AccessPath(string receiver, IReadOnlyList<string> path)
    {
        if (path.Count > 1 && path[^1] == "Length")
        {
            var inner = string.Join(".", path.Take(path.Count - 1).Prepend(receiver));
            return $"{EmittedTypeNames.TrulicString}.Length({inner})";
        }
        if (path.Count > 1 && path[^1] == "Text")
        {
            var inner = string.Join(".", path.Take(path.Count - 1).Prepend(receiver));
            return $"{EmittedTypeNames.TrulicText}.Of({inner})";
        }
        return string.Join(".", path.Prepend(receiver));
    }

    private static string EmitPatternAccess(
        string subjectVar,
        TypeRef subjectType,
        FieldAssignment field,
        ModuleAnalysis analysis)
    {
        var path = new QualifiedIdentifierExpr(
            [subjectVar, .. field.Path], field.Location) { End = field.End };
        var root = new Analysis.Binding.ExpressionRoot(
            path,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [subjectVar] = subjectType.Name,
            },
            new Dictionary<string, TypeRef>(StringComparer.Ordinal)
            {
                [subjectVar] = subjectType,
            });
        ExpressionEmitter.AddExpressionTypes(
            Analysis.Binding.ExpressionTypes.ForEmission(root, analysis));
        ExpressionEmitter.AddTemporalMemberShapes(root, analysis);
        ExpressionEmitter.AddBytesMemberShapes(Analysis.BytesMembers.Collect(root, analysis));
        ExpressionEmitter.AddValueHeadedQualifiedName(
            new Analysis.Binding.ValueHeadedQualifiedNames.Site(path.Location, path.End, subjectVar));
        return ExpressionEmitter.Emit(path);
    }

    private static string Escape(string s) => CommonEmitter.EscapeStringLiteral(s);

    private static string EmitFactEvent(
        AstNode evt, TypeRef union, ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules)
    {
        if (evt is not ConstructExpr construct)
            return CoerceValue(evt, union);

        var sourceTypeName = ExpressionEmitter.StripImportQualifier(construct.Type.Name);
        var parts = sourceTypeName.Split('.');
        var variant = parts.Length >= 2
            ? ResolveVariantAcrossModules(module, importedModules, parts[0], parts[^1])
            : null;
        if (variant is null)
            return CoerceValue(evt, union);

        var typeName = $"{ResolveDomainType(TypeRef.Simple(parts[0]))}.{parts[^1]}";

        var byName = construct.Assignments
            .Where(a => a.Path.Count == 1)
            .ToDictionary(a => a.Path[0], a => a);
        var args = variant.Fields.Select(f =>
            byName.TryGetValue(f.Name, out var a)
                ? CoerceValue(a.Value, ExpressionEmitter.FieldTypeAt(construct, f.Name, f.Type))
                : "default");
        return $"{typeName}({string.Join(", ", args)})";
    }

    private static string ResolveDomainType(TypeRef type)
    {
        var sourceName = ExpressionEmitter.StripImportQualifier(type.Name);
        if (_names?.Domains.DomainOf(sourceName) is { DeclaringModule: { } owner } domain)
            return CommonEmitter.ResolveDeclaredTypeName(owner, domain.Name);
        return CommonEmitter.ResolveType(type);
    }

    private static UnionVariant? ResolveVariantAcrossModules(
        ModuleDecl module, IReadOnlyList<ModuleDecl> importedModules,
        string unionName, string variantName)
    {
        foreach (var domain in VariantDomains.BuildIndex([module, .. importedModules], module).Visible)
            if (string.Equals(domain.Name, unionName, System.StringComparison.Ordinal)
                && domain.Variant(variantName) is { } variant)
                return variant;
        return null;
    }
}
