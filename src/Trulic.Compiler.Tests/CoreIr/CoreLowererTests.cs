using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CoreIr;

/// <summary>The core IR of analysis-clean modules: each domain construct lowered to explicit tests, bindings,
/// constructions and control flow, with every local a body binds unique by id.</summary>
public sealed partial class CoreLowererTests
{
    private const string Decisions = """
        module Core.Lowering

        error MathError {
          DivideByZero
          Bad(Why: String)
        }

        union Shape {
          Circle(Radius: Integer)
          Square(Side: Integer)
        }

        union Gate {
          Shut
          Ajar
          Locked(Code: Integer)
        }

        error GateError {
          WrongCode
          Jammed
        }

        shape Door {
          Status: Gate
          Seen: Integer

          transitions on Status {
            init { Status: Gate.Shut, Seen: 0 }
            Open(n: Integer): Shut => Ajar
              check n > 0 rejects GateError.Jammed
            Bump(n: Integer): Ajar => with { Seen: self.Seen + n }
            Lock(code: Integer) {
              Shut => Locked(code) when code > 0
              otherwise rejects GateError.WrongCode
            }

            verify "door" {
              Open(Door { Status: Gate.Shut, Seen: 0 }, 2) is { Status: Gate.Ajar, Seen: 0 }
              Open(Door { Status: Gate.Shut, Seen: 0 }, 0) rejects GateError.Jammed
              Bump(Door { Status: Gate.Ajar, Seen: 1 }, 2) is { Seen: 3 }
              Lock(Door { Status: Gate.Shut, Seen: 0 }, 4) is { Status: Gate.Locked { Code: 4 } }
              Lock(Door { Status: Gate.Shut, Seen: 0 }, 0) rejects GateError.WrongCode
              Lock(Door { Status: Gate.Ajar, Seen: 0 }, 4) rejects NotAllowed
            }
          }
        }

        pure Risky(n: Integer): Integer
          rejects MathError
          check n != 0 rejects MathError.DivideByZero
        {
          if (n < 0) {
            reject MathError.Bad("negative")
          }
          return n * 2

          verify "doubles" {
            (2) == 4
            (0) rejects MathError.DivideByZero
            (-3) rejects MathError.Bad
          }
        }

        pure Handle(n: Integer): Integer
        {
          return match Risky(n) {
            DivideByZero => -1
            Bad(why) => -2
            v => v
          }

          verify "handles" {
            (2) == 4
            (0) == -1
            (-3) == -2
          }
        }

        pure Area(s: Shape, scale: Option<Integer>): Integer
        {
          return match s {
            Circle(r) when r > 10 => r * r * 3
            Circle(r) => r * 3
            Square(side) => match scale {
              Some(k) => side * side * k
              None => side * side
            }
          }

          verify "area" {
            (Shape.Circle(11), None) == 363
            (Shape.Circle(2), None) == 6
            (Shape.Square(2), Some(3)) == 12
            (Shape.Square(2), None) == 4
          }
        }

        pure Shadow(x: Integer): Integer
        {
          let y = x + 1
          return match Some(y) {
            Some(x) => x
            None => x
          }

          verify "shadow" {
            (1) == 2
          }
        }

        pure Named(n: Integer): String
        {
          return match n {
            0 => "zero"
            1 => "one"
            _ => "many"
          }

          verify "named" {
            (0) == "zero"
            (1) == "one"
            (5) == "many"
          }
        }

        pure Fee(zip: String, subtotal: Decimal): Decimal
        {
          return table (zip, subtotal) {
            ("90210", _) => 15.00
            ("10001", >= 100.00) => 0.00
            ("10001", _) => 8.00
            (_, _) => 10.00
          }

          verify "fee" {
            ("90210", 1.00) == 15.00
            ("10001", 100.00) == 0.00
            ("10001", 1.00) == 8.00
            ("11111", 1.00) == 10.00
          }
        }

        pure Half(x: Decimal): Rational
        {
          return x / 2 rounded HalfEven to 2

          verify "half" {
            (1.25) == 0.62
          }
        }

        pure Widen(n: Integer): Decimal
        {
          return n

          verify "widen" {
            (2) == 2.0
          }
        }

        pure Twice(n: Integer): Integer
        {
          return n * 2

          verify "twice" {
            (2) == 4
          }
        }

        pure Quad(n: Integer): Integer
        {
          return n.Twice().Twice()

          verify "quad" {
            (2) == 8
          }
        }

        pure Prefixed(code: String): Boolean
        {
          return code.startsWith("INT-")

          verify "prefixed" {
            ("INT-1") == true
            ("X") == false
          }
        }

        shape Counter {
          Status: Gate
          Seen: Integer
        }

        pure Grow(d: Counter, n: Integer): Counter
        {
          return d with { Seen: d.Seen + n }

          verify "grow" {
            (Counter { Status: Gate.Shut, Seen: 1 }, 2) is { Seen: 3 }
          }
        }
        """;

    private const string Machines = """
        module Core.Machines

        error Fault {
          Blocked
        }

        union Gate {
          Open
          Closed

          transitions {
            init Open
            Go: Open => Closed
          }
        }

        shape Desk {
          Gate: Gate
          Problem: Fault
          Active: Boolean
          Moves: Integer

          transitions on Gate {
            init { Gate: Gate.Open, Problem: Fault.Blocked, Active: true, Moves: 0 }
            Go
              check Active rejects Problem
              with { Moves: Moves + 1 }

            verify "desk" {
              Go(Desk { Gate: Gate.Open, Problem: Fault.Blocked, Active: true, Moves: 0 }) is { Gate: Gate.Closed, Moves: 1 }
              Go(Desk { Gate: Gate.Open, Problem: Fault.Blocked, Active: false, Moves: 0 }) rejects Fault.Blocked
            }
          }
        }

        union Event {
          Added(Amount: Integer)
          Cleared
          Noted
        }

        shape Tally {
          Total: Integer
          Count: Integer

          transitions {
            init { Total: 0, Count: 0 }

            Event {
              Added evt: _ => with {
                Total: Total + evt.Amount,
                Count: Count + 1,
              }
              Cleared: _ => with { Total: 0 }
              Noted: _ => unchanged
            }

            verify "tally" {
              [Event.Added(2), Event.Added(3)] is { Total: 5, Count: 2 }
            }
          }
        }
        """;

    private const string Landings = """
        module Core.Landing

        error RadiusError {
          NotPositive
        }

        type RadiusKm: Integer
          check value > 0 rejects RadiusError.NotPositive

        shape Disc {
          Radius: Integer
          check Radius > 0 rejects RadiusError.NotPositive
        }

        pure Direct(n: Integer): RadiusKm rejects RadiusError
        {
          return RadiusKm(n)

          verify "direct" {
            (1) == 1
            (0) rejects RadiusError.NotPositive
          }
        }

        pure Nested(n: Integer): Integer rejects RadiusError
        {
          let r: RadiusKm = RadiusKm(n)
          return r.Value + 1

          verify "nested" {
            (1) == 2
            (0) rejects RadiusError.NotPositive
          }
        }

        pure Builds(n: Integer): Disc rejects RadiusError
        {
          return Disc { Radius: n }

          verify "builds" {
            (1) is { Radius: 1 }
            (0) rejects RadiusError.NotPositive
          }
        }

        pure Grows(d: Disc, n: Integer): Disc rejects RadiusError
        {
          return d with { Radius: d.Radius + n }

          verify "grows" {
            (Disc { Radius: 1 }, 1) is { Radius: 2 }
            (Disc { Radius: 1 }, -1) rejects RadiusError.NotPositive
          }
        }

        pure Guarded(n: Integer): Integer rejects RadiusError
          check RadiusKm(n).Value > 0 rejects RadiusError.NotPositive
        {
          return n

          verify "guarded" {
            (1) == 1
            (0) rejects RadiusError.NotPositive
          }
        }

        pure Free(n: Integer): Integer
        {
          return n + 1

          verify "free" {
            (1) == 2
          }
        }

        pure Throws(n: Integer): RadiusKm
        {
          return RadiusKm(n)

          verify "throws" {
            (1) == 1
          }
        }
        """;

    private static readonly Dictionary<string, CoreModule> Lowered = new(StringComparer.Ordinal);

    private static CoreModule Lower(string source)
    {
        lock (Lowered)
        {
            if (Lowered.TryGetValue(source, out var known))
                return known;
            var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
            Assert.Empty(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
            return Lowered[source] = CoreLowerer.Lower(result.Hir.Single());
        }
    }

    private static T Declaration<T>(CoreModule module, string name) where T : CoreDecl =>
        module.DeclarationsOf<T>().Single(declaration => declaration.Name == name);

    private static CoreFunction Function(string source, string name) => Declaration<CoreFunction>(Lower(source), name);

    private static CoreExpr Returned(CoreFunction function) =>
        Assert.IsType<CoreReturn>(function.Body!.Block.Statements[^1]).Value;

    private static string Locals(ImmutableArray<CoreLocal> locals) => string.Join(", ", locals.Select(CoreText.Of));

    [Fact]
    public void Match_LowersToOrderedGuardedBranches_ThatDestructurePayloads()
    {
        var area = Function(Decisions, "Area");

        Assert.Equal(
            "match (match#2 = s#0) { "
            + "match#2 is Shape.Circle let r#3 = match#2.Circle[0:Radius] when (r#3 > 10) => { ((r#3 * r#3) * 3) }; "
            + "match#2 is Shape.Circle let r#4 = match#2.Circle[0:Radius] => { (r#4 * 3) }; "
            + "match#2 is Shape.Square let side#5 = match#2.Square[0:Side] => { "
            + "match (match#6 = scale#1) { match#6 is Some let k#7 = match#6.value => { ((side#5 * side#5) * k#7) }; "
            + "match#6 is None => { (side#5 * side#5) } } } }",
            CoreText.Of(Returned(area)));
        Assert.Equal("s#0, scale#1, match#2, r#3, r#4, side#5, match#6, k#7", Locals(area.Locals));
        Assert.Equal(
            [CoreLocalKind.Parameter, CoreLocalKind.Parameter, CoreLocalKind.Scrutinee, CoreLocalKind.PatternBinder,
             CoreLocalKind.PatternBinder, CoreLocalKind.PatternBinder, CoreLocalKind.Scrutinee, CoreLocalKind.PatternBinder],
            area.Locals.Select(local => local.Kind));
        Assert.Equal("Integer", area.Locals[3].Type?.Name.Format());
        Assert.Equal([0, 1, 2], ((CoreDecision)Returned(area)).Branches.Select(branch => branch.SourceIndex));
    }

    [Fact]
    public void Match_BinderThatShadowsAParameter_TakesItsOwnLocal()
    {
        var shadow = Function(Decisions, "Shadow");

        Assert.Equal(
            "{ let y#1 = (x#0 + 1); return match (match#2 = Some(y#1)) { "
            + "match#2 is Some let x#3 = match#2.value => { x#3 }; match#2 is None => { x#0 } }; }",
            CoreText.Of(shadow.Body!.Block));
        Assert.Equal("x#0, y#1, match#2, x#3", Locals(shadow.Locals));
    }

    [Fact]
    public void Match_OnLiterals_TestsEquality_AndAWildcardArmIsTheDefault()
    {
        var decision = Assert.IsType<CoreDecision>(Returned(Function(Decisions, "Named")));

        Assert.Equal("match (match#1 = n#0) { match#1 == 0 => { zero }; match#1 == 1 => { one }; _ => { many } }", CoreText.Of(decision));
        Assert.Equal([false, false, true], decision.Branches.Select(branch => branch.IsDefault));
        Assert.Null(decision.Handled);
    }

    [Fact]
    public void Match_OverARejectingCall_DispatchesOnTheResult_BeforeTheKind()
    {
        var decision = Assert.IsType<CoreDecision>(Returned(Function(Decisions, "Handle")));

        Assert.Equal(
            "match (match#1 = Risky(n#0)) { "
            + "match#1 is error && match#1.error is MathError.DivideByZero => { (-1) }; "
            + "match#1 is error && match#1.error is MathError.Bad let why#2 = match#1.error.Bad[0:Why] => { (-2) }; "
            + "match#1 is ok let v#3 = match#1.ok => { v#3 } }",
            CoreText.Of(decision));
        var handling = Assert.IsType<CoreHandling>(decision.Handled);
        Assert.Equal("Integer", handling.Success?.Name.Format());
        Assert.Equal("MathError", handling.Errors?.Name.Format());
        Assert.Equal(["DivideByZero", "Bad"], handling.Kinds.ToArray());
        Assert.False(handling.SubjectEmits);
    }

    [Fact]
    public void Table_LowersToOneScrutineePerColumn_AndCellTestsPerRow()
    {
        var decision = Assert.IsType<CoreDecision>(Returned(Function(Decisions, "Fee")));

        Assert.Equal(CoreDecisionKind.Table, decision.Kind);
        Assert.Equal(
            "table (column0#2 = zip#0, column1#3 = subtotal#1) { column0#2 == 90210 => 15.00; "
            + "column0#2 == 10001 && column1#3 >= 100.00 => 0.00; column0#2 == 10001 => 8.00; _ => 10.00 }",
            CoreText.Of(decision));
        Assert.Equal([false, false, false, true], decision.Branches.Select(branch => branch.IsDefault));
        var compare = Assert.IsType<CoreCompareTest>(Assert.IsType<CoreAll>(decision.Branches[1].Test).Tests[1]);
        Assert.Equal(CoreNumericMode.Decimal, compare.Mode);
    }

    [Fact]
    public void Rounding_Conversion_AndCalls_AreExplicitNodes()
    {
        var rounding = Assert.IsType<CoreRounding>(Returned(Function(Decisions, "Half")));
        Assert.Equal((CoreRoundingMode.HalfEven, 2, (CoreExpr?)null), (rounding.Mode, rounding.DecimalPlaces, rounding.Increment));
        var division = Assert.IsType<CoreBinary>(rounding.Operand);
        Assert.Equal((CoreBinaryOperator.Divide, CoreNumericMode.Rational), (division.Operator, division.Mode));

        var widen = Assert.IsType<CoreConversion>(Returned(Function(Decisions, "Widen")));
        Assert.Equal(new BoundConversionKind.Widen("Integer", "Decimal"), widen.Conversion);
        Assert.Equal("convert(n#0 -> Decimal)", CoreText.Of(widen));

        var quad = Assert.IsType<CoreCall>(Returned(Function(Decisions, "Quad")));
        Assert.Equal("Twice(Twice(n#0))", CoreText.Of(quad));
        Assert.Equal(CoreCallForm.Receiver, quad.Form);
        Assert.Equal(new BoundDeclarationSymbol("Core.Lowering", "Twice"), quad.Target);

        var prefixed = Assert.IsType<CoreIntrinsicCall>(Returned(Function(Decisions, "Prefixed")));
        Assert.Equal("!startsWith(code#0, INT-)", CoreText.Of(prefixed));
        Assert.Equal((CoreCallForm.Receiver, "String"), (prefixed.Form, prefixed.Owner?.Name.Format()));
        Assert.False(prefixed.IsTemporal);
    }

    [Fact]
    public void With_IsAnExplicitCopy_ThatNamesTheFieldsItKeeps()
    {
        var update = Assert.IsType<CoreRecordUpdate>(Returned(Function(Decisions, "Grow")));

        Assert.Equal("d#0 with { Seen: (d#0.Seen + n#1) } keeps [Status]", CoreText.Of(update));
        Assert.Equal("Integer", update.Updates.Single().FieldType?.Name.Format());
        Assert.Equal(CoreCheckFailure.None, update.Recheck.Failure);
    }

    [Fact]
    public void Transitions_LowerToOperations_WithSourceTests_Guards_Checks_AndExplicitNextStates()
    {
        var machine = Declaration<CoreShape>(Lower(Decisions), "Door").Transitions!;

        Assert.Equal(("Status", "Gate", false), (machine.TargetField, machine.StateType?.Name.Format(), machine.Decorating));
        Assert.Equal("Door { Status: Gate.Shut, Seen: 0 }", CoreText.Of(machine.Init!.Record!));
        Assert.Equal(
            [
                "Open(self#0, n#1): self#0.Status is Gate.Shut check (n#1 > 0) else GateError.Jammed => self#0 with { Status: Gate.Ajar } keeps [Seen]",
                "Bump(self#0, n#1): self#0.Status is Gate.Ajar => self#0 with { Seen: (self#0.Seen + n#1) } keeps [Status]",
                "Lock(self#0, code#1): self#0.Status is Gate.Shut when (code#1 > 0) => self#0 with { Status: Gate.Locked(Code: code#1) } keeps [Seen]",
            ],
            machine.Operations.Select(Operation));
        var @lock = machine.Operations[2];
        Assert.Equal("GateError.WrongCode", CoreText.Of(@lock.OtherwiseRejects!));
        Assert.Equal(["Shut"], @lock.OtherwiseSources.ToArray());
        Assert.All(machine.Operations, operation => Assert.Equal(CoreOperationKind.Transition, operation.Kind));
        Assert.EndsWith("NotAllowed", CoreText.Of(machine.Verify.Single().Rows[^1].Expectation.Rejects!), StringComparison.Ordinal);
    }

    [Fact]
    public void DecoratingTransitions_DelegateToTheUnionsTransition_ThenApplyTheirClauses()
    {
        var module = Lower(Machines);
        var desk = Declaration<CoreShape>(module, "Desk").Transitions!;

        Assert.True(desk.Decorating);
        var go = Assert.Single(desk.Operations);
        Assert.Equal("Gate.Go(self#0.Gate)", CoreText.Of(go.Delegation!.Call));
        Assert.Equal("moved#1", CoreText.Of(go.Delegation.Moved));
        Assert.Equal(
            "Go(self#0): _ check self#0.Active else self#0.Problem => self#0 with { Gate: moved#1, Moves: (self#0.Moves + 1) } keeps [Problem, Active]",
            Operation(go));

        var gate = Declaration<CoreUnion>(module, "Gate").Transitions!;
        Assert.Equal(("Open", (string?)null), (gate.Init!.State, gate.TargetField));
        Assert.Equal("Go(self#0): self#0 is Gate.Open => Gate.Closed", Operation(Assert.Single(gate.Operations)));
    }

    /// <summary>A module bound via <see cref="HirBinder"/> lowers each
    /// decorating transition with the clauses the written block gives it.</summary>
    [Fact]
    public void DecoratingTransitions_OfABoundModule_KeepTheirClauses()
    {
        var parsed = TrulicParser.Parse(Machines);
        var module = CoreLowerer.Lower(HirBinder.Bind(parsed, [parsed]));
        var go = Assert.Single(Declaration<CoreShape>(module, "Desk").Transitions!.Operations);

        Assert.Equal(Operation(Assert.Single(Declaration<CoreShape>(Lower(Machines), "Desk").Transitions!.Operations)), Operation(go));
        Assert.Equal(
            "Go(self#0): _ check self#0.Active else self#0.Problem => self#0 with { Gate: moved#1, Moves: (self#0.Moves + 1) } keeps [Problem, Active]",
            Operation(go));
    }

    [Fact]
    public void Facts_DispatchOnTheFactsCase_AndBindTheFact()
    {
        var tally = Declaration<CoreShape>(Lower(Machines), "Tally").Transitions!;

        var dispatch = Assert.Single(tally.Facts);
        Assert.Equal("Event", dispatch.Union?.Name.Format());
        Assert.Equal(
            [
                "fact#1 is Event.Added let evt#2 = (fact#1 as Event.Added) | Added(self#0): _ => self#0 with { Total: (self#0.Total + evt#2.Amount), Count: (self#0.Count + 1) } keeps []",
                "fact#1 is Event.Cleared | Cleared(self#0): _ => self#0 with { Total: 0 } keeps [Count]",
                "fact#1 is Event.Noted | Noted(self#0): _ => self#0",
            ],
            dispatch.Handlers.Select(handler =>
                $"{CoreText.Of(handler.Head)}{string.Concat(handler.Bindings.Select(binding => $" let {CoreText.Of(binding)}"))} | {Operation(handler.Operation)}"));
        Assert.All(dispatch.Handlers, handler => Assert.Equal(CoreOperationKind.Fact, handler.Operation.Kind));
        Assert.True(dispatch.Handlers[2].Operation.Arms.Single().Unchanged);
    }

    [Fact]
    public void RecordChecks_ReadFieldsOfTheValueBeingChecked()
    {
        var disc = Declaration<CoreShape>(Lower(Landings), "Disc");

        var check = disc.Checks.Single();
        Assert.Equal("(self.Radius > 0)", CoreText.Of(check.Condition));
        Assert.Equal("NotPositive", Assert.IsType<CoreCaseConstruct>(check.Rejects).Case);
        Assert.Empty(disc.Locals);
    }

    /// <summary>A check reads a field through a dotted path, and a receiver call written as one dotted name takes the
    /// value every part but the last names as its receiver, however many parts it has.</summary>
    [Fact]
    public void RecordChecks_ReadFieldsThroughDottedPathsAndDottedReceiverCalls()
    {
        const string source = """
            module Core.DottedChecks

            error Bad {
              Odd
            }

            shape Box {
              Value: Integer
            }

            shape Outer {
              Name: String
              Count: Integer
              Inner: Box
              check Name.Length > 0 rejects Bad.Odd
              check Count.mod(2) == 0 rejects Bad.Odd
              check Name.Length.mod(2) == 0 rejects Bad.Odd
              check Inner.Value.mod(3) == 0 rejects Bad.Odd
            }
            """;
        var outer = Declaration<CoreShape>(Lower(source), "Outer");

        Assert.Equal(
            ["(self.Name.!Length > 0)", "(!mod(self.Count, 2) == 0)", "(!mod(self.Name.!Length, 2) == 0)", "(!mod(self.Inner.Value, 3) == 0)"],
            outer.Checks.Select(check => CoreText.Of(check.Condition)));
    }

    /// <summary>The flag comes from the lowered form alone and agrees with the landing catches the emitter writes for
    /// the same module.</summary>
    [Fact]
    public void NeedsLandingCatch_HoldsExactlyWhereALandingRejectsThroughTheCaller()
    {
        var module = Lower(Landings);

        Assert.Equal(
            [
                ("Direct", false, true), ("Nested", false, true), ("Builds", false, true), ("Grows", false, true),
                ("Guarded", true, false), ("Free", false, false), ("Throws", false, false),
            ],
            module.DeclarationsOf<CoreFunction>().Select(function =>
                (function.Name, function.ChecksNeedLandingCatch, function.Body!.NeedsLandingCatch)));

        var emitted = string.Concat(CodeGenPipeline.EmitProject([TrulicParser.Parse(Landings)], ["landing.trulic"]).Select(source => source.SourceText));
        var catches = Regex.Matches(emitted, Regex.Escape($"catch ({EmittedTypeNames.LandingRejectionException} __landing)")).Count;
        Assert.Equal(5, catches);

        Assert.Equal(
            "create(RadiusKm, n#0, RejectsToCaller)", CoreText.Of(Returned(Function(Landings, "Direct"))));
        Assert.Equal(
            "create(RadiusKm, n#0, Throws)", CoreText.Of(Returned(Function(Landings, "Throws"))));
        Assert.Equal(
            "Disc { Radius: n#0 } recheck RejectsToCaller", CoreText.Of(Returned(Function(Landings, "Builds"))));
        Assert.Equal(["RadiusError.NotPositive"], Assert.IsType<CoreRecordUpdate>(Returned(Function(Landings, "Grows"))).Recheck.AcceptedKinds.ToArray());
    }

    /// <summary>A record pattern that names a case of the union it meets tests the case before it reads the case's
    /// fields, bare, below <c>Some</c>, and over an instance of a generic union.</summary>
    [Fact]
    public void RecordPatternOfACase_TestsTheCase_BeforeItReadsThePayload()
    {
        const string source = """
            module Core.CaseRecords

            union Shape {
              Circle(Radius: Integer)
              Rect(W: Integer, H: Integer)
            }

            union Box<T> {
              Wide(W: T)
              Empty
            }

            pure Area(s: Shape): Integer
            {
              return match s {
                Rect { W: w, H: h } => w * h
                Circle(r) => r
              }

              verify "area" {
                (Shape.Rect { W: 2, H: 3 }) == 6
                (Shape.Circle(2)) == 2
              }
            }

            pure Big(s: Option<Shape>): Integer
            {
              return match s {
                Some(Circle { Radius: >= 10 }) => 1
                Some(_) => 2
                None => 0
              }

              verify "big" {
                (Some(Shape.Circle(20))) == 1
                (Some(Shape.Rect { W: 2, H: 3 })) == 2
                (None) == 0
              }
            }

            pure Unbox(b: Box<Integer>): Integer
            {
              return match b {
                Wide { W: > 3 } => 1
                _ => 0
              }

              verify "unbox" {
                (Box.Wide(4)) == 1
                (Box.Empty) == 0
              }
            }
            """;

        string FirstBranch(string name) =>
            CoreText.Of(((CoreDecision)Returned(Function(source, name))).Branches[0]);

        Assert.Equal(
            "match#1 is Shape.Rect let w#2 = match#1.Rect[0:W] let h#3 = match#1.Rect[1:H] => { (w#2 * h#3) }",
            FirstBranch("Area"));
        Assert.Equal(
            "match#1 is Some && match#1.value is Shape.Circle && match#1.value.Circle[0:Radius] >= 10 => { 1 }",
            FirstBranch("Big"));
        Assert.Equal("match#1 is Box.Wide && match#1.Wide[0:W] > 3 => { 1 }", FirstBranch("Unbox"));
    }

    /// <summary>A <c>match</c> over a civil conversion takes its rejections in a fact handler as in a function: its
    /// decision tests the result before the kind, and its binder takes the success value.</summary>
    [Theory]
    [InlineData("function")]
    [InlineData("fact")]
    public void MatchOverACivilConversion_TakesItsRejections_InEveryHost(string host)
    {
        const string arms = """
            SkippedByDaylightSaving => Instant("1999-01-01T00:00:00Z")
                    AmbiguousByDaylightSaving => Instant("1999-01-01T00:00:00Z")
                    v => v
            """;
        var source = host == "function"
            ? $$"""
                module Core.Civil

                pure Seen(at: LocalDateTime): Instant
                {
                  return match at.at(Zone.Of("Europe/Stockholm")) {
                    {{arms}}
                  };

                  verify "answers" {
                    (LocalDateTime("2026-01-15T10:00:00")) == Instant("2026-01-15T09:00:00Z")
                  }
                }
                """
            : $$"""
                module Core.Civil

                shape Seen {
                  Last: Instant

                  transitions {
                    init { Last: Instant("1999-01-01T00:00:00Z") }

                    Ev {
                      Tick evt: _ => with {
                        Last: match evt.At.at(Zone.Of("Europe/Stockholm")) {
                          {{arms}}
                        }
                      }
                    }

                    verify "answers" {
                      [Ev.Tick { At: LocalDateTime("2026-01-15T10:00:00") }] is { Last: Instant("2026-01-15T09:00:00Z") }
                    }
                  }
                }

                union Ev {
                  Tick(At: LocalDateTime)
                }
                """;

        var decision = Assert.Single(CoreWalk.DescendantsAndSelf(Lower(source)).OfType<CoreDecision>());

        Assert.NotNull(decision.Handled);
        Assert.Equal(
            [
                "match#{0} is error && match#{0}.error is DaylightSavingFault.SkippedByDaylightSaving",
                "match#{0} is error && match#{0}.error is DaylightSavingFault.AmbiguousByDaylightSaving",
                "match#{0} is ok",
            ],
            decision.Branches.Select(branch => CoreText.Of(branch.Test).Replace(
                $"match#{decision.Scrutinees[0].Local.Id}", "match#{0}", StringComparison.Ordinal)));
        Assert.Equal("v", Assert.Single(decision.Branches[2].Bindings).Local.SourceName);
        Assert.IsType<CoreResultValue>(decision.Branches[2].Bindings[0].Value);
    }

    /// <summary>A record pattern over a kind of a built-in error union, such as the <c>Unexpected</c> fault an extern
    /// call answers, tests the kind before it reads the kind's fields.</summary>
    [Fact]
    public void RecordPatternOfABuiltInKind_TestsTheKind_BeforeItReadsItsFields()
    {
        const string library = """
            extern module Core.Ext impl "Ext.impl.cs"

            /// Doubles a number in the host.
            public extern Plain(n: Integer): Integer
            """;
        const string app = """
            module Core.App

            import Core.Ext

            pure Host(n: Integer): Integer
            {
              return match Plain(n) {
                Unexpected { Extern: ext, ExceptionType: kind, Detail: detail } => -9
                v => v
              }

              verify "answers" {
                (2) == 4
              }
            }
            """;
        var result = SemanticAnalyzer.Analyze([TrulicParser.Parse(library), TrulicParser.Parse(app)]);
        Assert.Empty(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var host = CoreLowerer.Lower(result.Hir[1]).DeclarationsOf<CoreFunction>().Single();
        var decision = Assert.IsType<CoreDecision>(Returned(host));

        Assert.Equal(
            "match#1 is error && match#1.error is ExternFault.Unexpected",
            CoreText.Of(decision.Branches[0].Test));
        Assert.Equal(
            ["match#1.error.Unexpected[-1:Extern]", "match#1.error.Unexpected[-1:ExceptionType]", "match#1.error.Unexpected[-1:Detail]"],
            decision.Branches[0].Bindings.Select(binding => CoreText.Of(binding.Value)));
    }

    /// <summary>A function owns a call spelled like an alias of its module, so the call is no alias construction.</summary>
    [Fact]
    public void ACallOfAFunctionNamedLikeAnAlias_LowersToTheFunctionCall()
    {
        const string source = """
            module Core.Spelling
            type Marker: String

            pure Marker(value: String): String
            {
              return "function:" + value

              verify "function" { ("x") == "function:x" }
            }

            pure Use(): String
            {
              return Marker("x")

              verify "call" { () == "function:x" }
            }
            """;

        var call = Assert.IsType<CoreCall>(Returned(Function(source, "Use")));
        Assert.Equal(("Marker", "Core.Spelling"), (call.Name, call.Target!.Module));
    }

    [Fact]
    public void LocalIds_AreUniqueAndDense_InEveryBodyAndOperation()
    {
        foreach (var module in new[] { Lower(Decisions), Lower(Machines), Lower(Landings) })
        {
            var owners = module.DeclarationsOf<CoreFunction>().Select(function => function.Locals)
                .Concat(module.Declarations.Select(StateMachineOf).OfType<CoreStateMachine>()
                    .SelectMany(machine => machine.Operations.Concat(machine.Facts.SelectMany(dispatch => dispatch.Handlers.Select(h => h.Operation))))
                    .Select(operation => operation.Locals));
            Assert.All(owners, locals => Assert.Equal(Enumerable.Range(0, locals.Length), locals.Select(local => local.Id)));
        }
    }

    [Fact]
    public void Lowering_KeepsTheSourceSpanOfEachNode()
    {
        var area = Function(Decisions, "Area");
        var decision = (CoreDecision)Returned(area);

        Assert.Equal((82, 10), (decision.Origin.Location.Line, decision.Origin.Location.Column));
        Assert.Equal((83, 5), (decision.Branches[0].Origin.Location.Line, decision.Branches[0].Origin.Location.Column));
        Assert.Equal(83, decision.Branches[0].Guard!.Origin.Location.Line);
    }

    [Fact]
    public void NestedAndIndexedWith_RecheckByThrowing_InBothFunctionsAndTransitions()
    {
        const string source = """
            module Core.NestedWith

            error AddressError {
              Blank
              BadBackup
            }

            shape Address {
              City: String
              Zip: String

              check City != "" rejects AddressError.Blank
            }

            type VerifiedAddress: Address
              check value.Zip != "" rejects AddressError.BadBackup

            type PrimaryAddress: VerifiedAddress
              check value.City != "Unknown" rejects AddressError.Blank

            union Mode {
              Open
              Closed
            }

            shape Person {
              Home: Address
              Backup: PrimaryAddress
              Stops: List<Address>
            }

            shape Courier {
              Mode: Mode
              Home: Address

              transitions on Mode {
                init { Mode: Mode.Open, Home: Address { City: "Oslo", Zip: "0150" } }
                Move(city: String): Open => Closed with { Home.City: city }
              }
            }

            pure MoveHome(p: Person, city: String): Person
              rejects AddressError
            {
              return p with { Home.City: city }

              verify "ok" {
                (Person { Home: Address { City: "A", Zip: "1" }, Backup: Address { City: "B", Zip: "2" }, Stops: [Address { City: "C", Zip: "3" }] }, "Oslo") is { Home: Address { City: "Oslo", Zip: "1" } }
              }
            }

            pure MoveBackup(p: Person, city: String): Person
              rejects AddressError
            {
              return p with { Backup.City: city }

              verify "ok" {
                (Person { Home: Address { City: "A", Zip: "1" }, Backup: Address { City: "B", Zip: "2" }, Stops: [Address { City: "C", Zip: "3" }] }, "Oslo") is { Backup: Address { City: "Oslo", Zip: "2" } }
              }
            }

            pure MoveStop(p: Person, city: String): Person
              rejects AddressError
            {
              return p with { Stops[0].City: city }

              verify "ok" {
                (Person { Home: Address { City: "A", Zip: "1" }, Backup: Address { City: "B", Zip: "2" }, Stops: [Address { City: "C", Zip: "3" }] }, "Oslo") is { Stops: [Address { City: "Oslo", Zip: "3" }] }
              }
            }
            """;
        var module = Lower(source);

        var moveHome = Declaration<CoreFunction>(module, "MoveHome");
        Assert.False(moveHome.Body!.NeedsLandingCatch);
        var homeOuter = Assert.IsType<CoreRecordUpdate>(Returned(moveHome));
        Assert.Equal(CoreCheckFailure.None, homeOuter.Recheck.Failure);
        var homeInner = Assert.IsType<CoreRecordUpdate>(homeOuter.Updates.Single().Value);
        Assert.Equal(CoreCheckFailure.Throws, homeInner.Recheck.Failure);
        Assert.Equal(["Zip"], homeInner.Copied.ToArray());

        var moveBackup = Declaration<CoreFunction>(module, "MoveBackup");
        Assert.False(moveBackup.Body!.NeedsLandingCatch);
        var backupOuter = Assert.IsType<CoreRecordUpdate>(Returned(moveBackup));
        var backupLanding = Assert.IsType<CoreLanding>(backupOuter.Updates.Single().Value);
        Assert.Equal("PrimaryAddress", backupLanding.Type?.Name.Format());
        Assert.Equal(["VerifiedAddress", "PrimaryAddress"], backupLanding.Aliases.Select(a => a.Alias).ToArray());
        Assert.Equal(CoreCheckFailure.Throws, backupLanding.Failure);
        var backupToAlias = Assert.IsType<CoreConversion>(backupLanding.Operand);
        Assert.Equal(new BoundConversionKind.ToAlias(2), backupToAlias.Conversion);
        var backupInner = Assert.IsType<CoreRecordUpdate>(backupToAlias.Operand);
        Assert.Equal(CoreCheckFailure.Throws, backupInner.Recheck.Failure);
        Assert.Equal(new BoundConversionKind.ToBase(2), Assert.IsType<CoreConversion>(backupInner.Receiver).Conversion);

        var moveStop = Declaration<CoreFunction>(module, "MoveStop");
        Assert.False(moveStop.Body!.NeedsLandingCatch);
        var stopOuter = Assert.IsType<CoreRecordUpdate>(Returned(moveStop));
        var stopBlock = Assert.IsType<CoreBlock>(stopOuter.Updates.Single().Value);
        var stopList = Assert.IsType<CoreListUpdate>(stopBlock.Result);
        var stopInner = Assert.IsType<CoreRecordUpdate>(stopList.Value);
        Assert.Equal(CoreCheckFailure.Throws, stopInner.Recheck.Failure);

        var courier = Declaration<CoreShape>(module, "Courier").Transitions!;
        var moveOp = Assert.Single(courier.Operations);
        var arrowUpdate = Assert.IsType<CoreRecordUpdate>(moveOp.Arms.Single().NextState);
        var arrowInner = Assert.IsType<CoreRecordUpdate>(arrowUpdate.Updates.Single(u => u.Field == "Home").Value);
        Assert.Equal(CoreCheckFailure.Throws, arrowInner.Recheck.Failure);

        var emitted = string.Concat(CodeGenPipeline.EmitProject([TrulicParser.Parse(source)], ["nested.trulic"]).Select(s => s.SourceText));
        Assert.DoesNotContain($"catch ({EmittedTypeNames.LandingRejectionException} __landing)", emitted, StringComparison.Ordinal);
    }

    [Fact]
    public void WithOnCaseBinder_ListsKeptPayloadFields()
    {
        const string source = """
            module Core.CaseWith

            union Light {
              Green(Level: Integer, Label: String)
              Red
            }

            pure Brighten(light: Light): Light
            {
              return match light {
                Green g => g with { Level: 2 },
                Red => Light.Red
              }

              verify "ok" {
                (Light.Green { Level: 1, Label: "go" }) == Light.Green { Level: 2, Label: "go" }
              }
            }
            """;
        var decision = Assert.IsType<CoreDecision>(Returned(Function(source, "Brighten")));
        var block = Assert.IsType<CoreBlock>(decision.Branches[0].Body);
        var inner = block.Result is CoreConversion conversion ? conversion.Operand : block.Result;
        var update = Assert.IsType<CoreRecordUpdate>(inner);
        Assert.Equal(["Label"], update.Copied.ToArray());
        Assert.Equal("Level", update.Updates.Single().Field);
    }

    [Fact]
    public void MapAndAliasedCollectionWith_LowerToMapUpdateAndExplicitAliasLanding()
    {
        const string source = """
            module Core.CollectionWith

            error BucketError {
              Neg
              Empty
            }

            shape Bucket {
              Count: Integer
              Tag: String

              check Count >= 0 rejects BucketError.Neg
            }

            type Buckets: List<Bucket>
              check value.Length > 0 rejects BucketError.Empty

            shape Store {
              Named: Map<String, Bucket>
              Ordered: Buckets
            }

            pure BumpNamed(store: Store, count: Integer): Store
            {
              return store with { Named["a"].Count: count }

              verify "ok" {
                (Store { Named: Map { "a": Bucket { Count: 1, Tag: "x" } }, Ordered: [Bucket { Count: 1, Tag: "x" }] }, 2) is { Named: Map { "a": Bucket { Count: 2, Tag: "x" } } }
              }
            }

            pure BumpOrdered(store: Store, count: Integer): Store
            {
              return store with { Ordered[0].Count: count }

              verify "ok" {
                (Store { Named: Map { "a": Bucket { Count: 1, Tag: "x" } }, Ordered: [Bucket { Count: 1, Tag: "x" }] }, 2) is { Ordered: [Bucket { Count: 2, Tag: "x" }] }
              }
            }
            """;
        var module = Lower(source);

        var namedOuter = Assert.IsType<CoreRecordUpdate>(Returned(Declaration<CoreFunction>(module, "BumpNamed")));
        var namedBlock = Assert.IsType<CoreBlock>(namedOuter.Updates.Single().Value);
        var mapUpdate = Assert.IsType<CoreMapUpdate>(namedBlock.Result);
        Assert.Equal("Map<String, Bucket>", mapUpdate.Type?.Name.Format());
        var mapInner = Assert.IsType<CoreRecordUpdate>(mapUpdate.Value);
        Assert.Equal("Bucket", mapInner.Type?.Name.Format());
        Assert.Equal(["Tag"], mapInner.Copied.ToArray());
        Assert.Equal(CoreCheckFailure.Throws, mapInner.Recheck.Failure);

        var orderedOuter = Assert.IsType<CoreRecordUpdate>(Returned(Declaration<CoreFunction>(module, "BumpOrdered")));
        var orderedBlock = Assert.IsType<CoreBlock>(orderedOuter.Updates.Single().Value);
        var landing = Assert.IsType<CoreLanding>(orderedBlock.Result);
        Assert.Equal("Buckets", landing.Type?.Name.Format());
        Assert.Equal(CoreCheckFailure.Throws, landing.Failure);
        var toAlias = Assert.IsType<CoreConversion>(landing.Operand);
        Assert.Equal(new BoundConversionKind.ToAlias(1), toAlias.Conversion);
        var listUpdate = Assert.IsType<CoreListUpdate>(toAlias.Operand);
        Assert.Equal("List<Bucket>", listUpdate.Type?.Name.Format());
        var colLet = Assert.IsType<CoreLet>(Assert.Single(orderedBlock.Statements));
        var unwrapped = Assert.IsType<CoreConversion>(colLet.Value);
        Assert.IsType<BoundConversionKind.ToBase>(unwrapped.Conversion);
        var listInner = Assert.IsType<CoreRecordUpdate>(listUpdate.Value);
        Assert.Equal("Bucket", listInner.Type?.Name.Format());
        Assert.Equal(["Tag"], listInner.Copied.ToArray());
        Assert.Equal(CoreCheckFailure.Throws, listInner.Recheck.Failure);
    }

    [Fact]
    public void MultiOwnerAliasMatch_UnwrapsRejectionKindBeforeCaseTests()
    {
        const string source = """
            module Core.MultiOwnerAlias

            error LowError {
              TooLow
            }

            error HighError {
              TooHigh
            }

            type Score: Integer
              check value >= 0 rejects LowError.TooLow
              check value <= 100 rejects HighError.TooHigh

            pure Clamp(n: Integer): Integer
            {
              return match Score(n) {
                TooLow => 0,
                TooHigh => 100,
                v => v
              }

              verify "ok" {
                (-1) == 0
                (101) == 100
                (50) == 50
              }
            }
            """;
        var decision = Assert.IsType<CoreDecision>(Returned(Function(source, "Clamp")));
        Assert.NotNull(decision.Handled);
        Assert.Equal(2, decision.Handled!.Owners.Length);
        Assert.Equal<string?>(["LowError", "HighError"], decision.Handled.Owners.Select(o => o.Errors?.Name.Head));

        var lowAll = Assert.IsType<CoreAll>(decision.Branches[0].Test);
        var lowCase = Assert.IsType<CoreCaseTest>(lowAll.Tests[1]);
        var lowKind = Assert.IsType<CoreRejectionKind>(lowCase.Value);
        Assert.IsType<CoreResultError>(lowKind.Rejection);
        Assert.Equal(("LowError", "TooLow"), (lowCase.Owner?.Name.Head, lowCase.Case));

        var highAll = Assert.IsType<CoreAll>(decision.Branches[1].Test);
        var highCase = Assert.IsType<CoreCaseTest>(highAll.Tests[1]);
        var highKind = Assert.IsType<CoreRejectionKind>(highCase.Value);
        Assert.IsType<CoreResultError>(highKind.Rejection);
        Assert.Equal(("HighError", "TooHigh"), (highCase.Owner?.Name.Head, highCase.Case));
    }

    [Fact]
    public void TypeUnionCaseBinder_NarrowsHeldValue()
    {
        const string source = """
            module Core.TypeUnionBinder

            shape Card {
              Number: String
            }

            union Pay(Card, Integer)

            pure Label(pay: Pay): String
            {
              return match pay {
                Card c => c.Number,
                Integer n => "int"
              }

              verify "ok" {
                (Card { Number: "4111" }) == "4111"
                (7) == "int"
              }
            }
            """;
        var decision = Assert.IsType<CoreDecision>(Returned(Function(source, "Label")));
        var cardBinding = Assert.Single(decision.Branches[0].Bindings);
        Assert.Equal("Card", cardBinding.Local.Type?.Name.Format());
        var narrowedCard = Assert.IsType<CoreNarrowed>(cardBinding.Value);
        Assert.Equal("Card", narrowedCard.Type?.Name.Format());

        var intBinding = Assert.Single(decision.Branches[1].Bindings);
        Assert.Equal("Integer", intBinding.Local.Type?.Name.Format());
        var narrowedInt = Assert.IsType<CoreNarrowed>(intBinding.Value);
        Assert.Equal("Integer", narrowedInt.Type?.Name.Format());
    }

    [Fact]
    public void SameIndexFieldUpdates_MergeIntoOneElementRebuild_AndChainLinearly()
    {
        const string source = """
            module Core.MergedIndexWith

            error RangeError {
              Inverted
            }

            shape Range {
              Low: Integer
              High: Integer

              check Low <= High rejects RangeError.Inverted
            }

            shape Sheet {
              Items: List<Range>
            }

            pure ShiftBoth(sheet: Sheet): Sheet
            {
              return sheet with { Items[0].Low: 10, Items[0].High: 20 }

              verify "ok" {
                (Sheet { Items: [Range { Low: 1, High: 2 }] }) is { Items: [Range { Low: 10, High: 20 }] }
              }
            }
            """;
        var outer = Assert.IsType<CoreRecordUpdate>(Returned(Function(source, "ShiftBoth")));
        var block = Assert.IsType<CoreBlock>(outer.Updates.Single().Value);
        var listUpdates = CoreWalk.DescendantsAndSelf(block).OfType<CoreListUpdate>().ToList();
        var merged = Assert.Single(listUpdates);
        var elemUpdate = Assert.IsType<CoreRecordUpdate>(merged.Value);
        Assert.Equal<string?>(["Low", "High"], elemUpdate.Updates.Select(u => u.Field));
        Assert.Empty(elemUpdate.Copied);
        Assert.Equal(CoreCheckFailure.Throws, elemUpdate.Recheck.Failure);

        var chainEntries = string.Join(", ", Enumerable.Range(0, 25).Select(i => $"Items[{i}].Low: {i}"));
        var chainSource = $$"""
            module Core.ChainedIndexWith

            shape Item {
              Low: Integer
              High: Integer
            }

            shape Sheet {
              Items: List<Item>
            }

            pure Many(sheet: Sheet): Sheet
            {
              return sheet with { {{chainEntries}} }

              verify "ok" {
                (Sheet { Items: [] }) is { Items: [] }
              }
            }
            """;
        var many = Function(chainSource, "Many");
        var nodes = CoreWalk.DescendantsAndSelf(many.Body!).Count();
        Assert.True(nodes < 1000, $"expected linear core tree for 25 chained updates, got {nodes} nodes");
    }

    /// <summary>Items written with different indexes each read their element from the collection the update starts
    /// from, so when the indexes meet at run time the item written last is kept whole.</summary>
    [Fact]
    public void IndexedItems_EachReadTheCollectionTheUpdateStartsFrom()
    {
        const string source = """
            module Core.AliasingIndexes

            shape Item {
              Low: Integer
              High: Integer
            }

            shape Sheet {
              Items: List<Item>
            }

            pure Both(sheet: Sheet, i: Integer, j: Integer): Sheet
            {
              return sheet with { Items[i].Low: 1, Items[j].High: 2 }

              verify "same item" {
                (Sheet { Items: [Item { Low: 0, High: 0 }] }, 0, 0) == Sheet { Items: [Item { Low: 0, High: 2 }] }
              }
            }
            """;
        var outer = Assert.IsType<CoreRecordUpdate>(Returned(Function(source, "Both")));
        var block = Assert.IsType<CoreBlock>(outer.Updates.Single().Value);
        var start = Assert.IsType<CoreLet>(Assert.Single(block.Statements)).Local;
        var last = Assert.IsType<CoreListUpdate>(block.Result);
        var first = Assert.IsType<CoreListUpdate>(last.List);
        Assert.Equal(start, Assert.IsType<CoreLocalRef>(first.List).Local);

        Assert.Equal(
            [("i", "Low"), ("j", "High")],
            new[] { first, last }.Select(update =>
            {
                var item = Assert.IsType<CoreRecordUpdate>(update.Value);
                var read = Assert.IsType<CoreIndex>(item.Receiver);
                Assert.Equal(start, Assert.IsType<CoreLocalRef>(read.Collection).Local);
                return (Assert.IsType<CoreLocalRef>(read.Index).Local.SourceName, item.Updates.Single().Field!);
            }));
    }

    [Fact]
    public void TableScrutinee_DoesNotShadowAuthoredColumnParameter()
    {
        const string source = """
            module Core.TableScrutineeScope

            pure Pick(column0: Integer, n: Integer): Integer
            {
              return table (n, n) {
                (_, _) => column0
              }

              verify "ok" {
                (42, 1) == 42
              }
            }
            """;
        var fn = Function(source, "Pick");
        var decision = Assert.IsType<CoreDecision>(Returned(fn));
        var read = Assert.IsType<CoreLocalRef>(decision.Branches.Single().Body);
        Assert.Equal(fn.Parameters[0], read.Local);
        Assert.Equal(CoreLocalKind.Parameter, read.Local.Kind);
    }

    [Fact]
    public void GenericStateMachineOwner_PreservesTypeArgumentsForStateType()
    {
        const string source = """
            module Core.GenericMachine

            union Gate {
              Open
              Closed
            }

            shape Container<T> {
              Item: T
              Status: Gate

              transitions on Status {
                Close: Open => Closed
              }
            }
            """;
        var container = Declaration<CoreShape>(Lower(source), "Container");
        Assert.Equal("Gate", container.Transitions!.StateType?.Name.Format());
    }

    [Fact]
    public void StoredContainerElementLanding_LowersAsContainerElementsAndSetsNeedsLandingCatch()
    {
        const string source = """
            module Core.ContainerLanding

            error Bad {
              NonPositive
            }

            type Positive: Decimal
              check value > 0 rejects Bad.NonPositive

            pure ToPositives(xs: List<Integer>): List<Positive> rejects Bad
              check xs.Length > 0 rejects Bad.NonPositive
            {
              return xs

              verify "ok" {
                ([1]) == [1]
              }
              verify "empty" {
                ([]) rejects Bad.NonPositive
              }
            }
            """;
        var fn = Function(source, "ToPositives");
        Assert.True(fn.Body!.NeedsLandingCatch);
        var landing = Assert.IsType<CoreLanding>(Returned(fn));
        Assert.True(landing.ContainerElements);
        Assert.Equal(CoreCheckFailure.RejectsToCaller, landing.Failure);
        Assert.Equal("land-elements(xs#0 -> Positive, RejectsToCaller)", CoreText.Of(landing));
    }

    [Fact]
    public void ImportedPublicAliasBesidePrivateFunction_LowersAsCoreAliasCreate()
    {
        var def = TrulicParser.Parse("""
            module Core.MarkerDef

            error MarkerError {
              Blank
            }

            private pure Marker(raw: String): Integer
            {
              return raw.Length

              verify "len" {
                ("ab") == 2
              }
            }

            type Marker: String
              check value.Length > 0 rejects MarkerError.Blank

            pure UseLocal(raw: String): Integer
            {
              return Marker(raw)

              verify "local" {
                ("ab") == 2
              }
            }
            """);

        var consumer = TrulicParser.Parse("""
            module Core.MarkerUse
            import Core.MarkerDef

            pure Build(raw: String): Boolean
            {
              return match Marker(raw) {
                Ok(_) => true
                Blank => false
              }

              verify "ok" {
                ("x") == true
              }
              verify "blank" {
                ("") == false
              }
            }
            pure PassThrough(raw: String): Marker rejects MarkerError
            {
              return raw

              verify "ok" {
                ("x") == "x"
              }
              verify "blank" {
                ("") rejects MarkerError.Blank
              }
            }
            """);

        var defCore = CoreLowerer.Lower(HirBinder.Bind(def, [def, consumer]));
        var useCore = CoreLowerer.Lower(HirBinder.Bind(consumer, [def, consumer]));

        var localFn = Declaration<CoreFunction>(defCore, "UseLocal");
        Assert.IsType<CoreCall>(Returned(localFn));

        var buildFn = Declaration<CoreFunction>(useCore, "Build");
        var decision = Assert.IsType<CoreDecision>(Returned(buildFn));
        var aliasCreate = Assert.IsType<CoreAliasCreate>(decision.Scrutinees[0].Value);
        Assert.Equal(CoreCheckFailure.Handled, aliasCreate.Failure);

        var passThrough = Declaration<CoreFunction>(useCore, "PassThrough");
        var landing = Assert.IsType<CoreLanding>(Returned(passThrough));
        Assert.Equal(CoreCheckFailure.RejectsToCaller, landing.Failure);
        Assert.Equal("MarkerError.Blank", Assert.Single(landing.Aliases.Single().AcceptedKinds));
    }

    private static CoreStateMachine? StateMachineOf(CoreDecl declaration) => declaration switch
    {
        CoreRecordDecl record => record.Transitions,
        CoreUnion union => union.Transitions,
        _ => null,
    };

    private static string Operation(CoreOperation operation) =>
        $"{operation.Name}({string.Join(", ", new[] { operation.State }.OfType<CoreLocal>().Concat(operation.Parameters).Select(CoreText.Of))}): "
        + string.Join(" | ", operation.Arms.Select(CoreText.Of));
}
