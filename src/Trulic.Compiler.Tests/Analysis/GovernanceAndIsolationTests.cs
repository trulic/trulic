using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Pins the compiler's example-isolation (#1762) and governed creation / whole-value transition rules (#1763).
/// </summary>
public sealed class GovernanceAndIsolationTests
{
    private static IReadOnlyList<Diagnostic> Errors(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        return SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
    }

    // ── #1762 Example isolation ───────────────────────────────────────────────

    [Theory]
    [InlineData("Item")]
    [InlineData("Amount")]
    [InlineData("GetType")]
    [InlineData("Clone")]
    public void ReservedExampleNamesIdentifyTheRecord(string name)
    {
        var errors = Errors($$"""
            module Probe.Examples
            shape Item {
              Amount: Integer
              example {{name}} { Amount: 2 }
            }
            """);
        var error = Assert.Single(errors);
        Assert.Equal(DiagnosticCodes.HostMemberName, error.Code);
        Assert.Equal($"Trulic reserves the name `{name}` on shape `Item`. Rename the example.", error.Message);
    }

    [Fact]
    public void ExampleReference_InProductionContexts_IsRejectedWithTRULIC2199()
    {
        var errors = Errors("""
            module Probe.Examples

            shape Item {
              Price: Integer

              example Sample {
                Price: 10
              }
            }

            error ItemError { Bad }

            shape Wrapper {
              Limit: Integer
              check Limit >= Item.Sample.Price rejects ItemError.Bad
            }

            pure Direct(): Item
            {
              return Item.Sample

              verify "direct" { () == Item.Sample }
            }

            pure FieldRead(): Integer
            {
              return Item.Sample.Price

              verify "read" { () == 10 }
            }

            pure Call(): Integer {
              return Item.Sample.Price.mod(100)
              verify "call" { () == 10 }
            }
            """);

        var iso = errors.Where(d => d.Code == DiagnosticCodes.ExampleReferencedInProduction).ToList();
        Assert.Equal(4, iso.Count);
        Assert.All(iso, d => Assert.Equal("Example 'Item.Sample' is only available in 'example', 'verify', and 'forall' blocks and cannot be referenced in production code", d.Message));
    }

    [Fact]
    public void ImportedExampleReference_InProductionFunction_IsRejected_ButAllowedInVerifyAndExample()
    {
        const string lib = """
            module Probe.Lib

            shape Account {
              Balance: Integer

              example Seeded {
                Balance: 100
              }
            }
            """;

        const string badConsumer = """
            module Probe.BadApp
            import Probe.Lib as L { Account }

            pure ReadDefault(): Integer
            {
              return L.Account.Seeded.Balance

              verify "read" { () == 100 }
            }
            """;

        var badError = Assert.Single(Errors(lib, badConsumer), d => d.Code == DiagnosticCodes.ExampleReferencedInProduction);
        Assert.Contains("Account.Seeded", badError.Message, StringComparison.Ordinal);

        const string goodConsumer = """
            module Probe.GoodApp
            import Probe.Lib as L { Account }

            shape Mirror {
              Holder: Account

              example Copied {
                Holder: L.Account.Seeded
              }
            }

            pure BalanceOf(a: Account): Integer
            {
              return a.Balance

              verify "uses example" { (L.Account.Seeded) == 100 }
              verify "nonneg" forall (a) { (a) == a.Balance }
            }
            """;

        Assert.Empty(Errors(lib, goodConsumer));
    }

    [Fact]
    public void AnExampleThatReadsItself_IsTRULIC2231_AtEachExampleOfTheCycle()
    {
        var errors = Errors("""
            module Probe.Cycles

            shape Node {
              Id: Integer
              Next: Option<Node>
              check Id != 7 rejects "seven"

              example Alone { Id: 1, Next: Some(Node.Alone) }
              example First { Id: 2, Next: Some(Node.Second) }
              example Second { Id: 3, Next: Some(Node.First) }
              example Reads { Id: Node.Reads.Id, Next: None }
              example Adds { Id: 1 + Node.Adds.Id, Next: Node.Adds.Next }
              example Leaf { Id: 4, Next: None }
              example Root { Id: Node.Leaf.Id, Next: Some(Node.Leaf) }
              example Above { Id: 5, Next: Some(Node.Alone) }
              example Calls { Id: Node.Calls.Id.mod(10), Next: None }
            }

            pure IdOf(node: Node): Integer
            {
              return node.Id

              verify "reads the examples" {
                (Node.Alone) == 1
                (Node.Above) == 5
                (Node.Root) == 4
              }
            }
            """);

        Assert.Equal(
            [
                "TRULIC2231 8:3 Example 'Node.Alone' reads itself: Node.Alone → Node.Alone",
                "TRULIC2231 9:3 Example 'Node.First' reads itself: Node.First → Node.Second → Node.First",
                "TRULIC2231 10:3 Example 'Node.Second' reads itself: Node.Second → Node.First → Node.Second",
                "TRULIC2231 11:3 Example 'Node.Reads' reads itself: Node.Reads → Node.Reads",
                "TRULIC2231 12:3 Example 'Node.Adds' reads itself: Node.Adds → Node.Adds",
                "TRULIC2231 16:3 Example 'Node.Calls' reads itself: Node.Calls → Node.Calls",
            ],
            errors.Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    // ── #1763 Declared creation & whole-value transitions ────────────────────

    [Fact]
    public void GovernedRecordWithInit_AllowsOmittedOrMatchingInit_RejectsNonInitialAndDynamic()
    {
        const string baseModule = """
            module Probe.Creation

            union OrderStatus {
              Draft
              Paid
            }

            entity Order {
              Id: String
              Total: Integer
              Status: OrderStatus

              transitions on Status {
                init Draft
                Pay: Draft => Paid
              }
            }
            """;

        // Omitted Status and explicit Draft both succeed.
        Assert.Empty(Errors(baseModule + """

            pure MakeOmitted(): Order
            {
              return Order { Id: "o1", Total: 10 }

              verify "omitted" { () is { Status: OrderStatus.Draft } }
            }

            pure MakeExplicit(): Order
            {
              return Order { Id: "o2", Total: 10, Status: OrderStatus.Draft }

              verify "explicit" { () is { Status: OrderStatus.Draft } }
            }
            """));

        // Non-initial Paid rejected with TRULIC2200.
        var nonInitial = Assert.Single(Errors(baseModule + """

            pure MakePaid(): Order
            {
              return Order { Id: "o3", Total: 10, Status: OrderStatus.Paid }

              verify "paid" { () is { Status: OrderStatus.Paid } }
            }
            """), d => d.Code == DiagnosticCodes.GovernedCreationStateNotInitial);
        Assert.Contains("Draft", nonInitial.Message, StringComparison.Ordinal);

        // Dynamic parameter for Status rejected with TRULIC2200.
        var dynamicStatus = Assert.Single(Errors(baseModule + """

            pure MakeDynamic(s: OrderStatus): Order
            {
              return Order { Id: "o4", Total: 10, Status: s }

              verify "dyn" { (OrderStatus.Draft) is { Status: OrderStatus.Draft } }
            }
            """), d => d.Code == DiagnosticCodes.GovernedCreationStateNotInitial);
        Assert.Contains("Draft", dynamicStatus.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AGenericRecordSeed_HasNoInitialForDirectConstruction()
    {
        var error = Assert.Single(Errors("""
            module Probe.GenericSeed

            shape Slot<T> {
              Held: Option<T>
              transitions {
                init { Held: None }
                Clear: _ => with { Held: None }
              }
            }

            pure Make(): Slot<Integer> {
              return Slot<Integer> { Held: None }
              verify "empty" { () is { Held: None } }
            }
            """));

        Assert.Equal(("TRULIC2201", 12, 10), (error.Code, error.Location.Line, error.Location.Column));
        Assert.Equal("pass an existing 'Slot' as a parameter. A generic record has no 'Initial' property", error.Help);
    }

    [Fact]
    public void GovernedRecordWithoutInit_AndReadModel_RejectDirectConstructionWithTRULIC2201()
    {
        var noInitErrors = Errors("""
            module Probe.NoInit

            union Status { Draft, Paid }

            shape Order {
              Status: Status

              transitions on Status {
                Pay: Draft => Paid
              }
            }

            pure Make(): Order
            {
              return Order { Status: Status.Draft }

              verify "make" { () is { Status: Status.Draft } }
            }
            """);
        Assert.Single(noInitErrors, d => d.Code == DiagnosticCodes.GovernedCreationNotAllowed);

        var readModelErrors = Errors("""
            module Probe.ReadModel

            union Ev { Tick }

            shape Tally {
              Count: Integer

              transitions {
                init { Count: 0 }
                Ev {
                  Tick: _ => with { Count: Count + 1 }
                }
              }
            }

            pure Forge(): Tally
            {
              return Tally { Count: 5 }

              verify "forge" { () is { Count: 5 } }
            }
            """);
        Assert.Single(readModelErrors, d => d.Code == DiagnosticCodes.GovernedCreationNotAllowed);
    }

    [Fact]
    public void GovernedStandaloneUnion_EnforcesDeclaredInit_AndAllowsMatchPatterns()
    {
        const string unionDecl = """
            module Probe.UnionInit

            union DeletionStatus {
              NotAttempted
              Deleted

              transitions {
                init NotAttempted
                Complete: NotAttempted => Deleted
              }
            }
            """;

        // Matching init and pattern match over all cases succeed.
        Assert.Empty(Errors(unionDecl + """

            pure Start(): DeletionStatus
            {
              return DeletionStatus.NotAttempted

              verify "start" { () == DeletionStatus.NotAttempted }
            }

            pure Label(s: DeletionStatus): String
            {
              return match s {
                NotAttempted => "new"
                Deleted => "done"
              }

              verify "label" { (DeletionStatus.NotAttempted) == "new" }
            }
            """));

        // Direct construction of non-initial case fails with TRULIC2200.
        var bad = Assert.Single(Errors(unionDecl + """

            pure ForgeDeleted(): DeletionStatus
            {
              return DeletionStatus.Deleted

              verify "forge" { () == DeletionStatus.Deleted }
            }
            """), d => d.Code == DiagnosticCodes.GovernedCreationStateNotInitial);
        Assert.Contains("NotAttempted", bad.Message, StringComparison.Ordinal);

        // Governed union with guarded creation arrow (no bare `init <State>`) refuses direct literal construction.
        var guarded = Assert.Single(Errors("""
            module Probe.GuardedUnion

            union Seat {
              Open
              Taken

              transitions {
                OpenSeat: init => Open
                Take: Open => Taken
              }
            }

            pure Direct(): Seat
            {
              return Seat.Open

              verify "direct" { () == Seat.Open }
            }
            """), d => d.Code == DiagnosticCodes.GovernedCreationNotAllowed);
        Assert.Contains("Seat", guarded.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WholeValueTransitions_RejectWithOnAnyField_AllowUnchangedWithInsideTransition_AndAllowCheckedRecordWith()
    {
        const string governedWithUnchanged = """
            module Probe.WholeValue

            error OrderError { BadTotal }
            union OrderStatus { Draft, Paid }

            entity Order {
              Id: String
              Total: Integer
              Status: OrderStatus
              check Total >= 0 rejects OrderError.BadTotal

              transitions on Status {
                init Draft
                UpdateTotal(amount: Integer): Draft => unchanged
                  with { Total: amount }
                Pay: Draft => Paid
              }
            }

            shape CheckedBox {
              Width: Integer
              Height: Integer
              check Width <= Height rejects OrderError.BadTotal
            }

            pure GrowBox(b: CheckedBox, delta: Integer): CheckedBox rejects OrderError
            {
              return b with { Width: b.Width + 1, Height: b.Height + delta }

              verify "grow" {
                (CheckedBox { Width: 1, Height: 2 }, 1) == CheckedBox { Width: 2, Height: 3 }
                (CheckedBox { Width: 2, Height: 2 }, -1) rejects OrderError.BadTotal
              }
            }
            """;

        Assert.Empty(Errors(governedWithUnchanged));

        var badEdit = Assert.Single(Errors(governedWithUnchanged + """

            pure TamperTotal(o: Order, amount: Integer): Order rejects OrderError
            {
              return o with { Total: amount }

              verify "tamper" { (Order { Id: "1", Total: 5 }, 9) is { Total: 9 } }
            }
            """), d => d.Code == DiagnosticCodes.TransitionGovernedFieldWrite);
        Assert.Contains("'Total'", badEdit.Message, StringComparison.Ordinal);
        Assert.Contains("'Order'", badEdit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ImplicitTypeCaseConversionIntoGovernedUnion_IsRejectedByGovernance()
    {
        const string withInit = """
            module Probe.TypeCaseGov

            shape Card {
              Title: String
            }

            union Post(Card) {
              Draft

              transitions {
                init Draft
                Publish(c: Card): Draft => c
              }
            }

            pure Forge(c: Card): Post
            {
              return c

              verify "forge" { (Card { Title: "a" }) == Post.Draft }
            }
            """;
        Assert.Single(Errors(withInit), d => d.Code == DiagnosticCodes.GovernedCreationStateNotInitial);

        const string containerConversion = """
            module Probe.TypeCaseContainerGov

            shape Card {
              Title: String
            }

            union Post(Card) {
              Draft

              transitions {
                init Draft
                Publish(c: Card): Draft => c
              }
            }

            pure ForgeAll(cs: List<Card>): List<Post>
            {
              return cs

              verify "forge all" { ([Card { Title: "a" }]) == [Post.Draft] }
            }
            """;
        Assert.Single(Errors(containerConversion), d => d.Code == DiagnosticCodes.GovernedCreationStateNotInitial);

        const string noInit = """
            module Probe.TypeCaseNoInit

            shape Card {
              Title: String
            }

            union Post(Card) {
              Draft

              transitions {
                Publish(c: Card): Draft => c
              }
            }

            pure Forge(c: Card): Post
            {
              return c

              verify "forge" { (Card { Title: "a" }) == Post.Draft }
            }
            """;
        Assert.Single(Errors(noInit), d => d.Code == DiagnosticCodes.GovernedCreationNotAllowed);
    }

    [Fact]
    public void CheckedRecordFieldNamedWith_IsReservedWithTRULIC2169_AndParseCoreFieldCompiles()
    {
        const string collidingWith = """
            module Probe.ReservedWith

            error E { Bad }

            shape Box {
              With: Integer
              check With > 0 rejects E.Bad
            }
            """;
        Assert.Single(Errors(collidingWith), d => d.Code == DiagnosticCodes.HostMemberName);

        const string legalParseCore = """
            module Probe.ParseCoreField

            shape Packet {
              ParseCore: String
            }
            """;
        Assert.Empty(Errors(legalParseCore));
    }
}
