using System.Reflection;
using Trulic.Compiler.Analysis;
using AstNode = Trulic.Compiler.Ast.AstNode;

namespace Trulic.Compiler.Tests.E2E;

public partial class ValueSlotTypingE2ETests
{
    private const string Doc = "a doc comment or rationale: prose, not a value";
    private const string TypeSpelling = "a type is spelled here: it is a slot, not a value that fills one";
    private const string Members = "declarations or members: each member's own value positions are positions of their own";
    private const string Condition = "a condition: Boolean by the binder, and no declaration types it";
    private const string Operand = "an operand or receiver: the operator or member it feeds reads its type; no declaration types it";
    private const string Subject = "a subject: read for its own type, which the patterns are typed against; no declaration types it";
    private const string Pattern = "a pattern: it binds from its subject, and the typing pass types its positions (PatternPositions); the owner reads those through ReportIfNarrowing, not CheckValue";
    private const string Statements = "statements or a block: the values in them are typed at ReturnStatement.Value, LetStatement.Value and Block.TrailingExpr";
    private const string Rows = "rows, arms or assignments: their typed value is the position each one holds (MatchArm.Body, TableRow.Result, FieldAssignment.Value, VerifyAssertion.Inputs)";
    private const string Checks = "check clauses: their conditions and rejections are positions of their own";
    private const string Name = "a name the construct resolves, not a value";
    private const string Bindings = "quantified bindings: each declares a name and a type, not a value";

    /// <summary>The positions no owner types, each with why it holds no value a slot types.</summary>
    private static readonly Dictionary<string, string> UntypedPositions = new(StringComparer.Ordinal)
    {
        ["BinaryExpr.Left"] = Operand,
        ["BinaryExpr.Right"] = Operand,
        ["BindingPattern.Case"] = Pattern,
        ["BindingPattern.Name"] = Name,
        ["Block.Statements"] = Statements,
        ["CallExpr.Target"] = Name,
        ["CheckClause.Condition"] = Condition,
        ["CheckClause.RejectsExpr"] = "the error a failed check rejects with: its payload positions are CallExpr.Arguments, and no declaration types the error itself",
        ["ConstructExpr.Assignments"] = Rows,
        ["ConstructExpr.Type"] = TypeSpelling,
        ["ConstructExpr.WrittenAssignments"] = "the printers' copy of a record pattern's fields as written; "
            + "each pattern it holds stands in ConstructExpr.Assignments too",
        ["EmitStatement.Event"] = "an emitted event: its fields are positions of their own, and no declaration types the event",
        ["EntityDecl.Checks"] = Checks,
        ["EntityDecl.Doc"] = Doc,
        ["EntityDecl.Examples"] = Members,
        ["EntityDecl.Fields"] = Members,
        ["EntityDecl.ImplementBlocks"] = Members,
        ["EntityDecl.Tags"] = Members,
        ["EntityDecl.TraitImpls"] = Members,
        ["EntityDecl.Transitions"] = Members,
        ["EnumDecl.Doc"] = Doc,
        ["EnumDecl.Members"] = Members,
        ["EnumDecl.Variants"] = Members,
        ["EnumMember.Doc"] = Doc,
        ["ErrorDecl.Doc"] = Doc,
        ["ErrorDecl.Variants"] = Members,
        ["ExampleBlock.Assignments"] = Rows,
        ["ExampleBlock.Doc"] = Doc,
        ["ExampleBlock.Type"] = TypeSpelling,
        ["FieldDecl.Doc"] = Doc,
        ["FieldDecl.Tags"] = Members,
        ["FieldDecl.Type"] = TypeSpelling,
        ["ForallBinding.Type"] = TypeSpelling,
        ["ForallBlock.Assertions"] = Rows,
        ["ForallBlock.Bindings"] = Bindings,
        ["ForallBlock.Where"] = Condition,
        ["FunctionDecl.Body"] = Statements,
        ["FunctionDecl.Checks"] = Checks,
        ["FunctionDecl.ForallBlocks"] = Rows,
        ["FunctionDecl.Doc"] = Doc,
        ["FunctionDecl.Params"] = Members,
        ["FunctionDecl.MoreRejects"] = TypeSpelling,
        ["FunctionDecl.Rejects"] = TypeSpelling,
        ["FunctionDecl.RejectsChannels"] = TypeSpelling,
        ["FunctionDecl.ReturnTags"] = Members,
        ["FunctionDecl.ReturnType"] = TypeSpelling,
        ["FunctionDecl.VerifyBlocks"] = Rows,
        ["IfExpr.Condition"] = Condition,
        ["IfStatement.Condition"] = Condition,
        ["IfStatement.ElseBlock"] = Statements,
        ["IfStatement.ThenBlock"] = Statements,
        ["ImplementBlock.Mappings"] = Members,
        ["IndexExpr.Collection"] = Operand,
        ["IndexExpr.Index"] = Operand,
        ["IndexedFieldAssignment.Segments"] = Rows,
        ["LetStatement.TypeAnnotation"] = TypeSpelling,
        ["MatchArm.Guard"] = Condition,
        ["MatchArm.Pattern"] = Pattern,
        ["MatchExpr.Arms"] = Rows,
        ["MatchExpr.Subject"] = Subject,
        ["MemberAccessExpr.Object"] = Operand,
        ["ModuleDecl.Declarations"] = Members,
        ["ModuleDecl.Imports"] = Members,
        ["ModuleDecl.Rationale"] = Doc,
        ["ParamDecl.Tags"] = Members,
        ["ParamDecl.Type"] = TypeSpelling,
        ["ProjectionDecl.EventUnion"] = TypeSpelling,
        ["ProjectionDecl.Handlers"] = Members,
        ["ProjectionDecl.InitBlock"] = Statements,
        ["ProjectionDecl.Rejects"] = TypeSpelling,
        ["ProjectionDecl.VerifyBlocks"] = Rows,
        ["QualifiedIdentifierExpr.HeadTypeArguments"] = TypeSpelling,
        ["RejectStatement.Error"] = "a rejected error: its payload positions are CallExpr.Arguments, and the owner does not compare the error against the declared `rejects` type",
        ["RoundedExpr.Increment"] = Operand,
        ["RoundedExpr.Operand"] = Operand,
        ["ShapeDecl.Checks"] = Checks,
        ["ShapeDecl.Doc"] = Doc,
        ["ShapeDecl.Examples"] = Members,
        ["ShapeDecl.Fields"] = Members,
        ["ShapeDecl.ImplementBlocks"] = Members,
        ["ShapeDecl.Tags"] = Members,
        ["ShapeDecl.TraitImpls"] = Members,
        ["ShapeDecl.Transitions"] = Members,
        ["TableExpr.InputVars"] = Subject,
        ["TableExpr.Rows"] = Rows,
        ["TableRow.Patterns"] = Pattern,
        ["TagApplication.Args"] = "a tag's arguments: annotations the doc emitters read, not values a program computes",
        ["TagDecl.Fields"] = Members,
        ["TraitDecl.Doc"] = Doc,
        ["TraitDecl.Fields"] = Members,
        ["TransitionArrow.Checks"] = Checks,
        ["TransitionArrow.Guard"] = Condition,
        // An arrow's source and a fact's head are patterns (#744 with #1241,
        // D16), binders only: they bind from the state and the fact.
        ["TransitionArrow.SourcePatterns"] = Pattern,
        ["TransitionArrow.WithUpdates"] = Rows,
        ["TransitionEntry.Arrows"] = Members,
        ["TransitionEntry.Clauses"] = "a clauses-only transition's clauses (#744, Q5): the decoration copies them onto the union's arrows before any pass types a value, so their positions are TransitionArrow.Checks and TransitionArrow.WithUpdates",
        ["TransitionEntry.Doc"] = Doc,
        ["TransitionEntry.HeadPattern"] = Pattern,
        ["TransitionEntry.OtherwiseRejects"] = "the error a guarded chain rejects with when no guard holds: its payload positions are CallExpr.Arguments, and no declaration types the error itself",
        ["TransitionEntry.Params"] = Members,
        ["TransitionsBlock.Entries"] = Members,
        ["TransitionsBlock.ForallBlocks"] = Rows,
        ["TransitionsBlock.Handles"] = Members,
        ["TransitionsBlock.InitRecord"] = "a record seed's assignments (#744, PR 4): each value is a FieldAssignment.Value, typed by the field it sets",
        ["HandlesGroup.Facts"] = Members,
        ["HandlesGroup.Union"] = Name,
        ["TransitionsBlock.Never"] = Members,
        ["TransitionsBlock.VerifyBlocks"] = Rows,
        ["TypeAliasDecl.BaseType"] = TypeSpelling,
        ["TypeAliasDecl.Checks"] = Checks,
        ["TypeAliasDecl.Doc"] = Doc,
        ["TypeAliasDecl.VerifyBlocks"] = Rows,
        ["TypeCasePattern.Type"] = TypeSpelling,
        ["TypeRef.TypeArgs"] = TypeSpelling,
        ["UnaryExpr.Operand"] = Operand,
        ["UnionDecl.Doc"] = Doc,
        ["UnionDecl.TypeCases"] = TypeSpelling,
        ["UnionDecl.Transitions"] = Members,
        ["UnionDecl.Variants"] = Members,
        ["UnionVariant.Doc"] = Doc,
        ["UnionVariant.Fields"] = Members,
        ["VerifyAssertion.Expected"] = Rows,
        ["VerifyBlock.Doc"] = Doc,
        ["VerifyExpectation.EmitsValues"] = "the events a row expects: compared against what the call emits, not against a declared slot",
        ["VerifyExpectation.PatternItems"] = Pattern,
        ["VerifyExpectation.RejectsValue"] = "the error a row expects: compared against what the call rejects with, not against a declared slot",
        ["VerifyExpectation.TaggedWith"] = "the tags a row expects: names, not values",
        ["VerifyPatternItem.Field"] = "an `is { … }` item's field: an assignment, whose value stands at FieldAssignment.Value, "
            + "where the typing pass judges it against the field's declared type (DeclaredSlotCompatibilityGridTests)",
        ["VerifyPatternItem.Predicate"] = Pattern,
        ["WhenHandler.Body"] = Statements,
        ["WithExpr.Assignments"] = Rows,
        ["WithExpr.Base"] = Operand,
    };

    /// <summary>
    /// The positions the analysis types and the emitter does not, each with
    /// why. A value only one owner types is the defect class of #1035: a value
    /// analysis refuses that would run, or one it accepts that the host refuses.
    /// </summary>
    private static readonly Dictionary<string, string> TypedOnlyByAnalysis = new(StringComparer.Ordinal)
    {
        ["FieldDecl.Default"] = "no parser production fills a field default and no emitter lowers one; "
            + "WalkStructureMembers checks it so the position is typed on the day the parser produces it",
    };

    /// <summary>The positions the emitter types and the analysis does not, each with why.</summary>
    private static readonly Dictionary<string, string> TypedOnlyByEmitter = new(StringComparer.Ordinal)
    {
        ["IndexedFieldAssignment.Value"] = "the value of an indexed path in a `with` update: the emitter "
            + "coerces it to the element it replaces, the typing pass judges its declaration "
            + "(DeclaredSlotCompatibilityGridTests), and CheckValue checks only single-segment paths",
        ["PathSegment.Index"] = "a map key inside an indexed path: the emitter coerces it to the map's key "
            + "type, the typing pass judges its declaration (DeclaredSlotCompatibilityGridTests), and "
            + "CheckValue compares no key against that type",
    };

    /// <summary>
    /// The derived gate of #1035: every position the AST declares is typed by
    /// both slot owners, typed by one and listed against it, or declined. A
    /// failure names a position nothing accounts for: a property the language
    /// added, or one an owner stopped reaching. Decide which owner types it and
    /// thread it there, or list it with the reason it holds no value a slot types.
    /// <para>
    /// <b>The population is the AST's own declaration of its positions.</b> A
    /// position is a property of an <see cref="AstNode"/> subtype whose type is a
    /// node or a list of nodes (<see cref="IlProbe.IsAstNodeEdge"/>), read by
    /// reflection over the compiler assembly, so a node kind or property the
    /// language adds joins it without an edit here. It is not read from
    /// <c>AstWalk.Children</c> or <c>ExpressionRootEnumerator</c>: both answer
    /// which children a walk descends into, and neither carries every
    /// declaration-level position a slot types, such as a field default.
    /// </para>
    /// <para>
    /// <b>The coverage is read from two owners' IL.</b>
    /// <see cref="IlProbe.AstPositionsReaching"/> follows each value from the AST
    /// getter it was read through to the first argument of the owner's slot
    /// entry: <c>NumericNarrowingAnalyzer.CheckValue</c> from <c>Analyze</c>, with
    /// the result-flow walk (<c>Binding/ResultFlow</c>) and the row pairing
    /// (the typing pass's row slots, <c>Typer.Rows</c>) it reads; and
    /// <c>ExpressionEmitter.EmitCoerced</c> / <c>EmitCoercedCore</c> from
    /// <c>CodeGenPipeline.EmitProject</c>. The walk over-approximates: a position
    /// that reaches the slot entry on any path counts as typed there.
    /// </para>
    /// </summary>
    [Fact]
    public void EveryValuePosition_IsTypedByItsSlotOwnerOrDeclined()
    {
        var (positions, _) = AstPositions();
        var analysis = PositionsTheAnalysisTypes();
        var emitter = PositionsTheEmitterTypes();

        var unaccounted = positions
            .Where(p => !(analysis.Contains(p) && emitter.Contains(p)))
            .Where(p => !UntypedPositions.ContainsKey(p)
                        && !TypedOnlyByAnalysis.ContainsKey(p)
                        && !TypedOnlyByEmitter.ContainsKey(p))
            .Select(p => $"{p} (analysis: {(analysis.Contains(p) ? "typed" : "untyped")}, "
                         + $"emitter: {(emitter.Contains(p) ? "typed" : "untyped")})")
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        Assert.True(unaccounted.Count == 0,
            "Value position(s) neither owner accounts for:\n  " + string.Join("\n  ", unaccounted)
            + "\nThread the slot through NumericNarrowingAnalyzer.CheckValue and ExpressionEmitter.EmitCoerced, "
            + "or list the position here with the reason it holds no value a slot types.");
    }

    /// <summary>
    /// The value positions: every position the AST declares that this class
    /// does not decline as holding no value a slot types. Other grids cross
    /// their rule against this set (<see cref="DeclaredSlotCompatibilityGridTests"/>).
    /// </summary>
    internal static IReadOnlyList<string> ValuePositions() =>
        [.. AstPositions().Positions.Where(p => !UntypedPositions.ContainsKey(p)).OrderBy(p => p, StringComparer.Ordinal)];

    /// <summary>
    /// Every entry still describes the owners: a declined position neither
    /// types, a one-owner position that owner alone types. A failure is a
    /// stale entry — the position is gone, or an owner has started or stopped
    /// typing it — and the entry must move or go.
    /// </summary>
    [Fact]
    public void EveryDeclinedPosition_IsStillUntypedAndStillExists()
    {
        var (positions, _) = AstPositions();
        var analysis = PositionsTheAnalysisTypes();
        var emitter = PositionsTheEmitterTypes();

        var stale = new List<string>();
        foreach (var name in UntypedPositions.Keys)
        {
            if (!positions.Contains(name)) stale.Add($"{name}: declined, and the AST no longer declares it");
            else if (analysis.Contains(name) || emitter.Contains(name))
                stale.Add($"{name}: declined, and {(analysis.Contains(name) ? "the analysis" : "the emitter")} now types it");
        }
        foreach (var name in TypedOnlyByAnalysis.Keys)
        {
            if (!positions.Contains(name)) stale.Add($"{name}: listed, and the AST no longer declares it");
            else if (!analysis.Contains(name) || emitter.Contains(name))
                stale.Add($"{name}: listed as typed by the analysis alone, and it is not");
        }
        foreach (var name in TypedOnlyByEmitter.Keys)
        {
            if (!positions.Contains(name)) stale.Add($"{name}: listed, and the AST no longer declares it");
            else if (!emitter.Contains(name) || analysis.Contains(name))
                stale.Add($"{name}: listed as typed by the emitter alone, and it is not");
        }

        Assert.True(stale.Count == 0,
            "Stale position entr(ies):\n  " + string.Join("\n  ", stale.OrderBy(s => s, StringComparer.Ordinal)));
    }

    /// <summary>
    /// The population is not empty, reflection refused no member that carries
    /// a node, and each owner's coverage names only positions the AST declares.
    /// A refused member is a node held in a shape this gate does not read as a
    /// position — a dictionary, a tuple, a field — and it would otherwise drop
    /// out of the population in silence.
    /// </summary>
    [Fact]
    public void ThePositionPopulation_IsNonEmptyAndRefusesNothing()
    {
        var (positions, refused) = AstPositions();

        Assert.True(positions.Count > 0, "Reflection over the AST found no value position.");
        Assert.True(refused.Count == 0,
            "AST member(s) carry a node in a shape the population does not read as a position:\n  "
            + string.Join("\n  ", refused));

        var analysis = PositionsTheAnalysisTypes();
        var emitter = PositionsTheEmitterTypes();
        Assert.True(analysis.Count > 0, "The analysis types no position: the IL walk read nothing.");
        Assert.True(emitter.Count > 0, "The emitter types no position: the IL walk read nothing.");

        var phantom = analysis.Concat(emitter).Where(p => !positions.Contains(p))
            .Distinct().OrderBy(p => p, StringComparer.Ordinal).ToList();
        Assert.True(phantom.Count == 0,
            "An owner types position(s) the population does not hold: " + string.Join(", ", phantom));
    }

    /// <summary>
    /// The IL walk sees a walk leave. Without the result-flow walk among the
    /// owners, the positions only that walk hands to <c>CheckValue</c> drop out
    /// of the analysis's coverage, so the gate above fails the day the slot
    /// owner stops routing a branching value through it. A walk that answered
    /// by name, rather than by following values, would keep them.
    /// </summary>
    [Fact]
    public void TheCoverageWalk_LosesThePositionsADroppedWalkSupplied()
    {
        var full = PositionsTheAnalysisTypes();
        var withoutResultFlow = AnalysisCoverage(includeResultFlow: false);

        var lost = full.Except(withoutResultFlow).OrderBy(p => p, StringComparer.Ordinal).ToList();
        Assert.Equal(["ExprStatement.Expression", "IfExpr.ElseBranch", "IfExpr.ThenBranch", "TableRow.Result"], lost);
    }

    /// <summary>
    /// The IL walk tells two modules' methods apart. A metadata token is
    /// unique within one module only, so a compiler method that shares the
    /// relay's token must not stand in for the relay: keyed by the token alone,
    /// the walk dropped the relay and the position it passes to the sink.
    /// </summary>
    [Fact]
    public void TheCoverageWalk_KeepsMethodsOfTwoModulesThatShareAToken()
    {
        const BindingFlags Statics = BindingFlags.NonPublic | BindingFlags.Static;
        var fixture = typeof(TokenCollisionFixture);
        var relay = fixture.GetMethod(nameof(TokenCollisionFixture.Relay), Statics)!;
        var twin = Compiler.ManifestModule.ResolveMethod(relay.MetadataToken)!;
        Assert.NotEqual(relay.Module, twin.Module);

        var reaching = IlProbe.AstPositionsReaching(
            [twin, fixture.GetMethod(nameof(TokenCollisionFixture.Entry), Statics)!],
            [twin.DeclaringType!, fixture],
            m => m.DeclaringType == fixture && m.Name == nameof(TokenCollisionFixture.Sink));

        Assert.Equal(["BinaryExpr.Left"], reaching);
    }

    private static class TokenCollisionFixture
    {
        internal static void Entry(Trulic.Compiler.Ast.BinaryExpr binary) => Relay(binary.Left);

        internal static void Relay(AstNode node) => Sink(node);

        internal static void Sink(AstNode node) => GC.KeepAlive(node);
    }

    [Fact]
    public void TheCoverageWalk_ReadsSelectorDataThroughAnotherSelector()
    {
        const BindingFlags Statics = BindingFlags.NonPublic | BindingFlags.Static;
        var fixture = typeof(SelectorDataFixture);
        var reaching = IlProbe.AstPositionsReaching(
            [fixture.GetMethod(nameof(SelectorDataFixture.Entry), Statics)!], [fixture],
            m => m.DeclaringType == fixture && m.Name == nameof(SelectorDataFixture.Sink));

        Assert.Equal(["TableRow.Result"], reaching);
    }

    private static class SelectorDataFixture
    {
        internal static void Entry(
            Trulic.Compiler.Ast.TableExpr table, Trulic.Compiler.Ast.MemberAccessExpr member)
        {
            var results = table.Rows.Select(row => row.Result).SelectMany(Single);
            // A leaked marker can make the walk treat this lookup as a call to Single.
            _ = results.Contains(member.Object);
            foreach (var result in results)
                Sink(result);
        }

        private static IEnumerable<AstNode> Single(AstNode value) => [value];

        internal static void Sink(AstNode node) => GC.KeepAlive(node);
    }

    private static readonly Assembly Compiler = typeof(SemanticAnalyzer).Assembly;

    private static Type CompilerType(string fullName) =>
        Compiler.GetType(fullName) ?? throw new InvalidOperationException($"{fullName} not found.");

    private static HashSet<string>? _analysisCoverage;
    private static HashSet<string>? _emitterCoverage;

    private static HashSet<string> PositionsTheAnalysisTypes() =>
        _analysisCoverage ??= AnalysisCoverage(includeResultFlow: true);

    private static HashSet<string> AnalysisCoverage(bool includeResultFlow)
    {
        var owner = CompilerType("Trulic.Compiler.Analysis.NumericNarrowingAnalyzer");
        var entries = owner.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.Name == "Analyze").ToList<MethodBase>();
        Assert.NotEmpty(entries);
        // A row's inputs reach the rule through the slots the typing pass
        // binds them to (TypedModule.RowSlotsOf): each input enters a RowSlot
        // there, and the rule reads it back off the slot.
        var typer = CompilerType("Trulic.Compiler.Analysis.Binding.Typer");
        var rowSlots = typer.GetMethods(BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(m => m.Name is "FunctionRowSlots" or "AliasRowSlots" or "TransitionRowSlots").ToList();
        Assert.Equal(3, rowSlots.Count);
        entries.AddRange(rowSlots);
        var owners = new List<Type>
        {
            owner,
            typer,
            CompilerType("Trulic.Compiler.Analysis.Binding.RowSlot"),
        };
        if (includeResultFlow) owners.Add(CompilerType("Trulic.Compiler.Analysis.Binding.ResultFlow"));
        Assert.Contains(owner.GetMethods(BindingFlags.NonPublic | BindingFlags.Static), m => m.Name == "CheckValue");
        return IlProbe.AstPositionsReaching(
            entries, owners, m => m.DeclaringType == owner && m.Name == "CheckValue");
    }

    private static HashSet<string> PositionsTheEmitterTypes()
    {
        if (_emitterCoverage is not null) return _emitterCoverage;
        var pipeline = CompilerType("Trulic.Compiler.CodeGen.CodeGenPipeline");
        var emitter = CompilerType("Trulic.Compiler.CodeGen.ExpressionEmitter");
        var entries = pipeline.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == "EmitProject").ToList();
        Assert.NotEmpty(entries);
        var owners = Compiler.GetTypes()
            .Where(t => t.Namespace == "Trulic.Compiler.CodeGen" && !t.IsNested)
            .Append(CompilerType("Trulic.Compiler.Analysis.Binding.ResultFlow"))
            .Append(CompilerType("Trulic.Compiler.Analysis.Binding.Typer"))
            .ToList();
        const BindingFlags Statics = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        Assert.Contains(emitter.GetMethods(Statics), m => m.Name == "EmitCoerced");
        Assert.Contains(emitter.GetMethods(Statics), m => m.Name == "EmitCoercedCore");
        return _emitterCoverage = IlProbe.AstPositionsReaching(
            entries, owners,
            m => m.DeclaringType == emitter && m.Name is "EmitCoerced" or "EmitCoercedCore");
    }

    /// <summary>
    /// Every node-carrying property the AST declares, named <c>Type.Property</c>,
    /// and every member that carries a node in a shape that is no position.
    /// </summary>
    private static (HashSet<string> Positions, List<string> Refused) AstPositions()
    {
        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var positions = new HashSet<string>(StringComparer.Ordinal);
        var refused = new List<string>();
        var nodeTypes = Compiler.GetTypes().Where(t => typeof(AstNode).IsAssignableFrom(t)).ToList();

        foreach (var clash in nodeTypes.GroupBy(t => t.Name).Where(g => g.Count() > 1))
            refused.Add($"{clash.Key}: {clash.Count()} node types share the name a position is keyed by");

        foreach (var type in nodeTypes)
        {
            foreach (var property in type.GetProperties(Declared))
            {
                if (property.GetIndexParameters().Length != 0) continue;
                if (IlProbe.IsAstNodeEdge(property.PropertyType))
                    positions.Add(IlProbe.PositionName(property));
                else if (MentionsANode(property.PropertyType, 0))
                    refused.Add($"{type.Name}.{property.Name}: {property.PropertyType}");
            }
            foreach (var field in type.GetFields(Declared))
            {
                if (field.Name.EndsWith(">k__BackingField", StringComparison.Ordinal)) continue;
                if (MentionsANode(field.FieldType, 0))
                    refused.Add($"{type.Name}.{field.Name} (a field): {field.FieldType}");
            }
        }
        return (positions, refused.OrderBy(r => r, StringComparer.Ordinal).ToList());
    }

    private static bool MentionsANode(Type type, int depth) =>
        depth <= 4
        && (typeof(AstNode).IsAssignableFrom(type)
            || (type.HasElementType && MentionsANode(type.GetElementType()!, depth + 1))
            || (type.IsGenericType && type.GetGenericArguments().Any(a => MentionsANode(a, depth + 1))));
}
