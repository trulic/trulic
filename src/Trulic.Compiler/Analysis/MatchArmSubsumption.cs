using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

internal static class MatchArmSubsumption
{
    private static readonly ConditionalWeakTable<MatchExpr, StrongBox<int>> ClosingIndices = new();
    private static readonly ConditionalWeakTable<MatchExpr,
        ConditionalWeakTable<ModuleAnalysis, StrongBox<int>>> TypedClosingIndices = new();
    private static readonly ConditionalWeakTable<MatchExpr,
        ConditionalWeakTable<ModuleAnalysis,
            System.Collections.ObjectModel.ReadOnlyCollection<(MatchArm Arm, int Index)>>> TypedLiveArmRows = new();
    private static readonly ConditionalWeakTable<MatchExpr, StrongBox<int>> ValueClosingIndices = new();
    private static readonly ConditionalWeakTable<MatchExpr,
        ConditionalWeakTable<ModuleAnalysis, StrongBox<int>>> TypedValueClosingIndices = new();
    private static readonly ConditionalWeakTable<MatchExpr, ReadOnlyIndexSet> RedundantNumericIndices = new();
    private static readonly ConditionalWeakTable<MatchExpr,
        ConditionalWeakTable<ModuleAnalysis, ReadOnlyIndexSet>> TypedRedundantNumericIndices = new();
    private static readonly ConditionalWeakTable<MatchExpr, ParsedNumericArms> ParsedNumericRows = new();
    private static readonly ConditionalWeakTable<MatchExpr,
        ConditionalWeakTable<ModuleAnalysis, MatchDecision>> Decisions = new();
    private static readonly ConditionalWeakTable<MatchExpr, IReadOnlyList<(MatchArm Arm, int Index)>> LiveArmRows = new();
    private static readonly ConditionalWeakTable<TableExpr, StrongBox<int>> TableClosingIndices = new();
    private static readonly ConditionalWeakTable<TableExpr,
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
        RejectionHandling? Handling, bool SubjectIsBoolean, bool SubjectIsScalar, CoverageDomain? Coverage);

    /// <summary>What the typing of <paramref name="analysis"/> decides about <paramref name="match"/>. Without a typed
    /// analysis, the decision a lowering recorded on the node.</summary>
    internal static MatchDecision DecisionOf(MatchExpr match, ModuleAnalysis? analysis) =>
        analysis is not { IsTyping: false }
            ? Recorded(match)
            : Decisions.GetValue(match, static _ => new()).GetValue(analysis, _ => Decide(match, analysis));

    private static MatchDecision Recorded(MatchExpr match) =>
        new(match.Handling, match.SubjectIsBoolean, match.SubjectIsScalar, match.CoverageDomain as CoverageDomain);

    private static MatchDecision Decide(MatchExpr match, ModuleAnalysis analysis)
    {
        var handling = analysis.Facts.HandlingOf(match);
        var subject = analysis.Facts.TypeOf(match.Subject);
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
        MatchExpr match, BoundSite site, ModuleAnalysis analysis)
    {
        if (HirReader.After.PeelValueAccess(match.Subject, site.Scope, analysis) is not IdentifierExpr subject)
            return null;
        if (!site.Scope.TryGetValue(subject.Name, out var declaredTypeName)) return null;
        var typeName = analysis.BaseTypeName(declaredTypeName);
        var variants = analysis.EffectiveVariantsOf(typeName);
        if (declaredTypeName != typeName && !analysis.AliasChainReadsAsDeclared(declaredTypeName))
            return null;
        return typeName is "Integer" or "Decimal" or "Rational" || variants is not null
            ? new GuardCoverSubject(
                subject.Name,
                declaredTypeName,
                typeName,
                variants,
                analysis.BindTypeName(declaredTypeName) is { } bound
                    ? TransitionAnalyzer.CoverageDomainOf(bound, analysis)
                    : null)
            : null;
    }

    public static IReadOnlyList<string> GuardCoverOtherNames(
        MatchExpr match, GuardCoverSubject subject, BoundSite site, ModuleAnalysis analysis)
    {
        var heads = new SortedSet<string>(System.StringComparer.Ordinal);
        foreach (var arm in GuardCoverArms(match, analysis))
            FreeIdentifiers.CollectHeads(arm.Guard, heads);
        return heads.Where(name => name != subject.Name && site.Scope.ContainsKey(name)).ToList();
    }

    public static IEnumerable<MatchArm> GuardCoverArms(MatchExpr match, ModuleAnalysis analysis) =>
        LiveArms(match, analysis).Select(entry => entry.Arm);

    public static bool GuardCoverOwns(
        MatchExpr match, GuardCoverSubject subject, ModuleAnalysis analysis) =>
        GuardCoverArms(match, analysis).Any(arm => arm.Guard is not null)
        || analysis.CollectInheritedChecks(subject.DeclaredTypeName).Count > 0
           && GuardCoverArms(match, analysis).All(arm => arm.Guard is null
               && UnwrapPattern(arm.Pattern) is LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Decimal });

    public static string? GuardCoverContextDecline(
        MatchExpr match, GuardCoverSubject subject, BoundSite site, string contextName, ModuleAnalysis analysis)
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
        MatchExpr match, GuardCoverSubject subject, BoundSite site, ModuleAnalysis analysis)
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
                return $"the arm pattern `{arm.Pattern.GetType().Name}` is not a form this tier states";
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
        AstNode pattern,
        bool numericSubject,
        IReadOnlyList<EffectiveVariant>? union,
        string unionName,
        string? unionModule,
        ModuleAnalysis analysis,
        Dictionary<string, GuardSort> bindings)
    {
        if (pattern is IdentifierExpr { Name: "_" }) return true;
        if (HirReader.TopBinder(pattern) is { } top)
        {
            if (numericSubject) bindings[top.Name] = GuardSort.Number;
            return true;
        }
        if (pattern is LiteralExpr literal)
            return numericSubject
                   && (literal.Kind is LiteralKind.Integer
                       || literal.Kind is LiteralKind.Decimal && ExactDecimal(literal.RawValue));
        if (union is null) return false;

        var (head, slots) = pattern switch
        {
            CallExpr call => (call.Target, call.Arguments),
            ConstructExpr construct => (
                (AstNode)new IdentifierExpr(construct.Type.Name, construct.Location),
                (IReadOnlyList<AstNode>)construct.Assignments),
            _ => (pattern, (IReadOnlyList<AstNode>)System.Array.Empty<AstNode>()),
        };
        var variantName = WrittenOwners.PatternUnionOwner(pattern, analysis) is null
            ? head is IdentifierExpr { Name: var bare } && !bare.Contains('.') ? bare : null
            : analysis.PatternQualifierNames(pattern, unionName, unionModule)
                ? head switch
                {
                    QualifiedIdentifierExpr q => q.Parts[^1],
                    IdentifierExpr id => id.Name.Split('.')[^1],
                    _ => null,
                }
                : null;
        var variant = union.FirstOrDefault(v => v.Name == variantName);
        if (variant is null || slots.Count > variant.PayloadFields.Count) return false;

        for (var i = 0; i < slots.Count; i++)
        {
            var (field, slot) = slots[i] switch
            {
                FieldAssignment { Path.Count: 1, Key: null } named => (named.Path[0], named.Value),
                FieldAssignment => (null, null),
                var positional => (variant.PayloadFields[i], positional),
            };
            if (field is null || slot is null) return false;
            if (slot is IdentifierExpr { Name: "_" }) continue;
            if (slot is not IdentifierExpr binder) return false;
            var declared = analysis.VariantNamedFieldTypeName(unionName, variant.Name, field);
            var sort = declared switch
            {
                "Integer" or "Decimal" or "Rational" => GuardSort.Number,
                "Boolean" => GuardSort.Boolean,
                _ => GuardSort.None,
            };
            if (sort == GuardSort.None) return false;
            bindings[binder.Name] = sort;
        }
        return true;
    }

    private static GuardSort SortOf(AstNode node, IReadOnlyDictionary<string, GuardSort> names, ModuleAnalysis analysis) => node switch
    {
        LiteralExpr { Kind: LiteralKind.Boolean } => GuardSort.Boolean,
        LiteralExpr { Kind: LiteralKind.Integer } => GuardSort.Number,
        LiteralExpr { Kind: LiteralKind.Decimal } literal => ExactDecimal(literal.RawValue) ? GuardSort.Number : GuardSort.None,
        IdentifierExpr id => names.TryGetValue(id.Name, out var sort) ? sort : GuardSort.None,
        UnaryExpr { Operator: "!" } not => SortOf(not.Operand, names, analysis) == GuardSort.Boolean ? GuardSort.Boolean : GuardSort.None,
        UnaryExpr { Operator: "-", Operand: LiteralExpr } neg => SortOf(neg.Operand, names, analysis),
        BinaryExpr { Operator: "&&" or "||" } b =>
            SortOf(b.Left, names, analysis) == GuardSort.Boolean && SortOf(b.Right, names, analysis) == GuardSort.Boolean
                ? GuardSort.Boolean : GuardSort.None,
        BinaryExpr { Operator: "+" or "-" or "*" } arithmetic
            when HirReader.BuiltInBaseName(analysis.Facts.RecordedTypeOf(arithmetic), analysis) == "Rational"
                && SortOf(arithmetic.Left, names, analysis) == GuardSort.Number
                && SortOf(arithmetic.Right, names, analysis) == GuardSort.Number => GuardSort.Number,
        BinaryExpr { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" } b =>
            SortOf(b.Left, names, analysis) == GuardSort.Number && SortOf(b.Right, names, analysis) == GuardSort.Number
                ? GuardSort.Boolean : GuardSort.None,
        _ => GuardSort.None,
    };

    public static IReadOnlyList<(MatchArm Arm, int Index)> LiveArms(MatchExpr match) =>
        LiveArmRows.GetValue(match, static current =>
            LiveArmsUnder(current, Recorded(current), analysis: null, typed: null));

    public static IReadOnlyList<(MatchArm Arm, int Index)> LiveArms(
        MatchExpr match, ModuleAnalysis analysis) =>
        analysis.IsTyping
            ? LiveArms(match)
            : TypedLiveArmRows.GetValue(match, static _ => new())
                .GetValue(analysis, _ => LiveArmsUnder(match, DecisionOf(match, analysis), analysis, typed: null));

    internal static IReadOnlyList<(MatchArm Arm, int Index)> LiveArmsDuringTyping(
        MatchExpr match, MatchDecision decided, BoundFacts typed) =>
        LiveArmsUnder(match, decided, analysis: null, ReadsAScalarMeaning(match, typed) ? typed : null);

    private static bool ReadsAScalarMeaning(MatchExpr match, BoundFacts typed)
    {
        static bool Holds(AstNode node, BoundFacts typed) =>
            typed.ScalarPatternOf(node) is not null || AstWalk.Children(node).Any(child => Holds(child, typed));
        return match.Arms.Any(arm => Holds(arm.Pattern, typed));
    }

    public static IReadOnlyList<(MatchArm Arm, int Index)> LiveArms(
        MatchExpr match, bool subjectIsBoolean, ModuleAnalysis? analysis)
    {
        if (match is null) throw new System.ArgumentNullException(nameof(match));
        var decided = DecisionOf(match, analysis);
        var effective = subjectIsBoolean || decided.SubjectIsBoolean;
        return effective == decided.SubjectIsBoolean
            ? analysis is null ? LiveArms(match) : LiveArms(match, analysis)
            : LiveArmsUnder(match, decided with { SubjectIsBoolean = effective }, analysis, typed: null);
    }

    private static System.Collections.ObjectModel.ReadOnlyCollection<(MatchArm Arm, int Index)> LiveArmsUnder(
        MatchExpr match,
        MatchDecision decided,
        ModuleAnalysis? analysis,
        BoundFacts? typed)
    {
        Work.Value?.Computed(match.Arms.Count);
        var live = new List<(MatchArm Arm, int Index)>();
        var cached = typed is null && decided == DecisionOf(match, analysis);
        var closingIndex = cached
            ? ClosingArmIndexFor(match, analysis)
            : ComputeClosingArmIndex(match, decided, typed is null ? analysis : null, typed);
        var handling = decided.Handling;
        var valueClosingIndex = cached ? ValueClosingArmIndex(match, analysis) : ComputeValueClosingArmIndex(match, decided);
        var redundantNumeric = cached
            ? RedundantNumericArmIndices(match, analysis)
            : ComputeRedundantNumericArmIndices(match, decided);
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

    internal static StrongBox<int> ClosingArmIndexResult(MatchExpr match) =>
        ClosingIndices.GetValue(match, static current =>
            new StrongBox<int>(ComputeClosingArmIndex(current, Recorded(current), analysis: null, typed: null)));

    public static int ClosingArmIndex(MatchExpr match) => ClosingArmIndexResult(match).Value;

    public static int ClosingArmIndexFor(MatchExpr match, ModuleAnalysis? analysis) =>
        analysis is not { IsTyping: false }
        ? ClosingArmIndex(match)
        : TypedClosingIndices.GetValue(match, static _ => new())
            .GetValue(analysis, _ => new StrongBox<int>(
                ComputeClosingArmIndex(match, DecisionOf(match, analysis), analysis, typed: null))).Value;

    public static int ClosingRowIndex(TableExpr table, ModuleAnalysis? analysis)
    {
        if (table is null) throw new System.ArgumentNullException(nameof(table));
        return analysis is null
            ? TableClosingIndices.GetValue(table, static current =>
                new StrongBox<int>(ComputeClosingRowIndex(current, analysis: null))).Value
            : TypedTableClosingIndices.GetValue(table, static _ => new())
                .GetValue(analysis, _ => new StrongBox<int>(ComputeClosingRowIndex(table, analysis))).Value;
    }

    public static IReadOnlyList<(TableRow Row, int Index)> LiveRows(TableExpr table, ModuleAnalysis? analysis)
    {
        var closing = ClosingRowIndex(table, analysis);
        var live = new List<(TableRow Row, int Index)>();
        for (var i = 0; i < table.Rows.Count && (closing < 0 || i <= closing); i++)
            live.Add((table.Rows[i], i));
        return live.AsReadOnly();
    }

    public static bool RowMatchesEveryValue(TableExpr table, int index, ModuleAnalysis? analysis)
    {
        var domains = TableColumnDomains(table, analysis);
        var row = table.Rows[index];
        return row.Patterns.Count == domains.Count
            && row.Patterns.Select((pattern, i) => IsWildcardColumn(domains[i], pattern, analysis)).All(wildcard => wildcard);
    }

    private static List<CoverageDomain> TableColumnDomains(TableExpr table, ModuleAnalysis? analysis) =>
        table.InputVars
            .Select((input, i) => ColumnDomain(analysis is { IsTyping: false }
                ? analysis.Facts.TypeOf(input) is { } type ? TransitionAnalyzer.CoverageDomainOf(type, analysis) : null
                : table.ColumnCoverageDomains?[i] as CoverageDomain))
            .ToList();

    private static CoverageDomain ColumnDomain(CoverageDomain? domain) =>
        domain is { Kind: not CoverageKind.Union } closable ? closable : CoverageDomain.Open;

    internal static IReadOnlyList<(TableRow Row, int Index)> LiveRowsDuringTyping(
        TableExpr table, IReadOnlyList<BoundType?> columns, ModuleAnalysis analysis, BoundFacts typed)
    {
        var domains = table.InputVars
            .Select((_, i) => ColumnDomain(i < columns.Count && columns[i] is { } type
                ? TransitionAnalyzer.CoverageDomainOf(type, analysis)
                : null))
            .ToList();
        var closing = ClosingRowIndexOver(table, domains, analysis: null, typed);
        var live = new List<(TableRow Row, int Index)>();
        for (var i = 0; i < table.Rows.Count && (closing < 0 || i <= closing); i++)
            live.Add((table.Rows[i], i));
        return live;
    }

    private static int ComputeClosingRowIndex(TableExpr table, ModuleAnalysis? analysis) =>
        ClosingRowIndexOver(table, TableColumnDomains(table, analysis), analysis, typed: null);

    private static int ClosingRowIndexOver(
        TableExpr table, List<CoverageDomain> domains, ModuleAnalysis? analysis, BoundFacts? typed)
    {
        Work.Value?.Computed(table.Rows.Count);
        var rows = new List<(IReadOnlyList<AstNode?> Patterns, int Index)>();
        for (var i = 0; i < table.Rows.Count; i++)
            if (table.Rows[i].Patterns.Count == domains.Count)
                rows.Add(([.. table.Rows[i].Patterns], i));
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

    public static ReadOnlyIndexSet RedundantNumericArmIndices(MatchExpr match) =>
        RedundantNumericIndices.GetValue(match, static current => ComputeRedundantNumericArmIndices(current, Recorded(current)));

    public static ReadOnlyIndexSet RedundantNumericArmIndices(MatchExpr match, ModuleAnalysis? analysis) =>
        analysis is not { IsTyping: false }
            ? RedundantNumericArmIndices(match)
            : TypedRedundantNumericIndices.GetValue(match, static _ => new())
                .GetValue(analysis, _ => ComputeRedundantNumericArmIndices(match, DecisionOf(match, analysis)));

    private static ReadOnlyIndexSet ComputeRedundantNumericArmIndices(MatchExpr current, MatchDecision decided)
        {
            Work.Value?.Computed(current.Arms.Count);
            if (ParsedNumericArmsOf(current, decided) is not { } parsed)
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

    private static decimal? NumericLiteralConstant(AstNode pattern) =>
        UnwrapPattern(pattern) is LiteralExpr
            ? NumericConstant(pattern)
            : null;

    private static ParsedNumericArms? ParsedNumericArmsOf(MatchExpr match, MatchDecision decided)
    {
        if (decided.Coverage is not { Kind: CoverageKind.Integer or CoverageKind.Decimal or CoverageKind.Rational } domain)
            return null;
        var parsed = ParsedNumericRows.GetValue(match, current => Parse(current, domain.Kind));
        return parsed.Kind == domain.Kind ? parsed : Parse(match, domain.Kind);

        static ParsedNumericArms Parse(MatchExpr current, CoverageKind kind)
        {
            Work.Value?.Computed(current.Arms.Count);
            return new ParsedNumericArms(kind, current.Arms
                .Select(arm => NumericRangeOf(kind, arm.Pattern)).ToArray());
        }
    }

    public static int ValueClosingArmIndex(MatchExpr match) =>
        ValueClosingIndices.GetValue(match, static current =>
            new StrongBox<int>(ComputeValueClosingArmIndex(current, Recorded(current)))).Value;

    public static int ValueClosingArmIndex(MatchExpr match, ModuleAnalysis? analysis) =>
        analysis is not { IsTyping: false }
            ? ValueClosingArmIndex(match)
            : TypedValueClosingIndices.GetValue(match, static _ => new())
                .GetValue(analysis, _ => new StrongBox<int>(
                    ComputeValueClosingArmIndex(match, DecisionOf(match, analysis)))).Value;

    private static int ComputeValueClosingArmIndex(MatchExpr match, MatchDecision decided)
    {
        Work.Value?.Computed(match.Arms.Count);
        var handling = decided.Handling;
        if (handling is null) return -1;
        var booleanSuccess = SuccessIsBoolean(decided, handling);
        var sawTrue = false;
        var sawFalse = false;
        for (var i = 0; i < match.Arms.Count; i++)
        {
            if (match.Arms[i].Guard is not null) continue;
            var pattern = match.Arms[i].Pattern;
            if (RejectionSites.ValueBinding(handling, pattern) is not null)
                return i;
            if (booleanSuccess && pattern is LiteralExpr { Kind: LiteralKind.Boolean } literal)
            {
                sawTrue |= string.Equals(literal.RawValue, "true", System.StringComparison.Ordinal);
                sawFalse |= string.Equals(literal.RawValue, "false", System.StringComparison.Ordinal);
                if (sawTrue && sawFalse)
                    return i;
            }
        }
        return -1;
    }

    private static bool SuccessIsBoolean(MatchDecision decided, RejectionHandling handling) =>
        decided.SubjectIsBoolean
        || (handling.SuccessAliasHops == 0
            && string.Equals(handling.Success.Name, "Boolean", System.StringComparison.Ordinal));

    private static int ComputeClosingArmIndex(
        MatchExpr match, MatchDecision decided, ModuleAnalysis? analysis, BoundFacts? typed)
    {
        Work.Value?.Computed(match.Arms.Count);
        var handled = decided.Handling is not null;
        var subjectIsBoolean = !handled && decided.SubjectIsBoolean;
        var patterns = new List<(AstNode Pattern, int Index)>();
        var parsedNumeric = !handled ? ParsedNumericArmsOf(match, decided) : null;
        var numericKind = parsedNumeric?.Kind;
        var numericCover = numericKind is null ? null : new List<NumericCell>();
        var immediateCloser = -1;
        for (var i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];
            if (arm.Guard is not null)
                continue;

            if (HirReader.IsWildcard(arm.Pattern) || !handled && HirReader.TopBinder(arm.Pattern) is not null)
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

    public static IEnumerable<(MatchArm Arm, int Index)> ReachablePrefix(
        MatchExpr match, ModuleAnalysis? analysis)
    {
        var decided = DecisionOf(match, analysis);
        for (int i = 0; i < match.Arms.Count; i++)
        {
            yield return (match.Arms[i], i);
            if (match.Arms[i].Guard is null
                && (HirReader.IsWildcard(match.Arms[i].Pattern)
                    || decided.Handling is null
                       && (HirReader.TopBinder(match.Arms[i].Pattern) is not null
                           || decided.SubjectIsScalar
                              && IsTotalScalarMemberPattern(match.Arms[i].Pattern, decided.Coverage, analysis))))
                yield break;
        }
    }

    public static string? VariantName(AstNode pattern) => pattern switch
    {
        // A lowercase name binds and names no variant (#1241, D16).
        IdentifierExpr id when id.Name != "_" && !HirReader.IsValueName(id.Name) => id.Name,
        BindingPattern binding => VariantName(binding.Case),
        TypeCasePattern typeCase => UnionCases.NameOf(typeCase.Type),
        QualifiedIdentifierExpr q when q.Parts.Count >= 1 => q.Parts[^1],
        CallExpr call => VariantName(call.Target),
        ConstructExpr { Type: { TypeArgs.Count: > 0 } written } => UnionCases.NameOf(written),
        ConstructExpr ctor => ctor.Type.Name.Split('.')[^1],
        _ => null
    };

    public static bool IsTotalVariantPattern(AstNode pattern) => pattern switch
    {
        IdentifierExpr id => id.Name != "_" && !HirReader.IsValueName(id.Name),
        BindingPattern binding => IsTotalVariantPattern(binding.Case),
        TypeCasePattern => true,
        QualifiedIdentifierExpr => true,
        CallExpr call => call.Arguments.All(IsBindingSubPattern) && IsTotalVariantPattern(call.Target),
        ConstructExpr ctor => ctor.Assignments.All(a => a is FieldAssignment fa && IsBindingSubPattern(fa.Value)),
        _ => false
    };

    private static bool IsBindingSubPattern(AstNode node) =>
        node is IdentifierExpr id && (id.Name == "_" || HirReader.IsValueName(id.Name));

    internal enum CoverageGap
    {
        None,

        NamesNoVariant,

        Guarded,

        ConstrainedField,
    }

    public static (string? Variant, CoverageGap Gap) ArmCoverage(MatchArm arm)
    {
        if (arm is null) throw new System.ArgumentNullException(nameof(arm));
        var variant = VariantName(arm.Pattern);
        if (variant is null) return (null, CoverageGap.NamesNoVariant);
        if (arm.Guard is not null) return (variant, CoverageGap.Guarded);
        return IsTotalVariantPattern(arm.Pattern)
            ? (variant, CoverageGap.None)
            : (variant, CoverageGap.ConstrainedField);
    }

    public static string? FullyCoveredVariant(MatchArm arm)
    {
        var (variant, gap) = ArmCoverage(arm);
        return gap == CoverageGap.None ? variant : null;
    }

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

    private struct ClosureEvidence
    {
        private bool _true;
        private bool _false;
        private bool _totalSome;
        private bool _none;

        public bool HasNestedOption { readonly get; private set; }

        public void Add(AstNode pattern)
        {
            switch (pattern)
            {
                case SomeExpr { Value: IdentifierExpr payload } when IsBindingSubPattern(payload):
                    _totalSome = true;
                    break;
                case BindingPattern binding:
                    Add(binding.Case);
                    break;
                case SomeExpr { Value: SomeExpr or NoneExpr or ConstructExpr { OptionAliasWrap: true } }:
                    HasNestedOption = true;
                    break;
                case NoneExpr:
                    _none = true;
                    break;
                case LiteralExpr { Kind: LiteralKind.Boolean } lit
                    when string.Equals(lit.RawValue, "true", System.StringComparison.Ordinal):
                    _true = true;
                    break;
                case LiteralExpr { Kind: LiteralKind.Boolean } lit
                    when string.Equals(lit.RawValue, "false", System.StringComparison.Ordinal):
                    _false = true;
                    break;
            }
        }

        public readonly bool ClosesBoolean => _true && _false;

        public readonly bool ClosesOption => _totalSome && _none;

    }

    internal delegate IReadOnlyList<CoverageField>? PayloadResolver(string variant);

    public static HashSet<string> CoveredVariants(
        MatchExpr match, PayloadResolver? payloadOf = null, ModuleAnalysis? analysis = null)
    {
        if (match is null) throw new System.ArgumentNullException(nameof(match));

        var covered = new HashSet<string>(System.StringComparer.Ordinal);
        Dictionary<string, List<MatchArm>>? constrained = null;

        foreach (var arm in match.Arms)
        {
            var (variant, gap) = ArmCoverage(arm);
            if (variant is null) continue;
            if (gap == CoverageGap.None) { covered.Add(variant); continue; }
            if (gap != CoverageGap.ConstrainedField || payloadOf is null) continue;

            constrained ??= new Dictionary<string, List<MatchArm>>(System.StringComparer.Ordinal);
            if (!constrained.TryGetValue(variant, out var arms))
                constrained[variant] = arms = new List<MatchArm>();
            arms.Add(arm);
        }

        if (constrained is null) return covered;

        foreach (var entry in constrained)
        {
            if (covered.Contains(entry.Key)) continue;
            if (payloadOf!(entry.Key) is not { Count: > 0 } fields) continue;
            if (CoversProduct(fields, entry.Value.Select(a => a.Pattern).ToList(), analysis))
                covered.Add(entry.Key);
        }

        return covered;
    }

    private static AstNode? SubPatternAt(
        AstNode pattern, IReadOnlyList<CoverageField> fields, int index)
    {
        switch (HirReader.CaseOf(pattern))
        {
            case CallExpr call:
                return index < call.Arguments.Count ? call.Arguments[index] : null;
            case ConstructExpr ctor:
                foreach (var assignment in ctor.Assignments)
                {
                    if (assignment is FieldAssignment { Path.Count: 1 } fa
                        && string.Equals(fa.Path[0], fields[index].Name, System.StringComparison.Ordinal))
                        return fa.Value;
                }
                return null;
            default:
                return null;
        }
    }

    private static bool CoversProduct(
        IReadOnlyList<CoverageField> fields, IReadOnlyList<AstNode> patterns, ModuleAnalysis? analysis,
        BoundFacts? typed = null)
    {
        var rows = patterns
            .Select(pattern => (IReadOnlyList<AstNode?>)fields.Select((_, i) => SubPatternAt(pattern, fields, i)).ToList())
            .ToList();
        return CoversColumns(fields.Select(f => f.Domain).ToList(), rows, analysis, typed);
    }

    private static bool CoversColumns(
        List<CoverageDomain> domains,
        List<IReadOnlyList<AstNode?>> rows,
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
        CoverageDomain domain, IReadOnlyList<AstNode> patterns, ModuleAnalysis? analysis,
        BoundFacts? typed = null) =>
        CoversColumns(
            [domain],
            patterns.Select(pattern => (IReadOnlyList<AstNode?>)new AstNode?[] { pattern }).ToList(),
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
        CoverageDomain domain, AstNode? written, ModuleAnalysis? analysis,
        BoundFacts? typed = null)
    {
        if (written is null) return true;
        var pattern = UnwrapPattern(written);
        return HirReader.IsWildcard(pattern)
            || IsBindingSubPattern(pattern)
            || (domain.Kind is CoverageKind.Open or CoverageKind.Boolean
                    or CoverageKind.Integer or CoverageKind.Decimal or CoverageKind.Rational
                && IsTotalScalarMemberPattern(pattern, domain, analysis, typed));
    }

    private static bool IsTotalScalarMemberPattern(
        AstNode pattern, CoverageDomain? domain, ModuleAnalysis? analysis,
        BoundFacts? typed = null)
    {
        var @case = HirReader.CaseOf(pattern);
        var table = typed ?? analysis?.Facts;
        return table?.ScalarPatternOf(@case) is { Scalar.Type.Name: var recorded }
            && (domain?.Scalar is not { } scalar
                || string.Equals(recorded, scalar, System.StringComparison.Ordinal))
            && ScalarMemberPatterns.MatchesEveryValue(@case, table);
    }

    private static IReadOnlyList<AstNode?> Tail(IReadOnlyList<AstNode?> row) => row.Skip(1).ToList();

    private static List<IReadOnlyList<AstNode?>> DefaultMatrix(
        CoverageDomain domain,
        IReadOnlyList<IReadOnlyList<AstNode?>> rows,
        ModuleAnalysis? analysis,
        BoundFacts? typed = null) =>
        rows.Where(row => IsWildcardColumn(domain, row[0], analysis, typed)).Select(Tail).ToList();

    private static bool NamesConstructor(
        CoverageDomain domain, AstNode? written, string constructor, ModuleAnalysis? analysis,
        BoundFacts? typed = null)
    {
        if (written is null || IsWildcardColumn(domain, written, analysis, typed)) return false;
        var pattern = PeelOptionAlias(UnwrapPattern(written));
        return domain.Kind switch
        {
            CoverageKind.Boolean => pattern is LiteralExpr { Kind: LiteralKind.Boolean } literal
                && string.Equals(literal.RawValue, constructor, System.StringComparison.Ordinal),
            CoverageKind.Option => constructor == "Some" ? pattern is SomeExpr : pattern is NoneExpr,
            CoverageKind.Union => (domain.IsProduct && pattern is ConstructExpr)
                || string.Equals(VariantName(pattern), constructor, System.StringComparison.Ordinal),
            _ => false,
        };
    }

    private static AstNode PeelOptionAlias(AstNode pattern)
    {
        while (pattern is ConstructExpr { OptionAliasWrap: true, Assignments: [{ Path: ["Value"] } wrapped] })
            pattern = UnwrapPattern(wrapped.Value);
        return pattern;
    }

    private static List<IReadOnlyList<AstNode?>> Specialize(
        CoverageDomain domain,
        CoverageConstructor constructor,
        IReadOnlyList<IReadOnlyList<AstNode?>> rows,
        ModuleAnalysis? analysis,
        BoundFacts? typed = null)
    {
        var specialized = new List<IReadOnlyList<AstNode?>>();
        foreach (var row in rows)
        {
            if (IsWildcardColumn(domain, row[0], analysis, typed))
            {
                specialized.Add(Enumerable.Repeat<AstNode?>(null, constructor.Fields.Count)
                    .Concat(row.Skip(1)).ToList());
                continue;
            }
            if (!NamesConstructor(domain, row[0], constructor.Name, analysis, typed)) continue;

            var pattern = PeelOptionAlias(UnwrapPattern(row[0]!));
            IEnumerable<AstNode?> fields = domain.Kind switch
            {
                CoverageKind.Option when pattern is SomeExpr some => [some.Value],
                CoverageKind.Union => constructor.Fields.Select((_, index) =>
                    SubPatternAt(pattern, constructor.Fields, index)),
                _ => [],
            };
            specialized.Add(fields.Concat(row.Skip(1)).ToList());
        }
        return specialized;
    }

    private readonly record struct NumericCell(
        decimal Lower, bool LowerInclusive, decimal Upper, bool UpperInclusive);

    private sealed record ParsedNumericArms(
        CoverageKind Kind, IReadOnlyList<NumericCell?> Ranges);

    private static NumericCell? NumericRangeOf(CoverageKind kind, AstNode written)
    {
        var pattern = UnwrapPattern(written);
        var (minimum, maximum) = NumericBounds(kind);
        if (pattern is LiteralExpr && NumericConstant(pattern) is { } literal)
            return literal >= minimum && literal <= maximum && InsideRationalBounds(kind, pattern, literal)
                ? new NumericCell(literal, true, literal, true)
                : null;
        if (ComparisonPatterns.AsLeadingOperatorPattern(pattern) is not { } comparison
            || NumericConstant(comparison.Operand) is not { } boundary
            || !InsideRationalBounds(kind, comparison.Operand, boundary))
            return null;
        return comparison.Operator switch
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

    private static bool InsideRationalBounds(CoverageKind kind, AstNode written, decimal value)
    {
        if (kind != CoverageKind.Rational) return true;
        if (value <= decimal.MinValue || value >= decimal.MaxValue) return false;
        var node = UnwrapPattern(written);
        var magnitude = value;
        while (node is UnaryExpr { Operator: "-", Operand: var operand })
        {
            node = UnwrapPattern(operand);
            magnitude = -magnitude;
        }
        return node is not LiteralExpr { Kind: LiteralKind.Decimal } literal
            || Trulic.Runtime.Rational.ParseExact(literal.RawValue.Replace("_", ""))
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
        IReadOnlyList<IReadOnlyList<AstNode?>> rows,
        ModuleAnalysis? analysis,
        BoundFacts? typed = null)
    {
        var parsed = rows.Select(row => (
            Row: row,
            Wildcard: IsWildcardColumn(domain, row[0], analysis, typed),
            Range: row[0] is { } pattern ? NumericRangeOf(domain.Kind, pattern) : null)).ToList();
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

    private static decimal? NextDecimal(decimal value)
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

    private static decimal? NumericConstant(AstNode pattern)
    {
        pattern = UnwrapPattern(pattern);
        if (pattern is UnaryExpr { Operator: "-", Operand: var operand }
            && NumericConstant(operand) is { } unsigned)
            return CanonicalNumericZero(-unsigned);
        if (pattern is LiteralExpr { Kind: LiteralKind.Decimal } decimalLiteral
            && decimal.TryParse(decimalLiteral.RawValue.Replace("_", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var decimalValue))
            return CanonicalNumericZero(decimalValue);
        if (pattern is LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.HexByte } integerLiteral
            && TransitionAnalyzer.IntegerLiteralValue(integerLiteral, negative: false, integerLiteral.RawValue) is { } integer
            && integer >= new System.Numerics.BigInteger(decimal.MinValue)
            && integer <= new System.Numerics.BigInteger(decimal.MaxValue))
            return (decimal)integer;
        return ComparisonPatterns.AsLeadingOperatorPattern(pattern) is { Operand: var comparisonOperand }
            ? NumericConstant(comparisonOperand)
            : null;
    }

    private static decimal CanonicalNumericZero(decimal value) => value == 0m ? 0m : value;

    private static AstNode UnwrapPattern(AstNode pattern) =>
        pattern is BindingPattern binding ? UnwrapPattern(binding.Case) : HirReader.CaseOf(pattern);

    public static bool ClosedByUnguardedArms(
        MatchExpr match,
        IReadOnlyCollection<string>? subjectVariants,
        bool subjectIsBoolean,
        PayloadResolver? payloadOf = null,
        System.Func<string, string>? caseName = null,
        CoverageDomain? subjectDomain = null,
        ModuleAnalysis? analysis = null)
    {
        var decided = DecisionOf(match, analysis);
        subjectIsBoolean |= decided.SubjectIsBoolean;

        var wantVariants = subjectVariants is { Count: > 0 };
        HashSet<string>? covered = null;

        var evidence = default(ClosureEvidence);

        for (var i = 0; i < match.Arms.Count; i++)
        {
            var arm = match.Arms[i];

            if (arm.Guard is not null)
                continue;

            if (HirReader.IsWildcard(arm.Pattern)
                || decided.Handling is null && HirReader.TopBinder(arm.Pattern) is not null)
                return true;

            if (decided.Handling is null
                && IsTotalScalarMemberPattern(arm.Pattern, subjectDomain ?? decided.Coverage, analysis))
                return true;

            if (wantVariants && FullyCoveredVariant(arm) is { } variant)
                (covered ??= new HashSet<string>(System.StringComparer.Ordinal)).Add(caseName?.Invoke(variant) ?? variant);

            // The SAME owner each payload field asks, one level up.
            evidence.Add(HirReader.CaseOf(arm.Pattern));
        }

        if (subjectDomain is not null
            && Covers(subjectDomain,
                match.Arms.Where(a => a.Guard is null).Select(a => a.Pattern).ToList(), analysis))
            return true;

        if (wantVariants && covered is not null && subjectVariants!.All(covered.Contains))
            return true;

        if (wantVariants && payloadOf is not null)
        {
            var jointly = CoveredVariants(match, payloadOf, analysis);
            if (caseName is not null)
                jointly = new HashSet<string>(jointly.Select(caseName), System.StringComparer.Ordinal);
            if (subjectVariants!.All(jointly.Contains))
                return true;
        }

        if (evidence.ClosesOption)
            return true;

        if (evidence.HasNestedOption && ClosesOptionLayers(UnguardedPatterns(match), top: true))
            return true;

        return subjectIsBoolean && evidence.ClosesBoolean;
    }

    private static IEnumerable<AstNode> UnguardedPatterns(MatchExpr match)
    {
        foreach (var arm in match.Arms)
            if (arm.Guard is null)
                yield return HirReader.CaseOf(arm.Pattern);
    }

    private static bool ClosesOptionLayers(IEnumerable<AstNode> patterns, bool top)
    {
        var none = false;
        var payloads = new List<AstNode>();
        foreach (var written in patterns)
        {
            var pattern = HirReader.CaseOf(written);
            while (!top && pattern is ConstructExpr { OptionAliasWrap: true, Assignments: [{ Path: ["Value"] } wrapped] })
                pattern = HirReader.CaseOf(wrapped.Value);
            switch (pattern)
            {
                case IdentifierExpr payload when !top && IsBindingSubPattern(payload):
                    return true;
                case NoneExpr:
                    none = true;
                    break;
                case SomeExpr some:
                    payloads.Add(some.Value);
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
    MatchArmSubsumption.CoverageDomain? Coverage);
