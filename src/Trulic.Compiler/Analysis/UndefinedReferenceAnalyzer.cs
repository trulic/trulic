using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Parsing;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class UndefinedReferenceAnalyzer
{
    private static readonly ISet<string> EmptyBinders = new HashSet<string>(StringComparer.Ordinal);
    private static readonly IReadOnlyDictionary<string, string> EmptyEntryScope =
        new Dictionary<string, string>(0, StringComparer.Ordinal);

    private static string ComparisonOf(ImmutableArray<BoundExpr> arguments)
    {
        foreach (var argument in arguments)
        {
            if (HirBinder.Unwrap(argument).WrittenPath is { Count: 2 } parts
                && string.Equals(parts[0], "StringComparison", StringComparison.Ordinal))
                return parts[1];
        }
        return "";
    }

    public static IReadOnlyList<Diagnostic> Analyze(ParsedModule module, SymbolTable symbols) =>
        Analyze(module, symbols, [module]);

    public static IReadOnlyList<Diagnostic> Analyze(
        ParsedModule module, SymbolTable symbols, IReadOnlyList<ParsedModule> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (symbols is null) throw new ArgumentNullException(nameof(symbols));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));
        return Analyze(HirBinder.Bind(module, allModules), symbols);
    }

    internal static IReadOnlyList<Diagnostic> Analyze(
        BoundModule hir,
        SymbolTable symbols,
        EmitContext? precomputedEmitContext = null)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));
        if (symbols is null) throw new ArgumentNullException(nameof(symbols));

        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;
        IReadOnlyList<ParsedModule> allModules = analysis.BuiltOver.Count > 0 ? analysis.BuiltOver : [analysis.Module];

        var context = new Context(
            hir,
            analysis.Module,
            symbols,
            ModuleVisibility.BuildModuleLookup(allModules),
            diagnostics,
            precomputedEmitContext ?? EmitContext.Build(allModules))
        {
            Analysis = analysis,
        };

        RefuseBareBuiltInCalls(hir, analysis, context);
        RefuseUnansweredQualifiedCalls(hir, analysis, context);
        RefuseTwoReadingsInClaims(hir, analysis, context);
        RefuseVariantAndWrapperMember(hir, analysis, context);
        RefuseTwoExampleRoots(hir, analysis, context);
        RefuseImportAndTypeHead(hir, analysis, context);
        RefuseEnumHolders(hir, analysis, context);
        RefuseQualifierSpellings(hir, analysis, context);

        context.PreciseValueScope = true;
        foreach (var root in NonExecutableValueRoots(hir))
        {
            var scope = Scope(root.ScopeNames);
            if (root.PredicateSubject is not null)
                scope.UnionWith(root.PredicateSubject.PredicateFieldTypes(analysis).Keys);
            Walk(root.Node, scope, context);
        }
        context.PreciseValueScope = false;

        context.PreciseValueScope = true;
        foreach (var fn in hir.DeclarationsOf<BoundFunctionDecl>())
        {
            foreach (var block in fn.Forall)
            {
                context.OmittedClaimParameters = new HashSet<string>(fn.Parameters
                    .Where(p => !block.Bindings.Any(b => string.Equals(b.Name, p.Name, StringComparison.Ordinal)))
                    .Select(p => p.Name), StringComparer.Ordinal);
                context.Claim = block;
                foreach (var root in FunctionClaimValueRoots(block, fn))
                {
                    var scope = Scope(root.ScopeNames);
                    if (root.PredicateSubject is not null)
                        scope.UnionWith(root.PredicateSubject.PredicateFieldTypes(analysis).Keys);
                    Walk(root.Node, scope, context);
                }
            }
        }
        context.OmittedClaimParameters.Clear();
        context.Claim = null;
        context.PreciseValueScope = false;

        // Transition claims keep their existing owner and typing diagnostic.
        foreach (var root in TransitionClaimValueRoots(hir))
            CheckQualifiedHeadsUnder(root.Node, Scope(root.ScopeNames), context);

        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl func:
                    AnalyzeFunction(func, context);
                    break;
                case BoundShapeDecl shape:
                    AnalyzeStructure(
                        shape.Name, shape.Traits, shape.Fields, shape.Checks,
                        shape.Transitions, context);
                    break;
                case BoundEntityDecl entity:
                    AnalyzeStructure(
                        entity.Name, entity.Traits, entity.Fields, entity.Checks,
                        entity.Transitions, context);
                    break;
                case BoundUnionDecl { Transitions: { } unionTransitions } union:
                    AnalyzeStructure(union.Name, [], [], [], unionTransitions, context);
                    break;
                case BoundTypeAliasDecl alias:
                    // Alias checks bind the aliased value as `value`.
                    foreach (var check in alias.Checks)
                        WalkCheck(check, Scope(["value"]), context);
                    break;
            }
        }

        return diagnostics;
    }

    private readonly record struct ValueRoot(
        BoundNode Node,
        IEnumerable<string> ScopeNames,
        BoundTypeRef? PredicateSubject = null);

    private readonly record struct EvaluatedRoot(
        BoundNode Node,
        IReadOnlyDictionary<string, string> EntryScope);

    private static IEnumerable<BoundNode> EvaluatedNodes(BoundNode root)
    {
        var pending = new Stack<BoundNode>();
        var scratch = new List<BoundNode>(8);
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            switch (current)
            {
                case BoundConversion conversion:
                    pending.Push(conversion.Operand);
                    continue;
                case BoundLanding landing:
                    pending.Push(landing.Operand);
                    continue;
                case BoundPresentRead read:
                    pending.Push(read.Operand);
                    continue;
            }
            yield return current;
            if (current is BoundMemberAccess && current.WrittenPath is not null)
                continue;
            scratch.Clear();
            HirWalk.AppendEvaluatedChildren(current, scratch);
            for (var i = scratch.Count - 1; i >= 0; i--)
                pending.Push(scratch[i]);
        }
    }

    private static IEnumerable<EvaluatedRoot> ReferenceRoots(BoundModule hir)
    {
        foreach (var argument in hir.DeclarationTagArguments())
            yield return new EvaluatedRoot(argument, EmptyEntryScope);
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    if (fn.Body is { } body)
                        yield return new EvaluatedRoot(body, EmptyEntryScope);
                    foreach (var check in fn.Checks)
                    {
                        yield return new EvaluatedRoot(check.Condition, EmptyEntryScope);
                        yield return new EvaluatedRoot(check.Rejects, EmptyEntryScope);
                    }
                    foreach (var verify in fn.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var node in RowNodes(row, wholeRecord: false, includeTags: false))
                                yield return new EvaluatedRoot(node, EmptyEntryScope);
                    break;

                case BoundRecordDecl record:
                    foreach (var check in record.Checks)
                    {
                        yield return new EvaluatedRoot(check.Condition, EmptyEntryScope);
                        yield return new EvaluatedRoot(check.Rejects, EmptyEntryScope);
                    }
                    if (record.Transitions is { } recordTransitions)
                        foreach (var root in TransitionEmittedRoots(recordTransitions, record.Fields))
                            yield return root;
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return new EvaluatedRoot(field.Value, EmptyEntryScope);
                    break;

                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionEmittedRoots(unionTransitions, ImmutableArray<BoundField>.Empty))
                        yield return root;
                    break;

                case BoundTypeAliasDecl alias:
                    foreach (var check in alias.Checks)
                    {
                        yield return new EvaluatedRoot(check.Condition, EmptyEntryScope);
                        yield return new EvaluatedRoot(check.Rejects, EmptyEntryScope);
                    }
                    foreach (var verify in alias.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var node in RowNodes(row, wholeRecord: false, includeTags: false))
                                yield return new EvaluatedRoot(node, EmptyEntryScope);
                    break;
            }
        }
    }

    private static IEnumerable<EvaluatedRoot> TransitionEmittedRoots(
        BoundTransitions transitions,
        ImmutableArray<BoundField> fields)
    {
        if (transitions.InitRecord is { } initFields)
            foreach (var field in initFields)
                yield return new EvaluatedRoot(field.Value, EmptyEntryScope);

        var fieldScope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in fields)
            fieldScope[field.Name] = field.Type.Head;

        var capabilities = transitions.CapabilitiesInForce.Length > 0
            ? transitions.CapabilitiesInForce
            : transitions.Capabilities;

        var coveredClauses = new HashSet<BoundNode>(SameSyntax.Instance);
        if (transitions.Decorating && transitions.Lent.Length > 0)
        {
            foreach (var lent in transitions.Lent)
            {
                if (lent.Clauses is not { } clauses)
                    continue;
                coveredClauses.Add(clauses);
                var entryScope = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
                foreach (var param in lent.BoundParameters)
                    entryScope[param.Name] = param.Type.Head;
                foreach (var capability in capabilities)
                    if (Capabilities.DeclaredType(capability) is { } capType)
                        entryScope[capability] = capType.Head;
                foreach (var node in ArrowNodes(clauses))
                    yield return new EvaluatedRoot(node, entryScope);
            }
        }

        foreach (var entry in transitions.Entries)
        {
            var entryScope = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
            foreach (var param in entry.Parameters)
                entryScope[param.Name] = param.Type.Head;
            foreach (var capability in capabilities)
                if (Capabilities.DeclaredType(capability) is { } capType)
                    entryScope[capability] = capType.Head;

            foreach (var arrow in entry.Arrows)
                foreach (var node in ArrowNodes(arrow))
                    yield return new EvaluatedRoot(node, entryScope);
            if (entry.Clauses is { } clauses && !coveredClauses.Contains(clauses))
                foreach (var node in ArrowNodes(clauses))
                    yield return new EvaluatedRoot(node, entryScope);
            if (entry.OtherwiseRejects is { } otherwise)
                yield return new EvaluatedRoot(otherwise, entryScope);
        }

        foreach (var group in transitions.Handles)
        {
            foreach (var fact in group.Facts)
            {
                var factScope = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
                if (fact.Binding is { } binding)
                    factScope[binding] = group.Union.Head;
                foreach (var arrow in fact.Arrows)
                    foreach (var node in ArrowNodes(arrow))
                        yield return new EvaluatedRoot(node, factScope);
                if (fact.OtherwiseRejects is { } otherwise)
                    yield return new EvaluatedRoot(otherwise, factScope);
            }
        }

        foreach (var verify in transitions.Verify)
            foreach (var row in verify.Rows)
                foreach (var node in RowNodes(row, transitions.WholeRecord, includeTags: false))
                    yield return new EvaluatedRoot(node, EmptyEntryScope);
    }

    private static IEnumerable<BoundNode> ClaimRoots(BoundModule hir, bool valueReferencesOnly)
    {
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    foreach (var block in fn.Forall)
                        foreach (var node in ForallNodes(block, transitionRows: false, wholeRecord: false, valueReferencesOnly))
                            yield return node;
                    break;

                case BoundRecordDecl { Transitions: { } recordTransitions }:
                    foreach (var block in recordTransitions.Forall)
                        foreach (var node in ForallNodes(block, transitionRows: true, recordTransitions.WholeRecord, valueReferencesOnly))
                            yield return node;
                    break;

                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var block in unionTransitions.Forall)
                        foreach (var node in ForallNodes(block, transitionRows: true, unionTransitions.WholeRecord, valueReferencesOnly))
                            yield return node;
                    break;
            }
        }
    }

    private static IEnumerable<BoundNode> AllRoots(BoundModule hir)
    {
        foreach (var root in ReferenceRoots(hir))
            yield return root.Node;
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    foreach (var verify in fn.Verify)
                        foreach (var row in verify.Rows)
                            if (row.Expectation.TaggedWith is { } tags)
                                foreach (var node in TagArgNodes(tags))
                                    yield return node;
                    break;
                case BoundTypeAliasDecl alias:
                    foreach (var verify in alias.Verify)
                        foreach (var row in verify.Rows)
                            if (row.Expectation.TaggedWith is { } tags)
                                foreach (var node in TagArgNodes(tags))
                                    yield return node;
                    break;
                case BoundRecordDecl { Transitions: { } recordTransitions }:
                    foreach (var verify in recordTransitions.Verify)
                        foreach (var row in verify.Rows)
                            if (row.Expectation.TaggedWith is { } tags)
                                foreach (var node in TagArgNodes(tags))
                                    yield return node;
                    break;
                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var verify in unionTransitions.Verify)
                        foreach (var row in verify.Rows)
                            if (row.Expectation.TaggedWith is { } tags)
                                foreach (var node in TagArgNodes(tags))
                                    yield return node;
                    break;
            }
        }
        foreach (var node in ClaimRoots(hir, valueReferencesOnly: false))
            yield return node;
    }

    private static IEnumerable<BoundNode> ArrowNodes(BoundTransitionArrow arrow)
    {
        if (arrow.Guard is { } guard)
            yield return guard;
        foreach (var check in arrow.Checks)
        {
            yield return check.Condition;
            yield return check.Rejects;
        }
        if (!arrow.Inherited && arrow.Target is { } target)
            yield return target;
        foreach (var update in arrow.Updates)
            yield return update.Value;
    }

    private static IEnumerable<BoundNode> ForallNodes(
        BoundForall block, bool transitionRows, bool wholeRecord, bool valueReferencesOnly)
    {
        if (block.Where is { } where)
            yield return where;
        foreach (var row in block.Rows)
            foreach (var node in RowNodes(row, wholeRecord, includeTags: true, transitionRows, valueReferencesOnly))
                yield return node;
    }

    private static IEnumerable<BoundNode> RowNodes(
        BoundVerifyRow row,
        bool wholeRecord,
        bool includeTags,
        bool transitionRows = false,
        bool valueReferencesOnly = false)
    {
        var hasTransitionHead = transitionRows && valueReferencesOnly && row.CalledTransition is not null;
        var skipFromState = wholeRecord && row.HasFromState;
        for (var i = 0; i < row.Inputs.Length; i++)
        {
            var input = row.Inputs[i];
            if (hasTransitionHead && i == 0)
            {
                if (HirBinder.Unwrap(input.Value) is BoundCall headCall)
                    foreach (var argument in headCall.Arguments)
                        yield return argument;
                continue;
            }
            if (skipFromState && i == 1)
                continue;
            yield return input.Value;
        }

        var expected = row.Expectation;
        if (expected.Equality is { } equality)
            yield return equality;
        if (expected.Law is { } law)
            yield return law;
        if (expected.Rejects is { } rejects && !valueReferencesOnly)
            yield return rejects;
        if (expected.Emits is { } emits)
            foreach (var emitted in emits)
                yield return emitted;
        if (expected.PatternItems is { } items)
        {
            foreach (var item in items)
            {
                if (item.Field is { } field)
                    yield return field;
                if (item.Predicate is { } predicate)
                    yield return predicate;
            }
        }
        if (includeTags && expected.TaggedWith is { } tags)
            foreach (var node in TagArgNodes(tags))
                yield return node;
    }

    private static IEnumerable<BoundNode> TagArgNodes(ImmutableArray<BoundTag> tags)
    {
        foreach (var tag in tags)
            foreach (var arg in tag.Arguments)
                yield return arg.Value;
    }

    private static IEnumerable<ValueRoot> NonExecutableValueRoots(BoundModule hir)
    {
        foreach (var argument in hir.DeclarationTagArguments())
            yield return new ValueRoot(argument, []);
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundTypeAliasDecl alias:
                    var aliasSubject = SynthesizedSubject(hir.Name, alias.Name, alias.Location);
                    foreach (var verify in alias.Verify)
                        foreach (var root in RowValueRoots(
                            verify.Rows, [], transitionRows: false, wholeRecord: false,
                            includeTags: false, predicateSubject: aliasSubject))
                            yield return root;
                    break;

                case BoundFunctionDecl fn:
                    var successSubject = fn.SuccessType;
                    foreach (var verify in fn.Verify)
                        foreach (var root in RowValueRoots(
                            verify.Rows, [], transitionRows: false, wholeRecord: false,
                            includeTags: false, predicateSubject: successSubject))
                            yield return root;
                    break;

                case BoundRecordDecl record:
                    if (record.Transitions is { } recordTransitions)
                    {
                        var recordSubject = SynthesizedSubject(hir.Name, record.Name, record.Location);
                        foreach (var verify in recordTransitions.Verify)
                            foreach (var root in RowValueRoots(
                                verify.Rows, [], transitionRows: true, wholeRecord: recordTransitions.WholeRecord,
                                includeTags: false, predicateSubject: recordSubject))
                                yield return root;
                    }
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return new ValueRoot(field.Value, []);
                    break;

                case BoundUnionDecl { Transitions: { } unionTransitions } union:
                    var unionSubject = SynthesizedSubject(hir.Name, union.Name, union.Location);
                    foreach (var verify in unionTransitions.Verify)
                        foreach (var root in RowValueRoots(
                            verify.Rows, [], transitionRows: true, wholeRecord: unionTransitions.WholeRecord,
                            includeTags: false, predicateSubject: unionSubject))
                            yield return root;
                    break;
            }
        }
    }

    private static IEnumerable<ValueRoot> FunctionClaimValueRoots(BoundForall block, BoundFunctionDecl owner)
    {
        var names = block.Bindings.Select(b => b.Name).ToList();
        if (block.Where is { } where)
            yield return new ValueRoot(where, names);
        var subject = owner.SuccessType;
        foreach (var root in RowValueRoots(
            block.Rows, names, transitionRows: false, wholeRecord: false,
            includeTags: true, predicateSubject: subject))
            yield return root;
    }

    private static IEnumerable<ValueRoot> TransitionClaimValueRoots(BoundModule hir)
    {
        foreach (var decl in hir.Declarations)
        {
            var (transitions, host) = decl switch
            {
                BoundRecordDecl record => (record.Transitions, SynthesizedSubject(hir.Name, record.Name, record.Location)),
                BoundUnionDecl union => (union.Transitions, SynthesizedSubject(hir.Name, union.Name, union.Location)),
                _ => (null, null),
            };
            if (transitions is null || host is null)
                continue;
            foreach (var block in transitions.Forall)
            {
                var names = block.Bindings.Select(b => b.Name).ToList();
                if (block.Where is { } where)
                    yield return new ValueRoot(where, names);
                foreach (var root in RowValueRoots(
                    block.Rows, names, transitionRows: true, wholeRecord: transitions.WholeRecord,
                    includeTags: true, predicateSubject: host))
                    yield return root;
            }
        }
    }

    private static IEnumerable<ValueRoot> RowValueRoots(
        ImmutableArray<BoundVerifyRow> rows,
        IReadOnlyList<string> scopeNames,
        bool transitionRows,
        bool wholeRecord,
        bool includeTags,
        BoundTypeRef? predicateSubject)
    {
        foreach (var row in rows)
        {
            var hasTransitionHead = transitionRows && row.CalledTransition is not null;
            var skipFromState = wholeRecord && row.HasFromState;
            for (var i = 0; i < row.Inputs.Length; i++)
            {
                var input = row.Inputs[i];
                if (hasTransitionHead && i == 0)
                {
                    if (HirBinder.Unwrap(input.Value) is BoundCall headCall)
                        foreach (var argument in headCall.Arguments)
                            yield return new ValueRoot(argument, scopeNames);
                    continue;
                }
                if (skipFromState && i == 1)
                    continue;
                yield return new ValueRoot(input.Value, scopeNames);
            }

            var expected = row.Expectation;
            if (expected.Equality is { } equality)
                yield return new ValueRoot(equality, scopeNames);
            if (expected.Law is { } law)
                yield return new ValueRoot(law, scopeNames);
            if (expected.Emits is { } emits)
                foreach (var emitted in emits)
                    yield return new ValueRoot(emitted, scopeNames);
            if (expected.PatternItems is { } items)
            {
                foreach (var item in items)
                {
                    if (item.Field is { } field)
                        yield return new ValueRoot(field, scopeNames);
                    if (item.Predicate is { } predicate)
                        yield return new ValueRoot(predicate, scopeNames, predicateSubject);
                }
            }
            if (includeTags && expected.TaggedWith is { } tags)
                foreach (var node in TagArgNodes(tags))
                    yield return new ValueRoot(node, scopeNames);
        }
    }

    private static BoundTypeRef SynthesizedSubject(string moduleName, string typeName, SourceLocation location) =>
        new(Synthesis.NoSyntax, BoundType.Made(typeName, new BoundTypeIdentity.Declared(moduleName, typeName), [], location))
        {
            Synthesized = true,
            SynthesizedAt = location,
        };

    private static void RefuseBareBuiltInCalls(
        BoundModule hir,
        ModuleAnalysis analysis,
        Context context)
    {
        var roots = ReferenceRoots(hir).Select(r => r.Node)
            .Concat(ClaimRoots(hir, valueReferencesOnly: false));
        foreach (var root in roots)
        foreach (var node in EvaluatedNodes(root))
        {
            if (node is not BoundCall call)
                continue;
            var callee = HirBinder.Unwrap(call.Callee);
            if (callee.WrittenName is not { } targetName)
                continue;
            var scope = hir.ScopeAt(call);
            if (scope?.Binders.Contains(targetName) == true
                || context.IsFunction(targetName)
                || context.VariantNames.Contains(targetName)
                || callee is BoundVariantReference
                || BoundModule.SymbolOf(callee) is BoundVariantSymbol
                || call.Target is BoundVariantSymbol
                || IsScalarLiteralConstructor(call, analysis))
                continue;

            if (context.Symbols.ResolveType(targetName, includeErrorTypes: true)?.IsBuiltIn != true)
                continue;

            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndefinedSymbol,
                $"'{targetName}' is a built-in type, not a function or constructor",
                DiagnosticSeverity.Error,
                callee.Location));
        }
    }

    private static bool IsScalarLiteralConstructor(BoundCall call, ModuleAnalysis analysis) =>
        call.Arguments.Length == 1
        && HirBinder.Unwrap(call.Callee) is BoundReference { SelfObject: null, Name: var name }
           and not BoundFieldReference { WrittenWithSelf: true }
        && ScalarLiteralConstructors.Names.Contains(name)
        && !analysis.DeclarationClaimsBuiltInName(name)
        && HirBinder.Unwrap(call.Arguments[0]) is BoundLiteral { Kind: LiteralKind.String };

    private static void RefuseUnansweredQualifiedCalls(
        BoundModule hir, ModuleAnalysis analysis, Context context)
    {
        var builtInHeads = BuiltInHeadedQualifiedNames.Collect(analysis.Module, analysis);
        var qualifiers = new HashSet<string>(StringComparer.Ordinal) { hir.Name };
        foreach (var import in hir.Imports)
            qualifiers.UnionWith(import.Qualifiers);
        var captured = new HashSet<(string, string)>(
            TransitionAnalyzer.CapturingParameters(analysis.Module, analysis).Select(p => (p.Name ?? "", p.Type?.Name ?? "")));
        foreach (var root in ReferenceRoots(hir))
        foreach (var node in EvaluatedNodes(root.Node))
        {
            if (node is not BoundCall call)
                continue;
            var callee = HirBinder.Unwrap(call.Callee);
            if (callee.WrittenPath is not { Count: >= 2 } parts)
                continue;
            var head = parts[0];
            var member = parts[parts.Count - 1];
            var scope = hir.ScopeAt(call);
            if (scope is not null && scope.Binders.Contains(head))
            {
                if (TwoReadings(callee, parts, scope, analysis) is { } ambiguity)
                {
                    context.Diagnostics.Add(ambiguity);
                    continue;
                }
                var headType = HeadType(scope, head);
                var type = headType?.Head;
                var typed = type is not null;
                if (builtInHeads.Contains(new(callee.Location, callee.End, head))
                    || typed && analysis.VisibleUnionDeclaresVariant(type!, member)
                    || ValueHeadedQualifiedNames.IsColorColorVariant(parts, headType, analysis)
                    || ColorColorCalls.VariantAndWrapperMember(parts, headType, analysis)
                    || typed && root.EntryScope.TryGetValue(head, out var entryType)
                        && entryType == type && captured.Contains((head, type!)))
                    continue;
                CheckMemberCall(
                    member, callee.Location, SegmentLocation(callee, parts.Count - 1), context,
                    call);
                continue;
            }

            var qualifier = string.Join(".", parts.Take(parts.Count - 1));
            var targetSyntax = !callee.Synthesized ? SyntaxView.Of(callee.Syntax) as QualifiedNameExpressionSyntax : null;
            if (!qualifiers.Contains(qualifier)
                || context.IsTypeName(head)
                || targetSyntax is not null && (analysis.NamesAFunction(parts)
                    || analysis.NamesOnlyAPrivateFunction(parts)
                    || analysis.AliasCall(targetSyntax, scope?.Binders ?? EmptyBinders) is not null))
                continue;

            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndefinedSymbol,
                $"'{string.Join(".", parts)}' names no function: '{qualifier}' is a module "
                    + $"qualifier, and the module it names declares no function '{member}' this module "
                    + "can see, or the import's list does not name it. A variant is written after its "
                    + "union.",
                DiagnosticSeverity.Error,
                callee.Location));
        }
    }

    private static void RefuseTwoReadingsInClaims(
        BoundModule hir, ModuleAnalysis analysis, Context context)
    {
        foreach (var root in ClaimRoots(hir, valueReferencesOnly: true))
        foreach (var node in EvaluatedNodes(root))
        {
            if (node is not BoundCall call)
                continue;
            var callee = HirBinder.Unwrap(call.Callee);
            if (callee.WrittenPath is not { Count: 2 } parts)
                continue;
            var scope = hir.ScopeAt(call);
            if (scope is not null && TwoReadings(callee, parts, scope, analysis) is { } ambiguity)
                context.Diagnostics.Add(ambiguity);
        }
    }

    private static void RefuseVariantAndWrapperMember(
        BoundModule hir, ModuleAnalysis analysis, Context context)
    {
        var reported = new HashSet<SourceLocation>();
        foreach (var root in ReferenceRoots(hir).Select(r => r.Node)
                     .Concat(ClaimRoots(hir, valueReferencesOnly: true)))
        foreach (var node in EvaluatedNodes(root))
        {
            BoundExpr? target = node switch
            {
                BoundCall call when HirBinder.Unwrap(call.Callee) is { WrittenPath.Count: 2 } callee => callee,
                BoundExpr expr when expr.WrittenPath is { Count: 2 } => expr,
                _ => null,
            };
            if (target is null || target.WrittenPath is not { Count: 2 } parts)
                continue;
            var (head, member) = (parts[0], parts[1]);
            var scope = hir.ScopeAt(node) ?? hir.ScopeAt(target);
            if (scope is null || !scope.Binders.Contains(head))
                continue;
            var headType = HeadType(scope, head);
            if (!ColorColorCalls.VariantAndWrapperMember(parts, headType, analysis)
                || !reported.Add(target.Location))
                continue;
            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ColorColorCallAmbiguity,
                $"'{head}.{member}' has two readings: the variant '{member}' of '{head}', and the "
                    + $"member '{member}' of the value '{head}' of type '{headType!.Format()}'. Rename "
                    + $"the value: then '{head}.{member}' reads the variant, and the new name reads "
                    + "the member.",
                DiagnosticSeverity.Error,
                target.Location));
        }
    }

    /// <summary>Refuses a call of a path whose head, all parts but the last, is an import spelling of a module that
    /// declares a function named like the last part, and also a type that declares a case of that name which one argument
    /// constructs. Neither reading wins: which one the binder took would turn on facts of the other module, such as
    /// whether the function rejects. A path that is not called names no function, and a call with another count of
    /// arguments constructs no case (ADR-0013), so each has one reading. A head with type arguments names only the
    /// type, and a <c>rejects</c> row names only a rejection.</summary>
    private static void RefuseImportAndTypeHead(BoundModule hir, ModuleAnalysis analysis, Context context)
    {
        var reported = new HashSet<SourceLocation>();
        foreach (var root in AllRoots(hir))
        foreach (var node in EvaluatedNodes(root))
        {
            if (node is not BoundCall { Arguments.Length: 1 } call
                || NamesARejection(call)
                || HirBinder.Unwrap(call.Callee) is not { WrittenPath: { Count: >= 2 } parts } target
                || SyntaxView.Of(target.Syntax) is QualifiedNameExpressionSyntax { HeadTypeArguments.Count: > 0 }
                || reported.Contains(target.Location))
                continue;
            var (head, member) = (string.Join(".", parts.Take(parts.Count - 1)), parts[^1]);
            var binders = (hir.ScopeAt(node) ?? hir.ScopeAt(target))?.Binders;
            bool Bound(string spelling) => binders?.Contains(spelling.Split('.')[0]) == true;
            if (Bound(head) || ImportAndTypeReadings(head, member, analysis, Bound) is not { } readings)
                continue;
            reported.Add(target.Location);
            var spellings = new List<string>();
            if (readings.CaseSpelling is { } caseSpelling)
                spellings.Add($"'{caseSpelling}' for the case");
            if (readings.FunctionSpelling is { } functionSpelling)
                spellings.Add($"'{functionSpelling}' for the function");
            var write = spellings.Count > 0 ? $"Write {string.Join(" or ", spellings)}, or rename" : "Rename";
            var (named, renamed) = readings.Own
                ? ("which is the module's own name", "module")
                : ($"which '{head}' names as an import spelling", "import");
            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ColorColorCallAmbiguity,
                $"'{head}.{member}' has two readings: the case '{member}' of the type '{readings.Type}', and the function "
                    + $"'{member}' of the module '{readings.Module}', {named}. {write} the {renamed} or the type.",
                DiagnosticSeverity.Error,
                target.Location));
        }
    }

    private static bool NamesARejection(BoundCall call)
    {
        var parent = call.Syntax.Parent;
        while (parent is { Kind: SyntaxKind.ParenthesizedExpression })
            parent = parent.Parent;
        return parent is { Kind: SyntaxKind.RejectsExpectation };
    }

    /// <summary>The two readings of <paramref name="head"/>.<paramref name="member"/>, and a spelling of each that has
    /// one reading. A spelling whose first part <paramref name="bound"/> names a value in scope reads that value.</summary>
    private static (string Module, bool Own, string Type, string? CaseSpelling, string? FunctionSpelling)? ImportAndTypeReadings(
        string head, string member, ModuleAnalysis analysis, Func<string, bool> bound)
    {
        var imports = analysis.ImportBindings;
        if (TypeSpelledBy(head, analysis) is not var (type, typeSpelling)
            || analysis.VariantDomainOf(type, analysis.VariantInjectionScope()) is not { IsEnum: false } domain
            || domain.Variant(member) is not ({ Fields.Count: 1, TypeCase: null } or { TypeCase: not null })
            || FunctionModuleOf(head, member, analysis) is not { } moduleName)
            return null;
        var function = analysis.ModuleNamed(moduleName) is { } functionModule
            ? VariantDomains.TryModuleSyntax(functionModule)?.Declarations.OfType<FunctionDeclarationSyntax>()
                .FirstOrDefault(fn => fn.Name == member && fn.Params.Count == 1)
            : null;
        var importsOfModule = (VariantDomains.TryModuleSyntax(analysis.Module)?.Imports ?? [])
            .Where(import => import.ModulePath == moduleName && function is not null && ImportBindings.Brings(import, function))
            .ToList();
        var functionSpelling = importsOfModule.SelectMany(ImportBindings.QualifiersOf)
            .FirstOrDefault(qualifier => qualifier != head && !bound(qualifier) && imports.ModuleOf(qualifier) == moduleName
                && TypeNamedBy(qualifier, analysis) is null);
        var declaring = domain.DeclaringModule ?? analysis.Module.Name;
        var moduleSpellings = ImportBindings.ModuleQualifiers(analysis.Module);
        // A generic union's case takes its type arguments from the slot, which a spelling cannot state.
        var caseSpelling = domain.TypeParameters.Count > 0 ? null : moduleSpellings
            .Where(qualifier => !bound(qualifier) && !moduleSpellings.Contains($"{qualifier}.{domain.Name}")
                && imports.Bind(qualifier, domain.Name) == declaring
                && !(TypeNamedBy(qualifier, analysis) is { } qualifierType
                    && analysis.VariantDomainOf(qualifierType, analysis.VariantInjectionScope())?.Variant(domain.Name) is not null))
            .OrderBy(qualifier => qualifier.Length).ThenBy(qualifier => qualifier, StringComparer.Ordinal)
            .FirstOrDefault();
        var own = moduleName == analysis.Module.Name;
        return (moduleName, own, typeSpelling,
            caseSpelling is null ? null : $"{caseSpelling}.{domain.Name}.{member}",
            own ? (bound(member) ? null : member) : functionSpelling is null ? null : $"{functionSpelling}.{member}");
    }

    /// <summary>The type <paramref name="spelling"/> names and how it is spelled: the spelling itself, or the spelling
    /// before the holder of the cases, <c>Variants</c>, when the whole spelling names no type.</summary>
    private static (BoundType Type, string Spelling)? TypeSpelledBy(string spelling, ModuleAnalysis analysis)
    {
        if (TypeNamedBy(spelling, analysis) is { } type)
            return (type, spelling);
        const string holder = ".Variants";
        return spelling.EndsWith(holder, StringComparison.Ordinal)
            && spelling[..^holder.Length] is var owner && TypeNamedBy(owner, analysis) is { } ownerType
            ? (ownerType, owner)
            : null;
    }

    /// <summary>The type <paramref name="spelling"/> names: a bare type name, or a module spelling and a type name.</summary>
    private static BoundType? TypeNamedBy(string spelling, ModuleAnalysis analysis)
    {
        var dot = spelling.LastIndexOf('.');
        if (dot < 0)
            return analysis.BindTypeNamed(spelling);
        var name = spelling[(dot + 1)..];
        var imports = analysis.ImportBindings;
        return imports.Bind(spelling[..dot], name) is { } declaring
            ? analysis.BindTypeNamedIn(name, declaring)
            : null;
    }

    /// <summary>The module whose function <paramref name="member"/>, with one parameter, the head names: the own
    /// module, or a module that an import spelled <paramref name="head"/> admits the function from. Two imports can
    /// share that spelling.</summary>
    private static string? FunctionModuleOf(string head, string member, ModuleAnalysis analysis)
    {
        static bool Declares(ParsedModule module, Func<FunctionDeclarationSyntax, bool> admits, string member) =>
            VariantDomains.TryModuleSyntax(module)?.Declarations.OfType<FunctionDeclarationSyntax>()
                .Any(fn => fn.Name == member && fn.Params.Count == 1 && admits(fn)) == true;
        if (head == analysis.Module.Name && Declares(analysis.Module, _ => true, member))
            return analysis.Module.Name;
        foreach (var import in VariantDomains.TryModuleSyntax(analysis.Module)?.Imports ?? [])
        {
            if (import.ModulePath is { } path
                && ImportBindings.QualifiersOf(import).Contains(head)
                && analysis.ModuleNamed(path) is { } module
                && !ReferenceEquals(module, analysis.Module)
                && Declares(module, fn => ImportBindings.Brings(import, fn), member))
                return path;
        }
        return null;
    }

    private static void RefuseTwoExampleRoots(
        BoundModule hir, ModuleAnalysis analysis, Context context)
    {
        var reported = new HashSet<SourceLocation>();
        foreach (var root in AllRoots(hir))
        foreach (var node in EvaluatedNodes(root))
        {
            if (node is BoundExpr expr && expr.WrittenPath is { Count: >= 3 } parts)
            {
                CheckExampleRootPath(expr.Location, parts, hir.ScopeAt(expr), analysis, context, reported);
            }
            else if (node is BoundMatch match)
            {
                var scope = hir.ScopeAt(match);
                foreach (var arm in match.Arms)
                foreach (var (pathNode, pathParts) in QualifiedNamesInPattern(arm.Pattern))
                    CheckExampleRootPath(pathNode.Location, pathParts, scope, analysis, context, reported);
            }
            else if (node is BoundTable table)
            {
                var scope = hir.ScopeAt(table);
                foreach (var row in table.Rows)
                foreach (var pattern in row.Patterns)
                foreach (var (pathNode, pathParts) in QualifiedNamesInPattern(pattern))
                    if (pathParts.Count >= 3)
                        CheckExampleRootPath(pathNode.Location, pathParts, scope, analysis, context, reported);
            }
        }
    }

    private static void CheckExampleRootPath(
        SourceLocation location,
        IReadOnlyList<string> parts,
        BoundScope? scope,
        ModuleAnalysis analysis,
        Context context,
        HashSet<SourceLocation> reported)
    {
        if (scope?.Binders.Contains(parts[0]) == true
            || analysis.ExampleRootReadings(parts) is not { Count: >= 2 } readings
            || !reported.Add(location))
            return;
        var described = readings.Select(reading =>
        {
            var spelled = string.Join(".", parts.Take(reading.Length));
            var (type, example) = (parts[reading.Length - 2], parts[reading.Length - 1]);
            return reading.Qualifier is null
                ? $"'{spelled}' is the example '{example}' of the type '{type}'"
                : $"'{spelled}' is the example '{example}' of the type '{type}' in the module "
                    + $"'{reading.DeclaringModule}'";
        });
        var renames = readings.Select(reading =>
            reading.Qualifier is null ? $"the type '{parts[0]}'"
            : analysis.AliasAloneSupplies(reading.Qualifier, reading.DeclaringModule!)
                ? $"the import alias '{reading.Qualifier}'"
            : $"the type '{parts[reading.Length - 2]}' in the module '{reading.DeclaringModule}'");
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ColorColorCallAmbiguity,
            $"'{string.Join(".", parts)}' has {CountWord(readings.Count)} readings: "
                + $"{Series(described.ToList(), ", and ")}. Rename {Series(renames.ToList(), " or ")}.",
            DiagnosticSeverity.Error,
            location));
    }

    private static void RefuseEnumHolders(BoundModule hir, ModuleAnalysis analysis, Context context)
    {
        var reported = new HashSet<SourceLocation>();
        var roots = AllRoots(hir).ToList();
        foreach (var root in roots)
        foreach (var node in EvaluatedNodes(root))
        {
            if (node is not (BoundMatch or BoundTable))
                continue;
            var scope = hir.ScopeAt(node);
            var cases = node is BoundMatch match
                ? match.Arms.Select(arm => (arm.Pattern, Subject: HirBinder.Unwrap(match.Subject).Type))
                : ((BoundTable)node).Rows.SelectMany(row => row.Patterns.Select((pattern, column) =>
                    (pattern, Subject: column < ((BoundTable)node).Inputs.Length
                        ? HirBinder.Unwrap(((BoundTable)node).Inputs[column]).Type
                        : null)));
            foreach (var (pattern, subject) in cases)
            {
                var casePattern = pattern.Case;
                BoundNode headNode = casePattern is BoundVariantPattern { Head: { } head } ? head : casePattern;
                foreach (var (pathNode, parts, operand) in PatternPaths(pattern, operand: false))
                {
                    // A comparison's operand is a value: a value at the site heads it.
                    if (operand)
                    {
                        if (scope?.Binders.Contains(parts[0]) != true)
                            RefuseEnumHolder(pathNode, parts, subject: null, inPattern: false, analysis, context, reported);
                        RefuseMemberACaseLacks(pathNode, parts, analysis.Facts.CaseMemberLackOf(pathNode.Location), context, reported);
                        continue;
                    }
                    var slot = (pathNode is BoundPattern boundPattern ? boundPattern.Slot : null)
                        ?? analysis.Facts.PatternSlotOf(pathNode.Syntax)
                        ?? (SameSyntax.Instance.Equals(pathNode, headNode) ? subject : null);
                    RefuseEnumHolder(pathNode, parts, slot, inPattern: true, analysis, context, reported);
                    if (BoundModule.SymbolOf(pathNode) is not BoundVariantSymbol)
                        RefuseMemberACaseLacks(pathNode, parts, analysis.CaseMemberReadOf(parts)?.Lacks, context, reported);
                }
            }
        }
        foreach (var root in roots)
        foreach (var node in EvaluatedNodes(root))
        {
            if (node is not BoundExpr expr || expr.WrittenPath is not { Count: >= 3 } parts)
                continue;
            if (hir.ScopeAt(expr)?.Binders.Contains(parts[0]) != true)
            {
                RefuseEnumHolder(expr, parts, subject: null, inPattern: false, analysis, context, reported);
                RefuseRejectionHolder(expr, parts, analysis, context, reported);
                // A value's member is the one the binder refused it for.
                RefuseMemberACaseLacks(expr, parts, analysis.Facts.CaseMemberLackOf(expr.Location), context, reported);
            }
        }
    }

    /// <summary>Refuses a case read through the <c>Variants</c> holder of the generated C#, and a path whose import
    /// qualifier names a type that the import's list leaves out: a qualifier reaches only the names its import brings
    /// in. Each carries its fix: drop the holder, or add the type to that import's list.</summary>
    private static void RefuseQualifierSpellings(BoundModule hir, ModuleAnalysis analysis, Context context)
    {
        var reported = new HashSet<SourceLocation>();
        foreach (var root in AllRoots(hir))
        foreach (var node in HirWalk.DescendantsAndSelf(root))
        {
            var parts = node switch
            {
                BoundRecord { Written.Head: var head } when head.IndexOf('.') > 0 => head.Split('.'),
                BoundRecordPattern { WrittenTypeName: var head } when head.IndexOf('.') > 0 => head.Split('.'),
                _ => node.WrittenPath,
            };
            if (parts is not { Count: >= 2 }
                || node.Synthesized
                || hir.ScopeAt(node)?.Binders.Contains(parts[0]) == true
                || reported.Contains(node.Location))
                continue;
            if (analysis.UnionHolderIndex(parts) is { } holder)
            {
                if (HolderTokens(node.Syntax, holder) is not var (dot, word))
                    continue;
                reported.Add(node.Location);
                var written = string.Join(".", parts);
                var remedy = string.Join(".", parts.Where((_, index) => index != holder));
                context.Diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.VariantsHolderSpelling,
                    $"`{written}` reads the case through `Variants`, which only the generated C# declares; write `{remedy}`",
                    DiagnosticSeverity.Error,
                    node.Location)
                {
                    Help = "`trulic compile fix` drops `.Variants`",
                    Fix = new SourceFix("Drop `.Variants`", [new SourceChange(dot.Location, word.EndLocation, "")]),
                });
                continue;
            }
            // A handling arm names the callee's error through the module without the import listing it.
            if (BoundModule.SymbolOf(node) is not null
                || node is BoundPattern { Slot: var slot } && IsHandlingArm(node.Syntax, analysis)
                    && analysis.KindOfALeftOutError(parts, slot) is not null)
                continue;
            if (QualifierRefusals.Of(analysis, parts, node.Location, DiagnosticCodes.UndefinedSymbol) is not { } refusal
                || context.Diagnostics.Any(d => d.Code == DiagnosticCodes.UndefinedSymbol && d.Location == node.Location))
                continue;
            reported.Add(node.Location);
            context.Diagnostics.Add(refusal);
        }
    }

    /// <summary>Whether <paramref name="pattern"/> is the pattern of an arm of the handling form.</summary>
    private static bool IsHandlingArm(SyntaxNode pattern, ModuleAnalysis analysis)
    {
        if (pattern.Parent is not { } parent || SyntaxView.Of(parent) is not MatchArmSyntax arm
            || arm.Pattern?.Node != pattern)
            return false;
        for (var node = parent.Parent; node is not null; node = node.Parent)
            if (SyntaxView.Of(node) is MatchExpressionSyntax)
                return analysis.Facts.HandlingOf(node) is not null;
        return false;
    }

    /// <summary>The dot before the <c>Variants</c> segment at <paramref name="holder"/> of the dotted name that
    /// <paramref name="syntax"/> starts with, and that segment's token.</summary>
    private static (SyntaxToken Dot, SyntaxToken Word)? HolderTokens(SyntaxNode syntax, int holder)
    {
        var segment = 0;
        SyntaxToken? previous = null;
        foreach (var token in syntax.DescendantTokens())
        {
            if (token.Kind is TokenKind.Identifier or TokenKind.TypeIdentifier)
            {
                if (segment == holder)
                    return previous is { Kind: TokenKind.Dot } dot && token.Text == "Variants" ? (dot, token) : null;
                segment++;
            }
            else if (token.Kind != TokenKind.Dot)
                return null;
            previous = token;
        }
        return null;
    }

    private static void RefuseMemberACaseLacks(
        BoundNode path, IReadOnlyList<string> parts, int? lacks, Context context, HashSet<SourceLocation> reported)
    {
        if (lacks is not { } member || !reported.Add(path.Location))
            return;
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndeclaredMember,
            $"Member '{parts[member]}' is not declared for this value",
            DiagnosticSeverity.Error,
            SegmentLocation(path, member)));
    }

    private static void RefuseRejectionHolder(
        BoundNode path, IReadOnlyList<string> parts, ModuleAnalysis analysis, Context context, HashSet<SourceLocation> reported)
    {
        if (analysis.Facts.IsRejectionHead(path.Location)
            || analysis.RejectionReadThroughAHolder(parts) is not { } holder || !reported.Add(path.Location))
            return;
        var written = string.Join(".", parts);
        var remedy = string.Join(".", parts.Where((_, index) => index != holder.Holder));
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            $"Qualified name '{written}' is not defined: the {holder.Kind} '{holder.Owner}' holds no 'Variants'",
            DiagnosticSeverity.Error,
            path.Location)
        {
            Help = $"Write '{remedy}'.",
        });
    }

    private static void RefuseEnumHolder(
        BoundNode path, IReadOnlyList<string> parts, BoundType? subject, bool inPattern, ModuleAnalysis analysis,
        Context context, HashSet<SourceLocation> reported)
    {
        if (analysis.EnumReadThroughAHolder(parts, subject) is not { } holder
            // A value through a member named `Variants` is the member rule's (TRULIC2123).
            || holder.MemberNamedVariants && !inPattern
            || !reported.Add(path.Location))
            return;
        if (holder.MemberNamedVariants)
        {
            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndeclaredMember,
                $"Member '{parts[holder.Holder + 1]}' is not declared for this value",
                DiagnosticSeverity.Error,
                SegmentLocation(path, holder.Holder + 1)));
            return;
        }
        var written = string.Join(".", parts);
        var remedy = string.Join(".", parts.Where((_, index) => index != holder.Holder));
        var named = holder.Enum.DeclaringModule is { } declaring ? $"{declaring}.{holder.Enum.Name}" : holder.Enum.Name;
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            $"Qualified name '{written}' is not defined: the enum '{named}' holds no 'Variants'",
            DiagnosticSeverity.Error,
            path.Location)
        {
            Help = $"Write '{remedy}'.",
        });
    }

    private static string CountWord(int count) => count switch
    {
        2 => "two",
        3 => "three",
        4 => "four",
        5 => "five",
        _ => count.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static string Series(List<string> items, string last) =>
        items.Count == 1
            ? items[0]
            : string.Join(", ", items.Take(items.Count - 1)) + last + items[items.Count - 1];

    private static IEnumerable<(BoundNode Node, IReadOnlyList<string> Parts, bool Operand)> PatternPaths(
        BoundNode node, bool operand)
    {
        if (node is BoundConversion or BoundLanding or BoundPresentRead)
        {
            foreach (var child in HirWalk.Children(node))
            foreach (var path in PatternPaths(child, operand))
                yield return path;
            yield break;
        }
        var inOperand = operand || node is BoundComparisonPattern or BoundBinary;
        if (node is not BoundValuePattern && node.WrittenPath is { } parts)
            yield return (node, parts, inOperand);
        if (node is BoundMemberAccess && node.WrittenPath is not null)
            yield break;
        foreach (var child in HirWalk.Children(node))
        foreach (var path in PatternPaths(child, inOperand))
            yield return path;
    }

    private static IEnumerable<(BoundNode Node, IReadOnlyList<string> Parts)> QualifiedNamesInPattern(BoundNode node)
    {
        foreach (var (pathNode, parts, _) in PatternPaths(node, operand: false))
            yield return (pathNode, parts);
    }

    private static Diagnostic? TwoReadings(
        BoundExpr callee, IReadOnlyList<string> parts, BoundScope scope, ModuleAnalysis analysis)
    {
        if (parts.Count != 2) return null;
        var (head, member) = (parts[0], parts[1]);
        if (!scope.Binders.Contains(head)) return null;
        var headType = ScopeType.In(head, scope.Types, scope.BoundTypes);
        if (headType is null) return null;
        var reading = ColorColorCalls.StaticReading(head, member, headType, analysis);
        if (reading == ColorColorCalls.StaticMember.None
            || !ColorColorCalls.FunctionReading(member, headType, analysis))
            return null;

        var staticReading = reading switch
        {
            ColorColorCalls.StaticMember.Constructor => $"the built-in constructor '{head}.{member}'",
            ColorColorCalls.StaticMember.Value => $"the built-in value '{head}.{member}'",
            _ => $"the variant '{member}' of '{head}'",
        };
        var takesMore = analysis.CallParameterSlots(SyntheticName(member)) is { Count: > 1 };
        var arguments = takesMore ? $"{head}, …" : head;
        return new Diagnostic(
            DiagnosticCodes.ColorColorCallAmbiguity,
            $"'{head}.{member}' has two readings: {staticReading}, and the function '{member}' "
                + $"called with the value '{head}' first. Write '{member}({arguments})' to call the "
                + "function, or rename the value to read the type's member.",
            DiagnosticSeverity.Error,
            callee.Location);
    }

    private static ScopeType? HeadType(BoundScope scope, string head) =>
        ScopeType.In(head, scope.Types, scope.BoundTypes);

    private static SourceLocation SegmentLocation(BoundNode path, int index) =>
        path.WrittenPartSpan(index) is { } span
            ? span.Start
            : path.WrittenPath is { } parts && index < parts.Count
                ? new(path.Location.Line, path.Location.Column + parts.Take(index).Sum(part => part.Length + 1))
                : path.Location;

    private static NameExpressionSyntax SyntheticName(string name)
    {
        var token = new GreenToken(
            name.Length > 0 && char.IsUpper(name[0]) ? TokenKind.TypeIdentifier : TokenKind.Identifier,
            name, name, null, null);
        var green = new GreenNode(SyntaxKind.NameExpression, [token]);
        var tree = new SyntaxTree(name, green, []);
        return (NameExpressionSyntax)SyntaxView.Of(tree.Root)!;
    }

    private static SourceLocation MemberLocation(BoundExpr member) =>
        !member.Synthesized && SyntaxView.Of(member.Syntax) is MemberAccessExpressionSyntax access
            ? MemberSpellings.NameLocation(access)
            : member.Location;

    private sealed record Context(
        BoundModule Hir,
        ParsedModule Module,
        SymbolTable Symbols,
        IReadOnlyDictionary<string, ParsedModule> ModuleLookup,
        List<Diagnostic> Diagnostics,
        EmitContext EmitContext)
    {
        public IReadOnlyDictionary<string, ReceiverResolution.ReceiverMember>? SelfMembers { get; set; }

        public HashSet<string> WithheldSelfMembers { get; set; } = new(StringComparer.Ordinal);

        public string SelfHostName { get; set; } = "";

        private HashSet<string>? _variantNames;
        private List<string>? _functionNames;
        private HashSet<string>? _qualifiedHeads;
        private HashSet<string>? _declarationHeads;
        private Dictionary<string, List<(string Alias, string? Module)>>? _hiddenBaseHeads;
        private HashSet<string>? _moduleHeads;

        public bool PreciseValueScope { get; set; }

        public IReadOnlyDictionary<string, List<(string Alias, string? Module)>> HiddenBaseHeads =>
            _hiddenBaseHeads ??= CollectHiddenBaseHeads(Symbols, ModuleLookup, Hir.Name);

        public HashSet<string> ModuleHeads => _moduleHeads ??= new HashSet<string>(
            Hir.Imports.SelectMany(import => import.Qualifiers).Select(q => q.Split('.')[0])
                .Append(Hir.Name.Split('.')[0]),
            StringComparer.Ordinal);

        public ModuleAnalysis? Analysis { get; set; }

        public HashSet<string> OmittedClaimParameters { get; set; } = new(StringComparer.Ordinal);

        public BoundForall? Claim { get; set; }

        public HashSet<string> VariantNames => _variantNames ??= CollectVariantNames(Symbols);

        public List<string> FunctionNames => _functionNames ??=
            Symbols.AllFunctions.Select(f => f.Name).Distinct(StringComparer.Ordinal).ToList();

        public bool IsFunction(string name) => Symbols.ResolveFunction(name) is not null;

        public bool IsTypeName(string name) =>
            Symbols.ResolveType(name, includeErrorTypes: true) is not null;

        public bool IsDefinedHead(string head) =>
            QualifiedHeads.Contains(head)
            || IsTypeName(head)
            || IsFunction(head)
            || VariantNames.Contains(head);

        public HashSet<string> QualifiedHeads =>
            PreciseValueScope
                ? _declarationHeads ??= CollectQualifiedHeads(Module, Symbols, ModuleLookup, includeValueBindings: false)
                : _qualifiedHeads ??= CollectQualifiedHeads(Module, Symbols, ModuleLookup, includeValueBindings: true);

        private static Dictionary<string, List<(string Alias, string? Module)>> CollectHiddenBaseHeads(
            SymbolTable symbols, IReadOnlyDictionary<string, ParsedModule> moduleLookup, string moduleName)
        {
            var heads = new Dictionary<string, List<(string, string?)>>(StringComparer.Ordinal);
            foreach (var entry in symbols.AllTypes)
            {
                if (entry.Syntax is not TypeAliasDeclarationSyntax
                    || VariantDomains.DomainThroughAliases(entry.Name, symbols, moduleLookup, moduleName, out _) is not { } domain)
                    continue;
                if (!heads.TryGetValue(domain.Name, out var aliases))
                    heads[domain.Name] = aliases = [];
                aliases.Add((entry.Name, domain.DeclaringModule));
            }
            return heads;
        }

        private static HashSet<string> CollectQualifiedHeads(
            ParsedModule module, SymbolTable symbols, IReadOnlyDictionary<string, ParsedModule> moduleLookup,
            bool includeValueBindings)
        {
            var heads = new HashSet<string>(StringComparer.Ordinal);

            if (includeValueBindings)
            {
                heads.UnionWith(["self", "it", "value", "state", "_"]);
                heads.UnionWith(BoundNames.OfModule(module, moduleLookup.Values));
            }

            foreach (var entry in includeValueBindings ? symbols.AllTypes : [])
            {
                var fields = entry.Syntax switch
                {
                    RecordDeclarationSyntax r => r.Fields,
                    TraitDeclarationSyntax t => t.Fields,
                    _ => null,
                };
                if (fields is null)
                    continue;
                foreach (var field in fields)
                    if (field.Name is { } fieldName)
                        heads.Add(fieldName);
            }

            foreach (var entry in symbols.AllTypes)
            {
                if (entry.Syntax is not TypeAliasDeclarationSyntax alias)
                    continue;
                if (alias.BaseType is { } baseType)
                    Collect(TypeName.Of(baseType));
                foreach (var hop in VariantDomains.AliasBaseChain(entry.Name, module, moduleLookup))
                    Collect(hop.Base.Name);
                var domain = VariantDomains.DomainThroughAliases(
                    entry.Name, symbols, moduleLookup, module.Name, out var terminal);
                if (domain is not null)
                    heads.Add(domain.Name);
                else if (terminal is { } ended)
                    heads.Add(ended.Name);
            }

            void Collect(TypeName type)
            {
                if (type.Head.Length > 0)
                    heads.Add(type.Head);
                foreach (var arg in type.Arguments)
                    Collect(arg);
            }

            if (VariantDomains.TryModuleSyntax(module) is { } modSyntax)
            {
                foreach (var import in modSyntax.Imports)
                    foreach (var qualifier in ImportBindings.QualifiersOf(import))
                        heads.Add(qualifier.Split('.')[0]);
            }

            heads.Add(module.Name.Split('.')[0]);

            return heads;
        }

        private static HashSet<string> CollectVariantNames(SymbolTable symbols)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in symbols.AllTypes)
            {
                var domain = VariantDomains.DomainOf(entry, symbols);
                if (domain is null)
                    continue;
                foreach (var v in domain.EffectiveVariants)
                    names.Add(v.Name);
            }
            return names;
        }
    }

    private static HashSet<string> Scope(IEnumerable<string> names) =>
        new(names, StringComparer.Ordinal);

    private static void AnalyzeFunction(BoundFunctionDecl func, Context context)
    {
        if (func.Body is null && func.Checks.Length == 0)
            return;

        var scope = Scope(func.Parameters.Select(p => p.Name));
        scope.UnionWith(func.Capabilities);

        foreach (var check in func.Checks)
            WalkCheck(check, scope, context);

        if (func.Body is not null)
            WalkBlock(func.Body, scope, context);
    }

    private static void AnalyzeStructure(
        string hostName,
        ImmutableArray<BoundTypeRef> hostTraits,
        ImmutableArray<BoundField> fields,
        ImmutableArray<BoundCheck> checks,
        BoundTransitions? transitions,
        Context context)
    {
        var fieldScope = Scope(fields.Select(f => f.Name));

        foreach (var check in checks)
            WalkCheck(check, fieldScope, context);

        if (transitions is null)
            return;

        var hostMembers = HostMembers(hostName, hostTraits, fields, context);

        context.SelfMembers = null;
        if (transitions.InitRecord is { } initRecord)
        {
            foreach (var assignment in initRecord)
            {
                if (transitions.TargetField is { } governed
                    && assignment.Path.Length == 1 && assignment.Path[0] == governed
                    && HirBinder.Unwrap(assignment.Value).IsWrittenName)
                    continue;
                Walk(assignment.Value, Scope([]), context);
            }
        }

        var capabilities = transitions.CapabilitiesInForce.Length > 0
            ? transitions.CapabilitiesInForce
            : transitions.Capabilities;

        void WithEntryScope(IEnumerable<string> names, Action<HashSet<string>> walk)
        {
            // Every arrow position sees the host's fields and the names above.
            var scope = Scope(fieldScope);
            var nameList = names.ToList();
            scope.UnionWith(nameList);

            Dictionary<string, ReceiverResolution.ReceiverMember>? selfMembers = null;
            var withheld = Scope([]);
            if (!scope.Contains("self"))
            {
                selfMembers = new Dictionary<string, ReceiverResolution.ReceiverMember>(
                    hostMembers, StringComparer.Ordinal);
                foreach (var shadowing in nameList)
                {
                    if (selfMembers.Remove(shadowing))
                        withheld.Add(shadowing);
                }
            }

            context.SelfMembers = selfMembers;
            context.WithheldSelfMembers = withheld;
            context.SelfHostName = hostName;
            walk(scope);
            context.SelfMembers = null;
        }

        var coveredClauses = new HashSet<BoundNode>(SameSyntax.Instance);
        if (transitions.Decorating && transitions.Lent.Length > 0)
        {
            foreach (var lent in transitions.Lent)
            {
                if (lent.Clauses is not { } clauses)
                    continue;
                coveredClauses.Add(clauses);
                WithEntryScope(lent.Parameters.Select(p => p.Name).Concat(capabilities), scope =>
                {
                    if (clauses.Guard is { } guard)
                        Walk(guard, Scope(scope), context);
                    foreach (var check in clauses.Checks)
                        WalkCheck(check, scope, context);
                    foreach (var update in clauses.Updates)
                        Walk(update.Value, scope, context);
                });
            }
        }

        foreach (var entry in transitions.Entries)
        {
            var hasArrows = entry.Arrows.Any(arrow => !arrow.Inherited);
            var hasUncoveredClauses = entry.Clauses is { } clauses && !coveredClauses.Contains(clauses);
            if (transitions.Decorating && transitions.Lent.Length > 0
                && !hasArrows && !hasUncoveredClauses && entry.OtherwiseRejects is null)
                continue;

            WithEntryScope(entry.Parameters.Select(p => p.Name).Concat(capabilities), scope =>
            {
                foreach (var arrow in entry.Arrows)
                {
                    if (transitions.Decorating && transitions.Lent.Length > 0 && arrow.Inherited)
                        continue;
                    WalkTransitionArrow(entry, arrow, scope, context);
                }
                if (hasUncoveredClauses && entry.Clauses is { } ownClauses)
                {
                    if (ownClauses.Guard is { } guard)
                        Walk(guard, Scope(scope), context);
                    foreach (var check in ownClauses.Checks)
                        WalkCheck(check, scope, context);
                    foreach (var update in ownClauses.Updates)
                        Walk(update.Value, scope, context);
                }
                if (entry.OtherwiseRejects is { } otherwise)
                    WalkRejection(otherwise, Scope(scope), context);
            });
        }

        foreach (var group in transitions.Handles)
        {
            foreach (var fact in group.Facts)
            {
                var names = fact.Binding is { } binding ? new[] { binding } : Array.Empty<string>();
                WithEntryScope(names, scope =>
                {
                    foreach (var arrow in fact.Arrows)
                        WalkTransitionArrow(fact, arrow, scope, context);
                    if (fact.OtherwiseRejects is { } otherwise)
                        WalkRejection(otherwise, Scope(scope), context);
                });
            }
        }
    }

    private static Dictionary<string, ReceiverResolution.ReceiverMember> HostMembers(
        string hostName,
        ImmutableArray<BoundTypeRef> hostTraits,
        ImmutableArray<BoundField> fields,
        Context context)
    {
        var receiverType = TypeName.Simple(hostName);
        var traitRefs = new List<TypeName>(hostTraits.Length);
        foreach (var trait in hostTraits)
            traitRefs.Add(trait.TypeName);

        var members = new Dictionary<string, ReceiverResolution.ReceiverMember>(StringComparer.Ordinal);
        foreach (var field in fields)
            members[field.Name] = AddMember(members, field.Name, ReceiverResolution.ReceiverMember.Field);
        foreach (var entry in context.Symbols.AllFunctions)
            if (entry.Syntax is FunctionDeclarationSyntax { Name: { } fnName } function
                && ReceiverResolution.ResolvesOnReceiver(function, receiverType, traitRefs, context.EmitContext))
                members[fnName] = AddMember(members, fnName, ReceiverResolution.ReceiverMember.Function);
        return members;

        static ReceiverResolution.ReceiverMember AddMember(
            Dictionary<string, ReceiverResolution.ReceiverMember> map, string name, ReceiverResolution.ReceiverMember kind) =>
            map.TryGetValue(name, out var existing) ? existing | kind : kind;
    }

    private static void WalkTransitionArrow(
        BoundTransitionEntry entry, BoundTransitionArrow arrow, HashSet<string> scope, Context context)
    {
        var arrowScope = scope;
        if (TransitionPatterns.BindersAt(entry, arrow) is { Count: > 0 } binders)
        {
            arrowScope = Scope(scope);
            arrowScope.UnionWith(binders);
        }
        if (arrow.Guard is { } guard)
            Walk(guard, Scope(arrowScope), context);
        foreach (var check in arrow.Checks)
            WalkCheck(check, arrowScope, context);
        foreach (var update in arrow.Updates)
            Walk(update.Value, arrowScope, context);
        if (!arrow.Inherited && arrow.Target is { } target)
            WalkTransitionTarget(target, arrowScope, context);
    }

    private static void WalkTransitionTarget(BoundExpr target, HashSet<string> scope, Context context)
    {
        var unwrapped = HirBinder.Unwrap(target);
        if (unwrapped.WrittenName is { } name && Capabilities.Declared.Contains(name) && !scope.Contains(name))
        {
            Walk(unwrapped, scope, context);
            return;
        }
        switch (unwrapped)
        {
            case BoundCall call when HirBinder.Unwrap(call.Callee).IsWrittenName:
                foreach (var argument in call.Arguments)
                    Walk(argument, scope, context);
                return;
            case BoundRecord record:
                foreach (var field in record.Fields)
                    Walk(field.Value, scope, context);
                return;
            case BoundMap map:
                foreach (var entry in map.Entries)
                    Walk(entry.Value, scope, context);
                return;
            case var _ when unwrapped.IsWrittenName:
                return;
            default:
                Walk(unwrapped, scope, context);
                return;
        }
    }

    private static void WalkCheck(BoundCheck check, HashSet<string> scope, Context context)
    {
        Walk(check.Condition, Scope(scope), context);
        WalkRejection(check.Rejects, Scope(scope), context);
    }

    private static void WalkRejection(BoundExpr rejects, HashSet<string> scope, Context context)
    {
        var unwrapped = HirBinder.Unwrap(rejects);
        switch (unwrapped)
        {
            case BoundCall call when HirBinder.Unwrap(call.Callee).WrittenMemberAccess is not null:
                Walk(unwrapped, scope, context);
                break;
            case BoundCall call:
                foreach (var argument in call.Arguments)
                    Walk(argument, scope, context);
                break;
            case BoundRecord record:
                foreach (var field in record.Fields)
                    Walk(field, scope, context);
                break;
            case BoundMap map:
                foreach (var entry in map.Entries)
                    Walk(entry, scope, context);
                break;
            case var _ when unwrapped.IsWrittenName:
                break;
            default:
                Walk(unwrapped, scope, context);
                break;
        }
    }

    private static void WalkBlock(BoundBlock block, HashSet<string> outer, Context context)
    {
        // Copy: let-bindings introduced here must not leak to sibling blocks.
        var scope = Scope(outer);
        foreach (var statement in block.Statements)
            WalkStatement(statement, scope, context);
        if (block.Result is not null)
            Walk(block.Result, scope, context);
    }

    private static void WalkStatement(BoundStmt statement, HashSet<string> scope, Context context)
    {
        switch (statement)
        {
            case BoundLet let:
                Walk(let.Value, scope, context);
                scope.Add(let.Name);
                break;
            case BoundReturn ret:
                Walk(ret.Value, scope, context);
                break;
            case BoundReject reject:
                WalkRejection(reject.Error, scope, context);
                break;
            case BoundEmit emit:
                Walk(emit.Event, scope, context);
                break;
            case BoundExpressionStatement expr:
                Walk(expr.Expression, scope, context);
                break;
            case BoundIf ifs:
                Walk(ifs.Condition, scope, context);
                WalkBlock(ifs.Then, scope, context);
                if (ifs.Else is not null)
                    WalkBlock(ifs.Else, scope, context);
                break;
        }
    }

    private static void Walk(BoundNode node, HashSet<string> scope, Context context)
    {
        if (node is BoundExpr rawExpr)
            node = HirBinder.Unwrap(rawExpr);

        switch (node)
        {
            case BoundCall call:
                WalkCall(call, scope, context);
                break;

            case BoundExpr receiver
                when receiver.WrittenMemberAccess is (var selfObj, var selfMember)
                     && HirBinder.Unwrap(selfObj).WrittenName == "self"
                     && context.SelfMembers is not null && !scope.Contains("self"):
                CheckSelfMember(receiver, selfMember, ReceiverResolution.ReceiverMember.Field, scope, context);
                break;

            case BoundExpr member when member.WrittenMemberAccess is (var obj, _):
                Walk(obj, scope, context);
                break;

            case BoundConstReference:
                break;

            case BoundExpr dotted when dotted.WrittenPath is { Count: > 0 } parts:
                if (!RefuseUnreadableConstant(parts, dotted.Location, scope, context))
                    CheckQualifiedHead(parts, dotted.Location, dotted, scope, context, value: true);
                break;

            case BoundReference reference:
                CheckValueReference(reference, scope, context);
                break;

            case BoundBlock block:
                WalkBlock(block, scope, context);
                break;

            case BoundLambda lambda:
            {
                var lambdaScope = Scope(scope);
                foreach (var parameter in lambda.ParameterNames)
                    lambdaScope.Add(parameter);
                Walk(lambda.Body, lambdaScope, context);
                break;
            }

            case BoundMatch match:
                Walk(match.Subject, scope, context);
                foreach (var arm in match.Arms)
                {
                    var armScope = Scope(scope);
                    AddPayloadBindings(arm.Pattern, armScope);
                    AddRefusedCaseSpellings(arm.Pattern, armScope, context);
                    if (RejectionSites.ValueBinding(match.Handled, arm.Pattern.Syntax) is { } value)
                        armScope.Add(value.Name);
                    if (arm.Guard is not null)
                        Walk(arm.Guard, armScope, context);
                    Walk(arm.Body, armScope, context);
                }
                break;

            case BoundTable table:
                foreach (var input in table.Inputs)
                    Walk(input, scope, context);
                foreach (var row in table.Rows)
                {
                    var rowScope = Scope(scope);
                    foreach (var pattern in row.Patterns)
                    {
                        AddPayloadBindings(pattern, rowScope);
                        AddRefusedCaseSpellings(pattern, rowScope, context);
                    }
                    Walk(row.Result, rowScope, context);
                }
                break;

            case BoundConditional conditional:
                Walk(conditional.Condition, scope, context);
                Walk(conditional.Then, scope, context);
                Walk(conditional.Else, scope, context);
                break;
            case BoundBinary bin:
                Walk(bin.Left, scope, context);
                Walk(bin.Right, scope, context);
                break;
            case BoundUnary un:
                Walk(un.Operand, scope, context);
                break;
            case BoundIndex index:
                Walk(index.Collection, scope, context);
                Walk(index.Index, scope, context);
                break;
            case BoundWith with:
                Walk(with.Base, scope, context);
                foreach (var update in with.Updates)
                    Walk(update, scope, context);
                break;
            case BoundFieldInit fieldInit:
                if (fieldInit.Key is not null)
                    Walk(fieldInit.Key, scope, context);
                Walk(fieldInit.Value, scope, context);
                break;
            case BoundIndexedFieldUpdate indexed:
                foreach (var segment in indexed.Segments)
                    if (segment.Index is not null)
                        Walk(segment.Index, scope, context);
                Walk(indexed.Value, scope, context);
                break;
            case BoundRecord construct:
                if (construct.Written.Head.IndexOf('.') > 0
                    && !construct.Written.Head.StartsWith("global::", StringComparison.Ordinal))
                    CheckQualifiedHead(
                        construct.Written.Head.Split('.'), construct.Location, construct.Written,
                        scope, context, value: true, construct: true);
                foreach (var field in construct.Fields)
                    Walk(field, scope, context);
                break;
            case BoundMap map:
                foreach (var entry in map.Entries)
                    Walk(entry, scope, context);
                break;
            case BoundList list:
                foreach (var element in list.Elements)
                    Walk(element, scope, context);
                break;
            case BoundSome some:
                Walk(some.Value, scope, context);
                break;
            case BoundRounded rounded:
                Walk(rounded.Operand, scope, context);
                break;

            case BoundStmt stmt:
                WalkStatement(stmt, stmt is BoundLet ? Scope(scope) : scope, context);
                break;
        }
    }

    private static void WalkCall(BoundCall call, HashSet<string> scope, Context context)
    {
        var callee = HirBinder.Unwrap(call.Callee);
        if (callee.WrittenName is { } targetName)
        {
            CheckCallTarget(callee, targetName, scope, context);
        }
        else if (callee.WrittenMemberAccess is (var selfObj, var selfMember)
                 && HirBinder.Unwrap(selfObj).WrittenName == "self"
                 && context.SelfMembers is not null && !scope.Contains("self"))
        {
            CheckSelfMember(callee, selfMember, ReceiverResolution.ReceiverMember.Function, scope, context);
            foreach (var argument in call.Arguments)
                Walk(argument, scope, context);
            return;
        }
        else if (callee.WrittenMemberAccess is (var receiverObj, var memberName))
        {
            CheckMemberCall(
                memberName, callee.Location, MemberLocation(callee), context, call,
                onString: HirBinder.Unwrap(receiverObj).WrittenName == "string");
            Walk(receiverObj, scope, context);
        }
        else
        {
            Walk(callee, scope, context);
        }

        foreach (var argument in call.Arguments)
            Walk(argument, scope, context);
    }

    private static void CheckSelfMember(
        BoundExpr receiver,
        string name,
        ReceiverResolution.ReceiverMember required,
        HashSet<string> scope,
        Context context)
    {
        var members = context.SelfMembers!;
        members.TryGetValue(name, out var resolved);
        if (resolved.HasFlag(required))
        {
            if (required == ReceiverResolution.ReceiverMember.Function)
                context.Diagnostics.Add(DeclaredCallSpelling.OnSelf(name, MemberLocation(receiver)));
            return;
        }

        var host = context.SelfHostName;
        string message;
        if (context.WithheldSelfMembers.Contains(name))
        {
            message = $"'{name}' is a member of '{host}', but this transition declares "
                + $"'{name}' of its own, and the receiver cannot reach the member while "
                + "the name is taken";
        }
        else if (resolved != ReceiverResolution.ReceiverMember.None)
        {
            message = required == ReceiverResolution.ReceiverMember.Function
                ? $"'{name}' is a field of '{host}', not a function"
                : $"'{name}' is a function of '{host}', not a value; call it";
        }
        else if (scope.Contains(name))
        {
            message = $"'{name}' is in scope here, but it is not a member of '{host}'; "
                + $"write '{name}' without the receiver";
        }
        else if (context.IsFunction(name))
        {
            message = $"'{name}' is a function, but the receiver does not reach it: '{name}' "
                + $"on a '{host}' is not a call its emitted form accepts";
        }
        else
        {
            var suggestion = Suggestions.ClosestKeyword(name, [.. members.Keys]);
            message = suggestion is null
                ? $"'{name}' is not a member of '{host}'"
                : $"'{name}' is not a member of '{host}'; did you mean '{suggestion}'?";
        }

        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            message,
            DiagnosticSeverity.Error,
            receiver.Location));
    }

    internal static Diagnostic SuggestedRowBlank(SourceLocation location) => new(
        DiagnosticCodes.UndefinedSymbol,
        $"'{TrulicIdentifier.RowBlank}' is the blank of a suggested row: state the value this row expects",
        DiagnosticSeverity.Error, location)
    {
        Label = "the expected value is yours to state",
        Help = "write what the function should give for these inputs, or `rejects` and the error it should reject with; "
            + "`trulic compile fix` never reads it from the code",
    };

    private static void CheckValueReference(BoundReference reference, HashSet<string> scope, Context context)
    {
        var name = reference.Name;
        if (string.Equals(name, TrulicIdentifier.RowBlank, StringComparison.Ordinal))
        {
            context.Diagnostics.Add(SuggestedRowBlank(reference.Location));
            return;
        }
        if (name == "_" || scope.Contains(name))
            return;
        if (context.IsFunction(name) || context.VariantNames.Contains(name) || context.IsTypeName(name))
            return;
        if (RefuseOmittedClaimParameter(name, reference.Location, context))
            return;
        if (RefusePrivate(name, reference.Location, context))
            return;

        if (name == "null")
        {
            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.UndefinedSymbol,
                "Value 'null' is not defined. Use `Option<T>` and `None` for an absent value.",
                DiagnosticSeverity.Error, reference.Location) { Length = name.Length });
            return;
        }

        var candidates = new List<string>(scope);
        candidates.AddRange(context.FunctionNames);
        var suggestion = Suggestions.ClosestKeyword(name, candidates);
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            suggestion is null
                ? $"Value '{name}' is not defined"
                : $"Value '{name}' is not defined; did you mean '{suggestion}'?",
            DiagnosticSeverity.Error,
            reference.Location));
    }

    private static void CheckQualifiedHeadsUnder(BoundNode node, HashSet<string> scope, Context context)
    {
        if (node is BoundConversion or BoundLanding or BoundPresentRead)
        {
            foreach (var child in HirWalk.Children(node))
                CheckQualifiedHeadsUnder(child, scope, context);
            return;
        }
        if (node is not BoundValuePattern && node.WrittenPath is { Count: > 0 } parts)
            CheckQualifiedHead(parts, node.Location, node, scope, context, value: false);
        if (node is BoundMemberAccess && node.WrittenPath is not null)
            return;
        foreach (var child in HirWalk.Children(node))
            CheckQualifiedHeadsUnder(child, scope, context);
    }

    /// <summary>Refuses a module-qualified path to a constant that the module declares but that this module cannot
    /// read: the import's list leaves it out, or the constant is private. A constant this module can read binds as one
    /// and does not reach here.</summary>
    private static bool RefuseUnreadableConstant(
        IReadOnlyList<string> parts, SourceLocation location, HashSet<string> scope, Context context)
    {
        if (parts.Count < 2 || scope.Contains(parts[0]) || context.Analysis?.Facts.PathConstantRootOf(location) is not null)
            return false;
        var qualifier = string.Join(".", parts.Take(parts.Count - 1));
        var member = parts[parts.Count - 1];
        var path = string.Equals(qualifier, context.Hir.Name, StringComparison.Ordinal)
            ? null
            : context.Hir.Imports.FirstOrDefault(import => import.Qualifiers.Contains(qualifier, StringComparer.Ordinal))?.Module;
        if (path is null || !context.ModuleLookup.TryGetValue(path, out var target)
            || VariantDomains.TryModuleSyntax(target) is not { } syntax
            || !syntax.Declarations.Any(declaration => declaration is ConstDeclarationSyntax && declaration.Name == member))
            return false;
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            $"'{string.Join(".", parts)}' names no constant: '{qualifier}' is a module qualifier, and the module it "
                + $"names declares no constant '{member}' this module can see, or the import's list does not name it.",
            DiagnosticSeverity.Error,
            location));
        return true;
    }

    private static void CheckQualifiedHead(
        IReadOnlyList<string> parts, SourceLocation location, BoundNode typed, HashSet<string> scope,
        Context context, bool value, bool construct = false)
    {
        var head = parts[0];
        if (scope.Contains(head))
            return;
        if (RefuseReplacedModuleName(parts, location, context.Analysis, context.Diagnostics))
            return;
        // A private declaration's name keeps its own refusal (TRULIC2176).
        if (value && context.Symbols.PrivateDeclarationSpelled(head) is null
            && RefuseHiddenBaseCase(parts, location, typed, context, construct))
            return;
        if (context.IsDefinedHead(head))
            return;
        if (RefuseOmittedClaimParameter(head, location, context))
            return;
        if (RefusePrivate(head, location, context))
            return;
        var path = string.Join(".", parts);
        if (ImportSuggestions.Undefined(
                DiagnosticCodes.UndefinedSymbol, $"Qualified name '{path}'", head, ImportSuggestions.NameKind.Type,
                context.Module, context.ModuleLookup.Values, location) is { } unimported)
        {
            context.Diagnostics.Add(unimported);
            return;
        }

        var candidates = new List<string>(scope);
        candidates.AddRange(context.QualifiedHeads);
        candidates.AddRange(context.FunctionNames);
        candidates.AddRange(context.VariantNames);
        candidates.AddRange(context.Symbols.TypeNameCandidates(includeErrorTypes: true));
        var suggestion = Suggestions.ClosestKeyword(head, candidates);
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            suggestion is null
                ? $"Qualified name '{path}' is not defined: '{head}' names no binding, "
                  + "field, type, function, variant, or import"
                : $"Qualified name '{path}' is not defined: '{head}' names no binding, "
                  + $"field, type, function, variant, or import; did you mean '{suggestion}'?",
            DiagnosticSeverity.Error,
            location));
    }

    private static bool RefuseHiddenBaseCase(
        IReadOnlyList<string> parts, SourceLocation location, BoundNode typed, Context context, bool construct)
    {
        var head = parts[0];
        if (!(parts.Count == 2 || parts.Count == 3 && parts[1] == "Variants")
            || context.IsTypeName(head)
            || context.IsFunction(head)
            || context.VariantNames.Contains(head)
            || context.ModuleHeads.Contains(head))
            return false;
        var hidden = context.HiddenBaseHeads.TryGetValue(head, out var aliases);
        var variantOwner = BoundModule.SymbolOf(typed) is BoundVariantSymbol boundVariant
            ? boundVariant.Owner
            : (context.Analysis?.Facts.SymbolOf(typed.Syntax) as Symbol.Variant)?.Owner;
        if (!hidden && !construct && variantOwner is null)
            return false;
        aliases ??= [];
        var bound = variantOwner is not null
            ? context.Analysis!.ResolveBaseType(variantOwner)?.Base.Identity as BoundTypeIdentity.Declared
            : null;
        var caseName = parts[parts.Count - 1];
        var renaming = bound is not null
            ? aliases.Where(alias => string.Equals(bound.Name, head, StringComparison.Ordinal)
                                     && string.Equals(alias.Module, bound.ModuleName, StringComparison.Ordinal)).ToList()
            : aliases.Select(alias => alias.Module).Distinct().Count() == 1
              && VariantDomains.DomainThroughAliases(
                  aliases[0].Alias, context.Symbols, context.ModuleLookup, context.Hir.Name, out _)
                  ?.Declares(caseName) == true
                ? aliases
                : [];
        var path = string.Join(".", parts);
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            renaming.FirstOrDefault() is ({ } alias, var module)
                ? $"Qualified name '{path}' is not defined: '{head}' is not visible here; it is the union the "
                  + $"imported alias '{alias}' renames. Write '{alias}.{caseName}', or import '{head}' from '{module}'"
                : $"Qualified name '{path}' is not defined: '{head}' names no binding, field, type, function, "
                  + "variant, or import visible here",
            DiagnosticSeverity.Error,
            location));
        return true;
    }

    /// <summary>Refuses a head that an import alias replaces (<see cref="QualifierRefusals"/>).</summary>
    private static bool RefuseReplacedModuleName(
        IReadOnlyList<string> parts, SourceLocation location, ModuleAnalysis? analysis, List<Diagnostic> diagnostics)
    {
        if (analysis?.AliasesReplacing(parts) is not { Count: > 0 })
            return false;
        if (!diagnostics.Any(d => d.Code == DiagnosticCodes.UndefinedSymbol && d.Location == location)
            && QualifierRefusals.Of(analysis, parts, location, DiagnosticCodes.UndefinedSymbol) is { } refusal)
            diagnostics.Add(refusal);
        return true;
    }

    private static bool RefusePrivate(string name, SourceLocation at, Context context)
    {
        if (context.Symbols.PrivateDeclarationSpelled(name) is not { } hidden)
            return false;
        context.Diagnostics.Add(SymbolTable.PrivateReference(hidden, at));
        return true;
    }

    private static void CheckCallTarget(BoundExpr target, string targetName, HashSet<string> scope, Context context)
    {
        if (scope.Contains(targetName)
            || context.IsFunction(targetName)
            || context.VariantNames.Contains(targetName)
            || target is BoundVariantReference
            || BoundModule.SymbolOf(target) is BoundVariantSymbol
            || context.IsTypeName(targetName))
            return;
        if (RefuseOmittedClaimParameter(targetName, target.Location, context))
            return;

        if (ForeignTypeSpellings.IsForeign(targetName))
        {
            context.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ForeignTypeSpelling,
                ForeignTypeSpellings.Message(targetName),
                DiagnosticSeverity.Error,
                target.Location));
            return;
        }
        if (RefusePrivate(targetName, target.Location, context))
            return;
        if ((ImportSuggestions.Undefined(
                    DiagnosticCodes.UndefinedSymbol, $"Function '{targetName}'", targetName,
                    ImportSuggestions.NameKind.Function, context.Module, context.ModuleLookup.Values, target.Location)
                ?? ImportSuggestions.Undefined(
                    DiagnosticCodes.UndefinedSymbol, $"Type '{targetName}'", targetName,
                    ImportSuggestions.NameKind.Type, context.Module, context.ModuleLookup.Values, target.Location))
            is { } unimported)
        {
            context.Diagnostics.Add(unimported);
            return;
        }

        var candidates = new List<string>(context.FunctionNames);
        candidates.AddRange(context.VariantNames);
        var suggestion = Suggestions.ClosestKeyword(targetName, candidates);
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            suggestion is null
                ? $"Function '{targetName}' is not defined"
                : $"Function '{targetName}' is not defined; did you mean '{suggestion}'?",
            DiagnosticSeverity.Error,
            target.Location));
    }

    private static bool RefuseOmittedClaimParameter(
        string name, SourceLocation location, Context context)
    {
        if (!context.OmittedClaimParameters.Contains(name) || context.Claim is not { } claim)
            return false;
        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ForallParameterNotBound,
            $"Parameter '{name}' is not bound by forall claim '{claim.Name}'",
            DiagnosticSeverity.Error,
            location)
        {
            Label = "the claim does not bind this parameter",
            Help = $"add '{name}' to the `forall` list, or run `trulic compile fix`",
            MissingForallBinding = new MissingForallBinding(claim.Name, name, claim.Location),
        });
        return true;
    }

    private static void CheckMemberCall(
        string memberName, SourceLocation location, SourceLocation nameAt, Context context,
        BoundCall call, bool onString = false)
    {
        var callArguments = call.Arguments;
        var arguments = callArguments.Length > 0;
        if (IntrinsicMemberCalls.IsReserved(memberName) || context.IsFunction(memberName))
            return;
        if (RefusePrivate(memberName, location, context))
            return;
        if (MemberSpellings.CollectionReplacement(memberName) is not null
            && MemberSurfaceAnalyzer.RetiredCollectionMember(call, context.Hir.ScopeAt(call), context.Hir) is not null)
            return;
        if (MemberSpellings.CurrentOf(memberName) is not null)
        {
            context.Diagnostics.Add(MemberSpellings.OldSpelling(memberName, nameAt));
            return;
        }
        if (TemporalMembers.All.Any(row => row.Arity == 0 && row.Name == memberName))
        {
            context.Diagnostics.Add(MemberSpellings.CallSpelling(memberName, nameAt, arguments: arguments));
            return;
        }

        string? suggestion;
        var host = IntrinsicCallPolicy.IntrinsicCallPolicyFunctions.HostSpelling(
            memberName, ComparisonOf(callArguments), callArguments.Length, onString);
        if (host is IntrinsicCallPolicy.HostSpellingLookup.Variants.Found synonym)
        {
            suggestion = synonym.Member;
        }
        else if (host is IntrinsicCallPolicy.HostSpellingLookup.Variants.NoTrulicMember)
        {
            suggestion = null;
        }
        else
        {
            var candidates = new List<string>(IntrinsicMemberCalls.All);
            candidates.AddRange(context.FunctionNames);
            suggestion = Suggestions.ClosestKeyword(memberName, candidates);
        }

        context.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.UndefinedSymbol,
            suggestion is null
                ? $"Member call '{memberName}' is not a Trulic intrinsic or a known function"
                : $"Member call '{memberName}' is not a Trulic intrinsic or a known function; did you mean '{suggestion}'?",
            DiagnosticSeverity.Error,
            location));
    }

    private static void AddPayloadBindings(BoundPattern pattern, HashSet<string> scope)
    {
        foreach (var bound in pattern.Binders)
            scope.Add(bound.Name);
    }

    private static void AddRefusedCaseSpellings(BoundPattern pattern, HashSet<string> scope, Context context)
    {
        switch (pattern)
        {
            case BoundVariantPattern { Head: null, Payload.IsEmpty: true } variant
                when variant.WrittenName is { } name && name != "_"
                     && name.Length > 0 && char.IsUpper(name[0])
                     && !context.VariantNames.Contains(name)
                     && !context.IsFunction(name)
                     && !context.IsTypeName(name):
                scope.Add(name);
                break;
            case BoundEnumPattern @enum
                when @enum.WrittenName is { } name && name != "_"
                     && name.Length > 0 && char.IsUpper(name[0])
                     && !context.VariantNames.Contains(name)
                     && !context.IsFunction(name)
                     && !context.IsTypeName(name):
                scope.Add(name);
                break;
            case BoundAsPattern binding:
                AddRefusedCaseSpellings(binding.Inner, scope, context);
                break;
            case BoundSomePattern some:
                AddRefusedCaseSpellings(some.Value, scope, context);
                break;
            case BoundVariantPattern variant:
                foreach (var argument in variant.Payload)
                    AddRefusedCaseSpellings(argument, scope, context);
                break;
            case BoundRecordPattern record:
                foreach (var field in record.Fields)
                    AddRefusedCaseSpellings(field.Pattern, scope, context);
                break;
        }
    }
}
