using System.Reflection;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The reader <see cref="GateProvenanceAudit"/>'s owners are resolved through.
/// </summary>
/// <remarks>
/// <see cref="OwnerReading"/> is what turns a row's owner from a reference into the thing it
/// names, and three gates in <see cref="GateProvenanceAuditTests"/> rest on it: one resolves an
/// owner, one crosses an owner that reads as a set of names, one counts the owners that resolve
/// and are not read.
/// <para>
/// Each fact here names ONE reading and its answer. No test takes a population, so this class
/// makes no completeness claim and its row says so: what a further shape of owner would cost is
/// a decline, not a wrong answer, and <see cref="Fixture"/> is a sample rather than a set.
/// </para>
/// <para>
/// The DECLINES are the half worth having. A reading that cannot name an element returns null,
/// and the gate that asked turns that into a failure naming the member. Every decline below is
/// therefore a loud failure somewhere else, not a quiet skip.
/// </para>
/// </remarks>
public class OwnerReadingTests
{
    /// <summary>
    /// Members in the shapes a reading meets. Not a population: a shape absent from here is one
    /// no test covers, and the reading declines rather than guessing when it meets one.
    /// </summary>
    private sealed class Fixture
    {
        public enum Colour
        {
            Red,
            Green,
        }

        public static readonly string[] Field = ["alpha", "beta"];

        public static readonly string Text = "not a set";

        public static readonly int Number = 7;

        public static readonly Type[] Types = [typeof(int), typeof(string)];

        public static readonly Type[] NestedTypes = [typeof(Colour), typeof(OtherFixture.Colour)];

        public static readonly KeyValuePair<Type, int>[] PairsKeyedByNestedType =
            [new(typeof(Colour), 1), new(typeof(OtherFixture.Colour), 2)];

        public static readonly object?[] WithANull = ["alpha", null];

        public static readonly object[] Unreadable = [new object()];

        public static readonly object[] GenericButNotAPair = [new List<int>()];

        public static readonly Dictionary<string, int> Pairs = new() { ["alpha"] = 1, ["beta"] = 2 };

        public static readonly KeyValuePair<Type, int>[] PairsKeyedByType =
            [new(typeof(int), 1), new(typeof(string), 2)];

        public readonly string[] Instance = ["alpha"];

        public static string[] Property => ["alpha", "beta"];

        public static string[] Method() => ["alpha", "beta"];

        public static string[] Throwing() => throw new InvalidOperationException("the owner threw");

        public static string[] WithAnArgument(int _) => ["alpha"];
    }

    private sealed class OtherFixture
    {
        public enum Colour
        {
            Blue,
        }
    }

    [Fact]
    public void AnOwnerInEachSearchedAssembly_Resolves()
    {
        Assert.Equal(
            typeof(Trulic.Compiler.Syntax.TrulicParser),
            OwnerReading.Resolve("Trulic.Compiler.Syntax.TrulicParser"));

        Assert.Equal(
            typeof(Trulic.Runtime.TrulicList),
            OwnerReading.Resolve("Trulic.Runtime.TrulicList"));

        Assert.Equal(
            typeof(OwnerReading),
            OwnerReading.Resolve("Trulic.Compiler.Tests.E2E.OwnerReading"));
    }

    /// <summary>
    /// A name no searched assembly declares throws, and says what the row claimed.
    /// </summary>
    /// <remarks>
    /// This is the refusal <see cref="GateProvenanceAuditTests.EveryRowClaimingAnOwner_NamesOneThatResolves"/>
    /// depends on. Without it a row naming a deleted owner reads like a row naming a live one.
    /// </remarks>
    [Fact]
    public void AnOwnerNoAssemblyDeclares_ThrowsAndNamesIt()
    {
        var refused = Assert.Throws<InvalidOperationException>(
            () => OwnerReading.Resolve("Trulic.Compiler.Tests.E2E.NoSuchOwner"));

        Assert.Contains("Trulic.Compiler.Tests.E2E.NoSuchOwner", refused.Message, StringComparison.Ordinal);
        Assert.Contains("that owner is gone", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMemberTheTypeDeclares_IsReturned() =>
        Assert.Equal("Field", OwnerReading.Member(typeof(Fixture), "Field").Name);

    [Fact]
    public void AMemberTheTypeDoesNotDeclare_ThrowsAndNamesBothSides()
    {
        var refused = Assert.Throws<InvalidOperationException>(
            () => OwnerReading.Member(typeof(Fixture), "NoSuchMember"));

        Assert.Contains("NoSuchMember", refused.Message, StringComparison.Ordinal);
        Assert.Contains(typeof(Fixture).FullName!, refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(nameof(Fixture.Field))]
    [InlineData(nameof(Fixture.Property))]
    [InlineData(nameof(Fixture.Method))]
    public void AStaticMemberHoldingNames_ReadsAsThoseNames(string member) =>
        Assert.Equal(["alpha", "beta"], OwnerReading.Names(typeof(Fixture), member));

    [Fact]
    public void ANestedEnum_ReadsAsItsMemberNames() =>
        Assert.Equal(["Red", "Green"], OwnerReading.Names(typeof(Fixture), nameof(Fixture.Colour)));

    [Fact]
    public void ElementsThatAreTypes_ReadAsTheirTypeNames() =>
        Assert.Equal(["Int32", "String"], OwnerReading.Names(typeof(Fixture), nameof(Fixture.Types)));

    [Theory]
    [InlineData(nameof(Fixture.NestedTypes))]
    [InlineData(nameof(Fixture.PairsKeyedByNestedType))]
    public void NestedTypes_KeepTheirDeclaringTypeIdentity(string member) =>
        Assert.Equal(
            ["OwnerReadingTests+Fixture+Colour", "OwnerReadingTests+OtherFixture+Colour"],
            OwnerReading.Names(typeof(Fixture), member));

    [Fact]
    public void ElementsThatArePairs_ReadAsTheirKeys() =>
        Assert.Equal(["alpha", "beta"], OwnerReading.Names(typeof(Fixture), nameof(Fixture.Pairs)));

    [Fact]
    public void APairKeyedByAType_ReadsAsThatTypesName() =>
        Assert.Equal(
            ["Int32", "String"],
            OwnerReading.Names(typeof(Fixture), nameof(Fixture.PairsKeyedByType)));

    /// <summary>
    /// Every shape the reading declines rather than guessing at.
    /// </summary>
    /// <remarks>
    /// A decline is a null here and a failure in the gate that asked, naming the member. The two
    /// unreadable-element cases are where a reading could guess an element's name from its first
    /// string-valued property; nothing in the table reaches that, and a guess reads like an answer,
    /// so it declines instead.
    /// </remarks>
    [Theory]
    [InlineData(nameof(Fixture.Text))]                // a string is not a set of names
    [InlineData(nameof(Fixture.Number))]              // nor is a value that does not enumerate
    [InlineData(nameof(Fixture.Instance))]            // an instance member has no value to read
    [InlineData(nameof(Fixture.WithAnArgument))]      // nor has a method that wants an argument
    [InlineData(nameof(Fixture.Throwing))]            // a member that throws is not a set either
    [InlineData(nameof(Fixture.WithANull))]           // one unnameable element declines the whole
    [InlineData(nameof(Fixture.Unreadable))]
    [InlineData(nameof(Fixture.GenericButNotAPair))]
    public void AMemberThatIsNotASetOfNames_Declines(string member) =>
        Assert.Null(OwnerReading.Names(typeof(Fixture), member));

    /// <summary>
    /// The decline is total, not partial.
    /// </summary>
    /// <remarks>
    /// <see cref="Fixture.WithANull"/> holds a readable element before the unreadable one. A
    /// reading that returned the readable half would hand a gate a SHORTER owner than the owner
    /// is, which is the defect the audit exists to record, produced by the audit's own reader.
    /// </remarks>
    [Fact]
    public void AnUnreadableElementDeclinesTheWholeSet_NotJustItself()
    {
        Assert.Equal("alpha", Fixture.WithANull[0]);
        Assert.Null(OwnerReading.Names(typeof(Fixture), nameof(Fixture.WithANull)));
    }

    /// <summary>
    /// A key outside this project's root namespace is refused rather than keyed by a name that
    /// reads like a class inside it.
    /// </summary>
    /// <remarks>
    /// <see cref="GateProvenanceAudit.KeyOf"/>'s refusal, which nothing ran. Its sibling refusals
    /// in <see cref="GateProvenanceAudit.TestClasses"/> stay unrun: reaching them needs the
    /// reading to run over an assembly other than this one, and this one is what it reads.
    /// </remarks>
    [Fact]
    public void AClassOutsideTheRootNamespace_IsRefusedAsAKey()
    {
        var refused = Assert.Throws<InvalidOperationException>(() => GateProvenanceAudit.KeyOf(typeof(string)));

        Assert.Contains("System.String", refused.Message, StringComparison.Ordinal);
        Assert.Contains("outside this project's root namespace", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AClassInsideIt_IsKeyedByTheNameBelowTheRoot() =>
        Assert.Equal(nameof(OwnerReadingTests), GateProvenanceAudit.KeyOf(typeof(OwnerReadingTests)));
}
