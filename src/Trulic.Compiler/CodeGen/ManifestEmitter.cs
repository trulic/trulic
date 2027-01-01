using System;
using System.Collections.Immutable;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Runtime.Internal.Verification;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes a module's verification manifest: one entry per verify row, each run written from the row's core IR
/// (<see cref="CoreVerifyRow"/>). The written row gives only its structure: its block, its span, and how a
/// <c>rejects</c> expectation names its kind.</summary>
internal sealed class ManifestEmitSession
{
    private const string Vc = EmittedTypeNames.VerificationContext;

    private readonly CodeGenSession _session = new();
    private readonly IndentedCodeWriter _w = new();
    private CommonEmitContext Common => _session.Common;
    private ExpressionEmitSession Expressions => _session.Expressions;
    private TransitionEmitSession Transitions => _session.Transitions;

    private ModuleAnalysis _analysis = null!;
    private BoundModule _hir = null!;
    private CoreModule _core = null!;
    private RejectionScope? _names;
    private Dictionary<(SourceLocation, SourceLocation?), CoreVerifyRow> _rows = [];
    private List<ManifestEmitter.LogicHashSlot>? _hashSlots;

    internal ManifestEmitter.EmittedManifest? EmitWithHashSlots(
        ParsedModule module,
        IReadOnlyList<ParsedModule> importedModules,
        string sourceFile,
        TrulicProjectConfig? config,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes,
        CSharpEmitter.PreparedModule? prepared)
    {
        _hashSlots = new List<ManifestEmitter.LogicHashSlot>();
        foreach (var (hintName, sourceText) in Emit(module, importedModules, sourceFile, config, precomputedTargetHashes, prepared))
        {
            return new ManifestEmitter.EmittedManifest(hintName, sourceText, _hashSlots.ToArray());
        }
        return null;
    }

    internal IEnumerable<(string HintName, string SourceText)> Emit(
        ParsedModule module,
        IReadOnlyList<ParsedModule> importedModules,
        string sourceFile,
        TrulicProjectConfig? config,
        IReadOnlyDictionary<string, ulong>? precomputedTargetHashes,
        CSharpEmitter.PreparedModule? prepared)
    {
        var scope = importedModules.Count == 0
            ? null
            : importedModules.Any(m => ReferenceEquals(m, module))
                ? importedModules
                : [module, .. importedModules];

        var analysis = prepared?.SourceAnalysis ?? ModuleAnalysis.Build(module, scope ?? [module]);
        // Without a prepared module, the written module answers first: most modules emit no manifest, and binding the
        // whole module costs far more than the check (#1651).
        if (prepared is null ? !ManifestSurface.EmitsManifest(module, () => analysis) : !ManifestSurface.EmitsManifest(prepared.Hir))
            yield break;

        var hir = prepared?.Hir ?? HirBinder.Bind(module, scope ?? [module]);
        _analysis = analysis;
        _hir = hir;
        if (hir.DeclarationsOf<BoundEntityDecl>().Any(e => e.Transitions?.Verify.Any(v => v.Rows.Any(r => r.GivenCount.HasValue)) == true))
            _session.FlowNamespace = EmitNamespaceResolver.FlowOf(module, scope ?? [module], config).Namespace;
        _core = prepared?.Core ?? CoreLowerer.Lower(hir);
        _session.UseCore(_core);
        _rows = CoreWalk.DescendantsAndSelf(_core).OfType<CoreVerifyRow>()
            .GroupBy(row => (row.Origin.Location, row.Origin.End))
            .ToDictionary(group => group.Key, group => group.First());

        var lookup = prepared?.LookupForNamespaces ?? (scope is null ? null : CSharpEmitter.BuildModuleLookup(scope));
        var namespaces = prepared?.BoundTypeNamespaces
            ?? (scope ?? [module])
                .GroupBy(scoped => scoped.Name, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => EmitNamespaceResolver.Resolve(group.First(), config),
                    StringComparer.Ordinal);
        var ownedInCSharp = prepared?.OwnedInCSharp
            ?? VariantDomains.BuiltInNamesOwnedInCSharp(module, lookup ?? ModuleVisibility.BuildModuleLookup([module]));
        Expressions.SetTypes(analysis);
        Expressions.SetBoundTypeNamespaces(namespaces);
        Expressions.SetBuiltInNamesOwnedInCSharp(ownedInCSharp);
        Common.SetBuiltInNamesOwnedInCSharp(ownedInCSharp);
        Common.SetTypeAnalysis(analysis, namespaces, qualifyCurrentModuleTypes: true);
        Expressions.SetCalleeScope(hir, scope, lookup);

        var emissionImports = importedModules
            .Where(candidate => !string.Equals(candidate.Name, module.Name, StringComparison.Ordinal))
            .ToList();
        _names = RejectionScope.For(module, emissionImports);

        var inferredEmits = IntentInferrer.InferEmits(module, importedModules, lookup);
        var targetHashes = precomputedTargetHashes ?? LogicHasher.ComputeTargetHashes(importedModules);

        EmitFileHeader(hir, config);
        Line(CommonEmitter.CoverageExclusionAttribute);
        using (Open($"internal static class {EmittedTypeNames.ManifestClass}"))
        {
            Line("/// <summary>The bundled time zone release this manifest was built");
            Line("/// against (ADR-0029).</summary>");
            Line($"public const string ZoneDataVersion = \"{Runtime.Tzdb.ZoneDatabase.Version}\";");
            _w.WriteLine();
            Line($"public static readonly {EmittedFrameworkTypeNames.IReadOnlyList}<{EmittedTypeNames.VerifyEntry}> VerifyEntries = new {EmittedTypeNames.VerifyEntry}[]");
            using (_w.Block(closingSuffix: ";"))
            {
                foreach (var function in hir.DeclarationsOf<BoundFunctionDecl>().Where(f => f.Verify.Length > 0))
                    EmitFunctionEntries(function, sourceFile, targetHashes, inferredEmits);
                foreach (var alias in hir.DeclarationsOf<BoundTypeAliasDecl>().Where(a => a.Verify.Length > 0))
                    EmitAliasEntries(alias, sourceFile, targetHashes);
                foreach (var (host, transitions) in ManifestSurface.TransitionDeclsWithVerify(hir))
                    EmitTransitionEntries(host, transitions, module, importedModules, sourceFile, targetHashes, inferredEmits);
                foreach (var judged in ManifestSurface.ValueJudgements(hir))
                    EmitValueJudgementEntry(judged, sourceFile, targetHashes);
            }
            _w.WriteLine();
            Line($"public static readonly {EmittedFrameworkTypeNames.IReadOnlyList}<{EmittedTypeNames.ClaimDescriptor}> ClaimDescriptors = new {EmittedTypeNames.ClaimDescriptor}[]");
            using (_w.Block(closingSuffix: ";"))
            {
                foreach (var (owner, blocks) in ManifestSurface.ClaimOwners(hir))
                    foreach (var block in blocks)
                        EmitClaimDescriptor(ClaimKind.Forall, owner, block.Name, block.Location, sourceFile, $"{hir.Name}.{owner}");
            }
            EmitExampleFactories();
        }

        yield return ($"{hir.Name}.{EmittedTypeNames.ManifestClass}.g.cs", _w.ToString());
    }

    private void EmitFileHeader(BoundModule module, TrulicProjectConfig? config)
    {
        Line("// <auto-generated/>");
        Line("#nullable enable");
        Line("using System.Linq;");
        Line("using Trulic.Runtime;");
        Line("using Trulic.Runtime.Internal;");
        Line("using Trulic.Runtime.Internal.Verification;");
        _w.WriteLine();
        Line($"namespace {EmitNamespaceResolver.Resolve(module, config)}.{EmittedTypeNames.ManifestSubNamespace};");
        _w.WriteLine();
    }

    private static ulong HashFor(IReadOnlyDictionary<string, ulong> targetHashes, string target) =>
        targetHashes.TryGetValue(target, out var hash) ? hash : 0UL;

    private RejectionScope Names() =>
        _names ?? throw new InvalidOperationException("the manifest emitter's name scope is established by Emit");

    private VariantDomainIndex Domains() => Names().Domains;

    private static string Escape(string s) => CSharpSpelling.EscapeStringLiteral(s);

    /// <summary>Writes a line whose values may span lines of their own.</summary>
    private void Line(string text) => _w.WriteRenderedLine(text);

    /// <summary>Writes <paramref name="header"/>, then opens a block under it.</summary>
    private IndentedCodeWriter.Scope Open(string header)
    {
        Line(header);
        return _w.Block();
    }

    // ---------------------------------------------------------------- entries

    private void EmitVerifyEntry(
        string entryName, string blockTitle, string sourceFile, SourceLocation at, string target, string hashKey, ulong logicHash,
        Action run)
    {
        Line($"new {EmittedTypeNames.VerifyEntry}(");
        using (_w.Indent())
        {
            Line($"Name: \"{Escape(entryName)}\",");
            Line($"SourceFile: \"{Escape(sourceFile)}\",");
            Line($"Line: {at.Line},");
            Line($"Column: {at.Column},");
            Line($"Block: \"{Escape(blockTitle)}\",");
            _w.Write("LogicHash: ");
            var hashStart = _w.Length;
            var hashText = logicHash.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _w.Write(hashText);
            _hashSlots?.Add(new ManifestEmitter.LogicHashSlot(hashStart, hashText.Length, hashKey));
            _w.WriteLine("UL,");
            Line($"Run: ({EmittedTypeNames.VerificationRunContext} ctx) =>");
            using (_w.Block(closingSuffix: ","))
            {
                Line($"{Vc}.SetCurrent(ctx);");
                using (Open("try"))
                    run();
                using (Open($"catch ({EmittedFrameworkTypeNames.Exception} __ex) when (!{Vc}.IsOperationalFailure(__ex))"))
                {
                    Line($"{Vc}.RecordException(__ex);");
                    Line("ctx.Unverified(__ex.Message);");
                }
                using (Open("finally"))
                    Line($"{Vc}.SetCurrent(null);");
            }
            Line($"TargetFunction: \"{Escape(target)}\"),");
        }
    }

    private void EmitClaimDescriptor(
        ClaimKind kind, string ownerName, string blockTitle, SourceLocation location, string sourceFile, string target)
    {
        Line($"new {EmittedTypeNames.ClaimDescriptor}(");
        using (_w.Indent())
        {
            Line($"Name: \"{Escape(VerifyEntryNaming.ClaimEntryName(kind, ownerName, blockTitle))}\",");
            Line($"SourceFile: \"{Escape(sourceFile)}\",");
            Line($"Line: {location.Line},");
            Line($"Column: {location.Column},");
            Line($"Block: \"{Escape(blockTitle)}\",");
            Line($"Kind: {EmittedTypeNames.ClaimKind}.{kind},");
            Line($"TargetFunction: \"{Escape(target)}\"),");
        }
    }

    private void EmitValueJudgementEntry(
        ManifestSurface.ValueJudgement judged, string sourceFile, IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var target = $"{_hir.Name}.{judged.OwnerName}";
        var entryName = judged.ExampleName is { } example
            ? VerifyEntryNaming.ExampleEntryName(judged.OwnerName, example)
            : VerifyEntryNaming.SeedEntryName(judged.OwnerName);
        EmitVerifyEntry(
            entryName, judged.ExampleName is null ? "init" : "example", sourceFile, judged.At, target, target, HashFor(targetHashes, target),
            () =>
            {
                Line(judged.ExampleName is { } read
                    ? $"_ = {EmittedTypeNames.ExampleMethod(judged.OwnerName, read)}({Vc}.RequireToken());"
                    : $"_ = {Common.ResolveDeclaredTypeName(_hir.Name, EmittedTypeNames.ForTransitions(judged.OwnerName))}.Initial;");
                Line("ctx.Pass();");
            });
    }

    /// <summary>Emits verification-only example factories inside the manifest so examples never appear on emitted
    /// domain types in Debug or Release assemblies (#1762).</summary>
    private void EmitExampleFactories()
    {
        var coreByName = _core.DeclarationsOf<CoreRecordDecl>()
            .ToDictionary(r => r.Name, StringComparer.Ordinal);
        foreach (var record in _hir.DeclarationsOf<BoundRecordDecl>())
        {
            if (record.Examples.Length == 0 || !coreByName.TryGetValue(record.Name, out var coreRecord))
                continue;
            if (coreRecord.Examples.Length != record.Examples.Length)
                throw new InvalidOperationException(
                    $"'{record.Name}' declares {record.Examples.Length} examples and lowers {coreRecord.Examples.Length}");
            for (var i = 0; i < record.Examples.Length; i++)
            {
                var boundExample = record.Examples[i];
                var coreExample = coreRecord.Examples[i];
                BoundType? targetType;
                if (record.TypeParameters.Length > 0)
                {
                    if (boundExample.Type is not { } spelled || spelled.Arity != record.TypeParameters.Length)
                        continue;
                    targetType = spelled.Bind(_analysis);
                }
                else
                {
                    targetType = _analysis.BindTypeNamedIn(record.Name, _hir.Name);
                }
                if (targetType is null)
                    continue;
                var typeSpelling = Common.ResolveType(targetType);
                var methodName = EmittedTypeNames.ExampleMethod(record.Name, coreExample.Name);
                var key = Escape($"{_hir.Name}.{record.Name}.{coreExample.Name}");
                string builtExpr;
                using (Expressions.WritingRow())
                {
                    var coreConstruct = new CoreRecord(
                        coreExample.Origin, targetType, coreExample.Fields, Bare: false,
                        Recheck: record.Checks.Length > 0 ? new CoreRecheck(CoreCheckFailure.Throws, []) : CoreRecheck.None);
                    builtExpr = Expressions.Value(coreConstruct);
                }
                _w.WriteLine();
                using (Open($"internal static {typeSpelling} {methodName}({EmittedTypeNames.VerificationToken} __token)"))
                {
                    Line($"if (__token is null) throw new global::System.ArgumentNullException(nameof(__token));");
                    Line($"return __token.Example<{typeSpelling}>(\"{key}\", static () => {builtExpr});");
                }
            }
        }
    }

    /// <summary>The core IR of the row <paramref name="row"/>.</summary>
    private CoreVerifyRow RowOf(BoundVerifyRow row) =>
        _rows.TryGetValue((row.Location, row.End), out var core)
            ? core
            : throw new InvalidOperationException($"the verify row at {row.Location} has no core IR");

    /// <summary>Writes the run of one row with its values read in the row's own scope.</summary>
    private void InRow(CoreVerifyRow row, Action write)
    {
        using var body = Expressions.InBody(new CoreEmitContext(_core, _w).ForBody(row.Locals));
        using var values = Expressions.WritingRow();
        _collationInputs = 0;
        write();
    }

    private string Value(CoreExpr value) => Expressions.Value(value);

    // ---------------------------------------------------------------- functions

    private void EmitFunctionEntries(
        BoundFunctionDecl func, string sourceFile, IReadOnlyDictionary<string, ulong> targetHashes,
        IReadOnlyDictionary<string, string> inferredEmits)
    {
        var target = $"{_hir.Name}.{func.Name}";
        var logicHash = HashFor(targetHashes, target);
        var emits = inferredEmits.ContainsKey(func.Name);

        foreach (var block in func.Verify)
        {
            for (var i = 0; i < block.Rows.Length; i++)
            {
                var written = block.Rows[i];
                var row = RowOf(written);
                EmitVerifyEntry(
                    VerifyEntryNaming.EntryName(func.Name, block.Name, i, block.Rows.Length), block.Name, sourceFile,
                    written.Location, target, target, logicHash,
                    () => InRow(row, () => EmitFunctionRunBody(func, written.Expectation, row, emits)));
            }
        }
    }

    private void EmitFunctionRunBody(
        BoundFunctionDecl func, BoundExpectation expected, CoreVerifyRow row, bool emits)
    {
        var core = row.Expectation;
        var channels = expected.Rejects is null ? null : FunctionEmitter.ChannelsOf(_session, func, Domains());
        var returnType = FunctionEmitter.ReturnTypeOf(_session, func, emits, context: null, Domains(), _hir.Name);
        // An input can call the same function and then throw before the subject starts.
        var subject = new RowCall(FunctionCall(row, func), returnType);
        var call = SubjectCall(subject, $"{_hir.Name}.{func.Name}");
        var returnsResult = func.ReturnsResult;
        var successType = func.SuccessType;
        var subjectType = successType.Type;

        if (expected.Rejects is not null && core.Rejects is { } rejectsCore)
        {
            if (channels is { ListsChannels: true })
                EmitChannelRejectsCheck(call, expected, rejectsCore, channels);
            else
                EmitRejectsCheck(call, expected, rejectsCore, func.EffectiveRejectsType?.Spelling, channels: channels);
        }
        else if (core.Emits is { } events)
        {
            EmitEmitsCheck(call, expected, core, events, Common.ResolveType(successType), subjectType, returnsResult, emits);
        }
        else if (core.Value is { } value)
        {
            EmitUnwrapSuccessValue(call, successType, returnsResult, emits, "__actual");
            EmitComparison(value, expected.EqualitySpelling, subjectType, core.Comparison, "__actual");
        }
        else if (core.Items is { } items)
        {
            EmitUnwrapSuccessValue(call, successType, returnsResult, emits, "__value");
            EmitPatternItems(items, expected.PatternItems!.Value, "__value");
        }
        else
        {
            Line($"_ = {call.Expression};");
            Line("ctx.Pass();");
        }
    }

    private sealed record RowCall(string Expression, string Type);

    private static RowCall SubjectCall(RowCall call, string? function)
    {
        var named = function is null ? "null" : $"\"{Escape(function)}\"";
        return call with { Expression = $"{Vc}.EndSubject<{call.Type}>({Vc}.BeginSubject({named}), {call.Expression})" };
    }

    private string FunctionCall(CoreVerifyRow row, BoundFunctionDecl func)
    {
        var arguments = new string[func.Parameters.Length];
        var capabilities = new Dictionary<string, string>(StringComparer.Ordinal);
        var next = 0;
        string Prepare(string expression, Hir.BoundRowSlot? slot)
        {
            var name = $"__argument{next++}";
            var resolved = slot?.Type is { } type ? Common.ResolveType(type)
                : slot?.Declared?.Name is { } fallback ? Common.ResolveWrittenType(fallback)
                : "var";
            Line($"{resolved} {name} = {expression};");
            return name;
        }

        foreach (var input in row.Inputs)
        {
            if (input.Slot is not { } slot) continue;
            if (slot.Kind == Hir.BoundRowSlotKind.Capability)
                capabilities.Add(slot.Name, Prepare(OwnedCapability(slot.Name, input.Value), slot));
            else
                arguments[row.Slots.IndexOf(slot)] = Prepare(Value(input.Value), slot);
        }
        foreach (var name in func.Capabilities)
            if (!capabilities.ContainsKey(name) && ManifestSurface.CapabilityContextAccess(name) is { } run)
                capabilities.Add(name, Prepare(run, null));

        foreach (var capability in capabilities)
            Expressions.HoldCapability(capability.Key, capability.Value);
        var all = arguments.Concat(capabilities.Select(cap => $"{CapabilityArgumentName(cap.Key)}: {cap.Value}"));
        var functions = Common.ResolveDeclaredTypeName(_analysis.Module.Name, EmittedTypeNames.FunctionsClass(_analysis.Module.Name));
        return $"{functions}.{func.Name}({string.Join(", ", all)})";
    }

    private static string CapabilityArgumentName(string written) =>
        CSharpSpelling.ToCamelCase(Analysis.Capabilities.Resolve(written) ?? written);

    /// <summary>A capability a row states. A collation is opened into a local the row disposes.</summary>
    private string OwnedCapability(string written, CoreExpr value)
    {
        var capability = Analysis.Capabilities.Resolve(written) ?? written;
        var emitted = Expressions.CapabilityArgument(capability, value);
        if (!string.Equals(capability, "Collation", StringComparison.Ordinal))
            return emitted;
        var name = $"__collationInput{_collationInputs++}";
        Line($"using {Common.ResolveWrittenType(Analysis.Capabilities.DeclaredTypeName(capability)!)} {name} = {emitted};");
        return name;
    }

    private int _collationInputs;

    private void EmitUnwrapSuccessValue(RowCall call, BoundTypeRef successType, bool returnsResult, bool emits, string subject)
    {
        Line($"{call.Type} __result = {call.Expression};");
        var inner = "__result";
        if (returnsResult)
        {
            FailOnError("__result");
            inner = "__result.Value";
        }
        Line($"{Common.ResolveType(successType)} {subject} = {(emits ? $"{inner}.Result" : inner)};");
    }

    private void FailOnError(string result)
    {
        using (Open($"if ({result}.IsError)"))
        {
            Line($"ctx.Fail(\"rejects \" + ({CommonEmitter.RuntimeRender}.Describe({result}.Error) ?? \"<error>\"), \"<value>\");");
            Line("return;");
        }
    }

    // ---------------------------------------------------------------- expectations

    /// <summary>How an expected value is written: <see cref="Raw"/> of <see cref="RawType"/>, lifted into
    /// <see cref="AliasType"/> by <see cref="Lift"/> when the value enters an alias whose checks may refuse it, or
    /// converted to <see cref="ComparisonType"/> when it is compared there.</summary>
    private readonly record struct Expectation(
        string Raw, string RawType, string? AliasType, string? Lift = null, BoundType? ComparisonType = null)
    {
        public bool Lifts => AliasType is not null;
    }

    /// <remarks><paramref name="written"/> is the expected value as the formatter spells it, when the row writes one.</remarks>
    private Expectation ExpectationOf(CoreExpr value, string? written, BoundType? target, string local)
    {
        if (Expressions.AliasLift(value) is { } lift
            && !(written is not null && value is CoreLanding { Operand: CoreConversion below } && BuildRefuses(below.Operand)))
        {
            return new Expectation(
                lift.Raw, Expressions.TypeName(lift.Below), Expressions.TypeName(value.Type), lift.Lift($"{local}Raw"));
        }
        if (written is not null && BuildRefuses(value))
        {
            var computed = new List<(CoreExpr Node, string Name)>();
            MarkComputations(value, computed);
            string built;
            using (Expressions.Holding(computed))
                built = Value(value);
            return new Expectation(
                $"\"{Escape(written)}\"", "string", Expressions.TypeName(value.Type), built);
        }
        // A conversion into numbers narrower than the value holds keeps the value as it is; the comparison reads it.
        var own = value;
        while (own is CoreConversion { Operand.Type: { } inner, Type: { } outer } conversion
               && Analysis.Binding.ConversionLattice.UnaliasedType(inner, _analysis) is { } held
               && Analysis.Binding.ConversionLattice.UnaliasedType(outer, _analysis) is { } slot
               && !ModuleAnalysis.SameType(held, slot)
               && Analysis.Binding.ConversionLattice.ComparisonJoin(held, slot, _analysis) is { } wider
               && ModuleAnalysis.SameType(wider, held))
            own = conversion.Operand;
        if (target is not null && own.Type is { } source
            && Analysis.Binding.ConversionLattice.HasNumericComparisonValue(source, _analysis)
            && Analysis.Binding.ConversionLattice.HasNumericComparisonValue(target, _analysis)
            && Analysis.Binding.ConversionLattice.ComparisonJoin(source, target, _analysis) is { } common)
        {
            var converted = Expressions.ConvertComparisonValue(Value(own), source, common)
                ?? throw new InvalidOperationException("The numeric comparison join has no exact expectation conversion.");
            return new Expectation(converted, Common.ResolveType(common), null, ComparisonType: common);
        }
        return new Expectation(Value(value), Expressions.TypeName(value.Type ?? target), null);
    }

    /// <summary>Whether a check that throws on refusal runs where the row builds <paramref name="value"/>: an alias it
    /// enters, a record it constructs or updates, in a part of the construction or in a branch that gives one. A value
    /// the construction reads, such as a call and the checks of its arguments, is no part of it.</summary>
    private static bool BuildRefuses(CoreExpr value) => value switch
    {
        CoreLanding landing => landing.Failure == CoreCheckFailure.Throws || BuildRefuses(landing.Operand),
        CoreAliasCreate create => create.Failure == CoreCheckFailure.Throws || BuildRefuses(create.Argument),
        CoreRecord record => record.Recheck.Failure == CoreCheckFailure.Throws || record.Fields.Any(field => BuildRefuses(field.Value)),
        CoreRecordUpdate update => update.Recheck.Failure == CoreCheckFailure.Throws || update.Updates.Any(field => BuildRefuses(field.Value)),
        CoreListUpdate listUpdate => BuildRefuses(listUpdate.List) || BuildRefuses(listUpdate.Value),
        CoreMapUpdate mapUpdate => BuildRefuses(mapUpdate.Map) || BuildRefuses(mapUpdate.Value),
        CoreCaseConstruct construct => construct.Payload.Any(field => BuildRefuses(field.Value)),
        CoreListLiteral list => list.Elements.Any(BuildRefuses),
        CoreSetLiteral set => set.Elements.Any(BuildRefuses),
        CoreMapLiteral map => map.Entries.Any(entry => BuildRefuses(entry.Key) || BuildRefuses(entry.Value)),
        CoreSome some => BuildRefuses(some.Value),
        CoreConversion conversion => BuildRefuses(conversion.Operand),
        CoreConditional conditional => BuildRefuses(conditional.Then) || BuildRefuses(conditional.Else),
        CoreDecision decision => decision.Branches.Any(branch => BuildRefuses(branch.Body)),
        CoreBlock { Result: { } result } block when block.Statements.All(s => s is CoreLet) => BuildRefuses(result),
        _ => false,
    };

    /// <summary>Holds each value the construction of <paramref name="node"/> reads rather than builds, such as a call, a
    /// condition or a scrutinee, as that value computed apart: a check that refuses inside it fails the run instead of
    /// refusing the expected value. Each is written where it stands, so a branch the construction does not take
    /// computes nothing and a pattern's bindings stay in scope.</summary>
    private void MarkComputations(CoreExpr node, List<(CoreExpr Node, string Name)> computed)
    {
        switch (node)
        {
            case CoreLiteral or CoreNone or CoreSymbolRef or CoreLambda or CoreLocalRef or CoreIt or CoreCapabilityRef or CoreSelf:
                return;
            case CoreLanding landing:
                MarkComputations(landing.Operand, computed);
                return;
            case CoreAliasCreate create:
                MarkComputations(create.Argument, computed);
                return;
            case CoreConversion conversion:
                MarkComputations(conversion.Operand, computed);
                return;
            case CoreRecord record:
                foreach (var field in record.Fields)
                    MarkComputations(field.Value, computed);
                return;
            case CoreRecordUpdate update:
                Compute(update.Receiver);
                MarkRecordUpdateFields(update, []);
                return;
            case CoreCaseConstruct construct:
                foreach (var field in construct.Payload)
                    MarkComputations(field.Value, computed);
                return;
            case CoreListLiteral list:
                foreach (var element in list.Elements)
                    MarkComputations(element, computed);
                return;
            case CoreSetLiteral set:
                foreach (var element in set.Elements)
                    MarkComputations(element, computed);
                return;
            case CoreMapLiteral map:
                foreach (var entry in map.Entries)
                {
                    MarkComputations(entry.Key, computed);
                    MarkComputations(entry.Value, computed);
                }
                return;
            case CoreSome some:
                MarkComputations(some.Value, computed);
                return;
            case CoreConditional conditional:
                Compute(conditional.Condition);
                MarkComputations(conditional.Then, computed);
                MarkComputations(conditional.Else, computed);
                return;
            case CoreDecision decision:
                foreach (var scrutinee in decision.Scrutinees)
                    Compute(scrutinee.Value);
                foreach (var branch in decision.Branches)
                {
                    if (branch.Guard is { } guard)
                        Compute(guard);
                    MarkComputations(branch.Body, computed);
                }
                return;
            case CoreBlock { Statements.Length: 0, Result: { } result }:
                MarkComputations(result, computed);
                return;
            default:
                Compute(node);
                return;
        }

        void Compute(CoreExpr value)
        {
            if (value is CoreLiteral or CoreNone or CoreSymbolRef or CoreLambda or CoreLocalRef or CoreIt or CoreCapabilityRef or CoreSelf
                or CoreUnary { Operand: CoreLiteral })
                return;
            computed.Add((value, $"{Vc}.Computed(() => {Value(value)})"));
        }

        void MarkRecordUpdateFields(CoreRecordUpdate recordUpdate, Dictionary<CoreLocal, CoreExpr> temporaries)
        {
            foreach (var field in recordUpdate.Updates)
            {
                if (ExpressionEmitSession.UpdateScope.IsLeaf(field.Value, field))
                    MarkComputations(field.Value, computed);
                else
                    MarkRebuilt(field.Value, temporaries);
            }
        }

        void MarkRebuilt(CoreExpr rebuilt, Dictionary<CoreLocal, CoreExpr> temporaries)
        {
            switch (rebuilt)
            {
                case CoreLanding landing:
                    MarkRebuilt(landing.Operand, temporaries);
                    return;
                case CoreConversion { Conversion: Hir.BoundConversionKind.ToAlias } conversion:
                    MarkRebuilt(conversion.Operand, temporaries);
                    return;
                case CoreBlock { Result: { } result } block when block.Statements.All(s => s is CoreLet):
                    foreach (var let in block.Statements.OfType<CoreLet>())
                        temporaries[let.Local] = let.Value;
                    MarkRebuilt(result, temporaries);
                    return;
                case CoreRecordUpdate nested:
                    MarkRecordUpdateFields(nested, temporaries);
                    return;
                case CoreListUpdate or CoreMapUpdate:
                    var links = new List<CoreExpr>();
                    var current = rebuilt;
                    while (current is CoreListUpdate or CoreMapUpdate)
                    {
                        links.Insert(0, current);
                        current = current is CoreListUpdate list ? list.List : ((CoreMapUpdate)current).Map;
                    }
                    foreach (var link in links)
                    {
                        var (index, itemValue) = link switch
                        {
                            CoreListUpdate list => (list.Index, list.Value),
                            CoreMapUpdate map => (map.Key, map.Value),
                            _ => throw new InvalidOperationException(),
                        };
                        Compute(Held(index, temporaries));
                        if (ExpressionEmitSession.UpdateScope.IsLeaf(itemValue, link))
                            MarkComputations(itemValue, computed);
                        else
                            MarkRebuilt(itemValue, temporaries);
                    }
                    return;
            }
        }

        static CoreExpr Held(CoreExpr core, Dictionary<CoreLocal, CoreExpr> temporaries) =>
            core is CoreLocalRef { Local: var local } && temporaries.TryGetValue(local, out var held)
                ? Held(held, temporaries)
                : core;
    }

    /// <summary>Writes the local <paramref name="local"/> of an expectation, and returns the name of the flag that
    /// holds when its alias refused it.</summary>
    private string? EmitExpectationLocal(string local, Expectation expectation)
    {
        if (!expectation.Lifts)
        {
            Line($"{expectation.RawType} {local} = {expectation.Raw};");
            return null;
        }
        Line($"{expectation.RawType} {local}Raw = {expectation.Raw};");
        Line($"{expectation.AliasType} {local} = default!;");
        Line($"bool {local}Refused = false;");
        using (Open("try"))
            Line($"{local} = {expectation.Lift ?? $"({expectation.AliasType})({local}Raw)"};");
        using (Open($"catch ({EmittedFrameworkTypeNames.Exception} __refusal) when (__refusal is {RefusalTypes})"))
            Line($"{local}Refused = true;");
        return $"{local}Refused";
    }

    /// <summary>The exceptions a failed check of an alias or a record throws: only these refuse an expected value.</summary>
    private const string RefusalTypes =
        EmittedTypeNames.AliasValidationException + " or " + EmittedTypeNames.RecordValidationException
        + " or " + EmittedTypeNames.LandingRejectionException;

    private static string OrRaw(string? refusedFlag, string lifted, string raw) =>
        refusedFlag is null ? lifted : $"({refusedFlag} ? {raw} : {lifted})";

    /// <summary>The actual value converted to the type it is compared at, when that is a numeric join.</summary>
    private string ComparisonActual(string actual, BoundType? declared, Expectation expectation, string local)
    {
        if (expectation.ComparisonType is not { } comparison || declared is null)
            return actual;
        var converted = Expressions.ConvertComparisonValue(actual, declared, comparison)
            ?? throw new InvalidOperationException("The numeric comparison join has no exact operand conversion.");
        Line($"{Common.ResolveType(comparison)} {local} = {converted};");
        return local;
    }

    /// <summary>Writes the check that <paramref name="actual"/>, of <paramref name="actualType"/>, stands in
    /// <paramref name="op"/> to the expected value.</summary>
    /// <remarks>With <paramref name="more"/>, a mismatch fails the row and returns, and a match falls through to the
    /// checks that follow instead of passing the row.</remarks>
    private void EmitComparison(CoreExpr value, string? written, BoundType? actualType, string op, string actual, bool more = false)
    {
        var expectation = ExpectationOf(value, written, actualType, "__expected");
        var refused = EmitExpectationLocal("__expected", expectation);
        var compared = ComparisonActual(actual, actualType, expectation, "__comparisonActual");
        var castType = expectation.ComparisonType is { } joined ? Common.ResolveType(joined) : LiteralCastType(value, actualType);
        EmitComparisonCheck(op, castType, compared, "__expected", expectation.ComparisonType ?? actualType, refused, more);
    }

    private void EmitComparisonCheck(
        string op, string? castType, string actual, string expected, BoundType? declared = null, string? refused = null,
        bool more = false)
    {
        var actualCast = castType is not null ? $"({castType})({Expressions.BelowAliases(actual, declared)})" : $"(object?){actual}";
        var expectedCast = OrRaw(
            refused,
            castType is not null ? $"({castType})({Expressions.BelowAliases(expected, declared)})" : $"(object?){expected}",
            castType is not null ? $"({castType})({expected}Raw)" : $"(object?){expected}Raw");
        var expectedRender = OrRaw(
            refused,
            $"{CommonEmitter.RuntimeRender}.Describe({expected})",
            $"{CommonEmitter.RuntimeRender}.Describe({expected}Raw)");
        var type = castType ?? "object?";
        var condition = op switch
        {
            "==" => $"{CommonEmitter.RuntimeEquality}.AreEqual<{type}>({actualCast}, {expectedCast})",
            "!=" => $"!{CommonEmitter.RuntimeEquality}.AreEqual<{type}>({actualCast}, {expectedCast})",
            "<" => $"{CSharpSpelling.OrderingCall(type, actualCast, expectedCast)} < 0",
            "<=" => $"{CSharpSpelling.OrderingCall(type, actualCast, expectedCast)} <= 0",
            ">" => $"{CSharpSpelling.OrderingCall(type, actualCast, expectedCast)} > 0",
            ">=" => $"{CSharpSpelling.OrderingCall(type, actualCast, expectedCast)} >= 0",
            _ => throw new InvalidOperationException($"unsupported comparison operator `{op}`"),
        };
        var failExpected = op == "=="
            ? $"{expectedRender} ?? \"null\""
            : $"$\"{{\"{op}\"}} {{({expectedRender} ?? \"null\")}}\"";
        if (more)
        {
            using (Open($"if (!({condition}))"))
            {
                Line($"ctx.Fail({CommonEmitter.RuntimeRender}.Describe({actual}) ?? \"null\", {failExpected});");
                Line("return;");
            }
            return;
        }
        Line($"if ({condition})");
        using (_w.Indent())
            Line("ctx.Pass();");
        Line("else");
        using (_w.Indent())
            Line($"ctx.Fail({CommonEmitter.RuntimeRender}.Describe({actual}) ?? \"null\", {failExpected});");
    }

    /// <summary>The type a literal expectation is compared at: an exact number, a truth value, or the host type of a
    /// text literal; null for any other value.</summary>
    private string? LiteralCastType(CoreExpr value, BoundType? target)
    {
        var literal = Literal(value);
        if (literal is null || HoldsTypeCases(target))
            return null;
        return literal.Kind switch
        {
            LiteralKind.Decimal or LiteralKind.Integer or LiteralKind.HexByte => Common.MapType("Rational"),
            LiteralKind.Boolean => "bool",
            LiteralKind.String => Common.StringLiteralHostType(target?.Name.Head)
                ?? Common.StringLiteralHostType(AliasBaseName(target))
                ?? "string",
            _ => null,
        };

        static CoreLiteral? Literal(CoreExpr node) => node switch
        {
            CoreLiteral found => found,
            CoreUnary { Operator: CoreUnaryOperator.Negate, Operand: var operand } when Literal(operand) is { Kind: LiteralKind.Integer or LiteralKind.Decimal } negated => negated,
            CoreConversion conversion => Literal(conversion.Operand),
            CoreLanding landing => Literal(landing.Operand),
            _ => null,
        };
    }

    private bool HoldsTypeCases(BoundType? type) =>
        type is not null && _analysis.ResolveBaseType(type)?.Base is { } resolved
        && _analysis.VariantDomainOf(resolved, _analysis.VariantInjectionScope()) is { HasTypeCases: true };

    private string? AliasBaseName(BoundType? type) =>
        type is not null && _analysis.ResolveBaseType(type) is { AliasHops: > 0, Base: var resolved } ? resolved.Name.Head : null;

    // ---------------------------------------------------------------- is { … }

    /// <remarks>With <paramref name="more"/>, a mismatch fails the row and returns, and a match falls through.</remarks>
    /// <param name="tag">Names this check's locals apart from another check's in the same row.</param>
    /// <param name="at">Leads the mismatch label, such as <c>events[0].</c>.</param>
    private void EmitPatternItems(
        ImmutableArray<CoreExpectationItem> items, ImmutableArray<BoundExpectationItem> written, string subject, bool more = false,
        string tag = "", string at = "")
    {
        using var named = Expressions.ReadingSubject(subject);
        var mismatch = $"__mismatch{tag}";
        Line($"string? {mismatch} = null;");
        for (var index = 0; index < items.Length; index++)
        {
            var item = items[index];
            var writtenItem = index < written.Length ? written[index] : null;
            if (item.Read is { } read && item.Value is { } value)
            {
                var label = string.Join(".", item.Path);
                var fieldType = read.Type;
                var expectation = ExpectationOf(value, writtenItem?.ValueSpelling, fieldType, $"__patExp{tag}{index}");
                var expectedCode = expectation.Raw;
                string? refused = null;
                if (expectation.Lifts)
                {
                    expectedCode = $"__patExp{tag}{index}";
                    refused = EmitExpectationLocal(expectedCode, expectation);
                }
                var actual = ComparisonActual(Value(read), fieldType, expectation, $"__patActual{tag}{index}");
                var declared = expectation.ComparisonType ?? fieldType;
                var castType = expectation.ComparisonType is { } common ? Common.ResolveType(common) : LiteralCastType(value, fieldType);
                string actualCast, expectedCast;
                if (castType is not null)
                {
                    actualCast = $"({castType})({Expressions.BelowAliases(actual, declared)})";
                    expectedCast = OrRaw(refused, $"({castType})({Expressions.BelowAliases(expectedCode, declared)})", $"({castType})({expectedCode}Raw)");
                }
                else
                {
                    actualCast = $"(object?){actual}";
                    expectedCast = OrRaw(refused, $"(object?){expectedCode}", $"(object?){expectedCode}Raw");
                }
                Line($"if ({mismatch} is null && !{CommonEmitter.RuntimeEquality}.AreEqual<{castType ?? "object?"}>({actualCast}, {expectedCast}))");
                using (_w.Indent())
                    Line($"{mismatch} = \"{Escape(at + label)}\";");
            }
            else if (item.Predicate is { } predicate)
            {
                var label = writtenItem?.PredicateSpelling ?? string.Join(".", item.Path);
                Line($"if ({mismatch} is null && !({Value(predicate)}))");
                using (_w.Indent())
                    Line($"{mismatch} = \"{Escape(at + label)}\";");
            }
        }
        if (more)
        {
            using (Open($"if ({mismatch} is not null)"))
            {
                Line($"ctx.Fail($\"mismatch at {{{mismatch}}}\", \"<pattern>\");");
                Line("return;");
            }
            return;
        }
        Line($"if ({mismatch} is null) ctx.Pass();");
        Line($"else ctx.Fail($\"mismatch at {{{mismatch}}}\", \"<pattern>\");");
    }

    // ---------------------------------------------------------------- emits

    /// <remarks><paramref name="carriesEvents"/> is false for a function that emits nothing: its result stands
    /// alone.</remarks>
    private void EmitEmitsCheck(
        RowCall call, BoundExpectation expected, CoreExpectation core, ImmutableArray<CoreExpr> events, string successType,
        BoundType? subjectType, bool returnsResult, bool carriesEvents)
    {
        Line($"{call.Type} __outcome = {call.Expression};");
        if (returnsResult)
            FailOnError("__outcome");
        var success = returnsResult ? "__outcome.Value" : "__outcome";
        var list = $"{EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainEvent}>";
        Line($"{successType} __actual = {success}{(carriesEvents ? ".Result" : "")};");
        if (carriesEvents)
        {
            Line($"{list} __events = new {list}(");
            using (_w.Indent())
                Line($"{success}.Events);");
        }
        else
        {
            Line($"{list} __events = new {list}();");
        }

        EmitEventAssertions(expected, core, events, subjectType);
    }

    private void EmitEventAssertions(BoundExpectation expected, CoreExpectation core, ImmutableArray<CoreExpr> events, BoundType? subjectType)
    {
        // The result is checked first, as a row without `emits` checks it; the events follow.
        if (core.Value is { } value)
            EmitComparison(value, expected.EqualitySpelling, subjectType, core.Comparison, "__actual", more: true);
        else if (core.Items is { } items)
            EmitPatternItems(items, expected.PatternItems!.Value, "__actual", more: true);

        using (Open($"if (__events.Count != {events.Length})"))
        {
            Line($"ctx.Fail($\"events.Count = {{__events.Count}}\", \"events.Count = {events.Length}\");");
            Line("return;");
        }

        for (var i = 0; i < events.Length; i++)
        {
            var emitted = EmittedCaseOf(events[i], out var declined);
            if (emitted is null)
            {
                Line($"ctx.Unverified(\"{Escape($"the `emits` expectation {i + 1} {declined}")}\");");
                Line("return;");
                return;
            }
            if (Expressions.CaseHoldingPattern(emitted.Union, emitted.Case, $"__evt{i}") is not { } holding)
            {
                Line($"ctx.Unverified(\"{Escape($"the `emits` expectation {i + 1} names no case")}\");");
                Line("return;");
                return;
            }

            var unionType = Common.ResolveType(emitted.Union);
            using (Open($"if (__events[{i}] is not {holding})"))
            {
                Line(
                    "ctx.Fail("
                    + (emitted.Wrapped
                        ? $"__events[{i}] is {unionType} __held{i} ? __held{i}.Case : __events[{i}].GetType().Name, "
                        : $"__events[{i}].GetType().Name, ")
                    + $"\"{Escape(emitted.Case)}\");");
                Line("return;");
            }

            var eventItems = events[i] is CoreCaseConstruct { Items: var written } ? written : [];
            if (emitted.Held is { } held)
            {
                if (emitted.Stated is not [{ } whole] || !eventItems.IsEmpty)
                {
                    Line($"ctx.Unverified(\"{Escape($"the `emits` expectation {i + 1} names a type case without the one value it holds")}\");");
                    Line("return;");
                    return;
                }
                EmitPayloadFieldCheck($"__evt{i}", whole.Value, held, $"__evtExp{i}_0", $"events[{i}]");
                continue;
            }

            for (var f = 0; f < emitted.Stated.Count; f++)
            {
                var stated = emitted.Stated[f];
                var name = stated.Field ?? (f < emitted.Payload.Count ? emitted.Payload[f].Name : null);
                if (name is null)
                    continue;
                var fieldType = emitted.Payload.FirstOrDefault(declared => declared.Name == name).Type;
                EmitPayloadFieldCheck(
                    $"__evt{i}.{CSharpSpelling.EscapeCSharpIdentifier(name)}", stated.Value, fieldType, $"__evtExp{i}_{f}", $"events[{i}].{name}");
            }
            if (!eventItems.IsEmpty)
                EmitPatternItems(eventItems, BoundRecord.ItemsOf(expected.Emits?[i]), $"__evt{i}", more: true, $"Evt{i}_", $"events[{i}].");
        }

        Line("ctx.Pass();");
    }

    private sealed record EmittedCase(
        BoundType Union, string Case, IReadOnlyList<(string Name, BoundType? Type)> Payload, BoundType? Held, bool Wrapped,
        IReadOnlyList<CoreFieldValue> Stated);

    /// <summary>The case an <c>emits</c> expectation names, with the payload it states, or null with the reason.</summary>
    private EmittedCase? EmittedCaseOf(CoreExpr expected, out string declined)
    {
        declined = "names no case";
        var scope = _analysis.VariantInjectionScope();
        string? caseName = null;
        IReadOnlyList<CoreFieldValue> stated = [];
        BoundType? owner = null;
        switch (expected)
        {
            case CoreCall { Target: { } called }:
                declined = $"calls the function '{called.Name}', whose value the run does not compare with an event";
                return null;
            case CoreCaseConstruct construct:
                (caseName, stated, owner) = (construct.Case, construct.Payload, construct.Type ?? construct.Owner);
                break;
            case CoreConversion { Conversion: Hir.BoundConversionKind.ToCase toCase } conversion:
                (caseName, owner) = (toCase.Case, conversion.Type);
                stated = [new CoreFieldValue(conversion.Operand.Origin, null, conversion.Operand.Type, conversion.Operand)];
                break;
        }
        if (caseName is null
            || owner is null
            || _analysis.ResolveBaseType(owner)?.Base is not { } union
            || _analysis.VariantDomainOf(union, scope) is not { DeclaringModule: not null } domain
            || domain.PayloadOf(caseName) is null)
            return null;
        var generic = union.TypeArguments.Count > 0 && _analysis.GenericUnionOf(union) is not null;
        var payload = (domain.PayloadFieldNames(caseName) ?? [])
            .Select(field => (field, _analysis.PayloadFieldTypeIn(domain, caseName, field, domain.DeclaringModule!) is { } bound
                ? generic ? _analysis.Instantiated(bound, union) : bound
                : null))
            .ToList();
        var held = domain.TypeCaseOf(caseName) is not null ? _analysis.CaseTypeOf(union, caseName, scope) : null;
        return new EmittedCase(union, caseName, payload, held, domain.HasTypeCases, stated);
    }

    private void EmitPayloadFieldCheck(string fieldAccess, CoreExpr value, BoundType? fieldType, string local, string label)
    {
        var slot = fieldType is null ? "object?" : Common.ResolveType(fieldType);
        Line($"{slot} {local} = default!;");
        using (Open("try"))
            Line($"{local} = {Value(value)};");
        using (Open($"catch ({EmittedFrameworkTypeNames.Exception} __refusal) when (!{Vc}.IsOperationalFailure(__refusal))"))
        {
            Line($"ctx.Unverified(\"{Escape(label)} states a value the slot refused: \" + __refusal.Message);");
            Line("return;");
        }
        using (Open($"if (!{CommonEmitter.RuntimeEquality}.AreEqual<{slot}>({fieldAccess}, {local}))"))
        {
            Line($"ctx.Fail({CommonEmitter.RuntimeRender}.Describe({fieldAccess}) ?? \"null\", {CommonEmitter.RuntimeRender}.Describe({local}) ?? \"null\", \"{Escape(label)}\");");
            Line("return;");
        }
    }

    // ---------------------------------------------------------------- rejects

    private void EmitResultErrorGuard(RowCall call)
    {
        Line($"{call.Type} __result = {call.Expression};");
        using (Open("if (!__result.IsError)"))
        {
            Line("ctx.Fail(\"<ok>\", \"<rejection>\");");
            Line("return;");
        }
    }

    private void EmitResultOkGuard(RowCall call)
    {
        Line($"{call.Type} __result = {call.Expression};");
        FailOnError("__result");
    }

    /// <summary>The payload a <c>rejects</c> expectation states, each value with the field of the kind it checks.</summary>
    private static List<(string Field, CoreExpr Value)>? PayloadItems(RejectionForm form, VariantDomain domain, CoreExpr rejects)
    {
        if (!form.HasPayload)
            return null;
        var fields = domain.PayloadFieldNames(form.Variant) ?? [];
        var stated = rejects is CoreCaseConstruct construct ? construct.Payload : [];
        var items = new List<(string, CoreExpr)>();
        for (var i = 0; i < stated.Length; i++)
        {
            var field = stated[i].Field is { } name
                ? fields.FirstOrDefault(declared => string.Equals(declared, name, StringComparison.Ordinal))
                : i < fields.Count ? fields[i] : null;
            if (field is not null)
                items.Add((field, stated[i].Value));
        }
        return items;
    }

    /// <summary>The <c>is { … }</c> items of the expected rejection <paramref name="rejects"/>.</summary>
    private static ImmutableArray<CoreExpectationItem> RejectionItems(CoreExpr rejects) =>
        rejects is CoreCaseConstruct { Items: var items } ? items : [];

    private void EmitPayloadChecks(
        List<(string Field, CoreExpr Value)>? payload, VariantDomain domain, string variant, string module, BoundExpectation written,
        CoreExpr rejects)
    {
        if (payload is null)
            return;
        for (var i = 0; i < payload.Count; i++)
        {
            var (field, value) = payload[i];
            EmitPayloadFieldCheck(
                $"__rejected.{field}", value, _analysis.PayloadFieldTypeIn(domain, variant, field, module), $"__rejExp{i}", $"{variant}.{field}");
        }
        if (RejectionItems(rejects) is { IsEmpty: false } items)
            EmitPatternItems(items, BoundRecord.ItemsOf(written.Rejects), "__rejected", more: true, "Rej", $"{variant}.");
    }

    private void EmitRejectsCheck(
        RowCall call, BoundExpectation written, CoreExpr rejects, string? declaredErrorType,
        string errorAccess = "__result.Error", ChannelSet? channels = null)
    {
        EmitResultErrorGuard(call);
        var target = channels is not null
            ? written.RejectsTarget(channels, Names())
            : written.RejectsTarget(declaredErrorType, Names());
        if (target.Kind is RejectionTargetKind.NoForm or RejectionTargetKind.UnknownChannel)
        {
            var reason = target.Kind == RejectionTargetKind.NoForm
                ? "the `rejects` expectation names no error member"
                : "the error this call rejects with names no declared type";
            Line($"ctx.Unverified(\"{Escape(reason)}\");");
            return;
        }
        if (!target.IsResolved)
        {
            EmitRejectsMemberFailure(target, declaredErrorType, errorAccess);
            return;
        }

        var form = target.Form;
        var domain = target.Domain!;
        var payload = PayloadItems(form, domain, rejects);
        var binding = payload is { Count: > 0 } || !RejectionItems(rejects).IsEmpty ? " __rejected" : string.Empty;
        var qualified = $"{Common.ResolveDeclaredTypeName(domain.DeclaringModule!, domain.Name)}.{form.Variant}";
        using (Open($"if ({errorAccess} is not {CommonEmitter.VariantBackingType(qualified)}{binding})"))
        {
            Line($"ctx.Fail({ActualRejection(errorAccess)}, \"{Escape(form.Variant)}\");");
            Line("return;");
        }
        EmitPayloadChecks(payload, domain, form.Variant, domain.DeclaringModule!, written, rejects);
        Line("ctx.Pass();");
    }

    private void EmitChannelRejectsCheck(RowCall call, BoundExpectation written, CoreExpr rejects, ChannelSet channels)
    {
        EmitResultErrorGuard(call);
        if (written.RejectsForm is not { } form)
        {
            Line($"ctx.Unverified(\"{Escape("the `rejects` expectation names no error member")}\");");
            return;
        }
        var errorAccess = channels.Groups.Count > 1 ? "__result.Error.Kind" : "__result.Error";
        var judged = RejectionHeads.Judge(form, channels, Names());
        if (judged.Verdict != HeadVerdict.Resolved || judged.Kind is not { } kind)
        {
            var message = $"{form.Spelling} is not a rejection of {channels.Spelling}, the channels this call rejects with";
            Line($"ctx.Fail(({ActualRejection("__result.Error")}), \"{Escape(form.Spelling)}\", \"{Escape(message)}\");");
            return;
        }
        EmitResolvedRejectionCheck(written, form, kind, rejects, errorAccess);
    }

    private void EmitResolvedRejectionCheck(BoundExpectation written, RejectionForm form, RejectionKind kind, CoreExpr rejects, string errorAccess)
    {
        var payload = PayloadItems(form, kind.Group, rejects);
        var binding = payload is { Count: > 0 } || !RejectionItems(rejects).IsEmpty ? " __rejected" : string.Empty;
        using (Open($"if ({errorAccess} is not {Expressions.KindPatternType(kind)}{binding})"))
        {
            Line($"ctx.Fail(({errorAccess})?.GetType().Name ?? \"<null>\", \"{Escape(form.Variant)}\");");
            Line("return;");
        }
        EmitPayloadChecks(payload, kind.Group, form.Variant, kind.Group.DeclaringModule ?? _analysis.Module.Name, written, rejects);
        Line("ctx.Pass();");
    }

    private static string ActualRejection(string errorAccess) =>
        errorAccess == "__result.Error"
            ? "__result.Error?.GetType().Name ?? \"<null>\""
            : $"{errorAccess}?.GetType().Name ?? __result.Error.ToString()";

    private void EmitRejectsMemberFailure(RejectionTarget target, string? declaredErrorType, string errorAccess)
    {
        var spelled = target.Form.Owner is null ? target.Form.Variant : $"{target.Form.Owner}.{target.Form.Variant}";
        var message = declaredErrorType is null
            ? $"{spelled} is not a member of the error this call rejects with"
            : $"{spelled} is not a member of {declaredErrorType}, the error this call rejects with";
        var actual = declaredErrorType is null
            ? $"({ActualRejection(errorAccess)})"
            : $"\"{Escape(declaredErrorType)}.\" + ({ActualRejection(errorAccess)})";
        Line($"ctx.Fail({actual}, \"{Escape(spelled)}\", \"{Escape(message)}\");");
    }

    // ---------------------------------------------------------------- aliases

    private void EmitAliasEntries(
        BoundTypeAliasDecl alias, string sourceFile, IReadOnlyDictionary<string, ulong> targetHashes)
    {
        var target = CheckOwners.CheckTarget(_hir.Name, alias.Name);
        var hashKey = CheckOwners.DeclarationTarget(target);
        var logicHash = HashFor(targetHashes, hashKey);
        foreach (var block in alias.Verify)
        {
            for (var i = 0; i < block.Rows.Length; i++)
            {
                var written = block.Rows[i];
                var row = RowOf(written);
                EmitVerifyEntry(
                    VerifyEntryNaming.AliasEntryName(alias.Name, block.Name, i, block.Rows.Length), block.Name, sourceFile,
                    written.Location, target, hashKey, logicHash,
                    () => InRow(row, () => EmitAliasRunBody(alias, written.Expectation, row)));
            }
        }
    }

    private void EmitAliasRunBody(BoundTypeAliasDecl alias, BoundExpectation expected, CoreVerifyRow row)
    {
        var aliasType = Common.ResolveDeclaredTypeName(_analysis.Module.Name, alias.Name);
        var baseBound = alias.Base.Type;
        var baseType = Common.ResolveType(alias.Base);
        var input = Value(row.Inputs[0].Value);
        const string recorder = "(ctx as global::Trulic.Runtime.Internal.Verification.IVerificationAliasRecorder)";
        void BeginInput()
        {
            Line($"{baseType} __input = {input};");
            Line($"{recorder}?.AliasInput(__input);");
            Line($"{Vc}.BeginSubject(null);");
            Line($"{Vc}.ReplayBegins();");
        }
        var call = $"{Vc}.EndSubject<{aliasType}>(true, (({aliasType})(__input)))";
        if (expected.RejectsKind is { } kind)
        {
            var identity = alias.RowRejectionIdentity(expected, _analysis, Names()) ?? kind;
            using (Open("try"))
            {
                BeginInput();
                Line($"_ = {call};");
                Line($"ctx.Fail(\"<value>\", \"rejects {Escape(kind)}\");");
            }
            using (Open($"catch ({EmittedTypeNames.AliasValidationException} __rejection)"))
            {
                Line($"{recorder}?.AliasOutcome(null, __rejection.RejectionKind);");
                Line($"if (__rejection.RejectionKind == \"{Escape(identity)}\") ctx.Pass();");
                Line($"else ctx.Fail(\"rejects \" + __rejection.RejectionKind, \"rejects {Escape(identity)}\");");
            }
            return;
        }

        BeginInput();
        var value = row.Expectation.Value!;
        Line($"{baseType} __actual = {call}.Value;");
        Line($"{recorder}?.AliasOutcome(__actual, null);");
        Line($"{baseType} __expected = {Value(value)};");
        EmitComparisonCheck("==", LiteralCastType(value, baseBound), "__actual", "__expected", baseBound);
    }

    // ---------------------------------------------------------------- transitions

    private void EmitTransitionEntries(
        BoundDecl host, BoundTransitions transitions, ParsedModule module, IReadOnlyList<ParsedModule> importedModules,
        string sourceFile, IReadOnlyDictionary<string, ulong> targetHashes, IReadOnlyDictionary<string, string> inferredEmits)
    {
        var declName = host.Name;
        var target = $"{_hir.Name}.{declName}";
        var logicHash = HashFor(targetHashes, target);
        void Write(BoundVerifyRow item, CoreVerifyRow core, string? state, int carry)
        {
            InRow(core, () =>
            {
                using var receiver = state is null ? null : Expressions.ReadingSubject(state);
                if (item.ObservationIn(_hir) is { } query)
                    EmitFunctionRunBody(query, item.Expectation, core, inferredEmits.ContainsKey(query.Name));
                else if (item.IsFactSequence)
                    EmitFactSequenceRunBody(host, transitions, item, core, module, importedModules, state, carry);
                else
                    EmitTransitionRunBody(host, transitions, item, core, carry);
            });
        }

        foreach (var block in transitions.Verify)
        {
            for (var i = 0; i < block.Rows.Length; i++)
            {
                var written = block.Rows[i];
                var row = RowOf(written);
                EmitVerifyEntry(
                    VerifyEntryNaming.EntryName(declName, block.Name, i, block.Rows.Length), block.Name, sourceFile,
                    written.Location, target, target, logicHash,
                    () =>
                    {
                        string? state = null;
                        var step = 0;
                        if (written.ContinuesHistory)
                            foreach (var (prior, number) in block.StateStepsBefore(i))
                            {
                                var next = $"__state{step++}";
                                Line($"var {next} = {Vc}.Unrecorded(() =>");
                                using (_w.Block(closingSuffix: ");"))
                                    Write(prior, RowOf(prior), state, carry: number);
                                state = next;
                            }
                        Write(written, row, state, carry: 0);
                    });
            }
        }
    }

    private static bool OwnsTypeCases(BoundDecl host, BoundTransitions transitions) =>
        transitions.TargetField is null && host is BoundUnionDecl { TypeCases.Length: > 0 };

    private string ResolveDomainType(BoundTypeRef type) =>
        _names?.Domains.DomainOf(type.Head) is { DeclaringModule: { } owner } domain
            ? Common.ResolveDeclaredTypeName(owner, domain.Name)
            : Common.ResolveType(type);

    /// <remarks><paramref name="module"/> and <paramref name="importedModules"/> are where the row's facts name their
    /// union.</remarks>
    private void EmitFactSequenceRunBody(
        BoundDecl host, BoundTransitions transitions, BoundVerifyRow written, CoreVerifyRow row,
        ParsedModule module, IReadOnlyList<ParsedModule> importedModules, string? state, int carry)
    {
        var declName = host.Name;
        var group = transitions.FactGroupOf(written, _analysis, module, importedModules)
            ?? throw new InvalidOperationException($"the fact row at {written.Location} folds no handles group");
        var transitionsType = Common.ResolveDeclaredTypeName(_hir.Name, EmittedTypeNames.ForTransitions(declName));
        var stateCs = Common.ResolveTypeName(declName);
        var events = Unconverted(row.Inputs[0].Value) is CoreListLiteral list ? list.Elements.Select(Value) : [];
        var eventArray = $"new {ResolveDomainType(group.Union)}[] {{ {string.Join(", ", events)} }}";
        if (row.Inputs.Length > 1 && written.HasFromState)
            state = transitions.TargetField is { } governed
                ? $"{transitionsType}.Initial.__VerifyWith({EmittedTypeNames.VerificationContext}.RequireToken(), {CSharpSpelling.EscapeCSharpIdentifier(governed)}: {Value(row.Inputs[1].Value)})"
                : Value(row.Inputs[1].Value);
        if (carry > 0 && written.Expectation.Rejects is not null)
        {
            var initial = transitions.InitRecord is null && transitions.StartState is { } seed
                ? $"{stateCs}.{seed}" : $"{transitionsType}.Initial";
            Line($"{stateCs} __before = {state ?? initial};");
            CarryResult($"{transitionsType}.Replay(__before, {eventArray})", written, carry);
            return;
        }
        var replay = state is null ? $"{transitionsType}.Replay({eventArray})" : $"{transitionsType}.Replay({state}, {eventArray})";
        var error = group.ErrorIn(_analysis);
        if (carry > 0)
        {
            if (error is null)
                Line($"return {replay};");
            else
                CarryResult(replay, written, carry);
            return;
        }
        if (row.Expectation.Emits is { } expectedEvents)
        {
            var initial = transitions.InitRecord is null && transitions.StartState is { } seed
                ? $"{stateCs}.{seed}" : $"{transitionsType}.Initial";
            Line($"{stateCs} __actual = {state ?? initial};");
            Line($"var __incoming = {eventArray};");
            Line($"var __events = new {EmittedFrameworkTypeNames.List}<{EmittedTypeNames.IDomainEvent}>();");
            Line($"var __begun = {Vc}.BeginSubject(null);");
            Line($"{Vc}.ReplayBegins();");
            using (Open("foreach (var __fact in __incoming)"))
            {
                Line($"var __step = {transitionsType}.Apply(__actual, __fact);");
                if (error is not null) FailOnError("__step");
                var step = error is null ? "__step" : "__step.Value";
                if (group.ReturnsOutcome)
                {
                    Line($"__events.AddRange({step}.Events);");
                    step += ".Result!";
                }
                Line($"__actual = {step};");
            }
            Line($"{Vc}.EndSubject(__begun, __actual);");
            EmitEventAssertions(written.Expectation, row.Expectation, expectedEvents, row.Expectation.Value?.Type);
            return;
        }
        var errorType = error is null ? null : Transitions.ErrorTypeName(error, _analysis);
        var call = SubjectCall(new RowCall(replay, errorType is null ? stateCs : $"{EmittedTypeNames.Result}<{stateCs}, {errorType}>"), function: null);
        var expected = written.Expectation;
        var core = row.Expectation;

        if (error is not null)
        {
            if (expected.Rejects is not null && core.Rejects is { } rejectsCore)
            {
                EmitRejectsCheck(call, expected, rejectsCore, error.Name, channels: RejectionHeads.SingleChannel(error));
                return;
            }
            Line($"{call.Type} __outcome = {call.Expression};");
            using (Open("if (!__outcome.IsOk)"))
            {
                Line("ctx.Fail(__outcome.Error?.GetType().Name ?? \"<null>\", \"<folded state>\");");
                Line("return;");
            }
            Line($"{stateCs} __state = __outcome.Value;");
        }
        else
        {
            Line($"{stateCs} __state = {call.Expression};");
        }

        if (core.Items is { } items)
            EmitPatternItems(items, expected.PatternItems!.Value, "__state");
        else if (core.Value is { } value)
            EmitStateEquality(host, transitions, stateCs, value, core.Comparison, "__state");
        else
            Line("ctx.Pass();");
    }

    private void EmitStateEquality(
        BoundDecl host, BoundTransitions transitions, string ownerCs, CoreExpr value, string op, string actual)
    {
        var expectedType = OwnsTypeCases(host, transitions) ? ownerCs : Expressions.TypeName(value.Type);
        Line($"{expectedType} __expected = {Value(value)};");
        EmitComparisonCheck(op, castType: null, actual, "__expected");
    }

    private void CarryResult(string call, BoundVerifyRow written, int step)
    {
        var rejects = written.Expectation.Rejects is not null;
        var mismatch = rejects ? "IsOk" : "IsError";
        Line($"var __prior = {call};");
        Line($"if (__prior.{mismatch}) throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"{BoundVerify.UnexpectedOutcome(written, step)}\");");
        Line(rejects ? "return __before;" : "return __prior.Value;");
    }

    private void EmitTransitionRunBody(
        BoundDecl host, BoundTransitions transitions, BoundVerifyRow written, CoreVerifyRow row, int carry)
    {
        var declName = host.Name;
        var transitionName = written.CalledTransition
            ?? throw new InvalidOperationException($"the transition row at {written.Location} calls no transition");
        var lowered = Unconverted(row.Inputs[0].Value) as CoreTransitionCall
            ?? throw new InvalidOperationException($"the transition row at {written.Location} lowers to no transition call");
        var argumentNames = written.CallArgumentNames;
        var arguments = new List<string>();
        var provided = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var held = new List<(string Name, string Local)>();
        void Supply(string name, string value)
        {
            var local = $"__capability{held.Count}";
            Line($"var {local} = {value};");
            arguments.Add($"{CapabilityArgumentName(name)}: {local}");
            held.Add((name, local));
            provided.Add(name);
        }
        var position = 0;
        for (var i = 0; i < argumentNames.Length && i < lowered.Arguments.Length; i++)
        {
            var value = lowered.Arguments[i];
            if (argumentNames[i] is { } named)
            {
                Supply(named, OwnedCapability(named, value));
                continue;
            }
            var slot = transitions.PositionalCallSlot(declName, written, position++);
            if (slot is { Kind: Analysis.Binding.RowSlotKind.Capability } capability)
            {
                arguments.Add(OwnedCapability(capability.Name, value));
                provided.Add(capability.Name);
            }
            else
            {
                arguments.Add(Value(value));
            }
        }
        foreach (var capability in transitions.CapabilitiesInForce)
        {
            if (provided.Contains(capability) || ManifestSurface.CapabilityContextAccess(capability) is not { } run)
                continue;
            Supply(capability, run);
        }
        foreach (var (name, local) in held)
            Expressions.HoldCapability(name, local);
        var transitionsType = Common.ResolveDeclaredTypeName(_hir.Name, EmittedTypeNames.ForTransitions(declName));
        var ownerCs = lowered.Type is { } typed ? Common.ResolveType(typed) : Common.ResolveTypeName(declName);
        var stateCs = Transitions.StateTypeOf(ownerCs, host is BoundRecordDecl record ? record.Fields : [], transitions.TargetField);
        var typeArguments = UnionTypeArguments(lowered.Type) is { Count: > 0 } pinned ? $"<{string.Join(", ", pinned)}>" : "";
        if (carry > 0 && written.Expectation.Rejects is not null)
        {
            Line($"{ownerCs} __before = {arguments[0]};");
            arguments[0] = "__before";
        }
        var emits = transitions.EmitsFor(written);
        var checkEvents = row.Expectation.Emits is not null;
        var success = TransitionEmitSession.OutcomeType(ownerCs, checkEvents);
        var project = (emits, checkEvents) switch
        {
            (true, false) => ".Map(static __outcome => __outcome.Result)",
            (false, true) => $".Map(static __state => new {success}(__state, []))",
            _ => "",
        };
        var invocation = $"{transitionsType}.{transitionName}{typeArguments}({string.Join(", ", arguments)})";
        var channel = Transitions.ChannelTypeOf(transitions, stateCs);
        var call = SubjectCall(new RowCall($"{invocation}{project}", $"{EmittedTypeNames.Result}<{success}, {channel}>"), function: null);
        if (written.GivenCount is { } count)
        {
            var raw = SubjectCall(new RowCall(invocation,
                $"{EmittedTypeNames.Result}<{TransitionEmitSession.OutcomeType(ownerCs, emits)}, {channel}>"), function: null);
            var outcome = emits ? "__command" : $"__command.Map(static state => new {TransitionEmitSession.OutcomeType(ownerCs, true)}(state, []))";
            var initial = string.Join(", ", row.Inputs.Skip(1).Take(count).Select(x => Value(x.Value)));
            var final = string.Join(", ", row.Inputs.Skip(1 + count).Select(x => Value(x.Value)));
            Line($"var __initial = new object[] {{ {initial} }};");
            Line($"var __command = {raw.Expression};");
            Line($"global::{_session.FlowNamespace}.Flow.Batch? __batch = null;");
            Line($"var __run = global::{_session.FlowNamespace}.Flow.Run(__initial, {outcome}, batch => __batch = batch);");
            var subject = emits ? "__command.Value.Result" : "__command.Value";
            Line($"var __difference = __run.Failure ?? global::{_session.FlowNamespace}.Flow.Difference(__batch, {subject}, new object[] {{ {final} }});");
            Line($"var __trace = global::{_session.FlowNamespace}.Flow.Describe(__run with {{ Failure = __difference }});");
            using (Open("if (ctx is global::Trulic.Runtime.Internal.Verification.IVerificationFlowRecorder __recorder)"))
            {
                Line("__recorder.RecordFlow(__trace);");
                Line("foreach (var __step in __run.Steps) __recorder.RecordDelivery(__step.Sender, __step.Event, __step.Recipient, __step.DisplayKey);");
            }
            using (Open("if (__difference is not null)"))
            {
                Line("ctx.Fail(__difference, \"the final instances in expect\", __trace);");
                Line("return;");
            }
            call = new RowCall($"__command{project}", call.Type);
        }

        var expected = written.Expectation;
        var core = row.Expectation;
        if (carry > 0)
        {
            CarryResult(call.Expression + (checkEvents ? ".Map(static __outcome => __outcome.Result)" : ""), written, carry);
            return;
        }
        if (expected.RejectsNotAllowed)
        {
            Line($"{call.Type} __result = {call.Expression};");
            using (Open("if (!__result.IsError || !__result.Error.IsNotAllowed)"))
            {
                Line($"ctx.Fail(__result.IsError ? __result.Error.ToString() : \"<ok>\", \"{TransitionRejections.NotAllowed}\");");
                Line("return;");
            }
            Line("ctx.Pass();");
        }
        else if (expected.Rejects is not null && core.Rejects is { } rejectsCore)
        {
            var error = transitions.ErrorIn(_analysis);
            EmitRejectsCheck(
                call, expected, rejectsCore, error?.Name, errorAccess: "__result.Error.RejectedError",
                channels: error is null ? null : RejectionHeads.SingleChannel(error));
        }
        else if (core.Emits is { } events)
        {
            EmitEmitsCheck(call, expected, core, events, ownerCs, lowered.Type, returnsResult: true, carriesEvents: true);
        }
        else if (core.Items is { } items)
        {
            EmitResultOkGuard(call);
            Line($"{ownerCs} __value = __result.Value;");
            EmitPatternItems(items, expected.PatternItems!.Value, "__value");
        }
        else if (core.Value is { } value)
        {
            EmitResultOkGuard(call);
            Line($"{ownerCs} __actual = __result.Value;");
            EmitStateEquality(host, transitions, ownerCs, value, core.Comparison, "__actual");
        }
        else
        {
            Line($"_ = {call.Expression};");
            Line("ctx.Pass();");
        }
    }

    private static CoreExpr Unconverted(CoreExpr value) => value switch
    {
        CoreConversion conversion => Unconverted(conversion.Operand),
        CoreLanding landing => Unconverted(landing.Operand),
        _ => value,
    };

    /// <summary>The type arguments a row pins on a generic union it transitions.</summary>
    private List<string> UnionTypeArguments(BoundType? type) =>
        type is { TypeArguments.Count: > 0 }
        && !type.TypeArguments.Any(argument => argument.Identity is BoundTypeIdentity.TypeParameter)
        && _analysis.DeclarationOf(type)?.Kind == TypeDeclarationKind.Union
            ? type.TypeArguments.Select(argument => Common.ResolveType(argument)).ToList()
            : [];
}
