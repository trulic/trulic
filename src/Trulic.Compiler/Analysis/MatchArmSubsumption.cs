using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class MatchArmSubsumption
{
    private static readonly ConditionalWeakTable<MatchExpressionSyntax, StrongBox<int>> ClosingIndices = new();
    private static readonly ConditionalWeakTable<MatchExpressionSyntax,
        ConditionalWeakTable<ModuleAnalysis, StrongBox<int>>> TypedClosingIndices = new();
    private static readonly ConditionalWeakTable<MatchExpressionSyntax,
        ConditionalWeakTable<ModuleAnalysis,
            System.Collections.ObjectModel.ReadOnlyCollection<(MatchArmSyntax Arm, int Index)>>> TypedLiveArmRows = new();
    private static readonly ConditionalWeakTable<MatchExpressionSyntax, StrongBox<int>> ValueClosingIndices = new();
    private static readonly ConditionalWeakTable<MatchExpressionSyntax,
        ConditionalWeakTable<ModuleAnalysis, StrongBox<int>>> TypedValueClosingIndices = new();
    private static readonly ConditionalWeakTable<MatchExpressionSyntax, ReadOnlyIndexSet> RedundantNumericIndices = new();
    private static readonly ConditionalWeakTable<MatchExpressionSyntax,
        ConditionalWeakTable<ModuleAnalysis, ReadOnlyIndexSet>> TypedRedundantNumericIndices = new();
    private static readonly ConditionalWeakTable<MatchExpressionSyntax, ParsedNumericArms> ParsedNumericRows = new();
    private static readonly ConditionalWeakTable<MatchExpressionSyntax,
        ConditionalWeakTable<ModuleAnalysis, MatchDecision>> Decisions = new();
    private static readonly ConditionalWeakTable<MatchExpressionSyntax, IReadOnlyList<(MatchArmSyntax Arm, int Index)>> LiveArmRows = new();
    private static readonly ConditionalWeakTable<TableExpressionSyntax, StrongBox<int>> TableClosingIndices = new();
    private static readonly ConditionalWeakTable<TableExpressionSyntax,
        ConditionalWeakTable<ModuleAnalysis, StrongBox<int>>> TypedTableClosingIndices = new();
    private static readonly AsyncLocal<CoverageWork?> Work = new();

    internal sealed class CoverageWork
    {
        private int _computations;
        private long _rows;

        public int Computations => Volatile.Read(ref _computations);
        public long RowsVisited => Interlocked.Read(ref _rows);
        internal void Computed(int rows)
        {
            Interlocked.Increment(ref _computations);
            Interlocked.Add(ref _rows, rows);
        }
        internal void Visited(int rows) => Interlocked.Add(ref _rows, rows);
    }

    internal static CoverageWork CountWork() => Work.Value = new CoverageWork();

    /// <summary>What decides the arms of a <c>match</c>: its rejection handling, whether its subject is a
    /// <c>Boolean</c> or a scalar whose members its arms read, and the domain its subject's base type covers.</summary>
    internal sealed record MatchDecision(
        RejectionHandling? Handled, bool BooleanSubject, bool ScalarSubject, CoverageDomain? Coverage);

    private static readonly MatchDecision Undecided = new(null, false, false, null);

    /// <summary>What the typing of <paramref name="analysis"/> decides about <paramref name="match"/>; undecided without
    /// a typed analysis.</summary>
    internal static MatchDecision DecisionOf(MatchExpressionSyntax match, ModuleAnalysis? analysis) =>
        analysis is not { IsTyping: false }
            ? Undecided
            : Decisions.GetValue(match, static _ => new()).GetValue(analysis, _ => Decide(match, analysis));

    internal static MatchDecision DecisionOf(BoundMatch match, ModuleAnalysis? analysis) =>
        !match.Synthesized && SyntaxView.Of(match.Syntax) is MatchExpressionSyntax written
            ? DecisionOf(written, analysis)
            : Undecided;

    private static MatchDecision Decide(MatchExpressionSyntax match, ModuleAnalysis analysis)
    {
        var handling = analysis.Facts.HandlingOf(match);
        var subject = match.Subject is { } subjectView ? analysis.Facts.TypeOf(subjectView) : null;
        if (handling is not null
            && subject is { Identity: BoundTypeIdentity.BuiltIn { Name: "Result" }, TypeArguments: [var success, _] })
            subject = success;
        return Decide(handling, subject, analysis);
    }

    /// <summary>The decision for a match whose typing settled <paramref name="handling"/> and the value
    /// <paramref name="subject"/> its arms read, as the typing pass decides it before its facts are read.</summary>
    internal static MatchDecision Decide(RejectionHandling? handling, BoundType? subject, ModuleAnalysis analysis)
    {
        var subjectBase = subject is null ? null : analysis.ResolveBaseType(subject)?.Base;
        return new(
            handling,
            subjectBase is { Identity: BoundTypeIdentity.BuiltIn { Name: "Boolean" }, TypeArguments.Count: 0 },
            handling is null && subjectBase is not null && ScalarMemberPatterns.ScalarOf(subjectBase, analysis) is not null,
            handling is null && subjectBase is not null ? TransitionAnalyzer.CoverageDomainOf(subjectBase, analysis) : null);
    }

    public static GuardCoverSubject? GuardCoverSubjectOf(
        MatchExpressionSyntax match, BoundSite site, ModuleAnalysis analysis)
    {
        if (match.Subject is null) return null;
        if (HirReader.After.PeelValueAccess(match.Subject, site.Scope, analysis) is not NameExpressionSyntax { Name: { } subjectName })
            return null;
        if (!site.Scope.TryGetValue(subjectName, out var declaredTypeName)) return null;
        var typeName = analysis.BaseTypeName(declaredTypeName);
        var variants = analysis.EffectiveVariantsOf(typeName);
        if (declaredTypeName != typeName && !analysis.AliasChainReadsAsDeclared(declaredTypeName))
            return null;
        return typeName is "Integer" or "Decimal" or "Rational" || variants is not null
            ? new GuardCoverSubject(
                subjectName,
                declaredTypeName,
                typeName,
                variants,
                analysis.BindTypeName(declaredTypeName) is { } bound
                    ? TransitionAnalyzer.CoverageDomainOf(bound, analysis)
                    : null)
            : null;
    }

    public static IReadOnlyList<string> GuardCoverOtherNames(
        MatchExpressionSyntax match, GuardCoverSubject subject, BoundSite site, ModuleAnalysis analysis)
    {
        var heads = new SortedSet<string>(System.StringComparer.Ordinal);
        foreach (var arm in GuardCoverArms(match, analysis))
        {
            var read = new HashSet<string>(System.StringComparer.Ordinal);
            FreeIdentifiers.CollectHeads(arm.Guard, read);
            read.ExceptWith(HirReader.ArmBoundNames(match, arm));
            heads.UnionWith(read);
        }
        return heads.Where(name => name != subject.Name && site.Scope.ContainsKey(name)).ToList();
    }

    public static IEnumerable<MatchArmSyntax> GuardCoverArms(MatchExpressionSyntax match, ModuleAnalysis analysis) =>
        LiveArms(match, analysis).Select(entry => entry.Arm);

    public static bool GuardCoverOwns(
        MatchExpressionSyntax match, GuardCoverSubject subject, ModuleAnalysis analysis) =>
        GuardCoverArms(match, analysis).Any(arm => arm.Guard is not null)
        || analysis.CollectInheritedChecks(subject.DeclaredTypeName).Count > 0
           && GuardCoverArms(match, analysis).All(arm => arm.Guard is null
               && TryLiteral(UnwrapPattern(arm.Pattern)) is { Kind: LiteralKind.Integer or LiteralKind.Decimal });

    public static string? GuardCoverContextDecline(
        MatchExpressionSyntax match, GuardCoverSubject subject, BoundSite site, string contextName, ModuleAnalysis analysis)
    {
        var names = GuardCoverOtherNames(match, subject, site, analysis).Prepend(subject.Name).ToList();
        if (site.Guards.Any(guard => Mentions(guard, names)))
            return "the site is under a path guard this tier does not encode";
        foreach (var name in names)
        {
            var role = name == subject.Name ? "the subject" : "the guard name";
            if (site.Lets.ContainsKey(name))
                return $"{role} `{name}` is `let`-bound and its defining equality is not encoded";
            if (FreeIdentifiers.ReferencesNameOutside(site.Root, match, name))
                return $"{role} `{name}` is referenced elsewhere in `{contextName}`, "
                    + "so it may be narrowed by control flow this tier cannot see";
        }
        return null;
    }

    private static bool Mentions(PathGuard guard, IReadOnlyList<string> names)
    {
        bool Named(string name) => name == "self" || names.Contains(name, System.StringComparer.Ordinal);
        return FreeIdentifiers.ReferencesAny(guard.Node, Named)
            || FreeIdentifiers.ReferencesAny(guard.CompanionGuard, Named)
            || (guard.SubjectVar is { } subjectVar && Named(subjectVar))
            || (guard.RowPatterns?.Any(row => Named(row.Var) || FreeIdentifiers.ReferencesAny(row.Pattern, Named)) ?? false);
    }

    public static string? GuardCoverFormDecline(
        MatchExpressionSyntax match, GuardCoverSubject subject, BoundSite site, ModuleAnalysis analysis)
    {
        var inScope = new Dictionary<string, GuardSort>(System.StringComparer.Ordinal);
        foreach (var entry in site.Scope)
        {
            inScope[entry.Key] = analysis.BaseTypeName(entry.Value) switch
            {
                "Integer" or "Decimal" or "Rational" => GuardSort.Number,
                "Boolean" => GuardSort.Boolean,
                _ => GuardSort.None,
            };
        }
        var numericSubject = subject.TypeName is "Integer" or "Decimal" or "Rational";
        var union = !numericSubject && subject.Variants is { } variants && !analysis.IsVisibleEnum(subject.TypeName)
            ? variants
            : null;
        foreach (var name in GuardCoverOtherNames(match, subject, site, analysis).Prepend(subject.Name))
        {
            var declared = name == subject.Name ? subject.DeclaredTypeName : site.Scope[name];
            if (analysis.BaseTypeName(declared) != declared && !analysis.AliasChainReadsAsDeclared(declared))
                return $"the alias chain of `{declared}` does not read as declared in this module";
            var value = new Dictionary<string, GuardSort>(System.StringComparer.Ordinal)
            {
                ["value"] = inScope.TryGetValue(name, out var sort) ? sort : GuardSort.None,
            };
            foreach (var clause in analysis.CollectInheritedChecks(declared))
            {
                if (SortOf(clause.Condition, value, analysis) != GuardSort.Boolean)
                    return $"a `check` clause of `{declared}` is not a form this tier states";
            }
        }
        var unionModule = union is null ? null : analysis.DeclaringModuleOfTypeName(subject.TypeName);
        foreach (var arm in GuardCoverArms(match, analysis))
        {
            var bindings = new Dictionary<string, GuardSort>(inScope, System.StringComparer.Ordinal);
            bindings[subject.Name] = numericSubject ? GuardSort.Number : GuardSort.None;
            if (!StatedPattern(arm.Pattern, numericSubject, union, subject.TypeName, unionModule, analysis, bindings))
                return arm.Pattern is null
                    ? "the arm pattern is missing"
                    : $"the arm pattern `{Mutation.AstShape.Excerpt(arm.Pattern.Node)}` is not a form this tier states";
            if (arm.Guard is not null && SortOf(arm.Guard, bindings, analysis) != GuardSort.Boolean)
                return "a guard reads a name or an operator this tier does not state";
        }
        return null;
    }

    private enum GuardSort { None, Number, Boolean }

    private static bool ExactDecimal(string raw) =>
        raw.TrimStart('-', '+').Count(c => c == '.') <= 1
        && raw.TrimStart('-', '+').All(c => c == '.' || c is >= '0' and <= '9')
        && raw.Any(c => c is >= '0' and <= '9');

    private static bool StatedPattern(
        SyntaxView? pattern,
        bool numericSubject,
        IReadOnlyList<EffectiveVariant>? union,
        string unionName,
        string? unionModule,
        ModuleAnalysis analysis,
        Dictionary<string, GuardSort> bindings)
    {
        pattern = UnwrapParens(pattern);
        if (pattern is null) return false;
        if (SyntaxPatternHelpers.IsWildcard(pattern)) return true;
        if (SyntaxPatternHelpers.TopBinderToken(pattern) is { } top)
        {
            if (numericSubject) bindings[top.Value] = GuardSort.Number;
            return true;
        }
        if (TryLiteral(pattern) is var (litKind, litRaw))
            return numericSubject
                   && (litKind is LiteralKind.Integer
                       || litKind is LiteralKind.Decimal && ExactDecimal(litRaw));
        if (union is null) return false;

        IReadOnlyList<SyntaxView> positionalSlots = [];
        IReadOnlyList<FieldAssignmentSyntax> namedSlots = [];
        SyntaxView? head = pattern;
        string? constructTypeName = null;
        switch (pattern)
        {
            case CasePayloadPatternSyntax payload:
                head = payload.Target;
                positionalSlots = payload.Arguments;
                break;
            case CallExpressionSyntax call:
                head = call.Target;
                positionalSlots = call.Arguments;
                break;
            case RecordPatternSyntax { Type.Name: { } recTypeName } rec:
                constructTypeName = recTypeName;
                namedSlots = rec.Fields;
                break;
            case ConstructExpressionSyntax { Type.Name: { } ctorTypeName } ctor:
                constructTypeName = ctorTypeName;
                namedSlots = ctor.Assignments;
                break;
        }

        string? variantName;
        if (WrittenOwners.PatternUnionOwner(pattern, analysis) is null)
        {
            variantName = constructTypeName is not null
                ? (constructTypeName.IndexOf('.') < 0 ? constructTypeName : null)
                : head switch
                {
                    CasePatternSyntax { Parts: [var single] } => single,
                    NamePatternSyntax { Name: { } bare } when bare.IndexOf('.') < 0 => bare,
                    NameExpressionSyntax { Name: { } bare } when bare.IndexOf('.') < 0 => bare,
                    _ => null,
                };
        }
        else if (analysis.PatternQualifierNames(pattern, unionName, unionModule))
        {
            variantName = constructTypeName is not null
                ? LastDotSegment(constructTypeName)
                : head switch
                {
                    CasePatternSyntax { Parts: { Count: > 0 } parts } => parts[parts.Count - 1],
                    QualifiedNameExpressionSyntax { Parts: { Count: > 0 } parts } => parts[parts.Count - 1],
                    NamePatternSyntax { Name: { } name } => LastDotSegment(name),
                    NameExpressionSyntax { Name: { } name } => LastDotSegment(name),
                    _ => null,
                };
        }
        else
        {
            variantName = null;
        }

        var variant = union.FirstOrDefault(v => v.Name == variantName);
        var slotCount = positionalSlots.Count > 0 ? positionalSlots.Count : namedSlots.Count;
        if (variant is null || slotCount > variant.PayloadFields.Count) return false;

        if (namedSlots.Count > 0)
        {
            for (var i = 0; i < namedSlots.Count; i++)
            {
                var named = namedSlots[i];
                if (named.Path.Count != 1 || named.Key is not null || named.Value is null)
                    return false;
                if (!BindVariantSlot(variant, unionName, named.Path[0], named.Value, analysis, bindings))
                    return false;
            }
        }
        else
        {
            for (var i = 0; i < positionalSlots.Count; i++)
            {
                if (!BindVariantSlot(variant, unionName, variant.PayloadFields[i], positionalSlots[i], analysis, bindings))
                    return false;
            }
        }
        return true;
    }

    private static bool BindVariantSlot(
        EffectiveVariant variant,
        string unionName,
        string field,
        SyntaxView slot,
        ModuleAnalysis analysis,
        Dictionary<string, GuardSort> bindings)
    {
        var inner = UnwrapParens(slot);
        if (inner is null) return false;
        if (SyntaxPatternHelpers.IsWildcard(inner)) return true;
        var binderName = inner switch
        {
            NamePatternSyntax { Name: { } name } => name,
            NameExpressionSyntax { Name: { } name } => name,
            _ => null,
        };
        if (binderName is null) return false;
        var declared = analysis.VariantNamedFieldTypeName(unionName, variant.Name, field);
        var sort = declared switch
        {
            "Integer" or "Decimal" or "Rational" => GuardSort.Number,
            "Boolean" => GuardSort.Boolean,
            _ => GuardSort.None,
        };
        if (sort == GuardSort.None) return false;
        bindings[binderName] = sort;
        return true;
    }

    private static GuardSort SortOf(SyntaxView? node, IReadOnlyDictionary<string, GuardSort> names, ModuleAnalysis analysis) =>
        UnwrapParens(node) switch
        {
            LiteralExpressionSyntax { LiteralKind: LiteralKind.Boolean } => GuardSort.Boolean,
            LiteralExpressionSyntax { LiteralKind: LiteralKind.Integer } => GuardSort.Number,
            LiteralExpressionSyntax { LiteralKind: LiteralKind.Decimal, RawValue: { } raw } =>
                ExactDecimal(raw) ? GuardSort.Number : GuardSort.None,
            NameExpressionSyntax { Name: { } name } => names.TryGetValue(name, out var sort) ? sort : GuardSort.None,
            UnaryExpressionSyntax { Operator: "!", Operand: { } operand } =>
                SortOf(operand, names, analysis) == GuardSort.Boolean ? GuardSort.Boolean : GuardSort.None,
            UnaryExpressionSyntax { Operator: "-", Operand: LiteralExpressionSyntax operand } =>
                SortOf(operand, names, analysis),
            BinaryExpressionSyntax { Operator: "&&" or "||", Left: { } left, Right: { } right } =>
                SortOf(left, names, analysis) == GuardSort.Boolean && SortOf(right, names, analysis) == GuardSort.Boolean
                    ? GuardSort.Boolean : GuardSort.None,
            BinaryExpressionSyntax { Operator: "+" or "-" or "*", Left: { } left, Right: { } right } arithmetic
                when HirReader.BuiltInBaseName(analysis.Facts.RecordedTypeOf(arithmetic), analysis) == "Rational"
                    && SortOf(left, names, analysis) == GuardSort.Number
                    && SortOf(right, names, analysis) == GuardSort.Number => GuardSort.Number,
            BinaryExpressionSyntax { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=", Left: { } left, Right: { } right } =>
                SortOf(left, names, analysis) == GuardSort.Number && SortOf(right, names, analysis) == GuardSort.Number
                    ? GuardSort.Boolean : GuardSort.None,
            _ => GuardSort.None,
        };

    public static IReadOnlyList<(MatchArmSyntax Arm, int Index)> LiveArms(MatchExpressionSyntax match) =>
        LiveArmRows.GetValue(match, static current =>
            LiveArmsUnder(current, Undecided, analysis: null, typed: null));

    public static IReadOnlyList<(MatchArmSyntax Arm, int Index)> LiveArms(
        MatchExpressionSyntax match, ModuleAnalysis analysis) =>
        analysis.IsTyping
            ? LiveArms(match)
            : TypedLiveArmRows.GetValue(match, static _ => new())
                .GetValue(analysis, _ => LiveArmsUnder(match, DecisionOf(match, analysis), analysis, typed: null));

    internal static IReadOnlyList<(MatchArmSyntax Arm, int Index)> LiveArmsDuringTyping(
        MatchExpressionSyntax match, MatchDecision decided, BoundFacts typed) =>
        LiveArmsUnder(match, decided, analysis: null, ReadsAScalarMeaning(match, typed) ? typed : null);

    private static bool ReadsAScalarMeaning(MatchExpressionSyntax match, BoundFacts typed)
    {
        static bool Holds(SyntaxView? node, BoundFacts typed) =>
            node is not null
            && (typed.ScalarPatternOf(node) is not null || SyntaxWalk.Children(node).Any(child => Holds(child, typed)));
        return match.Arms.Any(arm => Holds(arm.Pattern, typed));
    }

    public static IReadOnlyList<(MatchArmSyntax Arm, int Index)> LiveArms(
        MatchExpressionSyntax match, bool subjectIsBoolean, ModuleAnalysis? analysis)
    {
        if (match is null) throw new System.ArgumentNullException(nameof(match));
        var decided = DecisionOf(match, analysis);
        var effective = subjectIsBoolean || decided.BooleanSubject;
        return effective == decided.BooleanSubject
            ? analysis is null ? LiveArms(match) : LiveArms(match, analysis)
            : LiveArmsUnder(match, decided with { BooleanSubject = effective }, analysis, typed: null);
    }

    private static System.Collections.ObjectModel.ReadOnlyCollection<(MatchArmSyntax Arm, int Index)> LiveArmsUnder(
        MatchExpressionSyntax match,
        MatchDecision decided,
        ModuleAnalysis? analysis,
        BoundFacts? typed)
    {
        Work.Value?.Computed(match.Arms.Count);
        var live = new List<(MatchArmSyntax Arm, int Index)>();
        var cached = typed is null && decided == DecisionOf(match, analysis);
        var closingIndex = cached
            ? ClosingArmIndexFor(match, analysis)
            : ComputeClosingArmIndex(match, decided, typed is null ? analysis : null, typed);
        var handling = decided.Handled;
        var valueClosingIndex = cached ? ValueClosingArmIndex(match, analysis) : ComputeValueClosingArmIndex(match, decided);
        var redundantNumeric = cached
            ? RedundantNumericArmIndices(match, analysis)
            : ComputeRedundantNumericArmIndices(match, decided, typed is null ? analysis : null);
        var coveredVariants = new HashSet<string>(System.StringComparer.Ordinal);
        for (int i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];
            if (redundantNumeric.Contains(i))
                continue;
            if (closingIndex >= 0 && i > closingIndex)
                continue;

            if (handling is not null && RejectionSites.IsValueArm(handling, arm.Pattern, analysis))
            {
                if (valueClosingIndex >= 0 && i > valueClosingIndex)
                    continue;
                live.Add((arm, i));
                continue;
            }

            var variant = handling is null ? VariantName(arm.Pattern) : RejectionSites.KindKey(handling, arm.Pattern);
            if (variant is not null && coveredVariants.Contains(variant))
                continue;

            live.Add((arm, i));

            if (FullyCoveredVariant(arm) is not null && variant is not null)
                coveredVariants.Add(variant);
        }
        return live.AsReadOnly();
    }

    internal static StrongBox<int> ClosingArmIndexResult(MatchExpressionSyntax match) =>
        ClosingIndices.GetValue(match, static current =>
            new StrongBox<int>(ComputeClosingArmIndex(current, Undecided, analysis: null, typed: null)));

    public static int ClosingArmIndex(MatchExpressionSyntax match) => ClosingArmIndexResult(match).Value;

    public static int ClosingArmIndexFor(MatchExpressionSyntax match, ModuleAnalysis? analysis) =>
        analysis is not { IsTyping: false }
        ? ClosingArmIndex(match)
        : TypedClosingIndices.GetValue(match, static _ => new())
            .GetValue(analysis, _ => new StrongBox<int>(
                ComputeClosingArmIndex(match, DecisionOf(match, analysis), analysis, typed: null))).Value;

    public static int ClosingRowIndex(TableExpressionSyntax table, ModuleAnalysis? analysis)
    {
        if (table is null) throw new System.ArgumentNullException(nameof(table));
        return analysis is null
            ? TableClosingIndices.GetValue(table, static current =>
                new StrongBox<int>(ComputeClosingRowIndex(current, analysis: null))).Value
            : TypedTableClosingIndices.GetValue(table, static _ => new())
                .GetValue(analysis, _ => new StrongBox<int>(ComputeClosingRowIndex(table, analysis))).Value;
    }

    public static IReadOnlyList<(TableRowSyntax Row, int Index)> LiveRows(TableExpressionSyntax table, ModuleAnalysis? analysis)
    {
        var closing = ClosingRowIndex(table, analysis);
        var live = new List<(TableRowSyntax Row, int Index)>();
        for (var i = 0; i < table.Rows.Count && (closing < 0 || i <= closing); i++)
            live.Add((table.Rows[i], i));
        return live.AsReadOnly();
    }

    public static bool RowMatchesEveryValue(TableExpressionSyntax table, int index, ModuleAnalysis? analysis)
    {
        var domains = TableColumnDomains(table, analysis);
        var row = table.Rows[index];
        return row.Patterns.Count == domains.Count
            && row.Patterns.Select((pattern, i) => IsWildcardColumn(domains[i], PatternCell.Of(pattern), analysis)).All(wildcard => wildcard);
    }

    // A verification check can use the effective cases without changing which rows the emitter lowers.
    public static bool CoversResolvedInputs(TableExpressionSyntax table, ModuleAnalysis analysis, ReadOnlyIndexSet? without = null) =>
        ClosingRowIndexOver(table, TableColumnDomains(table, analysis, includeCases: true), analysis, typed: null, without) >= 0;

    private static List<CoverageDomain> TableColumnDomains(
        TableExpressionSyntax table, ModuleAnalysis? analysis, bool includeCases = false) =>
        table.InputVars.Select(input =>
        {
            var domain = analysis is { IsTyping: false } && analysis.Facts.TypeOf(input) is { } type
                ? TransitionAnalyzer.CoverageDomainOf(type, analysis)
                : CoverageDomain.Open;
            return includeCases ? domain : ColumnDomain(domain);
        }).ToList();

    private static CoverageDomain ColumnDomain(CoverageDomain? domain) =>
        domain is { Kind: not CoverageKind.Union } closable ? closable : CoverageDomain.Open;

    internal static IReadOnlyList<(TableRowSyntax Row, int Index)> LiveRowsDuringTyping(
        TableExpressionSyntax table, IReadOnlyList<BoundType?> columns, ModuleAnalysis analysis, BoundFacts typed)
    {
        var domains = table.InputVars
            .Select((_, i) => ColumnDomain(i < columns.Count && columns[i] is { } type
                ? TransitionAnalyzer.CoverageDomainOf(type, analysis)
                : null))
            .ToList();
        var closing = ClosingRowIndexOver(table, domains, analysis: null, typed);
        var live = new List<(TableRowSyntax Row, int Index)>();
        for (var i = 0; i < table.Rows.Count && (closing < 0 || i <= closing); i++)
            live.Add((table.Rows[i], i));
        return live;
    }

    private static int ComputeClosingRowIndex(TableExpressionSyntax table, ModuleAnalysis? analysis) =>
        ClosingRowIndexOver(table, TableColumnDomains(table, analysis), analysis, typed: null);

    private static int ClosingRowIndexOver(
        TableExpressionSyntax table, List<CoverageDomain> domains, ModuleAnalysis? analysis, BoundFacts? typed,
        ReadOnlyIndexSet? without = null)
    {
        Work.Value?.Computed(table.Rows.Count);
        var rows = new List<(IReadOnlyList<PatternCell> Patterns, int Index)>();
        for (var i = 0; i < table.Rows.Count; i++)
            if (table.Rows[i].Patterns.Count == domains.Count && without?.Contains(i) != true)
                rows.Add(([.. table.Rows[i].Patterns.Select(PatternCell.Of)], i));
        bool CoversPrefix(int count) =>
            CoversColumns(domains, rows.Take(count).Select(row => row.Patterns).ToList(), analysis, typed);
        if (rows.Count == 0 || !CoversPrefix(rows.Count))
            return -1;
        var low = 1;
        var high = rows.Count;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (CoversPrefix(middle))
                high = middle;
            else
                low = middle + 1;
        }
        return rows[low - 1].Index;
    }

    public static ReadOnlyIndexSet RedundantNumericArmIndices(MatchExpressionSyntax match) =>
        RedundantNumericIndices.GetValue(match, static current => ComputeRedundantNumericArmIndices(current, Undecided, analysis: null));

    public static ReadOnlyIndexSet RedundantNumericArmIndices(MatchExpressionSyntax match, ModuleAnalysis? analysis) =>
        analysis is not { IsTyping: false }
            ? RedundantNumericArmIndices(match)
            : TypedRedundantNumericIndices.GetValue(match, static _ => new())
                .GetValue(analysis, _ => ComputeRedundantNumericArmIndices(match, DecisionOf(match, analysis), analysis));

    private static ReadOnlyIndexSet ComputeRedundantNumericArmIndices(
        MatchExpressionSyntax current, MatchDecision decided, ModuleAnalysis? analysis)
    {
        Work.Value?.Computed(current.Arms.Count);
        if (ParsedNumericArmsOf(current, decided, analysis) is not { } parsed)
            return new ReadOnlyIndexSet([]);
        var ranges = new List<NumericCell>();
        var redundant = new HashSet<int>();
        var exactLiterals = new HashSet<decimal>();
        for (var i = 0; i < current.Arms.Count; i++)
        {
            var arm = current.Arms[i];
            if (parsed.Ranges[i] is not { } range)
                continue;
            var exactLiteral = NumericLiteralConstant(arm.Pattern);
            if (exactLiteral is { } duplicate && exactLiterals.Contains(duplicate))
                continue;
            var containing = FindContainingNumericRange(ranges, range);
            if (containing >= 0 && !IsExactNumericDuplicate(ranges[containing], range))
                redundant.Add(i);
            else if (arm.Guard is null)
            {
                if (exactLiteral is { } literal)
                    exactLiterals.Add(literal);
                AddNumericRange(ranges, range, parsed.Kind);
            }
        }
        return new ReadOnlyIndexSet(redundant);
    }

    public sealed class ReadOnlyIndexSet : IReadOnlyCollection<int>
    {
        private readonly HashSet<int> _values;

        public ReadOnlyIndexSet(HashSet<int> values) => _values = values;
        public int Count => _values.Count;
        public bool Contains(int value) => _values.Contains(value);
        public IEnumerator<int> GetEnumerator() => _values.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static decimal? NumericLiteralConstant(SyntaxView? pattern) =>
        TryLiteral(UnwrapPattern(pattern)) is not null
            ? NumericConstant(pattern)
            : null;

    /// <summary>The numeric range of each arm of <paramref name="match"/>. A bound that names a module constant reads
    /// the constant's value through <paramref name="analysis"/>, so those ranges are never cached by the syntax alone.
    /// </summary>
    private static ParsedNumericArms? ParsedNumericArmsOf(MatchExpressionSyntax match, MatchDecision decided, ModuleAnalysis? analysis)
    {
        if (decided.Coverage is not { Kind: CoverageKind.Integer or CoverageKind.Decimal or CoverageKind.Rational } domain)
            return null;
        if (analysis is { IsTyping: false } && match.Arms.Any(arm => NamesABound(arm.Pattern)))
            return Parse(match, domain.Kind, analysis);
        var parsed = ParsedNumericRows.GetValue(match, current => Parse(current, domain.Kind, analysis: null));
        return parsed.Kind == domain.Kind ? parsed : Parse(match, domain.Kind, analysis: null);

        static ParsedNumericArms Parse(MatchExpressionSyntax current, CoverageKind kind, ModuleAnalysis? analysis)
        {
            Work.Value?.Computed(current.Arms.Count);
            return new ParsedNumericArms(kind, current.Arms
                .Select(arm => NumericRangeOf(kind, arm.Pattern, analysis)).ToArray());
        }

        static bool NamesABound(SyntaxView? pattern) =>
            UnwrapPattern(pattern) is { } written && AsLeadingComparison(written) is var (_, operand)
            && NumericConstant(operand) is null;
    }

    public static int ValueClosingArmIndex(MatchExpressionSyntax match) =>
        ValueClosingIndices.GetValue(match, static current =>
            new StrongBox<int>(ComputeValueClosingArmIndex(current, Undecided))).Value;

    public static int ValueClosingArmIndex(MatchExpressionSyntax match, ModuleAnalysis? analysis) =>
        analysis is not { IsTyping: false }
            ? ValueClosingArmIndex(match)
            : TypedValueClosingIndices.GetValue(match, static _ => new())
                .GetValue(analysis, _ => new StrongBox<int>(
                    ComputeValueClosingArmIndex(match, DecisionOf(match, analysis)))).Value;

    private static int ComputeValueClosingArmIndex(MatchExpressionSyntax match, MatchDecision decided)
    {
        Work.Value?.Computed(match.Arms.Count);
        var handling = decided.Handled;
        if (handling is null) return -1;
        var booleanSuccess = SuccessIsBoolean(decided, handling);
        var sawTrue = false;
        var sawFalse = false;
        for (var i = 0; i < match.Arms.Count; i++)
        {
            if (match.Arms[i].Guard is not null) continue;
            var pattern = match.Arms[i].Pattern;
            if (pattern is null) continue;
            if (RejectionSites.ValueBinding(handling, pattern) is not null)
                return i;
            if (booleanSuccess && TryLiteral(UnwrapParens(pattern)) is { Kind: LiteralKind.Boolean, RawValue: var raw })
            {
                sawTrue |= string.Equals(raw, "true", System.StringComparison.Ordinal);
                sawFalse |= string.Equals(raw, "false", System.StringComparison.Ordinal);
                if (sawTrue && sawFalse)
                    return i;
            }
        }
        return -1;
    }

    private static bool SuccessIsBoolean(MatchDecision decided, RejectionHandling handling) =>
        decided.BooleanSubject
        || string.Equals(handling.Success.Head, "Boolean", System.StringComparison.Ordinal);

    private static int ComputeClosingArmIndex(
        MatchExpressionSyntax match, MatchDecision decided, ModuleAnalysis? analysis, BoundFacts? typed)
    {
        Work.Value?.Computed(match.Arms.Count);
        var handled = decided.Handled is not null;
        var subjectIsBoolean = !handled && decided.BooleanSubject;
        var patterns = new List<(SyntaxView Pattern, int Index)>();
        var parsedNumeric = !handled ? ParsedNumericArmsOf(match, decided, analysis) : null;
        var numericKind = parsedNumeric?.Kind;
        var numericCover = numericKind is null ? null : new List<NumericCell>();
        var immediateCloser = -1;
        for (var i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];
            if (arm.Guard is not null || arm.Pattern is null)
                continue;

            if (SyntaxPatternHelpers.IsWildcard(arm.Pattern)
                || !handled && SyntaxPatternHelpers.TopBinderToken(arm.Pattern) is not null)
            {
                immediateCloser = i;
                break;
            }

            if (!handled && IsTotalScalarMemberPattern(arm.Pattern, decided.Coverage, analysis, typed))
            {
                immediateCloser = i;
                break;
            }

            patterns.Add((arm.Pattern, i));
            if (numericCover is not null && parsedNumeric is not null
                && parsedNumeric.Ranges[i] is { } range)
            {
                AddNumericRange(numericCover, range, parsedNumeric.Kind);
                if (CoversNumericDomain(numericCover, parsedNumeric.Kind))
                    return i;
            }
        }

        var domain = !handled && decided.Coverage is
            { Kind: CoverageKind.Boolean or CoverageKind.Integer or CoverageKind.Decimal or CoverageKind.Rational or CoverageKind.Option } recorded
                ? recorded
                : !handled && subjectIsBoolean ? CoverageDomain.Boolean : null;
        if (numericKind is not null)
            return immediateCloser;
        if (domain is null || patterns.Count == 0
            || !Covers(domain, patterns.Select(item => item.Pattern).ToList(), analysis, typed))
            return immediateCloser;

        var low = 0;
        var high = patterns.Count - 1;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (Covers(domain, patterns.Take(middle + 1).Select(item => item.Pattern).ToList(), analysis, typed))
                high = middle;
            else
                low = middle + 1;
        }
        return patterns[low].Index;
    }

    public static IEnumerable<(MatchArmSyntax Arm, int Index)> ReachablePrefix(
        MatchExpressionSyntax match, ModuleAnalysis? analysis)
    {
        var decided = DecisionOf(match, analysis);
        for (int i = 0; i < match.Arms.Count; i++)
        {
            yield return (match.Arms[i], i);
            if (match.Arms[i].Guard is null
                && match.Arms[i].Pattern is { } pattern
                && (SyntaxPatternHelpers.IsWildcard(pattern)
                    || decided.Handled is null
                       && (SyntaxPatternHelpers.TopBinderToken(pattern) is not null
                           || decided.ScalarSubject
                              && IsTotalScalarMemberPattern(pattern, decided.Coverage, analysis))))
                yield break;
        }
    }

    public static string? VariantName(SyntaxView? pattern) => UnwrapParens(pattern) switch
    {
        // A lowercase name binds and names no variant (#1241, D16).
        WildcardPatternSyntax => null,
        NamePatternSyntax { Name: { } name } when name != "_" && !SyntaxPatternHelpers.IsValueName(name) => name,
        NameExpressionSyntax { Name: { } name } when name != "_" && !SyntaxPatternHelpers.IsValueName(name) => name,
        CasePatternSyntax { Parts: { Count: > 0 } parts } =>
            parts.Count == 1
                ? (parts[0] != "_" && !SyntaxPatternHelpers.IsValueName(parts[0]) ? parts[0] : null)
                : parts[parts.Count - 1],
        QualifiedNameExpressionSyntax { Parts: { Count: > 0 } parts } => parts[parts.Count - 1],
        BoundCasePatternSyntax binding => VariantName(binding.Case),
        TypeCasePatternSyntax { Type: { } type } => UnionCases.NameOf(TypeName.Of(type)),
        CasePayloadPatternSyntax payload => VariantName(payload.Target),
        CallExpressionSyntax call => VariantName(call.Target),
        RecordPatternSyntax { Type: { } type } =>
            type.TypeArgs.Count > 0 ? UnionCases.NameOf(TypeName.Of(type)) : LastDotSegment(type.Name),
        RecordPatternSyntax { Bare: true } => "",
        ConstructExpressionSyntax { Type: { } type } =>
            type.TypeArgs.Count > 0 ? UnionCases.NameOf(TypeName.Of(type)) : LastDotSegment(type.Name),
        ConstructExpressionSyntax { Bare: true } => "",
        _ => null,
    };

    public static string? VariantName(SyntaxNode pattern) => VariantName(SyntaxView.Of(pattern));

    internal static string? VariantName(BoundPattern pattern) =>
        !pattern.Synthesized
            ? VariantName(pattern.Syntax)
            : pattern.Case switch
            {
                BoundVariantPattern variant => variant.Variant,
                BoundEnumPattern en => en.Member,
                BoundTypeCasePattern typeCase => typeCase.CaseType.CaseName,
                BoundRecordPattern { Head: { } head } => head.Arity > 0 ? head.CaseName : LastDotSegment(head.Head),
                BoundRecordPattern => "",
                _ => null,
            };

    public static bool IsTotalVariantPattern(SyntaxView? pattern) => UnwrapParens(pattern) switch
    {
        NamePatternSyntax { Name: { } name } => name != "_" && !SyntaxPatternHelpers.IsValueName(name),
        NameExpressionSyntax { Name: { } name } => name != "_" && !SyntaxPatternHelpers.IsValueName(name),
        CasePatternSyntax { Parts: { Count: > 0 } parts } =>
            parts.Count > 1 || (parts[0] != "_" && !SyntaxPatternHelpers.IsValueName(parts[0])),
        QualifiedNameExpressionSyntax => true,
        BoundCasePatternSyntax binding =>
            (binding.Arguments is null || binding.Arguments.All(IsBindingSubPattern))
            && (binding.Fields is null || binding.Fields.All(fa => fa.Path.Count == 1 && IsBindingSubPattern(fa.Value)))
            && IsTotalVariantPattern(binding.Case),
        TypeCasePatternSyntax => true,
        CasePayloadPatternSyntax payload => payload.Arguments.All(IsBindingSubPattern) && IsTotalVariantPattern(payload.Target),
        CallExpressionSyntax call => call.Arguments.All(IsBindingSubPattern) && IsTotalVariantPattern(call.Target),
        RecordPatternSyntax rec => rec.Fields.All(fa => fa.Path.Count == 1 && IsBindingSubPattern(fa.Value)),
        ConstructExpressionSyntax ctor => ctor.Assignments.All(fa => fa.Path.Count == 1 && IsBindingSubPattern(fa.Value)),
        _ => false,
    };

    public static bool IsTotalVariantPattern(SyntaxNode pattern) => IsTotalVariantPattern(SyntaxView.Of(pattern));

    private static bool IsBindingSubPattern(SyntaxView? node) => UnwrapParens(node) switch
    {
        WildcardPatternSyntax => true,
        NamePatternSyntax { Name: { } name } => name == "_" || SyntaxPatternHelpers.IsValueName(name),
        NameExpressionSyntax { Name: { } name } => name == "_" || SyntaxPatternHelpers.IsValueName(name),
        _ => false,
    };

    internal enum CoverageGap
    {
        None,

        NamesNoVariant,

        Guarded,

        ConstrainedField,
    }

    public static (string? Variant, CoverageGap Gap) ArmCoverage(MatchArmSyntax arm)
    {
        if (arm is null) throw new System.ArgumentNullException(nameof(arm));
        var variant = VariantName(arm.Pattern);
        if (variant is null) return (null, CoverageGap.NamesNoVariant);
        if (arm.Guard is not null) return (variant, CoverageGap.Guarded);
        return IsTotalVariantPattern(arm.Pattern)
            ? (variant, CoverageGap.None)
            : (variant, CoverageGap.ConstrainedField);
    }

    public static string? FullyCoveredVariant(MatchArmSyntax arm)
    {
        var (variant, gap) = ArmCoverage(arm);
        return gap == CoverageGap.None ? variant : null;
    }

    private struct ClosureEvidence
    {
        private bool _true;
        private bool _false;
        private bool _totalSome;
        private bool _none;

        public bool HasNestedOption { readonly get; private set; }

        public void Add(SyntaxView? pattern)
        {
            switch (UnwrapParens(pattern))
            {
                case SomePatternSyntax { NoPayload: true }:
                    _totalSome = true;
                    break;
                case SomePatternSyntax { Value: var payload } when IsBindingSubPattern(payload):
                    _totalSome = true;
                    break;
                case SomeExpressionSyntax { Value: var payload } when IsBindingSubPattern(payload):
                    _totalSome = true;
                    break;
                case BoundCasePatternSyntax { Case: SomePatternSyntax, Arguments: { Count: > 0 } args }:
                    if (IsBindingSubPattern(args[0]))
                        _totalSome = true;
                    else if (UnwrapParens(args[0]) is SomePatternSyntax or NonePatternSyntax or SomeExpressionSyntax or NoneExpressionSyntax)
                        HasNestedOption = true;
                    break;
                case BoundCasePatternSyntax binding:
                    Add(binding.Case);
                    break;
                case SomePatternSyntax { Value: var nested }
                    when UnwrapParens(nested) is SomePatternSyntax or NonePatternSyntax or SomeExpressionSyntax or NoneExpressionSyntax:
                    HasNestedOption = true;
                    break;
                case SomeExpressionSyntax { Value: var nested }
                    when UnwrapParens(nested) is SomePatternSyntax or NonePatternSyntax or SomeExpressionSyntax or NoneExpressionSyntax:
                    HasNestedOption = true;
                    break;
                case NonePatternSyntax or NoneExpressionSyntax:
                    _none = true;
                    break;
                case var view when TryLiteral(view) is { Kind: LiteralKind.Boolean, RawValue: var raw }:
                    if (string.Equals(raw, "true", System.StringComparison.Ordinal))
                        _true = true;
                    else if (string.Equals(raw, "false", System.StringComparison.Ordinal))
                        _false = true;
                    break;
            }
        }

        public readonly bool ClosesBoolean => _true && _false;

        public readonly bool ClosesOption => _totalSome && _none;
    }

    internal delegate IReadOnlyList<CoverageField>? PayloadResolver(string variant);

    public static HashSet<string> CoveredVariants(
        MatchExpressionSyntax match, PayloadResolver? payloadOf = null, ModuleAnalysis? analysis = null)
    {
        if (match is null) throw new System.ArgumentNullException(nameof(match));

        return CoveredVariants(match.Arms, payloadOf, analysis);
    }

    private static HashSet<string> CoveredVariants(
        IReadOnlyList<MatchArmSyntax> candidates, PayloadResolver? payloadOf, ModuleAnalysis? analysis)
    {
        var covered = new HashSet<string>(System.StringComparer.Ordinal);
        Dictionary<string, List<MatchArmSyntax>>? constrained = null;

        foreach (var arm in candidates)
        {
            var (variant, gap) = ArmCoverage(arm);
            if (variant is null) continue;
            if (gap == CoverageGap.None) { covered.Add(variant); continue; }
            if (gap != CoverageGap.ConstrainedField || payloadOf is null) continue;

            constrained ??= new Dictionary<string, List<MatchArmSyntax>>(System.StringComparer.Ordinal);
            if (!constrained.TryGetValue(variant, out var arms))
                constrained[variant] = arms = new List<MatchArmSyntax>();
            arms.Add(arm);
        }

        if (constrained is null) return covered;

        foreach (var entry in constrained)
        {
            if (covered.Contains(entry.Key)) continue;
            if (payloadOf!(entry.Key) is not { Count: > 0 } fields) continue;
            if (CoversProduct(fields, entry.Value.Select(a => a.Pattern).OfType<SyntaxView>().ToList(), analysis))
                covered.Add(entry.Key);
        }

        return covered;
    }

    private readonly record struct PatternCell(
        SyntaxView? View,
        IReadOnlyList<(IReadOnlyList<string> Path, int Offset, SyntaxView? Value)>? Nested)
    {
        public static PatternCell Wildcard => default;
        public static PatternCell Of(SyntaxView? view) => new(view, null);
        public static PatternCell Dotted(IReadOnlyList<(IReadOnlyList<string> Path, int Offset, SyntaxView? Value)> entries) =>
            new(null, entries);
        public bool IsWildcard => View is null && Nested is null;
    }

    private static PatternCell SubPatternAt(
        PatternCell cell, IReadOnlyList<CoverageField> fields, int index)
    {
        var fieldName = fields[index].Name;
        if (cell.Nested is { } entries)
        {
            List<(IReadOnlyList<string> Path, int Offset, SyntaxView? Value)>? deeper = null;
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (!string.Equals(entry.Path[entry.Offset], fieldName, System.StringComparison.Ordinal))
                    continue;
                if (entry.Offset + 1 == entry.Path.Count)
                    return PatternCell.Of(entry.Value);
                deeper ??= [];
                deeper.Add((entry.Path, entry.Offset + 1, entry.Value));
            }
            return deeper is null ? PatternCell.Wildcard : PatternCell.Dotted(deeper);
        }

        var pattern = UnwrapParens(cell.View);
        if (pattern is BoundCasePatternSyntax bound)
        {
            if (bound.Arguments is { } bArgs)
                return index < bArgs.Count ? PatternCell.Of(bArgs[index]) : PatternCell.Wildcard;
            if (bound.Fields is { } bFields)
                return FieldSubPattern(bFields, fieldName);
            pattern = UnwrapParens(bound.Case);
        }

        return pattern switch
        {
            CasePayloadPatternSyntax payload =>
                index < payload.Arguments.Count ? PatternCell.Of(payload.Arguments[index]) : PatternCell.Wildcard,
            CallExpressionSyntax call =>
                index < call.Arguments.Count ? PatternCell.Of(call.Arguments[index]) : PatternCell.Wildcard,
            RecordPatternSyntax rec => FieldSubPattern(rec.Fields, fieldName),
            ConstructExpressionSyntax ctor => FieldSubPattern(ctor.Assignments, fieldName),
            _ => PatternCell.Wildcard,
        };
    }

    private static PatternCell FieldSubPattern(IReadOnlyList<FieldAssignmentSyntax> assignments, string fieldName)
    {
        List<(IReadOnlyList<string> Path, int Offset, SyntaxView? Value)>? deeper = null;
        for (var i = 0; i < assignments.Count; i++)
        {
            var fa = assignments[i];
            if (fa.Path.Count == 0 || !string.Equals(fa.Path[0], fieldName, System.StringComparison.Ordinal))
                continue;
            if (fa.Path.Count == 1)
                return PatternCell.Of(fa.Value);
            deeper ??= [];
            deeper.Add((fa.Path, 1, fa.Value));
        }
        return deeper is null ? PatternCell.Wildcard : PatternCell.Dotted(deeper);
    }

    private static bool CoversProduct(
        IReadOnlyList<CoverageField> fields, IReadOnlyList<SyntaxView> patterns, ModuleAnalysis? analysis,
        BoundFacts? typed = null)
    {
        var rows = patterns
            .Select(pattern =>
            {
                var cell = PatternCell.Of(pattern);
                return (IReadOnlyList<PatternCell>)fields.Select((_, i) => SubPatternAt(cell, fields, i)).ToList();
            })
            .ToList();
        return CoversColumns(fields.Select(f => f.Domain).ToList(), rows, analysis, typed);
    }

    private static bool CoversColumns(
        List<CoverageDomain> domains,
        List<IReadOnlyList<PatternCell>> rows,
        ModuleAnalysis? analysis,
        BoundFacts? typed = null)
    {
        Work.Value?.Visited(rows.Count);
        if (domains.Count == 0) return rows.Count > 0;
        if (rows.Count == 0) return false;
        if (rows.Any(row => row.Select((pattern, index) =>
                IsWildcardColumn(domains[index], pattern, analysis, typed)).All(isWildcard => isWildcard))) return true;

        var tails = domains.Skip(1).ToList();
        var domain = domains[0];
        if (rows.All(row => IsWildcardColumn(domain, row[0], analysis, typed)))
            return CoversColumns(tails, rows.Select(Tail).ToList(), analysis, typed);

        if (domain.Kind is CoverageKind.Integer or CoverageKind.Decimal or CoverageKind.Rational)
            return CoversNumericColumn(domain, tails, rows, analysis, typed);

        var constructors = ConstructorsOf(domain);
        if (constructors is null)
            return CoversColumns(tails, DefaultMatrix(domain, rows, analysis, typed), analysis, typed);

        var named = constructors.Where(constructor =>
            rows.Any(row => NamesConstructor(domain, row[0], constructor.Name, analysis, typed))).ToList();
        if (named.Count != constructors.Count)
            return CoversColumns(tails, DefaultMatrix(domain, rows, analysis, typed), analysis, typed);

        foreach (var constructor in constructors)
        {
            var specialized = Specialize(domain, constructor, rows, analysis, typed);
            var specializedDomains = constructor.Fields.Select(field => field.Domain).Concat(tails).ToList();
            if (!CoversColumns(specializedDomains, specialized, analysis, typed)) return false;
        }
        return true;
    }

    private static bool Covers(
        CoverageDomain domain, IReadOnlyList<SyntaxView> patterns, ModuleAnalysis? analysis,
        BoundFacts? typed = null) =>
        CoversColumns(
            [domain],
            patterns.Select(pattern => (IReadOnlyList<PatternCell>)new[] { PatternCell.Of(pattern) }).ToList(),
            analysis,
            typed);

    private sealed record CoverageConstructor(string Name, IReadOnlyList<CoverageField> Fields);

    private static List<CoverageConstructor>? ConstructorsOf(CoverageDomain domain) => domain.Kind switch
    {
        CoverageKind.Boolean =>
            [new CoverageConstructor("true", []), new CoverageConstructor("false", [])],
        CoverageKind.Option =>
            [new CoverageConstructor("Some", [new CoverageField("Value", domain.Payload ?? CoverageDomain.Open)]),
             new CoverageConstructor("None", [])],
        CoverageKind.Union => (domain.Cases ?? [])
            .Select(@case => new CoverageConstructor(@case.Name, @case.Fields)).ToList(),
        _ => null,
    };

    private static bool IsWildcardColumn(
        CoverageDomain domain, PatternCell cell, ModuleAnalysis? analysis,
        BoundFacts? typed = null)
    {
        if (cell.IsWildcard) return true;
        if (cell.Nested is not null) return false;
        var pattern = UnwrapPattern(cell.View);
        return SyntaxPatternHelpers.IsWildcard(pattern)
            || IsBindingSubPattern(pattern)
            || (domain.Kind is CoverageKind.Open or CoverageKind.Boolean
                    or CoverageKind.Integer or CoverageKind.Decimal or CoverageKind.Rational
                && IsTotalScalarMemberPattern(cell.View, domain, analysis, typed));
    }

    private static bool IsTotalScalarMemberPattern(
        SyntaxView? pattern, CoverageDomain? domain, ModuleAnalysis? analysis,
        BoundFacts? typed = null)
    {
        if (pattern is null) return false;
        var @case = SyntaxPatternHelpers.CaseOf(pattern);
        var table = typed ?? analysis?.Facts;
        if (table is null) return false;
        var scalarNode = @case is not null && table.ScalarPatternOf(@case) is not null ? @case
            : table.ScalarPatternOf(pattern) is not null ? pattern
            : null;
        return scalarNode is not null
            && table.ScalarPatternOf(scalarNode) is { Scalar.Name.Head: var recorded }
            && (domain?.Scalar is not { } scalar
                || string.Equals(recorded, scalar, System.StringComparison.Ordinal))
            && ScalarMemberPatterns.MatchesEveryValue(scalarNode, table);
    }

    private static IReadOnlyList<PatternCell> Tail(IReadOnlyList<PatternCell> row) => row.Skip(1).ToList();

    private static List<IReadOnlyList<PatternCell>> DefaultMatrix(
        CoverageDomain domain,
        IReadOnlyList<IReadOnlyList<PatternCell>> rows,
        ModuleAnalysis? analysis,
        BoundFacts? typed = null) =>
        rows.Where(row => IsWildcardColumn(domain, row[0], analysis, typed)).Select(Tail).ToList();

    private static bool NamesConstructor(
        CoverageDomain domain, PatternCell cell, string constructor, ModuleAnalysis? analysis,
        BoundFacts? typed = null)
    {
        if (cell.IsWildcard || IsWildcardColumn(domain, cell, analysis, typed)) return false;
        if (cell.Nested is not null)
            return domain.Kind == CoverageKind.Union && domain.IsProduct;
        var raw = UnwrapParens(cell.View);
        var pattern = UnwrapPattern(raw);
        return domain.Kind switch
        {
            CoverageKind.Boolean => TryLiteral(pattern) is { Kind: LiteralKind.Boolean, RawValue: var value }
                && string.Equals(value, constructor, System.StringComparison.Ordinal),
            CoverageKind.Option => constructor == "Some"
                ? pattern is SomePatternSyntax or SomeExpressionSyntax
                : pattern is NonePatternSyntax or NoneExpressionSyntax,
            CoverageKind.Union => (domain.IsProduct
                    && (pattern is RecordPatternSyntax or ConstructExpressionSyntax
                        || raw is BoundCasePatternSyntax { Fields: not null }))
                || string.Equals(VariantName(pattern), constructor, System.StringComparison.Ordinal),
            _ => false,
        };
    }

    private static List<IReadOnlyList<PatternCell>> Specialize(
        CoverageDomain domain,
        CoverageConstructor constructor,
        IReadOnlyList<IReadOnlyList<PatternCell>> rows,
        ModuleAnalysis? analysis,
        BoundFacts? typed = null)
    {
        var specialized = new List<IReadOnlyList<PatternCell>>();
        foreach (var row in rows)
        {
            if (IsWildcardColumn(domain, row[0], analysis, typed))
            {
                specialized.Add(Enumerable.Repeat(PatternCell.Wildcard, constructor.Fields.Count)
                    .Concat(row.Skip(1)).ToList());
                continue;
            }
            if (!NamesConstructor(domain, row[0], constructor.Name, analysis, typed)) continue;

            var cell = row[0];
            IEnumerable<PatternCell> fields;
            if (domain.Kind == CoverageKind.Option)
            {
                var raw = UnwrapParens(cell.View);
                if (raw is BoundCasePatternSyntax { Case: SomePatternSyntax, Arguments: { Count: > 0 } bArgs })
                    fields = [PatternCell.Of(bArgs[0])];
                else if (UnwrapPattern(raw) is SomePatternSyntax some)
                    fields = [some.NoPayload ? PatternCell.Wildcard : PatternCell.Of(some.Value)];
                else if (UnwrapPattern(raw) is SomeExpressionSyntax someExpr)
                    fields = [PatternCell.Of(someExpr.Value)];
                else
                    fields = [];
            }
            else if (domain.Kind == CoverageKind.Union)
            {
                fields = constructor.Fields.Select((_, index) => SubPatternAt(cell, constructor.Fields, index));
            }
            else
            {
                fields = [];
            }
            specialized.Add(fields.Concat(row.Skip(1)).ToList());
        }
        return specialized;
    }

    private readonly record struct NumericCell(
        decimal Lower, bool LowerInclusive, decimal Upper, bool UpperInclusive);

    private sealed record ParsedNumericArms(
        CoverageKind Kind, IReadOnlyList<NumericCell?> Ranges);

    private static NumericCell? NumericRangeOf(CoverageKind kind, SyntaxView? written, ModuleAnalysis? analysis = null)
    {
        var pattern = UnwrapPattern(written);
        if (pattern is null) return null;
        var (minimum, maximum) = NumericBounds(kind);
        if (TryLiteral(pattern) is not null && NumericConstant(pattern) is { } literal)
            return literal >= minimum && literal <= maximum && InsideRationalBounds(kind, pattern, literal)
                ? new NumericCell(literal, true, literal, true)
                : null;
        if (AsLeadingComparison(pattern) is not var (op, operand)
            || NumericConstant(operand, analysis) is not { } boundary
            || !InsideRationalBounds(kind, operand, boundary))
            return null;
        return op switch
        {
            "<" when boundary > minimum => new NumericCell(minimum, true,
                System.Math.Min(boundary, maximum), boundary > maximum),
            "<=" when boundary >= minimum => new NumericCell(minimum, true,
                System.Math.Min(boundary, maximum), true),
            ">" when boundary < maximum => new NumericCell(
                System.Math.Max(boundary, minimum), boundary < minimum, maximum, true),
            ">=" when boundary <= maximum => new NumericCell(
                System.Math.Max(boundary, minimum), true, maximum, true),
            _ => null,
        };
    }

    private static void AddNumericRange(
        List<NumericCell> ranges, NumericCell added, CoverageKind kind)
    {
        var index = ranges.BinarySearch(added, NumericCellLowerComparer);
        if (index < 0) index = ~index;
        ranges.Insert(index, added);
        if (index > 0 && NumericRangesJoin(ranges[index - 1], ranges[index], kind))
        {
            ranges[index - 1] = MergeNumericRanges(ranges[index - 1], ranges[index]);
            ranges.RemoveAt(index);
            index--;
        }
        while (index + 1 < ranges.Count
            && NumericRangesJoin(ranges[index], ranges[index + 1], kind))
        {
            ranges[index] = MergeNumericRanges(ranges[index], ranges[index + 1]);
            ranges.RemoveAt(index + 1);
        }
    }

    private static int FindContainingNumericRange(
        IReadOnlyList<NumericCell> ranges, NumericCell range)
    {
        var low = 0;
        var high = ranges.Count - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var candidate = ranges[middle];
            if (candidate.Lower > range.Lower)
            {
                high = middle - 1;
            }
            else if (candidate.Upper < range.Lower
                || candidate.Upper == range.Lower
                    && !candidate.UpperInclusive && range.LowerInclusive)
            {
                low = middle + 1;
            }
            else
            {
                return CoversCell(candidate, range) ? middle : -1;
            }
        }
        return -1;
    }

    private static bool IsExactNumericDuplicate(NumericCell existing, NumericCell range) =>
        existing.Lower == existing.Upper
        && range.Lower == range.Upper
        && existing.Lower == range.Lower;

    private static readonly IComparer<NumericCell> NumericCellLowerComparer =
        Comparer<NumericCell>.Create((left, right) => left.Lower.CompareTo(right.Lower));

    private static bool NumericRangesJoin(NumericCell left, NumericCell right, CoverageKind kind)
    {
        if (right.Lower < left.Upper) return true;
        if (right.Lower == left.Upper)
            return left.UpperInclusive || right.LowerInclusive;
        if (!left.UpperInclusive || !right.LowerInclusive)
            return false;
        // Rational is dense: a value lies between any two distinct points.
        return kind switch
        {
            CoverageKind.Integer => left.Upper < long.MaxValue && left.Upper + 1 >= right.Lower,
            CoverageKind.Rational => false,
            _ => NextDecimal(left.Upper) is { } next && next >= right.Lower,
        };
    }

    private static (decimal Minimum, decimal Maximum) NumericBounds(CoverageKind kind) =>
        kind == CoverageKind.Integer
            ? (long.MinValue, long.MaxValue)
            : (decimal.MinValue, decimal.MaxValue);

    private static bool InsideRationalBounds(CoverageKind kind, SyntaxView? written, decimal value)
    {
        if (kind != CoverageKind.Rational) return true;
        if (value <= decimal.MinValue || value >= decimal.MaxValue) return false;
        var node = UnwrapPattern(written);
        var magnitude = value;
        while (true)
        {
            if (node is UnaryPatternSyntax { FoldedSignedLiteral: null, Operator: "-", Operand: { } pOperand })
            {
                node = UnwrapPattern(pOperand);
                magnitude = -magnitude;
            }
            else if (node is UnaryExpressionSyntax { Operator: "-", Operand: { } eOperand })
            {
                node = UnwrapPattern(eOperand);
                magnitude = -magnitude;
            }
            else
            {
                break;
            }
        }
        return TryLiteral(node) is not { Kind: LiteralKind.Decimal, RawValue: var raw }
            || Trulic.Runtime.Rational.ParseExact(raw.Replace("_", ""))
                == Trulic.Runtime.Rational.FromDecimal(magnitude);
    }

    private static NumericCell MergeNumericRanges(NumericCell left, NumericCell right)
    {
        var lowerInclusive = left.Lower == right.Lower
            ? left.LowerInclusive || right.LowerInclusive
            : left.LowerInclusive;
        if (left.Upper > right.Upper)
            return left with { LowerInclusive = lowerInclusive };
        if (left.Upper < right.Upper)
            return new NumericCell(left.Lower, lowerInclusive, right.Upper, right.UpperInclusive);
        return new NumericCell(
            left.Lower, lowerInclusive, left.Upper, left.UpperInclusive || right.UpperInclusive);
    }

    private static bool CoversNumericDomain(List<NumericCell> ranges, CoverageKind kind)
    {
        if (ranges.Count != 1) return false;
        var (minimum, maximum) = NumericBounds(kind);
        return ranges[0] is { LowerInclusive: true, UpperInclusive: true } range
            && range.Lower == minimum && range.Upper == maximum;
    }

    private static bool CoversNumericColumn(
        CoverageDomain domain,
        List<CoverageDomain> tails,
        IReadOnlyList<IReadOnlyList<PatternCell>> rows,
        ModuleAnalysis? analysis,
        BoundFacts? typed = null)
    {
        var parsed = rows.Select(row => (
            Row: row,
            Wildcard: IsWildcardColumn(domain, row[0], analysis, typed),
            Range: row[0].View is { } pattern ? NumericRangeOf(domain.Kind, pattern, analysis) : null)).ToList();
        var kind = domain.Kind;
        if (tails.Count == 0)
        {
            if (parsed.Any(item => item.Wildcard)) return true;
            var orderedRanges = parsed.Where(item => item.Range is not null)
                .Select(item => item.Range!.Value)
                .OrderBy(range => range.Lower)
                .ThenBy(range => range.LowerInclusive ? 0 : 1)
                .ToList();
            if (orderedRanges.Count == 0) return false;
            var merged = new List<NumericCell> { orderedRanges[0] };
            for (var i = 1; i < orderedRanges.Count; i++)
            {
                var last = merged[^1];
                if (NumericRangesJoin(last, orderedRanges[i], kind))
                    merged[^1] = MergeNumericRanges(last, orderedRanges[i]);
                else
                    merged.Add(orderedRanges[i]);
            }
            return CoversNumericDomain(merged, kind);
        }
        var (minimum, maximum) = NumericBounds(kind);
        var points = new SortedSet<decimal> { minimum, maximum };
        foreach (var item in parsed)
        {
            if (item.Range is not { } range) continue;
            points.Add(range.Lower);
            points.Add(range.Upper);
        }

        var ordered = points.ToList();
        var cells = new List<NumericCell>();
        for (var i = 0; i < ordered.Count; i++)
        {
            cells.Add(new NumericCell(ordered[i], true, ordered[i], true));
            if (i + 1 >= ordered.Count) continue;
            var left = ordered[i];
            var right = ordered[i + 1];
            if (kind == CoverageKind.Integer)
            {
                if (left + 1 <= right - 1)
                    cells.Add(new NumericCell(left + 1, true, right - 1, true));
            }
            else if (left < right && (kind == CoverageKind.Rational || NextDecimal(left) is { } next && next < right))
            {
                cells.Add(new NumericCell(left, false, right, false));
            }
        }

        foreach (var cell in cells)
        {
            var matching = parsed.Where(item => item.Wildcard
                    || item.Range is { } range && CoversCell(range, cell))
                .Select(item => Tail(item.Row)).ToList();
            if (!CoversColumns(tails, matching, analysis, typed)) return false;
        }
        return true;
    }

    private static bool CoversCell(NumericCell range, NumericCell cell) =>
        (range.Lower < cell.Lower
            || range.Lower == cell.Lower && (range.LowerInclusive || !cell.LowerInclusive))
        && (range.Upper > cell.Upper
            || range.Upper == cell.Upper && (range.UpperInclusive || !cell.UpperInclusive));

    internal static decimal? NextDecimal(decimal value)
    {
        var bits = decimal.GetBits(value);
        var coefficient = new System.Numerics.BigInteger((uint)bits[0])
            | new System.Numerics.BigInteger((uint)bits[1]) << 32
            | new System.Numerics.BigInteger((uint)bits[2]) << 64;
        var sourceScale = (bits[3] >> 16) & 0x7F;
        var negative = (bits[3] & int.MinValue) != 0 && !coefficient.IsZero;
        var sourceDenominator = System.Numerics.BigInteger.Pow(10, sourceScale);
        var maximumCoefficient = (System.Numerics.BigInteger.One << 96) - 1;
        decimal? best = null;

        for (var scale = 0; scale <= 28; scale++)
        {
            var numerator = coefficient * System.Numerics.BigInteger.Pow(10, scale);
            System.Numerics.BigInteger candidateCoefficient;
            if (negative)
            {
                var ceiling = System.Numerics.BigInteger.DivRem(
                    numerator, sourceDenominator, out var remainder);
                if (!remainder.IsZero) ceiling++;
                candidateCoefficient = System.Numerics.BigInteger.Min(
                    ceiling - 1, maximumCoefficient);
            }
            else
            {
                candidateCoefficient = numerator / sourceDenominator + 1;
            }

            if (candidateCoefficient < 0 || candidateCoefficient > maximumCoefficient)
                continue;
            var candidate = DecimalFromCoefficient(candidateCoefficient, scale, negative);
            if (candidate > value && (best is null || candidate < best.Value))
                best = candidate;
        }
        return best;
    }

    private static decimal DecimalFromCoefficient(
        System.Numerics.BigInteger coefficient, int scale, bool negative)
    {
        var mask = new System.Numerics.BigInteger(uint.MaxValue);
        var low = (uint)(coefficient & mask);
        var middle = (uint)(coefficient >> 32 & mask);
        var high = (uint)(coefficient >> 64 & mask);
        return new decimal(
            unchecked((int)low),
            unchecked((int)middle),
            unchecked((int)high),
            negative && !coefficient.IsZero,
            (byte)scale);
    }

    /// <summary>The number that <paramref name="pattern"/> states: a literal, a signed one, or, through a typed
    /// <paramref name="analysis"/>, a module constant whose source states its value so. Null for any other value, which
    /// the checks here then treat as no bound.</summary>
    private static decimal? NumericConstant(SyntaxView? pattern, ModuleAnalysis? analysis = null, int depth = 0)
    {
        pattern = UnwrapPattern(pattern);
        if (pattern is null) return null;
        if (TryLiteral(pattern) is var (kind, raw))
        {
            if (kind == LiteralKind.Decimal
                && decimal.TryParse(raw.Replace("_", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var decimalValue))
                return CanonicalNumericZero(decimalValue);
            if (kind is LiteralKind.Integer or LiteralKind.HexByte
                && TransitionAnalyzer.IntegerLiteralValue(kind, negative: false, raw) is { } integer
                && integer >= new System.Numerics.BigInteger(decimal.MinValue)
                && integer <= new System.Numerics.BigInteger(decimal.MaxValue))
                return (decimal)integer;
            return null;
        }
        if (pattern is UnaryPatternSyntax { Operator: "-", Operand: { } pOperand }
            && NumericConstant(pOperand, analysis, depth) is { } pUnsigned)
            return CanonicalNumericZero(-pUnsigned);
        if (pattern is UnaryExpressionSyntax { Operator: "-", Operand: { } eOperand }
            && NumericConstant(eOperand, analysis, depth) is { } eUnsigned)
            return CanonicalNumericZero(-eUnsigned);
        if (pattern is NameExpressionSyntax or QualifiedNameExpressionSyntax)
            return StatedConstant(pattern, analysis, depth);
        return AsLeadingComparison(pattern) is { Operand: var comparisonOperand }
            ? NumericConstant(comparisonOperand, analysis, depth)
            : null;
    }

    /// <summary>The value of the module constant that <paramref name="name"/> reads, where its declaration states it
    /// exactly as a number or as another such constant. A stated number that a <see cref="decimal"/> would round is no
    /// bound, as its literal in the pattern would be (<see cref="InsideRationalBounds"/>).</summary>
    private static decimal? StatedConstant(SyntaxView name, ModuleAnalysis? analysis, int depth)
    {
        if (analysis is not { IsTyping: false } || depth >= 8
            || analysis.Facts.SymbolOf(name) is not Symbol.Declaration { Module: var module, Name: var constant }
            || (string.Equals(module, analysis.Module.Name, System.StringComparison.Ordinal) ? analysis.Module : analysis.ModuleNamed(module))
                is not { } declaring
            || declaring.Declarations.OfType<ConstDeclarationSyntax>()
                .FirstOrDefault(declared => string.Equals(declared.Name, constant, System.StringComparison.Ordinal))
                is not { Value: { } value })
            return null;
        return NumericConstant(value, analysis.InModule(declaring), depth + 1) is { } stated
            && InsideRationalBounds(CoverageKind.Rational, value, stated)
            ? stated
            : null;
    }

    private static decimal CanonicalNumericZero(decimal value) => value == 0m ? 0m : value;

    private static SyntaxView? UnwrapParens(SyntaxView? view)
    {
        while (true)
        {
            if (view is ParenthesizedPatternSyntax parenPat)
                view = parenPat.Pattern;
            else if (view is ParenthesizedExpressionSyntax parenExpr)
                view = parenExpr.Expression;
            else
                return view;
        }
    }

    private static SyntaxView? UnwrapPattern(SyntaxView? pattern)
    {
        pattern = UnwrapParens(pattern);
        return pattern is BoundCasePatternSyntax binding ? UnwrapPattern(binding.Case) : pattern;
    }

    private static (LiteralKind Kind, string RawValue)? TryLiteral(SyntaxView? view) => view switch
    {
        LiteralPatternSyntax { RawValue: { } raw } lit => (lit.LiteralKind, raw),
        LiteralExpressionSyntax { RawValue: { } raw } lit => (lit.LiteralKind, raw),
        UnaryPatternSyntax { FoldedSignedLiteral: { } folded } => folded,
        _ => null,
    };

    private static (string Operator, SyntaxView Operand)? AsLeadingComparison(SyntaxView pattern) => pattern switch
    {
        ComparisonPatternSyntax { Operator: { } op, Right: { } right } when op is "<" or "<=" or ">" or ">=" => (op, right),
        BinaryPatternSyntax { Left: WildcardPatternSyntax, Operator: { } op, Right: { } right } when op is "<" or "<=" or ">" or ">=" => (op, right),
        BinaryExpressionSyntax { Left: NameExpressionSyntax { Name: "_" }, Operator: { } op, Right: { } right } when op is "<" or "<=" or ">" or ">=" => (op, right),
        _ => null,
    };

    private static string? LastDotSegment(string? name)
    {
        if (name is null) return null;
        var dot = name.LastIndexOf('.');
        return dot < 0 ? name : name.Substring(dot + 1);
    }

    public static bool ClosedByUnguardedArms(
        MatchExpressionSyntax match,
        IReadOnlyCollection<string>? subjectVariants,
        bool subjectIsBoolean,
        PayloadResolver? payloadOf = null,
        System.Func<string, string>? caseName = null,
        CoverageDomain? subjectDomain = null,
        ModuleAnalysis? analysis = null,
        ReadOnlyIndexSet? without = null)
    {
        var arms = without is { Count: > 0 } ? match.Arms.Where((_, i) => !without.Contains(i)).ToList() : match.Arms;
        var decided = DecisionOf(match, analysis);
        subjectIsBoolean |= decided.BooleanSubject;

        var wantVariants = subjectVariants is { Count: > 0 };
        HashSet<string>? covered = null;

        var evidence = default(ClosureEvidence);

        for (var i = 0; i < arms.Count; i++)
        {
            var arm = arms[i];

            if (arm.Guard is not null || arm.Pattern is null)
                continue;

            if (SyntaxPatternHelpers.IsWildcard(arm.Pattern)
                || decided.Handled is null && SyntaxPatternHelpers.TopBinderToken(arm.Pattern) is not null)
                return true;

            if (decided.Handled is null
                && IsTotalScalarMemberPattern(arm.Pattern, subjectDomain ?? decided.Coverage, analysis))
                return true;

            if (wantVariants && FullyCoveredVariant(arm) is { } variant)
                (covered ??= new HashSet<string>(System.StringComparer.Ordinal)).Add(caseName?.Invoke(variant) ?? variant);

            // The SAME owner each payload field asks, one level up.
            evidence.Add(arm.Pattern);
        }

        if (subjectDomain is not null
            && Covers(subjectDomain,
                arms.Where(a => a.Guard is null).Select(a => a.Pattern).OfType<SyntaxView>().ToList(), analysis))
            return true;

        if (wantVariants && covered is not null && subjectVariants!.All(covered.Contains))
            return true;

        if (wantVariants && payloadOf is not null)
        {
            var jointly = CoveredVariants(arms, payloadOf, analysis);
            if (caseName is not null)
                jointly = new HashSet<string>(jointly.Select(caseName), System.StringComparer.Ordinal);
            if (subjectVariants!.All(jointly.Contains))
                return true;
        }

        if (evidence.ClosesOption)
            return true;

        if (evidence.HasNestedOption && ClosesOptionLayers(UnguardedPatterns(arms), top: true))
            return true;

        return subjectIsBoolean && evidence.ClosesBoolean;
    }

    private static IEnumerable<SyntaxView?> UnguardedPatterns(IReadOnlyList<MatchArmSyntax> arms)
    {
        foreach (var arm in arms)
            if (arm.Guard is null && arm.Pattern is not null)
                yield return arm.Pattern;
    }

    private static bool ClosesOptionLayers(IEnumerable<SyntaxView?> patterns, bool top)
    {
        var none = false;
        var payloads = new List<SyntaxView?>();
        foreach (var written in patterns)
        {
            if (written is null)
            {
                if (!top) return true;
                continue;
            }
            var raw = UnwrapParens(written);
            if (raw is BoundCasePatternSyntax { Case: SomePatternSyntax, Arguments: { Count: > 0 } bArgs })
            {
                payloads.Add(bArgs[0]);
                continue;
            }
            var pattern = SyntaxPatternHelpers.CaseOf(raw);
            switch (pattern)
            {
                case { } payload when !top && IsBindingSubPattern(payload):
                    return true;
                case NonePatternSyntax or NoneExpressionSyntax:
                    none = true;
                    break;
                case SomePatternSyntax some:
                    payloads.Add(some.NoPayload ? null : some.Value);
                    break;
                case SomeExpressionSyntax someExpr:
                    payloads.Add(someExpr.Value);
                    break;
            }
        }
        return none && payloads.Count > 0 && ClosesOptionLayers(payloads, top: false);
    }
}

internal sealed record GuardCoverSubject(
    string Name,
    string DeclaredTypeName,
    string TypeName,
    IReadOnlyList<EffectiveVariant>? Variants,
    CoverageDomain? Coverage);

internal enum CoverageKind
{
    Open,
    Boolean,
    Integer,
    Decimal,
    Rational,
    Option,
    Union,
}

internal sealed record CoverageField(string Name, CoverageDomain Domain);

internal sealed record CoverageCase(string Name, IReadOnlyList<CoverageField> Fields);

internal sealed class CoverageDomain
{
    private readonly System.Lazy<CoverageDomain?>? _payload;
    private readonly System.Lazy<IReadOnlyList<CoverageCase>>? _cases;

    public CoverageDomain(
        CoverageKind Kind,
        string? Scalar = null,
        CoverageDomain? Payload = null,
        System.Func<CoverageDomain?>? PayloadFactory = null,
        System.Func<IReadOnlyList<CoverageCase>>? CasesFactory = null,
        bool IsProduct = false)
    {
        this.Kind = Kind;
        this.Scalar = Scalar;
        this.IsProduct = IsProduct;
        _payload = PayloadFactory is not null
            ? new System.Lazy<CoverageDomain?>(PayloadFactory)
            : Payload is not null
                ? new System.Lazy<CoverageDomain?>(() => Payload)
                : null;
        _cases = CasesFactory is not null
            ? new System.Lazy<IReadOnlyList<CoverageCase>>(CasesFactory)
            : null;
    }

    public CoverageKind Kind { get; }
    public string? Scalar { get; }
    public bool IsProduct { get; }
    public CoverageDomain? Payload => _payload?.Value;
    public IReadOnlyList<CoverageCase>? Cases => _cases?.Value;

    public static CoverageDomain Open { get; } = new(CoverageKind.Open);
    public static CoverageDomain Boolean { get; } = new(CoverageKind.Boolean, "Boolean");
    public static CoverageDomain Integer { get; } = new(CoverageKind.Integer, "Integer");
    public static CoverageDomain Decimal { get; } = new(CoverageKind.Decimal, "Decimal");
    public static CoverageDomain Rational { get; } = new(CoverageKind.Rational, "Rational");
    public static CoverageDomain OpenScalar(string scalar) => new(CoverageKind.Open, scalar);
}
