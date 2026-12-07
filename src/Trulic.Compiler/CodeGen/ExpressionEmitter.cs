using System.Collections.ObjectModel;
using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Translates Trulic AST expression/statement nodes to C# source text.
/// </summary>
public static partial class ExpressionEmitter
{
    /// <summary>
    /// Per-function branch-ID counter for #42 trace fingerprinting. Reset
    /// by <see cref="ResetBranchCounter"/> at the start of every emitted
    /// function body; incremented by IfStatement / MatchExpr emission so
    /// each branch site gets a unique 0-based ID in AST-traversal order
    /// — the same order <c>BranchSites.Enumerate</c> uses.
    /// <para>
    /// <c>ThreadStatic</c> rather than a threaded parameter to avoid
    /// changing the public emit signatures the source generator and
    /// CompileVerifyCommand already build against.
    /// </para>
    /// </summary>
    [System.ThreadStatic]
    private static int _branchIdCounter;

    /// <summary>
    /// Whether the emitter should inject branch-recording calls. Off by
    /// default; <see cref="FunctionEmitter"/> enables it when emitting
    /// the body of a function that has verify blocks.
    /// </summary>
    [System.ThreadStatic]
    private static bool _emitBranchTracking;

    [System.ThreadStatic]
    private static bool _productionEmit;

    /// <summary>When true, omits runtime verification instrumentation from emitted domain code.</summary>
    internal static bool IsProductionEmit => _productionEmit;

    internal static void SetProductionEmit(bool enabled) => _productionEmit = enabled;

    /// <summary>
    /// Resets the branch counter. Called by <see cref="FunctionEmitter"/> at
    /// the start of every function body when no project-wide id session is
    /// active (direct single-construct emission, tests).
    /// </summary>
    public static void ResetBranchCounter() => _branchIdCounter = 0;

    /// <summary>
    /// Whether a project-wide branch-id session is active. Inside a session
    /// the counter is NOT reset per function, so every id is unique across
    /// the whole emitted project. Source-level coverage depends on this: a
    /// verify row's recorded branch path includes branches fired inside
    /// callees, and per-function 0-based ids would let a callee's
    /// (branchId, outcome) pair alias the caller's and misattribute outcome
    /// coverage. Trace-distinctness (#42) is unaffected — it only compares
    /// hashes across rows of the same function.
    /// </summary>
    [System.ThreadStatic]
    private static bool _branchIdSessionActive;

    /// <summary>See <see cref="_branchIdSessionActive"/>.</summary>
    public static bool BranchIdSessionActive => _branchIdSessionActive;

    /// <summary>Starts a project-wide unique-branch-id session (counter reset once).</summary>
    public static void BeginBranchIdSession()
    {
        _branchIdSessionActive = true;
        _branchIdCounter = 0;
    }

    /// <summary>Ends the project-wide branch-id session.</summary>
    public static void EndBranchIdSession() => _branchIdSessionActive = false;

    internal static int GetBranchIdCounter() => _branchIdCounter;

    internal static void SetBranchIdCounter(int value) => _branchIdCounter = value;

    /// <summary>Enables / disables branch-tracking emission.</summary>
    public static void SetBranchTrackingEnabled(bool enabled) => _emitBranchTracking = enabled;

    /// <summary>Whether branch-tracking emission is currently enabled — for
    /// callers that must suspend and restore it around a sub-emission.</summary>
    public static bool BranchTrackingEnabled => _emitBranchTracking;

    private static int NextBranchId() => _branchIdCounter++;

    internal static int RecordTransitionOutcome(AstNode node, BranchSiteKind kind)
    {
        var id = NextBranchId();
        BranchTableCollector.Record(new EmittedBranchSite(id, kind, node.Location,
            [new BranchOutcome(0, node.Location, node.End)]));
        return id;
    }

    internal static string EmitTransitionGuard(AstNode guard) => EmitGuard(guard);

    /// <summary>
    /// Registers a match's decision point with the branch-table collector —
    /// shared by the statement and expression lowerings so both report the
    /// same (branchId → arm body span) shape for coverage. The span is the
    /// body's: the pattern and guard run whenever the match tries the arm.
    /// </summary>
    private static void RecordMatchSite(int branchId, MatchExpr match, IReadOnlyList<(MatchArm Arm, int Index)> liveArms) =>
        BranchTableCollector.Record(new EmittedBranchSite(branchId, BranchSiteKind.Match, match.Location,
            [.. liveArms.Select(a => new BranchOutcome(a.Index, a.Arm.Body.Location, a.Arm.Body.End))]));

    /// <summary>
    /// The match arms actually emitted, dropping statically-unreachable ones.
    /// Delegates to the shared
    /// <see cref="Analysis.MatchArmSubsumption.LiveArms"/> so emission, the
    /// TRULIC2086 analyzer, and the verification-obligation counters all reason
    /// over the same arm set.
    /// </summary>
    private static IReadOnlyList<(MatchArm Arm, int Index)> LiveArms(MatchExpr match) =>
        _typeAnalysis is { } analysis
            ? Analysis.MatchArmSubsumption.LiveArms(match, analysis)
            : Analysis.MatchArmSubsumption.LiveArms(match);

    /// <summary>
    /// The originating <c>.trulic</c> source path for the function body
    /// currently being emitted, or <c>null</c> when source mapping is off.
    /// When set, statement emission maps user code with <c>#line N "path"</c>
    /// directives and resets injected instrumentation with <c>#line default</c>
    /// (#344), so runtime faults and Roslyn diagnostics on the emitted C#
    /// resolve to the <c>.trulic</c> line rather than the generated file.
    /// <para>
    /// <c>ThreadStatic</c> for the same reason as <see cref="_emitBranchTracking"/> —
    /// it avoids threading a new parameter through every emit signature. Set and
    /// reset (to <c>null</c>) by <see cref="FunctionEmitter"/> around each body.
    /// </para>
    /// </summary>
    [System.ThreadStatic]
    private static string? _sourceFile;

    /// <summary>Sets (or clears, with <c>null</c>) the source path for <c>#line</c> mapping.</summary>
    public static void SetSourceFile(string? path) => _sourceFile = path;

    /// <summary>
    /// A <c>#line N "path"</c> directive (with trailing newline) pointing at a
    /// statement's source location, or empty when mapping is off or the
    /// location is non-positive. A synthetic / desugared node can carry a
    /// <c>Line</c> of 0 (default location); <c>#line 0</c> is invalid C# and
    /// would break Roslyn, so such nodes simply inherit the prevailing mapping.
    /// </summary>
    private static string LineDirective(SourceLocation location, string indent) =>
        _sourceFile is null || location.Line <= 0
            ? string.Empty
            : $"{indent}#line {location.Line} \"{EscapeLinePath(_sourceFile)}\"\n";

    /// <summary>
    /// A <c>#line default</c> directive (with trailing newline) that resets line
    /// mapping back to the generated file for the following synthetic /
    /// instrumentation lines, or empty when mapping is off.
    /// <para>
    /// <c>#line hidden</c> would be wrong here: it only suppresses debugger
    /// sequence points and leaves the prior <c>#line N "file.trulic"</c> mapping
    /// in effect for compiler diagnostics, so a Roslyn error in emitted
    /// scaffolding would be misattributed to a user <c>.trulic</c> line.
    /// <c>#line default</c> restores the generated file's own numbering, so
    /// synthetic code claims no <c>.trulic</c> location for diagnostics either (#344).
    /// </para>
    /// </summary>
    public static string ResetLineMapping(string indent) =>
        _sourceFile is null ? string.Empty : $"{indent}#line default\n";

    /// <summary>
    /// Whether each body statement stores its source line in the enclosing
    /// call frame's <c>__line</c> before it runs (#1281), so a call's
    /// body-entry record names the statement it left from.
    /// <see cref="FunctionEmitter"/> sets it around a body it records.
    /// </summary>
    [System.ThreadStatic]
    private static bool _recordStatementLines;

    /// <summary>Turns <see cref="_recordStatementLines"/> on or off.</summary>
    internal static void SetStatementLineRecording(bool enabled) => _recordStatementLines = enabled;

    /// <summary>
    /// The opening of the call that records how a call left (#1281), up to
    /// its value argument (<c>VerificationContext.Exited&lt;…&gt;(__call,
    /// __stage, __line, </c>), or null when the body being emitted returns
    /// from no recording frame. <see cref="FunctionEmitter"/> sets it around a
    /// body whose <c>return</c>s leave the function itself, so each one leaves
    /// through the record call in the function's own method: one stack frame
    /// per function, under its own name.
    /// </summary>
    [System.ThreadStatic]
    private static string? _returnExitOpen;

    /// <summary>Sets <see cref="_returnExitOpen"/>; null turns it off.</summary>
    internal static void SetReturnExit(string? open) => _returnExitOpen = open;

    /// <summary><paramref name="value"/> as a <c>return</c> statement's
    /// operand: through the record call when the body returns from a recording
    /// frame (<see cref="_returnExitOpen"/>), else as it is.</summary>
    internal static string ReturnOperand(string value) =>
        _returnExitOpen is null ? value : $"{_returnExitOpen}{value})";

    /// <summary>The <c>__line</c> store for a statement at
    /// <paramref name="location"/>, or empty when lines are not recorded.</summary>
    private static string StatementLineStore(SourceLocation location, string indent) =>
        _recordStatementLines && location.Line > 0
            ? $"{ResetLineMapping(indent)}{indent}__line = {location.Line};\n"
            : string.Empty;

    private static string EscapeLinePath(string path) =>
        path.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string RecordBranchCall(int branchId, int outcomeId, string indent) =>
        _emitBranchTracking
            ? $"{ResetLineMapping(indent)}{indent}{EmittedTypeNames.VerificationContext}.RecordBranch({branchId}, {outcomeId});\n"
            : string.Empty;

    internal static string EmitCheckCondition(AstNode condition) => EmitGuard(condition, BranchSiteKind.Check);

    private static string EmitCondition(AstNode condition) =>
        condition is BinaryExpr { Operator: "&&" or "||" }
            ? EmitGuard(condition, BranchSiteKind.Condition)
            : Emit(condition);

    /// <summary>
    /// Emits a match-arm <c>when</c> guard, instrumented so its outcome is
    /// part of the trace fingerprint (#403). A guard is its own decision
    /// point: it gets one branch id, and every leaf of its
    /// <c>&amp;&amp;</c>/<c>||</c> spine — the operands CC counts — reports
    /// an outcome (<c>2i</c> false / <c>2i+1</c> true for leaf <c>i</c>)
    /// through <c>VerificationContext.RecordGuard</c>, which returns the leaf
    /// value unchanged so short-circuiting is untouched.
    /// <para>
    /// Each side of each leaf is an outcome a verify row owes (TRULIC3005,
    /// #302), so the guard is recorded per leaf, not once per arm.
    /// Because a guard is evaluated while probing an arm the row may not
    /// take, its site is gated by the enclosing decision chain rather than by
    /// the arm — see <c>TrulicCoverage</c>.
    /// </para>
    /// </summary>
    private static string EmitGuard(AstNode guard, BranchSiteKind kind = BranchSiteKind.Guard)
    {
        if (!_emitBranchTracking)
            return Emit(guard);

        // Allocated before the leaves so any decision nested inside a leaf
        // gets a larger id, matching the if / match / table convention.
        var guardBranchId = NextBranchId();
        var leaves = GuardLeaves(guard);
        BranchTableCollector.Record(new EmittedBranchSite(guardBranchId, kind, guard.Location,
        [
            .. leaves.SelectMany((leaf, i) => new[]
            {
                new BranchOutcome(2 * i, leaf.Location, leaf.End),
                new BranchOutcome((2 * i) + 1, leaf.Location, leaf.End),
            }),
        ]));

        var leafIndex = 0;
        return EmitGuardSpine(guard, guardBranchId, ref leafIndex);
    }

    /// <summary>
    /// The operands of a guard's top-level <c>&amp;&amp;</c>/<c>||</c> spine,
    /// in evaluation order. Exactly the leaves
    /// <c>CyclomaticComplexity.CountBranchingInCondition</c> stops at, so the
    /// recorded outcome paths and the CC charge are derived from one
    /// decomposition — a boolean operator under a <c>!</c> or inside a call
    /// argument is a leaf to both.
    /// </summary>
    internal static List<AstNode> GuardLeaves(AstNode guard)
    {
        var leaves = new List<AstNode>();
        CollectGuardLeaves(guard, leaves);
        return leaves;
    }

    private static void CollectGuardLeaves(AstNode node, List<AstNode> leaves)
    {
        if (node is BinaryExpr { Operator: "&&" or "||" } bin)
        {
            CollectGuardLeaves(bin.Left, leaves);
            CollectGuardLeaves(bin.Right, leaves);
            return;
        }
        leaves.Add(node);
    }

    /// <summary>
    /// Rebuilds the guard expression with each spine leaf wrapped in its
    /// outcome recording. Leaf emission keeps branch tracking on, so a
    /// decision nested inside a leaf (a <c>match</c> in a guard operand) is
    /// recorded like any other.
    /// </summary>
    private static string EmitGuardSpine(AstNode node, int branchId, ref int leafIndex)
    {
        if (node is BinaryExpr { Operator: "&&" or "||" } bin)
        {
            var left = EmitGuardSpine(bin.Left, branchId, ref leafIndex);
            var right = EmitGuardSpine(bin.Right, branchId, ref leafIndex);
            return $"({left} {CommonEmitter.MapOperator(bin.Operator)} {right})";
        }

        var falseOutcome = 2 * leafIndex;
        leafIndex++;
        return EmittedTypeNames.VerificationContext + ".RecordGuard("
            + $"{branchId}, {falseOutcome}, {falseOutcome + 1}, {Emit(node)})";
    }

    /// <summary>
    /// Whether an expression lowers to C# with no natural type of its own —
    /// <c>None</c> in any of its AST spellings (dedicated node, bare
    /// identifier, literal), or an if-expression whose both sides are
    /// typeless. Such expressions rely on the surrounding context's target
    /// type, so generic wrappers cannot infer from them.
    /// </summary>
    private static bool IsUntypedNone(AstNode node) => node switch
    {
        NoneExpr => true,
        IdentifierExpr { Name: "None" } => true,
        LiteralExpr { Kind: LiteralKind.None } => true,
        IfExpr ife => IsUntypedNone(ife.ThenBranch) && IsUntypedNone(ife.ElseBranch),
        _ => false,
    };

    /// <summary>
    /// Emits an expression-position outcome value with branch recording:
    /// switch-expression arm bodies, table row results, and if-expression
    /// branches. The bool-returning recorder guards the value, so the
    /// recording adds no type of its own: the outcome keeps exactly the type
    /// the uninstrumented value had, and C# infers nothing (#1241).
    /// </summary>
    private static string EmitRecordedOutcome(
        int branchId, int outcomeId, AstNode body, Func<AstNode, string>? emitBody = null)
    {
        var emitted = (emitBody ?? Emit)(body);
        if (!_emitBranchTracking) return emitted;
        return $"({EmittedTypeNames.VerificationContext}.RecordBranchTaken({branchId}, {outcomeId}) ? {emitted} : default!)";
    }

    /// <summary>
    /// Whether the emitter should inject binding-recording calls (#344). Enabled
    /// by <see cref="FunctionEmitter"/> for functions under verification, the
    /// same set that gets branch instrumentation.
    /// </summary>
    [System.ThreadStatic]
    private static bool _emitBindingTracking;

    /// <summary>Per-function binding-ID counter, assigned in emission (AST) order.</summary>
    [System.ThreadStatic]
    private static int _bindingIdCounter;

    /// <summary>Enables / disables binding-tracking emission.</summary>
    public static void SetBindingTrackingEnabled(bool enabled) => _emitBindingTracking = enabled;

    /// <summary>Resets the per-function binding-ID counter.</summary>
    public static void ResetBindingCounter() => _bindingIdCounter = 0;

    private static int NextBindingId() => _bindingIdCounter++;

    /// <summary>
    /// Field declarations of every visible shape/entity, keyed by simple type
    /// name — the target-type source for construct-expression field coercion
    /// (#502). Set per emit by <see cref="CSharpEmitter"/>; <c>null</c> (e.g.
    /// in isolated emitter tests) simply disables the coercion. Thread-static
    /// for the same reason as the flags above.
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>>? _constructFieldTypes;

    /// <summary>Sets (or clears) the shape/entity field registry used to
    /// coerce construct-expression field values to their declared types.</summary>
    public static void SetConstructFieldTypes(
        IReadOnlyDictionary<string, IReadOnlyList<FieldDecl>>? fieldsByTypeName) =>
        _constructFieldTypes = fieldsByTypeName;

    /// <summary>
    /// The string literals a comparison target-types against its other operand
    /// (#794), and those an intrinsic argument slot target-types (#1115),
    /// keyed by source location.
    /// <c>Analysis.ScalarLiteralOperands.EmitMaps</c> builds it from the
    /// REWRITTEN module, which is the tree this emitter lowers.
    /// <see cref="EmitBinary"/> and <see cref="Emit"/> read it.
    /// <para>
    /// Keyed by location rather than by node. The rewrites between analysis and
    /// emission rebuild nodes, so reference identity does not survive. Two
    /// literals cannot share one location.
    /// </para>
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyDictionary<SourceLocation, string>? _literalOperandTypes;

    /// <summary>Registers the map above. Null clears it.</summary>
    public static void SetScalarLiteralOperandTypes(
        IReadOnlyDictionary<SourceLocation, string>? typesByLocation) =>
        _literalOperandTypes = typesByLocation;

    /// <summary>
    /// The literal SPELLINGS the module carries, keyed by the call's source
    /// location (ADR-0029). <c>Instant("…")</c> and its siblings.
    /// <c>Analysis.ScalarLiteralOperands.EmitMaps</c> builds it, because that
    /// method can resolve names. A module that DECLARES
    /// <c>pure LocalDateTime(t: String)</c> owns that call, and this emitter cannot
    /// tell the two apart.
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyDictionary<SourceLocation, string>? _literalSpellings;

    /// <summary>Registers the map above. Null clears it.</summary>
    public static void SetScalarLiteralSpellings(
        IReadOnlyDictionary<SourceLocation, string>? typesByLocation) =>
        _literalSpellings = typesByLocation;

    /// <summary>
    /// The time-component members the module carries, keyed by the site
    /// <c>Analysis.TemporalMembers</c> found them at (#795, ADR-0029). The
    /// value is the C# shape the member lowers to.
    /// <para>
    /// A member's lowering depends on its RECEIVER's type, and this emitter
    /// resolves no names. So the analysis tier answers, exactly as it does for
    /// a literal spelling.
    /// </para>
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.TemporalMembers.Site, string>? _temporalMembers;

    /// <summary>Registers the map above. Null clears it.</summary>
    public static void SetTemporalMemberShapes(
        IReadOnlyDictionary<Analysis.TemporalMembers.Site, string>? shapesBySite) =>
        _temporalMembers = shapesBySite;

    internal static void AddTemporalMemberShapes(
        Analysis.Binding.ExpressionRoot root, Analysis.ModuleAnalysis analysis)
    {
        _temporalMembers = Merged(_temporalMembers,
            Analysis.TemporalMembers.Collect(root, analysis).Select(pair => (pair.Key, pair.Value.Shape)));
        _temporalMembers = Merged(_temporalMembers,
            Analysis.TemporalRejectionSites.InRoot(root, analysis)
                .Where(site => site.Decision.NarrowedBy is not null)
                .Select(site => (Analysis.TemporalRejectionSites.LocationOf(site.Call), site.Decision.Shape)));
    }

    /// <summary>A copy of <paramref name="current"/> with <paramref name="added"/>
    /// written over it, for a root the emitter builds after the module's maps
    /// are set.</summary>
    private static Dictionary<TKey, TValue> Merged<TKey, TValue>(
        IReadOnlyDictionary<TKey, TValue>? current, IEnumerable<(TKey Key, TValue Value)> added)
        where TKey : notnull
    {
        var merged = current?.ToDictionary(pair => pair.Key, pair => pair.Value) ?? [];
        foreach (var (key, value) in added)
            merged[key] = value;
        return merged;
    }

    /// <summary>
    /// The error union each REJECTING time member at a site produces (#797).
    /// Its shape lowers to a <c>Result&lt;T, E&gt;</c>, so the statement
    /// emitters below unwrap it exactly as they unwrap a call to a rejecting
    /// function — a `let` binds the value and returns the error, and a `return`
    /// passes the whole result through.
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.TemporalMembers.Site, string>? _temporalRejects;

    /// <summary>Registers the map above. Null clears it.</summary>
    public static void SetTemporalMemberRejections(
        IReadOnlyDictionary<Analysis.TemporalMembers.Site, string>? unionsBySite) =>
        _temporalRejects = unionsBySite;

    /// <summary>
    /// The C# a member on a <c>Bytes</c> receiver lowers to, at the sites
    /// <c>Analysis.BytesMembers</c> found them. A byte string's truncations
    /// give a byte string back, and the collection lowering gives a list — so
    /// the receiver's TYPE decides, and this emitter resolves no names. The
    /// analysis tier answers, exactly as it does for a time member.
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.BytesMembers.Site, string>? _bytesMembers;

    /// <summary>Registers the map above. Null clears it.</summary>
    public static void SetBytesMemberShapes(
        IReadOnlyDictionary<Analysis.BytesMembers.Site, string>? shapesBySite) =>
        _bytesMembers = shapesBySite;

    /// <summary>Adds the byte-string members of one emitter-built root that
    /// resolved to a shape.</summary>
    internal static void AddBytesMemberShapes(
        IReadOnlyDictionary<Analysis.BytesMembers.Site, Analysis.BytesMembers.Found> found) =>
        _bytesMembers = Merged(_bytesMembers, found
            .Where(pair => pair.Value.Shape is not null)
            .Select(pair => (pair.Key, pair.Value.Shape!)));

    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.IntrinsicOperations.Site, Analysis.IntrinsicOperations.Found>?
        _intrinsicOperations;

    internal static void SetIntrinsicOperations(
        IReadOnlyDictionary<Analysis.IntrinsicOperations.Site, Analysis.IntrinsicOperations.Found>? operations) =>
        _intrinsicOperations = operations;

    /// <summary>Adds the intrinsic operations of one emitter-built root.</summary>
    internal static void AddIntrinsicOperations(
        IReadOnlyDictionary<Analysis.IntrinsicOperations.Site, Analysis.IntrinsicOperations.Found> operations) =>
        _intrinsicOperations = Merged(_intrinsicOperations, operations.Select(pair => (pair.Key, pair.Value)));

    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType>?
        _numericListElementTargets;

    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType>?
        _expressionTypes;

    [System.ThreadStatic]
    private static Analysis.ModuleAnalysis? _typeAnalysis;

    internal static void SetNumericListElementTargets(
        IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType>? targets) =>
        _numericListElementTargets = targets;

    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType>? _patternExpressionTypes;

    internal static void SetExpressionTypes(
        Analysis.ModuleAnalysis? analysis,
        IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType>? types,
        IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType>? patternTypes = null)
    {
        _patternExpressionTypes = patternTypes;
        _typeAnalysis = analysis;
        _expressionTypes = types;
    }

    internal static void AddExpressionTypes(
        IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundType> types) =>
        _expressionTypes = Merged(_expressionTypes, types.Select(pair => (pair.Key, pair.Value)));

    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, string>? _boundTypeNamespaces;

    internal static void SetBoundTypeNamespaces(
        IReadOnlyDictionary<string, string>? namespaces) =>
        _boundTypeNamespaces = namespaces;

    private static Analysis.IntrinsicOperations.Found? IntrinsicOperationOf(AstNode node)
    {
        if (_intrinsicOperations is not { } operations)
            return null;
        return operations.TryGetValue(
            new Analysis.IntrinsicOperations.Site(node.Location, node.End), out var exact)
            ? exact
            : null;
    }

    /// <summary>The C# shape this node lowers to as a member on a byte string,
    /// or null when it names none.</summary>
    private static string? BytesShapeOf(AstNode node) =>
        _bytesMembers is { } shapes
        && shapes.TryGetValue(
            new Analysis.BytesMembers.Site(node.Location, node.End), out var shape)
            ? shape
            : null;

    /// <summary>
    /// The receiver a byte string's member hangs off, for either spelling the
    /// site map records. A receiver rooted in a value is a member access; a
    /// receiver that IS a bare name — a field inside its own shape's
    /// <c>check</c> — parses as a two-segment qualified name.
    /// <para>
    /// This resolves no name. The site map answers only where the analysis
    /// tier decided the head is a value in scope, so reading the head here
    /// reads a decision already made rather than making one.
    /// </para>
    /// </summary>
    private static AstNode? BytesReceiverOf(AstNode target) => target switch
    {
        MemberAccessExpr member => member.Object,
        QualifiedIdentifierExpr { Parts.Count: 2 } qualified =>
            new IdentifierExpr(qualified.Parts[0], qualified.Location),
        _ => null,
    };

    /// <summary>The error union this node's conversion rejects with, or null
    /// when it names no rejecting member.</summary>
    private static string? TemporalRejectsOf(AstNode node) =>
        _temporalRejects is { } unions
        && unions.TryGetValue(
            new Analysis.TemporalMembers.Site(node.Location, node.End, 0), out var union)
            ? union
            : null;

    [System.ThreadStatic]
    private static string? _rejectsSourceName;

    internal static void SetRejectsSourceName(string? name) => _rejectsSourceName = name;

    /// <summary>The C# shape this node's <paramref name="segment"/> lowers to,
    /// or null when the segment names no time component.</summary>
    private static string? TemporalShapeOf(AstNode node, int segment) =>
        _temporalMembers is { } shapes
        && shapes.TryGetValue(
            new Analysis.TemporalMembers.Site(node.Location, node.End, segment), out var shape)
            ? shape
            : null;

    private static string FormatTemporal(string shape, string receiver, string? argument = null) =>
        string.Format(
            System.Globalization.CultureInfo.InvariantCulture, shape, receiver, argument ?? "");

    /// <summary>
    /// The BUILT-IN names this module OWNS and lands in C# under (#795). The
    /// module's own declarations and every direct import are read for that
    /// answer. A <c>union DayOfWeek</c> rejected by TRULIC2003, or imported from
    /// another invalid module, remains the downstream owner. Its variants emit
    /// against the declared union rather than the runtime type. A <c>trait</c>
    /// or a <c>tag</c> of the name takes a
    /// different C# name. The emitted <c>DayOfWeek</c> there still reads the
    /// runtime type.
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyCollection<string>? _namesOwnedInCSharp;

    /// <summary>Registers the set above. Null clears it.</summary>
    public static void SetBuiltInNamesOwnedInCSharp(IReadOnlyCollection<string>? names) =>
        _namesOwnedInCSharp = names;

    /// <summary>The C# name of a variant owner, declining for a name this
    /// module owns in C#.</summary>
    private static string MapVariantOwner(string ownerName) =>
        _variantOwnerCSharpNames is not null
        && _variantOwnerCSharpNames.TryGetValue(ownerName, out var resolved)
            ? resolved
            : CommonEmitter.MapVariantOwner(ownerName, _namesOwnedInCSharp);

    [System.ThreadStatic]
    private static Dictionary<string, string>? _variantOwnerCSharpNames;

    internal static void SetVariantOwnerCSharpNames(Dictionary<string, string>? names) =>
        _variantOwnerCSharpNames = names;

    /// <summary>
    /// Builds emitted owner spellings from the variant index's declaration
    /// identities. A visible alias can unfold to a union that its consumer did
    /// not import by name, so resolving the union again in the consumer scope
    /// loses the identity the alias walk already established. An alias's,
    /// shape's or entity's inline rejections are owned by its type too, so a
    /// pattern over one spells that type as a union's case spells its union.
    /// </summary>
    internal static Dictionary<string, string> BuildVariantOwnerCSharpNames(
        Analysis.VariantDomainIndex index) =>
        index.Domains
            .Concat(index.AliasRejections)
            .Select(domain => domain.Name)
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(
                name => name,
                name => (index.DomainOf(name) ?? index.AliasRejectionsOf(name))?.DeclaringModule is { } declaringModule
                    ? CommonEmitter.ResolveEmissionTypeName(declaringModule, name)
                    : CommonEmitter.ResolveTypeName(name),
                StringComparer.Ordinal);

    [System.ThreadStatic]
    private static IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundAliasCall>?
        _aliasCalls;

    internal static void SetAliasCalls(
        IReadOnlyDictionary<Analysis.Binding.ExpressionTypes.ExpressionSite, Analysis.BoundAliasCall>? calls) =>
        _aliasCalls = calls;

    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, string>? _declaredTypeNames;

    internal static void SetDeclaredTypeNames(IReadOnlyDictionary<string, string>? names) =>
        _declaredTypeNames = names;

    [System.ThreadStatic]
    private static IReadOnlyCollection<Analysis.Binding.ValueHeadedQualifiedNames.Site>?
        _valueHeadedQualifiedNames;

    internal static void SetValueHeadedQualifiedNames(
        IReadOnlyCollection<Analysis.Binding.ValueHeadedQualifiedNames.Site>? sites) =>
        _valueHeadedQualifiedNames = sites;

    /// <summary>Adds one emitter-built path whose head is a value, such as an
    /// <c>is { … }</c> path rooted at its subject's local (#1353).</summary>
    internal static void AddValueHeadedQualifiedName(Analysis.Binding.ValueHeadedQualifiedNames.Site site) =>
        _valueHeadedQualifiedNames = new HashSet<Analysis.Binding.ValueHeadedQualifiedNames.Site>(
            _valueHeadedQualifiedNames ?? []) { site };

    [System.ThreadStatic]
    private static IReadOnlyCollection<Analysis.Binding.ValueHeadedQualifiedNames.Site>?
        _builtInHeadedQualifiedNames;

    /// <summary>The sites whose head is the built-in type it spells, from
    /// <see cref="Analysis.Binding.BuiltInHeadedQualifiedNames"/>. Null when no
    /// module context is set, as in an emitter test that emits one expression;
    /// the spelling then answers.</summary>
    internal static void SetBuiltInHeadedQualifiedNames(
        IReadOnlyCollection<Analysis.Binding.ValueHeadedQualifiedNames.Site>? sites) =>
        _builtInHeadedQualifiedNames = sites;

    /// <summary>Whether a compile-time constructor or value may lower at
    /// <paramref name="path"/>: its head must be the built-in, not a value or a
    /// function of that spelling (#706).</summary>
    private static bool HeadIsTheBuiltIn(QualifiedIdentifierExpr path) =>
        _builtInHeadedQualifiedNames is not { } sites
        || sites.Contains(new(path.Location, path.End, path.Parts[0]));

    /// <summary>The scalar this call spells a literal of, or null.</summary>
    private static (string TypeName, LiteralExpr Literal)? LiteralSpellingOf(CallExpr call) =>
        _literalSpellings is { } spellings
        && spellings.TryGetValue(call.Location, out var typeName)
        && call.Arguments.Count == 1
        && call.Arguments[0] is LiteralExpr { Kind: LiteralKind.String } literal
            ? (typeName, literal)
            : null;

    /// <summary>The alias hops above <paramref name="target"/> from the shared
    /// module analysis; a single element when an isolated emitter test has no
    /// analysis.</summary>
    private static List<TypeRef> AliasChain(TypeRef target) =>
        _typeAnalysis?.BindType(target) is { } bound
        && _typeAnalysis.ResolveBaseType(bound) is { } resolved
            ? resolved.AliasPath.Select(hop => hop.Type).ToList()
            : [target];

    /// <summary>
    /// The names an emitted value may be LIFTED into: the one-hop aliases
    /// visible to the module being emitted. A lift needs only the outermost
    /// name, and the cast it emits reads the alias's own declared conversion.
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyCollection<string>? _liftableAliases;

    /// <summary>Registers the set above. Null clears it.</summary>
    public static void SetLiftableAliases(IReadOnlyCollection<string>? names) =>
        _liftableAliases = names;

    /// <summary>
    /// The cast that lifts an emitted value INTO a one-hop alias. The alias
    /// carries an implicit conversion from its base, which a target-typed
    /// position takes on its own; an INFERRED position (a manifest's
    /// <c>var __expected = …</c>) has no target to trigger it, so the value
    /// stays at the base type and never equals an alias-typed actual. A longer
    /// chain already spells every hop in <c>EmitCoerced</c>.
    /// </summary>
    public static string EmitAliasLift(string expr, TypeRef? declaredType) =>
        declaredType is { TypeArgs.Count: 0 } named
        && _liftableAliases is { } liftable
        && liftable.Contains(named.Name)
        && AliasChain(declaredType) is { Count: <= 2 }
            ? $"({CommonEmitter.ResolveType(declaredType)})({expr})"
            : expr;

    /// <summary>
    /// Reads <paramref name="expr"/> through every hop of <paramref name="declaredType"/>,
    /// including its terminal representation. C# cannot chain an alias conversion
    /// and a numeric widening in one cast.
    /// </summary>
    public static string EmitAliasHopsDown(string expr, TypeRef? declaredType)
    {
        if (declaredType is null) return expr;
        var chain = AliasChain(declaredType);
        for (var i = 1; i < chain.Count; i++)
            expr = $"({CommonEmitter.ResolveType(chain[i])})({expr})";
        return expr;
    }

    /// <summary>
    /// Clears the module-scoped thread-static registries, releasing the module
    /// AST and bound-site maps they hold. Each top-level emitter owns one
    /// enumeration; <see cref="CodeGenPipeline.EmitProject"/> also clears them
    /// after the complete project as a final lifecycle guard.
    /// </summary>
    public static void ClearRegistries()
    {
        _constructFieldTypes = null;
        _literalOperandTypes = null;
        _literalSpellings = null;
        _temporalMembers = null;
        _temporalRejects = null;
        _variantFactories = null;
        _variantCalls = null;
        _ambiguousBareVariantNames = null;
        _importedTypesByQualifier = null;
        _hiddenTypesByQualifier = null;
        _calleeCapabilities = null;
        _enclosingCapabilities = null;
        _calleeParams = null;
        _visibleRejects = null;
        _emittingDomains = null;
        _emittingScope = null;
        _emittingModuleName = null;
        _callerChannels = null;
        _callerIsUnion = false;
        _landingEmitted = false;
        _lambdaDepth = 0;
        _visibleEmits = null;
        _hoisted = null;
        _ownEmits = null;
        _intentsBagInScope = false;
        _calleeParamsFromBuild = null;
        _aliasCalls = null;
        _declaredTypeNames = null;
        _variantOwnerCSharpNames = null;
        _valueHeadedQualifiedNames = null;
        _builtInHeadedQualifiedNames = null;
        _bytesMembers = null;
        _intrinsicOperations = null;
        _numericListElementTargets = null;
        _expressionTypes = null;
        _patternExpressionTypes = null;
        _typeAnalysis = null;
        _boundTypeNamespaces = null;
        _namesOwnedInCSharp = null;
        _liftableAliases = null;
        _sourceBindingNames = null;
    }

    /// <summary>Test hook: true when every module-scoped registry is cleared.</summary>
    internal static bool RegistriesCleared =>
        _patternExpressionTypes is null
        && _constructFieldTypes is null
        && _literalOperandTypes is null
        && _literalSpellings is null
        && _temporalMembers is null
        && _temporalRejects is null
        && _variantFactories is null
        && _variantCalls is null
        && _ambiguousBareVariantNames is null
        && _importedTypesByQualifier is null
        && _hiddenTypesByQualifier is null
        && _calleeCapabilities is null
        && _enclosingCapabilities is null
        && _calleeParams is null
        && _visibleRejects is null
        && _emittingDomains is null
        && _emittingModuleName is null
        && _callerChannels is null
        && !_callerIsUnion
        && _visibleEmits is null
        && _hoisted is null
        && _ownEmits is null
        && !_intentsBagInScope
        && _calleeParamsFromBuild is null
        && _aliasCalls is null
        && _declaredTypeNames is null
        && _variantOwnerCSharpNames is null
        && _valueHeadedQualifiedNames is null
        && _builtInHeadedQualifiedNames is null
        && _bytesMembers is null
        && _intrinsicOperations is null
        && _numericListElementTargets is null
        && _expressionTypes is null
        && _typeAnalysis is null
        && _boundTypeNamespaces is null
        && _namesOwnedInCSharp is null
        && _liftableAliases is null
        && _sourceBindingNames is null;

    /// <summary>The declared type of <paramref name="fieldName"/> on the
    /// visible shape/entity <paramref name="typeName"/>, or <c>null</c>.</summary>
    internal static TypeRef? LookupFieldType(string typeName, string fieldName) =>
        _constructFieldTypes is not null
        && _constructFieldTypes.TryGetValue(typeName, out var fields)
            ? fields.FirstOrDefault(f => f.Name == fieldName)?.Type
            : null;

    internal static string ResolveBaseType(TypeRef type)
    {
        if (_typeAnalysis?.BindType(type) is { } bound
            && _typeAnalysis.ResolveBaseType(bound) is { } resolved)
        {
            return CommonEmitter.SpellBoundType(resolved.Base, BoundTypeNamespace);
        }
        return CommonEmitter.ResolveType(type);
    }

    /// <summary>The C# type of the value <paramref name="node"/> emits, read
    /// from the typed table (#1241), else <see cref="UntypedFragment"/>: a
    /// node the table records as <c>Error</c> (a refused program a test emits
    /// to show the host refuses it too), a node a rewrite builds that the
    /// table holds no entry for, and a fragment emitted with no table at all.
    /// The no-inference gate refuses the spelling in every program of its
    /// corpus.</summary>
    internal static string EmittedTypeOf(AstNode node)
    {
        var bound = _typeAnalysis?.Typed.TypeOf(node) ?? SourceTypeOf(node);
        // A branch returns its owner's member before a composite channel wraps it.
        if (bound?.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: "ValidationError" }
            && Analysis.Binding.ResultFlow.Branches(node) && _callerChannels is { IsEmpty: false } channels)
            return channels.Groups is [{ IsAliasRejection: true } owner] ? GroupTypeName(owner) : "object";
        return bound is not null ? CommonEmitter.ResolveType(bound) : UntypedFragment;
    }

    /// <summary>The one spelling of a type the emitter could not read: the
    /// host infers it, which the no-inference gate refuses in any program
    /// its corpus emits.</summary>
    internal const string UntypedFragment = "var";

    /// <summary>The emitted type arguments of <paramref name="node"/>'s type
    /// when the table types it as an instantiation of a generic union (#744,
    /// C5); empty when it has none, is untyped or is another declaration.</summary>
    internal static IReadOnlyList<string> UnionTypeArgumentsOf(AstNode node) =>
        _typeAnalysis?.Typed.TypeOf(node) is { TypeArguments.Count: > 0 } bound
            && !bound.TypeArguments.Any(a => a.Identity is Analysis.BoundTypeIdentity.TypeParameter)
            && _typeAnalysis.DeclarationOf(bound)?.Declaration is UnionDecl
            ? bound.TypeArguments.Select(CommonEmitter.ResolveType).ToList()
            : [];

    /// <summary>The declared slot at the instance the binder pinned for the
    /// row, or the declared slot when the row has no pinned instance.</summary>
    internal static TypeRef? AtRowInstance(AstNode call, TypeRef? slot)
    {
        if (slot is null || _typeAnalysis is not { } analysis
            || analysis.Typed.TypeOf(call) is not { TypeArguments.Count: > 0 } instance
            || instance.TypeArguments.Any(a => a.Identity is Analysis.BoundTypeIdentity.TypeParameter)
            || analysis.BindType(slot) is not { } declared)
            return slot;
        return analysis.Instantiated(declared, instance).Type;
    }

    /// <summary>Whether <paramref name="value"/>, from the table, is lowered
    /// at <paramref name="target"/>: its type fills the slot, or is the same
    /// kind of built-in (a list literal at a list of another width). True
    /// where either is unknown.</summary>
    internal static bool FillsSlot(AstNode value, TypeRef target) =>
        _typeAnalysis is not { } analysis
        || analysis.Typed.TypeOf(value) is not { } type
        || analysis.BindType(target) is not { } slot
        || analysis.ValueFitsSlot(type, slot)
        || InstancesOfOneDeclaration(type, slot, analysis) && Analysis.Binding.ConversionLattice.StoredLands(type, slot, analysis)
        || (analysis.ResolveBaseType(type)?.Base.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: var kind }
            && analysis.ResolveBaseType(slot)?.Base.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: var slotKind }
            && (string.Equals(kind, slotKind, StringComparison.Ordinal)
                || Analysis.Binding.ConversionLattice.IsNumeric(kind) && Analysis.Binding.ConversionLattice.IsNumeric(slotKind)));

    internal static (string Raw, string RawType, string AliasType)? EmitAliasExpectation(
        AstNode value, TypeRef targetType)
    {
        if (_typeAnalysis?.BindType(targetType) is not { } bound
            || _typeAnalysis.ResolveBaseType(bound) is not { AliasHops: > 0 } resolved)
        {
            return null;
        }
        string? widened = null;
        if (SourceTypeOf(value) is { } source
            && Analysis.Binding.ConversionLattice.HasNumericComparisonValue(source, _typeAnalysis)
            && Analysis.Binding.ConversionLattice.ComparisonJoin(source, resolved.Base, _typeAnalysis) is { } common)
        {
            if (!Analysis.Binding.ConversionLattice.StoredLands(common, resolved.Base, _typeAnalysis))
                return null;
            // A stored container of a narrower number joins at the alias's
            // base and is compared there, so its elements widen as they do at
            // a comparison with no alias (EmitComparisonValue).
            if (!IsListBuilder(value)
                && Analysis.Binding.ExpressionTypes.IsStoredContainer(source, _typeAnalysis)
                && !Analysis.Binding.ConversionLattice.StoredLands(source, resolved.Base, _typeAnalysis))
                widened = EmitComparisonValue(value, source, resolved.Base);
        }
        // The value is built at the alias's base and the expectation wraps it
        // in the alias, so the landing spelled is the one at the alias the
        // typing pass checked, not a landing at the base of its own.
        var node = value is ExprStatement { Expression: var statement } ? statement : value;
        var spelled = SpelledConversions;
        var before = spelled?.Count ?? 0;
        var raw = widened ?? EmitCoerced(value, resolved.Base, typeUntypedNone: true);
        if (spelled is not null && SourceTypeOf(value) is { } landed)
        {
            for (var i = spelled.Count - 1; i >= before; i--)
                if (ReferenceEquals(spelled[i].Node, node)) spelled.RemoveAt(i);
            var recorded = _typeAnalysis.Typed.ConversionChecked(node, landed, bound);
            spelled.Add(new SpelledConversion(node, landed, bound,
                recorded ?? Analysis.Binding.ConversionLattice.Between(landed, bound, _typeAnalysis),
                recorded is not null, _typeAnalysis));
        }
        return (
            raw,
            CommonEmitter.ResolveType(resolved.Base),
            CommonEmitter.SpellBoundType(bound, BoundTypeNamespace));
    }

    /// <summary>The staged inputs, each with the C# type it is declared
    /// at, and the lift over them.</summary>
    internal sealed record StagedConstructExpectation(
        IReadOnlyList<(string Type, string Expression)> Inputs,
        string Lift);

    /// <summary>
    /// Evaluates authored expectation leaves once before the refusal guard and
    /// leaves only generated target conversions in <see cref="StagedConstructExpectation.Lift"/>.
    /// <c>AliasExpectationRefusalE2ETests</c> covers nested containers and
    /// owner-resolved variant construction at this boundary.
    /// </summary>
    internal static StagedConstructExpectation? StageConstructExpectation(
        ConstructExpr construct, TypeRef targetType, string inputPrefix)
    {
        var inputs = new List<(string Type, string Expression)>();
        var hasAliasLanding = false;
        // The condition under which the branch now emitted is selected. An
        // authored value in a branch is evaluated only when its branch is.
        string? selected = null;

        string Stage(string expression, string type)
        {
            var name = inputPrefix + inputs.Count;
            inputs.Add((type, selected is null ? expression : $"({selected} ? {expression} : default)"));
            return name;
        }

        string Branch(string condition, AstNode branch, TypeRef? target)
        {
            var outer = selected;
            selected = outer is null ? condition : $"({outer} && {condition})";
            var lifted = Value(branch is ExprStatement statement ? statement.Expression : branch, target);
            selected = outer;
            return lifted;
        }

        string Value(AstNode value, TypeRef? target)
        {
            if (value is ConstructExpr nested)
                return EmitConstruct(nested, Value);
            // A list in a branch: the condition is authored and staged, and
            // only the selected branch is evaluated and converted. Whether
            // the value builds a list is asked of the value, whatever its
            // kind (IsListBuilder); the kind then picks the lowering.
            var buildsAList = target is not null && IsListBuilder(value);
            if (buildsAList && value is IfExpr conditional)
            {
                var condition = Stage(Emit(conditional.Condition), "bool");
                var thenValue = Branch(condition, conditional.ThenBranch, target);
                var elseValue = Branch($"!{condition}", conditional.ElseBranch, target);
                return $"({condition} ? {thenValue} : {elseValue})";
            }
            if (buildsAList && value is MatchExpr match
                && match.Arms.All(arm => !BindsAName(arm.Pattern)
                    && Analysis.RejectionSites.ValueBinding(match.Handling, arm.Pattern) is null))
            {
                var arm = Stage(EmitArmSelector(match), "int");
                var arms = LiveArms(match)
                    .Select(live => (live.Index, Value: Branch($"{arm} == {live.Index}", live.Arm.Body, target)))
                    .ToList();
                var chosen = $"throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\")";
                for (var i = arms.Count - 1; i >= 0; i--)
                    chosen = $"({arm} == {arms[i].Index} ? {arms[i].Value} : {chosen})";
                return chosen;
            }
            if (target is not null
                && _typeAnalysis is { } analysis
                && analysis.BindType(target) is { } bound
                && analysis.ResolveBaseType(bound) is { } resolved)
            {
                if (IsListBuilder(value)
                    && resolved.Base is
                    {
                        Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" },
                        TypeArguments: [var listElement],
                    }
                    && EmitListAtSlot(
                        value, bound,
                        node => Value(node, listElement.Type),
                        node => Stage(Emit(node), EmittedTypeOf(node))) is { } liftedList)
                {
                    hasAliasLanding |= resolved.AliasHops > 0;
                    return liftedList;
                }

                if (value is SomeExpr some
                    && resolved.Base is
                    {
                        Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" },
                        TypeArguments.Count: 1,
                    } optionType)
                {
                    var element = optionType.TypeArguments[0];
                    var elementType = element.Type;
                    var elementCs = CommonEmitter.SpellBoundType(
                        element, BoundTypeNamespace);
                    var lifted = $"{EmittedTypeNames.Option}.Some<{elementCs}>("
                        + $"{Value(some.Value, elementType)})";
                    if (resolved.AliasHops > 0)
                    {
                        hasAliasLanding = true;
                        lifted = RewrapAlias(lifted, resolved);
                    }
                    return lifted;
                }

                if (value is CallExpr call
                    && IsVariantConstruction(call.Target))
                {
                    var emittedTarget = EmitCallTarget(call.Target);
                    if (ResolveVariantFactory(emittedTarget, call) is { } factory
                        && factory.Fields.Count == call.Arguments.Count)
                        return $"{emittedTarget}({VariantArguments(call, factory, Value)})";
                }

                if (resolved.AliasHops == 0)
                    return Stage(EmitCoerced(value, target, typeUntypedNone: true), CommonEmitter.ResolveType(target));

                if (Analysis.Binding.ExpressionTypes.AsNumericLiteral(value) is not null
                    && resolved.Base.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: var number }
                    && Analysis.Binding.ConversionLattice.IsNumeric(number))
                {
                    var captured = Stage(EmitCoercedCore(value, resolved.Base.Type, typeUntypedNone: true),
                        CommonEmitter.ResolveType(resolved.Base));
                    hasAliasLanding = true;
                    return RewrapAlias(captured, resolved);
                }
                if (SourceTypeOf(value) is { } source)
                {
                    if (Analysis.ModuleAnalysis.SameType(source, bound))
                        return Stage(Emit(value), CommonEmitter.ResolveType(source));
                    if (LandingAt(value, source, bound, analysis) is { } conversion
                        && conversion.TargetLandings.Count > 0)
                    {
                        var (read, readAt) = ReadForLanding(value, conversion);
                        var staged = Stage(read, CommonEmitter.ResolveType(readAt));
                        hasAliasLanding = true;
                        foreach (var landing in conversion.TargetLandings)
                        {
                            staged = $"({CommonEmitter.SpellBoundType(
                                landing, BoundTypeNamespace)})({staged})";
                        }
                        return staged;
                    }
                }

                var raw = Stage(EmitCoercedCore(
                    value, resolved.Base.Type, typeUntypedNone: true), CommonEmitter.ResolveType(resolved.Base));
                hasAliasLanding = true;
                return RewrapAlias(raw, resolved);
            }
            return Stage(EmitCoerced(value, target, typeUntypedNone: true),
                target is null ? EmittedTypeOf(value) : CommonEmitter.ResolveType(target));
        }

        var lifted = EmitConstruct(construct, Value);
        if (_typeAnalysis?.BindType(targetType) is { } outer
            && _typeAnalysis.ResolveBaseType(outer) is { AliasHops: > 0 } outerResolution
            && SourceTypeOf(construct) is { } source
            && !Analysis.ModuleAnalysis.SameType(source, outer)
            && LandingAt(construct, source, outer, _typeAnalysis) is { TargetLandings.Count: > 0 } conversion)
        {
            hasAliasLanding = true;
            foreach (var landing in conversion.TargetLandings)
            {
                lifted = $"({CommonEmitter.SpellBoundType(
                    landing, BoundTypeNamespace)})({lifted})";
            }
        }
        return hasAliasLanding ? new StagedConstructExpectation(inputs, lifted) : null;
    }

    /// <summary>Whether a pattern binds a name in a payload position, which an
    /// arm body may read.</summary>
    private static bool BindsAName(AstNode pattern) =>
        pattern is CallExpr or ConstructExpr or SomeExpr or BindingPattern;

    /// <summary>The index of the arm a <c>match</c> selects, or -1. Each
    /// pattern is emitted over the subject (<see cref="EmitPatternOver"/>),
    /// as the ordinary <c>match</c> lowering emits it.</summary>
    private static string EmitArmSelector(MatchExpr match)
    {
        var liveArms = LiveArms(match);
        var subject = EmitMatchSubject(match);
        if (CanEmitDirectBooleanSwitch(match, liveArms))
        {
            var arms = liveArms.Select(live =>
                $"{EmitArmPattern(match, live.Arm.Pattern)} => {live.Index}");
            return $"({subject} switch {{ {string.Join(", ", arms)} }})";
        }

        var subjectName = NextMatchTemp("subject");
        var sb = new StringBuilder();
        sb.Append("((global::System.Func<int>)(() => { ").Append(MatchSubjectType(match)).Append(' ').Append(subjectName)
            .Append(" = ").Append(subject).Append("; ");
        foreach (var (arm, index) in liveArms)
        {
            var (pattern, when) = EmitArm(() => EmitArmPattern(match, arm.Pattern), arm.Guard);
            sb.Append("{ if (").Append(IndependentArmTest(match, arm.Pattern, subjectName, pattern, when))
                .Append(") return ").Append(index).Append("; } ");
        }
        sb.Append("return -1; }))()");
        return sb.ToString();
    }

    private static bool CanEmitDirectBooleanSwitch(
        MatchExpr match, IReadOnlyList<(MatchArm Arm, int Index)> liveArms)
    {
        if (!match.SubjectIsBoolean || match.Handling is not null
            || match.Arms.Count != 2 || liveArms.Count != 2
            || liveArms.Any(item => item.Arm.Guard is not null))
            return false;
        var values = new HashSet<string>(liveArms
            .Select(item => item.Arm.Pattern)
            .OfType<LiteralExpr>()
            .Where(literal => literal.Kind == LiteralKind.Boolean)
            .Select(literal => literal.RawValue), StringComparer.Ordinal);
        return values.SetEquals(["true", "false"]);
    }

    private static string IndependentArmTest(
        MatchExpr match, AstNode sourcePattern, string subject, string pattern, string when)
    {
        var test = IndependentTest(match.Handling is not null, sourcePattern, subject, pattern);
        return when.Length == 0 ? test : $"{test} && ({when[6..]})";
    }

    /// <summary>The declared payload of a union / error variant: its owning
    /// type's name and its fields in declaration order. Named-record variant
    /// construction (ADR-0013) lowers to the emitted factory call, which takes
    /// the fields positionally in that order.</summary>
    public readonly record struct VariantFactory(string OwnerName, string VariantName, IReadOnlyList<FieldDecl> Fields);

    /// <summary>Every visible union/error variant, keyed by both its qualified
    /// name (<c>Owner.Variant</c>) and its bare name (<c>Variant</c>).</summary>
    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, VariantFactory>? _variantFactories;

    /// <summary>
    /// The capabilities each <c>contextual</c> callee in view declares
    /// (ADR-0011). <c>FunctionEmitter</c> appends one required parameter per
    /// declared capability, so a call site that emits the written arguments
    /// alone is a C# call with too few arguments — CS7036 on a program the
    /// analyzer accepts (#655).
    /// <para>
    /// Scoped to what the emitting module can SEE, not to the project. Two
    /// same-named functions both visible
    /// is rejected as ambiguous (TRULIC2003) before emit, so a first-wins map
    /// over one module's visible scope answers for the declaration the call
    /// actually resolves to.
    /// </para>
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, IReadOnlyList<string>>? _calleeCapabilities;

    /// <summary>
    /// The capabilities held by the enclosing function or transition block.
    /// <see cref="Analysis.CallCapabilityAnalyzer"/> refuses calls that need more.
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyCollection<string>? _enclosingCapabilities;

    /// <summary>Sets (or clears) the capability threading context for one
    /// emitted method.</summary>
    public static void SetCapabilityContext(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? calleeCapabilities,
        IReadOnlyCollection<string>? enclosingCapabilities)
    {
        _calleeCapabilities = calleeCapabilities;
        _enclosingCapabilities = enclosingCapabilities;
    }

    /// <summary>
    /// The declared parameter list of every callable in view, keyed by name —
    /// the coercion targets for a body call's arguments. A call argument used
    /// to be emitted through the untargeted <see cref="Emit"/>, so an
    /// all-integer-literal list took <see cref="EmitList"/>'s <c>long</c> pin
    /// against a <c>List&lt;Decimal&gt;</c> parameter (CS1503 on an
    /// analysis-clean program); the declared type routes it through the SAME
    /// <see cref="EmitCoerced"/> targeted path a verify row's inputs and a
    /// construct's fields already use. First declaration wins on a name
    /// collision, matching <see cref="_calleeCapabilities"/> — two same-named
    /// visible functions are already TRULIC2003 before emit.
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, IReadOnlyList<Ast.ParamDecl>>? _calleeParams;

    /// <summary>
    /// An error channel: the source type identity, and the module that declared it.
    /// <para>
    /// The source spelling alone is a name and not an identity
    /// — two modules may each declare <c>error E</c>, and those are different
    /// C# types that cannot carry each other's values. The declaring module is
    /// what separates them (<c>VariantDomain.DeclaringModule</c>, the same
    /// identity the variant owner uses).
    /// </para>
    /// </summary>
    private readonly record struct ErrorChannel(
        string TypeName, string? DeclaringModule, Analysis.ChannelSet? Channels = null);

    /// <summary>
    /// What each callable in <see cref="_calleeParams"/>' scope REJECTS with,
    /// keyed by the same name and won by the same first declaration — the
    /// companion <see cref="BuildCalleeParams(IEnumerable{ValueTuple{Ast.AstNode, Ast.ModuleDecl}}, Ast.ModuleDecl, IReadOnlyList{Ast.ModuleDecl}, IReadOnlyDictionary{string, Ast.ModuleDecl})"/>
    /// builds beside it. A total callee has no entry.
    /// <para>
    /// Each channel is resolved in the CALLEE'S OWN scope, which is the only
    /// scope that can name it: imports are not transitive, so a library
    /// rejecting with a type it imported names something the consumer never
    /// sees. Resolving it in the caller's scope answers for whatever that scope
    /// happens to call <c>E</c>, and handing one module's error into another's
    /// channel is CS1503 on a program analysis accepts.
    /// </para>
    /// </summary>
    [System.ThreadStatic]
    private static Dictionary<string, ErrorChannel>? _visibleRejects;

    /// <summary>
    /// The variant domains the EMITTING module can name, honouring selective
    /// imports — the scope its own <c>rejects</c> clause resolves in, and the
    /// caller's half of the channel comparison.
    /// </summary>
    [System.ThreadStatic]
    private static Analysis.VariantDomainIndex? _emittingDomains;

    /// <summary>The emitting module's rejection scope: its domains and the
    /// module prefixes it binds, so a written rejection owner resolves as
    /// analysis resolves it (<see cref="Analysis.RejectionHeads"/>).</summary>
    [ThreadStatic]
    private static Analysis.RejectionScope? _emittingScope;

    /// <summary>
    /// The parameter map <see cref="BuildCalleeParams"/> last produced, so
    /// <see cref="SetCalleeParams"/> can tell a built pair from a hand-supplied
    /// map. The rejects companion is only true of the scope it was built from;
    /// pairing them by identity makes that verifiable here instead of assumed
    /// at every call site.
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, IReadOnlyList<Ast.ParamDecl>>? _calleeParamsFromBuild;

    /// <summary>Sets (or clears) the callee parameter registry used to coerce
    /// call arguments to the callee's declared parameter types. A map this class
    /// did not build carries no channel registries, so a qualified target then
    /// declines rather than answering from a scope nothing vouches for.
    /// <para>
    /// BOTH halves of the channel comparison are dropped together. Leaving the
    /// emitting module's index behind would make the class doc's claim — that
    /// the registries can never describe different scopes — true only because
    /// the reader happens to check the other half first.
    /// </para>
    /// </summary>
    public static void SetCalleeParams(
        IReadOnlyDictionary<string, IReadOnlyList<Ast.ParamDecl>>? calleeParams)
    {
        _calleeParams = calleeParams;
        if (ReferenceEquals(calleeParams, _calleeParamsFromBuild))
            return;
        _visibleRejects = null;
        _emittingDomains = null;
        _emittingScope = null;
        _visibleEmits = null;
    }

    /// <summary>
    /// Builds the callee parameter registry from every function in
    /// <paramref name="scope"/> (the module first, then its imports),
    /// first-declaration-wins.
    /// <para>
    /// Without the declaring modules there is no rejects companion, so a
    /// qualified target declines. A caller that has the owners should use the
    /// overload that keeps them.
    /// </para>
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<Ast.ParamDecl>> BuildCalleeParams(
        IEnumerable<Ast.FunctionDecl> scope)
    {
        var map = new Dictionary<string, IReadOnlyList<Ast.ParamDecl>>(StringComparer.Ordinal);
        foreach (var fn in scope)
        {
            if (!map.ContainsKey(fn.Name))
                map[fn.Name] = fn.Params;
        }
        _visibleRejects = null;
        _emittingDomains = null;
        _emittingScope = null;
        _visibleEmits = null;
        _calleeParamsFromBuild = map;
        return map;
    }

    /// <summary>
    /// The same registry, plus the error channel each callable rejects with —
    /// built from one walk of <paramref name="scope"/>, so the two can never
    /// describe different scopes.
    /// <para>
    /// The owner rides along because a <c>rejects</c> clause resolves in the
    /// module that WROTE it. Each callee's channel is therefore looked up in
    /// its own module's domain index, and the emitting module's index answers
    /// for the caller's; comparing the two declaring modules is what tells a
    /// shared spelling from a shared type.
    /// </para>
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<Ast.ParamDecl>> BuildCalleeParams(
        IEnumerable<(Ast.AstNode Decl, Ast.ModuleDecl Owner)> scope,
        Ast.ModuleDecl emittingModule,
        IReadOnlyList<Ast.ModuleDecl>? allModules,
        IReadOnlyDictionary<string, Ast.ModuleDecl>? moduleLookup)
    {
        var map = new Dictionary<string, IReadOnlyList<Ast.ParamDecl>>(StringComparer.Ordinal);
        var rejects = new Dictionary<string, ErrorChannel>(StringComparer.Ordinal);
        var emits = new HashSet<string>(StringComparer.Ordinal);
        var domainsByModule = new Dictionary<string, Analysis.VariantDomainIndex>(StringComparer.Ordinal);
        // Each owner's inferred-emits map, the one `CSharpEmitter` shapes that
        // owner's declarations from — so "does this callee wrap in
        // DomainOutcome" is read where it was decided (#694).
        var emitsByModule = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);

        IReadOnlyDictionary<string, string> EmitsOf(Ast.ModuleDecl module)
        {
            if (!emitsByModule.TryGetValue(module.Name, out var inferred))
            {
                inferred = Analysis.IntentInferrer.InferEmits(module, allModules, moduleLookup);
                emitsByModule[module.Name] = inferred;
            }
            return inferred;
        }

        Analysis.VariantDomainIndex DomainsOf(Ast.ModuleDecl module)
        {
            if (!domainsByModule.TryGetValue(module.Name, out var index))
            {
                index = Analysis.VariantDomains.BuildIndex(module, allModules, moduleLookup);
                domainsByModule[module.Name] = index;
            }
            return index;
        }

        foreach (var (decl, owner) in scope)
        {
            if (decl is not Ast.FunctionDecl fn || map.ContainsKey(fn.Name))
                continue;
            map[fn.Name] = fn.Params;
            // The extern-aware reader, so a declared fault contract counts
            // exactly as the emitters count it.
            if (Analysis.ExternContracts.GetEffectiveRejects(fn) is { } declared)
            {
                var typeName = declared.Name;
                rejects[fn.Name] = new ErrorChannel(
                    typeName, DomainsOf(owner).DomainOf(typeName)?.DeclaringModule,
                    Analysis.RejectionChannels.Of(fn, DomainsOf(owner)));
            }
            if (EmitsOf(owner).ContainsKey(fn.Name))
                emits.Add(fn.Name);
        }

        _visibleRejects = rejects;
        _emittingDomains = DomainsOf(emittingModule);
        _emittingScope = new Analysis.RejectionScope(
            _emittingDomains,
            Analysis.ImportBindings.For(
                emittingModule,
                moduleLookup ?? (allModules is not null ? Analysis.UfcsRewriter.BuildModuleLookup(allModules) : null)));
        _emittingModuleName = emittingModule.Name;
        _visibleEmits = emits;
        _calleeParamsFromBuild = map;
        return map;
    }

    /// <summary>
    /// The capability arguments a call to <paramref name="calleeName"/> must
    /// carry, or an empty list when it needs none — or when the enclosing
    /// function cannot supply them all, which is a decline rather than a
    /// partial thread.
    /// </summary>
    private static IReadOnlyList<string> CapabilityArgumentsFor(
        Ast.AstNode target, string calleeName)
    {
        if (_calleeCapabilities is null
            || !_calleeCapabilities.TryGetValue(calleeName, out var required)
            || required.Count == 0)
            return System.Array.Empty<string>();

        // A variant CONSTRUCTION is not a call and takes no capability
        // arguments — but that question belongs to
        // <see cref="Analysis.VariantConstructionAnalyzer"/>, which already
        // resolves it correctly, and not to a name test over the bare-name
        // registry. `_variantFactories.ContainsKey(calleeName)` answers "some
        // visible variant is spelled that way", which is true of every
        // COLLISION: a `contextual Read(…)` alongside a `union Signal { Read }`
        // is a real call the shadowing rule binds to the function, and
        // suppressing its capability arguments reintroduced the CS7036 #655
        // removed. The owner separates the two by target SHAPE — qualified
        // `Signal.Read(…)` is the construction, bare `Read(…)` under a
        // same-named function is not.
        if (IsVariantConstruction(target))
            return System.Array.Empty<string>();

        var available = _enclosingCapabilities;
        if (available is null)
            return System.Array.Empty<string>();
        foreach (var cap in required)
            if (!available.Contains(cap))
                return System.Array.Empty<string>();

        return required;
    }

    /// <summary>Sets (or clears) the variant registry used to lower named-record
    /// variant construction to the emitted factory call.</summary>
    public static void SetVariantFactories(IReadOnlyDictionary<string, VariantFactory>? variants) =>
        _variantFactories = variants;

    /// <summary>
    /// The owner's answer to "is this call target a variant construction?" —
    /// see <see cref="CapabilityArgumentsFor"/>. Registered with the factory
    /// registry by <see cref="SetVariantScope"/> so the two can never be built
    /// from different module sets.
    /// </summary>
    [System.ThreadStatic]
    private static Analysis.VariantConstructionAnalyzer.VariantCallResolver? _variantCalls;

    /// <summary>
    /// The type of a declared payload field or construction field at the
    /// instance the typed table gives <paramref name="typed"/> (#1241, D2): a
    /// generic union's payload <c>xs: List&lt;T&gt;</c> of a
    /// <c>Bag&lt;Integer&gt;</c> is a <c>List&lt;Integer&gt;</c>, and so is a
    /// generic shape's field. The declared type where the table names no
    /// instance, so no emitted value is ever spelled at an open type parameter.
    /// </summary>
    internal static TypeRef FieldTypeAt(AstNode typed, string field, TypeRef declared)
    {
        if (_typeAnalysis is not { } analysis
            || analysis.Typed.TypeOf(typed) is not { } typedType
            || analysis.ResolveBaseType(typedType)?.Base is not { TypeArguments.Count: > 0 } instance)
            return declared;
        if (analysis.GenericUnionOf(instance) is not null)
            return analysis.BindType(declared) is { } bound ? analysis.Instantiated(bound, instance).Type : declared;
        return analysis.DeclarationOf(instance)?.Declaration is ShapeDecl or EntityDecl
               && analysis.MemberTypeOf(instance, field) is { } member
            ? member.Type
            : declared;
    }

    /// <summary>Whether a call target constructs a variant: what the typing
    /// pass resolves the whole target to (#733, D15), or the owner's
    /// resolver where the table records no symbol for it.</summary>
    private static bool IsVariantConstruction(AstNode target) =>
        (_typeAnalysis is { } analysis ? Analysis.VariantConstructionAnalyzer.NamesAVariant(target, analysis) : null)
            ?? _variantCalls?.IsVariantConstruction(target) is true;

    /// <summary>
    /// Registers the variant scope with the domain population filtered by the
    /// current module's import bindings. The call resolver retains its existing
    /// scope walk; emitted factory identity comes from the filtered domain
    /// index, so an unimported namesake cannot win by module order.
    /// </summary>
    internal static Analysis.VariantDomainIndex SetVariantScope(
        Analysis.VariantDomainIndex index,
        Analysis.VariantDomainIndex projectIndex,
        IReadOnlyList<Ast.ModuleDecl> callScope)
    {
        var factories = new Dictionary<string, VariantFactory>(StringComparer.Ordinal);
        foreach (var entry in BuildVariantFactories(index))
            factories[entry.Key] = entry.Value;
        // Alias unfolding may legally reach a declaration outside the direct
        // import surface. Register those project declarations only by their
        // fully-qualified identity; bare lookups remain limited to the import-
        // filtered index above.
        foreach (var domain in projectIndex.Domains)
        {
            if (domain.DeclaringModule is not { } declaringModule)
                continue;
            var owner = CommonEmitter.ResolveDeclaredTypeName(declaringModule, domain.Name);
            foreach (var variant in domain.EffectiveVariants)
            {
                var key = $"{owner}.{variant.Name}";
                if (!factories.ContainsKey(key))
                    factories[key] = new VariantFactory(
                        domain.Name, variant.Name, variant.Fields);
            }
        }
        SetVariantFactories(factories);
        _variantCalls = Analysis.VariantConstructionAnalyzer.BuildCallResolver(index.Module, callScope);
        return index;
    }

    /// <summary>
    /// Bare variant names declared by MORE than one visible union — the names
    /// the bare-name registry answers on a first-declaration-wins basis and
    /// therefore cannot answer honestly. A pattern lowering that must pick an
    /// owner consults this before trusting a bare-name hit (#586): emitting the
    /// first-declared union's backing record for a match on the other one is a
    /// CS8121 the author never wrote. Rebuilt with the registry.
    /// </summary>
    [System.ThreadStatic]
    private static HashSet<string>? _ambiguousBareVariantNames;

    private static HashSet<string> AmbiguousBareVariantNames =>
        _ambiguousBareVariantNames ??= new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Builds the variant registry from every domain in
    /// <paramref name="index"/> (the #613 variant-domain owner — unions AND
    /// errors, with the EFFECTIVE error variants), keyed by both the qualified
    /// (<c>Owner.Variant</c>) and bare (<c>Variant</c>) name. The first
    /// declaration wins on a bare-name collision, matching the field registry.</summary>
    internal static IReadOnlyDictionary<string, VariantFactory> BuildVariantFactories(
        Analysis.VariantDomainIndex index)
    {
        var map = new Dictionary<string, VariantFactory>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        void Add(string owner, Ast.UnionVariant v)
        {
            var factory = new VariantFactory(owner, v.Name, v.Fields);
            map[$"{owner}.{v.Name}"] = factory;
            if (!map.TryGetValue(v.Name, out var existing))
                map[v.Name] = factory;
            else if (!string.Equals(existing.OwnerName, owner, StringComparison.Ordinal))
                ambiguous.Add(v.Name);
        }
        foreach (var domain in index.Visible)
            foreach (var v in domain.EffectiveVariants)
                Add(domain.Name, v);
        _ambiguousBareVariantNames = ambiguous;
        return map;
    }

    /// <summary>The arguments of the variant construction <paramref name="call"/>,
    /// each converted at the payload field it fills; an argument past the
    /// payload is emitted as written.</summary>
    private static string VariantArguments(CallExpr call, VariantFactory factory) =>
        VariantArguments(call, factory, (argument, target) => EmitCoerced(argument, target));

    private static string VariantArguments(
        CallExpr call, VariantFactory factory, Func<AstNode, TypeRef?, string> emitValue) =>
        string.Join(", ", call.Arguments.Select((argument, index) =>
            index < factory.Fields.Count
                ? emitValue(argument, FieldTypeAt(call, factory.Fields[index].Name, factory.Fields[index].Type))
                : Emit(argument)));

    /// <summary>The arguments of a construction of the variant
    /// <paramref name="target"/> spells, such as a transition's bare target
    /// qualified by its union, converted as <see cref="VariantArguments"/>
    /// converts them; each as written where no variant answers.</summary>
    internal static string EmitVariantArguments(CallExpr call, string target) =>
        ResolveVariantFactory(target, call) is { } factory
            ? VariantArguments(call, factory)
            : string.Join(", ", call.Arguments.Select(Emit));

    /// <summary>
    /// The variant <paramref name="typeName"/> spells. Where the typed table
    /// binds <paramref name="node"/> (a call's target, or a record literal) to
    /// a variant, the union it names answers, whatever the spelling; else the
    /// spelling (<see cref="ResolveSpelledVariantFactory"/>), then its owner
    /// and bare name (<see cref="ResolveBareVariantFactory"/>).
    /// </summary>
    private static VariantFactory? ResolveVariantFactory(string typeName, AstNode? node = null)
    {
        if (_variantFactories is null) return null;
        if (node is not null)
            foreach (var bound in BoundVariantKeys(node))
                if (_variantFactories.TryGetValue(bound, out var byBound))
                    return byBound;
        return ResolveSpelledVariantFactory(typeName) ?? ResolveBareVariantFactory(typeName);
    }

    /// <summary>The factory a written or rewritten spelling keys exactly, read
    /// without its type arguments (<c>Box&lt;T&gt;.Full</c> is <c>Box.Full</c>).
    /// A bare spelling answers only where one visible union declares it
    /// (<see cref="AmbiguousBareVariantNames"/>).</summary>
    private static VariantFactory? ResolveSpelledVariantFactory(string typeName)
    {
        if (_variantFactories is null) return null;
        var name = WithoutTypeArguments(typeName);
        if (name.IndexOf('.') < 0 && AmbiguousBareVariantNames.Contains(name)) return null;
        if (_variantFactories.TryGetValue(name, out var byFull)) return byFull;
        var emittedHolder = name.IndexOf(".Variants.", StringComparison.Ordinal);
        if (emittedHolder >= 0)
        {
            var emittedKey = name.Remove(emittedHolder, ".Variants".Length);
            if (_variantFactories.TryGetValue(emittedKey, out var byEmittedIdentity))
                return byEmittedIdentity;
        }
        return null;
    }

    /// <summary>
    /// The factory of the case the typing pass resolved a construction to
    /// (<see cref="Analysis.VariantConstructionAnalyzer.PayloadCases"/>), and
    /// that owner's spelling in this file: the instance the typing pass gave a
    /// generic union (<c>Box&lt;long&gt;</c>), else its name by its declaring
    /// module. Null where the table gives no declared union or error. A
    /// module- or import-qualified spelling (<c>Right.Status.Held</c>) has no
    /// registry key, and its bare name may be another union's.
    /// </summary>
    private static (VariantFactory Factory, string Owner)? TypedVariantFactory(ConstructExpr ctor)
    {
        if (_typeAnalysis is not { } analysis
            || Analysis.VariantConstructionAnalyzer.PayloadCases.For(analysis).Of(ctor) is not { } found
            || found.Union.DeclaringModule is not { } module)
            return null;
        var owner = analysis.Typed.TypeOf(ctor.Type) is { } typed
                    && analysis.ResolveBaseType(typed)?.Base is { TypeArguments.Count: > 0 } instance
            ? CommonEmitter.SpellBoundType(instance, BoundTypeNamespace)
            : CommonEmitter.ResolveEmissionTypeName(module, found.Union.Name);
        return (new VariantFactory(found.Union.Name, found.Variant.Name, found.Variant.Fields), owner);
    }

    /// <summary>The factory a qualified spelling names by its last owner and
    /// variant, and last by its bare variant, which answers only where one
    /// visible union declares it. A simple <c>Owner.Variant</c> key can be
    /// another module's union, so the typed case answers before this.</summary>
    private static VariantFactory? ResolveBareVariantFactory(string typeName)
    {
        if (_variantFactories is null) return null;
        var name = WithoutTypeArguments(typeName);
        var lastDot = name.LastIndexOf('.');
        if (lastDot < 0) return null;
        var ownerDot = name.LastIndexOf('.', lastDot - 1);
        if (ownerDot >= 0 && _variantFactories.TryGetValue(name[(ownerDot + 1)..], out var byOwner))
            return byOwner;
        var bare = name[(lastDot + 1)..];
        return !AmbiguousBareVariantNames.Contains(bare) && _variantFactories.TryGetValue(bare, out var byBare)
            ? byBare
            : null;
    }

    /// <summary>The registry keys of the variant the typed table binds
    /// <paramref name="node"/> to, the owner read through its aliases to its
    /// declaration: first <c>Module.Owner.Variant</c>, which names one union
    /// across modules, then <c>Owner.Variant</c>, which two modules' unions of
    /// one name share. None where it binds none.</summary>
    private static IEnumerable<string> BoundVariantKeys(AstNode node)
    {
        if (_typeAnalysis is not { } analysis)
            yield break;
        var (owner, variant) = node switch
        {
            CallExpr call when analysis.Typed.SymbolOf(call.Target) is Analysis.Binding.Symbol.Variant bound
                => (bound.Owner, bound.Name),
            ConstructExpr construct when analysis.Typed.TypeOf(construct) is { } built
                => (built, construct.Type.Name[(construct.Type.Name.LastIndexOf('.') + 1)..]),
            _ => (null, null),
        };
        if (owner is null
            || analysis.ResolveBaseType(owner)?.Base.Identity is not Analysis.BoundTypeIdentity.Declared declared)
            yield break;
        yield return $"{CommonEmitter.ResolveDeclaredTypeName(declared.ModuleName, declared.Name)}.{variant}";
        yield return $"{declared.Name}.{variant}";
    }

    /// <summary><paramref name="name"/> without each <c>&lt;…&gt;</c> it
    /// spells, nested ones included.</summary>
    private static string WithoutTypeArguments(string name)
    {
        if (name.IndexOf('<') < 0)
            return name;
        var kept = new StringBuilder(name.Length);
        var depth = 0;
        foreach (var c in name)
        {
            if (c == '<') depth++;
            else if (c == '>') depth--;
            else if (depth == 0) kept.Append(c);
        }
        return kept.ToString();
    }

    /// <summary>
    /// Type names each <b>import qualifier</b> visible to the module being
    /// emitted brings into scope, keyed by every spelling that names the
    /// import: its explicit <c>as</c> alias, the module path's last segment,
    /// and the full (dotted) module path. Set per emit by
    /// <see cref="CSharpEmitter"/> and <see cref="ManifestEmitter"/>;
    /// <c>null</c> (isolated emitter tests) simply disables the stripping.
    /// </summary>
    [System.ThreadStatic]
    private static IReadOnlyDictionary<string, IReadOnlyCollection<string>>? _importedTypesByQualifier;

    /// <summary>Sets (or clears) the import-qualifier registry used to strip a
    /// Trulic-level import qualifier off a qualified reference (#593), and the
    /// registry of the types an import list leaves out
    /// (<see cref="BuildHiddenTypesByQualifier"/>).</summary>
    public static void SetImportedTypesByQualifier(
        IReadOnlyDictionary<string, IReadOnlyCollection<string>>? typesByQualifier,
        IReadOnlyDictionary<(string Qualifier, string Type), string>? hiddenTypesByQualifier = null)
    {
        _importedTypesByQualifier = typesByQualifier;
        _hiddenTypesByQualifier = hiddenTypesByQualifier;
    }

    /// <summary>The declaring module of each type an import list leaves out,
    /// under each qualifier of that import. Null disables the rewrite.</summary>
    [System.ThreadStatic]
    private static IReadOnlyDictionary<(string Qualifier, string Type), string>? _hiddenTypesByQualifier;

    /// <summary>
    /// The types an import list leaves out, by each qualifier of the import
    /// and the type's name, mapped to the module that declares them. A module
    /// qualifier reaches every type its module declares (#694), but the C#
    /// scope holds only the listed ones, so a qualified reference to a hidden
    /// type lowers to the type's global name rather than to the bare name
    /// <see cref="StripImportQualifier(IReadOnlyList{string})"/> leaves. The
    /// shadowing rule of <see cref="BuildImportedTypesByQualifier"/> applies.
    /// </summary>
    public static IReadOnlyDictionary<(string Qualifier, string Type), string> BuildHiddenTypesByQualifier(
        Ast.ModuleDecl module,
        IReadOnlyDictionary<string, Ast.ModuleDecl>? moduleLookup)
    {
        var map = new Dictionary<(string, string), string>();
        if (moduleLookup is null) return map;
        var shadowed = Analysis.Binding.BoundNames.OfModule(module, moduleLookup.Values);
        // As the binder has it (ImportBindings.For): a type an import lists
        // wins its spelling, and two imports under one qualifier that both
        // leave a type out make that spelling name nothing.
        var listedSpellings = new HashSet<(string, string)>();
        var ambiguous = new HashSet<(string, string)>();
        foreach (var import in module.Imports)
        {
            if (!moduleLookup.TryGetValue(import.ModulePath, out var source))
                continue;
            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            foreach (var qualifier in Analysis.ImportBindings.QualifiersOf(import))
            {
                if (shadowed.Contains(qualifier.Split('.')[0]))
                    continue;
                foreach (var name in EmittedTypeNames.DeclaredIn(source))
                {
                    var key = (qualifier, name);
                    if (selected is null || selected.Contains(name))
                        listedSpellings.Add(key);
                    else if (map.TryGetValue(key, out var existing))
                    {
                        if (!string.Equals(existing, source.Name, StringComparison.Ordinal))
                            ambiguous.Add(key);
                    }
                    else
                        map[key] = source.Name;
                }
            }
        }
        foreach (var key in listedSpellings.Concat(ambiguous))
            map.Remove(key);
        return map;
    }

    /// <summary>
    /// Builds the import-qualifier registry for <paramref name="module"/> from
    /// the modules it imports. An import with an explicit <c>{ … }</c> list
    /// only brings in the listed names; an empty list imports everything —
    /// matching <c>CSharpEmitter.BuildCrossModuleFunctionContext</c>.
    /// <para>
    /// A spelling whose FIRST segment is a name the module binds — a field, a
    /// parameter, a <c>let</c>, a lambda or pattern binder — is <b>not
    /// registered at all</b>. A dotted name is a member path exactly when its
    /// head is a value, and the emitter cannot tell the two apart from the
    /// segments alone: `Contact.Email.Length` over a field named `Contact`
    /// reads identically to `Contact.Email.Length` under
    /// `import Probe.Contact`. Stripping the wrong one re-binds the reference —
    /// to a static member that may well compile, silently changing what the
    /// expression means. So the binder (<see cref="Analysis.Binding.BoundNames"/>) owns
    /// that question, and a collision declines the strip: the qualified form
    /// then still fails to build, loudly, exactly as it did before #593.
    /// </para>
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyCollection<string>> BuildImportedTypesByQualifier(
        Ast.ModuleDecl module,
        IReadOnlyDictionary<string, Ast.ModuleDecl>? moduleLookup)
    {
        var map = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        if (moduleLookup is null) return map;

        var shadowed = Analysis.Binding.BoundNames.OfModule(module, moduleLookup.Values);

        foreach (var import in module.Imports)
        {
            if (!moduleLookup.TryGetValue(import.ModulePath, out var source))
                continue;

            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in EmittedTypeNames.DeclaredIn(source))
                if (selected is null || selected.Contains(name))
                    names.Add(name);
            if (names.Count == 0)
                continue;

            // The spellings come from the ONE owner, so this map and the symbol
            // table cannot answer differently about what names an import.
            // Shadowing is applied here, after the list — it is this consumer's
            // own question, not part of what the import binds.
            foreach (var qualifier in Analysis.ImportBindings.QualifiersOf(import))
            {
                // The head is what a member path would root at, so that is what
                // shadowing is judged on — `Probe.Lib` is shadowed by a binding
                // named `Probe`, not by one named `Lib`.
                if (shadowed.Contains(qualifier.Split('.')[0]))
                    continue;

                if (map.TryGetValue(qualifier, out var existing))
                {
                    // Two imports answering to one spelling (an alias that
                    // shadows another import's short name): union the sets —
                    // either spelling still names the same imported type set.
                    var merged = new HashSet<string>(existing, StringComparer.Ordinal);
                    merged.UnionWith(names);
                    map[qualifier] = merged;
                }
                else
                {
                    map[qualifier] = names;
                }
            }
        }

        return map;
    }

    /// <summary>
    /// Strips a leading import qualifier off a dotted name so it lowers to
    /// exactly what the unqualified spelling lowers to (#593). An import
    /// qualifier names a Trulic module, which has no C# counterpart. The
    /// declaration renderer supplies the resolved C# owner; leaking the source
    /// qualifier produced a raw <c>CS0103</c> over generated code. The longest qualifier wins, so the
    /// full module path is preferred over its last segment. Returns
    /// <paramref name="parts"/> unchanged when no prefix names an import whose
    /// next segment is a type it exports, which leaves member paths that merely
    /// start with an uppercase name (<c>Items.Length</c>) untouched.
    /// </summary>
    internal static IReadOnlyList<string> StripImportQualifier(IReadOnlyList<string> parts)
        => StripImportQualifier(parts, _importedTypesByQualifier);

    internal static IReadOnlyList<string> StripImportQualifier(
        IReadOnlyList<string> parts,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>>? importedTypesByQualifier)
    {
        if (importedTypesByQualifier is null || parts.Count < 3)
            return parts;

        for (var take = parts.Count - 2; take >= 1; take--)
        {
            var qualifier = take == 1 ? parts[0] : string.Join(".", parts.Take(take));
            if (importedTypesByQualifier.TryGetValue(qualifier, out var types)
                && types.Contains(parts[take]))
            {
                return parts.Skip(take).ToList();
            }
            // A type the import list leaves out is not in the C# scope: its
            // global name replaces the qualifier and the type segment.
            if (_hiddenTypesByQualifier is not null
                && _hiddenTypesByQualifier.TryGetValue((qualifier, parts[take]), out var declaring))
            {
                return [CommonEmitter.ResolveDeclaredTypeName(declaring, parts[take]), .. parts.Skip(take + 1)];
            }
        }

        return parts;
    }

    /// <summary>
    /// The segments a path with a type or module head lowers from. A root at an
    /// example drops what <see cref="Analysis.ModuleAnalysis.ExampleRoot"/>
    /// reads as its qualifier, so a type named like an import spelling keeps
    /// its own example (#1153). Any other path drops an import qualifier
    /// (<see cref="StripImportQualifier(IReadOnlyList{string}, IReadOnlyDictionary{string, IReadOnlyCollection{string}})"/>).
    /// </summary>
    internal static IReadOnlyList<string> EmittedPathParts(
        IReadOnlyList<string> parts,
        Analysis.ModuleAnalysis? analysis,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>>? importedTypesByQualifier) =>
        analysis?.ExampleRoot(parts) is { } exampleRoot
            ? parts.Skip(exampleRoot.Length - 2).ToList()
            : StripImportQualifier(parts, importedTypesByQualifier);

    /// <summary>Dotted-string form of <see cref="StripImportQualifier(IReadOnlyList{string})"/>,
    /// for the sites that carry a qualified name as text (a
    /// <c>ConstructExpr</c>'s type name, an <c>emits</c> expectation).</summary>
    internal static string StripImportQualifier(string dottedName) =>
        dottedName.IndexOf('.') < 0
            ? dottedName
            : string.Join(".", StripImportQualifier(dottedName.Split('.')));

    /// <summary>
    /// The declared success-result type of the function body being emitted,
    /// used to coerce <c>return</c> values whose literal form needs the target
    /// type (#502: <c>return [];</c> against a <c>List</c> return; typed list
    /// element widths; date/uuid string literals). Set by
    /// <see cref="FunctionEmitter"/>.
    /// </summary>
    [System.ThreadStatic]
    private static TypeRef? _successReturnType;

    /// <summary>Sets (or clears) the success return type for return-value coercion.</summary>
    public static void SetSuccessReturnType(TypeRef? typeRef) => _successReturnType = typeRef;

    /// <summary>
    /// Per-emit counter giving each <c>.Head</c>/<c>.FirstOrNone</c> lowering
    /// a unique <c>__seqN</c> pattern variable. Two such calls in one statement
    /// sharing a fixed name collide (CS0128).
    /// Monotonic within one emit so the names stay unique across nested bodies;
    /// reset at each emit entry (CSharpEmitter / ManifestEmitter) so output is
    /// deterministic regardless of what ran earlier on the thread.
    /// </summary>
    [System.ThreadStatic]
    private static int _seqTempCounter;

    [System.ThreadStatic]
    private static int _matchTempCounter;

    private static string NextSeqTemp() => $"__seq{_seqTempCounter++}";

    private static string NextMatchTemp(string role) =>
        $"@__trulic_match_{role}{_matchTempCounter++}";

    /// <summary>Resets the <c>__seqN</c> temp counter so a fresh emit produces
    /// deterministic names (golden stability). Called at each emit entry.</summary>
    public static void ResetSeqCounter()
    {
        _seqTempCounter = 0;
        _scalarPatternCounter = 0;
        _matchTempCounter = 0;
    }

    /// <summary>
    /// A <c>RecordBinding</c>/<c>RecordBindingPii</c> instrumentation call
    /// (reset with <c>#line default</c>) capturing a binding's value for the
    /// value-level execution trace (#344), or empty when binding tracking is off.
    /// The value is only formatted at runtime under capture, so normal verify
    /// runs pay nothing. <paramref name="csharpName"/> is the emitted variable to
    /// read; <paramref name="sourceName"/> is the Trulic name shown in the trace.
    /// </summary>
    public static string EmitBindingRecord(string csharpName, string csharpType, string sourceName, bool pii, string indent)
    {
        if (!_emitBindingTracking) return string.Empty;
        var id = NextBindingId();
        var method = pii ? "RecordBindingPii" : "RecordBinding";
        // A fragment with no typed table leaves the record's type to the host too.
        var typeArgument = csharpType == UntypedFragment ? "" : $"<{csharpType}>";
        return $"{ResetLineMapping(indent)}{indent}{EmittedTypeNames.VerificationContext}.{method}{typeArgument}"
            + $"({id}, \"{CommonEmitter.EscapeStringLiteral(sourceName)}\", {csharpName});\n";
    }

    /// <summary>
    /// <paramref name="value"/> at the slot the typing pass checked it at,
    /// where that slot is a union with type cases (#744 with #1241, D8): an
    /// arrow's target and a row's expected state are such slots, which no
    /// written type spells. Elsewhere, <see cref="EmitCoerced"/> at
    /// <paramref name="targetType"/>.
    /// </summary>
    internal static string EmitAtCheckedSlot(AstNode value, TypeRef? targetType)
    {
        if (_typeAnalysis?.Typed.SlotAt(value) is { } slot
            && EmitAtTypeUnion(value, slot, typeUntypedNone: false) is { } atUnion)
            return atUnion;
        return EmitCoerced(value, targetType);
    }

    /// <summary>
    /// Emits an expression, coercing a literal whose target type is a
    /// built-in that has no implicit conversion from the literal's C# type:
    /// a string literal into a <c>Uuid</c>/<c>Instant</c>/<c>LocalDateTime</c>/
    /// <c>Date</c>/<c>Time</c>, a list literal into <c>Bytes</c>, or one into
    /// a declared <c>List&lt;T&gt;</c> (the element type is emitted explicitly
    /// so an empty literal compiles and integer elements land at the declared
    /// width — #502). Date/time parses pass <c>InvariantCulture</c> so the
    /// same source produces the same instant on every machine locale (#471).
    /// <para>A ONE-hop alias needs no coercion — it carries an implicit
    /// conversion from its base type. A CHAIN does: <c>type Bit: Boolean; type
    /// Flag: Bit</c> emits a conversion from <c>Bit</c> on <c>Flag</c> and one
    /// from <c>bool</c> on <c>Bit</c>, and C# never chains user-defined
    /// conversions — so a <c>bool</c> literal reaching a <c>Flag</c> target is
    /// CS1503 (#645). The hops are spelled out as explicit casts around the
    /// value coerced to the chain's terminal type.</para>
    /// </summary>
    public static string EmitCoerced(AstNode value, TypeRef? targetType, bool typeUntypedNone = false)
    {
        if (targetType is not null && _typeAnalysis?.BindType(targetType) is { } numericSlot
            && EmitNumericAliasLiteral(value, _typeAnalysis.ResolveBaseType(numericSlot)) is { } numericLiteral)
            return numericLiteral;
        if (targetType is not null
            && _typeAnalysis?.BindType(targetType) is { } unionSlot
            && EmitAtTypeUnion(value, unionSlot, typeUntypedNone) is { } atUnion)
        {
            return atUnion;
        }
        if (targetType is not null
            && IsListBuilder(value)
            && _typeAnalysis?.BindType(targetType) is { } listSlot
            && EmitListAtSlot(value, listSlot) is { } list)
        {
            return list;
        }
        if (targetType is not null
            && _typeAnalysis?.BindType(targetType) is { } payloadSlot
            && (value is SomeExpr some && _typeAnalysis is { } someAnalysis
                    ? EmitSomeAt(some, payloadSlot, someAnalysis)
                    : EmitOptionPayloadConversion(value, payloadSlot) ?? EmitBranchesAtSlot(value, payloadSlot))
                is { } payloadConverted)
        {
            return payloadConverted;
        }
        if (targetType is not null
            && _typeAnalysis?.BindType(targetType) is { } containerSlot
            && EmitAliasedContainer(value, containerSlot) is { } container)
        {
            return container;
        }
        // A list literal the slot types (a byte string at an alias over
        // `Bytes`) is built at the chain's terminal type below, and so is a
        // `None` the slot types, which this branch would emit as the alias's
        // own `default`, unchecked.
        if (targetType is not null
            && value is not ListExpr
            && !IsUntypedNone(value)
            && _typeAnalysis is { } analysis
            && analysis.BindType(targetType) is { } target
            && SourceTypeOf(value) is { } source
            && LandingAt(value, source, target, analysis) is { } conversion
            && (conversion.SourceResolution.AliasHops > 0
                || conversion.TargetResolution.AliasHops > 0))
        {
            if (Analysis.ModuleAnalysis.SameType(source, target))
                return Emit(value);

            var converted = ReadForLanding(value, conversion).Value;
            foreach (var landing in conversion.TargetLandings)
                converted = LandAt(landing, converted);
            return converted;
        }

        if (targetType is not null
            && _typeAnalysis is { } targetAnalysis
            && targetAnalysis.BindType(targetType) is { } boundTarget
            && targetAnalysis.ResolveBaseType(boundTarget) is { AliasHops: > 0 } targetResolution
            && (SourceTypeOf(value) is null
                || value is ListExpr or SomeExpr
                || IsUntypedNone(value)
                || value is LiteralExpr { Kind: LiteralKind.String } literal
                && CommonEmitter.EmitStringLiteralScalar(
                    targetResolution.Base.Type.Name, EmitLiteral(literal)) is not null))
        {
            // A `None` is typed at the base: a bare `default` cast to the
            // alias would be the alias's own `default`, which runs no check.
            return LandUpThePath(EmitCoercedCore(value, targetResolution.Base.Type, typeUntypedNone: true), targetResolution);
        }

        // An intrinsic call at an alias over a list takes the alias's base
        // list as its slot (#1075, #784): `xs.map(x => 1)` at
        // `type Items: List<Integer>` is then the `TrulicList<long>` the alias
        // takes, not the `TrulicList<int>` the host infers alone. The binder
        // types the call, so the branch above that needs no source type does
        // not reach it.
        if (targetType is not null
            && _typeAnalysis is { } listAliasAnalysis
            && listAliasAnalysis.BindType(targetType) is { } listAliasTarget
            && listAliasAnalysis.ResolveBaseType(listAliasTarget) is { AliasHops: > 0 } listAlias
            && EmitIntrinsicCallAtListSlot(value, listAlias.Base.Type) is { } atBaseList)
        {
            return atBaseList;
        }

        // Legacy fallback for direct emitter tests that do not install the
        // module analysis used by the production pipeline.
        if (targetType is not null && AliasChain(targetType) is { Count: > 2 } chain)
        {
            // Outermost-first: `(Flag)((Bit)(<terminal>))`. The outermost cast
            // is redundant in a target-typed position and required in an
            // inferred one (a manifest's `var __expected = …`), so it is
            // always written.
            var coerced = EmitCoerced(value, chain[chain.Count - 1], typeUntypedNone);
            for (var i = chain.Count - 2; i >= 0; i--)
                coerced = $"({CommonEmitter.ResolveType(chain[i])})({coerced})";
            return coerced;
        }

        // An alias value at a trait slot unwraps to the declared type its
        // aliases resolve to: the host converts an alias to its base and a
        // base to the trait's interface, but never both in one step (#698).
        // A branching value takes the trait slot in each result.
        if (targetType is not null
            && _typeAnalysis is { } traitAnalysis
            && traitAnalysis.BindType(targetType) is { } traitTarget
            && Analysis.TraitConformance.TraitOf(traitTarget, traitAnalysis) is not null)
        {
            if (Analysis.Binding.ResultFlow.Branches(value))
                return EmitResultsAtSlot(value, traitTarget);
            if (AliasValueAtTrait(value, traitTarget) is { } unwrapped)
                return unwrapped;
        }

        // A whole-number constant at an alias over a number is spelled at the
        // alias's base width and landed through its path, so the signed
        // minimum, a literal past `ulong` at a `Decimal` and constant
        // arithmetic take the base's spelling (#1035).
        if (targetType is not null
            && Analysis.Binding.WholeNumberConstants.Fold(value) is not null
            && _typeAnalysis is { } constantAnalysis
            && constantAnalysis.BindType(targetType) is { } constantTarget
            && constantAnalysis.ResolveBaseType(constantTarget) is { AliasHops: > 0 })
        {
            return EmitCoerced(value, constantTarget, typeUntypedNone);
        }

        return EmitCoercedCore(value, targetType, typeUntypedNone);
    }

    private static string EmitCoerced(
        AstNode value, Analysis.BoundType target, bool typeUntypedNone = false)
    {
        if (EmitNumericAliasLiteral(value, _typeAnalysis?.ResolveBaseType(target)) is { } numericLiteral)
            return numericLiteral;
        if (EmitAtTypeUnion(value, target, typeUntypedNone) is { } atUnion)
            return atUnion;
        // A branching value takes a trait slot in each result, as at the
        // written-type overload's trait slot (#698): a `map` callback
        // `x => if (c) { bill } else { card }` at a `List<Totalled>`.
        if (_typeAnalysis is { } traitAnalysis
            && Analysis.TraitConformance.TraitOf(target, traitAnalysis) is not null
            && Analysis.Binding.ResultFlow.Branches(value))
        {
            return EmitResultsAtSlot(value, target);
        }
        if (AliasValueAtTrait(value, target) is { } unwrapped)
            return unwrapped;
        if (IsListBuilder(value) && EmitListAtSlot(value, target) is { } list)
            return list;
        if ((value is SomeExpr some && _typeAnalysis is { } someAnalysis
                ? EmitSomeAt(some, target, someAnalysis)
                : EmitOptionPayloadConversion(value, target) ?? EmitBranchesAtSlot(value, target))
            is { } payloadConverted)
        {
            return payloadConverted;
        }
        if (EmitAliasedContainer(value, target) is { } container)
            return container;
        // A list literal or a `None` the slot types is built at the chain's
        // terminal type below, as at the written-type overload.
        if (value is not ListExpr
            && !IsUntypedNone(value)
            && _typeAnalysis is { } analysis
            && SourceTypeOf(value) is { } source
            && LandingAt(value, source, target, analysis) is { } conversion
            && (conversion.SourceResolution.AliasHops > 0
                || conversion.TargetResolution.AliasHops > 0))
        {
            if (Analysis.ModuleAnalysis.SameType(source, target))
                return Emit(value);
            var converted = ReadForLanding(value, conversion).Value;
            foreach (var landing in conversion.TargetLandings)
                converted = LandAt(landing, converted);
            return converted;
        }

        if (_typeAnalysis is { } targetAnalysis
            && targetAnalysis.ResolveBaseType(target) is { AliasHops: > 0 } resolved)
        {
            // A `None` is typed at the base, as at the written-type overload.
            return LandUpThePath(EmitCoercedCore(value, resolved.Base.Type, typeUntypedNone: true), resolved);
        }
        return EmitCoercedCore(value, target.Type, typeUntypedNone);
    }

    /// <summary>
    /// An <c>Option</c> of one number at an <c>Option</c> slot of another
    /// (#1147): the payload converts inside <c>Map</c>, one layer for each
    /// nested <c>Option</c>. The cast is <c>checked</c>, so a payload out of
    /// the slot's range throws the overflow a guarded operator throws, and
    /// <c>None</c> passes unchanged. Analysis admits the pair through
    /// <see cref="Analysis.Binding.ConversionLattice.Accepts"/>. Null when the two
    /// types need no conversion.
    /// </summary>
    private static string? EmitOptionPayloadConversion(AstNode value, Analysis.BoundType target) =>
        SourceTypeOf(value) is { } source && PayloadConversion(source, target, depth: 0) is { } convert
            ? convert(Emit(value))
            : null;

    /// <summary>The conversion as a function of the emitted value, decided
    /// from the types alone, so the value is emitted once and only when a
    /// conversion applies.</summary>
    private static Func<string, string>? PayloadConversion(
        Analysis.BoundType source, Analysis.BoundType target, int depth)
    {
        if (OptionPayloadOf(source) is not { } sourcePayload || OptionPayloadOf(target) is not { } targetPayload)
            return null;
        var name = $"__payload{depth}";
        var inner = NumericPayloadConversion(name, sourcePayload, targetPayload)
            ?? PayloadConversion(sourcePayload, targetPayload, depth + 1)?.Invoke(name);
        if (inner is null)
            return null;
        var from = CommonEmitter.ResolveType(sourcePayload);
        var to = CommonEmitter.ResolveType(targetPayload);
        return value => $"({value}).Map<{to}>(({from} {name}) => {inner})";
    }

    private static Analysis.BoundType? OptionPayloadOf(Analysis.BoundType type) =>
        type is
        {
            Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" },
            TypeArguments: [var payload],
        }
            ? payload
            : null;

    private static string? NumericPayloadConversion(
        string value, Analysis.BoundType source, Analysis.BoundType target)
    {
        if (source is not { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: var from }, TypeArguments.Count: 0 }
            || target is not { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: var to }, TypeArguments.Count: 0 }
            || !Analysis.Binding.ConversionLattice.IsNumeric(from)
            || !Analysis.Binding.ConversionLattice.IsNumeric(to)
            || !Analysis.Binding.ConversionLattice.Accepts(from, to))
        {
            return null;
        }
        var hostTarget = CommonEmitter.MapType(to);
        return string.Equals(CommonEmitter.MapType(from), hostTarget, StringComparison.Ordinal)
            ? null
            : $"checked(({hostTarget})({value}))";
    }

    internal static Analysis.BoundType? SourceTypeOf(AstNode value) => SourceTypeOf(value, 0);

    private static Analysis.BoundType? SourceTypeOf(AstNode value, int segment)
    {
        if (_expressionTypes is not { } expressionTypes)
            return null;
        return expressionTypes.TryGetValue(
            new Analysis.Binding.ExpressionTypes.ExpressionSite(value.Location, value.End, segment), out var exact)
            ? exact
            : null;
    }

    private static Analysis.BoundType? PatternSubjectTypeOf(AstNode value)
    {
        var site = new Analysis.Binding.ExpressionTypes.ExpressionSite(value.Location, value.End);
        if (_patternExpressionTypes?.TryGetValue(site, out var rewritten) == true) return rewritten;
        return _expressionTypes?.TryGetValue(site, out var original) == true ? original : null;
    }

    private static string? ExactLiteralText(AstNode value)
    {
        if (Analysis.Binding.WholeNumberConstants.TryLiteral(value, out var whole))
            return whole.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Analysis.Binding.ExpressionTypes.AsNumericLiteral(value) is { } literal
            ? (value is UnaryExpr { Operator: "-" } ? "-" : "") + literal.RawValue
            : null;
    }

    private static string EmitCoercedCore(
        AstNode value, TypeRef? targetType, bool typeUntypedNone)
    {
        if (targetType is not null && Analysis.Binding.ResultFlow.Branches(value)
            && _typeAnalysis?.BindType(targetType) is { } branchSlot)
            return EmitResultsAtSlot(value, branchSlot);
        if (targetType is not null
            && value is LiteralExpr { Kind: LiteralKind.String } strLit
            && CommonEmitter.EmitStringLiteralScalar(targetType.Name, EmitLiteral(strLit)) is { } scalar)
        {
            return scalar;
        }
        // `None` alone emits the untyped `default` literal, which only
        // compiles where the context supplies a target type. Only callers
        // whose emission site is NOT target-typed opt in (a manifest's
        // `var __expected = …`); construct fields and call arguments keep
        // the bare `default`, which C# target-types with full trait-context
        // resolution this method does not have.
        if (typeUntypedNone && targetType is not null && IsUntypedNone(value))
            return TypedNone(value, CommonEmitter.ResolveType(targetType));
        if (targetType?.Name is "Rational" or "Decimal"
            && ExactLiteralText(value) is { } literalText)
        {
            var captured = $"global::Trulic.Runtime.Rational.ParseExact(\"{literalText}\")";
            return targetType.Name == "Decimal" ? captured + ".ToDecimalExact()" : captured;
        }
        if (WideDecimalConstant(value, targetType?.Name) is { } wideDecimal)
            return wideDecimal;
        // `Some(x)` infers its element type from the emitted argument, which
        // for an integer literal is `int` — not the `long`/`decimal` the
        // declared target carries. A boxed Option<int> never equals an
        // Option<long>, so pin the element type — but only for scalar
        // elements: user types infer correctly from the value, and trait
        // names would need the EmitContext interface renaming this method
        // does not have.
        if (value is SomeExpr someValue
            && targetType is { Name: "Option", TypeArgs.Count: 1 }
            && targetType.TypeArgs[0] is { TypeArgs.Count: 0 } scalarElement
            && CommonEmitter.MapType(scalarElement.Name) != scalarElement.Name)
        {
            return $"{EmittedTypeNames.Option}.Some<{CommonEmitter.ResolveType(scalarElement)}>({EmitCoerced(someValue.Value, scalarElement)})";
        }
        // An `Option` element: each layer takes its type, so `Some(None)` and
        // `Some(Some(4))` at an `Option<Option<Integer>>` slot compile.
        if (value is SomeExpr nestedSome
            && targetType is { Name: "Option", TypeArgs: [{ Name: "Option" }] }
            && _typeAnalysis is { } nestedAnalysis
            && nestedAnalysis.BindType(targetType) is { } nestedTarget
            && EmitSomeAt(nestedSome, nestedTarget, nestedAnalysis) is { } nestedEmitted)
        {
            return nestedEmitted;
        }
        // An alias element lands inside the `Some`, as the value lands at a slot
        // of the alias itself: C# converts neither `Option<T>` to `Option<A>`
        // nor through a chain of aliases (#1127).
        if (value is SomeExpr aliasSome
            && targetType is { Name: "Option", TypeArgs.Count: 1 }
            && _typeAnalysis is { } analysis
            && analysis.BindType(targetType.TypeArgs[0]) is { } aliasElement
            && analysis.ResolveBaseType(aliasElement) is { AliasHops: > 0 })
        {
            return $"{EmittedTypeNames.Option}.Some<{CommonEmitter.SpellBoundType(aliasElement, BoundTypeNamespace)}>"
                + $"({EmitCoerced(aliasSome.Value, aliasElement, typeUntypedNone)})";
        }
        // The one spelling of a `Bytes` literal: a list of byte values in a
        // Bytes slot (language reference §10.1). The array the construction
        // reads never escapes `TrulicBytes.From`.
        if (targetType is { Name: "Bytes" } && value is ListExpr list)
            return $"{EmittedTypeNames.TrulicBytes}.From(new byte[] {{ {string.Join(", ", list.Elements.Select(element => element is BinaryExpr or UnaryExpr { Operand: not LiteralExpr } ? $"checked((byte)({Emit(element)}))" : Emit(element)))} }})";
        if (targetType is { Name: "List", TypeArgs.Count: 1 }
            && EmitListForElement(value, new ListElement(null, targetType.TypeArgs[0])) is { } typedList)
        {
            return typedList;
        }
        // Fold seed width — the scalar sibling of the list-literal pin in
        // EmitList. A seeded fold whose seed is a bare integer literal emits
        // `Aggregate(0, …)`, whose `int` seed fixes TAccumulate=int against
        // the receiver's `long`/`decimal` elements (CS0266/CS1662). The
        // declared scalar this position targets IS the fold's accumulator
        // type, so pin the seed to its C# width. Only the built-in numeric
        // scalars determine a width — a constrained alias cannot be resolved
        // at this altitude and declines; the pin itself fires only on the
        // integer-literal seed shapes the classifier recognizes (see
        // EmitAggregateArgs), everything else keeps today's emit.
        if (value is CallExpr call
            && targetType is { Name: "Integer" or "Decimal", TypeArgs.Count: 0 })
        {
            return EmitCall(call, new IntrinsicCallSlots(CommonEmitter.MapType(targetType.Name), null));
        }
        if (EmitIntrinsicCallAtListSlot(value, targetType) is { } atListSlot)
            return atListSlot;
        return Emit(value);
    }

    /// <summary>
    /// An intrinsic call at a list slot, with the slot threaded into its
    /// arguments: a <c>fold</c>'s list seed (#784) and a <c>map</c>'s constant
    /// callback (#1075) take it, and a <c>fold</c>'s <c>None</c> seed takes an
    /// <c>Option</c> slot (#1213). Null for any other call or slot.
    /// </summary>
    private static string? EmitIntrinsicCallAtListSlot(AstNode value, TypeRef? targetType) =>
        value is CallExpr call
        && (targetType is { Name: "List", TypeArgs.Count: 1 }
            || (targetType is { Name: "Option", TypeArgs.Count: 1 } && IsNoneSeededFold(call)))
        && IntrinsicReceiverOf(call.Target) is not null
        && _typeAnalysis?.BindType(targetType) is { } listSlot
            ? EmitCall(call, new IntrinsicCallSlots(null, listSlot))
            : null;

    /// <summary>
    /// The element type of a list slot: the bound type where the module
    /// analysis gives one, so that a foreign element keeps its declaration,
    /// and the written type otherwise.
    /// </summary>
    private readonly record struct ListElement(Analysis.BoundType? Bound, TypeRef Type)
    {
        public string Render() => Bound is { } bound
            ? CommonEmitter.SpellBoundType(bound, BoundTypeNamespace)
            : CommonEmitter.ResolveType(Type);
    }

    /// <summary>
    /// A list literal or <c>List.Repeat</c> at a slot of a list type, which
    /// may be an alias over one: the owner builds the base list, and each
    /// alias of the path then converts it. Null when the slot is no list.
    /// </summary>
    private static string? EmitListAtSlot(
        AstNode value,
        Analysis.BoundType slot,
        Func<AstNode, string>? emitElement = null,
        Func<AstNode, string>? emitCount = null)
    {
        if (_typeAnalysis?.ResolveBaseType(slot) is not
            {
                Base:
                {
                    Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" },
                    TypeArguments: [var element],
                },
            } resolved)
        {
            return null;
        }
        // Each result takes the slot, so a branch that is an alias value or a
        // list of another spelling lands as it does alone (#1139), and an
        // empty row result takes the slot's element (#888).
        if (Analysis.Binding.ResultFlow.Branches(value))
        {
            if (emitElement is not null || emitCount is not null)
                return null;
            return EmitResultsAtSlot(value, slot);
        }
        if (value is CallExpr
            {
                Target: MemberAccessExpr { Object: var receiver, MemberName: "add" },
                Arguments: [var argument],
            }
            && IsListBuilder(receiver)
            && EmitListAtSlot(receiver, resolved.Base) is { } emittedReceiver)
        {
            // A `switch` or conditional receiver needs its parentheses back
            // before `.Add`, as EmitReceiver gives any other receiver.
            var addedTo = ReceiverStaysBare(receiver) ? emittedReceiver : $"({emittedReceiver})";
            var added = $"{addedTo}.Add({EmitListElement(argument, new ListElement(element, element.Type))})";
            return resolved.AliasHops > 0 ? LandUpThePath(added, resolved) : added;
        }
        var list = EmitListForElement(value, new ListElement(element, element.Type), emitElement, emitCount);
        return list is not null && resolved.AliasHops > 0 ? LandUpThePath(list, resolved) : list;
    }

    /// <summary>
    /// The one owner of a list built in a slot whose element type is declared:
    /// the <c>[...]</c> literal and <c>List.Repeat(item, count)</c>. The C#
    /// type argument and each element come from the slot, not from the elements,
    /// so <c>[None]</c> and <c>List.Repeat(0, 4)</c> take the slot's width.
    /// A <c>None</c> element is typed (<see cref="TypedNone"/>): a bare
    /// <c>default</c> as the only argument of <c>Of&lt;T&gt;(params T[])</c>
    /// binds to the array and gives a null array. A caller that stages its
    /// leaves passes its own element and count emitters. Returns null for any
    /// other value.
    /// </summary>
    private static string? EmitListForElement(
        AstNode value,
        ListElement element,
        Func<AstNode, string>? emitElement = null,
        Func<AstNode, string>? emitCount = null)
    {
        emitElement ??= node => EmitListElement(node, element);
        emitCount ??= Emit;
        var elementCs = element.Render();
        if (value is ListExpr list)
            return $"{EmittedTypeNames.TrulicList}.Of<{elementCs}>({string.Join(", ", list.Elements.Select(emitElement))})";
        if (value is CallExpr call && IsListRepeat(call))
            return $"{EmittedTypeNames.TrulicList}.Repeat<{elementCs}>({emitElement(call.Arguments[0])}, {emitCount(call.Arguments[1])})";
        return null;
    }

    /// <summary>One element of a list at its slot's element type.</summary>
    private static string EmitListElement(AstNode node, ListElement element)
    {
        if (IsUntypedNone(node))
            return TypedNone(node, element.Render());
        if (element.Bound is not { } bound)
            return EmitCoerced(node, element.Type, typeUntypedNone: true);
        if (node is SomeExpr some
            && _typeAnalysis is { } analysis
            && EmitSomeAt(some, bound, analysis) is { } typedSome)
        {
            return typedSome;
        }
        return EmitCoerced(node, bound, typeUntypedNone: true);
    }

    /// <summary>
    /// A typeless <c>None</c> value at the C# type <paramref name="csType"/>. A
    /// bare <c>None</c> is <c>default(T)</c>. A value that branches
    /// (<see cref="IsUntypedNoneFlow"/>) keeps its conditions and its branch
    /// recording, and the cast gives the branches their type.
    /// </summary>
    private static string TypedNone(AstNode value, string csType) =>
        Analysis.Binding.ResultFlow.Branches(value) ? $"(({csType})({Emit(value)}))" : $"default({csType})";

    /// <summary>
    /// A typeless <c>None</c> (<see cref="IsUntypedNone"/>), or a value each of
    /// whose results (<see cref="Analysis.Binding.ResultFlow"/>) is one: the
    /// shapes the slot owner types by the <c>Option</c> slot they fill.
    /// </summary>
    private static bool IsUntypedNoneFlow(AstNode node) =>
        IsUntypedNone(node)
        || Analysis.Binding.ResultFlow.Branches(node)
           && Analysis.Binding.ResultFlow.Leaves(node).ToList() is { Count: > 0 } leaves
           && leaves.All(IsUntypedNone);

    /// <summary>
    /// A list literal, a <c>List.Repeat</c>, or a value one of whose result
    /// leaves (<see cref="Analysis.Binding.ResultFlow"/>) is one at any
    /// depth: the values that take the list type of their slot
    /// (<see cref="EmitListAtSlot"/>).
    /// </summary>
    private static bool IsListBuilder(AstNode node) =>
        Analysis.Binding.ResultFlow.Leaves(node).Any(leaf =>
            leaf is ListExpr
            || IsListRepeat(leaf)
            || leaf is CallExpr { Target: MemberAccessExpr { Object: var receiver, MemberName: "add" } }
               && IsListBuilder(receiver));

    private static bool IsListRepeat(AstNode node) =>
        node is CallExpr call
        && Analysis.Binding.ListBuilders.IsRepeat(call)
        && IntrinsicConstructorFor(call) is not null;

    /// <summary>
    /// Whether <paramref name="node"/>'s own kind is one that <see cref="Emit"/>
    /// lowers as a C# expression — a <em>shallow</em> classifier, the single
    /// source of truth for which node kinds are expression-emittable. It does
    /// <b>not</b> inspect children: a <see cref="MatchExpr"/> returns <c>true</c>
    /// even when an arm body is a block, so <see cref="Emit"/> can still throw
    /// while lowering that child. Depth is the caller's job — the analyzer
    /// (TRULIC2050) walks the tree and applies this gate per node, so the
    /// friendly diagnostic and the codegen guard agree on the per-node verdict.
    /// Returns <c>false</c> for blocks, statements, and declarations: kinds that
    /// only lower in statement position (or not at all). An
    /// <see cref="ExprStatement"/> is transparent — emittable exactly when its
    /// wrapped expression is, mirroring the unwrap in <see cref="Emit"/>.
    /// </summary>
    public static bool CanEmit(AstNode node) => node switch
    {
        LiteralExpr or IdentifierExpr or QualifiedIdentifierExpr or BinaryExpr
            or UnaryExpr or CallExpr or MemberAccessExpr or IndexExpr or WithExpr
            or MatchExpr or TableExpr or ConstructExpr or SomeExpr or NoneExpr
            or IfExpr or ListExpr or RoundedExpr or FieldAssignment
            or LambdaExpr => true,
        ExprStatement es => CanEmit(es.Expression),
        _ => false,
    };

    /// <summary>A read of an <c>Option</c> that a guard proves holds a value,
    /// at a place that wants the payload (#1360): the read, then
    /// <c>.Value</c>.</summary>
    private static string Unwrapped(string read) =>
        System.Text.RegularExpressions.Regex.IsMatch(read, @"^@?[A-Za-z_][\w.@]*$") ? $"{read}.Value" : $"({read}).Value";

    /// <summary>Emits a C# expression from an AST node. A read the typer
    /// marks as unwrapped (#1360) gets <c>.Value</c> after it.</summary>
    public static string Emit(AstNode node)
    {
        var read = node switch
        {
            // A call the statement's prelude hoisted reads as its temp (#694).
            { } hoisted when HoistedTextOf(hoisted) is { } hoistedText => hoistedText,
            // Constant arithmetic, a negation of it among them, is folded whole, so
            // no intermediate is one the host overflows on.
            LiteralExpr { Kind: LiteralKind.String } lit
                when _literalOperandTypes is { } typed
                     && typed.TryGetValue(lit.Location, out var scalarType)
                     && CommonEmitter.EmitStringLiteralScalar(scalarType, EmitLiteral(lit)) is { } scalar => scalar,
            LiteralExpr lit => EmitLiteral(lit),
            IdentifierExpr id => EmitIdentifier(id),
            // A parenless member on a byte string spelled as a bare dotted name —
            // a field inside its own shape's `check`. Same table, same reason as
            // the member-access form below; only the spelling differs.
            QualifiedIdentifierExpr bytesQualified
                when BytesShapeOf(bytesQualified) is { } qualifiedShape
                     && BytesReceiverOf(bytesQualified) is { } qualifiedReceiver
                => FormatTemporal(qualifiedShape, Emit(qualifiedReceiver)),
            QualifiedIdentifierExpr intrinsicQualified
                when IntrinsicOperationOf(intrinsicQualified) is { } operation
                     && IntrinsicReceiverOf(intrinsicQualified) is { } receiver
                => EmitIntrinsicOperation(
                    operation, intrinsicQualified, receiver, [],
                    emittedReceiver: intrinsicQualified.Parts.Count > 2
                        ? EmitPath(intrinsicQualified, intrinsicQualified.Parts.Count - 1)
                        : null),
            QualifiedIdentifierExpr qid when GenericUnionSpelling(qid, qid) is { } instance => $"{instance}.{qid.Parts[^1]}",
            QualifiedIdentifierExpr qid => EmitQualifiedIdentifier(qid),
            BinaryExpr bin => EmitBinary(bin),
            UnaryExpr un => EmitUnary(un),
            CallExpr call => EmitCall(call),
            // `.Length` is an intrinsic, not a host member: it lowers to the
            // runtime's TrulicString.Length overloads so a string counts Unicode
            // code points (#375) while lists, maps, and arrays keep their element
            // count — the emitter has no receiver types, so C# overload resolution
            // dispatches (and a constrained string alias resolves via its implicit
            // conversion to string).
            // A time component — `local.Date`, `d.DayOfWeek`, `t.Hour` (#795,
            // ADR-0029). Ordered FIRST among the member forms. A passthrough emits
            // a host member with the wrong type: `.Date` on a host `System.DateTime`
            // gives another `System.DateTime`, and `.DayOfWeek` gives the host
            // enumeration.
            MemberAccessExpr component when TemporalShapeOf(component, 0) is { } shape
                => FormatTemporal(shape, EmitResolvedReceiver(component.Object)),
            // A member on a `Bytes` receiver whose lowering the general path would
            // get wrong: `.Reverse` gives a byte string back where the collection
            // path gives a list, and an alias-typed receiver needs its wrapper
            // peeled, which no static helper's argument conversion reaches past
            // one hop. Ordered before `Length` and the zero-argument route for
            // those two reasons.
            MemberAccessExpr bytesMember when BytesShapeOf(bytesMember) is { } bytesShape
                => FormatTemporal(bytesShape, Emit(bytesMember.Object)),
            MemberAccessExpr { MemberName: "Length" } ma when !ReadsDeclaredMember(ma) => EmitLength(EmitResolvedReceiver(ma.Object), SourceTypeOf(ma.Object)),
            // `.Text` is the EXPLICIT invariant rendering (#724); `String + T`
            // emits no implicit `ToString()`. Like
            // `.Length` it is a compiler-known projection, not a host member: a
            // passthrough would emit `x.Text` and reach CS1061, and on a mapped host
            // type it would be untyped passthrough (#739). One runtime owner, so a
            // value reads the same in a domain string and in a diagnostic.
            MemberAccessExpr { MemberName: "Text" } tx when !ReadsDeclaredMember(tx) =>
                EmitTextProjection(EmitResolvedReceiver(tx.Object), SourceTypeOf(tx.Object)),
            // Every OTHER zero-argument intrinsic, written without parentheses.
            // `Length` and `Text` are spelled out above because they lower to a
            // helper rather than through EmitCall; the rest lower exactly as their
            // call form does, so they are routed to it instead of being given a
            // second lowering here. Without this they reached the passthrough below
            // and emitted a C# member that does not exist — CS1061 on a program
            // analysis accepted (#729). An intrinsic that TAKES an argument is not
            // routed: parenless, it names no complete operation.
            MemberAccessExpr ma when Analysis.IntrinsicMemberCalls.ZeroArgument(ma.MemberName) && !ReadsDeclaredMember(ma)
                => EmitZeroArgumentIntrinsic(ma),
            MemberAccessExpr ma => DeclaredMember(
                UnwrapAliasOfADeclaration(SourceTypeOf(ma.Object), ma.MemberName, EmitReceiver(ma.Object)), ma.MemberName,
                declared: ReadsDeclaredMember(ma)),
            IndexExpr idx => $"{Emit(idx.Collection)}[{Emit(idx.Index)}]",
            WithExpr with => EmitWith(with),
            MatchExpr match => EmitMatch(match),
            TableExpr table => EmitTable(table),
            ConstructExpr ctor => EmitConstruct(ctor),
            SomeExpr some => EmitSome(some),
            NoneExpr => "default",
            IfExpr ife => EmitIfExpr(ife),
            ListExpr list => EmitList(list),
            RoundedExpr rounded => EmitRounded(rounded),
            FieldAssignment fa => EmitFieldAssignment(fa),
            LambdaExpr lambda => EmitLambdaExpr(lambda),
            // The match-arm parser fallbacks (StatementParser.Statement.Try())
            // wrap any expression body in an ExprStatement before falling
            // through to the bare Expr branch — so `Draft => 0` arms arrive
            // here as ExprStatement(LiteralExpr 0). Transparently unwrap.
            ExprStatement es => Emit(es.Expression),
            // The verify subject keyword `it` (ADR-0012) must be lowered to a
            // concrete subject call (SubjectApplicationLowerer) before emission;
            // reaching it here is a bug in the manifest lowering, not user input.
            ItExpr => throw new InvalidOperationException(
                "ExpressionEmitter reached a raw `it` subject keyword; verify rows must be lowered "
                + "via SubjectApplicationLowerer before emission."),
            // Fail closed: a node that is not expression-emittable must not
            // render as `/* unsupported expr: X */` — uncompilable C# that surfaces
            // only when the generated code is compiled. Throwing here makes that
            // a loud codegen failure. Reaching it on user input is
            // a compiler bug: the analyzer (TRULIC2050) rejects non-expression
            // constructs in expression position first, via the same CanEmit gate.
            _ => throw new InvalidOperationException(
                $"ExpressionEmitter cannot lower {node.GetType().Name} as a C# expression; "
                + "it is not expression-emittable (see ExpressionEmitter.CanEmit / TRULIC2050)."),
        };
        return _typeAnalysis?.Typed.Unwraps(node) == true ? Unwrapped(read) : read;
    }

    /// <summary>The length of a list, a map, a string or a byte string, with
    /// the element types of a list or a map spelled.</summary>
    private static string EmitLength(string receiver, Analysis.BoundType? receiverType)
    {
        var types = CollectionTypes.Of(receiverType);
        var arguments = types.Key is not null ? $"<{types.Key}, {types.Value}>"
            : types.Element is not null && !types.Text ? $"<{types.Element}>"
            : "";
        return $"{EmittedTypeNames.TrulicString}.Length{arguments}({receiver})";
    }

    /// <summary>
    /// The C# types a collection lowering spells as type arguments (#1241):
    /// a list's element, a map's key and value and the pair it walks as, or a
    /// string, whose elements are one-code-point strings. All null where the
    /// receiver's type is not known, and the host is then left to infer.
    /// </summary>
    private sealed record CollectionTypes(string? Element, string? Key, string? Value, bool Text)
    {
        public static readonly CollectionTypes None = new(null, null, null, false);

        public static CollectionTypes Of(Analysis.BoundType? type)
        {
            if (type is null || _typeAnalysis?.ResolveBaseType(type)?.Base is not { } resolved)
                return None;
            return resolved switch
            {
                { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var element] } =>
                    new(CommonEmitter.ResolveType(element), null, null, false),
                { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var key, var value] } =>
                    new($"{EmittedFrameworkTypeNames.KeyValuePair}<{CommonEmitter.ResolveType(key)}, {CommonEmitter.ResolveType(value)}>",
                        CommonEmitter.ResolveType(key), CommonEmitter.ResolveType(value), false),
                { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "String" } } => new("string", null, null, true),
                _ => None,
            };
        }
    }

    /// <summary>The types one intrinsic call spells: its receiver's, the
    /// element of what it gives back, and the key its callback computes.</summary>
    private sealed record IntrinsicTypes(
        CollectionTypes Receiver, string? Result, string? ResultElement, string? Key, Analysis.BoundType? ResultType = null)
    {
        public static readonly IntrinsicTypes None = new(CollectionTypes.None, null, null, null);

        /// <summary>The element a host sequence call gives: none over a
        /// string, whose host elements are <c>char</c>s.</summary>
        public string? HostResultElement => Receiver.Text ? null : ResultElement ?? Receiver.Element;

        /// <summary>The type arguments of <paramref name="hostMember"/>, or
        /// empty where a type is unknown.</summary>
        public string ArgumentsOf(string hostMember, int argumentCount)
        {
            var e = Receiver.Element;
            string?[] arguments = hostMember switch
            {
                ".Select" => [e, ResultElement],
                ".Where" or ".Any" or ".All" or ".TrulicSum" or ".TrulicCount" => [e],
                ".TrulicSortBy" => argumentCount == 2 ? [e] : [e, Key],
                ".TrulicMinBy" or ".TrulicMaxBy" => [e, Key],
                ".TrulicKeys" or ".TrulicValues" => [Receiver.Key, Receiver.Value],
                ".Aggregate" => argumentCount == 2 ? [e, Result] : [e],
                _ => [],
            };
            return arguments.Length == 0 || arguments.Any(argument => argument is null)
                ? ""
                : $"<{string.Join(", ", arguments)}>";
        }
    }

    /// <summary>The types of an intrinsic member call at <paramref name="site"/>,
    /// over <paramref name="receiver"/>, from the typed table.</summary>
    private static IntrinsicTypes IntrinsicTypesOf(
        AstNode? site, Analysis.BoundType? receiver, IReadOnlyList<AstNode> arguments,
        Analysis.BoundType? segmentResult = null, bool segment = false)
    {
        if (site is null) return IntrinsicTypes.None;
        receiver ??= _typeAnalysis?.Typed.ReceiverOf(site)
            ?? (site is MemberAccessExpr member ? _typeAnalysis?.Typed.TypeOf(member.Object) : null)
            ?? (site is QualifiedIdentifierExpr { Parts.Count: > 1 } receiverPath
                ? _typeAnalysis?.Typed.PathPrefixTypeOf(receiverPath.Location, receiverPath.Parts.Count - 1)
                : null);
        // A segment inside a path has the type of the path up to it, not of
        // the whole path.
        var result = segment
            ? segmentResult
            : (site is QualifiedIdentifierExpr path
                  ? _typeAnalysis?.Typed.PathPrefixTypeOf(path.Location, path.Parts.Count)
                  : null)
              ?? _typeAnalysis?.Typed.TypeOf(site);
        var resultElement = result is not null
            && _typeAnalysis?.ResolveBaseType(result)?.Base is
                { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" or "Option" }, TypeArguments: [var element] }
            ? CommonEmitter.ResolveType(element)
            : null;
        var key = arguments.Count > 0 && arguments[^1] is LambdaExpr callback
            && _typeAnalysis?.Typed.TypeOf(callback.Body is ExprStatement { Expression: var body } ? body : callback.Body) is { } keyType
            ? CommonEmitter.ResolveType(keyType)
            : null;
        return new IntrinsicTypes(
            CollectionTypes.Of(receiver),
            result is null ? null : CommonEmitter.ResolveType(result),
            resultElement,
            key,
            result);
    }

    private static string EmitResolvedReceiver(AstNode receiver)
    {
        var emitted = Emit(receiver);
        return SourceTypeOf(receiver) is { } source
               && _typeAnalysis?.ResolveBaseType(source) is { } resolved
            ? UnwrapAlias(emitted, resolved.AliasHops)
            : emitted;
    }

    private static string EmitTextProjection(string receiver, Analysis.BoundType? receiverType)
    {
        var method = receiverType is not null
                     && _typeAnalysis?.ResolvedDeclarationOf(receiverType)?.Declaration is EnumDecl
            ? "OfEnum"
            : "Of";
        // The receiver arrives read through its aliases, so the type argument
        // is the enum the aliases end at.
        return method == "OfEnum"
            ? $"{EmittedTypeNames.TrulicText}.OfEnum<{CommonEmitter.ResolveType(_typeAnalysis!.ResolveBaseType(receiverType!)?.Base ?? receiverType!)}>({receiver})"
            : $"{EmittedTypeNames.TrulicText}.{method}({receiver})";
    }

    /// <summary>Emits a block of statements as C# code lines.</summary>
    /// <param name="resultReturnType">The T in Result&lt;T,E&gt; when inside a function that rejects.</param>
    /// <param name="resultErrorType">The E in Result&lt;T,E&gt; when inside a function that rejects.</param>
    /// <param name="rejectingFunctions">Map of function name → rejection type. It enables the
    /// propagation; a bare call reads it only without a channel registry (see
    /// <see cref="CarriesTheCallersChannel"/>).</param>
    public static string EmitBlock(Block block, string indent = "        ",
        string? resultReturnType = null, string? resultErrorType = null,
        IReadOnlyDictionary<string, string>? rejectingFunctions = null, int firstTemp = 0)
    {
        // One temp counter per BODY, not per block: a nested block's temps
        // share the enclosing C# scope, so a counter restarted per block
        // names an outer temp again (CS0136).
        if (_blockDepth == 0)
        {
            _tempCounter = firstTemp;
        }
        _blockDepth++;
        try
        {
            return EmitBlockCore(block, indent, resultReturnType, resultErrorType, rejectingFunctions, ref _tempCounter);
        }
        finally
        {
            _blockDepth--;
        }
    }

    [ThreadStatic]
    private static int _tempCounter;

    [ThreadStatic]
    private static int _blockDepth;

    [ThreadStatic]
    private static IReadOnlyDictionary<LetStatement, string>? _sourceBindingNames;

    internal static void SetSourceBindingNames(
        IReadOnlyDictionary<LetStatement, string>? sourceBindingNames) =>
        _sourceBindingNames = sourceBindingNames;

    private static string EmitBlockCore(Block block, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions, ref int tempCounter)
    {
        var sb = new StringBuilder();
        foreach (var stmt in block.Statements)
        {
            sb.Append(EmitStatement(stmt, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter));
        }
        if (block.TrailingExpr is not null)
        {
            // #344: map the trailing/return expression to its .trulic line.
            sb.Append(StatementLineStore(block.TrailingExpr.Location, indent));
            sb.Append(LineDirective(block.TrailingExpr.Location, indent));
            // A statement-shaped match (arms that return/reject via blocks)
            // lowers to a switch statement; its arms drive control flow
            // directly, so it must not be wrapped in `return Result.Ok(...)`.
            var propagated = StatementRulePropagates(block.TrailingExpr, resultErrorType, rejectingFunctions);
            var hoisted = EmitHoistPrelude(sb, block.TrailingExpr, indent,
                resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter,
                exempt: propagated ? block.TrailingExpr : null);
            try
            {
                if (block.TrailingExpr is MatchExpr trailingMatch && BlockReturnSemantics.IsStatementShaped(trailingMatch))
                    sb.Append(EmitMatchStatement(trailingMatch, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter));
                else if (block.TrailingExpr is MatchExpr valueMatch && !propagated)
                    sb.Append(EmitMatchReturn(valueMatch, indent, resultReturnType, resultErrorType));
                else if (propagated)
                    sb.AppendLine($"{indent}return {ReturnOperand(Emit(block.TrailingExpr))};");
                else
                    sb.AppendLine($"{indent}return {ReturnOperand(EmitResultOk(block.TrailingExpr, resultReturnType, resultErrorType))};");
            }
            finally
            {
                ReleaseHoisted(hoisted);
            }
        }
        return sb.ToString();
    }

    /// <summary>Emits a single statement.</summary>
    public static string EmitStatement(AstNode node, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions, ref int tempCounter, bool mapSource = true)
    {
        var sb = new StringBuilder();
        // #344: map this statement back to its .trulic line. Injected
        // instrumentation (RecordBranch, below) re-asserts #line default, and
        // the next statement re-asserts its own #line, so synthetic code never
        // inherits a user location.
        if (mapSource)
        {
            sb.Append(StatementLineStore(node.Location, indent));
            sb.Append(LineDirective(node.Location, indent));
        }
        // The hoist reads the statement's straight-line expression positions;
        // the blocks an `if` or a statement-shaped `match` carries hoist inside
        // themselves. The top-level value the statement rule propagates on its
        // own is exempt, and its arguments are not.
        var (hoistRoot, exempt) = node switch
        {
            LetStatement let => (let.Value, StatementRulePropagates(let.Value, resultErrorType, rejectingFunctions) ? let.Value : null),
            ReturnStatement ret => (ret.Value, StatementRulePropagates(ret.Value, resultErrorType, rejectingFunctions) ? ret.Value : null),
            RejectStatement rej => (rej.Error, null),
            EmitStatement emit => (emit.Event, null),
            IfStatement ifs => (ifs.Condition, null),
            ExprStatement { Expression: MatchExpr matchExprStmt } => (matchExprStmt, null),
            ExprStatement expr => (expr.Expression, StatementRulePropagates(expr.Expression, resultErrorType, rejectingFunctions) ? expr.Expression : null),
            _ => (node, null),
        };
        var hoisted = EmitHoistPrelude(sb, hoistRoot, indent,
            resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter, exempt);
        try
        {
            EmitStatementCore(sb, node, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter);
        }
        finally
        {
            ReleaseHoisted(hoisted);
        }
        return sb.ToString();
    }

    private static void EmitStatementCore(StringBuilder sb, AstNode node, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions, ref int tempCounter)
    {
        switch (node)
        {
            case LetStatement let:
                // #465: escape the binding site so a `let event = …` (a C#
                // keyword) declares `@event` — matching how body references to
                // it lower via EmitIdentifier — instead of uncompilable C#.
                var letName = CommonEmitter.EscapeCSharpIdentifier(let.Name);
                string letType;
                if (StatementRulePropagates(let.Value, resultErrorType, rejectingFunctions))
                {
                    var temp = $"@__trulic_r{tempCounter++}";
                    letType = EmittedTypeOf(let.Value);
                    sb.AppendLine($"{indent}{EmittedTypeNames.Result}<{letType}, {resultErrorType}> {temp} = {Emit(let.Value)};");
                    sb.AppendLine($"{indent}if ({temp}.IsError) return {ReturnOperand($"{EmittedTypeNames.Result}.Error<{resultReturnType}, {resultErrorType}>({temp}.Error)")};");
                    // The success value lands at a written type as any value
                    // at an annotation does (§3.3.1).
                    var held = $"{temp}.Value";
                    if (let.TypeAnnotation is not null
                        && _typeAnalysis?.BindType(let.TypeAnnotation) is { } annotated
                        && LandPropagated(held, let.Value, annotated) is { } landed)
                    {
                        letType = CommonEmitter.ResolveType(let.TypeAnnotation);
                        held = landed;
                    }
                    sb.AppendLine($"{indent}{letType} {letName} = {held};");
                }
                else
                {
                    // A `let` over whole-number constants alone is the binder's
                    // `Integer`, so it is a `long` whatever the constants'
                    // spelling, as the proof reads it (#1211).
                    var constantLet = let.TypeAnnotation is null
                        && Analysis.Binding.WholeNumberConstants.AllResultsFold(let.Value);
                    letType = let.TypeAnnotation is not null
                        ? CommonEmitter.ResolveType(let.TypeAnnotation)
                        : constantLet ? "long" : EmittedTypeOf(let.Value);
                    // An annotated let is a typed context: coerce the value like
                    // a return value (#502), so a whole rounded result takes the
                    // annotated width (#359). An unannotated one is the binder's
                    // `Integer` (#749, the typed table), or the type a use gives
                    // it, where a stored container it holds lands as at an annotation
                    // (§3.15.3).
                    var pin = let.TypeAnnotation is null ? _typeAnalysis?.Typed.PinOf(let) : null;
                    if (let.Value is MatchExpr letMatch)
                    {
                        var stagedName = $"@__trulic_m{tempCounter++}";
                        sb.AppendLine($"{indent}{letType} {stagedName} = default!;");
                        var join = let.TypeAnnotation is null ? UntargetedJoinOf(letMatch) : null;
                        sb.Append(EmitMatchAssignment(letMatch, stagedName, indent, arm =>
                        {
                            var value = arm is ExprStatement { Expression: var expression } ? expression : arm;
                            return let.TypeAnnotation is not null
                                ? EmitCoerced(value, let.TypeAnnotation)
                                : EmitBranchValue(value, join);
                        }));
                        sb.AppendLine($"{indent}{letType} {letName} = {stagedName};");
                    }
                    else if (let.Value is TableExpr letTable
                             && !CanEmitDirectBooleanTable(letTable, LiveRows(letTable)))
                    {
                        var stagedName = $"@__trulic_m{tempCounter++}";
                        sb.AppendLine($"{indent}{letType} {stagedName} = default!;");
                        var join = let.TypeAnnotation is null ? UntargetedJoinOf(letTable) : null;
                        sb.Append(EmitTableAssignment(letTable, stagedName, indent, row =>
                        {
                            var value = row is ExprStatement { Expression: var expression } ? expression : row;
                            return let.TypeAnnotation is not null
                                ? EmitCoerced(value, let.TypeAnnotation)
                                : EmitBranchValue(value, join);
                        }));
                        sb.AppendLine($"{indent}{letType} {letName} = {stagedName};");
                    }
                    else
                    {
                        var held = pin is not null && HoldsStoredOfAnotherType(let.Value, pin)
                            ? EmitCoerced(let.Value, pin)
                            : EmitCoerced(let.Value, let.TypeAnnotation);
                        sb.AppendLine($"{indent}{letType} {letName} = {held};");
                    }
                }
                // #344: capture the binding's value for the failure trace.
                // Cleartext: `let`-flow PII tainting is deferred (#344 follow-up),
                // and verify inputs are synthetic anyway.
                var sourceBindingName = _sourceBindingNames is not null
                    && _sourceBindingNames.TryGetValue(let, out var sourceName)
                        ? sourceName
                        : let.Name;
                sb.Append(EmitBindingRecord(letName, letType, sourceBindingName, pii: false, indent));
                break;

            case ReturnStatement ret:
                if (ret.Value is MatchExpr returnMatch
                    && !StatementRulePropagates(ret.Value, resultErrorType, rejectingFunctions)
                    && !CanEmitDirectBooleanSwitch(returnMatch, LiveArms(returnMatch)))
                {
                    sb.Append(EmitMatchReturn(returnMatch, indent, resultReturnType, resultErrorType));
                }
                else if (ret.Value is TableExpr returnTable
                    && !StatementRulePropagates(ret.Value, resultErrorType, rejectingFunctions)
                    && !CanEmitDirectBooleanTable(returnTable, LiveRows(returnTable)))
                {
                    sb.Append(EmitTableReturn(returnTable, indent, resultReturnType, resultErrorType));
                }
                else if (StatementRulePropagates(ret.Value, resultErrorType, rejectingFunctions))
                {
                    var returned = $"@__trulic_r{tempCounter}";
                    if (_successReturnType is not null
                        && LandPropagated($"{returned}.Value", ret.Value, _typeAnalysis?.BindType(_successReturnType)) is { } landed)
                    {
                        // The success value lands at the return type as any
                        // returned value does (§3.3.1); an error passes on.
                        tempCounter++;
                        sb.AppendLine($"{indent}{EmittedTypeNames.Result}<{EmittedTypeOf(ret.Value)}, {resultErrorType}> {returned} = {Emit(ret.Value)};");
                        sb.AppendLine($"{indent}if ({returned}.IsError) return {ReturnOperand($"{EmittedTypeNames.Result}.Error<{resultReturnType}, {resultErrorType}>({returned}.Error)")};");
                        sb.AppendLine($"{indent}return {ReturnOperand($"{EmittedTypeNames.Result}.Ok<{resultReturnType}, {resultErrorType}>({landed})")};");
                    }
                    else
                    {
                        // Both return Result<T, E> — pass through directly
                        sb.AppendLine($"{indent}return {ReturnOperand(Emit(ret.Value))};");
                    }
                }
                else
                {
                    sb.AppendLine($"{indent}return {ReturnOperand(EmitResultOk(ret.Value, resultReturnType, resultErrorType))};");
                }
                break;

            case RejectStatement rej:
                // With no Result context the fallback is a thrown exception;
                // `throw` is a statement here, never the operand of `return`
                // (which emitted the invalid `return throw …`). A function with
                // no `rejects` clause throws the alias's or record's rejection
                // the head's one reading names, and any other head's value.
                if (resultReturnType is not null && resultErrorType is not null)
                    sb.AppendLine($"{indent}return {ReturnOperand(EmitResultError(rej.Error, resultReturnType, resultErrorType))};");
                else
                    sb.AppendLine($"{indent}{Unexpected(OwnedValue(_typeAnalysis?.ClauseFreeReject(rej.Error).OwnedRejection) ?? Emit(rej.Error))};");
                break;

            case EmitStatement emit:
                // The event union is the base of an alias the value is
                // typed by (#1374), so the list takes the union's value.
                sb.AppendLine($"{indent}__intents.Add({EmitResolvedReceiver(emit.Event)});");
                break;

            case IfStatement ifs:
                // #42 branch instrumentation — same ID for then and else;
                // outcome distinguishes (1 = then taken, 0 = else taken).
                // The branch ID is allocated before the blocks are emitted,
                // so the branches inside them get larger IDs than this one.
                var ifBranchId = _emitBranchTracking ? NextBranchId() : 0;
                if (_emitBranchTracking)
                {
                    BranchTableCollector.Record(new EmittedBranchSite(ifBranchId, BranchSiteKind.If, ifs.Location,
                    [
                        new BranchOutcome(1, ifs.ThenBlock.Location, ifs.ThenBlock.End),
                        new BranchOutcome(0, ifs.ElseBlock?.Location ?? ifs.Location, ifs.ElseBlock?.End),
                    ]));
                }
                sb.AppendLine($"{indent}if ({EmitCondition(ifs.Condition)})");
                sb.AppendLine($"{indent}{{");
                sb.Append(RecordBranchCall(ifBranchId, 1, indent + "    "));
                sb.Append(EmitBlock(ifs.ThenBlock, indent + "    ", resultReturnType, resultErrorType, rejectingFunctions));
                sb.AppendLine($"{indent}}}");
                if (ifs.ElseBlock is not null)
                {
                    sb.AppendLine($"{indent}else");
                    sb.AppendLine($"{indent}{{");
                    sb.Append(RecordBranchCall(ifBranchId, 0, indent + "    "));
                    sb.Append(EmitBlock(ifs.ElseBlock, indent + "    ", resultReturnType, resultErrorType, rejectingFunctions));
                    sb.AppendLine($"{indent}}}");
                }
                else if (_emitBranchTracking)
                {
                    // No else block — still need to record the "else"
                    // outcome when the condition is false. Use a single
                    // else block carrying just the RecordBranch call.
                    sb.AppendLine($"{indent}else");
                    sb.AppendLine($"{indent}{{");
                    sb.Append(RecordBranchCall(ifBranchId, 0, indent + "    "));
                    sb.AppendLine($"{indent}}}");
                }
                break;

            case MatchExpr matchStmt:
                sb.Append(EmitMatchStatement(matchStmt, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter));
                break;

            case ExprStatement { Expression: MatchExpr matchExprStmt }:
                sb.Append(EmitMatchStatement(matchExprStmt, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter));
                break;

            case ExprStatement expr:
                if (StatementRulePropagates(expr.Expression, resultErrorType, rejectingFunctions))
                {
                    var temp = $"@__trulic_r{tempCounter++}";
                    sb.AppendLine($"{indent}{EmittedTypeNames.Result}<{EmittedTypeOf(expr.Expression)}, {resultErrorType}> {temp} = {Emit(expr.Expression)};");
                    sb.AppendLine($"{indent}if ({temp}.IsError) return {ReturnOperand($"{EmittedTypeNames.Result}.Error<{resultReturnType}, {resultErrorType}>({temp}.Error)")};");
                }
                else if (HoistedTextOf(expr.Expression) is not null)
                {
                    // The prelude already ran the call and merged its intents;
                    // its value is discarded, and a bare temp read is not a
                    // statement (CS0201).
                }
                else
                {
                    sb.AppendLine($"{indent}{Emit(expr.Expression)};");
                }
                break;

            default:
                // If it looks like an expression used as a statement in a block
                sb.AppendLine($"{indent}{Emit(node)};");
                break;
        }
    }

    /// <summary>Backward-compatible overload for callers that don't need rejection propagation.</summary>
    public static string EmitStatement(AstNode node, string indent = "        ",
        string? resultReturnType = null, string? resultErrorType = null)
    {
        var counter = 0;
        return EmitStatement(node, indent, resultReturnType, resultErrorType, null, ref counter);
    }

    /// <summary>
    /// Checks whether a value expression is a call to a function that rejects with the same
    /// error type as the current function, enabling auto-propagation.
    /// </summary>
    private static bool IsSameTypeRejectingCall(AstNode value,
        string? currentErrorType, IReadOnlyDictionary<string, string>? rejectingFunctions)
    {
        if (currentErrorType is null)
            return false;
        var currentErrorName = _rejectsSourceName ?? currentErrorType;
        // A civil conversion is a rejecting operation with no callee to look up
        // (#797). Its channel comes from the site map, which the analysis tier
        // filled from the same table the shape came from — so the wrapper and
        // the lowering can never disagree about which sites are Results.
        if (value is CallExpr { Target: MemberAccessExpr } conversion
            && TemporalRejectsOf(conversion) is { } union)
        {
            return _callerChannels is { } channels
                ? Analysis.TemporalRejection.IsCarriedBy(union, channels)
                : string.Equals(union, currentErrorName, StringComparison.Ordinal);
        }
        if (rejectingFunctions is null)
            return false;
        if (value is not CallExpr call)
            return false;
        var calleeName = RejectingCalleeName(call);
        if (calleeName is null)
            return false;
        return CarriesTheCallersChannel(call.Target, calleeName, currentErrorName, rejectingFunctions);
    }

    /// <summary>
    /// Whether the callee's rejection can travel the caller's channel — the same
    /// declared error type, not merely the same emitted spelling.
    /// <para>
    /// Both spellings are answered by <see cref="_visibleRejects"/>, where
    /// each channel was resolved in its own callee's scope, against the emitting
    /// module's index for the caller's. The project-wide map would answer for a
    /// namesake the module never imports (#704). Two modules may each declare
    /// <c>error E</c>: the spellings match and the types do not, and splicing
    /// one into the other is CS1503. Equally, an unrelated import declaring the
    /// name changes nothing — the two sides still resolve to one declaration, so
    /// the propagation stands.
    /// </para>
    /// <para>
    /// Either side unresolved is a decline. A module the emit was not given
    /// cannot be identified, and a wrong propagation costs a compile error while
    /// a missing one costs the wrapper this call did not have before.
    /// </para>
    /// <para>
    /// With no channel registry (an emitter test calling <see cref="EmitBlock"/>
    /// directly, or a parameter map built without owners) a BARE target reads
    /// the project-wide map, under the asymmetry <see cref="RejectingCalleeName"/>
    /// states.
    /// </para>
    /// </summary>
    private static bool CarriesTheCallersChannel(
        AstNode target, string calleeName, string currentErrorType,
        IReadOnlyDictionary<string, string> rejectingFunctions)
    {
        if (_visibleRejects is null)
        {
            return target is not QualifiedIdentifierExpr
                   && rejectingFunctions.TryGetValue(calleeName, out var projectWide)
                   && projectWide == currentErrorType;
        }

        if (!_visibleRejects.TryGetValue(calleeName, out var callee))
            return false;
        // Set inclusion (#751): every rejection the callee can raise travels
        // one of the caller's channels, whatever the clauses spell.
        if (CalleeChannelsIncluded(calleeName) is { } included)
            return included;
        if (callee.TypeName != currentErrorType)
            return false;

        // Fixed runtime channels and the extern channel have one identity in
        // every module. They have no declaring module in a source-domain index.
        if (Analysis.VariantDomains.IsBuiltInErrorName(currentErrorType)
            || string.Equals(currentErrorType, "ExternFault", StringComparison.Ordinal))
        {
            return true;
        }

        // The index's own first-wins lookup, which is the scope order the type
        // checker resolves a `rejects` clause by. A second rule here — say,
        // preferring an error domain over a same-named union — would answer
        // differently from the analyzer on the programs it refuses, and match it
        // on every program that compiles.
        var callerOwner = _emittingDomains?.DomainOf(currentErrorType)?.DeclaringModule;
        return callee.DeclaringModule is not null
               && callerOwner is not null
               && string.Equals(callee.DeclaringModule, callerOwner, StringComparison.Ordinal);
    }

    /// <summary>
    /// The function a call names, for the rejection-propagation lookup — or
    /// <c>null</c> when the call does not resolve to one (#634).
    /// <para>
    /// A qualified target is the common case, not the exception:
    /// <c>UfcsRewriter</c> qualifies every imported callee into its emitted
    /// functions class, and a same-module callee too when the host is not a
    /// function body (a transition, a fact, a check).
    /// </para>
    /// <para>
    /// The name alone cannot settle it, because the propagation map is keyed by
    /// bare name across the whole PROJECT and three other constructs wear call
    /// syntax — an INTRINSIC (<c>Bytes.FromHex("00ff")</c>), a variant
    /// CONSTRUCTION (<c>Status.Ready(1)</c>), an alias CONSTRUCTOR
    /// (<c>Quantity(5)</c> over <c>type Quantity: Integer</c>). Each would be
    /// claimed by a same-named rejecting function anywhere in the project, and
    /// wrapping any of them emits <c>.IsError</c> against a value that has no
    /// such member.
    /// </para>
    /// <para>
    /// So the name must resolve to a FUNCTION the emitting module can see:
    /// <see cref="IsIntrinsicallyLowered"/> and the variant owner rule the
    /// constructs out, and the callee registry — the module's own functions plus
    /// its imports, the same registry <see cref="EmitCall"/> coerces arguments
    /// through — must know the name. A decline costs only the propagation
    /// wrapper, which is the conservative direction.
    /// </para>
    /// <para>
    /// One asymmetry, deliberate: with no callee registry set (an emitter test
    /// calling <see cref="EmitBlock"/> directly) a BARE name is still taken, and
    /// a qualified one is not. A bare name in a rejecting body has no other
    /// resolution available; a qualified name has nothing to resolve it
    /// against, and guessing there is what this method exists to stop.
    /// </para>
    /// </summary>
    private static string? RejectingCalleeName(CallExpr call)
    {
        var target = call.Target;
        var name = target switch
        {
            IdentifierExpr id => id.Name,
            QualifiedIdentifierExpr { Parts.Count: >= 2 } qualified
                => qualified.Parts[qualified.Parts.Count - 1],
            _ => null,
        };
        if (name is null)
            return null;
        if (IsIntrinsicallyLowered(call))
            return null;
        if (IsVariantConstruction(target))
            return null;
        if (_calleeParams is not null)
            return _calleeParams.ContainsKey(name) ? name : null;
        return target is IdentifierExpr ? name : null;
    }

    private static string EmitResultOk(AstNode valueExpr, string? resultReturnType, string? resultErrorType)
    {
        // A return value sits in the declared success-type context: coerce it
        // so `return [];` against a List return, typed list element widths,
        // and date/uuid string literals compile (#502).
        var value = EmitCoerced(valueExpr, _successReturnType);
        if (resultReturnType is not null && resultErrorType is not null)
            return $"{EmittedTypeNames.Result}.Ok<{resultReturnType}, {resultErrorType}>({value})";
        return value;
    }

    internal static string EmitResultError(AstNode errorExpr, string? resultReturnType, string? resultErrorType)
    {
        var error = (_callerIsUnion && resultErrorType is not null ? EmitMixedRejectionWithAliases(errorExpr) : null)
            ?? AliasRejectionValue(errorExpr) ?? EmitResolvedReceiver(errorExpr);
        error = PropagatedError(error, resultErrorType);
        if (resultReturnType is not null && resultErrorType is not null)
            return $"{EmittedTypeNames.Result}.Error<{resultReturnType}, {resultErrorType}>({error})";
        // Without a Result context, as where codegen runs without analysis, the rejection is thrown.
        return Unexpected(error);
    }

    private static string? EmitMixedRejectionWithAliases(AstNode head)
    {
        if (!Analysis.Binding.ResultFlow.Branches(head)
            || SourceTypeOf(head)?.Identity is not Analysis.BoundTypeIdentity.BuiltIn { Name: "ValidationError" })
            return null;

        // From(object) needs the carried error type before the branch boxes its result.
        foreach (var leaf in Analysis.Binding.ResultFlow.Leaves(head))
            if (ErrorAliasOf(leaf) is not null)
                return EmitRejectionResults(head, EmittedTypeOf(head), EmitResolvedReceiver);
        return null;
    }

    /// <summary>The throw of a failed check in a function with no <c>rejects</c> clause.</summary>
    internal static string EmitUnclosedCheckRejection(AstNode head)
    {
        var exception = Analysis.Binding.ResultFlow.Branches(head)
            && Analysis.Binding.ResultFlow.Leaves(head).Any(leaf => UnclosedAliasRejectionValue(leaf) is not null)
                ? EmitRejectionResults(head, EmittedFrameworkTypeNames.InvalidOperationException, EmitThrowingCheckException)
                : EmitThrowingCheckException(head);
        return $"throw {exception}";
    }

    private static string EmitRejectionResults(AstNode result, string resultType, Func<AstNode, string> emitLeaf)
    {
        string EmitBranch(AstNode branch) => EmitRejectionResults(branch, resultType, emitLeaf);

        return result switch
        {
            IfExpr conditional => EmitIfExpr(conditional, EmitBranch),
            MatchExpr match => EmitMatch(match, EmitBranch, orderedResultType: resultType),
            TableExpr table => EmitTable(table, EmitBranch, orderedResultType: resultType),
            ExprStatement statement => EmitRejectionResults(statement.Expression, resultType, emitLeaf),
            Block { Statements.Count: 0, TrailingExpr: { } trailing } => EmitRejectionResults(trailing, resultType, emitLeaf),
            _ => emitLeaf(result),
        };
    }

    private static (Analysis.BoundType Source, int Hops)? ErrorAliasOf(AstNode node) =>
        SourceTypeOf(node) is { } source && _typeAnalysis?.ResolveBaseType(source) is { AliasHops: > 0 } resolved
            ? (source, resolved.AliasHops)
            : null;

    private static string EmitThrowingCheckException(AstNode result)
    {
        const string throwingCheck = EmittedTypeNames.VerificationContext + ".ThrowingCheck";
        if (UnclosedAliasRejectionValue(result) is { } owned)
            return $"{throwingCheck}(__checkSubject, {owned})";
        var value = Emit(result);
        if (ErrorAliasOf(result) is not { } alias)
            return $"{throwingCheck}(__checkSubject, {value})";
        var type = CommonEmitter.ResolveType(alias.Source);
        return $"{throwingCheck}<{type}>(__checkSubject, {value}, ({type} __errorAlias) => {UnwrapAlias("__errorAlias", alias.Hops)})";
    }

    private static string Unexpected(string error) =>
        $"throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Unexpected rejection: \" + {error})";

    private static string EmitLiteral(LiteralExpr lit) => lit.Kind switch
    {
        LiteralKind.String => $"\"{CommonEmitter.EscapeStringLiteral(lit.RawValue)}\"",
        LiteralKind.Integer => EmitIntegerLiteral(lit.RawValue),
        LiteralKind.Decimal => $"global::Trulic.Runtime.Rational.ParseExact(\"{lit.RawValue}\")",
        LiteralKind.Boolean => lit.RawValue.ToLowerInvariant(),
        LiteralKind.None => "default",
        // RawValue already carries the `0x` prefix from the lexer.
        LiteralKind.HexByte => lit.RawValue,
        _ => lit.RawValue
    };

    /// <summary>
    /// Emits an integer literal. The <c>long</c> minimum uses its named host
    /// constant because C# cannot type its positive magnitude as a
    /// <c>long</c>. Values outside <c>int</c> range keep the established
    /// <c>L</c> suffix; a negative value that fits <c>int</c> stays bare.
    /// </summary>
    private static string EmitIntegerLiteral(string raw)
    {
        if (string.Equals(raw, "-9223372036854775808", System.StringComparison.Ordinal))
            return "long.MinValue";
        return long.TryParse(raw, out var value)
               && (value > int.MaxValue || value < int.MinValue)
            ? raw + "L"
            : raw;
    }

    /// <summary>
    /// Emits a dotted name. A leading <b>import qualifier</b> is stripped first
    /// (#593): it names a Trulic module, not a C# one. The bound declaration
    /// supplies the emitted owner. When the head then names a built-in Trulic type it is
    /// mapped to its C# equivalent so static accesses like <c>Uuid.Empty</c>
    /// emit as <c>Guid.Empty</c>; union names are left untouched because they
    /// are not built-in type names.
    /// </summary>
    private static string EmitQualifiedIdentifier(QualifiedIdentifierExpr qid) =>
        HiddenOwnerVariantTarget(qid) ?? DeclaringRejectionOwnerTarget(qid) ?? EmitPath(qid, qid.Parts.Count);

    /// <summary>
    /// The host spelling of the generic union instance a match subject is,
    /// when the pattern's owner (<c>Box.Full</c>, <c>Box.Variants.Full</c>)
    /// names that union: a pattern over a <c>Box&lt;Integer&gt;</c> tests
    /// <c>Box&lt;long&gt;.Variants.Full</c> (#1241, D2). Null otherwise.
    /// </summary>
    private static string? SubjectInstance(Analysis.BoundType? subject, IReadOnlyList<string> parts)
    {
        if (subject is null || _typeAnalysis is not { } analysis || parts.Count < 2
            || analysis.ResolveBaseType(subject)?.Base is not { TypeArguments.Count: > 0 } instance
            || analysis.GenericUnionOf(instance) is not { } generic)
            return null;
        // The rewrite spells another module's union by its global name
        // (`global::Lib.Box`), so the owner is its last segment.
        var owner = parts.Count >= 3 && parts[^2] == "Variants" ? parts[^3] : parts[^2];
        owner = owner[(owner.LastIndexOf('.') + 1)..];
        return string.Equals(owner, generic.Name, StringComparison.Ordinal)
            ? CommonEmitter.SpellBoundType(instance, BoundTypeNamespace)
            : null;
    }

    /// <summary>
    /// The host spelling of the generic union instance a variant name
    /// denotes, read from the typed table at <paramref name="typed"/> (the
    /// value, the construction, or the pattern): <c>Box&lt;long&gt;</c> for
    /// <c>Box.Full(1)</c> at a <c>Box&lt;Integer&gt;</c>. C# infers no type
    /// argument of a generic type, so every variant of one is spelled with
    /// its instance (#1241, D2). Null for a variant of any other union.
    /// </summary>
    private static string? GenericUnionSpelling(AstNode name, AstNode typed)
    {
        if (_typeAnalysis is not { } analysis
            || analysis.Typed.SymbolOf(name) is not Analysis.Binding.Symbol.Variant
            || analysis.Typed.TypeOf(typed) is not { TypeArguments.Count: > 0 } instance
            || analysis.GenericUnionOf(instance) is null)
            return null;
        return CommonEmitter.SpellBoundType(analysis.ResolveBaseType(instance)?.Base ?? instance, BoundTypeNamespace);
    }

    /// <summary>
    /// The first <paramref name="count"/> parts of a dotted name. A call over a
    /// path asks for the path before its called member, and that prefix is no
    /// node of its own, so its segments are lowered here with the identity of
    /// the whole path (#1036): the site maps key a segment by the path's span
    /// and the segment's index.
    /// </summary>
    private static string EmitPath(QualifiedIdentifierExpr qid, int count)
    {
        if (qid.Parts.Count == 0)
            return "";
        // `Bytes` maps to `TrulicBytes`, whose empty value the head does not
        // spell; `Uuid.Empty` is `Guid.Empty`. Both lower here, before the
        // value-headed reading, because a Color Color value (`Uuid: Uuid`)
        // keeps the static reading and C# refuses a static member read
        // through an instance (CS0176).
        var start = 1;
        var typeHeaded = false;
        string path;
        if (count >= 2
            && IntrinsicValueDenotes(qid.Parts[0], qid.Parts[1]) is { } denotes
            && HeadIsTheBuiltIn(qid))
        {
            path = denotes == "Bytes"
                ? EmittedTypeNames.TrulicBytes + ".Empty"
                : $"{CommonEmitter.MapType(qid.Parts[0])}.{qid.Parts[1]}";
            start = 2;
        }
        else
        {
            var valueHeaded = _valueHeadedQualifiedNames?.Contains(
                new Analysis.Binding.ValueHeadedQualifiedNames.Site(
                    qid.Location, qid.End, qid.Parts[0])) == true;
            var parts = valueHeaded
                ? StripImportQualifier(qid.Parts)
                : EmittedPathParts(qid.Parts, _typeAnalysis, _importedTypesByQualifier);
            var stripped = qid.Parts.Count - parts.Count;
            // The head names a type/value; trailing segments are member
            // accesses. Union variants are untouched. A value head is the
            // name standing alone, so a contextual capability is its
            // host-supplied parameter.
            path = valueHeaded
                ? EmitName(parts[0])
                : parts.Count >= 2
                && ResolveVariantFactory($"{parts[0]}.{parts[1]}") is not null
                    ? MapVariantOwner(parts[0])
                    : _declaredTypeNames is not null
                      && _declaredTypeNames.TryGetValue(parts[0], out var declaredType)
                        ? declaredType
                        : CommonEmitter.MapType(parts[0]);
            start = stripped + 1;
            typeHeaded = !valueHeaded;
        }
        // A rejection read through another owner (`Acct.Negative.Text`) is
        // held by its declaring owner, the receiver of the members after it.
        if (_typeAnalysis?.Typed.PathPrefixRejectionOf(qid.Location) is { } prefixRejection && prefixRejection.Parts < count
            && DeclaringRejectionOwnerTarget(qid, prefixRejection.Parts) is { } spelledRejection)
        {
            path = spelledRejection;
            start = prefixRejection.Parts;
            typeHeaded = false;
        }
        // A case whose owner as written names no visible union or enum here
        // (`L.LColor.Red.Text`) is the receiver of the members after it.
        if (_typeAnalysis?.Typed.PathPrefixCaseOf(qid.Location) is { } prefixCase && prefixCase.Parts < count
            && HiddenOwnerVariantTarget(qid, prefixCase.Parts, prefixCase.Case) is { } spelledCase)
        {
            path = spelledCase;
            start = prefixCase.Parts;
            typeHeaded = false;
        }
        // Every segment after the head is a member access, whatever the root
        // (#823, #809), and each one is lowered in turn: a time component
        // (`local.Date.DayOfWeek`, #795, ADR-0029) and a byte string's member
        // from the tables Analysis owns, a zero-argument intrinsic as its
        // parenless member-access spelling does, and any other name as the
        // declared member it names. A segment that takes an argument is
        // refused in analysis (TRULIC2120), so it never reaches this loop.
        for (var i = start; i < count; i++)
            path = LowerSegment(qid, i, path, staticMember: typeHeaded && i == start);
        return path;
    }

    /// <summary>Whether a member access reads a member the receiver's own
    /// declaration gives it, which wins over a built-in member of the same
    /// spelling (#1249): a shape that declares <c>Text</c> reads its field.</summary>
    private static bool ReadsDeclaredMember(MemberAccessExpr access) =>
        SourceTypeOf(access.Object) is { } receiver && _typeAnalysis?.DeclaresMember(receiver, access.MemberName) == true;

    /// <summary>One member segment of a qualified path over the receiver
    /// emitted so far: a time component or a byte string's member through
    /// its table, an intrinsic through its lowering, any other member as the
    /// declared member it names.</summary>
    private static string LowerSegment(QualifiedIdentifierExpr path, int index, string receiver, bool staticMember = false)
    {
        if (TemporalShapeOf(path, index) is { } temporal)
            return FormatTemporal(temporal, UnwrapMemberReceiver(path, index, receiver));
        if (_bytesMembers is { } bytes
            && bytes.TryGetValue(
                new Analysis.BytesMembers.Site(path.Location, path.End, index), out var bytesShape))
        {
            return FormatTemporal(bytesShape, receiver);
        }
        var segment = path.Parts[index];
        var ownerType = SourceTypeOf(path, index) ?? _typeAnalysis?.Typed.PathPrefixTypeOf(path.Location, index);
        // A segment read off a type (a case, an example, a static member) or
        // one the receiver declares is that member, whatever it is spelled:
        // `ScalarClass.Text` is a case, not the rendering of a type (#1249).
        if (staticMember
            || ownerType is not null && _typeAnalysis?.DeclaresMember(ownerType, segment) == true)
            return DeclaredMember(UnwrapAliasOfADeclaration(ownerType, segment, receiver), segment, declared: true);
        if (Analysis.IntrinsicMemberCalls.IsReserved(segment))
            receiver = ownerType is not null && _typeAnalysis?.ResolveBaseType(ownerType) is { } resolved
                ? UnwrapAlias(receiver, resolved.AliasHops)
                : UnwrapMemberReceiver(path, index, receiver);
        return segment switch
        {
            "Length" => EmitLength(receiver, ownerType),
            "Text" => EmitTextProjection(receiver, ownerType),
            _ when Analysis.IntrinsicMemberCalls.ZeroArgument(segment)
                => TryEmitMemberIntrinsic($"{receiver}.{segment}", static () => "", [], default,
                       IntrinsicTypesOf(
                           path,
                           ownerType,
                           [],
                           index == path.Parts.Count - 1
                               ? _typeAnalysis?.Typed.TypeOf(path)
                               : _typeAnalysis?.Typed.PathPrefixTypeOf(path.Location, index + 1),
                           segment: true))
                   ?? $"{receiver}.{CommonEmitter.EscapeCSharpIdentifier(segment)}",
            _ => DeclaredMember(UnwrapAliasOfADeclaration(ownerType, segment, receiver), segment),
        };
    }

    /// <summary>A field read through an alias over a shape or an entity reads
    /// the base the alias wraps (#1209), as the binder types it
    /// (<see cref="Analysis.ModuleAnalysis.MemberTypeOf"/>). <c>Value</c> is
    /// the alias's own member, unless the base declares a field of that
    /// name, which the binder reads instead.</summary>
    private static string UnwrapAliasOfADeclaration(Analysis.BoundType? receiverType, string member, string receiver) =>
        receiverType is { } type
        && _typeAnalysis?.ResolveBaseType(type) is { AliasHops: > 0 } resolved
        && _typeAnalysis.DeclarationOf(resolved.Base)?.Declaration switch
        {
            ShapeDecl shape => shape.Fields,
            EntityDecl entity => entity.Fields,
            _ => null,
        } is { } fields
        && (member != "Value" || fields.Any(field => field.Name == member))
            ? UnwrapAlias(receiver, resolved.AliasHops)
            : receiver;

    /// <summary>The receiver of a call whose target is a member of something:
    /// the object of a member access, or the path before the called segment,
    /// lowered with its own segments' identity.</summary>
    private static string? EmitCallReceiver(AstNode target, bool unwrapAliases = false)
    {
        var receiver = target switch
        {
            MemberAccessExpr member => Emit(member.Object),
            QualifiedIdentifierExpr { Parts.Count: 2 } path =>
                Emit(new IdentifierExpr(path.Parts[0], path.Location)),
            QualifiedIdentifierExpr { Parts.Count: > 2 } path => EmitPath(path, path.Parts.Count - 1),
            _ => null,
        };
        var segment = target is QualifiedIdentifierExpr qualified ? qualified.Parts.Count - 1 : 1;
        return receiver is not null && unwrapAliases
            ? UnwrapMemberReceiver(target, segment, receiver)
            : receiver;
    }

    private static string UnwrapMemberReceiver(AstNode target, int segment, string receiver) =>
        SourceTypeOf(target, segment) is { } type
        && _typeAnalysis?.ResolveBaseType(type) is { } resolved
            ? UnwrapAlias(receiver, resolved.AliasHops)
            : receiver;

    [System.ThreadStatic]
    private static int _callTargetDepth;

    /// <summary>
    /// A call's target, whose member name the call lowering reads as TEXT:
    /// <see cref="TryEmitMemberIntrinsic"/> matches an intrinsic's suffix on
    /// it. So an intrinsic name may pass <see cref="DeclaredMember"/> here, and
    /// only here.
    /// </summary>
    private static string EmitCallTarget(AstNode target)
    {
        _callTargetDepth++;
        try
        {
            return HiddenOwnerVariantTarget(target) ?? Emit(target);
        }
        finally
        {
            _callTargetDepth--;
        }
    }

    /// <summary>
    /// The first <paramref name="count"/> segments of a dotted name (all of
    /// them by default) that read an alias's or a record's inline rejection
    /// through another owner, spelled by the owner that declares it, which
    /// holds the rejection in the host (<c>Account.Negative</c> for
    /// <c>Acct.Negative</c> over <c>type Acct: Account</c>). Null for every
    /// other target.
    /// </summary>
    private static string? DeclaringRejectionOwnerTarget(AstNode target, int? count = null)
    {
        if (target is not QualifiedIdentifierExpr { Parts.Count: >= 2 } qualified
            || _typeAnalysis?.Typed.PathPrefixRejectionOf(qualified.Location) is not { } prefix
            || prefix.Parts != (count ?? qualified.Parts.Count)
            || prefix.Owner.ModuleName is not { } module)
            return null;
        // Type-qualified, so a property of the owner's name cannot take it.
        return $"{CommonEmitter.ResolveDeclaredTypeName(module, prefix.Owner.Name)}."
               + CommonEmitter.EscapeCSharpIdentifier(qualified.Parts[prefix.Parts - 1]);
    }

    /// <summary>
    /// An owner-qualified case, called or as a value (<c>Status.Held(x)</c>,
    /// <c>L.Status.Empty</c>, <c>L.LColor.Red</c>), whose owner as written
    /// names no visible union or enum here, or another one: an import list
    /// leaving it out, an alias (<c>L.LStatus.Held</c>), or a local namesake of
    /// a module-qualified union. The binder resolved the owner, so the target is that owner,
    /// spelled by its declaring module (at its instance for a generic one).
    /// Null for every other target, which <see cref="Emit"/> spells as written.
    /// </summary>
    private static string? HiddenOwnerVariantTarget(AstNode target, int? count = null, Analysis.Binding.Symbol.Variant? prefixCase = null)
    {
        if (target is not QualifiedIdentifierExpr { Parts.Count: >= 2 } qualified || _typeAnalysis is not { } analysis)
            return null;
        // With a count, the first segments name the receiver of the members
        // after them (`L.LColor.Red` of `L.LColor.Red.Text`), the case its
        // path's prefix names; so does a receiver the rewrite split off.
        var parts = count is { } prefix ? qualified.Parts.Take(prefix).ToList() : qualified.Parts;
        var variant = count is null
            ? analysis.Typed.SymbolOf(qualified) as Analysis.Binding.Symbol.Variant
              ?? (analysis.Typed.PathPrefixCaseOf(qualified.Location) is { } split && split.Parts == qualified.Parts.Count
                  ? split.Case
                  : null)
            : prefixCase;
        if (parts.Count < 2
            || variant is null
            || analysis.ResolveBaseType(variant.Owner)?.Base is not { } owner
            || analysis.DeclarationOf(owner) is null
            || analysis.VariantDomainOf(owner, analysis.VariantInjectionScope()) is not { DeclaringModule: { } module } domain
            || _variantOwnerCSharpNames is null
            // A written `Variants` holder names the host's nested pattern
            // type, never a value, so it is always spelled by the owner.
            || parts[^2] != "Variants"
               && _variantOwnerCSharpNames.TryGetValue(
                   Analysis.Binding.ExpressionTypes.QualifiedOwner(parts, analysis) ?? parts[0], out var visible)
               && string.Equals(visible, CommonEmitter.ResolveEmissionTypeName(module, domain.Name), StringComparison.Ordinal))
            return null;
        var spelled = owner.TypeArguments.Count > 0
            ? CommonEmitter.SpellBoundType(owner, BoundTypeNamespace)
            : CommonEmitter.ResolveEmissionTypeName(module, domain.Name);
        return $"{spelled}.{CommonEmitter.EscapeCSharpIdentifier(variant.Name)}";
    }

    /// <summary>
    /// A member the emitter writes as the declared member it names: a field, a
    /// variant or a function the analysis resolved (U2, #1036). An intrinsic
    /// lowers through its owner before this point, and analysis refuses a
    /// parenless intrinsic that takes an argument (TRULIC2120). So an
    /// intrinsic name here, outside a call target, is an emitter defect and
    /// fails loudly instead of reaching the host verbatim. The keyword escape
    /// stays for a call target's text: <c>at.in(zone)</c> on a receiver the
    /// time table has no row for is refused in analysis, and an emitter run on
    /// that refused program must still produce a file the C# parser reads.
    /// </summary>
    private static string DeclaredMember(string receiver, string member, bool declared = false)
    {
        if (!declared && _callTargetDepth == 0 && Analysis.IntrinsicMemberCalls.IsReserved(member))
            throw new UnlowerableMemberException(member);
        return $"{receiver}.{CommonEmitter.EscapeCSharpIdentifier(member)}";
    }

    /// <summary>A name the typing pass binds to a value (a lambda parameter,
    /// a <c>let</c>, an arm binding) is that value, even where it is spelled
    /// like a capability the body declares (#1123, D15).</summary>
    private static string EmitIdentifier(IdentifierExpr id)
    {
        var symbol = _typeAnalysis?.Typed.SymbolOf(id);
        return symbol is Analysis.Binding.Symbol.LambdaParam
                or Analysis.Binding.Symbol.Let or Analysis.Binding.Symbol.ArmBinder
            ? CommonEmitter.EscapeCSharpIdentifier(id.Name)
            : EmitName(id.Name);
    }

    /// <summary>A name that denotes a value: standing alone, or as the head
    /// of a value-headed path.</summary>
    private static string EmitName(string name) => name switch
    {
        "None" => "default",
        "true" => "true",
        "false" => "false",
        // A capability the enclosing body declares lowers to the required
        // host-supplied parameter directly (ADR-0011). Elsewhere the same
        // spelling is an ordinary binding, such as a parameter named `Moment`.
        // Seed is not a capability (withdrawn, ADR-0017).
        _ when Analysis.Capabilities.Resolve(name) is { } capability
               && EnclosingBodyDeclares(capability) =>
            CommonEmitter.CapabilityReference(capability),
        _ => CommonEmitter.EscapeCSharpIdentifier(name)
    };

    private static bool EnclosingBodyDeclares(string capability) =>
        _enclosingCapabilities is { } held
        && held.Any(declared => Analysis.Capabilities.Resolve(declared) == capability);

    private static string EmitBinary(BinaryExpr bin)
    {
        // C# has no `==` for an unconstrained type parameter (#738). The
        // helper applies declared equality at the type both operands meet at.
        if (bin.Operator is "==" or "!=")
        {
            var same = $"{CommonEmitter.RuntimeEquality}.AreEqual{EqualityTypeArgument(bin.Left, bin.Right)}("
                + $"{EmitEqualityOperand(bin.Left, bin.Right)}, {EmitEqualityOperand(bin.Right, bin.Left)})";
            return bin.Operator == "==" ? $"({same})" : $"(!{same})";
        }
        if (EmitOptionOrdering(bin) is { } optionOrdering)
            return optionOrdering;
        var left = ScalarOperand(bin, bin.Left, bin.Right, EmitOperand(bin.Left));
        var right = ScalarOperand(bin, bin.Right, bin.Left, EmitOperand(bin.Right));
        var op = CommonEmitter.MapOperator(bin.Operator);
        if (bin.Operator == "/" || bin.Operator is "+" or "-" or "*"
            && EmittedBaseName(bin) == "Rational")
            return $"(((global::Trulic.Runtime.Rational)({left})) {op} ((global::Trulic.Runtime.Rational)({right})))";
        if (bin.Operator is "+" or "-" or "*" && EmittedBaseName(bin) == "Integer")
        {
            var method = Analysis.ScalarArithmeticPolicy.ScalarArithmeticPolicyFunctions.IntegerMethod(bin.Operator);
            return $"{EmittedTypeNames.TrulicMath}.{method}({left}, {right})";
        }
        // A window times a whole count multiplies TICKS. C# would otherwise
        // convert the count to a `double` and drop ticks (#796). The shape
        // comes from the analysis tier, which is the one that types the
        // operands.
        if (bin.Operator == "*" && TemporalShapeOf(bin, 0) is { } scaling)
            return FormatTemporal(scaling, left, right);
        // Integer arithmetic is guarded (language reference §3.1, "Integer"):
        // `checked` turns an overflow into a thrown OverflowException
        // rather than a silent wraparound. It is a no-op for `decimal` (which
        // always throws on overflow) and for string concatenation, so it is
        // safe to apply without static operand types. `checked(...)` is a
        // primary expression, so no outer parentheses are needed.
        if (bin.Operator is "+" or "-" or "*")
            return $"checked({left} {op} {right})";
        // Two `String` values order by code point (§3.1.2). C# defines no `<`
        // over `string`, so the analysis tier names the site and the shape.
        if (bin.Operator is "<" or "<=" or ">" or ">=" && TemporalShapeOf(bin, 0) is { } ordering)
            return FormatTemporal(ordering, left, right);
        if (bin.Operator is "<" or "<=" or ">" or ">="
            && OperandType(bin.Left) is { } leftType && OperandType(bin.Right) is { } rightType
            && _typeAnalysis is { } numericAnalysis
            && numericAnalysis.ResolveBaseType(leftType)?.Base.Type.Name is { } leftName
            && numericAnalysis.ResolveBaseType(rightType)?.Base.Type.Name is { } rightName
            && Analysis.Binding.ConversionLattice.IsNumeric(leftName)
            && Analysis.Binding.ConversionLattice.IsNumeric(rightName)
            && leftName != rightName
            && Analysis.Binding.ConversionLattice.NumericJoin(leftName, rightName) is { } common)
        {
            var hostType = CommonEmitter.MapType(common);
            return $"((({hostType})({ScalarRead(leftType, EmitOperand(bin.Left))})) {op} (({hostType})({ScalarRead(rightType, EmitOperand(bin.Right))})))";
        }
        return $"({left} {op} {right})";
    }

    /// <summary>An operand of arithmetic or an ordering, read through each
    /// alias it holds to the built-in scalar the operator takes (#1241): the
    /// typed table records that read at the operand, and C# would otherwise
    /// reach the scalar through the alias's implicit conversion. Two operands
    /// of one alias keep the wrapper's own ordering operators.</summary>
    private static string ScalarOperand(BinaryExpr bin, AstNode operand, AstNode other, string emitted)
    {
        if (_typeAnalysis is not { } analysis
            || OperandType(operand) is not { } type
            || analysis.ResolveBaseType(type) is not
                { AliasHops: > 0, Base: { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 } scalar })
            return emitted;
        if (bin.Operator is "<" or "<=" or ">" or ">="
            && OperandType(other) is { } otherType
            && Analysis.ModuleAnalysis.SameType(type, otherType))
            return emitted;
        return LandingAt(operand, type, scalar, analysis) is { } read
            ? UnwrapAlias(emitted, read.SourceUnwrapHops)
            : emitted;
    }

    /// <summary>The type argument of an equality over two operands: the
    /// type both meet at, from the typed table (#1241). Empty when the table
    /// gives neither operand a type, which the no-inference gate reports.</summary>
    private static string EqualityTypeArgument(AstNode left, AstNode right) =>
        EqualityType(left, right) is { } type ? $"<{CommonEmitter.ResolveType(type)}>" : "";

    private static Analysis.BoundType? EqualityType(AstNode left, AstNode right)
    {
        if (_typeAnalysis is not { } analysis)
            return null;
        var l = OperandType(left);
        var r = OperandType(right);
        if (l is null || r is null)
            return l ?? r;
        if (!HasComputedConstant(left) && !HasComputedConstant(right)
            && IsConstantOperand(left) != IsConstantOperand(right)
            && !(l.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: var leftNumeric }
                && r.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: var rightNumeric }
                && Analysis.Binding.ConversionLattice.IsNumeric(leftNumeric)
                && Analysis.Binding.ConversionLattice.IsNumeric(rightNumeric)))
            return IsConstantOperand(left) ? r : l;
        if (Analysis.Binding.ConversionLattice.ComparisonJoin(l, r, analysis) is { } joined)
            return joined;
        return analysis.ResolveBaseType(l)?.Base is { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: var ln } } lb
            && analysis.ResolveBaseType(r)?.Base is { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: var rn } } rb
            && Analysis.Binding.ConversionLattice.NumericJoin(ln, rn) is { } numeric
                ? numeric == ln ? lb : rb
                : IsConstantOperand(left) != IsConstantOperand(right)
                    ? IsConstantOperand(left) ? r : l
                    : null;
    }

    private static Analysis.BoundType? OperandType(AstNode operand) =>
        _typeAnalysis is not { } analysis
            ? null
            : UnwrappedAliasType(operand, analysis) ?? analysis.Typed.TypeOf(operand) ?? SourceTypeOf(operand);

    private static bool IsConstantOperand(AstNode operand) =>
        operand is NoneExpr
        || Analysis.NumericNarrowingAnalyzer.IsConstant(operand)
        || IsConstantEqualityBuilder(operand);

    /// <summary>
    /// An ordering over two <c>Option</c> values (#1148): both operands take
    /// the type <see cref="Analysis.OptionOrdering.SharedType"/> gives, and the
    /// comparison goes through the ordering seam. Null when no operand is an
    /// <c>Option</c>.
    /// </summary>
    private static string? EmitOptionOrdering(BinaryExpr bin)
    {
        if (bin.Operator is not ("<" or "<=" or ">" or ">=")
            || _typeAnalysis is not { } analysis
            || Analysis.OptionOrdering.SharedType(bin.Left, bin.Right, OrderingOperandType, analysis) is not { } shared
            || analysis.ResolveBaseType(shared)?.Base is not { } option)
        {
            return null;
        }
        string Operand(AstNode node) => node switch
        {
            SomeExpr some when EmitSomeAt(some, option, analysis) is { } typed => typed,
            NoneExpr => "default",
            _ => UnwrapAlias(
                Emit(node),
                OrderingOperandType(node) is { } type ? analysis.ResolveBaseType(type)?.AliasHops ?? 0 : 0),
        };
        var call = CommonEmitter.OrderingCall(
            CommonEmitter.SpellBoundType(option, BoundTypeNamespace), Operand(bin.Left), Operand(bin.Right));
        return $"({call} {bin.Operator} 0)";
    }

    /// <summary>The type of an ordering operand: the binder's, the base an
    /// alias unwrap reaches, or a literal's own.</summary>
    private static Analysis.BoundType? OrderingOperandType(AstNode node) =>
        _typeAnalysis is not { } analysis
            ? null
            : SourceTypeOf(node)
              ?? UnwrappedAliasType(node, analysis)
              ?? (node is LiteralExpr literal ? LiteralType(literal, analysis) : null);

    private static Analysis.BoundType? LiteralType(LiteralExpr literal, Analysis.ModuleAnalysis analysis) =>
        Analysis.Binding.ExpressionTypes.Read(
            literal,
            new Dictionary<string, string>(),
            new Dictionary<string, TypeRef>(),
            null,
            analysis);

    /// <summary>
    /// An operand, with a target-typed literal lowered to the scalar it
    /// denotes (#794, #789). The map holds only the literals the binder typed
    /// positively, so every other operand takes the ordinary path.
    /// </summary>
    private static string EmitOperand(AstNode operand)
    {
        if (_literalOperandTypes is not { } types)
            return Emit(operand);

        // A target-typed bare numeric/string literal.
        if (operand is LiteralExpr literal
            && types.TryGetValue(literal.Location, out var trulicType))
        {
            if (literal.Kind == LiteralKind.String
                && CommonEmitter.EmitStringLiteralScalar(trulicType, EmitLiteral(literal)) is { } scalar)
            {
                return scalar;
            }

            if (literal.Kind is LiteralKind.Integer or LiteralKind.Decimal
                && Analysis.Binding.ConversionLattice.IsNumeric(trulicType))
            {
                return EmitNumericLiteralForTarget(trulicType, literal);
            }
        }

        // A target-typed negated numeric literal (`== -7` over a Decimal).
        if (operand is UnaryExpr { Operator: "-", Operand: LiteralExpr negLit }
            && types.TryGetValue(negLit.Location, out var negType)
            && negLit.Kind is LiteralKind.Integer or LiteralKind.Decimal
            && Analysis.Binding.ConversionLattice.IsNumeric(negType))
        {
            return negType != "Decimal" && LongMinimumOf(negLit) is { } minimum
                ? minimum
                : $"checked(-({EmitNumericLiteralForTarget(negType, negLit)}))";
        }

        return Emit(operand);
    }

    /// <summary>
    /// An operand of <c>==</c> or <c>!=</c>. A <c>Some(…)</c> takes the
    /// <c>Option</c> type the binder gives the OTHER operand (#1104): the host
    /// infers <c>Option&lt;int&gt;</c> from <c>Some(4)</c>, and
    /// <c>TrulicEquality.AreEqual&lt;T&gt;</c> then has no single <c>T</c>
    /// against an <c>Option&lt;long&gt;</c>.
    /// </summary>
    private static string EmitEqualityOperand(AstNode side, AstNode other) =>
        ComparisonContainerType(side, other) is { } containerType
        && EmitContainerAt(side, containerType) is { } container
            ? container
            : side is SomeExpr some
        && _typeAnalysis is { } analysis
        && EqualityTarget(other, analysis) is { } otherType
        && EmitSomeAt(some, otherType, analysis) is { } emitted
            ? emitted
            : IsListBuilder(side)
              && ComparisonListType(side, other) is { } listType
              && EmitListAtSlot(side, listType) is { } list
                ? list
                : side is SomeExpr constantSome && _typeAnalysis is { } constantAnalysis
                  && EqualityType(side, other) is { } commonOption
                  && EmitSomeAt(constantSome, commonOption, constantAnalysis) is { } sharedSome
                    ? sharedSome
                : EqualityType(side, other) is { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: var numeric } } target
                  && Analysis.Binding.ConversionLattice.IsNumeric(numeric)
                    ? $"(({CommonEmitter.ResolveType(target)})({ScalarRead(OperandType(side), EmitOperand(side))}))"
                    : EmitOperand(side);

    private static Analysis.BoundType? ComparisonContainerType(AstNode side, AstNode other)
    {
        if (_typeAnalysis is not { } analysis
            || (IsConstantEqualityBuilder(side) || IsConstantEqualityBuilder(other))
                && !HasComputedConstant(side) && !HasComputedConstant(other)
            || SourceTypeOf(side) is not { } left
            || SourceTypeOf(other) is not { } right)
        {
            return null;
        }
        return Analysis.Binding.ConversionLattice.ComparisonJoin(left, right, analysis);
    }

    private static bool HasComputedConstant(AstNode value) => value switch
    {
        BinaryExpr { Operator: "+" or "-" or "*" } => Analysis.NumericNarrowingAnalyzer.IsConstant(value),
        UnaryExpr unary => HasComputedConstant(unary.Operand),
        SomeExpr some => HasComputedConstant(some.Value),
        ListExpr list => list.Elements.Any(HasComputedConstant),
        CallExpr call when IsListRepeat(call) => HasComputedConstant(call.Arguments[0]),
        _ => false,
    };

    private static bool IsConstantEqualityBuilder(AstNode value) => value switch
    {
        SomeExpr some => IsConstantElement(some.Value),
        _ => IsListBuilder(value) && IsConstantBuilder(value),
    };

    /// <summary>
    /// A stored list, option or map at a slot whose element, payload, key or
    /// value differs from its own only by aliases over one declaration
    /// (#1216): a <c>List&lt;BA&gt;</c> or a <c>Map&lt;String, BA&gt;</c>
    /// variable at a <c>List&lt;B&gt;</c> or a <c>Map&lt;String, B&gt;</c>, at any depth.
    /// The host types are distinct, so each element converts
    /// (<see cref="ConvertContainerValue"/>). Null for a builder, a
    /// <c>Some</c>, a <c>None</c> or a branch, which land their parts at the slot
    /// themselves, for a <c>fold</c> whose seed takes the slot, and for any
    /// other pair, and for a <c>map</c> whose callback lands each element at
    /// the slot's itself (<see cref="LandedStoredElement"/>) by widening it
    /// or entering a case.
    /// </summary>
    private static string? EmitAliasedContainer(AstNode value, Analysis.BoundType target)
    {
        if (_typeAnalysis is not { } analysis
            || IsListBuilder(value)
            || IsFoldSeededAtItsSlot(value)
            || value is SomeExpr || IsUntypedNone(value)
            || Analysis.Binding.ResultFlow.Branches(value)
            || SourceTypeOf(value) is not { } source
            || Analysis.ModuleAnalysis.SameType(source, target)
            || !Analysis.Binding.ExpressionTypes.IsStoredContainer(source, analysis) && !InstancesOfOneDeclaration(source, target, analysis)
            || !Analysis.Binding.ConversionLattice.StoredLands(source, target, analysis)
            || value is CallExpr { Target: MemberAccessExpr { MemberName: var member } } call
               && LandedStoredElement(member, call.Arguments, target) is not null
               && !Analysis.Binding.ConversionLattice.StoredLandsThroughAliases(source, target, analysis))
        {
            return null;
        }
        return ConvertContainerValue(Emit(value), source, target, analysis, depth: 0);
    }

    /// <summary>Whether two types, read through their aliases, are two
    /// instances of one generic shape, entity or union, which the converter
    /// rebuilds field by field (<see cref="RebuildInstance"/>).</summary>
    private static bool InstancesOfOneDeclaration(
        Analysis.BoundType source, Analysis.BoundType target, Analysis.ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(source)?.Base is { } sourceBase
        && analysis.ResolveBaseType(target)?.Base is { } targetBase
        && Analysis.Binding.ConversionLattice.IsGenericInstancePair(sourceBase, targetBase, analysis);

    /// <summary>A stored value that is not a container, read through its
    /// aliases to a branch slot on its alias path, as an alias over an
    /// instantiation (<c>type IB: Box&lt;Integer&gt;</c>) beside the
    /// instantiation; null for any other value.</summary>
    private static string? EmitThroughAliases(AstNode value, Analysis.BoundType slot)
    {
        if (_typeAnalysis is not { } analysis
            || Analysis.Binding.ResultFlow.Branches(value)
            || SourceTypeOf(value) is not { } source
            || Analysis.ModuleAnalysis.SameType(source, slot)
            || analysis.ResolveBaseType(source) is not { } sourceResolution
            || analysis.ResolveBaseType(slot) is not { } slotResolution
            || IsContainerType(sourceResolution.Base)
            || IsContainerType(slotResolution.Base))
        {
            return null;
        }
        return ThroughAliases(Emit(value), sourceResolution, slotResolution);
    }

    /// <summary>A value read through its aliases to the first type it
    /// shares with the target's alias path, then landed back through the
    /// target's aliases above it; null where the paths do not meet. The
    /// lattice's <c>AliasPathsMeet</c> is the other side.</summary>
    private static string? ThroughAliases(
        string value, Analysis.ResolvedBoundType source, Analysis.ResolvedBoundType target)
    {
        for (var hops = 0; hops < source.AliasPath.Count; hops++)
        {
            for (var landing = 0; landing < target.AliasPath.Count; landing++)
            {
                if (!Analysis.ModuleAnalysis.SameType(source.AliasPath[hops], target.AliasPath[landing]))
                    continue;
                var converted = UnwrapAlias(value, hops);
                for (var i = landing - 1; i >= 0; i--)
                    converted = $"({CommonEmitter.SpellBoundType(target.AliasPath[i], BoundTypeNamespace)})({converted})";
                return converted;
            }
        }
        return null;
    }

    /// <summary>A whole value converted to a wider built-in number, cast to
    /// the target's host type, so a converted option or list holds that
    /// type and not the narrower one; any other value as it is.</summary>
    private static string WidenedNumber(
        string value, Analysis.BoundType? source, Analysis.BoundType? target, int landings) =>
        landings == 0
        && source is { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 }
        && target is { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 }
        && !SameHostType(source, target)
            ? $"(({CommonEmitter.SpellBoundType(target, BoundTypeNamespace)})({value}))"
            : value;

    /// <summary>A built-in type that holds others, as a list, an option or
    /// a map: converted layer by layer, never as one value.</summary>
    private static bool IsContainerType(Analysis.BoundType? type) =>
        type is { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: > 0 };

    /// <summary>Two built-in types the host spells as one type: the value
    /// needs no conversion.</summary>
    private static bool SameHostType(Analysis.BoundType source, Analysis.BoundType target) =>
        source.Identity is Analysis.BoundTypeIdentity.BuiltIn
        && target.Identity is Analysis.BoundTypeIdentity.BuiltIn
        && string.Equals(
            CommonEmitter.SpellBoundType(source, BoundTypeNamespace),
            CommonEmitter.SpellBoundType(target, BoundTypeNamespace),
            StringComparison.Ordinal);

    private static string? EmitContainerAt(AstNode value, Analysis.BoundType target)
    {
        if (_typeAnalysis is not { } analysis || SourceTypeOf(value) is not { } source)
            return null;
        return ConvertContainerValue(Emit(value), source, target, analysis, depth: 0);
    }

    internal static string? EmitComparisonValue(
        AstNode value, Analysis.BoundType source, Analysis.BoundType target, Analysis.BoundType? slot = null)
    {
        if (_typeAnalysis is not { } analysis) return null;
        if (value is LiteralExpr or NoneExpr or UnaryExpr { Operand: LiteralExpr })
            return EmitCoerced(value, target.Type, typeUntypedNone: true);
        if (value is SomeExpr && slot is not null
            && Analysis.Binding.ConversionLattice.StoredLands(source, slot, analysis))
            return ConvertContainerValue(EmitCoerced(value, slot.Type, typeUntypedNone: true), slot, target, analysis, depth: 0);
        var spelled = SpelledConversions;
        var before = spelled?.Count ?? 0;
        var emitted = value is SomeExpr some ? EmitSomeAt(some, source, analysis)
            : IsListBuilder(value) ? EmitListAtSlot(value, source) : null;
        // A list literal on a row's expected side at a list of an alias is
        // built at the join and compared as written, so a checked alias does
        // not refuse the expectation itself (the row rule). Its elements land
        // at the alias's base where the typing pass checked them at the
        // alias: that gap is the row rule's, and is recorded as such.
        if (spelled is not null && slot is not null && IsListBuilder(value)
            && !Analysis.ModuleAnalysis.SameType(slot, target))
            MarkComparedAsWritten(spelled, before);
        return ConvertContainerValue(emitted ?? Emit(value), source, target, analysis, depth: 0);
    }

    /// <summary>The conversions spelled from <paramref name="before"/> on
    /// that land a value at the base of the alias the typing pass checked it
    /// at, marked as the row rule's exemption: the expectation compares as
    /// written (<see cref="SpelledConversion.ComparesAsWritten"/>). Any other
    /// conversion, a disagreement of another kind included, is left as
    /// spelled, for the gate to judge.</summary>
    internal static void MarkComparedAsWritten(List<SpelledConversion> spelled, int before)
    {
        for (var i = before; i < spelled.Count; i++)
            if (IsRowRuleGap(spelled[i]))
                spelled[i] = spelled[i] with { ComparesAsWritten = true };
    }

    /// <summary>Whether a spelled conversion, not the table's, lands its value
    /// at the base of the alias the typing pass checked it at: the gap the
    /// row rule leaves.</summary>
    internal static bool IsRowRuleGap(SpelledConversion entry) =>
        !entry.FromTable
        && entry.Analysis.Typed.SlotAt(entry.Node) is { } checkedAt
        && !Analysis.ModuleAnalysis.SameType(checkedAt, entry.Target)
        && entry.Analysis.Typed.TypeOf(entry.Node) is { } own
        && Analysis.ModuleAnalysis.SameType(own, entry.Source)
        && Analysis.Binding.ExpressionTypes.UnaliasedType(checkedAt, entry.Analysis) is { } bare
        && Analysis.ModuleAnalysis.SameType(bare, entry.Target);

    internal static string? ConvertComparisonValue(string value, Analysis.BoundType source, Analysis.BoundType target) =>
        _typeAnalysis is { } analysis ? ConvertContainerValue(value, source, target, analysis, depth: 0) : null;

    /// <summary>
    /// A stored value at <paramref name="target"/>, converted layer by layer:
    /// through aliases, element by element in a list, by payload in an option,
    /// entry by entry in a map, in the active arm of a result, keeping the
    /// arm, and field by field in an instance of a generic declaration,
    /// keeping the variant (<see cref="RebuildInstance"/>). Null where a
    /// layer does not convert. A pair met again further down is a recursive
    /// alias or a recursive generic, which the conversion follows by calling
    /// itself.
    /// <see cref="Analysis.Binding.ConversionLattice.StoredLands"/> is the
    /// other side.
    /// </summary>
    private static string? ConvertContainerValue(
        string value,
        Analysis.BoundType source,
        Analysis.BoundType target,
        Analysis.ModuleAnalysis analysis,
        int depth,
        Dictionary<string, Recursion>? converting = null)
    {
        if (Analysis.ModuleAnalysis.SameType(source, target) || SameHostType(source, target))
            return value;
        converting ??= new Dictionary<string, Recursion>(StringComparer.Ordinal);
        var pair = Analysis.Binding.ConversionLattice.Key(source) + " at " + Analysis.Binding.ConversionLattice.Key(target);
        if (converting.TryGetValue(pair, out var again))
        {
            again.Used = true;
            return $"{again.Name}[0]({value})";
        }
        var recursion = new Recursion($"__convert{converting.Count}");
        converting[pair] = recursion;
        try
        {
            var layer = ConvertContainerLayer(value, source, target, analysis, depth, converting);
            if (!recursion.Used || layer is null)
                return layer;
            // The pair recurs below itself, through two recursive aliases
            // over one container: the layer is a function that calls itself
            // at the recurrence, tied through a one-slot array.
            var parameter = recursion.Name + "_value";
            var body = ConvertContainerLayer(parameter, source, target, analysis, depth, converting)!;
            var from = CommonEmitter.ResolveType(source);
            var function = $"{EmittedFrameworkTypeNames.Func}<{from}, {CommonEmitter.ResolveType(target)}>";
            return $"(({EmittedFrameworkTypeNames.Func}<{function}[], {function}>)(({function}[] {recursion.Name}) => "
                + $"{recursion.Name}[0] = ({from} {parameter}) => {body}))(new {function}[1])({value})";
        }
        finally
        {
            converting.Remove(pair);
        }
    }

    /// <summary>A pair the converter is inside, the name its function takes
    /// if the pair recurs, and whether it did.</summary>
    private sealed class Recursion(string name)
    {
        public string Name { get; } = name;

        public bool Used { get; set; }
    }

    private static string? ConvertContainerLayer(
        string value,
        Analysis.BoundType source,
        Analysis.BoundType target,
        Analysis.ModuleAnalysis analysis,
        int depth,
        Dictionary<string, Recursion> converting)
    {
        var sourceResolution = analysis.ResolveBaseType(source);
        var targetResolution = analysis.ResolveBaseType(target);
        var sourceBase = sourceResolution?.Base;
        var targetBase = targetResolution?.Base;
        // A value enters the case of a union whose type it is through the
        // union's constructor, not the host's implicit operator: an element
        // of a stored container (`UserId` at `Choice(UserId, Integer)`), or a
        // container as a whole value (`List<Card>` at `Hand(List<Card>, …)`).
        if ((depth > 0 || IsContainerType(sourceBase)) && TypeUnionAt(target) is { } at
            && Analysis.Binding.ConversionLattice.ElementCase(source, target, analysis) is { } caseType
            && ConvertContainerValue(value, source, caseType, analysis, depth, converting) is { } entered)
        {
            return LandUpThePath($"new {CommonEmitter.SpellBoundType(at.Union, BoundTypeNamespace)}({entered})", targetResolution!);
        }
        if (!IsContainerType(sourceBase) && !IsContainerType(targetBase)
            && sourceResolution is not null && targetResolution is not null
            && ThroughAliases(value, sourceResolution, targetResolution) is { } aliased)
        {
            return aliased;
        }
        if (!IsContainerType(sourceBase) && !IsContainerType(targetBase)
            && Analysis.Binding.ConversionLattice.Spelled(source, target, analysis) is { } conversion)
        {
            var converted = UnwrapAlias(value, conversion.SourceUnwrapHops);
            if (sourceBase is not null && targetBase is not null
                && NumericPayloadConversion(converted, sourceBase, targetBase) is { } widened)
                converted = widened;
            foreach (var landing in conversion.TargetLandings)
                converted = LandAt(landing, converted);
            // A shape lands at a trait it declares as the trait's interface,
            // so a converted list or option holds the interface (#1220).
            if (depth > 0 && Analysis.TraitConformance.Declares(source, target, analysis))
                return $"(({CommonEmitter.SpellBoundType(target, BoundTypeNamespace)})({converted}))";
            return WidenedNumber(converted, sourceBase, targetBase, conversion.TargetLandings.Count);
        }
        // An alias over a number widens through its base, read through
        // every hop first (a `Count` at a `Decimal`).
        if (!IsContainerType(sourceBase) && !IsContainerType(targetBase)
            && sourceResolution is { AliasHops: > 0 } && sourceBase is not null
            && Analysis.Binding.ConversionLattice.Spelled(sourceBase, target, analysis) is { TargetLandings.Count: 0 })
        {
            return WidenedNumber(UnwrapAlias(value, sourceResolution.AliasHops), sourceBase, targetBase, 0);
        }
        // An instance of a generic declaration at another instance of it,
        // through the aliases over either, as a container's.
        if (sourceBase is not null && targetBase is not null
            && Analysis.Binding.ConversionLattice.IsGenericInstancePair(sourceBase, targetBase, analysis))
        {
            if (sourceResolution!.AliasHops == 0 && targetResolution!.AliasHops == 0)
                return RebuildInstance(value, sourceBase, targetBase, analysis, depth, converting);
            return ConvertContainerValue(UnwrapAlias(value, sourceResolution.AliasHops), sourceBase, targetBase, analysis, depth, converting)
                is { } rebuilt
                ? LandUpThePath(rebuilt, targetResolution!)
                : null;
        }
        if (sourceBase?.Identity is not Analysis.BoundTypeIdentity.BuiltIn { Name: var sourceName }
            || targetBase?.Identity is not Analysis.BoundTypeIdentity.BuiltIn { Name: var targetName }
            || sourceName != targetName
            || sourceBase.TypeArguments.Count != targetBase.TypeArguments.Count)
        {
            return null;
        }
        // An alias over the container is a wrapper around it: the source
        // reads through each of its hops, and the result lands back through
        // each of the target's, as a scalar's does (#751).
        if (sourceResolution!.AliasHops > 0 || targetResolution!.AliasHops > 0)
        {
            if (ConvertContainerValue(UnwrapAlias(value, sourceResolution.AliasHops), sourceBase, targetBase, analysis, depth, converting)
                is not { } inner)
            {
                return null;
            }
            return LandUpThePath(inner, targetResolution!);
        }
        var item = $"__compare{depth}";
        if (sourceName == "List" && sourceBase.TypeArguments is [var sourceElement]
            && targetBase.TypeArguments is [var targetElement]
            && ConvertContainerValue(item, sourceElement, targetElement, analysis, depth + 1, converting) is { } element)
        {
            var from = CommonEmitter.ResolveType(sourceElement);
            var to = CommonEmitter.ResolveType(targetElement);
            return $"{EmittedTypeNames.TrulicList}.From<{to}>(({value}).Select<{from}, {to}>(({from} {item}) => {element}))";
        }
        if (sourceName == "Option" && sourceBase.TypeArguments is [var sourcePayload]
            && targetBase.TypeArguments is [var targetPayload]
            && (EnterPayloadCase(item, sourcePayload, targetPayload, analysis, depth, converting)
                ?? ConvertContainerValue(item, sourcePayload, targetPayload, analysis, depth + 1, converting)) is { } payload)
        {
            return $"({value}).Map<{CommonEmitter.ResolveType(targetPayload)}>(({CommonEmitter.ResolveType(sourcePayload)} {item}) => {payload})";
        }
        if (sourceName == "Map"
            && sourceBase.TypeArguments is [var sourceKey, var sourceValue]
            && targetBase.TypeArguments is [var targetKey, var targetValue]
            && ConvertContainerValue($"{item}.Key", sourceKey, targetKey, analysis, depth + 1, converting) is { } key
            && ConvertContainerValue($"{item}.Value", sourceValue, targetValue, analysis, depth + 1, converting) is { } mapped)
        {
            var to = $"({CommonEmitter.ResolveType(targetKey)}, {CommonEmitter.ResolveType(targetValue)})";
            var entry = $"{EmittedFrameworkTypeNames.KeyValuePair}<{CommonEmitter.ResolveType(sourceKey)}, {CommonEmitter.ResolveType(sourceValue)}>";
            return $"{EmittedTypeNames.TrulicMap}.Of<"
                + $"{CommonEmitter.SpellBoundType(targetKey, BoundTypeNamespace)}, "
                + $"{CommonEmitter.SpellBoundType(targetValue, BoundTypeNamespace)}>("
                + $"({value}).Select<{entry}, {to}>(({entry} {item}) => ({key}, {mapped})).ToArray<{to}>())";
        }
        if (sourceName == "Result"
            && sourceBase.TypeArguments is [var sourceSuccess, var sourceError]
            && targetBase.TypeArguments is [var targetSuccess, var targetError]
            && ConvertContainerValue(item, sourceSuccess, targetSuccess, analysis, depth + 1, converting) is { } success
            && ConvertContainerValue(item, sourceError, targetError, analysis, depth + 1, converting) is { } error)
        {
            var arms = $"{CommonEmitter.ResolveType(targetSuccess)}, {CommonEmitter.ResolveType(targetError)}";
            return $"({value}).Match<{EmittedTypeNames.Result}<{arms}>>("
                + $"({CommonEmitter.ResolveType(sourceSuccess)} {item}) => {EmittedTypeNames.Result}.Ok<{arms}>({success}), "
                + $"({CommonEmitter.ResolveType(sourceError)} {item}) => {EmittedTypeNames.Result}.Error<{arms}>({error}))";
        }
        return null;
    }

    /// <summary>
    /// A stored instance of a generic shape, entity or union rebuilt as
    /// another instance of its declaration (§3.9): a record through its
    /// constructor, each field converted from its type at the value's
    /// arguments to its type at the target's; a union by its variant, each
    /// variant through its factory with its payload so converted; a union
    /// that lists types as its cases by the case it holds, read with its
    /// <c>TryGet</c> and given, so converted, to the target's constructor,
    /// or by the inline variant beside the cases, read so and built through
    /// the target's factory. Null where a field or a case does not convert.
    /// </summary>
    private static string? RebuildInstance(
        string value,
        Analysis.BoundType source,
        Analysis.BoundType target,
        Analysis.ModuleAnalysis analysis,
        int depth,
        Dictionary<string, Recursion> converting)
    {
        var held = $"__instance{depth}";
        var from = CommonEmitter.SpellBoundType(source, BoundTypeNamespace);
        var to = CommonEmitter.SpellBoundType(target, BoundTypeNamespace);
        string? Fields(string receiver, IReadOnlyList<FieldDecl> fields, Func<FieldDecl, Analysis.BoundType, Analysis.BoundType?> typeAt, bool named)
        {
            var parts = new List<string>(fields.Count);
            foreach (var field in fields)
            {
                if (typeAt(field, source) is not { } from
                    || typeAt(field, target) is not { } at
                    || ConvertContainerValue($"{receiver}.{field.Name}", from, at, analysis, depth + 1, converting) is not { } part)
                    return null;
                parts.Add(named ? $"{field.Name}: {part}" : part);
            }
            return string.Join(", ", parts);
        }
        var declaration = analysis.DeclarationOf(target)?.Declaration;
        if (declaration is ShapeDecl or EntityDecl)
        {
            var recordFields = declaration is ShapeDecl shape ? shape.Fields : ((EntityDecl)declaration).Fields;
            var fields = Fields(held, recordFields, (field, instance) => analysis.MemberTypeOf(instance, field.Name), named: true);
            return fields is null ? null : $"(({value}) switch {{ {from} {held} => new {to}({fields}) }})";
        }
        if (declaration is not UnionDecl union)
            return null;
        string? Payload(string receiver, UnionVariant variant) =>
            Fields(receiver, variant.Fields, (field, instance) => analysis.BindType(field.Type) is { } declared
                ? analysis.Instantiated(declared, instance) : null, named: false);
        if (union.TypeCases.Count > 0)
        {
            // An inline variant beside the cases is read with its own
            // `TryGet` and built through the target's factory.
            var chain = $"throw new {EmittedFrameworkTypeNames.InvalidOperationException}()";
            for (var i = union.Variants.Count - 1; i >= 0; i--)
            {
                var variant = union.Variants[i];
                var record = $"{from}.{TypeEmitter.InlineVariantsHolder}.{variant.Name}";
                var item = $"__variant{depth}_{i}";
                if (variant.Fields.Count == 0)
                {
                    chain = $"{held}.TryGet(out {record} _) ? {to}.{variant.Name} : {chain}";
                    continue;
                }
                if (Payload(item, variant) is not { } payload)
                    return null;
                chain = $"{held}.TryGet(out {record} {item}) ? {to}.{variant.Name}({payload}) : {chain}";
            }
            for (var i = union.TypeCases.Count - 1; i >= 0; i--)
            {
                var item = $"__case{depth}_{i}";
                if (analysis.BindType(union.TypeCases[i]) is not { } declared
                    || analysis.Instantiated(declared, source) is not { } fromCase
                    || analysis.Instantiated(declared, target) is not { } toCase
                    || ConvertContainerValue(item, fromCase, toCase, analysis, depth + 1, converting) is not { } entered)
                    return null;
                chain = $"{held}.TryGet(out {CommonEmitter.SpellBoundType(fromCase, BoundTypeNamespace)} {item}) ? new {to}({entered}) : {chain}";
            }
            return $"(({value}) switch {{ {from} {held} => {chain} }})";
        }
        var arms = new List<string>(union.Variants.Count + 1);
        foreach (var variant in union.Variants)
        {
            var record = $"{from}.{TypeEmitter.InlineVariantsHolder}.{variant.Name}";
            if (variant.Fields.Count == 0)
            {
                arms.Add($"{record} => {to}.{variant.Name}");
                continue;
            }
            if (Payload(held, variant) is not { } payload)
                return null;
            arms.Add($"{record} {held} => {to}.{variant.Name}({payload})");
        }
        arms.Add($"_ => throw new {EmittedFrameworkTypeNames.InvalidOperationException}()");
        return $"(({value}) switch {{ {string.Join(", ", arms)} }})";
    }

    /// <summary>
    /// The scalar payload of a stored option at a union with type cases,
    /// entered as a whole value enters it (<see cref="Analysis.Binding.ConversionLattice.PayloadCase"/>):
    /// converted to the case's type, then given to the union's constructor,
    /// so an <c>Integer</c> enters the <c>Decimal</c> case of
    /// <c>Amount(Decimal, String)</c> as <c>new Amount((decimal)x)</c>. Null
    /// below the outermost option, for a container payload and for any
    /// other slot.
    /// </summary>
    private static string? EnterPayloadCase(
        string item,
        Analysis.BoundType source,
        Analysis.BoundType target,
        Analysis.ModuleAnalysis analysis,
        int depth,
        Dictionary<string, Recursion> converting) =>
        depth == 0
        && Analysis.Binding.ConversionLattice.PayloadConvertsWhole(source, analysis)
        && TypeUnionAt(target) is { } at
        && Analysis.Binding.ConversionLattice.PayloadCase(source, target, analysis) is { } caseType
        && ConvertContainerValue(item, source, caseType, analysis, depth + 1, converting) is { } entered
            ? $"new {CommonEmitter.SpellBoundType(at.Union, BoundTypeNamespace)}({entered})"
            : null;

    /// <summary>
    /// The ONE list type both operands of an equality take when one of them is
    /// a list literal or <c>List.Repeat</c>, through the owner every declared
    /// slot uses (<see cref="EmitListAtSlot"/>). The answer does not depend on
    /// which operand asks. A declared operand gives its type. Between two
    /// builders, one over a declared value gives its type before one over
    /// constants, whose integer literal the binder types <c>Integer</c>. When
    /// both hold only constants, the element types join
    /// (<see cref="Analysis.Binding.ConstantListJoin"/>). Null when the
    /// operands give no one type.
    /// </summary>
    private static Analysis.BoundType? ComparisonListType(AstNode side, AstNode other)
    {
        if (_typeAnalysis is not { } analysis)
            return null;
        if (!IsListBuilder(other))
            return EqualityTarget(other, analysis);
        if (IsConstantBuilder(side) && IsConstantBuilder(other))
            return Analysis.Binding.ConstantListJoin.Join(side, other, SourceTypeOf, analysis);
        var sideType = SourceTypeOf(side);
        var otherType = SourceTypeOf(other);
        var sideDeclared = sideType is not null && !IsConstantBuilder(side);
        var otherDeclared = otherType is not null && !IsConstantBuilder(other);
        if (sideDeclared != otherDeclared)
            return sideDeclared ? sideType : otherType;
        if (sideType is null || otherType is null)
            return sideType ?? otherType;
        return Analysis.ModuleAnalysis.SameType(sideType, otherType) ? sideType : null;
    }

    /// <summary>Whether a list builder holds only constants: literals,
    /// <c>None</c>, <c>Some</c> of a constant, and lists of those. An
    /// <c>if</c> or a <c>match</c> does when each branch does.</summary>
    private static bool IsConstantBuilder(AstNode node) => node switch
    {
        ListExpr list => list.Elements.All(IsConstantElement),
        CallExpr call when IsListRepeat(call) => IsConstantElement(call.Arguments[0]),
        IfExpr conditional => IsConstantBuilder(conditional.ThenBranch) && IsConstantBuilder(conditional.ElseBranch),
        MatchExpr match => match.Arms.All(arm => IsConstantBuilder(arm.Body)),
        ExprStatement statement => IsConstantBuilder(statement.Expression),
        _ => false,
    };

    private static bool IsConstantElement(AstNode node) =>
        IsUntypedNone(node)
        || Analysis.NumericNarrowingAnalyzer.IsConstant(node)
        || node is SomeExpr some && IsConstantElement(some.Value)
        || IsListBuilder(node) && IsConstantBuilder(node);

    /// <summary>
    /// A <c>Some(…)</c>, at the slot the typing pass checked it against, else
    /// at the type the typed table gives it, so its payload lowers at the
    /// element type, as beside an equality (#1131, review B1).
    /// </summary>
    private static string EmitSome(SomeExpr some) =>
        _typeAnalysis is { } tableAnalysis
        && (tableAnalysis.Typed.SlotAt(some) ?? tableAnalysis.Typed.TypeOf(some)) is { } tableType
        && EmitSomeAt(some, tableType, tableAnalysis) is { } tabled
            ? tabled
            : _typeAnalysis is { } analysis
              && _expressionTypes is { } expressionTypes
              && expressionTypes.TryGetValue(
                  new Analysis.Binding.ExpressionTypes.ExpressionSite(some.Location, some.End), out var type)
              && EmitSomeAt(some, type, analysis) is { } typed
                ? typed
                : $"{EmittedTypeNames.Option}.Some{TypeArgumentOf(some.Value)}({Emit(some.Value)})";

    /// <summary>The type argument <c>&lt;T&gt;</c> a generic call over
    /// <paramref name="node"/> spells, from the typed table; empty where the
    /// emitter reads none (<see cref="UntypedFragment"/>).</summary>
    private static string TypeArgumentOf(AstNode node) =>
        EmittedTypeOf(node) is var type && type != UntypedFragment ? $"<{type}>" : "";

    /// <summary>
    /// <c>Some(…)</c> at an <c>Option</c> type, which may be an alias over one:
    /// the payload takes the bound element type for every element shape (an
    /// inner <c>Some</c> recurses, an inner <c>None</c> is typed), and each
    /// alias of the path then converts the result. Null when the type is no
    /// <c>Option</c>.
    /// </summary>
    private static string? EmitSomeAt(
        SomeExpr some, Analysis.BoundType optionType, Analysis.ModuleAnalysis analysis)
    {
        if (analysis.ResolveBaseType(optionType) is not
            {
                Base:
                {
                    Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" },
                    TypeArguments: [var element],
                },
            } resolved)
        {
            return null;
        }
        // A whole-number constant takes the element as it takes any slot, so a
        // literal past `ulong`, a signed minimum and constant arithmetic are
        // spelled at the element's width (#1160, #1197): a cast of the
        // integral token is CS1021, and of the host's own arithmetic CS0220.
        // A payload of another number converts as an `Option` payload does at
        // a slot (#1147): `Some(n)` over an `Integer` in a `List<Option<Decimal>>`.
        var payload = some.Value is SomeExpr inner && EmitSomeAt(inner, element, analysis) is { } nested
            ? nested
            : Analysis.Binding.WholeNumberConstants.Fold(some.Value) is not null
                ? EmitCoerced(some.Value, element, typeUntypedNone: true)
            : SourceTypeOf(some.Value) is { } payloadType
              && NumericPayloadConversion("", payloadType, element) is not null
                ? NumericPayloadConversion(Emit(some.Value), payloadType, element)!
                : EmitCoerced(some.Value, element, typeUntypedNone: true);
        return LandUpThePath(
            $"{EmittedTypeNames.Option}.Some<{CommonEmitter.SpellBoundType(element, BoundTypeNamespace)}>({payload})",
            resolved);
    }

    /// <summary>
    /// The type the other operand of an equality gives a <c>Some(…)</c>. A
    /// <c>Some</c> of a value the binder types gives an <c>Option</c> of that
    /// type. A <c>Some</c> of a constant gives none, because the constant
    /// takes its type from the other side.
    /// </summary>
    private static Analysis.BoundType? EqualityTarget(AstNode other, Analysis.ModuleAnalysis analysis) =>
        other is SomeExpr { Value: var constant } && Analysis.NumericNarrowingAnalyzer.IsConstant(constant)
            ? null
            : SourceTypeOf(other)
              ?? UnwrappedAliasType(other, analysis)
              ?? (other is SomeExpr { Value: var payload } && SourceTypeOf(payload) is { } payloadType
                  ? analysis.BuiltInType("Option", [payloadType], other.Location)
                  : null);

    /// <summary>
    /// The type of an alias operand after the <c>.Value</c> accesses that
    /// <c>UfcsRewriter</c> inserts to reach the alias's base: the binder types
    /// the alias, and each access is one hop of its path. Null for a node that
    /// is no such access.
    /// </summary>
    private static Analysis.BoundType? UnwrappedAliasType(AstNode node, Analysis.ModuleAnalysis analysis)
    {
        var hops = 0;
        while (node is MemberAccessExpr { MemberName: "Value" } access && SourceTypeOf(node) is null)
        {
            node = access.Object;
            hops++;
        }
        return hops > 0
            && SourceTypeOf(node) is { } alias
            && analysis.ResolveBaseType(alias) is { AliasPath: var path }
            && hops < path.Count
                ? path[hops]
                : null;
    }

    /// <summary>
    /// An integer literal past <c>ulong</c>, negated or not, where the slot
    /// or the subject is of <paramref name="width"/> <c>Decimal</c> (#676):
    /// the host has no integral literal for it, and that is the one width
    /// that holds it, so it is spelled as the decimal constant it is. Null
    /// elsewhere: every smaller literal keeps the host's implicit conversion,
    /// and no other width holds the value.
    /// </summary>
    private static string? WideDecimalConstant(AstNode value, string? width)
    {
        if (width is not "Decimal" || Analysis.Binding.WholeNumberConstants.IsArithmetic(value))
            return null;
        var (negated, operand) = value is UnaryExpr { Operator: "-", Operand: var inner }
            ? (true, inner)
            : (false, value);
        // A negated literal past `long` has no signed host literal either:
        // unary minus over a `ulong` literal is CS0023.
        if ((negated ? PastLong(operand) : PastUlong(operand)) is not { } wide)
            return null;
        var constant = EmitNumericLiteralForTarget(width, wide);
        return negated ? $"checked(-({constant}))" : constant;
    }

    /// <summary>An integer literal whose negation is past <c>long</c>: a
    /// magnitude above 9223372036854775808; null for any other node.</summary>
    private static LiteralExpr? PastLong(AstNode node) =>
        node is LiteralExpr { Kind: LiteralKind.Integer, RawValue: var raw } literal
        && !(ulong.TryParse(raw, out var magnitude) && magnitude <= 9223372036854775808UL)
            ? literal
            : null;

    /// <summary>An integer literal past <c>ulong</c>, the widest integral
    /// literal the host spells; null for any other node.</summary>
    private static LiteralExpr? PastUlong(AstNode node) =>
        node is LiteralExpr { Kind: LiteralKind.Integer, RawValue: var raw } literal
        && !ulong.TryParse(raw, out _)
            ? literal
            : null;

    /// <summary>
    /// A numeric literal the binder target-typed to a numeric scalar. A
    /// <c>Decimal</c> target needs the <c>m</c> suffix so
    /// <c>TrulicEquality.AreEqual</c> infers one type; whole-number targets
    /// reuse the ordinary integer emit (bare when it fits <c>int</c>).
    /// </summary>
    private static string EmitNumericLiteralForTarget(string trulicType, LiteralExpr lit) =>
        trulicType == "Rational"
            ? $"global::Trulic.Runtime.Rational.ParseExact(\"{lit.RawValue}\")"
            : string.Equals(trulicType, "Decimal", System.StringComparison.Ordinal)
            ? $"global::Trulic.Runtime.Rational.ParseExact(\"{lit.RawValue}\").ToDecimalExact()"
            : EmitLiteral(lit);

    private static string ScalarRead(Analysis.BoundType? type, string emitted) =>
        _typeAnalysis is { } analysis && type is not null
        && analysis.ResolveBaseType(type) is
            { AliasHops: > 0 and var hops, Base: { Identity: Analysis.BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 } }
            ? UnwrapAlias(emitted, hops)
            : emitted;

    private static string EmitUnary(UnaryExpr un)
    {
        // The `long` minimum is named here (#676), because the host types its
        // magnitude past `long` and cannot negate it into one.
        if (un.Operator == "-" && LongMinimumOf(un.Operand) is { } minimum)
            return minimum;
        var operand = ScalarRead(OperandType(un.Operand), Emit(un.Operand));
        var op = CommonEmitter.MapOperator(un.Operator);
        // Guard unary negation: `checked(-x)` throws on the single overflowing
        // case (negating the minimum value) instead of returning it unchanged.
        if (un.Operator == "-")
            return EmittedTypeOf(un) == EmittedTypeNames.Rational
                ? $"-((global::Trulic.Runtime.Rational)({operand}))"
                : $"checked(-({operand}))";
        return $"{op}({operand})";
    }

    /// <summary>
    /// <c>long.MinValue</c> for the integer literal a negation of it is the
    /// <c>long</c> minimum; null for any other operand (#676). The magnitude
    /// is one past <c>long</c>, so the host cannot negate the bare literal. A
    /// padded spelling, <c>-09223372036854775808</c>, is the same value.
    /// </summary>
    private static string? LongMinimumOf(AstNode operand) =>
        Analysis.Binding.WholeNumberConstants.TryLiteral(operand, out var magnitude)
        && magnitude == (System.Numerics.BigInteger.One << 63)
            ? "long.MinValue"
            : null;

    /// <summary>A literal pattern over <paramref name="subject"/> at the
    /// subject's type (#676), bare or as the operand of a leading
    /// comparison: a negated integer literal at the <c>long</c> minimum is
    /// its named constant, an integer literal past <c>ulong</c> over
    /// a <c>Decimal</c> subject is a decimal constant
    /// (<see cref="WideDecimalConstant"/>), and any other pattern is emitted
    /// at the subject's bound type (<see cref="EmitPattern"/>). A constant
    /// pattern takes the subject's type, so nothing wider than the subject can
    /// spell it.</summary>
    private static string EmitPatternOver(
        AstNode pattern, AstNode? subject, Analysis.BoundType? recordedSubjectType = null)
    {
        if (subject is null)
            return EmitPattern(pattern);
        var subjectType = recordedSubjectType ?? PatternSubjectTypeOf(subject);
        if (EmitNumericPattern(pattern, subjectType) is { } numeric) return numeric;
        var width = subjectType is { } recorded && _typeAnalysis is { } analysis
                    && analysis.ResolveBaseType(recorded)?.Base.Identity is
                        Analysis.BoundTypeIdentity.BuiltIn { Name: var name }
            ? name
            : ScalarWidthOf(subject);
        // A leading comparison, `>= (-9223372036854775808)`, compares its
        // operand at the subject's type as a bare literal pattern does.
        var comparison = ComparisonPatterns.AsLeadingOperatorPattern(pattern);
        var operand = comparison?.Operand ?? pattern;
        var spelled = operand is UnaryExpr { Operator: "-", Operand: var negated }
            && LongMinimumOf(negated) is { } minimum
                ? minimum
                : WideDecimalConstant(operand, width);
        return comparison is { } leading
            ? $"{leading.Operator} {spelled ?? EmitPattern(leading.Operand, subjectType)}"
            : spelled ?? EmitPattern(pattern, subjectType);
    }

    /// <summary>The built-in scalar the binder types <paramref name="value"/>
    /// as, through any alias, else null.</summary>
    private static string? ScalarWidthOf(AstNode value) =>
        SourceTypeOf(value) is { } bound
        && _typeAnalysis is { } analysis
        && analysis.ResolveBaseType(bound)?.Base.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: var name }
            ? name
            : null;

    // The canonical list of reserved intrinsic member-call names lives in
    // Analysis (IntrinsicMemberCalls) so the UfcsRewriter can consult it
    // without taking a dependency on CodeGen. Codegen's intrinsic dispatch
    // is driven by the maps below; the set is kept in sync by convention.

    internal enum MemberLoweringRoute
    {
        Native,
        Materialized,
        // A runtime helper whose overloads dispatch by the receiver's C# type,
        // so a `String` keeps its type where a collection gives a `List`.
        Sequence,
        Scalar,
        Option,
        Case,
        Split,
        Slice,
        StartsWith,
        EndsWith,
        Trim,
        Replace,
        Join,
        EqualsIgnoringCase,
        Flatten,
    }

    internal enum MemberContractOwner
    {
        CollectionOperation,
        IntrinsicSignature,
        Other,
    }

    internal sealed record MemberLowering(
        string Suffix,
        string? HostMember,
        MemberLoweringRoute Route,
        MemberContractOwner ContractOwner);

    private static readonly MemberLowering[] MemberLowerings =
    [
        new(".add", ".Add", MemberLoweringRoute.Native, MemberContractOwner.CollectionOperation),
        new(".contains", ".Contains", MemberLoweringRoute.Native, MemberContractOwner.Other),
        new(".containsKey", ".ContainsKey", MemberLoweringRoute.Native, MemberContractOwner.Other),
        new(".get", ".Get", MemberLoweringRoute.Native, MemberContractOwner.Other),
        new(".set", ".Set", MemberLoweringRoute.Native, MemberContractOwner.CollectionOperation),
        new(".remove", ".Remove", MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
        new(".Distinct", ".Distinct", MemberLoweringRoute.Native, MemberContractOwner.CollectionOperation),
        new(".map", ".Select", MemberLoweringRoute.Materialized, MemberContractOwner.CollectionOperation),
        new(".filter", ".Where", MemberLoweringRoute.Materialized, MemberContractOwner.CollectionOperation),
        new(".sort", ".TrulicSortBy", MemberLoweringRoute.Materialized, MemberContractOwner.CollectionOperation),
        new(".take", "Take", MemberLoweringRoute.Sequence, MemberContractOwner.CollectionOperation),
        new(".drop", "Drop", MemberLoweringRoute.Sequence, MemberContractOwner.CollectionOperation),
        new(".Reverse", "Reverse", MemberLoweringRoute.Sequence, MemberContractOwner.CollectionOperation),
        new(".Keys", ".TrulicKeys", MemberLoweringRoute.Materialized, MemberContractOwner.CollectionOperation),
        new(".Values", ".TrulicValues", MemberLoweringRoute.Materialized, MemberContractOwner.CollectionOperation),
        new(".fold", ".Aggregate", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".reduce", ".Aggregate", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".any", ".Any", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".exists", ".Any", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".some", ".Any", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".all", ".All", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".forall", ".All", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".every", ".All", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        // The runtime's own aggregates (#750): a whole-number total is the
        // 64-bit checked `Integer`, and an extremum's key orders as `sort`
        // orders it.
        new(".sum", ".TrulicSum", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".count", ".TrulicCount", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".min", ".TrulicMinBy", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".max", ".TrulicMaxBy", MemberLoweringRoute.Scalar, MemberContractOwner.CollectionOperation),
        new(".Head", ".First", MemberLoweringRoute.Option, MemberContractOwner.IntrinsicSignature),
        new(".FirstOrNone", ".First", MemberLoweringRoute.Option, MemberContractOwner.IntrinsicSignature),
        new(".Last", ".Last", MemberLoweringRoute.Option, MemberContractOwner.IntrinsicSignature),
        new(".toDecimalExact", ".ToDecimalExact", MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
        new(".toIntegerExact", ".ToIntegerExact", MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
        new(".mod", ".ModInteger", MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
        new(".rem", ".RemInteger", MemberLoweringRoute.Native, MemberContractOwner.IntrinsicSignature),
        new(".toLower", "ToLower", MemberLoweringRoute.Case, MemberContractOwner.Other),
        new(".toUpper", "ToUpper", MemberLoweringRoute.Case, MemberContractOwner.Other),
        new(".split", null, MemberLoweringRoute.Split, MemberContractOwner.CollectionOperation),
        new(".slice", null, MemberLoweringRoute.Slice, MemberContractOwner.IntrinsicSignature),
        new(".startsWith", null, MemberLoweringRoute.StartsWith, MemberContractOwner.IntrinsicSignature),
        new(".endsWith", null, MemberLoweringRoute.EndsWith, MemberContractOwner.IntrinsicSignature),
        new(".Trim", null, MemberLoweringRoute.Trim, MemberContractOwner.IntrinsicSignature),
        new(".replace", null, MemberLoweringRoute.Replace, MemberContractOwner.IntrinsicSignature),
        new(".join", null, MemberLoweringRoute.Join, MemberContractOwner.IntrinsicSignature),
        new(".equalsIgnoringCase", null, MemberLoweringRoute.EqualsIgnoringCase, MemberContractOwner.IntrinsicSignature),
        new(".Flatten", null, MemberLoweringRoute.Flatten, MemberContractOwner.IntrinsicSignature),
    ];

    /// <summary>How one compile-time constructor lowers: the argument count it
    /// requires (<c>null</c> accepts any, which is what the <c>Bytes</c> forms
    /// want) and the emitted C# built from the already-emitted arguments.</summary>
    /// <param name="Denotes">
    /// The built-in scalar a call of this constructor is a VALUE of, or null
    /// where no one scalar name answers — <c>List.Repeat</c> returns a generic
    /// list. It is here rather than in a second table because "is this call an
    /// intrinsic" already has one answer, and "what is it a value of" is the
    /// same question asked by the binder (#798).
    /// </param>
    private sealed record IntrinsicConstructor(
        int? Arity, Func<IReadOnlyList<string>, string> Lower, string? Denotes = null);

    /// <summary>
    /// The compile-time constructors, keyed by the exact two-segment target that
    /// names each one — the ONE table both <see cref="EmitCall"/> and
    /// <see cref="IsIntrinsicallyLowered"/> read, so "is this call an intrinsic"
    /// has a single answer (#634).
    /// <para>
    /// Keyed by the whole pair, never by the head. A head test says
    /// <c>Bytes.Anything(…)</c> is an intrinsic on the strength of its first
    /// segment, which is a claim about a member the lowering does not handle;
    /// the propagation guard would then decline a call that resolves to a real
    /// rejecting function, which is the defect it exists to fix.
    /// </para>
    /// </summary>
    private static readonly Dictionary<(string Head, string Member), IntrinsicConstructor> IntrinsicConstructors = new()
    {
        [("List", "Repeat")] = new(2, args => $"{EmittedTypeNames.TrulicList}.Repeat({args[0]}, {args[1]})"),
        [("Bytes", "FromHex")] = new(
            null, args => $"{EmittedTypeNames.TrulicBytes}.FromHex({SoleArgument(args)})", "Bytes"),
        [("Bytes", "FromString")] = new(
            null, args => $"{EmittedTypeNames.TrulicBytes}.FromUtf8({SoleArgument(args)})", "Bytes"),
        // The zone constructors (#795, ADR-0029). `FixedOffset` is total and
        // machine-independent. `Of` names a zone of the bundled release, and
        // `BuiltInConstructorAnalyzer` has already checked that the release
        // carries it — so the emitted call is the one that never gives null.
        [("Zone", "FixedOffset")] = new(
            2, args => $"{EmittedTypeNames.Zone}.FixedOffset({args[0]}, {args[1]})", "Zone"),
        [("Zone", "Of")] = new(1, args => $"{EmittedTypeNames.Zone}.Named({args[0]})", "Zone"),
        // The calendar-span constructors (#798, ADR-0029). The host names two
        // of them differently, because the struct reads its counts back
        // through properties of those names.
        [("CalendarDuration", "Of")] = new(
            3, args => $"{EmittedTypeNames.CalendarDuration}.Of({args[0]}, {args[1]}, {args[2]})", "CalendarDuration"),
        [("CalendarDuration", "Years")] = new(
            1, args => $"{EmittedTypeNames.CalendarDuration}.OfYears({args[0]})", "CalendarDuration"),
        [("CalendarDuration", "Months")] = new(
            1, args => $"{EmittedTypeNames.CalendarDuration}.OfMonths({args[0]})", "CalendarDuration"),
        [("CalendarDuration", "Days")] = new(
            1, args => $"{EmittedTypeNames.CalendarDuration}.OfDays({args[0]})", "CalendarDuration"),
    };

    /// <summary>The `Bytes` constructors take one argument; any other count
    /// emits the empty argument list it emitted before this was a table, so a
    /// mis-arity call keeps failing at the host compiler rather than here.</summary>
    private static string SoleArgument(IReadOnlyList<string> args) => args.Count == 1 ? args[0] : "";

    /// <summary>
    /// The <c>(head, member)</c> pairs this emitter lowers as compile-time
    /// constructors, read from the table itself. Published so a gate can cross
    /// them against the vocabulary Analysis refuses from —
    /// <c>BuiltInConstructorSurfaceTests</c> is that gate, and the two sides come
    /// from different files so neither can drift silently.
    /// </summary>
    internal static IReadOnlyCollection<(string Head, string Member)> IntrinsicConstructorNames { get; } =
        new ReadOnlyCollection<(string, string)>([.. IntrinsicConstructors.Keys]);

    /// <summary>
    /// The total compile-time constructors written as a VALUE rather than a
    /// call — <c>Bytes.Empty</c>, <c>Uuid.Empty</c> — and the scalar each
    /// denotes. Separate from <see cref="IntrinsicConstructors"/> because that
    /// table is keyed by argument count and these take no parentheses at all.
    /// </summary>
    private static readonly Dictionary<(string Head, string Member), string> IntrinsicValues = new()
    {
        [("Bytes", "Empty")] = "Bytes",
        [("Uuid", "Empty")] = "Uuid",
    };

    /// <summary>
    /// The built-in scalar the VALUE spelling <c>head.member</c> is a value of,
    /// or null when this emitter lowers no such constructor.
    /// <para>
    /// Published for the same reason as
    /// <see cref="IntrinsicConstructorDenotes"/>, and it is the half that was
    /// missing: a value spelling parses as a bare qualified name, so the
    /// call-keyed table above never sees it, and the binder typed neither
    /// <c>Bytes.Empty</c> nor <c>Uuid.Empty</c>. Every rule needing both
    /// operands determined then went silent — a `Bytes` ordering reached the
    /// emitter's own refusal, and a `Uuid` ordering reached the host and
    /// COMPILED into an order the language never defined (#404, #908).
    /// </para>
    /// </summary>
    internal static string? IntrinsicValueDenotes(string head, string member) =>
        IntrinsicValues.TryGetValue((head, member), out var denotes) ? denotes : null;

    /// <summary>The <c>(head, member)</c> pairs <see cref="IntrinsicValues"/>
    /// lowers, read from the table itself, as
    /// <see cref="IntrinsicConstructorNames"/> is.</summary>
    internal static IReadOnlyCollection<(string Head, string Member)> IntrinsicValueNames { get; } =
        new ReadOnlyCollection<(string, string)>([.. IntrinsicValues.Keys]);

    /// <summary>
    /// The built-in scalar a call of <c>head.member</c> with
    /// <paramref name="arguments"/> arguments is a value of, or null when this
    /// emitter lowers no such constructor, when the count disagrees, or when
    /// no one scalar name answers.
    /// <para>
    /// Published so the BINDER reads the same table the lowering does. A
    /// spelling the emitter turns into a value of a scalar, and the binder
    /// cannot type, is a program where every rule needing both operands
    /// determined goes silent and the author meets the host's CS0019 instead
    /// (#798).
    /// </para>
    /// </summary>
    internal static string? IntrinsicConstructorDenotes(string head, string member, int arguments) =>
        IntrinsicConstructors.TryGetValue((head, member), out var constructor)
        && (constructor.Arity is null || constructor.Arity == arguments)
            ? constructor.Denotes
            : null;

    /// <summary>The compile-time constructor this call names, or <c>null</c>.</summary>
    private static IntrinsicConstructor? IntrinsicConstructorFor(CallExpr call) =>
        call.Target is QualifiedIdentifierExpr { Parts.Count: 2 } target
        && IntrinsicConstructors.TryGetValue((target.Parts[0], target.Parts[1]), out var constructor)
        && HeadIsTheBuiltIn(target)
        && (constructor.Arity is null || constructor.Arity == call.Arguments.Count)
            ? constructor
            : null;

    /// <summary>
    /// Every method name <see cref="EmitCall"/> lowers as an intrinsic, READ OFF
    /// the tables it dispatches on rather than listed again.
    /// <para>
    /// Do not replace this with a written-out list, however obvious the entries
    /// look. A classifier that enumerates its axis needs a human to predict each
    /// new member, and the prediction is what fails: a name added to one of
    /// those tables would keep the intrinsic lowering and lose the exclusion,
    /// which is the same defect this guard exists to close. Deriving it means
    /// one edit covers both.
    /// </para>
    /// <para>
    /// Declared after the tables because a static initializer runs in
    /// declaration order.
    /// </para>
    /// </summary>
    private static readonly HashSet<string> IntrinsicMethodNames = new(
        MemberLowerings.Select(lowering => lowering.Suffix.TrimStart('.'))
            .Concat(new[] { "Length", "Text" })
            .Concat(Analysis.TemporalMembers.CallNames),
        StringComparer.Ordinal);

    /// <summary>
    /// The names this emitter lowers as intrinsics, so
    /// <c>IntrinsicVocabularyConvergenceTests</c> can cross them against
    /// Analysis's <c>IntrinsicMemberCalls</c> — the two owners #728 found
    /// disagreeing. A <see cref="ReadOnlyCollection{T}"/> because the backing
    /// set decides emit behaviour process-wide and has mutators to cast back to.
    /// </summary>
    internal static IReadOnlyCollection<string> LoweredMethodNames { get; } =
        new ReadOnlyCollection<string>([.. IntrinsicMethodNames]);

    internal static IReadOnlyCollection<string> CollectionContractMethodNames { get; } =
        CollectionContractMethodNamesFor(MemberLowerings);

    internal static IReadOnlyCollection<string> CollectionContractMethodNamesFor(
        IEnumerable<MemberLowering> lowerings) =>
        new ReadOnlyCollection<string>(lowerings
            .Where(RequiresCollectionContract)
            .Select(lowering => lowering.Suffix.TrimStart('.'))
            .ToList());

    private static bool RequiresCollectionContract(MemberLowering lowering) =>
        lowering.ContractOwner == MemberContractOwner.CollectionOperation
        || lowering.Route is MemberLoweringRoute.Materialized
            or MemberLoweringRoute.Sequence
            or MemberLoweringRoute.Scalar
            or MemberLoweringRoute.Split;

    /// <summary>
    /// Whether <see cref="EmitCall"/> lowers this call through an intrinsic rule
    /// rather than as a call to a declared function (#634).
    /// <para>
    /// Both halves answer from what the lowering actually does, never from the
    /// shape of the name. A constructor is looked up by its whole two-segment
    /// target in the table <see cref="EmitCall"/> dispatches on, so a member
    /// that table does not carry stays an ordinary call. The suffix rules match
    /// on the EMITTED target text, so a dotted target ending in an intrinsic
    /// method name is lowered as that intrinsic whatever precedes it, and the
    /// last segment is the faithful mirror of that. A bare target is never
    /// intrinsic — it carries no dot for the suffix rules to match.
    /// </para>
    /// <para>
    /// Erring either way costs a real program. Failing to exclude an intrinsic
    /// wraps a value that is not a <c>Result</c>; excluding too much declines a
    /// rejecting call and drops the propagation, which is #634 again. That is
    /// why neither half is allowed to approximate.
    /// </para>
    /// </summary>
    private static bool IsIntrinsicallyLowered(CallExpr call) =>
        IntrinsicConstructorFor(call) is not null
        || LiteralSpellingOf(call) is not null
        || call.Target switch
        {
            QualifiedIdentifierExpr { Parts.Count: >= 2 } dotted
                => IntrinsicMethodNames.Contains(dotted.Parts[dotted.Parts.Count - 1]),
            MemberAccessExpr member => IntrinsicMethodNames.Contains(member.MemberName),
            _ => false,
        };

    /// <summary>
    /// What the position of an intrinsic call tells the call's arguments.
    /// <see cref="ResultSlot"/> is the type the call's value fills: the slot a
    /// targeted call lands in, else the binder's type for the call. A
    /// <c>fold</c> seeds with a value of that type (#784), and a <c>map</c>
    /// callback that gives a whole-number constant gives one of its element
    /// (#1075). <see cref="FoldSeedWidth"/> is the C# width of an untargeted
    /// fold's integer-literal seed (#1083).
    /// </summary>
    private readonly record struct IntrinsicCallSlots(
        string? FoldSeedWidth, Analysis.BoundType? ResultSlot);

    private static string EmitCall(CallExpr call, IntrinsicCallSlots slots = default)
    {
        if (HoistedTextOf(call) is { } hoisted)
            return hoisted;
        slots = slots with { FoldSeedWidth = BoundFoldWidth(call) ?? slots.FoldSeedWidth };
        // The compile-time constructors — total, bounded companions to the
        // `[...]` literal (`List.Repeat(item, count)` builds a count-sized list)
        // and the literal-argument-only `Bytes` decoders (runtime/partial
        // decoding stays Standard.Encoding.FromHex → Result). Dispatched through
        // the shared table so the propagation guard reads the same answer.
        if (IntrinsicConstructorFor(call) is { } intrinsic)
        {
            // A `List.Repeat` no slot types is spelled at the list the typing
            // pass gives it, so the host infers no type argument.
            if (IsListRepeat(call)
                && ListElementOf(_typeAnalysis?.Typed.TypeOf(call)) is { } item)
            {
                return $"{EmittedTypeNames.TrulicList}.Repeat<{CommonEmitter.SpellBoundType(item, BoundTypeNamespace)}>("
                    + $"{Emit(call.Arguments[0])}, {Emit(call.Arguments[1])})";
            }
            return intrinsic.Lower([.. call.Arguments.Select(Emit)]);
        }

        // The literal spellings — `Instant("…")`, `Date("…")`, `Time("…")`,
        // `LocalDateTime("…")`, `Duration("…")`, `Uuid("…")` (ADR-0029). Lowered
        // through the same table a target-typed string literal uses. So the two
        // spellings of one value emit the same C#.
        if (LiteralSpellingOf(call) is { } spelling
            && CommonEmitter.EmitStringLiteralScalar(
                spelling.TypeName, EmitLiteral(spelling.Literal)) is { } literalValue)
        {
            return literalValue;
        }

        // A member on a `Bytes` receiver, from the table Analysis owns. Before
        // the intrinsic dispatch below, which reads the emitted target's
        // suffix and so cannot tell a byte string from a list.
        if (BytesShapeOf(call) is { } bytesShape
            && EmitCallReceiver(call.Target) is { } bytesReceiver)
        {
            return FormatTemporal(
                bytesShape,
                bytesReceiver,
                call.Arguments.Count == 1 ? Emit(call.Arguments[0]) : null);
        }

        if (IntrinsicOperationOf(call) is { } operation
            && IntrinsicReceiverOf(call.Target) is { } intrinsicReceiver)
        {
            var emittedReceiver = call.Target is QualifiedIdentifierExpr { Parts.Count: > 2 } qualifiedReceiver
                ? EmitPath(qualifiedReceiver, qualifiedReceiver.Parts.Count - 1)
                : null;
            return EmitIntrinsicOperation(operation, call, intrinsicReceiver, call.Arguments, slots, emittedReceiver);
        }

        // `at.in(zone)` — the one projection that takes a zone (#795,
        // ADR-0029). Lowered from the same table the parenless components come
        // from, so the type the analysis tier reads and the C# an author gets
        // cannot disagree.
        if (TemporalShapeOf(call, 0) is { } projectionShape
            && EmitCallReceiver(call.Target, unwrapAliases: true) is { } projectionReceiver)
        {
            return FormatTemporal(
                projectionShape, projectionReceiver, EmitResolvedReceiver(call.Arguments[0]));
        }

        var memberName = call.Target switch
        {
            MemberAccessExpr member => member.MemberName,
            QualifiedIdentifierExpr path => path.Parts[^1],
            _ => null,
        };
        // A value member is never called (#1249): analysis refuses its call
        // form (TRULIC2175), so a call that ends in its name is a function's,
        // such as an imported `Values()` qualified to its functions class.
        var valueMember = memberName is not null && Analysis.IntrinsicMemberCalls.ZeroArgument(memberName);
        var target = memberName is not null
            && !valueMember
            && Analysis.IntrinsicMemberCalls.IsReserved(memberName)
            && EmitCallReceiver(call.Target, unwrapAliases: true) is { } memberReceiver
                ? $"{memberReceiver}.{CommonEmitter.EscapeCSharpIdentifier(memberName)}"
                : EmitCallTarget(call.Target);
        if (_aliasCalls is { } aliasCalls
            && aliasCalls.TryGetValue(
                new Analysis.Binding.ExpressionTypes.ExpressionSite(call.Location, call.End),
                out var aliasCall))
        {
            var aliasArgs = string.Join(", ", call.Arguments.Select(
                argument => EmitCoerced(argument, aliasCall.ParameterType)));
            return EmitAliasCall(call, aliasCall.AliasType, aliasArgs);
        }
        if (call.Target is IdentifierExpr or QualifiedIdentifierExpr
            && GenericUnionSpelling(call.Target, call) is { } instance)
            target = $"{instance}.{memberName ?? ((IdentifierExpr)call.Target).Name}";
        // The member is the last segment of the emitted target, the text the
        // suffix rules below match on.
        // Emitted once, and only by the route that writes them: a `fold`
        // lowers its arguments through EmitAggregateArgs, and emitting them
        // here as well would allocate a second set of branch ids for a seed
        // the output never carries.
        string? emittedArgs = null;
        string Args() => emittedArgs ??= IntrinsicReceiverOf(call.Target) is { } argumentReceiver
            ? EmitMemberArguments(argumentReceiver, target[(target.LastIndexOf('.') + 1)..], call.Arguments, slots)
            : string.Join(", ", call.Arguments.Select(EmitArgument));

        if (TypedIntrinsicName(call.Target) is { } typed && !LoweredBeforeTheirSignature.Contains(typed))
            return EmitDeclaredCall(call, target, Args);

        if (!valueMember
            && TryEmitMemberIntrinsic(target, Args, call.Arguments, slots,
                IntrinsicTypesOf(call, null, call.Arguments)) is { } memberIntrinsic)
            return memberIntrinsic;

        // A `contextual` callee carries one required parameter per declared
        // capability, and the caller holds each of them as a parameter of the
        // same name. The manifest emitter has threaded these since capabilities
        // existed; an ordinary body call did not, so the two call paths
        // disagreed about the same signature (#655).
        return EmitDeclaredCall(call, target, Args);
    }

    /// <summary>
    /// The member intrinsics, lowered by matching the EMITTED target's suffix —
    /// or <c>null</c> when the target names none of them.
    /// <para>
    /// Extracted from <see cref="EmitCall"/> so the parenless spelling of a
    /// zero-argument intrinsic (<c>xs.Head</c>) reaches the same lowering as
    /// its call form without a second copy of these rules. It takes the target
    /// already emitted, because that is what the suffix rules match on, and
    /// because re-entering <see cref="EmitCall"/> from the member-access case
    /// would not terminate — <see cref="EmitCall"/> emits its own target.
    /// </para>
    /// </summary>
    private static string? TryEmitMemberIntrinsic(
        string target,
        Func<string> emitArgs,
        IReadOnlyList<AstNode> arguments,
        IntrinsicCallSlots slots,
        IntrinsicTypes? types = null)
    {
        types ??= IntrinsicTypes.None;
        foreach (var lowering in MemberLowerings)
        {
            if (!target.EndsWith(lowering.Suffix)) continue;
            var obj = CallbackReceiver(
                lowering, target.Substring(0, target.Length - lowering.Suffix.Length), types.Receiver);
            var typeArguments = lowering.HostMember is null ? "" : types.ArgumentsOf(lowering.HostMember, arguments.Count);
            // An `Aggregate` writes its arguments through EmitAggregateArgs
            // alone, so they are not emitted here.
            var args = lowering is { Route: MemberLoweringRoute.Scalar, HostMember: ".Aggregate" } ? "" : emitArgs();
            switch (lowering.Route)
            {
                case MemberLoweringRoute.Native:
                    return string.IsNullOrEmpty(args)
                        ? $"{obj}{lowering.HostMember}{typeArguments}()"
                        : $"{obj}{lowering.HostMember}{typeArguments}({args})";
                case MemberLoweringRoute.Materialized:
                {
                    var call = string.IsNullOrEmpty(args)
                        ? $"{obj}{lowering.HostMember}{typeArguments}()"
                        : $"{obj}{lowering.HostMember}{typeArguments}({args})";
                    var materialized = types.ResultElement is { } produced ? $"<{produced}>" : "";
                    return $"{EmittedTypeNames.TrulicList}.From{materialized}({call})";
                }
                case MemberLoweringRoute.Sequence:
                {
                    var sequence = types.Receiver is { Element: { } element, Text: false } ? $"<{element}>" : "";
                    return string.IsNullOrEmpty(args)
                        ? $"{EmittedTypeNames.TrulicSequence}.{lowering.HostMember}{sequence}({obj})"
                        : $"{EmittedTypeNames.TrulicSequence}.{lowering.HostMember}{sequence}({obj}, {args})";
                }
                case MemberLoweringRoute.Scalar:
                {
                    var scalarArgs = lowering.HostMember == ".Aggregate"
                        ? EmitAggregateArgs(arguments, slots, types.ResultType)
                        : args;
                    return string.IsNullOrEmpty(scalarArgs)
                        ? $"{obj}{lowering.HostMember}{typeArguments}()"
                        : $"{obj}{lowering.HostMember}{typeArguments}({scalarArgs})";
                }
                case MemberLoweringRoute.Option:
                {
                    return EmitOptionWrapped(obj, lowering.HostMember!.TrimStart('.'), types.HostResultElement);
                }
                case MemberLoweringRoute.Case:
                    return $"{EmittedTypeNames.TrulicCase}.{lowering.HostMember}((string)({obj}), {args})";
                case MemberLoweringRoute.Split:
                    return $"{EmittedTypeNames.TrulicList}.From<string>(((string)({obj})).Split({args}))";
                case MemberLoweringRoute.Slice:
                    return $"{EmittedTypeNames.TrulicString}.Slice((string)({obj}), {args})";
                case MemberLoweringRoute.StartsWith:
                    return $"{EmittedTypeNames.TrulicString}.StartsWith((string)({obj}), {args})";
                case MemberLoweringRoute.EndsWith:
                    return $"{EmittedTypeNames.TrulicString}.EndsWith((string)({obj}), {args})";
                case MemberLoweringRoute.Trim:
                    return $"{EmittedTypeNames.TrulicString}.Trim((string)({obj}))";
                case MemberLoweringRoute.Replace:
                    return $"{EmittedTypeNames.TrulicString}.Replace((string)({obj}), {args})";
                case MemberLoweringRoute.Join:
                    return $"{EmittedTypeNames.TrulicString}.Join({obj}, {args})";
                case MemberLoweringRoute.EqualsIgnoringCase:
                    return $"{EmittedTypeNames.TrulicString}.EqualsIgnoringCase((string)({obj}), {args})";
                case MemberLoweringRoute.Flatten:
                    return types.ResultElement is { } flat
                        ? $"{EmittedTypeNames.TrulicList}.Flatten<{flat}>({obj})"
                        : $"{EmittedTypeNames.TrulicList}.Flatten({obj})";
                default:
                    throw new InvalidOperationException("Unknown intrinsic member lowering route.");
            }
        }

        return null;
    }

    /// <summary>
    /// The sequence a member that hands an element to a callback walks: the
    /// runtime's <c>Elements</c>, which gives a string's code points as
    /// one-code-point strings and every other sequence as itself (#1103). The
    /// overload resolves by the receiver's C# type, so a receiver the binder
    /// did not type walks the same elements.
    /// </summary>
    private static string CallbackReceiver(MemberLowering lowering, string receiver, CollectionTypes types) =>
        Analysis.IntrinsicCallSignatures.CollectionOperation(lowering.Suffix.Substring(1)) is
            { CallbackKind: not Analysis.CollectionCallbackKind.None }
            ? types is { Element: { } element, Text: false }
                ? $"{EmittedTypeNames.TrulicSequence}.Elements<{element}>({receiver})"
                : $"{EmittedTypeNames.TrulicSequence}.Elements({receiver})"
            : receiver;

    private static AstNode? IntrinsicReceiverOf(AstNode target) => target switch
    {
        MemberAccessExpr member => member.Object,
        QualifiedIdentifierExpr { Parts.Count: 2 } path =>
            new IdentifierExpr(path.Parts[0], path.Location),
        QualifiedIdentifierExpr { Parts.Count: > 2 } path =>
            new QualifiedIdentifierExpr([.. path.Parts.Take(path.Parts.Count - 1)], path.Location),
        _ => null,
    };

    private static string EmitIntrinsicOperation(
        Analysis.IntrinsicOperations.Found operation,
        AstNode site,
        AstNode receiver,
        IReadOnlyList<AstNode> arguments,
        IntrinsicCallSlots slots = default,
        string? emittedReceiver = null)
    {
        if (!operation.HasCompletePlan)
            throw new InvalidOperationException(
                $"Intrinsic '{operation.Name}' has no complete conversion plan.");
        var value = UnwrapAlias(emittedReceiver ?? EmitReceiver(receiver), operation.AliasHops);
        var types = LandedElementTypes(
            operation.Name, arguments, slots,
            IntrinsicTypesOf(site, operation.Receiver?.Base ?? operation.CollectionReceiver?.Base, arguments));
        if (operation.Signature is null)
        {
            var target = value + "." + operation.Name;
            return TryEmitMemberIntrinsic(
                       target, () => EmitMemberArguments(receiver, operation.Name, arguments, slots), arguments,
                       slots, types)
                ?? throw new InvalidOperationException("Unknown collection operation.");
        }
        var args = arguments.Select((argument, index) =>
            EmitIntrinsicArgument(argument, operation.Conversions[index]!)).ToList();
        return operation.Name switch
        {
            "toDecimalExact" => $"((global::Trulic.Runtime.Rational)({value})).ToDecimalExact()",
            "toIntegerExact" => $"((global::Trulic.Runtime.Rational)({value})).ToIntegerExact()",
            "mod" => $"{EmittedTypeNames.TrulicMath}.ModInteger({value}, {args[0]})",
            "rem" => $"{EmittedTypeNames.TrulicMath}.RemInteger({value}, {args[0]})",
            "startsWith" => $"{EmittedTypeNames.TrulicString}.StartsWith({value}, {args[0]})",
            "endsWith" => $"{EmittedTypeNames.TrulicString}.EndsWith({value}, {args[0]})",
            "slice" => $"{EmittedTypeNames.TrulicString}.Slice({value}, {args[0]}, {args[1]})",
            "Trim" => $"{EmittedTypeNames.TrulicString}.Trim({value})",
            "replace" => $"{EmittedTypeNames.TrulicString}.Replace({value}, {args[0]}, {args[1]})",
            "equalsIgnoringCase" => $"{EmittedTypeNames.TrulicString}.EqualsIgnoringCase({value}, {args[0]})",
            "join" => $"{EmittedTypeNames.TrulicString}.Join({EmitTexts(value, operation.ElementAliasHops)}, {args[0]})",
            "Head" or "FirstOrNone" => EmitOptionWrapped(value, "First", types.HostResultElement),
            "Last" => EmitOptionWrapped(value, "Last", types.HostResultElement),
            "Distinct" => $"{value}.Distinct()",
            "remove" => $"{value}.Remove({args[0]})",
            "Flatten" => EmitFlatten(value, operation.ElementAliasHops, types.ResultElement),
            _ => throw new InvalidOperationException("Unknown intrinsic operation."),
        };
    }

    /// <summary>
    /// The arguments of a member call. A list literal or <c>List.Repeat</c> at
    /// an argument whose type the receiver gives (<see cref="ElementArgumentSlot"/>)
    /// takes that type through the list owner, and any argument at a trait
    /// element lands there as at any trait slot, so an alias over a declaring
    /// shape unwraps to the shape (<c>xs.add(b)</c> with <c>b: Billed</c> and
    /// <c>xs: List&lt;Totalled&gt;</c>, #1200); every other argument emits as
    /// written.
    /// </summary>
    private static string EmitMemberArguments(
        AstNode receiver, string member, IReadOnlyList<AstNode> arguments, IntrinsicCallSlots slots = default) =>
        string.Join(", ", arguments.Select((argument, index) =>
            IsListBuilder(argument)
            && ElementArgumentSlot(receiver, member, index) is { } slot
            && EmitListAtSlot(argument, slot) is { } list
                ? list
                : GivesEveryElement(member, index) && EmitElementCallback(argument, slots.ResultSlot) is { } callback
                    ? callback
                    : TraitElementArgumentSlot(receiver, member, index) is { } trait
                        ? EmitCoerced(argument, trait)
                        : Emit(argument)));

    /// <summary>The argument slot of <see cref="ElementArgumentSlot"/> when it
    /// is a trait, else null.</summary>
    private static Analysis.BoundType? TraitElementArgumentSlot(AstNode receiver, string member, int index) =>
        _typeAnalysis is { } analysis
        && ElementArgumentSlot(receiver, member, index) is { } slot
        && Analysis.TraitConformance.TraitOf(slot, analysis) is not null
            ? slot
            : null;

    /// <summary>
    /// The callback that gives every element of the list a call fills, at the
    /// slot's element: a constant body is cast to the element
    /// (<see cref="EmitConstantCallback"/>); a body that takes its type from
    /// its slot (<see cref="Analysis.NumericNarrowingAnalyzer.IsTargetTypedBody"/>:
    /// a <c>Some</c>, a <c>None</c>, a list literal), or any body at a list or
    /// <c>Option</c> element, lands at that element, so
    /// <c>xss.map(xs =&gt; xs.map(x =&gt; 0))</c> at a <c>List&lt;List&lt;Decimal&gt;&gt;</c>
    /// gives the inner call its slot and <c>xs.map(x =&gt; None)</c> at a
    /// <c>List&lt;Option&lt;Integer&gt;&gt;</c> spells the <c>None</c> the host
    /// could not infer. The slot owner routes the same bodies to the same
    /// element. Null for any other callback, which emits as written.
    /// </summary>
    private static string? EmitElementCallback(AstNode argument, Analysis.BoundType? resultSlot)
    {
        if (EmitConstantCallback(argument, resultSlot) is { } constant)
            return constant;
        if (argument is LambdaExpr callback && LandedCallbackElement(callback, resultSlot) is { } element)
        {
            var body = callback.Body is ExprStatement { Expression: var inner } ? inner : callback.Body;
            var landed = EmitCoerced(body, element, typeUntypedNone: true);
            // A lambda gives its results no target type, so the results of a
            // branching body join only under a cast to the element: two
            // shapes of one trait, or `Integer` results at a `Decimal` element.
            if (Analysis.Binding.ResultFlow.Branches(body))
            {
                landed = $"({CommonEmitter.SpellBoundType(element, BoundTypeNamespace)})({landed})";
            }
            return $"({LambdaParameter(callback)}) => " + landed;
        }
        return null;
    }

    /// <summary>The element of <paramref name="resultSlot"/> that
    /// <see cref="EmitElementCallback"/> lands a non-constant callback's body
    /// at, or null when the callback emits as written.</summary>
    private static Analysis.BoundType? LandedCallbackElement(LambdaExpr callback, Analysis.BoundType? resultSlot) =>
        ListElementOf(resultSlot) is { } element
        && (Analysis.NumericNarrowingAnalyzer.IsTargetTypedBody(callback.Body)
            || ListElementOf(element) is not null
            || IsOptionElement(element))
            ? element
            : null;

    /// <summary>
    /// The types of an intrinsic call whose element callback lands a stored
    /// container of another type at the slot's element (§3.3.1): the call
    /// gives that element, not the one its callback's own body has, so the
    /// host sequence it builds holds what the callback now returns
    /// (<c>[1].map(i =&gt; o)</c> with <c>o: Option&lt;Integer&gt;</c> at a
    /// <c>List&lt;Option&lt;Decimal&gt;&gt;</c>). Every other call keeps
    /// <paramref name="types"/>.
    /// </summary>
    private static IntrinsicTypes LandedElementTypes(
        string member, IReadOnlyList<AstNode> arguments, IntrinsicCallSlots slots, IntrinsicTypes types) =>
        LandedStoredElement(member, arguments, slots.ResultSlot) is { } element
            ? types with { ResultElement = CommonEmitter.ResolveType(element) }
            : types;

    /// <summary>The element of <paramref name="resultSlot"/> at which the
    /// element callback of an intrinsic call lands a stored container of
    /// another type, or null. The call then builds the slot's list itself,
    /// so no conversion of its result follows (<see cref="EmitAliasedContainer"/>).</summary>
    private static Analysis.BoundType? LandedStoredElement(
        string member, IReadOnlyList<AstNode> arguments, Analysis.BoundType? resultSlot) =>
        _typeAnalysis is { } analysis
        && arguments.Count > 0
        && GivesEveryElement(member, arguments.Count - 1)
        && arguments[^1] is LambdaExpr callback
        && LandedCallbackElement(callback, resultSlot) is { } element
        && SourceTypeOf(callback.Body is ExprStatement { Expression: var body } ? body : callback.Body) is { } own
        && Analysis.Binding.ExpressionTypes.IsStoredContainer(own, analysis)
        && !Analysis.ModuleAnalysis.SameType(own, element)
            ? element
            : null;

    /// <summary>Whether a list's element is an <c>Option</c> through any alias.</summary>
    private static bool IsOptionElement(Analysis.BoundType element) =>
        _typeAnalysis is { } analysis
        && analysis.ResolveBaseType(element)?.Base.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" };

    /// <summary>Whether argument <paramref name="index"/> of <paramref name="member"/>
    /// is the callback that gives every element of the list the call returns,
    /// as the intrinsic contract states it (<c>LambdaList</c>): <c>map</c>.</summary>
    private static bool GivesEveryElement(string member, int index) =>
        Analysis.IntrinsicCallSignatures.CollectionOperation(member) is
            { ResultKind: Analysis.CollectionResultKind.LambdaList, ResultArgumentIndex: var callback }
        && callback == index;

    /// <summary>
    /// A <c>map</c> callback whose body is a constant, at the element of the
    /// list the call gives (#1075); null for any other argument. The host
    /// infers a lambda's result from its body, so <c>x =&gt; 1</c> is an
    /// <c>int</c> lambda and <c>x =&gt; "2026-01-01"</c> a <c>string</c> one,
    /// against the element every Trulic slot for the call declares. The body
    /// lands at the element (<see cref="EmitCoerced(AstNode, Analysis.BoundType, bool)"/>)
    /// and the cast names it, so each constant is spelled as the element
    /// spells it. The constants are the ones the slot owner target-types
    /// (<see cref="Analysis.NumericNarrowingAnalyzer.IsConstant"/>), so the
    /// lowering and the check cover the same callbacks. With no slot (an
    /// unannotated <c>let</c>, a receiver of another call) the callback is
    /// emitted as written and the host infers it, as before.
    /// </summary>
    private static string? EmitConstantCallback(AstNode argument, Analysis.BoundType? resultSlot)
    {
        if (argument is not LambdaExpr callback
            || !IsConstantShaped(callback.Body)
            || (ListElementOf(resultSlot) ?? BinderElementOf(callback.Body)) is not { } element)
        {
            return null;
        }
        var body = callback.Body is ExprStatement { Expression: var inner } ? inner : callback.Body;
        var width = CommonEmitter.SpellBoundType(element, BoundTypeNamespace);
        return $"({LambdaParameter(callback)}) => ({width})({EmitCoerced(body, element)})";
    }

    /// <summary>A lambda's parameter declared at the type the typed table
    /// records for it, <c>T name</c>, so C# checks it rather than infers it
    /// (#1241). Bare where the table has none, which the no-inference gate
    /// reports.</summary>
    private static string LambdaParameter(LambdaExpr lambda, string? name = null)
    {
        var spelled = name ?? CommonEmitter.EscapeCSharpIdentifier(lambda.Parameter);
        return LambdaParameterType(lambda) is { } type ? $"{type} {spelled}" : spelled;
    }

    private static string? LambdaParameterType(LambdaExpr lambda) =>
        _typeAnalysis is { } analysis
        && analysis.Typed.TryGetLambdaParameter(lambda, out var type)
        && type is not null
            ? CommonEmitter.ResolveType(type)
            : null;

    /// <summary>
    /// The element the binder gives a constant callback no slot reaches
    /// (#1075): an <c>Integer</c> where every result is a whole-number
    /// constant, because the host would infer an <c>int</c> lambda and the
    /// binding would be a <c>TrulicList&lt;int&gt;</c> against the binder's
    /// <c>List&lt;Integer&gt;</c> (CS0029 at the first slot it fills). Null
    /// for any other constant, whose host inference agrees with the binder: a
    /// string, a Boolean, a decimal literal spelled <c>m</c>.
    /// </summary>
    private static Analysis.BoundType? BinderElementOf(AstNode body) =>
        _typeAnalysis is { } analysis
        && Analysis.Binding.ResultFlow.Leaves(body)
            .All(leaf => Analysis.Binding.WholeNumberConstants.Fold(leaf) is not null)
            ? analysis.BuiltInType("Integer", body.Location)
            : null;

    /// <summary>The success value <paramref name="value"/> of the rejecting
    /// call <paramref name="call"/>, landed at <paramref name="slot"/> as any
    /// value of another type lands there: a stored container by the converter
    /// every stored landing takes, and a scalar by the conversion the typed
    /// table records (<see cref="LandingAt"/>), read through the value's
    /// aliases, widened, and linked into the slot's. Null where the host
    /// spells the two types alike, so the value passes as written.</summary>
    private static string? LandPropagated(string value, AstNode call, Analysis.BoundType? slot)
    {
        if (_typeAnalysis is not { } analysis || slot is null
            || SourceTypeOf(call) is not { } own
            || Analysis.ModuleAnalysis.SameType(own, slot)
            || string.Equals(CommonEmitter.SpellBoundType(own, BoundTypeNamespace),
                CommonEmitter.SpellBoundType(slot, BoundTypeNamespace), StringComparison.Ordinal))
        {
            return null;
        }
        if (Analysis.Binding.ExpressionTypes.IsStoredContainer(own, analysis))
            return ConvertContainerValue(value, own, slot, analysis, depth: 0);
        if (LandingAt(call, own, slot, analysis) is not { } conversion)
            return null;
        var read = conversion.SourceResolution.AliasPath[conversion.SourceUnwrapHops];
        var linkFrom = conversion.TargetResolution.AliasPath[conversion.TargetLandings.Count];
        var landed = UnwrapAlias(value, conversion.SourceUnwrapHops);
        if (!Analysis.ModuleAnalysis.SameType(read, linkFrom)
            && NumericPayloadConversion(landed, read, linkFrom) is { } widened)
            landed = widened;
        foreach (var landing in conversion.TargetLandings)
            landed = LandAt(landing, landed);
        return landed;
    }

    /// <summary>Whether <paramref name="value"/> is a container that does not
    /// already have <paramref name="slot"/>'s type: a value the typing pass
    /// gives another container type, or a list literal, a <c>Some</c> or a
    /// <c>List.Repeat</c> that builds another type (<see cref="BuildsAnotherType"/>).
    /// A builder at the slot's own type is no landing and emits as written.</summary>
    private static bool IsContainerOfAnotherType(AstNode value, Analysis.BoundType slot) =>
        _typeAnalysis is { } analysis
        && (value is SomeExpr or ListExpr || Analysis.Binding.ListBuilders.IsRepeat(value)
            ? BuildsAnotherType(value, slot, depth: 0)
            : analysis.Typed.TypeOf(value) is { } own
               && Analysis.Binding.ExpressionTypes.IsStoredContainer(own, analysis)
               && !Analysis.ModuleAnalysis.SameType(own, slot));

    /// <summary>Whether the builder <paramref name="value"/> (a list literal,
    /// a <c>Some</c> or a <c>List.Repeat</c>) holds an item that is not
    /// already <paramref name="slot"/>'s element: a literal, which takes its
    /// type where it lands, a builder that builds another type, or a value of
    /// another type. The builder's own type is read from its items, since the
    /// typing pass gives a builder the type of where it lands.</summary>
    private static bool BuildsAnotherType(AstNode value, Analysis.BoundType slot, int depth)
    {
        if (depth > 16 || _typeAnalysis is not { } analysis
            || analysis.ResolveBaseType(slot)?.Base is not { } resolved)
            return true;
        var element = ListElementOf(slot) ?? OptionPayloadOf(resolved);
        IReadOnlyList<AstNode> items = value switch
        {
            ListExpr list => list.Elements,
            SomeExpr some => [some.Value],
            CallExpr { Arguments: [var repeated, _] } => [repeated],
            _ => [],
        };
        return element is null || items.Any(item => item switch
        {
            LiteralExpr or UnaryExpr { Operand: LiteralExpr } => true,
            SomeExpr or ListExpr => BuildsAnotherType(item, element, depth + 1),
            _ when Analysis.Binding.ListBuilders.IsRepeat(item) => BuildsAnotherType(item, element, depth + 1),
            _ => SourceTypeOf(item) is not { } own || !Analysis.ModuleAnalysis.SameType(own, element),
        });
    }

    /// <summary>
    /// Whether <paramref name="value"/> holds a stored container, or a stored
    /// instance of a generic declaration, whose type is
    /// not that of the layer of <paramref name="slot"/> it fills: a result of
    /// the value itself, an element of a list literal at a list, or the
    /// payload of a <c>Some</c> at an option. Only such a value converts
    /// where it lands (§3.3.1); every other value at a pinned <c>let</c> or a
    /// <c>fold</c> accumulator emits as it did.
    /// </summary>
    private static bool HoldsStoredOfAnotherType(AstNode value, Analysis.BoundType slot, int depth = 0)
    {
        if (depth > 16 || _typeAnalysis is not { } analysis) return false;
        foreach (var leaf in Analysis.Binding.ResultFlow.Leaves(value))
        {
            var held = leaf switch
            {
                ListExpr list when ListElementOf(slot) is { } element =>
                    list.Elements.Any(item => HoldsStoredOfAnotherType(item, element, depth + 1)),
                SomeExpr some when analysis.ResolveBaseType(slot)?.Base is { } resolved
                    && OptionPayloadOf(resolved) is { } payload =>
                    HoldsStoredOfAnotherType(some.Value, payload, depth + 1),
                _ => SourceTypeOf(leaf) is { } own
                    && (Analysis.Binding.ExpressionTypes.IsStoredContainer(own, analysis) || InstancesOfOneDeclaration(own, slot, analysis))
                    && !Analysis.ModuleAnalysis.SameType(own, slot),
            };
            if (held) return true;
        }
        return false;
    }

    /// <summary>The element of a list slot, through any alias over the list,
    /// as bound; null where the slot is not a list.</summary>
    private static Analysis.BoundType? ListElementOf(Analysis.BoundType? slot) =>
        slot is not null
        && _typeAnalysis is { } analysis
        && analysis.ResolveBaseType(slot)?.Base is
            { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [{ } element] }
            ? element
            : null;

    /// <summary>A value whose every result leaf is a constant the slot owner
    /// target-types (<see cref="Analysis.NumericNarrowingAnalyzer.IsConstant"/>):
    /// the constant itself, or an <c>if</c>, <c>match</c> or <c>table</c> each
    /// of whose results is one (<see cref="Analysis.Binding.ResultFlow"/>).</summary>
    private static bool IsConstantShaped(AstNode node)
    {
        var leaves = Analysis.Binding.ResultFlow.Leaves(node).ToList();
        return leaves.Count > 0 && leaves.All(Analysis.NumericNarrowingAnalyzer.IsConstant);
    }

    /// <summary>
    /// The type of argument <paramref name="index"/> of <paramref name="member"/>
    /// on a list or map receiver, from the policy keyed by receiver kind and
    /// member: the element, key or value type of the receiver. Null where the
    /// binder does not type the receiver or the policy states no slot.
    /// </summary>
    private static Analysis.BoundType? ElementArgumentSlot(AstNode receiver, string member, int index)
    {
        if (_typeAnalysis is not { } analysis
            || SourceTypeOf(receiver) is not { } receiverType
            || analysis.ResolveBaseType(receiverType)?.Base is not
                { Identity: Analysis.BoundTypeIdentity.BuiltIn kind, TypeArguments: var typeArguments }
            || Analysis.IntrinsicCallSignatures.ArgumentsOf(kind.Name, member) is not { } slots
            || index >= slots.Count)
        {
            return null;
        }
        return Analysis.IntrinsicCallSignatures.ArgumentSlot(
            slots[index],
            kind.Name == "List" && typeArguments.Count == 1 ? typeArguments[0] : null,
            kind.Name == "Map" && typeArguments.Count == 2 ? typeArguments[0] : null,
            kind.Name == "Map" && typeArguments.Count == 2 ? typeArguments[1] : null,
            analysis,
            receiver.Location);
    }

    /// <summary>A <c>fold</c> whose seed takes the slot the fold fills
    /// (<see cref="EmitSeedAtListSlot"/>), as the analyzer's accumulator reads
    /// it (<see cref="Analysis.NumericNarrowingAnalyzer.SeedTakesTheSlot"/>).
    /// A fold over a stored seed accumulates at the seed's own type, and its
    /// result converts as a stored container does.</summary>
    private static bool IsFoldSeededAtItsSlot(AstNode node) =>
        node is CallExpr { Target: MemberAccessExpr member, Arguments: [var seed, _] }
        && Analysis.IntrinsicCallSignatures.CollectionOperation(member.MemberName) is
            { ResultKind: Analysis.CollectionResultKind.FoldSeed }
        && Analysis.NumericNarrowingAnalyzer.SeedTakesTheSlot(seed);

    /// <summary>
    /// The C# width of an untargeted fold's integer-literal seed: the
    /// accumulator the binder gives the call
    /// (<see cref="Analysis.Binding.ExpressionTypes.FoldAccumulator"/>), or
    /// null where it gives none. A targeted fold takes its slot's width in
    /// <see cref="EmitCoerced"/> instead (#1083).
    /// </summary>
    private static string? BoundFoldWidth(CallExpr call) =>
        call.Target is MemberAccessExpr or QualifiedIdentifierExpr
        && call.Arguments.Count == 2
        && IsIntegerLiteralShaped(call.Arguments[0])
        && SourceTypeOf(call)?.Identity is Analysis.BoundTypeIdentity.BuiltIn accumulator
            ? FoldWidth(accumulator.Name)
            : null;

    /// <summary>The C# width a fold accumulates at for a built-in numeric
    /// scalar, or null for any other type. The same set as the targeted width
    /// in <see cref="EmitCoerced"/>.</summary>
    private static string? FoldWidth(string typeName) =>
        typeName is "Integer" or "Decimal"
            ? CommonEmitter.MapType(typeName)
            : null;

    private static string EmitIntrinsicArgument(
        AstNode argument, Analysis.BoundTypeConversion conversion)
    {
        var value = EmitCoercedCore(
            argument, conversion.SourceResolution.Declared.Type, typeUntypedNone: false);
        value = UnwrapAlias(value, conversion.SourceUnwrapHops);
        foreach (var landing in conversion.TargetLandings)
            value = LandAt(landing, value);
        return value;
    }

    private static string? BoundTypeNamespace(string moduleName) =>
        _boundTypeNamespaces is { } namespaces
        && namespaces.TryGetValue(moduleName, out var resolved)
            ? resolved
            : null;

    /// <summary>
    /// The optional first or last element of a sequence. The LINQ calls are
    /// STATIC, so a user function named <c>Any</c>, <c>First</c> or
    /// <c>Last</c>, which is emitted as an extension method, cannot capture
    /// them (#1102).
    /// </summary>
    private static string EmitOptionWrapped(string receiver, string method, string? element)
    {
        var sequence = NextSeqTemp();
        if (element is null)
            return $"({receiver} is var {sequence} && global::System.Linq.Enumerable.Any({sequence}) "
                + $"? {EmittedTypeNames.Option}.Some(global::System.Linq.Enumerable.{method}({sequence})) : default)";
        return $"({receiver} is {EmittedFrameworkTypeNames.IEnumerable}<{element}> {sequence} && global::System.Linq.Enumerable.Any<{element}>({sequence}) "
            + $"? {EmittedTypeNames.Option}.Some<{element}>(global::System.Linq.Enumerable.{method}<{element}>({sequence})) : default)";
    }

    /// <summary>The parts a <c>join</c> concatenates: the list itself, or each
    /// element unwrapped to its <c>String</c> when the element is an alias.</summary>
    private static string EmitTexts(string receiver, int elementAliasHops)
    {
        if (elementAliasHops == 0) return receiver;
        var item = NextSeqTemp();
        return $"({receiver}).Select({item} => {UnwrapAlias(item, elementAliasHops)})";
    }

    private static string EmitFlatten(string receiver, int elementAliasHops, string? element)
    {
        var flatten = element is null ? "Flatten" : $"Flatten<{element}>";
        if (elementAliasHops == 0) return $"{EmittedTypeNames.TrulicList}.{flatten}({receiver})";
        var item = NextSeqTemp();
        var inners = $"{EmittedTypeNames.TrulicList}.From(({receiver}).Select({item} => {UnwrapAlias(item, elementAliasHops)}))";
        return $"{EmittedTypeNames.TrulicList}.{flatten}({inners})";
    }

    /// <summary>An alias value at a trait slot, unwrapped to the declared
    /// type its aliases resolve to, as the conversion the table records there
    /// reads it (<see cref="Analysis.Binding.Conversion.ToTrait"/>); null for
    /// any other value or slot.</summary>
    private static string? AliasValueAtTrait(AstNode value, Analysis.BoundType slot) =>
        _typeAnalysis is { } analysis
        && Analysis.TraitConformance.TraitOf(slot, analysis) is not null
        && SourceTypeOf(value) is { } source
        && analysis.ResolveBaseType(source) is { AliasHops: > 0 }
        && LandingAt(value, source, slot, analysis) is { SourceUnwrapHops: > 0 and var hops }
            ? UnwrapAlias(Emit(value), hops)
            : null;

    /// <summary>One conversion the emitter spelled where a value lands at a
    /// slot: the value, the slot, the conversion, and whether the typed table
    /// gave it (<see cref="LandingAt"/>).</summary>
    internal sealed record SpelledConversion(
        AstNode Node, Analysis.BoundType Source, Analysis.BoundType Target,
        Analysis.Binding.Conversion? Conversion, bool FromTable, Analysis.ModuleAnalysis Analysis)
    {
        /// <summary>The row rule's exemption: a row's expectation compares
        /// as written, so a value the typing pass checked at an alias is
        /// built at the alias's base (<see cref="MarkComparedAsWritten"/>).
        /// The gate accepts it only for that gap.</summary>
        public bool ComparesAsWritten { get; init; }
    }

    /// <summary>The conversions spelled while set, for a gate that compares
    /// them with the typed table; null otherwise.</summary>
    [System.ThreadStatic]
    internal static List<SpelledConversion>? SpelledConversions;

    /// <summary>
    /// How <paramref name="value"/>, of type <paramref name="source"/>,
    /// lands at <paramref name="target"/>: the conversion the typed table
    /// records where the typing pass checked the value at that slot
    /// (<see cref="Analysis.Binding.TypedModule.ConversionAt"/>, #1241 Design
    /// 4 and 5), else the lattice's answer for the two types, spelled as alias
    /// reads and links (<see cref="Analysis.Binding.ConversionLattice.Spelling"/>).
    /// </summary>
    private static Analysis.BoundTypeConversion? LandingAt(
        AstNode value, Analysis.BoundType source, Analysis.BoundType target, Analysis.ModuleAnalysis analysis)
    {
        var node = value is ExprStatement { Expression: var inner } ? inner : value;
        var recorded = analysis.Typed.ConversionChecked(node, source, target);
        var conversion = recorded ?? Analysis.Binding.ConversionLattice.Between(source, target, analysis);
        SpelledConversions?.Add(new SpelledConversion(node, source, target, conversion, recorded is not null, analysis));
        return Analysis.Binding.ConversionLattice.Spelling(conversion, source, target, analysis);
    }

    /// <summary>A value read for the links of a landing: through each alias
    /// the value holds that the conversion reads, and widened where the
    /// conversion widens before it links into the slot's aliases (an
    /// <c>Integer</c> constant at an alias over <c>Decimal</c> is spelled as
    /// a <c>decimal</c>). Gives the spelling and the type it stands at.</summary>
    private static (string Value, Analysis.BoundType At) ReadForLanding(
        AstNode value, Analysis.BoundTypeConversion conversion)
    {
        var read = conversion.SourceResolution.AliasPath[conversion.SourceUnwrapHops];
        var linkFrom = conversion.TargetResolution.AliasPath[conversion.TargetLandings.Count];
        var raw = EmitNumericAliasLiteral(value, conversion.SourceResolution) ?? Emit(value);
        raw = UnwrapAlias(raw, conversion.SourceUnwrapHops);
        if (!Analysis.ModuleAnalysis.SameType(read, linkFrom)
            && NumericPayloadConversion(raw, read, linkFrom) is { } widened)
            return (widened, linkFrom);
        return conversion.SourceUnwrapHops == 0 && !Analysis.ModuleAnalysis.SameType(read, linkFrom)
            ? (EmitCoercedCore(value, linkFrom.Type, typeUntypedNone: true), linkFrom)
            : (raw, read);
    }

    private static string? EmitNumericAliasLiteral(AstNode value, Analysis.ResolvedBoundType? target) =>
        target is { AliasHops: > 0 }
        && Analysis.Binding.ExpressionTypes.AsNumericLiteral(value) is not null
        && Analysis.Binding.ConversionLattice.IsNumeric(target.Base.Type.Name)
            ? LandUpThePath(EmitCoercedCore(value, target.Base.Type, typeUntypedNone: true), target)
            : null;

    private static string UnwrapAlias(string value, int hops)
    {
        for (var i = 0; i < hops; i++) value = $"({value}).Value";
        return value;
    }

    /// <summary>A call to a named function or a variant factory. The written
    /// arguments are emitted at the callee's slots where the callee is known;
    /// <paramref name="plainArgs"/> emits them as they stand, and runs only
    /// where nothing gives a slot, so no argument is emitted twice.</summary>
    private static string EmitDeclaredCall(CallExpr call, string target, Func<string> plainArgs)
    {
        // A `Collation` the row writes is the row's to dispose, as a leading
        // input's is (`ManifestEmitter.CoerceOwnedCapabilityValue`). An
        // application can sit in a lambda, so it owns the value for as long as
        // the call runs, each time it runs, rather than through a statement.
        if (OwnedCollation(call) is { } owned && !ReferenceEquals(_ownedArgument?.Node, owned))
        {
            var value = EmitCoerced(owned.Value, Analysis.Capabilities.DeclaredType(OwnedCapability));
            var name = $"__collationArg{_seqTempCounter++}";
            var outer = _ownedArgument;
            _ownedArgument = (owned, name);
            try
            {
                return $"{EmittedTypeNames.VerificationContext}.Disposing({value}, {name} => {EmitDeclaredCall(call, target, plainArgs)})";
            }
            finally
            {
                _ownedArgument = outer;
            }
        }

        // The explicit spelling of a type case, `Payment.Card(card)`, is the
        // wrapper's constructor over the value (#1241, D8).
        if (call.Arguments.Count == 1
            && _typeAnalysis is { } caseAnalysis
            && caseAnalysis.Typed.SymbolOf(call.Target) is Analysis.Binding.Symbol.Variant { Owner: var caseOwner, Name: var caseName }
            && caseAnalysis.ResolveBaseType(caseOwner)?.Base is { } caseUnion
            && caseAnalysis.VariantDomainOf(caseUnion, caseAnalysis.VariantInjectionScope())?.TypeCaseOf(caseName) is not null
            && caseAnalysis.CaseTypeOf(caseUnion, caseName, caseAnalysis.VariantInjectionScope()) is { } caseType)
        {
            var union = caseAnalysis.Typed.TypeOf(call) is { } typedUnion
                && caseAnalysis.ResolveBaseType(typedUnion)?.Base is { } instance
                && Analysis.ModuleAnalysis.SameType(instance, caseUnion)
                    ? instance
                    : caseUnion;
            return $"new {CommonEmitter.SpellBoundType(union, BoundTypeNamespace)}({EmitCoerced(call.Arguments[0], caseType)})";
        }
        string? args = null;
        var calleeName = call.Target switch
        {
            IdentifierExpr id => id.Name,
            QualifiedIdentifierExpr { Parts.Count: >= 1 } q => q.Parts[q.Parts.Count - 1],
            // The UFCS spelling of the same call. A contextual callee is NOT
            // lowered — it emits as an extension method — so `s.Read()`
            // reaches here as a member access and needs the identical threading.
            // Every intrinsic and collection form has already returned above, so
            // a member-access target that survives to this point is a call to a
            // named function.
            MemberAccessExpr member => member.MemberName,
            _ => null,
        };
        if (calleeName is not null)
        {
            if (IsVariantConstruction(call.Target)
                && ResolveVariantFactory(target, call) is { } factory)
            {
                args = VariantArguments(call, factory);
            }
            // Coerce each written argument to the callee's DECLARED parameter
            // type — the same EmitCoerced targeted path a verify row's inputs
            // and a construct's fields use, so an all-integer-literal list
            // against a List<Decimal> parameter pins the declared
            // element width instead of EmitList's untargeted long (CS1503).
            // Positively determined only: the callee must be in the visible
            // registry, the target must not be a variant construction (same
            // owner-resolved guard the capability threading uses — a factory
            // argument's type is the VARIANT's business, handled by its own
            // lowering), and an argument past the declared arity keeps the
            // untargeted emit. An unlowered UFCS spelling (`s.Read(x)`, a
            // member-access target) maps its written arguments one parameter
            // over — the receiver IS params[0].
            if (_calleeParams is not null
                && _calleeParams.TryGetValue(calleeName, out var declaredParams)
                && !IsVariantConstruction(call.Target))
            {
                var offset = call.Target is MemberAccessExpr ? 1 : 0;
                args = string.Join(", ", call.Arguments.Select((a, i) =>
                    i + offset < declaredParams.Count
                        ? EmitCoerced(a, declaredParams[i + offset].Type)
                        : EmitArgument(a)));
            }

            var capabilities = CapabilityArgumentsFor(call.Target, calleeName);
            if (capabilities.Count > 0)
            {
                var capArgs = string.Join(", ",
                    capabilities.Select(CommonEmitter.CapabilityReference));
                args ??= plainArgs();
                args = string.IsNullOrEmpty(args) ? capArgs : $"{args}, {capArgs}";
            }
        }

        return $"{EntryCallTarget(call, target, calleeName)}({args ?? plainArgs()})";
    }

    /// <summary>A call argument that no parameter types. A capability a
    /// subject application labels (<c>SubjectApplicationLowerer</c>) is the
    /// named argument of that capability's parameter: its value converted at
    /// the capability's type, as a row's labelled capability input is, or the
    /// value the run supplies where it is <c>None</c>, the capability left
    /// out.</summary>
    private static string EmitArgument(AstNode argument) =>
        argument is FieldAssignment { Path: [var label] } labelled
        && Analysis.Capabilities.Resolve(label) is { } capability
            ? $"{CommonEmitter.CapabilityReference(capability)}: "
              + (_ownedArgument is { } owned && ReferenceEquals(owned.Node, argument)
                  ? owned.Name
                  : labelled.Value is NoneExpr && ManifestEmitter.CapabilityContextAccess(capability) is { } supplied
                      ? supplied
                      : EmitCoerced(labelled.Value, Analysis.Capabilities.DeclaredType(capability)))
            : Emit(argument);

    /// <summary>The capability whose written value the row owns: a
    /// <c>Collation</c> owns the comparer it builds.</summary>
    private const string OwnedCapability = "Collation";

    /// <summary>The labelled <c>Collation</c> a subject application writes,
    /// or null where it writes none or leaves it to the run.</summary>
    private static FieldAssignment? OwnedCollation(CallExpr call) =>
        call.Arguments.OfType<FieldAssignment>().FirstOrDefault(argument =>
            argument is { Path: [var label], Value: not NoneExpr }
            && Analysis.Capabilities.Resolve(label) == OwnedCapability);

    /// <summary>The owned argument of the call being emitted, and the name its
    /// value is bound to (<see cref="EmitDeclaredCall"/>).</summary>
    [System.ThreadStatic]
    private static (FieldAssignment Node, string Name)? _ownedArgument;

    /// <summary>
    /// Emits <c>Aggregate</c> arguments and uncurries the trailing lambda.
    /// A fold emits a literal seed or step result at the accumulator's type,
    /// including when a destination alias wraps the completed fold.
    /// </summary>
    private static string EmitAggregateArgs(
        IReadOnlyList<AstNode> arguments, IntrinsicCallSlots slots, Analysis.BoundType? accumulator)
    {
        // Each argument is emitted exactly once: the seed's emitter is chosen
        // before anything is written, because every emission of a branchy
        // seed allocates branch ids the output must carry.
        var parts = new string[arguments.Count];
        // A `None` seed gives the host no accumulator type; the `Option` the
        // fold fills is that type, and each result of the step lands there as
        // a value at the slot does (#1213).
        var noneSeedSlot = arguments.Count == 2 && IsUntypedNoneFlow(arguments[0])
            && slots.ResultSlot is { } optionSlot
            && _typeAnalysis?.ResolveBaseType(optionSlot)?.Base is
                { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" } } option
                ? option
                : null;
        // A decimal literal emits as Rational without a Decimal slot.
        var decimalAccumulator = accumulator is { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Decimal" } }
            ? accumulator : null;
        var stepSlot = noneSeedSlot
            ?? (accumulator is not null && arguments.Count == 2
                && arguments[1] is LambdaExpr { Body: LambdaExpr step }
                && (HoldsStoredOfAnotherType(step.Body, accumulator)
                    || Analysis.Binding.ResultFlow.Leaves(step.Body).Any(result =>
                        (decimalAccumulator is not null && ExactLiteralText(result) is not null)
                        || IsContainerOfAnotherType(result, accumulator)))
                    ? accumulator
                    : null);
        var listSeedSlot = slots.ResultSlot ?? (ListElementOf(accumulator) is not null ? accumulator : null);
        for (var i = 0; i < arguments.Count; i++)
        {
            parts[i] = i == arguments.Count - 1 && arguments[i] is LambdaExpr lam
                ? EmitUncurriedBinaryLambda(lam, stepSlot)
                : i == 0 && noneSeedSlot is not null
                    ? TypedNone(arguments[0], CommonEmitter.SpellBoundType(noneSeedSlot, BoundTypeNamespace))
                : i == 0 && arguments.Count == 2 && listSeedSlot is not null
                   && EmitSeedAtListSlot(arguments[0], listSeedSlot) is { } seed
                    ? seed
                    : i == 0 && arguments.Count == 2 && decimalAccumulator is not null
                        && ExactLiteralText(arguments[0]) is not null
                        ? EmitCoerced(arguments[0], decimalAccumulator)
                        : Emit(arguments[i]);
        }
        if (slots.FoldSeedWidth is { } seedWidth && arguments.Count == 2 && IsIntegerLiteralShaped(arguments[0]))
            parts[0] = $"({seedWidth})({parts[0]})";
        return string.Join(", ", parts);
    }

    private static bool IsNoneSeededFold(CallExpr call) =>
        call is { Target: MemberAccessExpr member, Arguments: [var seed, _] }
        && Analysis.IntrinsicCallSignatures.CollectionOperation(member.MemberName) is
            { ResultKind: Analysis.CollectionResultKind.FoldSeed }
        && IsUntypedNoneFlow(seed);

    /// <summary>
    /// A list seed is the accumulator, and the accumulator is the value the
    /// fold gives its slot: the seed takes that slot through the list owner,
    /// as a list literal at a declared <c>List&lt;T&gt;</c> does (#784). An
    /// <c>if</c> or <c>match</c> seed routes each branch to the slot the same
    /// way, and a <c>table</c> seed takes the slot through the branch slot a
    /// <c>match</c> at an <c>Option</c> slot takes (EmitBranchesAtSlot). An
    /// intrinsic call seed, a <c>map</c> or a nested <c>fold</c>, takes a
    /// direct list slot as it does at a return, where a nested fold over a
    /// stored seed converts its result as a stored container does
    /// (<see cref="EmitAliasedContainer"/>). Null for any other seed.
    /// </summary>
    private static string? EmitSeedAtListSlot(AstNode seed, Analysis.BoundType slot) =>
        !Analysis.NumericNarrowingAnalyzer.SeedTakesTheSlot(seed)
            ? null
            : seed is TableExpr table
                ? EmitTableAtSlot(table, slot)
                : IsListBuilder(seed) || seed is IfExpr or MatchExpr
                    ? EmitListAtSlot(seed, slot)
                    : seed is CallExpr call && IntrinsicReceiverOf(call.Target) is not null
                      && _typeAnalysis?.ResolveBaseType(slot) is
                          { AliasHops: 0, Base.Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" } }
                        ? EmitAliasedContainer(call, slot) ?? EmitCall(call, new IntrinsicCallSlots(null, slot))
                        : null;

    private static string EmitUncurriedBinaryLambda(
        LambdaExpr lambda, Analysis.BoundType? bodySlot = null)
    {
        if (lambda.Body is not LambdaExpr inner)
            return Emit(lambda);
        var outerParam = CommonEmitter.EscapeCSharpIdentifier(lambda.Parameter);
        var innerParam = CommonEmitter.EscapeCSharpIdentifier(inner.Parameter);
        // When the curried lambda reuses the same name (`p => p => ...`) the
        // inner shadows the outer, so the body references only the inner.
        // Flattening to `(p, p) => ...` would be a C# error; rename the
        // (unused) outer to a synthesized name that the body cannot collide
        // with. The `_` discard case is included — `(_, _) => _` is parsed
        // as discards and the body's `_` would not resolve.
        if (outerParam == innerParam)
            outerParam = "@__trulic_unused";
        var body = bodySlot is null ? Emit(inner.Body) : EmitCoerced(inner.Body, bodySlot);
        // C# takes the parameters of one lambda all typed or all bare.
        return LambdaParameterType(lambda) is not null && LambdaParameterType(inner) is not null
            ? $"({LambdaParameter(lambda, outerParam)}, {LambdaParameter(inner, innerParam)}) => {body}"
            : $"({outerParam}, {innerParam}) => {body}";
    }

    /// <summary>
    /// The declared type name of a with-expression's base, when it is readable
    /// without full expression typing, else <c>null</c>.
    ///
    /// This exists so a `with` assignment can target-type its value the way a
    /// constructor's already does (#756). Without it a list literal in a `with`
    /// field emits a bare <c>TrulicList.Of(…)</c>: an empty literal cannot infer
    /// its element type (CS0411) and an element needing coercion infers the
    /// literal's own type (a date string lands <c>TrulicList&lt;string&gt;</c>,
    /// CS0029). A scalar date field has the same problem for the same reason.
    ///
    /// Deliberately partial. It reads the shapes that name their own type —
    /// <c>Type.Example with { … }</c>, which is what verify rows write, and a
    /// direct construction. Anything else (a parameter, a <c>let</c> binding, a
    /// field path, a call result) declines and keeps today's untargeted emit,
    /// because naming its type needs the binder this altitude does not have.
    /// Those bases only reach a list literal that already infers correctly from
    /// its own elements, so declining costs nothing that works today.
    /// </summary>
    private static string? WithBaseTypeName(AstNode baseExpr) => baseExpr switch
    {
        ConstructExpr ctor => ctor.Type.Name,
        // `Type.Example` — the owning type is the segment before the example.
        QualifiedIdentifierExpr q when q.Parts.Count >= 2 => q.Parts[^2],
        MemberAccessExpr { Object: IdentifierExpr id } => id.Name,
        _ => null,
    };

    /// <summary>
    /// A zero-argument intrinsic written without parentheses, lowered exactly
    /// as its call form is. The receiver is emitted ONCE: the intrinsic and
    /// the passthrough must name the same receiver, and emitting it twice lets
    /// the two drift apart.
    /// </summary>
    private static string EmitZeroArgumentIntrinsic(MemberAccessExpr ma)
    {
        if (IntrinsicOperationOf(ma) is { } operation)
            return EmitIntrinsicOperation(operation, ma, ma.Object, []);
        // A member with a signature whose receiver the binder cannot type
        // keeps the suffix lowering it had before the signature existed
        // (#1102).
        var target = $"{EmitReceiver(ma.Object)}.{ma.MemberName}";
        if (Analysis.IntrinsicCallSignatures.Named(ma.MemberName).Count > 0
            && !LoweredBeforeTheirSignature.Contains(ma.MemberName))
            return target;
        return TryEmitMemberIntrinsic(target, static () => "", [], default, IntrinsicTypesOf(ma, null, [])) ?? target;
    }

    /// <summary>
    /// The members that lowered through the suffix table before the policy
    /// gave them a signature (#1081). Over a receiver the binder cannot type
    /// they keep that lowering, so a
    /// program that compiled before still compiles (#1102). A member that had
    /// its signature first stays verbatim there, and the host refuses it.
    /// </summary>
    internal static readonly HashSet<string> LoweredBeforeTheirSignature =
        new(StringComparer.Ordinal) { "Head", "FirstOrNone" };

    private static string? TypedIntrinsicName(AstNode target)
    {
        var name = target switch
        {
            MemberAccessExpr member => member.MemberName,
            QualifiedIdentifierExpr { Parts.Count: >= 2 } qualified => qualified.Parts[^1],
            _ => null,
        };
        return name is not null && Analysis.IntrinsicCallSignatures.Named(name).Count > 0
            ? name
            : null;
    }

    /// <summary>
    /// A receiver, parenthesised unless it already lowers to something a C#
    /// `.member` can bind to. `.member` binds to a PRIMARY expression, so a
    /// receiver lowering to an operator expression — a `switch` from a `match`
    /// or a decision table, a `?:` from a conditional, `a + b`, `!x`, a
    /// lambda — produces source the host cannot even parse. Reached when the
    /// rewriter unwraps a constrained alias: `.Value` over an alias-typed
    /// payload.
    /// </summary>
    private static string EmitReceiver(AstNode receiver) =>
        ReceiverStaysBare(receiver) ? Emit(receiver) : $"({Emit(receiver)})";

    /// <summary>
    /// The receiver kinds that must NOT be wrapped, which is the closed half
    /// of the question — so it is the half written down. Parentheses never
    /// change what a member access means, so a node kind this does not name
    /// gets them and stays correct; the reverse list would have to be complete
    /// to be safe, and "a denylist of refused shapes can never be total"
    /// (AGENTS.md).
    /// <para>
    /// The name-like forms are why the set is closed rather than a matter of
    /// taste: a name is not an expression, so `(System.DateTime).Now` and
    /// `(Foreign.Kind).Value` do not compile. The rest lower to something a
    /// `.member` already binds to — `with` brings its own parentheses — and
    /// stay here so the emitted C# carries no redundant pair.
    /// </para>
    /// <para>
    /// Every kind is classified by
    /// <c>ReceiverParenthesisationTests.EveryExpressionKind_IsClassifiedAsAReceiver</c>,
    /// which takes its axis from the AST assembly, so a kind added to the
    /// language fails there rather than defaulting quietly.
    /// </para>
    /// </summary>
    internal static bool ReceiverStaysBare(AstNode receiver) => receiver is
        IdentifierExpr or QualifiedIdentifierExpr or MemberAccessExpr or CallExpr
        or IndexExpr or LiteralExpr or ConstructExpr or WithExpr or ListExpr
        or SomeExpr or NoneExpr or RoundedExpr;

    private static string EmitWith(WithExpr with)
    {
        var baseExpr = Emit(with.Base);
        var baseTypeName = WithBaseTypeName(with.Base);
        var baseType = SourceTypeOf(with.Base);
        var assignments = new List<string>();

        // Paths that share a first field rebuild it once (#1353): C# refuses
        // a second initializer of one member, and the record re-runs its
        // checks once, on the finished value.
        var paths = with.Assignments.Select(node => (Node: node, Path: PathOf(node))).ToList();
        foreach (var group in paths.GroupBy(entry => entry.Path.Segments[0].FieldName))
        {
            List<WithPath> named = [.. group.Select(entry => entry.Path)];
            if (named.Count > 1 && SharesAField(named, 0))
            {
                assignments.Add(EmitIndexedSegments(baseExpr, baseType, named, 0));
                continue;
            }
            foreach (var (node, path) in group)
                assignments.Add(EmitAssignment(node, path));
        }

        string EmitAssignment(AstNode node, WithPath path)
        {
            if (node is IndexedFieldAssignment)
                return EmitIndexedSegments(baseExpr, baseType, [path], 0);
            var a = (FieldAssignment)node;
            if (a.Path.Count == 1)
            {
                // A resolvable field type target-types the value; an
                // unresolvable one passes null, which EmitCoerced treats as
                // plain Emit — so this is additive, never a change in what
                // an already-compiling assignment emits.
                var fieldType = baseType is not null
                    ? _typeAnalysis?.MemberTypeOf(baseType, a.Path[0])?.Type
                    : baseTypeName is null ? null : LookupFieldType(baseTypeName, a.Path[0]);
                return $"{a.Path[0]} = {EmitCoerced(a.Value, fieldType)}";
            }
            // Deep path: Flags.Priority -> Flags = base.Flags with { Priority = value }
            var target = ResolvePathType(baseType, a.Path);
            return BuildDeepWith(baseExpr, baseType, a.Path, EmitCoerced(a.Value, target));
        }

        // #502: parenthesized so the with-expression survives as a binary
        // operand — C#'s `with` binds looser than `==`/`+`, so an
        // unparenthesized `q == p with { X = 1 }` parses as `(q == p) with ...`.
        // A C# `with` runs no check, so a checked record re-runs them (§3.6).
        return Rechecked($"({baseExpr} with {{ {string.Join(", ", assignments)} }})", baseType);
    }

    /// <summary>
    /// <paramref name="built"/>, a C# <c>with</c> over a value of
    /// <paramref name="type"/>, followed by the record's guard when the type
    /// is a shape or an entity with checks: C#'s copy runs no constructor, and
    /// Trulic's <c>with</c> re-runs every check (§3.6).
    /// </summary>
    internal static string Rechecked(string built, Analysis.BoundType? type, bool land = true)
    {
        if (type is null
            || _typeAnalysis?.DeclarationOf(type)?.Declaration is not (ShapeDecl { Checks.Count: > 0 } or EntityDecl { Checks.Count: > 0 }))
            return built;
        // Where the function's clause carries a rejection the checks name,
        // the `with` lands through `__Landed` (#751).
        var accepted = land ? AcceptedRecordPatterns(type) : [];
        if (accepted.Count == 0)
            return $"{built}.__Rechecked()";
        _landingEmitted = true;
        return $"{built}.__Landed(static (object __k) => __k is {string.Join(" or ", accepted)})";
    }

    private static TypeRef? ResolvePathType(
        Analysis.BoundType? root, IReadOnlyList<string> path)
    {
        var current = root;
        foreach (var segment in path)
        {
            current = current is null ? null : _typeAnalysis?.MemberTypeOf(current, segment);
            if (current is null) return null;
        }
        return current?.Type;
    }

    internal static TypeRef? ResolveFieldPathType(
        IReadOnlyList<FieldDecl> rootFields, IReadOnlyList<string> path)
    {
        if (path.Count == 0)
            return null;
        var first = rootFields.FirstOrDefault(field => field.Name == path[0]);
        if (first is null || path.Count == 1)
            return first?.Type;
        var current = _typeAnalysis?.BindType(first.Type);
        for (var i = 1; i < path.Count && current is not null; i++)
            current = _typeAnalysis?.MemberTypeOf(current, path[i]);
        return current?.Type;
    }

    /// <summary>
    /// One path of a <c>with</c>: its segments, and its value emitted at the
    /// slot the path ends at (null where the slot does not resolve).
    /// </summary>
    internal sealed record WithPath(IReadOnlyList<PathSegment> Segments, Func<Analysis.BoundType?, string> Value);

    private static WithPath PathOf(AstNode node) => node switch
    {
        IndexedFieldAssignment indexed => new(
            indexed.Segments, slot => slot is null ? Emit(indexed.Value) : EmitCoerced(indexed.Value, slot)),
        FieldAssignment a => PathOf(a, slot => EmitCoerced(a.Value, slot?.Type)),
        _ => throw new NotSupportedException($"Unsupported with-assignment node type: {node.GetType().Name}"),
    };

    internal static WithPath PathOf(FieldAssignment assignment, Func<Analysis.BoundType?, string> value) =>
        new([.. assignment.Path.Select(name => new PathSegment(name, null, assignment.Location))], value);

    /// <summary>
    /// Whether <paramref name="paths"/>, which name one field at
    /// <paramref name="offset"/>, rebuild it as one value: each indexes it,
    /// or each reaches past it. A field set whole beside a deeper path is a
    /// repeat analysis refuses (TRULIC2036), so it keeps one initializer per
    /// path.
    /// </summary>
    internal static bool SharesAField(IReadOnlyList<WithPath> paths, int offset) =>
        paths.All(path => path.Segments[offset].Index is not null)
        || paths.All(path => path.Segments[offset].Index is null && path.Segments.Count > offset + 1);

    /// <summary>
    /// The initializers of <paramref name="paths"/> at <paramref name="offset"/>
    /// over a record <paramref name="root"/>: one for each field they name.
    /// </summary>
    private static string EmitFields(
        string root, Analysis.BoundType? rootType, IReadOnlyList<WithPath> paths, int offset)
    {
        var fields = new List<string>();
        foreach (var group in paths.GroupBy(path => path.Segments[offset].FieldName))
        {
            List<WithPath> named = [.. group];
            if (SharesAField(named, offset))
                fields.Add(EmitIndexedSegments(root, rootType, named, offset));
            else
                fields.AddRange(named.Select(path => EmitIndexedSegments(root, rootType, [path], offset)));
        }
        return string.Join(", ", fields);
    }

    /// <summary>
    /// The items of one collection that <paramref name="paths"/> update, in
    /// the order of each item's last path, so that of two items equal at run
    /// time the one written last is kept: the paths under one index
    /// (<see cref="Analysis.FieldNameAnalyzer.SameIndex"/>) rebuild that item
    /// once. An item set whole beside a deeper path is a repeat analysis
    /// refuses, so it keeps its own update. A path that would set a field the
    /// item already sets keeps an item of its own: analysis read its index as
    /// written differently, and only a C#-only rewrite (an alias comparison
    /// read through <c>.Value</c>) made the two alike, so merging them would
    /// initialize one member twice (CS1912).
    /// </summary>
    private static List<List<WithPath>> ByItem(IReadOnlyList<WithPath> paths, int offset)
    {
        var items = new List<(List<WithPath> Paths, int Last)>();
        for (var at = 0; at < paths.Count; at++)
        {
            var path = paths[at];
            var item = path.Segments.Count == offset + 1 ? -1 : items.FindIndex(other =>
                other.Paths[0].Segments.Count > offset + 1
                && Analysis.FieldNameAnalyzer.SameIndex(other.Paths[0].Segments[offset].Index, path.Segments[offset].Index)
                && !other.Paths.Exists(set => Overlaps(set, path, offset + 1)));
            if (item < 0)
                items.Add(([path], at));
            else
                items[item] = (items[item].Paths.Append(path).ToList(), at);
        }
        return [.. items.OrderBy(item => item.Last).Select(item => item.Paths)];
    }

    /// <summary>Whether two paths set one field from <paramref name="offset"/>
    /// on: one path is the other or runs on under it. The comparison stops at
    /// the next index, whose own <see cref="ByItem"/> keeps two clashing items
    /// of that collection apart, so the item that holds it is still one.</summary>
    private static bool Overlaps(WithPath a, WithPath b, int offset)
    {
        for (var i = offset; i < a.Segments.Count && i < b.Segments.Count; i++)
        {
            if (a.Segments[i].FieldName != b.Segments[i].FieldName
                || a.Segments[i].Index is not null
                || b.Segments[i].Index is not null)
                return false;
        }
        return true;
    }

    private static string EmitIndexedSegments(
        string root,
        Analysis.BoundType? rootType,
        List<WithPath> paths,
        int offset) =>
        EmitIndexedSegmentsAt(
            root,
            rootType is null ? null : _typeAnalysis?.MemberTypeOf(rootType, paths[0].Segments[offset].FieldName),
            paths,
            offset);

    /// <summary>
    /// The initializer of the field <paramref name="paths"/> name at
    /// <paramref name="offset"/>, which <see cref="SharesAField"/> admits:
    /// one record rebuilt with every path under it, or one collection with
    /// each item it indexes updated in turn.
    /// </summary>
    private static string EmitIndexedSegmentsAt(
        string root,
        Analysis.BoundType? fieldType,
        IReadOnlyList<WithPath> paths,
        int offset)
    {
        var collectionName = paths[0].Segments[offset].FieldName;

        if (paths[0].Segments[offset].Index is not null)
        {
            var resolution = fieldType is null ? null : _typeAnalysis?.ResolveBaseType(fieldType);
            var items = ByItem(paths, offset);
            if (resolution?.Base is
                {
                    Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "List" },
                    TypeArguments.Count: 1,
                } list)
            {
                var receiver = UnwrapAlias(
                    $"{root}.{collectionName}", resolution.AliasHops);
                var updated = receiver;
                foreach (var item in items)
                {
                    var indexExpr = Emit(item[0].Segments[offset].Index!);
                    if (item[0].Segments.Count == offset + 1)
                    {
                        updated += $".SetItem({indexExpr}, {item[0].Value(list.TypeArguments[0])})";
                        continue;
                    }
                    // One item reads itself through UpdateItem. Two or more
                    // each read the item from the list the `with` starts
                    // from, as a map entry does: each is rebuilt and checked
                    // on its own, and two indexes equal at run time keep the
                    // later item.
                    var parameter = items.Count == 1
                        ? $"__{collectionName.ToLowerInvariant()}"
                        : $"{receiver}[{indexExpr}]";
                    var element = list.TypeArguments[0];
                    var elementResolution = _typeAnalysis?.ResolveBaseType(element);
                    var elementRoot = elementResolution is null
                        ? parameter
                        : UnwrapAlias(parameter, elementResolution.AliasHops);
                    var listInner = EmitFields(elementRoot, element, item, offset + 1);
                    // The item a nested path under an index rebuilds is a
                    // record C#'s `with` builds unchecked: it re-runs its
                    // checks and keeps the throw, as a nested path's does.
                    var replaced = Rechecked(
                        $"({elementRoot} with {{ {listInner} }})", elementResolution?.Base ?? element, land: false);
                    if (elementResolution is not null)
                        replaced = RewrapAlias(replaced, elementResolution);
                    updated += items.Count == 1
                        ? $".UpdateItem({indexExpr}, ({CommonEmitter.ResolveType(element)} {parameter}) => {replaced})"
                        : $".SetItem({indexExpr}, {replaced})";
                }
                return $"{collectionName} = {RewrapAlias(updated, resolution)}";
            }

            if (resolution?.Base is
                {
                    Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Map" },
                    TypeArguments.Count: 2,
                } map)
            {
                var receiver = UnwrapAlias(
                    $"{root}.{collectionName}", resolution.AliasHops);
                var updated = receiver;
                foreach (var item in items)
                {
                    var key = EmitCoerced(item[0].Segments[offset].Index!, map.TypeArguments[0]);
                    string mapReplacement;
                    if (item[0].Segments.Count == offset + 1)
                    {
                        mapReplacement = item[0].Value(map.TypeArguments[1]);
                    }
                    else
                    {
                        // The entry is read from the map the `with` starts
                        // from, as a list item is.
                        var element = map.TypeArguments[1];
                        var elementResolution = _typeAnalysis?.ResolveBaseType(element);
                        var elementRoot = $"{receiver}.Get({key}).Value";
                        if (elementResolution is not null)
                            elementRoot = UnwrapAlias(elementRoot, elementResolution.AliasHops);
                        var mapInner = EmitFields(elementRoot, element, item, offset + 1);
                        mapReplacement = Rechecked(
                            $"({elementRoot} with {{ {mapInner} }})", elementResolution?.Base ?? element, land: false);
                        if (elementResolution is not null)
                            mapReplacement = RewrapAlias(mapReplacement, elementResolution);
                    }
                    updated += $".Set({key}, {mapReplacement})";
                }
                return $"{collectionName} = {RewrapAlias(updated, resolution)}";
            }

            // Only a collection whose type the analysis does not resolve
            // reaches here, so there is no record type to re-check; a program
            // the analysis admits has one.
            var untyped = $"{root}.{collectionName}";
            foreach (var item in items)
            {
                var indexExpr = Emit(item[0].Segments[offset].Index!);
                if (item[0].Segments.Count == offset + 1)
                {
                    // Items[idx]: newItem — direct element replacement
                    untyped += $".SetItem({indexExpr}, {item[0].Value(null)})";
                    continue;
                }
                // Nested: Items[idx].Rest... — use UpdateItem with a lambda.
                var lambdaParam = $"__{collectionName.ToLowerInvariant()}";
                var inner = EmitFields(lambdaParam, null, item, offset + 1);
                untyped += $".UpdateItem({indexExpr}, {lambdaParam} => {lambdaParam} with {{ {inner} }})";
            }
            return $"{collectionName} = {untyped}";
        }

        // Non-indexed segment: plain field access
        if (paths[0].Segments.Count == offset + 1)
            return $"{collectionName} = {paths[0].Value(fieldType)}";

        var fieldResolution = fieldType is null ? null : _typeAnalysis?.ResolveBaseType(fieldType);
        var fieldRoot = fieldResolution is null
            ? $"{root}.{collectionName}"
            : UnwrapAlias($"{root}.{collectionName}", fieldResolution.AliasHops);
        var remaining = EmitFields(fieldRoot, fieldType, paths, offset + 1);
        var replacement = Rechecked(
            $"({fieldRoot} with {{ {remaining} }})", fieldResolution?.Base ?? fieldType, land: false);
        if (fieldResolution is not null)
            replacement = RewrapAlias(replacement, fieldResolution);
        return $"{collectionName} = {replacement}";
    }

    /// <summary>
    /// The initializer an arrow's or a fact's <c>with</c> writes for the
    /// <paramref name="paths"/> under one field of <paramref name="rootFields"/>,
    /// which <see cref="SharesAField"/> admits (#1353).
    /// </summary>
    internal static string EmitSharedField(
        string root, IReadOnlyList<FieldDecl> rootFields, IReadOnlyList<WithPath> paths)
    {
        var declared = rootFields.FirstOrDefault(field => field.Name == paths[0].Segments[0].FieldName)?.Type;
        return EmitIndexedSegmentsAt(
            root, declared is null ? null : _typeAnalysis?.BindType(declared), paths, 0);
    }

    /// <summary>
    /// A value built at the base of <paramref name="resolution"/> (a list
    /// literal, a <c>Some</c>, a <c>None</c>, a literal of the base) landed up
    /// the alias path, innermost first (#751): each alias with a check is a
    /// landing (<see cref="LandAt"/>), which rejects through the enclosing
    /// function's clause where it carries the check's rejection, and is the
    /// plain conversion elsewhere. Analysis reads the same value as a landing
    /// (<see cref="Analysis.LandingSites.LiteralTypedAsAlias"/>).
    /// </summary>
    private static string LandUpThePath(string value, Analysis.ResolvedBoundType resolution)
    {
        for (var i = resolution.AliasPath.Count - 2; i >= 0; i--)
            value = LandAt(resolution.AliasPath[i], value);
        return value;
    }

    private static string RewrapAlias(string value, Analysis.ResolvedBoundType resolution)
    {
        for (var i = resolution.AliasPath.Count - 2; i >= 0; i--)
            value = $"({CommonEmitter.SpellBoundType(resolution.AliasPath[i], BoundTypeNamespace)})({value})";
        return value;
    }

    internal static string BuildDeepWith(string root, IReadOnlyList<string> path, string value)
    {
        if (path.Count == 2)
            return $"{path[0]} = {root}.{path[0]} with {{ {path[1]} = {value} }}";

        // For deeper paths, recurse
        var inner = BuildDeepWith($"{root}.{path[0]}", path.Skip(1).ToList(), value);
        return $"{path[0]} = {root}.{path[0]} with {{ {inner} }}";
    }

    internal static string BuildDeepWith(
        string root,
        IReadOnlyList<FieldDecl> rootFields,
        IReadOnlyList<string> path,
        string value)
    {
        if (path.Count < 2)
            return BuildDeepWith(root, path, value);
        var fieldType = rootFields.FirstOrDefault(field => field.Name == path[0])?.Type;
        var bound = fieldType is null ? null : _typeAnalysis?.BindType(fieldType);
        return bound is null
            ? BuildDeepWith(root, path, value)
            : BuildDeepWithField(root, bound, path, value);
    }

    private static string BuildDeepWith(
        string root,
        Analysis.BoundType? rootType,
        IReadOnlyList<string> path,
        string value)
    {
        if (rootType is null || path.Count < 2)
            return BuildDeepWith(root, path, value);

        var fieldType = _typeAnalysis?.MemberTypeOf(rootType, path[0]);
        if (fieldType is null)
            return BuildDeepWith(root, path, value);

        return BuildDeepWithField(root, fieldType, path, value);
    }

    private static string BuildDeepWithField(
        string root,
        Analysis.BoundType fieldType,
        IReadOnlyList<string> path,
        string value)
    {
        var resolution = _typeAnalysis?.ResolveBaseType(fieldType);
        if (resolution is null)
            return BuildDeepWith(root, path, value);

        var fieldRoot = UnwrapAlias($"{root}.{path[0]}", resolution.AliasHops);
        var inner = path.Count == 2
            ? $"{path[1]} = {value}"
            : BuildDeepWith(fieldRoot, fieldType, path.Skip(1).ToList(), value);
        // A record a nested path rebuilds is no landing of the body: it
        // keeps its throw.
        var replacement = Rechecked($"({fieldRoot} with {{ {inner} }})", resolution.Base, land: false);
        return $"{path[0]} = {RewrapAlias(replacement, resolution)}";
    }

    /// <summary>
    /// Emits a <c>match</c> used in statement position as ordered independent
    /// pattern tests over one staged subject. A selected non-exiting arm marks
    /// the match complete so no later guard or body runs.
    /// </summary>
    private static string EmitMatchStatement(MatchExpr match, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions, ref int tempCounter)
    {
        // #42 branch instrumentation: one branch ID per match, outcome =
        // arm index. Allocated up-front so any nested branches in the
        // subject or arm bodies get larger IDs.
        var matchBranchId = _emitBranchTracking ? NextBranchId() : 0;
        var liveArms = LiveArms(match);
        if (_emitBranchTracking) RecordMatchSite(matchBranchId, match, liveArms);
        var subject = EmitMatchSubject(match);
        var subjectName = NextMatchTemp("subject");
        var matchedName = NextMatchTemp("matched");
        var sb = new StringBuilder();
        sb.AppendLine($"{indent}{MatchSubjectType(match)} {subjectName} = {subject};");
        sb.AppendLine($"{indent}bool {matchedName} = false;");
        foreach (var (arm, armIndex) in liveArms)
        {
            var (pattern, when) = EmitArm(
                () => EmitArmPattern(match, arm.Pattern), arm.Guard);
            var test = IndependentArmTest(match, arm.Pattern, subjectName, pattern, when);
            sb.AppendLine($"{indent}{{");
            sb.AppendLine($"{indent}    if (!{matchedName} && ({test}))");
            sb.AppendLine($"{indent}    {{");
            var bodyIndent = indent + "        ";
            sb.AppendLine($"{bodyIndent}{matchedName} = true;");
            // Record this arm being taken BEFORE the arm body runs. If the
            // body returns / rejects, the recording still happens because
            // it's emitted first. A guard has already recorded its own
            // outcome path (#403) by the time the arm is selected, so the
            // fingerprint carries both.
            sb.Append(RecordBranchCall(matchBranchId, armIndex, bodyIndent));
            EmitArmBody(sb, arm.Body, bodyIndent,
                resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter);
            sb.AppendLine($"{indent}    }}");
            sb.AppendLine($"{indent}}}");
        }
        if (AlwaysExits(match))
            sb.AppendLine($"{indent}throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
        else
        {
            sb.AppendLine($"{indent}if (!{matchedName})");
            sb.AppendLine($"{indent}    throw new {EmittedFrameworkTypeNames.InvalidOperationException}(\"Non-exhaustive match\");");
        }
        return sb.ToString();
    }

    private static string EmitMatchReturn(
        MatchExpr match, string indent, string? resultReturnType, string? resultErrorType)
    {
        var matchBranchId = _emitBranchTracking ? NextBranchId() : 0;
        var liveArms = LiveArms(match);
        if (_emitBranchTracking) RecordMatchSite(matchBranchId, match, liveArms);
        var subjectName = NextMatchTemp("subject");
        var subject = new OrderedSubject(MatchSubjectType(match), subjectName, EmitMatchSubject(match));
        return EmitOrderedReturn(
            [subject], MatchArms(match, liveArms, subjectName), indent, matchBranchId, resultReturnType, resultErrorType);
    }

    private static string EmitMatchAssignment(
        MatchExpr match, string target, string indent, Func<AstNode, string> emitArm)
    {
        var matchBranchId = _emitBranchTracking ? NextBranchId() : 0;
        var liveArms = LiveArms(match);
        if (_emitBranchTracking) RecordMatchSite(matchBranchId, match, liveArms);
        var subjectName = NextMatchTemp("subject");
        var matchedName = NextMatchTemp("matched");
        var subject = new OrderedSubject(MatchSubjectType(match), subjectName, EmitMatchSubject(match));
        return EmitOrderedAssignment(
            [subject], MatchArms(match, liveArms, subjectName), target, matchedName, indent, matchBranchId, emitArm);
    }

    /// <summary>
    /// Emits a match-arm body inside a <c>switch</c> case. Returns whether the
    /// body always exits (returns/rejects).
    /// </summary>
    private static bool EmitArmBody(StringBuilder sb, AstNode body, string indent,
        string? resultReturnType, string? resultErrorType,
        IReadOnlyDictionary<string, string>? rejectingFunctions, ref int tempCounter)
    {
        if (body is Block block)
        {
            sb.Append(EmitBlock(block, indent, resultReturnType, resultErrorType, rejectingFunctions));
            return AlwaysExits(block);
        }

        sb.Append(EmitStatement(body, indent, resultReturnType, resultErrorType, rejectingFunctions, ref tempCounter));
        return AlwaysExits(body);
    }

    /// <summary>
    /// Whether the emitted code for <paramref name="body"/> returns or rejects
    /// on every path (<see cref="FallOff"/>). The statement-match lowering uses
    /// it to give host flow analysis an unconditional terminal throw when every
    /// live arm exits.
    /// </summary>
    private static bool AlwaysExits(AstNode body) => FallOff(body, _typeAnalysis) is null;

    /// <summary>
    /// Where control reaches the end of <paramref name="body"/> without a
    /// <c>return</c> or <c>reject</c>, or null when every path exits. A block
    /// exits at its first statement that exits, and the code after it is dead.
    /// An <c>if</c> exits when both its branches exit; a <c>match</c> in
    /// statement position, an arm's bare nested <c>match</c> among them, exits
    /// when every live arm exits, because the lowering
    /// (<c>EmitMatchStatement</c>, which takes every such match) closes it
    /// with a <c>throw</c> for the values no arm takes. Only a block's
    /// trailing <c>match</c> asks whether it is statement-shaped, because a
    /// value-shaped one is the block's value. This lowering and
    /// <c>TRULIC2185</c> read this one rule, so analysis refuses exactly the
    /// bodies the host would refuse with CS0161. The live arms are the typed
    /// ones when <paramref name="analysis"/> is given, as <see cref="LiveArms"/>
    /// reads them. A reader outside emission that holds the written tree passes
    /// <paramref name="keptArms"/>, the arms the emitter kept, which only the
    /// rewritten tree or the emitted branch site tells; where it answers null
    /// the arms are read as without it. With <paramref name="literalConditions"/>,
    /// an <c>if</c> whose condition is a <c>true</c> or <c>false</c> literal
    /// is read by the side it takes; emission and <c>TRULIC2185</c> keep both
    /// sides, as the host does.
    /// </summary>
    internal static AstNode? FallOff(
        AstNode body, Analysis.ModuleAnalysis? analysis,
        Func<MatchExpr, IReadOnlyList<(MatchArm Arm, int Index)>?>? keptArms = null,
        bool literalConditions = false) => body switch
    {
        ReturnStatement or RejectStatement => null,
        Block block => BlockFallOff(block, analysis, keptArms, literalConditions),
        IfStatement { Condition: LiteralExpr { Kind: LiteralKind.Boolean } literal } taken when literalConditions =>
            literal.RawValue is "true"
                ? FallOff(taken.ThenBlock, analysis, keptArms, literalConditions)
                : taken.ElseBlock is { } elseBlock ? FallOff(elseBlock, analysis, keptArms, literalConditions) : body,
        IfStatement { ElseBlock: { } elseBlock } closed =>
            FallOff(closed.ThenBlock, analysis, keptArms, literalConditions) ?? FallOff(elseBlock, analysis, keptArms, literalConditions),
        ExprStatement { Expression: MatchExpr match } => MatchFallOff(match, analysis, keptArms, literalConditions),
        MatchExpr match => MatchFallOff(match, analysis, keptArms, literalConditions),
        _ => body,
    };

    /// <summary>A block exits when one of its statements exits; otherwise it
    /// falls off where its last statement does, or at itself when empty. Each
    /// statement is read once, so nested open branches stay linear.</summary>
    private static AstNode? BlockFallOff(
        Block block, Analysis.ModuleAnalysis? analysis, Func<MatchExpr, IReadOnlyList<(MatchArm Arm, int Index)>?>? keptArms,
        bool literalConditions)
    {
        AstNode? open = block;
        foreach (var statement in block.Statements)
            if ((open = FallOff(statement, analysis, keptArms, literalConditions)) is null)
                return null;
        return block.TrailingExpr switch
        {
            MatchExpr trailing when BlockReturnSemantics.IsStatementShaped(trailing) => FallOff(trailing, analysis, keptArms, literalConditions),
            not null => null,
            _ => open,
        };
    }

    private static AstNode? MatchFallOff(
        MatchExpr match, Analysis.ModuleAnalysis? analysis, Func<MatchExpr, IReadOnlyList<(MatchArm Arm, int Index)>?>? keptArms,
        bool literalConditions) =>
        (keptArms?.Invoke(match)
            ?? (analysis is null ? Analysis.MatchArmSubsumption.LiveArms(match) : Analysis.MatchArmSubsumption.LiveArms(match, analysis)))
            .Select(live => FallOff(live.Arm.Body, analysis, keptArms, literalConditions))
            .FirstOrDefault(point => point is not null);

    /// <summary>
    /// The <c>Option</c> slot the <c>if</c> or <c>match</c> being emitted
    /// fills, set by <see cref="EmitCoerced(AstNode, TypeRef?, bool)"/> for
    /// that one node (#1147). Each branch value then lands at the slot, as the
    /// value would without the branch; the condition and the subject do not.
    /// </summary>
    [System.ThreadStatic]
    private static Analysis.BoundType? _branchSlot;

    /// <summary>Takes the pending branch slot, so no nested node reads it.</summary>
    private static Analysis.BoundType? TakeBranchSlot()
    {
        var slot = _branchSlot;
        _branchSlot = null;
        return slot;
    }

    /// <summary>
    /// The type a branch no slot types joins at (#1216), where the host reads
    /// none from its results alone: results that are an alias and the
    /// declaration it names, at any depth of <c>Option</c> and <c>List</c>
    /// (CS0172, CS0173), join at the declaration
    /// (<see cref="Analysis.Binding.ExpressionTypes.BranchJoin"/>), and an
    /// empty list literal or a <c>None</c> beside typed results joins at
    /// their type (CS0411), and shapes beside a trait result they declare
    /// join at the trait, over the whole set of results
    /// (<see cref="Analysis.Binding.ExpressionTypes.CommonType"/>). Each
    /// result then lands there, a stored container through its elements.
    /// Null when a slot types the branch, when another result does not type,
    /// when the typed results share one type and nothing else needs the
    /// slot, or when they have no common type.
    /// </summary>
    private static Analysis.BoundType? UntargetedJoinOf(AstNode branching)
    {
        // Only a branch joins its results; the analysis reads the same
        // answer, so a join it accepts is one every result lands at here
        // (#1216).
        if (_typeAnalysis is not { } analysis || branching is not (IfExpr or MatchExpr or TableExpr))
            return null;
        // The table types the branch at its slot, or at the join of its
        // results (#1241); a result of another type lands there.
        var recorded = SourceTypeOf(branching);
        if (recorded?.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: "ValidationError" })
            return null;
        if (recorded is not null
            && Analysis.Binding.ResultFlow.Leaves(branching).Any(result =>
                result is not (ReturnStatement or RejectStatement)
                && (SourceTypeOf(result) is not { } own
                    || !Analysis.ModuleAnalysis.SameType(own, recorded))))
            return recorded;
        // Else the join the typing pass judged the results at.
        return analysis.Typed.JoinAt(branching) is { Agrees: true, Unknown: false } join ? join.Type : null;
    }

    /// <summary>A branch value, at the branch slot when there is one.</summary>
    private static string EmitBranchValue(AstNode body, Analysis.BoundType? slot)
    {
        if (slot is null)
            return Emit(body);
        var value = body is ExprStatement { Expression: var inner } ? inner : body;
        var emitted = EmitThroughAliases(value, slot) ?? EmitCoerced(value, slot);
        // A nested branch of shapes at a trait slot has no host type of its
        // own, so the branch recorder could not infer one; the cast gives it
        // the trait (#1216).
        if (_typeAnalysis is { } traitAnalysis
            && Analysis.Binding.ResultFlow.Branches(value)
            && Analysis.TraitConformance.TraitOf(slot, traitAnalysis) is not null)
        {
            emitted = $"(({CommonEmitter.SpellBoundType(slot, BoundTypeNamespace)})({emitted}))";
        }
        return emitted;
    }

    /// <summary>
    /// A branching value (<see cref="Analysis.Binding.ResultFlow.Branches"/>:
    /// an <c>if</c>, <c>match</c> or <c>table</c>) whose type is not the
    /// slot's: each result takes the slot, so a branch of another payload
    /// number converts, and a <c>None</c> branch takes the slot's type
    /// (#888). Null for any other value, and for one the binder
    /// already types as the slot.
    /// </summary>
    private static string? EmitBranchesAtSlot(AstNode value, Analysis.BoundType target)
    {
        if (!Analysis.Binding.ResultFlow.Branches(value)
            || SourceTypeOf(value) is { } source && Analysis.ModuleAnalysis.SameType(source, target)
               && !BytesListResult(value, target))
        {
            return null;
        }
        return EmitResultsAtSlot(value, target);
    }

    /// <summary>Whether a result of a branching value is a list literal at a
    /// <c>Bytes</c> slot: the literal lowers to a list on its own, so each
    /// result is spelled at the slot to become the byte string.</summary>
    private static bool BytesListResult(AstNode value, Analysis.BoundType target) =>
        _typeAnalysis?.ResolveBaseType(target)?.Base.Identity
            is Analysis.BoundTypeIdentity.BuiltIn { Name: "Bytes" }
        && Analysis.Binding.ResultFlow.Leaves(value).Any(leaf =>
            leaf is ListExpr);

    /// <summary>The value's <c>if</c>, <c>match</c> or <c>table</c> lowering
    /// with every result coerced at <paramref name="slot"/> (EmitBranchValue).</summary>
    private static string EmitResultsAtSlot(AstNode value, Analysis.BoundType slot)
    {
        _branchSlot = slot;
        try
        {
            return Emit(value);
        }
        finally
        {
            _branchSlot = null;
        }
    }

    /// <summary>
    /// Lowers an if-expression to a C# conditional. Under branch tracking it
    /// is a decision point like any other (#42): one branch ID, outcome
    /// 1 = then, 0 = else — matching the if-statement convention — with each
    /// side's value wrapped in recording. Without this, a row exercising only
    /// one side would be indistinguishable in the trace fingerprint and the
    /// untaken side would be invisible to source coverage.
    /// </summary>
    private static string EmitIfExpr(IfExpr ife, Func<AstNode, string>? emitBranch = null)
    {
        var slot = TakeBranchSlot() ?? (emitBranch is null ? UntargetedJoinOf(ife) : null);
        if (emitBranch is null && slot is not null)
            emitBranch = branch => EmitBranchValue(branch, slot);
        emitBranch ??= Emit;
        if (!_emitBranchTracking)
            return $"({Emit(ife.Condition)} ? {emitBranch(ife.ThenBranch)} : {emitBranch(ife.ElseBranch)})";

        // Allocated before emitting children so nested decisions get larger
        // IDs, same as the if-statement and match lowerings.
        var branchId = NextBranchId();
        BranchTableCollector.Record(new EmittedBranchSite(branchId, BranchSiteKind.If, ife.Location,
        [
            new BranchOutcome(1, ife.ThenBranch.Location, ife.ThenBranch.End),
            new BranchOutcome(0, ife.ElseBranch.Location, ife.ElseBranch.End),
        ]));
        var condition = EmitCondition(ife.Condition);
        var thenValue = EmitRecordedOutcome(branchId, 1, ife.ThenBranch, emitBranch);
        var elseValue = EmitRecordedOutcome(branchId, 0, ife.ElseBranch, emitBranch);
        return $"({condition} ? {thenValue} : {elseValue})";
    }

    private static string EmitMatch(MatchExpr match, Func<AstNode, string>? emitArm = null,
        string? orderedResultType = null)
    {
        var slot = TakeBranchSlot() ?? (emitArm is null ? UntargetedJoinOf(match) : null);
        if (emitArm is null && slot is not null)
            emitArm = body => EmitBranchValue(body, slot);
        // #42 branch instrumentation: one branch ID per match, outcome =
        // arm index. Allocated before subject emission so nested
        // branching inside the subject gets larger IDs in walker order.
        var matchBranchId = _emitBranchTracking ? NextBranchId() : 0;
        var liveArms = LiveArms(match);
        if (_emitBranchTracking) RecordMatchSite(matchBranchId, match, liveArms);
        var subject = EmitMatchSubject(match);
        if (CanEmitDirectBooleanSwitch(match, liveArms))
            return EmitDirectBooleanMatch(
                match, liveArms, subject, matchBranchId, emitArm);

        var subjectName = NextMatchTemp("subject");
        var resultType = orderedResultType ?? (slot is { } target
            ? CommonEmitter.SpellBoundType(MatchLocalResultType(target), BoundTypeNamespace)
            : BranchResultType(match, [.. liveArms.Select(live => live.Arm.Body)]));
        return EmitOrderedValue(
            [new OrderedSubject(MatchSubjectType(match), subjectName, subject)],
            MatchArms(match, liveArms, subjectName), resultType, matchBranchId, emitArm);
    }

    /// <summary>The C# type a <c>match</c> or <c>table</c> lowered as an
    /// expression returns: the join the typing pass judged its results at,
    /// else the common type of its live results, else its own type.</summary>
    private static string BranchResultType(AstNode branching, IReadOnlyList<AstNode> bodies)
    {
        if (_typeAnalysis is not { } analysis)
            return EmittedTypeOf(branching);
        var contextual = analysis.Typed.TypeOf(branching);
        if (contextual?.Identity is Analysis.BoundTypeIdentity.BuiltIn { Name: "ValidationError" })
            return EmittedTypeOf(branching);
        if (analysis.Typed.JoinAt(branching) is { Agrees: true, Unknown: false, Type: { } joined })
            return CommonEmitter.SpellBoundType(MatchLocalResultType(joined), BoundTypeNamespace);
        var armTypes = bodies
            .Select(body => body is ExprStatement { Expression: var expression } ? expression : body)
            .Select(analysis.Typed.TypeOf)
            .OfType<Analysis.BoundType>()
            .ToList();
        return armTypes.Count == bodies.Count
               && Analysis.Binding.ExpressionTypes.CommonType(armTypes, analysis) is { } common
            ? CommonEmitter.SpellBoundType(MatchLocalResultType(common), BoundTypeNamespace)
            : contextual is { } typed
                ? CommonEmitter.SpellBoundType(MatchLocalResultType(typed), BoundTypeNamespace)
                : EmittedTypeOf(branching);
    }

    private static Analysis.BoundType MatchLocalResultType(Analysis.BoundType type) =>
        type is
        {
            Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Result" },
            TypeArguments: [var success, _],
        }
            ? success
            : type;

    private static string MatchSubjectType(MatchExpr match)
    {
        if (Analysis.RejectionSites.HandlingOf(match) is { } handling)
        {
            var success = CommonEmitter.ResolveType(handling.Success);
            var errors = handling.Owners is null
                         && _typeAnalysis?.ErrorDomainOf(handling) is { IsAliasRejection: true } domain
                ? GroupTypeName(domain)
                : QualifyHandlingError(handling);
            return $"{EmittedTypeNames.Result}<{success}, {errors}>";
        }
        if (match.EmissionSubjectType is Analysis.BoundType emitted)
            return CommonEmitter.SpellBoundType(emitted, BoundTypeNamespace);
        if (SourceTypeOf(match.Subject) is { } subject)
            return CommonEmitter.ResolveType(subject);
        return (_typeAnalysis?.Typed.TypeOf(match.Subject) ?? PatternSubjectTypeOf(match.Subject)) is { } bound
            ? CommonEmitter.ResolveType(bound)
            : UntypedFragment;
    }

    private static string QualifyHandlingError(RejectionHandling handling)
    {
        if (handling.ErrorsModule is not { } module || BoundTypeNamespace(module) is not { } ns)
            return CommonEmitter.ResolveType(handling.Errors);
        return ns.Length == 0
            ? $"global::{handling.Errors.Name}"
            : $"global::{ns}.{handling.Errors.Name}";
    }

    private static string EmitDirectBooleanMatch(
        MatchExpr match,
        IReadOnlyList<(MatchArm Arm, int Index)> liveArms,
        string subject,
        int matchBranchId,
        Func<AstNode, string>? emitArm)
    {
        var arms = liveArms.Select(item =>
            $"{EmitArmPattern(match, item.Arm.Pattern)} => "
            + EmitRecordedOutcome(matchBranchId, item.Index, item.Arm.Body, emitArm));
        return $"({subject} switch {{ {string.Join(", ", arms)} }})";
    }

    /// <summary>
    /// An arm's pattern. Over the handling form (<see cref="MatchExpr.Handling"/>)
    /// the scrutinee is the callee's <c>Result</c>: a kind tests the error, a
    /// binding, literal or comparison tests the success value, through the
    /// <c>Value</c> of each alias the success type wraps, and <c>_</c>
    /// matches either.
    /// </summary>
    private static string EmitArmPattern(MatchExpr match, AstNode pattern)
    {
        if (Analysis.RejectionSites.HandlingOf(match) is not { } handling
            || pattern is IdentifierExpr { Name: "_" })
            return EmitPatternOver(
                pattern, match.Subject, match.EmissionSubjectType as Analysis.BoundType);
        if (Analysis.RejectionSites.ValueBinding(handling, pattern) is { } binding)
            return $"{{ IsError: false, Value: {BinderPattern(binding, CommonEmitter.EscapeCSharpIdentifier(binding.Name))} }}";
        // A call of several owners returns a union that wraps each owner's
        // value in its Kind (#751).
        if (!Analysis.RejectionSites.IsValueArm(handling, pattern, _typeAnalysis))
            return handling.Owners is null
                ? $"{{ IsError: true, Error: {EmitPattern(pattern)} }}"
                : $"{{ IsError: true, Error: {{ Kind: {EmitPattern(pattern)} }} }}";
        // An alias over a primitive emits as a record, and a constant or
        // relational pattern applies only to the primitive it wraps.
        var success = _typeAnalysis?.BindType(handling.Success);
        var primitive = success is null ? null : _typeAnalysis?.ResolveBaseType(success)?.Base;
        var value = EmitPattern(pattern, primitive);
        for (var i = 0; i < handling.SuccessAliasHops; i++)
            value = $"{{ Value: {value} }}";
        return $"{{ IsError: false, Value: {value} }}";
    }

    /// <summary>
    /// A fact's head or an arrow's source that binds (#744 with #1241, D16),
    /// emitted as a <c>match</c> arm's pattern is, over the type the typing
    /// pass matched it against.
    /// </summary>
    internal static string EmitTransitionPattern(AstNode pattern) =>
        EmitPattern(pattern, _typeAnalysis?.Typed.PatternSlotOf(pattern));

    private static string EmitPattern(AstNode pattern, Analysis.BoundType? target = null) => pattern switch
    {
        // A case of a union with type cases matches the wrapper's tag, then
        // its value (#1241, D7, D8).
        _ when TypeUnionCasePattern(pattern, target) is { } wrapped => wrapped,
        _ when EmitNumericPattern(pattern, target) is { } numericPattern => numericPattern,
        IdentifierExpr { Name: "_" } => "_",
        // A lowercase name binds the value at its position (#1241, D16).
        IdentifierExpr id when Analysis.Binding.ExpressionTypes.IsBinder(id) =>
            BinderPattern(id, CommonEmitter.EscapeCSharpIdentifier(id.Name)),
        IdentifierExpr id => id.Name,
        BindingPattern binding => EmitBindingPattern(binding, target),
        // The head names a TYPE — `Union.Variants.Variant` — so it goes
        // through the scalar ABI, exactly as it does in value position. A
        // built-in union whose C# name differs from its Trulic name reached
        // Roslyn unqualified without this: `DayOfWeek` is ambiguous with
        // `System.DayOfWeek` in every emitted file (#795).
        QualifiedIdentifierExpr qid when SubjectInstance(target, qid.Parts) is { } instance =>
            $"{instance}.Variants.{qid.Parts[^1]}",
        QualifiedIdentifierExpr qid =>
            string.Join(
                ".", qid.Parts.Skip(1).Prepend(MapVariantOwner(qid.Parts[0]))),
        LiteralExpr lit when lit.Kind is LiteralKind.Integer or LiteralKind.Decimal
            && PatternNumericType(target) is { } numeric =>
            EmitNumericLiteralForTarget(numeric, lit),
        LiteralExpr lit => EmitLiteral(lit),
        UnaryExpr { Operator: "-", Operand: LiteralExpr lit }
            when PatternNumericType(target) is { } numeric
                 && Analysis.MatchPatternPolicy.MatchPatternPolicyFunctions.ClassOfType(numeric)
                    is Analysis.MatchPatternPolicy.ScalarClass.Variants.Fractional =>
            "-" + lit.RawValue + "m",
        UnaryExpr { Operator: "-" } unary when true => EmitUnary(unary),
        BinaryExpr { Operator: ">=" } bin => $">= {EmitPattern(bin.Right, target)}",
        BinaryExpr { Operator: "<=" } bin => $"<= {EmitPattern(bin.Right, target)}",
        BinaryExpr { Operator: ">" } bin => $"> {EmitPattern(bin.Right, target)}",
        BinaryExpr { Operator: "<" } bin => $"< {EmitPattern(bin.Right, target)}",
        // Positional destructuring pattern `Variant(binding)` — lowered to the
        // SAME property pattern the named form emits (#586); see
        // EmitPositionalVariantPattern.
        CallExpr call when EmitPositionalVariantPattern(call, target) is { } positional => positional,
        CallExpr call => $"{Emit(call.Target)}({string.Join(", ", call.Arguments.Select(Emit))})",
        // Named-record destructuring pattern `Variant { Field: binding }`
        // (ADR-0013): a C# property pattern binding each field to a `var`. The
        // type was qualified to the backing record `Union.Variants.Variant` by
        // UfcsRewriter. A wildcard binding (`_`) stays a discard.
        ConstructExpr ctor when EmitScalarMemberPattern(ctor, target) is { } scalar => scalar,
        ConstructExpr ctor => EmitVariantPropertyPattern(ctor),
        // `Option` is consumed by `match` (§3.9.6), but it is a STRUCT with
        // `IsSome`/`Value` rather than a generated union with backing records —
        // so the value emissions these two nodes carry are not patterns at all.
        // `Some(v)` fell through to `Option.Some(v)`, a positional pattern over
        // a type with no Deconstruct, and `None` to the `default` LITERAL,
        // which C# rejects in pattern position outright. Both passed
        // analysis and broke at Roslyn (#729).
        //
        // `IsSome` is tested before `Value`, and C# stops a property pattern at
        // its first failing subpattern, so `Value` is never read on a None —
        // which would throw.
        SomeExpr some => $"{{ IsSome: true, Value: {OptionPayloadPattern(some.Value, OptionPayloadTarget(target))} }}",
        NoneExpr => "{ IsSome: false }",
        _ => Emit(pattern)
    };

    /// <summary>
    /// A value at a slot of a union with type cases (#1241, D7, D8b): the
    /// case the lattice picks, its own type or the one it converts to, is
    /// spelled as the wrapper's constructor over the value at the case's
    /// type, <c>new Payment(card)</c>, so the host converts nothing on its
    /// own. A branching value lands each result. Null where the slot is no
    /// such union or the value is already one.
    /// </summary>
    private static string? EmitAtTypeUnion(AstNode value, Analysis.BoundType slot, bool typeUntypedNone)
    {
        if (_typeAnalysis is not { } analysis || TypeUnionAt(slot) is not { } at)
            return null;
        if (Analysis.Binding.ResultFlow.Branches(value))
            return SourceTypeOf(value) is { } joined && Analysis.ModuleAnalysis.SameType(joined, slot)
                && !Analysis.Binding.ResultFlow.Leaves(value).Any(leaf => SourceTypeOf(leaf) is { } own
                    && !Analysis.ModuleAnalysis.SameType(own, slot))
                ? null
                : EmitResultsAtSlot(value, slot);
        if (SourceTypeOf(value) is not { } source
            || Analysis.ModuleAnalysis.SameType(source, slot)
            || Analysis.Binding.ConversionLattice.TypeCaseFit(source, slot, analysis) is not { } fit)
            return null;
        var chosen = fit.Fit switch
        {
            Analysis.ConversionLatticePolicy.CaseFit.Variants.OwnType => fit.Cases.First(c => c.Step is Analysis.Binding.Conversion.None),
            Analysis.ConversionLatticePolicy.CaseFit.Variants.Converted => fit.Cases.Single(),
            _ => default,
        };
        if (chosen.Type is null)
            return null;
        // The value lands at the union's slot, through its case: the landing
        // spelled is the table's `ToCase` at the slot, and the step into the
        // case's type inside the constructor is part of it, not a landing of
        // its own.
        var node = value is ExprStatement { Expression: var statement } ? statement : value;
        var spelled = SpelledConversions;
        var before = spelled?.Count ?? 0;
        var inner = EmitCoerced(value, chosen.Type, typeUntypedNone);
        // A whole-number literal is a host `int`, which converts to a number
        // case and to an alias over one alike, so where another case that
        // takes the value is an alias over a number the host overload is
        // ambiguous: the cast names the case (#1479). Two cases at the host's
        // own number types resolve to `long` already. Constant arithmetic is
        // already a host `long`.
        if (fit.Cases.Any(c => !Analysis.ModuleAnalysis.SameType(c.Type, chosen.Type)
                && c.Type.Identity is Analysis.BoundTypeIdentity.Declared
                && analysis.ResolveBaseType(c.Type)?.Base.Identity is Analysis.BoundTypeIdentity.BuiltIn)
            && Analysis.Binding.WholeNumberConstants.TryLiteral(value, out _)
            && chosen.Type.Identity is Analysis.BoundTypeIdentity.BuiltIn)
            inner = $"({CommonEmitter.ResolveType(chosen.Type)})({inner})";
        if (spelled is not null)
        {
            for (var i = spelled.Count - 1; i >= before; i--)
                if (ReferenceEquals(spelled[i].Node, node)) spelled.RemoveAt(i);
            var recorded = analysis.Typed.ConversionChecked(node, source, slot);
            spelled.Add(new SpelledConversion(node, source, slot,
                recorded ?? Analysis.Binding.ConversionLattice.Between(source, slot, analysis), recorded is not null, analysis));
        }
        return $"new {CommonEmitter.SpellBoundType(at.Union, BoundTypeNamespace)}({inner})";
    }

    /// <summary>The union with type cases a pattern position matches
    /// (#1241, D8), with its domain; null for any other position.</summary>
    private static (Analysis.BoundType Union, Analysis.VariantDomain Domain)? TypeUnionAt(Analysis.BoundType? target)
    {
        if (target is null || _typeAnalysis is not { } analysis
            || analysis.ResolveBaseType(target)?.Base is not { } union
            || analysis.VariantDomainOf(union, analysis.VariantInjectionScope()) is not { HasTypeCases: true } domain)
            return null;
        return (union, domain);
    }

    /// <summary>
    /// A case pattern over a union with type cases (#1241, D7, D8): the
    /// wrapper's <c>Value</c> matched against the case. A type case is a type
    /// pattern over the case's type, <c>{ Value: Card c }</c>, or a property
    /// pattern through its fields, <c>{ Value: Card { Number: 5 } }</c>; an
    /// inline case is its record under <c>Variants</c>. The held value's type
    /// decides, as on a host with union types: no case's type is a subtype of
    /// another's (TRULIC2166), so a value fits one case only. Null for a
    /// pattern that names no case (a wildcard, a binder) or a position of any
    /// other type.
    /// </summary>
    private static string? TypeUnionCasePattern(AstNode pattern, Analysis.BoundType? target)
    {
        if (TypeUnionAt(target) is not { } at)
            return null;
        if (pattern is BindingPattern binding)
        {
            if (binding.Case is IdentifierExpr { Name: "_" }
                || TypeUnionCaseInner(binding.Case, at.Union, at.Domain) is not { } matched)
                return null;
            return ValuePattern(at.Union, $"{matched} {CommonEmitter.EscapeCSharpIdentifier(binding.Name.Name)}");
        }
        return TypeUnionCaseInner(pattern, at.Union, at.Domain) is { } inner
            ? ValuePattern(at.Union, inner)
            : null;
    }

    // TypeUnionAt resolved the union to a declaration with type cases.
    private static string ValuePattern(Analysis.BoundType union, string casePattern) =>
        TypeUnionValuePattern((UnionDecl)_typeAnalysis!.ResolvedDeclarationOf(union)!.Declaration, casePattern);

    /// <summary>
    /// The pattern that matches a value of <paramref name="union"/> holding
    /// what <paramref name="casePattern"/> matches (#1241, D8): a union with
    /// type cases emits as a struct that holds its case's value, so the case
    /// is read from its <c>Value</c>; any other union is its record
    /// hierarchy, and the pattern is the case's own. One spelling for a
    /// match arm and for a transition's state (#744, review S1).
    /// </summary>
    internal static string TypeUnionValuePattern(UnionDecl union, string casePattern) =>
        union.TypeCases.Count > 0 ? $"{{ Value: {casePattern} }}" : casePattern;

    /// <summary>
    /// The C# type of the value the type case <paramref name="caseName"/> of
    /// <paramref name="union"/> holds (#1241, D8), spelled as a match arm
    /// spells it; null where the name is an inline case, or no case. A
    /// transition's state and a fact member read a type case through it
    /// (#744).
    /// </summary>
    internal static string? TypeCaseValueType(TypeRef union, string caseName)
    {
        if (_typeAnalysis is not { } analysis
            || analysis.BindType(union) is not { } bound
            || analysis.CaseTypeOf(bound, caseName, analysis.VariantInjectionScope()) is not { } caseType
            || caseType.Identity is Analysis.BoundTypeIdentity.Case)
            return null;
        return CommonEmitter.SpellBoundType(caseType, BoundTypeNamespace);
    }

    /// <summary>The union <paramref name="union"/> names, as this module's
    /// analysis resolves it; null for any other type.</summary>
    internal static UnionDecl? UnionDeclarationOf(TypeRef union) =>
        _typeAnalysis is { } analysis && analysis.BindType(union) is { } bound
            ? analysis.ResolvedDeclarationOf(bound)?.Declaration as UnionDecl
            : null;

    private static string? TypeUnionCaseInner(AstNode pattern, Analysis.BoundType union, Analysis.VariantDomain domain)
    {
        var name = pattern is TypeCasePattern typeCasePattern
            ? Analysis.UnionCases.NameOf(typeCasePattern.Type)
            : Analysis.MatchArmSubsumption.VariantName(pattern);
        if (name is null || !domain.Declares(name) || _typeAnalysis is not { } analysis)
            return null;
        // The case as the union declares it: `List<Integer>` over a
        // `Loaded<Integer>` reads the case `List<T>` (#1241, D8).
        return TypeUnionCaseValue(pattern, domain.CaseName(name), union, domain, analysis);
    }

    /// <summary>
    /// The pattern a value held at any type matches when it is a value of
    /// <paramref name="union"/> holding the case <paramref name="caseName"/>,
    /// with the case's value bound to <paramref name="binder"/> (#1374).
    /// Uses <see cref="TypeUnionValuePattern"/> so a row's <c>emits</c> check
    /// and a match arm read every union shape with the same pattern. Null where
    /// the name is no case.
    /// </summary>
    internal static string? CaseHoldingPattern(Analysis.BoundType union, string caseName, string binder)
    {
        if (_typeAnalysis is not { } analysis
            || analysis.ResolveBaseType(union)?.Base is not { } resolved
            || analysis.VariantDomainOf(resolved, analysis.VariantInjectionScope()) is not { } domain
            || analysis.CaseTypeOf(
                resolved, domain.CaseName(caseName), analysis.VariantInjectionScope()) is not { } caseType
            || analysis.ResolvedDeclarationOf(resolved)?.Declaration is not UnionDecl declaration)
            return null;
        var held = $"{CommonEmitter.SpellBoundType(caseType, BoundTypeNamespace)} {binder}";
        return declaration.TypeCases.Count > 0
            ? $"{CommonEmitter.SpellBoundType(resolved, BoundTypeNamespace)} {TypeUnionValuePattern(declaration, held)}"
            : held;
    }

    private static string? TypeUnionCaseValue(
        AstNode pattern, string name, Analysis.BoundType union, Analysis.VariantDomain domain, Analysis.ModuleAnalysis analysis)
    {
        if (analysis.CaseTypeOf(union, name, analysis.VariantInjectionScope()) is not { } caseType)
            return null;
        var spelled = CommonEmitter.SpellBoundType(caseType, BoundTypeNamespace);
        if (domain.TypeCaseOf(name) is not null)
        {
            if (pattern is not ConstructExpr construct)
                return spelled;
            var declared = analysis.ResolvedDeclarationOf(caseType)?.Declaration switch
            {
                ShapeDecl shape => shape.Fields,
                EntityDecl entity => entity.Fields,
                _ => (IReadOnlyList<FieldDecl>)Array.Empty<FieldDecl>(),
            };
            // A case whose type is an alias of a record emits as the alias's
            // wrapper, which holds the record in `Value` (one per hop): the
            // fields are the record's, read through it.
            var resolved = analysis.ResolveBaseType(caseType);
            var hops = resolved?.AliasHops ?? 0;
            var fields = EmitPropertyPattern(
                hops > 0 ? CommonEmitter.SpellBoundType(resolved!.Base, BoundTypeNamespace) : spelled,
                construct.Assignments.Select(a =>
                {
                    var field = a.Path[a.Path.Count - 1];
                    return (field, declared.FirstOrDefault(f => f.Name == field)?.Type, a.Value);
                }));
            if (hops == 0)
                return fields;
            for (var hop = 1; hop < hops; hop++)
                fields = $"{{ Value: {fields} }}";
            return $"{spelled} {{ Value: {fields} }}";
        }
        var payload = domain.PayloadOf(name) ?? [];
        return pattern switch
        {
            ConstructExpr construct => EmitPropertyPattern(spelled, construct.Assignments.Select(a =>
            {
                var field = a.Path[a.Path.Count - 1];
                return (field, payload.FirstOrDefault(f => f.Name == field)?.Type, a.Value);
            })),
            CallExpr call when call.Arguments.Count == payload.Count && payload.Count > 0 =>
                EmitPropertyPattern(spelled, payload.Select((f, i) => (f.Name, (TypeRef?)f.Type, call.Arguments[i]))),
            _ => spelled,
        };
    }

    private static string? EmitNumericPattern(AstNode pattern, Analysis.BoundType? target)
    {
        if (_armMemberTests is not { } tests || PatternNumericType(target) is null) return null;
        var comparison = ComparisonPatterns.AsLeadingOperatorPattern(pattern);
        var operand = comparison?.Operand ?? pattern;
        var literal = Analysis.Binding.ExpressionTypes.AsNumericLiteral(operand)
            ?? (operand is LiteralExpr { Kind: LiteralKind.HexByte } hex ? hex : null);
        if (literal is null)
        {
            if (operand is not BinaryExpr { Operator: "+" or "-" or "*" or "/" }) return null;
            var computedName = $"__m{_scalarPatternCounter++}";
            var computedHops = target is null ? 0 : _typeAnalysis?.ResolveBaseType(target)?.AliasHops ?? 0;
            tests.Add($"((global::Trulic.Runtime.Rational)({UnwrapAlias(computedName, computedHops)})) {comparison?.Operator ?? "=="} ((global::Trulic.Runtime.Rational)({Emit(operand)}))");
            return CommonEmitter.ResolveType(target!) + " " + computedName;
        }
        var isWhole = Analysis.Binding.WholeNumberConstants.TryLiteral(operand, out var whole);
        var digits = isWhole ? whole.ToString(System.Globalization.CultureInfo.InvariantCulture) : literal.RawValue;
        var sign = !isWhole && operand is UnaryExpr { Operator: "-" } ? "-" : "";
        var name = $"__m{_scalarPatternCounter++}";
        var hops = target is null ? 0 : _typeAnalysis?.ResolveBaseType(target)?.AliasHops ?? 0;
        var actual = UnwrapAlias(name, hops);
        tests.Add($"((global::Trulic.Runtime.Rational)({actual})) {comparison?.Operator ?? "=="} global::Trulic.Runtime.Rational.ParseExact(\"{sign}{digits}\")");
        return CommonEmitter.ResolveType(target!) + " " + name;
    }

    private static string? PatternNumericType(Analysis.BoundType? target)
    {
        var name = target is null
            ? null
            : _typeAnalysis?.ResolveBaseType(target)?.Base.Type.Name ?? target.Type.Name;
        return name is not null && Analysis.Binding.ConversionLattice.IsNumeric(name) ? name : null;
    }

    private static Analysis.BoundType? OptionPayloadTarget(Analysis.BoundType? target) =>
        target is not null
        && _typeAnalysis?.ResolveBaseType(target)?.Base is
            {
                Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: "Option" },
                TypeArguments: [var payload],
            }
            ? payload
            : null;

    /// <summary>
    /// A case that binds (#1241, D16): the name declared at the type the
    /// table records for it, over the case's own pattern. A name at the top
    /// (the wildcard case) is the declaration alone; a case whose pattern is
    /// that type, or a property pattern over it, takes the name as its
    /// designation; any other case is matched beside it.
    /// </summary>
    private static string EmitBindingPattern(BindingPattern binding, Analysis.BoundType? target)
    {
        var name = CommonEmitter.EscapeCSharpIdentifier(binding.Name.Name);
        var declared = BinderPattern(binding.Name, name);
        if (binding.Case is IdentifierExpr { Name: "_" })
            return declared;
        if (binding.Case is ConstructExpr scalarCase
            && EmitScalarMemberPattern(scalarCase, target, binding.Name) is { } scalar)
            return scalar;
        var matched = EmitPattern(binding.Case, target);
        var type = EmittedTypeOf(binding.Name);
        if (string.Equals(matched, type, StringComparison.Ordinal))
            return declared;
        if (matched.StartsWith(type + " {", StringComparison.Ordinal))
            return $"{matched} {name}";
        return $"{declared} and {matched}";
    }

    /// <summary>A pattern binder declared at the type the typed table records
    /// for it: <c>T name</c>, which C# checks rather than infers (#1241).</summary>
    private static string BinderPattern(IdentifierExpr binder, string name) =>
        $"{EmittedTypeOf(binder)} {name}";

    /// <summary>The payload position of a <c>Some</c> pattern: a binding
    /// becomes <c>T name</c>, a discard stays one, and anything else is an
    /// ordinary nested pattern (a literal, a range).</summary>
    private static string OptionPayloadPattern(
        AstNode payload, Analysis.BoundType? target) => payload switch
    {
        IdentifierExpr { Name: "_" } => "_",
        IdentifierExpr id => BinderPattern(id, CommonEmitter.EscapeCSharpIdentifier(id.Name)),
        _ => EmitPattern(payload, target),
    };

    /// <summary>
    /// Lowers a positional variant destructuring pattern — <c>Circle(r)</c> — to
    /// a C# <b>property</b> pattern over the variant's declared payload fields,
    /// <c>Shape.Variants.Circle { Radius: var r }</c> (#586). The generated
    /// backing records (<see cref="UnionEmitter"/>) are plain sealed records
    /// with no <c>Deconstruct</c>, so the positional C# pattern the emitter used
    /// to produce did not compile (CS0246 on the bare variant name, CS0103 on
    /// every binding). Reusing the named form's lowering also means the two
    /// surface syntaxes converge on one emitted shape.
    /// <para>
    /// A zero-payload variant emits the bare type pattern
    /// (<c>Shape.Variants.Point</c>) — identical to what the bare variant
    /// pattern <c>Point</c> emits, and the form a <c>switch</c> case label
    /// accepts.
    /// </para>
    /// <para>
    /// Returns <c>null</c> — falling back to the previous emission — when the
    /// target does not name a variant visible to this module, or when the
    /// pattern's arity does not match the variant's declared payload. Inventing
    /// or dropping field names there would silently mis-bind; the arity mismatch
    /// is refused up front by <c>TRULIC2096</c>, so a compiled program never
    /// reaches the fallback.
    /// </para>
    /// </summary>
    private static string? EmitPositionalVariantPattern(CallExpr call, Analysis.BoundType? subject = null)
    {
        if (PatternTargetVariantName(call.Target) is not { } simpleName) return null;
        // Prefer the OWNER the pattern names. UfcsRewriter.QualifyVariantPattern
        // has already rewritten the target to `Union.Variants.Variant` using the
        // resolved match SUBJECT's type — the same qualification the bare
        // variant pattern gets — so the owner is read off the pattern, never
        // guessed. `Analysis.Binding.ExpressionTypes.PatternUnionOwner` is the
        // binder's own reader for that shape; reusing it means one place decides
        // what a qualified pattern owner is.
        var owner = Analysis.Binding.ExpressionTypes.PatternUnionOwner(call.Target, _typeAnalysis);
        var variant = owner is not null
            ? ResolveVariantFactory($"{owner}.{simpleName}")
            // Unqualified: the subject's union was not resolvable (an extern or
            // manifest context), so fall back to the bare-name registry — but
            // only when the name is unambiguous across the visible unions.
            // Guessing first-declaration-wins is what emitted the wrong union's
            // backing record (CS8121).
            : AmbiguousBareVariantNames.Contains(simpleName)
                ? null
                : ResolveVariantFactory(simpleName);
        if (variant is not { } resolved) return null;
        if (resolved.Fields.Count != call.Arguments.Count) return null;

        var emittedOwner = (call.Target is QualifiedIdentifierExpr { Parts: var targetParts }
                ? SubjectInstance(subject, targetParts)
                : SubjectInstance(subject, [resolved.OwnerName, resolved.VariantName]))
            ?? (owner?.StartsWith("global::", StringComparison.Ordinal) == true
                ? owner
                : MapVariantOwner(resolved.OwnerName));
        var typeName = $"{emittedOwner}.Variants.{resolved.VariantName}";
        return resolved.Fields.Count == 0
            ? typeName
            : EmitPropertyPattern(
                typeName,
                resolved.Fields.Select((f, i) => (f.Name, (TypeRef?)FieldTypeAt(call, f.Name, f.Type), call.Arguments[i])));
    }

    /// <summary>
    /// The VARIANT name a pattern's target spells — the last segment, since the
    /// owner is read separately by
    /// <c>Analysis.Binding.ExpressionTypes.PatternUnionOwner</c>. Returns
    /// <c>null</c> when the target is not a name, so it cannot denote a variant.
    /// </summary>
    private static string? PatternTargetVariantName(AstNode target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr qid => qid.Parts[qid.Parts.Count - 1],
        _ => null,
    };

    /// <summary>
    /// The member tests of the field patterns over a built-in scalar in the
    /// arm being emitted (#1249). A C# pattern cannot call the member a field
    /// reads, so the pattern binds the scalar and the arm's <c>when</c> tests
    /// each member. Null outside an arm.
    /// </summary>
    [System.ThreadStatic]
    private static List<string>? _armMemberTests;

    [System.ThreadStatic]
    private static int _scalarPatternCounter;

    /// <summary>An arm's pattern, emitted by <paramref name="emit"/>, and
    /// its <c>when</c> clause: the member tests its scalar field patterns
    /// add, then <paramref name="guard"/>.</summary>
    private static (string Pattern, string When) EmitArm(Func<string> emit, AstNode? guard)
    {
        var outer = _armMemberTests;
        _armMemberTests = [];
        try
        {
            var pattern = emit();
            var tests = _armMemberTests;
            if (guard is not null)
                tests.Add(tests.Count == 0 ? EmitGuard(guard) : $"({EmitGuard(guard)})");
            return (pattern, tests.Count == 0 ? "" : $" when {string.Join(" && ", tests)}");
        }
        finally
        {
            _armMemberTests = outer;
        }
    }

    /// <summary>
    /// A field pattern over a built-in scalar, <c>String { Length: 0 }</c>
    /// (#1249): a binder of the scalar, with one test in the arm's
    /// <c>when</c> for each field. Each field reads the member as its member
    /// access emits it, never the host member. Null for any other pattern.
    /// </summary>
    private static string? EmitScalarMemberPattern(
        ConstructExpr ctor, Analysis.BoundType? target, IdentifierExpr? wholeName = null)
    {
        if (_typeAnalysis is not { } analysis
            || analysis.Typed.ScalarPatternOf(ctor) is not { } meaning)
            return null;
        var tests = _armMemberTests
            ?? throw new InvalidOperationException($"a field pattern over `{ctor.Type.Name}` outside a match arm");
        // The subject's type, alias included: the pattern's head names the
        // scalar the alias renames, and the binder holds the subject itself.
        var written = target ?? meaning.Position;
        var scalar = meaning.Scalar;
        var value = $"__m{_scalarPatternCounter++}";
        var writtenHops = analysis.ResolveBaseType(written)?.AliasHops ?? 0;
        var receiver = UnwrapAlias(value, writtenHops);
        // A name around the pattern, `Name whole { … }`, holds the value at
        // the head's type, which lies on the position's alias chain: the
        // staged value read through the hops between the two.
        if (wholeName is not null)
        {
            var nameHops = analysis.Typed.TypeOf(wholeName) is { } named
                ? analysis.ResolveBaseType(named)?.AliasHops ?? 0
                : writtenHops;
            tests.Add($"{UnwrapAlias(value, Math.Max(0, writtenHops - nameHops))} is "
                + BinderPattern(wholeName, CommonEmitter.EscapeCSharpIdentifier(wholeName.Name)));
        }
        foreach (var assignment in ctor.Assignments)
        {
            if (assignment.Value is IdentifierExpr { Name: "_" })
                continue;
            var member = assignment.Path[^1];
            var read = EmitScalarMember(receiver, scalar, member);
            // A nested scalar pattern, `Text: String { Length: 0 }`, tests
            // the binder this test declares, so its tests follow this one.
            var nested = _armMemberTests = [];
            string pattern;
            try
            {
                pattern = assignment.Value is IdentifierExpr binder
                          && Analysis.Binding.ExpressionTypes.IsBinder(binder)
                    ? BinderPattern(binder, CommonEmitter.EscapeCSharpIdentifier(binder.Name))
                    : EmitPattern(assignment.Value,
                        Analysis.ScalarMemberPatterns.MemberTypeOf(scalar, member, assignment.Location, analysis));
            }
            finally
            {
                _armMemberTests = tests;
            }
            tests.Add($"{read} is {pattern}");
            tests.AddRange(nested);
        }
        // The binder spells the subject's type, as every emitted binder does:
        // the host infers no type the table holds.
        return $"{CommonEmitter.ResolveType(written)} {value}";
    }

    /// <summary>The member <paramref name="member"/> of a scalar
    /// <paramref name="receiver"/>, lowered as its member access lowers: a time
    /// member through its table, <c>Length</c> and <c>Text</c> through their
    /// helpers.</summary>
    private static string EmitScalarMember(string receiver, Analysis.BoundType scalar, string member) =>
        Analysis.TemporalMembers.Of(scalar.Type.Name, member) is { Arity: 0 } temporal
            ? FormatTemporal(temporal.Shape, receiver)
            : member switch
            {
                "Length" => EmitLength(receiver, scalar),
                "Text" => EmitTextProjection(receiver, scalar),
                _ => throw new InvalidOperationException(
                    $"a pattern reads no member `{member}` of a `{scalar.Type.Name}`"),
            };

    private static string EmitVariantPropertyPattern(ConstructExpr ctor)
    {
        var variant = ctor.Type.Name.Contains(".Variants.", StringComparison.Ordinal)
            ? ResolveVariantFactory(ctor.Type.Name, ctor)
            : null;
        // A pattern over a generic union's instance binds each field at the
        // instance's payload type (#1241, D2).
        var unionInstance = variant is not null
            && _typeAnalysis?.Typed.TypeOf(ctor) is { TypeArguments.Count: > 0 } instance
            && _typeAnalysis.GenericUnionOf(instance) is not null
                ? _typeAnalysis.ResolveBaseType(instance)?.Base ?? instance
                : null;
        var aggregateInstance = variant is null
            && ctor.Type.TypeArgs.Count == 0
            && _typeAnalysis?.ConstructType(ctor.Type) is { } writtenAggregate
            && _typeAnalysis.ResolveBaseType(writtenAggregate) is
                { AliasHops: 0, Base: var writtenAggregateBase }
            && _typeAnalysis.Typed.TypeOf(ctor) is { } typedAggregateSubject
            && _typeAnalysis.ResolveBaseType(typedAggregateSubject)?.Base is
                { TypeArguments.Count: > 0 } typedAggregate
            && writtenAggregateBase.Identity == typedAggregate.Identity
            && _typeAnalysis.DeclarationOf(typedAggregate)?.Declaration is ShapeDecl or EntityDecl
                ? typedAggregate
                : null;
        var typeName = variant is { } resolvedVariant
            ? unionInstance is not null
                ? $"{CommonEmitter.SpellBoundType(unionInstance, BoundTypeNamespace)}.Variants.{resolvedVariant.VariantName}"
                : ctor.Type.Name.StartsWith("global::", StringComparison.Ordinal)
                    ? ctor.Type.Name
                    : $"{MapVariantOwner(resolvedVariant.OwnerName)}.Variants.{resolvedVariant.VariantName}"
            : aggregateInstance is not null
                ? CommonEmitter.SpellBoundType(aggregateInstance, BoundTypeNamespace)
                : CommonEmitter.ResolveType(ctor.Type);
        var declaredFields = variant?.Fields
            ?? (_constructFieldTypes is not null
                && _constructFieldTypes.TryGetValue(ctor.Type.Name, out var aggregateFields)
                    ? aggregateFields
                    : Array.Empty<FieldDecl>());
        // The subject can be an alias of the aggregate. A synthesized alias
        // wrapper has its own head and already reads through Value.
        var boundAggregate = variant is null
            && _typeAnalysis?.Typed.TypeOf(ctor) is { } owner
            && _typeAnalysis.ResolveBaseType(owner)?.Base is
                { Identity: Analysis.BoundTypeIdentity.Declared declaration } aggregate
            && _typeAnalysis.DeclarationOf(aggregate)?.Declaration is ShapeDecl or EntityDecl
            && string.Equals(ctor.Type.Name,
                CommonEmitter.ResolveDeclaredTypeName(declaration.ModuleName, declaration.Name), StringComparison.Ordinal);
        return EmitPropertyPattern(
            typeName,
            ctor.Assignments.Select(a =>
            {
                var name = a.Path[a.Path.Count - 1];
                var fieldType = declaredFields.FirstOrDefault(f => f.Name == name)?.Type;
                if (fieldType is not null)
                    fieldType = FieldTypeAt(ctor, name, fieldType);
                return (name, fieldType, a.Value);
            }),
            useBoundSlots: boundAggregate);
    }

    /// <summary>
    /// A C# property pattern <c>Type { Field: sub-pattern, … }</c> over
    /// <paramref name="fields"/>. Each field value is itself a pattern (parsed
    /// under <c>InPatternContext</c>): a bare identifier binds (<c>var name</c>),
    /// a wildcard discards, and a literal / relational / nested value is a
    /// sub-pattern. Emitting <c>var 3</c> for a literal would be uncompilable.
    /// </summary>
    private static string EmitPropertyPattern(
        string typeName, IEnumerable<(string Field, TypeRef? Type, AstNode Pattern)> fields,
        bool useBoundSlots = false)
    {
        var parts = fields.Select(f =>
        {
            var field = f.Field;
            var target = f.Type is not null ? _typeAnalysis?.BindType(f.Type)
                : useBoundSlots ? _typeAnalysis?.Typed.PatternSlotOf(f.Pattern)
                : null;
            if (PatternNeedsPrimitive(f.Pattern) && target is not null
                && _typeAnalysis?.ResolveBaseType(target) is { AliasHops: > 0 } resolved)
            {
                field += string.Concat(Enumerable.Repeat(".Value", resolved.AliasHops));
                target = resolved.Base;
            }
            var pattern = f.Pattern switch
            {
                IdentifierExpr { Name: "_" } => "_",
                IdentifierExpr id => BinderPattern(id, Emit(id)),
                _ => EmitPattern(f.Pattern, target),
            };
            return $"{field}: {pattern}";
        });
        return $"{typeName} {{ {string.Join(", ", parts)} }}";
    }

    private static bool PatternNeedsPrimitive(AstNode pattern) =>
        ComparisonPatterns.IsLeadingOperatorPattern(pattern)
        || pattern is LiteralExpr;

    /// <summary>A <c>table</c> whose every row result takes <paramref name="slot"/>.</summary>
    private static string EmitTableAtSlot(TableExpr table, Analysis.BoundType slot)
    {
        _branchSlot = slot;
        try
        {
            return EmitTable(table);
        }
        finally
        {
            _branchSlot = null;
        }
    }

    private static string EmitConstruct(ConstructExpr ctor) =>
        EmitConstruct(ctor, (value, target) => EmitCoerced(value, target));

    private static string EmitConstruct(
        ConstructExpr ctor, Func<AstNode, TypeRef?, string> emitValue)
    {
        // Named-record variant construction (ADR-0013): `E.Variant { F2: b, F1: a }`
        // lowers to the emitted factory call `E.Variant(a, b)`, reordering the
        // fields into declaration order (the factory's parameter order) and
        // coercing each to its declared field type. The factory keeps the variant
        // name free while the backing record lives under `E.Variants.Variant`.
        // A bare name shared with a shape/entity constructs that shape, not the
        // variant — `Rect { … }` builds `shape Rect` even when a `union Shape`
        // declares a `Rect` variant; qualify (`Shape.Rect { … }`) for the variant.
        var resolvedConstruct = _typeAnalysis?.ConstructType(ctor.Type);
        var resolvedFields = resolvedConstruct is null
            ? null
            : _typeAnalysis?.ConstructFields(ctor.Type);
        // The typed table decides shape against case: a shape or entity it
        // resolved, then the case it resolved (PayloadCases). The bare-name
        // registry of every module's shapes answers only where it resolved
        // neither: a shape of the case's name in a module this one does not
        // see would otherwise take a bare case (an arrow target's
        // `Pair { X: 1, Y: 2 }`, which the fixer writes).
        var typedCase = resolvedFields is null ? TypedVariantFactory(ctor) : null;
        var isKnownShapeOrEntity = resolvedFields is not null
            || typedCase is null && (_constructFieldTypes?.ContainsKey(ctor.Type.Name) ?? false);
        // A spelling with no key of its own builds the case the typing pass
        // resolved, before its bare name, which another union may share.
        var spelledFactory = isKnownShapeOrEntity || !ctor.Type.Name.Contains('.') ? null : ResolveSpelledVariantFactory(ctor.Type.Name);
        var typedFactory = isKnownShapeOrEntity || spelledFactory is not null ? null : typedCase;
        if (!isKnownShapeOrEntity
            && (spelledFactory ?? typedFactory?.Factory ?? ResolveBareVariantFactory(ctor.Type.Name)) is { } vf)
        {
            var byName = new Dictionary<string, AstNode>(StringComparer.Ordinal);
            foreach (var a in ctor.Assignments)
                if (a.Path.Count == 1)
                    byName[a.Path[0]] = a.Value;
            // A variant of a generic union builds the instance the typing
            // pass inferred, and each field fills that instance's payload
            // (#1241, D2).
            var unionInstance = _typeAnalysis?.Typed.TypeOf(ctor) is { TypeArguments.Count: > 0 } typedInstance
                && _typeAnalysis.GenericUnionOf(typedInstance) is not null
                    ? _typeAnalysis.ResolveBaseType(typedInstance)?.Base ?? typedInstance
                    : null;
            // Reorder into declaration order with one lookup per field; every
            // declared field must be present for the factory form to apply.
            var ordered = new List<string>(vf.Fields.Count);
            var allFound = true;
            foreach (var f in vf.Fields)
            {
                if (!byName.TryGetValue(f.Name, out var value)) { allFound = false; break; }
                ordered.Add(emitValue(value, FieldTypeAt(ctor, f.Name, f.Type)));
            }
            // A bare case the rewrite qualified under its union's global name
            // (`global::M.Status.Variants.Held`) is spelled by that name: the
            // factory's owner is a short name, which here may be hidden or
            // another module's union.
            var holder = ctor.Type.Name.IndexOf(".Variants.", StringComparison.Ordinal);
            if (allFound)
                return (unionInstance is not null
                        ? CommonEmitter.SpellBoundType(unionInstance, BoundTypeNamespace)
                        : typedFactory is { Owner: var typedOwner }
                            ? typedOwner
                        : holder > 0 && ctor.Type.Name.StartsWith("global::", StringComparison.Ordinal)
                            ? ctor.Type.Name[..holder]
                            : MapVariantOwner(vf.OwnerName))
                    + $".{vf.VariantName}({string.Join(", ", ordered)})";
        }

        // A generic construction that spells no type arguments builds the
        // instance the typing pass inferred (#1241, D2).
        var inferred = ctor.Type.TypeArgs.Count == 0
            && resolvedConstruct is not null
            && _typeAnalysis?.Typed.TypeOf(ctor) is { TypeArguments.Count: > 0 } instance
            && instance.Identity == resolvedConstruct.Identity
                ? instance
                : null;
        // A generic construction the typing pass refused (a hole at it) and
        // gave no instance must not reach the host as an open type: that is
        // a missing diagnostic, not a program (§3.3.1).
        if (inferred is null && ctor.Type.TypeArgs.Count == 0 && resolvedConstruct is not null
            && _typeAnalysis?.DeclarationOf(resolvedConstruct) is { Arity: > 0 }
            && _typeAnalysis.Typed.HoleAtPlace(ctor) is not null)
            throw new InvalidOperationException(
                $"ExpressionEmitter reached `{TrulicExpressionFormatter.Format(ctor)}` with no type instance, "
                + "which the typing pass refused without a diagnostic");
        var typeName = inferred is not null
            ? CommonEmitter.SpellBoundType(inferred, BoundTypeNamespace)
            : resolvedConstruct is not null && ctor.Type.Name.Contains('.')
            ? CommonEmitter.SpellBoundType(resolvedConstruct, BoundTypeNamespace)
            : CommonEmitter.ResolveType(ctor.Type);

        // Map literal: `Map<K, V> { "a": 1 }` (#729). Built by inserting into
        // the empty map rather than through a collection initializer, because
        // TrulicMap is an immutable struct whose Set returns a new map — the
        // same insert path a `fold` uses, so a literal and a fold cannot
        // disagree about what insertion means. The store is sorted by key, so
        // the written order does not reach the value.
        if (ctor.Assignments.Count > 0 && ctor.Assignments[0].IsMapEntry)
        {
            // The written arguments, or the ones the typing pass inferred.
            IReadOnlyList<TypeRef>? arguments = ctor.Type.TypeArgs.Count == 2
                ? ctor.Type.TypeArgs
                : inferred is { TypeArguments: [var inferredKey, var inferredValue] }
                    ? [inferredKey.Type, inferredValue.Type]
                    : null;
            var built = new StringBuilder($"new {typeName}()");
            foreach (var entry in ctor.Assignments)
            {
                var key = arguments is null ? Emit(entry.Key!) : emitValue(entry.Key!, arguments[0]);
                var value = arguments is null ? Emit(entry.Value) : emitValue(entry.Value, arguments[1]);
                built.Append($".Set({key}, {value})");
            }
            return built.ToString();
        }

        var assignments = ctor.Assignments.Select(a =>
        {
            var path = string.Join(".", a.Path);
            // #502: coerce each field value to its declared type — the same
            // coercion example emission and verify inputs already get — so a
            // list literal against `Bytes`/`List<T>` or a date/uuid string
            // literal compiles instead of failing in Roslyn.
            var fieldType = a.Path.Count == 1
                ? resolvedFields?.FirstOrDefault(field => field.Name == a.Path[0])?.Type
                    ?? CommonEmitter.ResolveMemberType(ctor.Type, a.Path[0])
                    ?? LookupFieldType(ctor.Type.Name, a.Path[0])
                : null;
            if (fieldType is not null)
                fieldType = FieldTypeAt(ctor, a.Path[0], fieldType);
            return $"{path}: {emitValue(a.Value, fieldType)}";
        }).ToList();
        // A record whose checks name a rejection the function's clause
        // carries lands through its own `__Land` (#751).
        var accepted = AcceptedRecordPatterns(resolvedConstruct);
        if (accepted.Count > 0)
        {
            _landingEmitted = true;
            if (resolvedConstruct is not null)
                typeName = CommonEmitter.SpellBoundType(inferred ?? resolvedConstruct, BoundTypeNamespace);
            assignments.Add($"__accepts: static (object __k) => __k is {string.Join(" or ", accepted)}");
            return $"{typeName}.__Land({string.Join(", ", assignments)})";
        }
        return $"new {typeName}({string.Join(", ", assignments)})";
    }

    /// <summary>
    /// Emits an UNTARGETED list literal (a targeted one goes through
    /// <see cref="EmitCoerced"/>, which pins the declared element type). A
    /// literal whose elements are all integer literals must carry Trulic's
    /// <c>Integer</c> width explicitly: <c>TrulicList.Of(1, 2)</c> infers
    /// <c>TrulicList&lt;int&gt;</c>, while every element position Trulic
    /// declares for it is <c>long</c> — a verify-row value like
    /// <c>[1, 2].map(x =&gt; x * 2)</c> then lands an
    /// <c>ImmutableList&lt;int&gt;</c> against a <c>TrulicList&lt;long&gt;</c>
    /// parameter (CS1503). The element classification reuses the shapes
    /// <c>ManifestEmitter.LiteralCastType</c> coerces for scalars — an integer
    /// literal, negated or not; decimal literals already carry the <c>m</c>
    /// suffix, and any other element mix keeps today's inference.
    /// </summary>
    private static string EmitList(ListExpr list)
    {
        if (_numericListElementTargets is { } targets
            && targets.TryGetValue(
                new Analysis.Binding.ExpressionTypes.ExpressionSite(list.Location, list.End),
                out var target))
        {
            var type = CommonEmitter.ResolveType(target.Type);
            var coerced = string.Join(", ", list.Elements.Select(element =>
                EmitCoerced(element, target.Type)));
            return $"{EmittedTypeNames.TrulicList}.Of<{type}>({coerced})";
        }
        var elements = string.Join(", ", list.Elements.Select(Emit));
        if (list.Elements.Count > 0 && list.Elements.All(IsIntegerLiteralShaped))
            return $"{EmittedTypeNames.TrulicList}.Of<long>({elements})";
        return ListElementOf(_typeAnalysis?.Typed.TypeOf(list)) is { } element
            ? $"{EmittedTypeNames.TrulicList}.Of<{CommonEmitter.ResolveType(element)}>({elements})"
            : $"{EmittedTypeNames.TrulicList}.Of({elements})";
    }

    // An integer literal, seen through numeric negation — the same shapes
    // ManifestEmitter.LiteralCastType classifies (322cbf0's precedent).
    private static bool IsIntegerLiteralShaped(AstNode element) =>
        Analysis.Binding.ExpressionTypes.IsIntegerLiteralSeed(element);

    /// <summary>
    /// Maps a Trulic rounding-mode keyword to its <c>TrulicRounding</c> enum
    /// member. Every keyword the parser accepts has a member, so an unmapped
    /// mode is a compiler bug rather than a malformed program — fail closed
    /// with a clear message instead of emitting code that will not compile.
    /// </summary>
    private static string MapRoundingMode(string mode) => mode switch
    {
        "HalfUp" or "HalfEven" or "HalfDown" or "Truncate"
            or "Floor" or "Ceiling" or "Away" => $"{EmittedTypeNames.TrulicRounding}.{mode}",
        _ => throw new InvalidOperationException($"Unknown rounding mode '{mode}'."),
    };

    private static string EmitRounded(RoundedExpr rounded)
    {
        var mode = MapRoundingMode(rounded.RoundingMode);
        var value = $"((global::Trulic.Runtime.Rational)({ScalarRead(OperandType(rounded.Operand), Emit(rounded.Operand))}))";
        return rounded.Increment is { } increment
            ? $"{value}.Round(((global::Trulic.Runtime.Rational)({Emit(increment)})), {mode})"
            : $"{EmittedTypeNames.TrulicMath}.Round({value}, {rounded.DecimalPlaces}, {mode})";
    }

    /// <summary>
    /// A value's built-in base name, read from the binder's emission types.
    /// Only a rounded term reads it, for <see cref="Analysis.Rounding.ResultIsWhole"/>.
    /// </summary>
    private static string? EmittedBaseName(AstNode node) =>
        _expressionTypes is { } types
        && types.TryGetValue(
            new Analysis.Binding.ExpressionTypes.ExpressionSite(node.Location, node.End), out var type)
        && _typeAnalysis?.ResolveBaseType(type)?.Base is { Identity: Analysis.BoundTypeIdentity.BuiltIn { Name: var name } }
            ? name
            : null;

    private static string EmitFieldAssignment(FieldAssignment fa)
    {
        var path = string.Join(".", fa.Path);
        return $"{path} = {Emit(fa.Value)}";
    }
}

/// <summary>
/// An intrinsic member reached the emitter's verbatim member lowering. Analysis
/// refuses every such spelling, so this is raised only when the emitter runs on
/// a program analysis refused, or on an emitter defect (#1036 U2).
/// </summary>
internal sealed class UnlowerableMemberException(string member) : InvalidOperationException(
    $"Intrinsic member '{member}' reached the verbatim member lowering; every intrinsic "
    + "lowers through its owner or is refused in analysis (#1036).");
