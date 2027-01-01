using System.Reflection;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Tests.Runtime;

/// <summary>
/// Guards load-bearing behavioral invariants of the hand-written
/// <c>Trulic.Runtime</c> ABI that the <c>PublicAPI.Shipped.txt</c> baseline
/// cannot catch. The baseline pins <em>signatures</em>; these tests pin
/// <em>behavior</em> — most importantly that the value types stay structs
/// whose <c>default</c> is the empty / <c>None</c> case. A silent
/// struct → class/record migration would keep the signature identical yet
/// break every host that relies on <c>default(...)</c>.
/// </summary>
public class RuntimeAbiTests
{
    [Fact]
    public void TrulicText_OfEnum_RequiresAValueTypeEnum()
    {
        var method = Assert.Single(typeof(TrulicText).GetMethods(
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static),
            candidate => candidate.Name == nameof(TrulicText.OfEnum));
        var parameter = Assert.Single(method.GetGenericArguments());
        Assert.Equal(System.Reflection.GenericParameterAttributes.NotNullableValueTypeConstraint
                     | System.Reflection.GenericParameterAttributes.DefaultConstructorConstraint,
            parameter.GenericParameterAttributes);
        Assert.Equal(new[] { typeof(Enum), typeof(ValueType) },
            parameter.GetGenericParameterConstraints().OrderBy(type => type.FullName, StringComparer.Ordinal));
        Assert.Throws<ArgumentException>(() => method.MakeGenericMethod(typeof(int)));
        Assert.Equal(typeof(string), method.ReturnType);
        Assert.Equal("Monday", TrulicText.OfEnum(System.DayOfWeek.Monday));
    }

    [Fact]
    public void TrulicSortBy_KeyParameterRequiresSelfComparable()
    {
        var method = Assert.Single(typeof(TrulicSort).GetMethods(), candidate =>
            candidate.Name == nameof(TrulicSort.TrulicSortBy)
            && candidate.IsGenericMethodDefinition
            && candidate.GetGenericArguments().Length == 2
            && candidate.GetParameters().Length == 2);
        var key = method.GetGenericArguments()[1];

        var constraint = Assert.Single(key.GetGenericParameterConstraints());
        Assert.Equal(typeof(IComparable<>).MakeGenericType(key), constraint);
    }

    [Fact]
    public void DefaultOption_IsNone() =>
        Assert.True(default(Option<int>).IsNone);

    [Fact]
    public void DefaultOption_IsNotSome() =>
        Assert.False(default(Option<string>).IsSome);

    [Fact]
    public void DefaultResult_IsNotError() =>
        Assert.False(default(Result<int, string>).IsError);

    [Fact]
    public void DefaultResult_IsNotOk() =>
        Assert.False(default(Result<int, string>).IsOk);

    [Fact]
    public void DefaultTrulicList_BehavesAsEmpty()
    {
        var list = default(TrulicList<int>);
        Assert.Equal(0, list.Length);
        Assert.Empty(list);
    }

    [Fact]
    public void SetsHaveValueEqualityAndKeepTheSourceUnchanged()
    {
        var empty = default(TrulicSet<string>);
        var grants = TrulicSet.Of("ä", "Z", "ä", "a");
        var same = empty.Add("a").Add("ä").Add("Z");
        Assert.Equal(TrulicSet.Empty<string>(), empty);
        Assert.True(empty.IsSubsetOf(grants));
        Assert.Equal(same, grants);
        Assert.True(same == grants);
        Assert.Equal(same.GetHashCode(), grants.GetHashCode());
        Assert.Equal(grants, grants.Remove("missing").Add("Z"));
        Assert.Equal(empty, grants.Except(same));
        Assert.Equal(TrulicSet.Of("Z"), grants.Intersect(TrulicSet.Of("Z", "X")));
        Assert.Equal(TrulicSet.Of("ä", "Z", "a", "X"), grants.Union(TrulicSet.Of("Z", "X")));
        Assert.Equal(new[] { "Z", "a", "ä" }, grants.ToArray());
        Assert.Equal(3, grants.Length);
        Assert.Throws<ArgumentNullException>(() => grants.Add(null!));
        Assert.Throws<ArgumentException>(() => TrulicSet.Of("ok", null!));
    }

    [Fact]
    public void DefaultTrulicMap_BehavesAsEmpty()
    {
        var map = default(TrulicMap<string, int>);
        Assert.Equal(0, map.Length);
        Assert.False(map.ContainsKey("absent"));
    }

    [Fact]
    public void DomainOutcome_Events_ReturnsOnlyDomainEvents()
    {
        var intents = new IDomainIntent[]
        {
            new TestEvent("first"),
            new TestNonEventIntent(),
            new TestEvent("second"),
        };

        var outcome = new DomainOutcome<int>(42, intents);

        Assert.Equal(42, outcome.Result);
        Assert.Equal(
            new[] { "first", "second" },
            outcome.Events.Cast<TestEvent>().Select(e => e.Name).ToArray());
    }

    private sealed record TestEvent(string Name) : IDomainEvent;

    private sealed class TestNonEventIntent : IDomainIntent;

    // ------------------------------------------------------------------
    // Equality under composition — ratification pins for #367 (Option A).
    //
    // Every composite compares each field/element by that field's DECLARED
    // equality; an entity's declared equality is identity. These are green
    // ratification pins of shipped behavior, not red-first bug tests: the
    // runtime containers and envelopes dispatch through
    // EqualityComparer<T>.Default, which resolves to the element's
    // IEquatable<T> — for an emitted entity, the identity-only override.
    //
    // IdentityCustomer mirrors EntityEmitter's emitted equality members
    // exactly (identity-only Equals + GetHashCode); PayState mirrors
    // UnionEmitter's abstract-record + nested-Variants form. These tests pin
    // the runtime half of the dispatch chain.
    // ------------------------------------------------------------------

    private sealed record IdentityCustomer(string CustomerId, string Name)
    {
        // Mirrors EntityEmitter.EmitEquality output.
        public bool Equals(IdentityCustomer? other)
        {
            if (other is null) return false;
            if (ReferenceEquals(this, other)) return true;
            return EqualityComparer<string>.Default.Equals(CustomerId, other.CustomerId);
        }

        public override int GetHashCode() =>
            EqualityComparer<string>.Default.GetHashCode(CustomerId!);
    }

    private sealed record OrderShape(IdentityCustomer Customer, int Qty);

    private abstract record PayState
    {
        private PayState() { }

        public static class Variants
        {
            public sealed record Draft() : PayState;

            public sealed record Paid(IdentityCustomer By) : PayState;
        }
    }

    private static readonly IdentityCustomer AliceU1 = new("u-1", "Alice");
    private static readonly IdentityCustomer BobU1 = new("u-1", "Bob");
    private static readonly IdentityCustomer AliceU2 = new("u-2", "Alice");

    [Fact]
    public void Entity_EqualIdentity_DifferingOtherFields_AreEqual_AndHashEqual()
    {
        Assert.True(AliceU1.Equals(BobU1));
        Assert.True(BobU1.Equals(AliceU1));
        Assert.Equal(AliceU1.GetHashCode(), BobU1.GetHashCode());
    }

    [Fact]
    public void Entity_DifferingIdentity_AreNotEqual()
    {
        Assert.False(AliceU1.Equals(AliceU2));
        Assert.False(AliceU2.Equals(AliceU1));
        Assert.False(AliceU1.Equals(null));
    }

    [Fact]
    public void Shape_RecursesIntoEntityField_ByIdentity()
    {
        // The #367 Order/Customer case: aggregate equality must not depend
        // on a field the entity's own equality declares irrelevant.
        var order1 = new OrderShape(AliceU1, Qty: 3);
        var order2 = new OrderShape(BobU1, Qty: 3);

        Assert.True(order1.Equals(order2));
        Assert.Equal(order1.GetHashCode(), order2.GetHashCode());
    }

    [Fact]
    public void Shape_DifferingEntityIdentity_AreNotEqual() =>
        Assert.False(new OrderShape(AliceU1, Qty: 3).Equals(new OrderShape(AliceU2, Qty: 3)));

    [Fact]
    public void Shape_DifferingNonEntityField_AreNotEqual() =>
        Assert.False(new OrderShape(AliceU1, Qty: 3).Equals(new OrderShape(BobU1, Qty: 4)));

    [Fact]
    public void TrulicList_Contains_FollowsElementDeclaredEquality()
    {
        var list = default(TrulicList<IdentityCustomer>).Add(AliceU1);

        Assert.True(list.Contains(BobU1));
        Assert.False(list.Contains(AliceU2));
    }

    [Fact]
    public void TrulicList_Equality_IsElementWise_ByDeclaredEquality()
    {
        var alice = default(TrulicList<IdentityCustomer>).Add(AliceU1);
        var bobSameId = default(TrulicList<IdentityCustomer>).Add(BobU1);
        var otherId = default(TrulicList<IdentityCustomer>).Add(AliceU2);

        Assert.True(alice.Equals(bobSameId));
        Assert.Equal(alice.GetHashCode(), bobSameId.GetHashCode());
        Assert.False(alice.Equals(otherId));
        Assert.False(alice.Equals(alice.Add(AliceU2)));
    }

    [Fact]
    public void TrulicMap_Equality_ComparesValues_ByDeclaredEquality()
    {
        var alice = default(TrulicMap<string, IdentityCustomer>).Set("k", AliceU1);
        var bobSameId = default(TrulicMap<string, IdentityCustomer>).Set("k", BobU1);
        var otherId = default(TrulicMap<string, IdentityCustomer>).Set("k", AliceU2);

        Assert.True(alice.Equals(bobSameId));
        Assert.Equal(alice.GetHashCode(), bobSameId.GetHashCode());
        Assert.False(alice.Equals(otherId));
    }

    [Fact]
    public void TrulicMap_EntityKey_IsRejected_NotComparable()
    {
        // Map keys must be comparable (language reference §3.9.3 / §3.7.5);
        // an entity is not. The sorted store throws at the first key
        // comparison rather than keying by the wrong equality — key by the
        // identity field instead. (Inserting into an *empty* map compares
        // nothing, so the failure surfaces on lookup or second insert.)
        var single = default(TrulicMap<IdentityCustomer, int>).Set(AliceU1, 1);

        Assert.ThrowsAny<ArgumentException>(() => single.ContainsKey(BobU1));
        Assert.ThrowsAny<ArgumentException>(() => single.Set(AliceU2, 2));
    }

    [Fact]
    public void Option_Equality_DerivesFromElementDeclaredEquality()
    {
        Assert.True(Option.Some(AliceU1).Equals(Option.Some(BobU1)));
        Assert.Equal(
            Option.Some(AliceU1).GetHashCode(),
            Option.Some(BobU1).GetHashCode());
        Assert.False(Option.Some(AliceU1).Equals(Option.Some(AliceU2)));
        Assert.False(Option.Some(AliceU1).Equals(Option.None<IdentityCustomer>()));
        Assert.True(Option.None<IdentityCustomer>().Equals(Option.None<IdentityCustomer>()));
        Assert.Equal(
            Option.None<IdentityCustomer>().GetHashCode(),
            Option.None<IdentityCustomer>().GetHashCode());
    }

    [Fact]
    public void Result_Equality_DerivesFromPayloadDeclaredEquality()
    {
        Assert.True(
            Result.Ok<IdentityCustomer, string>(AliceU1)
                .Equals(Result.Ok<IdentityCustomer, string>(BobU1)));
        Assert.Equal(
            Result.Ok<IdentityCustomer, string>(AliceU1).GetHashCode(),
            Result.Ok<IdentityCustomer, string>(BobU1).GetHashCode());
        Assert.False(
            Result.Ok<IdentityCustomer, string>(AliceU1)
                .Equals(Result.Ok<IdentityCustomer, string>(AliceU2)));
        Assert.False(
            Result.Ok<IdentityCustomer, string>(AliceU1)
                .Equals(Result.Error<IdentityCustomer, string>("boom")));
        Assert.True(
            Result.Error<IdentityCustomer, string>("boom")
                .Equals(Result.Error<IdentityCustomer, string>("boom")));
        Assert.Equal(
            Result.Error<IdentityCustomer, string>("boom").GetHashCode(),
            Result.Error<IdentityCustomer, string>("boom").GetHashCode());
        Assert.False(
            Result.Error<IdentityCustomer, string>("boom")
                .Equals(Result.Error<IdentityCustomer, string>("bang")));
    }

    [Fact]
    public void UnionVariant_PayloadFree_InstancesAreEqual()
    {
        PayState draft1 = new PayState.Variants.Draft();
        PayState draft2 = new PayState.Variants.Draft();

        Assert.True(draft1.Equals(draft2));
        Assert.Equal(draft1.GetHashCode(), draft2.GetHashCode());
    }

    [Fact]
    public void UnionVariant_Payload_ComparesByDeclaredEquality()
    {
        PayState paidByAlice = new PayState.Variants.Paid(AliceU1);
        PayState paidByBobSameId = new PayState.Variants.Paid(BobU1);
        PayState paidByOtherId = new PayState.Variants.Paid(AliceU2);
        PayState draft = new PayState.Variants.Draft();

        Assert.True(paidByAlice.Equals(paidByBobSameId));
        Assert.Equal(paidByAlice.GetHashCode(), paidByBobSameId.GetHashCode());
        Assert.False(paidByAlice.Equals(paidByOtherId));
        Assert.False(paidByAlice.Equals(draft));
        Assert.False(draft.Equals(paidByAlice));
    }

    // The runtime generics hold the other half of the dispatch chain: an
    // emitted record delegates a member to them, and a `Bytes` element must
    // reach the value's own equality at every depth.

    [Fact]
    public void TrulicList_OfBytes_ComparesElementsByContent()
    {
        var one = TrulicList.Of(TrulicBytes.From([0x00, 0xff]));
        var same = TrulicList.Of(TrulicBytes.From([0x00, 0xff]));
        var different = TrulicList.Of(TrulicBytes.From([0x00, 0xfe]));

        Assert.True(one.Equals(same));
        Assert.Equal(one.GetHashCode(), same.GetHashCode());
        Assert.False(one.Equals(different));
    }

    [Fact]
    public void TrulicMap_WithBytesValues_ComparesThemByContent()
    {
        var one = TrulicMap.Of(("k", TrulicBytes.From([0x00, 0xff])));
        var same = TrulicMap.Of(("k", TrulicBytes.From([0x00, 0xff])));
        var different = TrulicMap.Of(("k", TrulicBytes.From([0x00, 0xfe])));

        Assert.True(one.Equals(same));
        Assert.Equal(one.GetHashCode(), same.GetHashCode());
        Assert.False(one.Equals(different));
    }

    [Fact]
    public void Option_OfBytes_ComparesByContent()
    {
        var one = Option.Some(TrulicBytes.From([0x00, 0xff]));
        var same = Option.Some(TrulicBytes.From([0x00, 0xff]));

        Assert.True(one.Equals(same));
        Assert.Equal(one.GetHashCode(), same.GetHashCode());
        Assert.False(one.Equals(Option.Some(TrulicBytes.From([0x00, 0xfe]))));
    }

    [Fact]
    public void Result_CarryingBytes_ComparesBothChannelsByContent()
    {
        var ok = Result.Ok<TrulicBytes, string>(TrulicBytes.From([0x00, 0xff]));
        var okSame = Result.Ok<TrulicBytes, string>(TrulicBytes.From([0x00, 0xff]));

        Assert.True(ok.Equals(okSame));
        Assert.Equal(ok.GetHashCode(), okSame.GetHashCode());
        Assert.False(ok.Equals(Result.Ok<TrulicBytes, string>(TrulicBytes.From([0x00, 0xfe]))));
    }

    [Fact]
    public void TrulicEquality_KeepsTheDeclaredComparer()
    {
        Assert.True(TrulicEquality.AreEqual("a", "a"));
        Assert.False(TrulicEquality.AreEqual("a", "b"));
        Assert.True(TrulicEquality.AreEqual<string?>(null, null));
        Assert.False(TrulicEquality.AreEqual<string?>(null, "a"));
        Assert.Equal(TrulicEquality.HashOf("a"), "a".GetHashCode(StringComparison.Ordinal));
        Assert.Equal(0, TrulicEquality.HashOf<string?>(null));
    }

    [Fact]
    public void TrulicRender_DescribesBytesAsHex()
    {
        Assert.Equal("00ff", TrulicRender.Describe(TrulicBytes.From([0x00, 0xff])));
        Assert.Equal("", TrulicRender.Describe(TrulicBytes.Empty));
        Assert.Null(TrulicRender.Describe(null));
    }

    /// <summary>
    /// The text projection helpers return a <c>String</c> in host code, so their return
    /// contract is ABI: it yields a <c>String</c> for every value it accepts and
    /// never null, because Trulic's <c>String</c> cannot be null (§3.1). A
    /// signature baseline cannot see that; a host concatenating the result would
    /// meet a null reference instead of a diagnostic.
    /// </summary>
    [Fact]
    public void TrulicText_NeverReturnsNull()
    {
        Assert.NotNull(TrulicText.Of(TrulicBytes.Empty));
        Assert.NotNull(TrulicText.Of(0L));
        Assert.NotNull(TrulicText.Of(""));
    }

    /// <summary>
    /// A null is a DEFECT, never empty text. Empty text would pretend the value
    /// existed and rendered as nothing — a wrong answer that looks fine, and one
    /// a verify row comparing against <c>""</c> would even pass. The null is
    /// reachable: a host that defeats the generated nullable annotations can
    /// put one where a <c>String</c> belongs, and generated code passes it on
    /// here.
    /// </summary>
    [Fact]
    public void TrulicText_OnNull_IsADefect() =>
        Assert.Throws<InvalidOperationException>(() => TrulicText.Of(null));

    /// <summary>
    /// The boolean spelling is a language decision, not a host default:
    /// Trulic's literals are lowercase (§3.1.1), so <c>.Text</c> renders the
    /// spelling that reads back as the literal denoting the value. C#'s
    /// <c>ToString</c> gives <c>True</c>, which would not.
    /// </summary>
    [Fact]
    public void TrulicText_RendersBooleansInTrulicSpelling()
    {
        Assert.Equal("true", TrulicText.Of(true));
        Assert.Equal("false", TrulicText.Of(false));
    }

    /// <summary>
    /// The empty results of `take` and `drop` are the CACHED empty array, not a
    /// fresh one per call. The collection expression `[]` does not allocate
    /// here — an empty collection expression targeting
    /// <see cref="IEnumerable{T}"/> lowers to `Array.Empty` — so
    /// `Enumerable.Empty` buys nothing. Reference equality is the observable,
    /// so the claim is settled here rather than by reading IL.
    /// </summary>
    [Fact]
    public void TruncationEmptyResults_AreTheCachedEmpty_NotAFreshAllocation()
    {
        var source = TrulicList.Of(1, 2, 3);

        // Only the branches that RETURN the empty collection expression are
        // compared. `drop(99)` over three elements hands back a Skip iterator
        // that happens to yield nothing, which is a different object by design.
        Assert.Same(source.TrulicTake(0), source.TrulicTake(-5));
        Assert.Same(source.TrulicDrop(long.MaxValue), source.TrulicDrop(int.MaxValue));
        // And the two members agree on which empty they hand back.
        Assert.Same(source.TrulicTake(0), source.TrulicDrop(long.MaxValue));
    }

    private readonly struct CheckedValueStruct(int value) : IRechecked
    {
        public void Recheck()
        {
            if (value < 0)
                throw new InvalidOperationException("negative");
        }
    }

    [Fact]
    public void EntryVerify_RechecksTrulicListStructElements_WithoutBoxing()
    {
        var valid = TrulicList.Of(new CheckedValueStruct(1), new CheckedValueStruct(2), new CheckedValueStruct(3));
        var invalid = TrulicList.Of(new CheckedValueStruct(1), new CheckedValueStruct(-1));
        var walk = EntryVerify.For<TrulicList<CheckedValueStruct>>();
        Assert.NotNull(walk);

        // Warm up once, then verify rechecking a list of checked structs allocates zero bytes.
        walk!(valid);
        var before = GC.GetAllocatedBytesForCurrentThread();
        walk(valid);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Throws<InvalidOperationException>(() => walk(invalid));
        Assert.Null(EntryVerify.For<TrulicList<int>>());
    }

    /// <summary>The host-facing domain types; everything generated code and the
    /// verification tooling need beyond them lives under <c>Trulic.Runtime.Internal</c>.</summary>
    private static readonly string[] HostFacingTypes =
    [
        "Trulic.Runtime.AliasValidationException",
        "Trulic.Runtime.CalendarDuration",
        "Trulic.Runtime.CalendarShiftFault",
        "Trulic.Runtime.Collation",
        "Trulic.Runtime.DayOfWeek",
        "Trulic.Runtime.DaylightSavingFault",
        "Trulic.Runtime.DomainOutcome`1",
        "Trulic.Runtime.DomainRestorer",
        "Trulic.Runtime.ExternFault",
        "Trulic.Runtime.FieldUpdate",
        "Trulic.Runtime.FieldUpdate`1",
        "Trulic.Runtime.IDomainEvent",
        "Trulic.Runtime.IDomainIntent",
        "Trulic.Runtime.Input",
        "Trulic.Runtime.Input`1",
        "Trulic.Runtime.LandingRejectionException",
        "Trulic.Runtime.Locale",
        "Trulic.Runtime.NoRejection",
        "Trulic.Runtime.Option",
        "Trulic.Runtime.Option`1",
        "Trulic.Runtime.ParseError",
        "Trulic.Runtime.ParseResult",
        "Trulic.Runtime.ParseResult`1",
        "Trulic.Runtime.Rational",
        "Trulic.Runtime.RecordValidationException",
        "Trulic.Runtime.Result",
        "Trulic.Runtime.Result`2",
        "Trulic.Runtime.TransitionRejection`2",
        "Trulic.Runtime.TrulicBytes",
        "Trulic.Runtime.TrulicList",
        "Trulic.Runtime.TrulicList`1",
        "Trulic.Runtime.TrulicMap",
        "Trulic.Runtime.TrulicMap`2",
        "Trulic.Runtime.TrulicRounding",
        "Trulic.Runtime.TrulicSet",
        "Trulic.Runtime.TrulicSet`1",
        "Trulic.Runtime.TrulicTagAttribute",
        "Trulic.Runtime.TrulicTags",
        "Trulic.Runtime.Tzdb.ZoneDatabase",
        "Trulic.Runtime.Tzdb.ZoneRules",
        "Trulic.Runtime.ValidationError",
        "Trulic.Runtime.ValidationResult",
        "Trulic.Runtime.Zone",
    ];

    [Fact]
    public void TopLevelNamespace_ExportsExactlyTheHostFacingDomainTypes()
    {
        var exported = typeof(Option).Assembly.GetExportedTypes()
            .Where(type => !type.IsNested && !IsInternalNamespace(type.Namespace))
            .Select(type => type.FullName!)
            .OrderBy(name => name, StringComparer.Ordinal);

        Assert.Equal(HostFacingTypes.OrderBy(name => name, StringComparer.Ordinal), exported);
    }

    [Fact]
    public void InternalNamespace_HidesEveryTypeFromEditors()
    {
        var plumbing = typeof(Option).Assembly.GetExportedTypes()
            .Where(type => IsInternalNamespace(type.Namespace))
            .ToList();

        Assert.Contains(typeof(TrulicString), plumbing);
        Assert.Contains(typeof(TrulicJson.CivilTimeOperation), plumbing);
        Assert.Contains(typeof(Trulic.Runtime.Internal.Verification.VerificationContext), plumbing);
        Assert.All(plumbing, type => Assert.Equal(
            System.ComponentModel.EditorBrowsableState.Never,
            Assert.Single(type.GetCustomAttributes(typeof(System.ComponentModel.EditorBrowsableAttribute), inherit: false)
                .Cast<System.ComponentModel.EditorBrowsableAttribute>()).State));
    }

    [Fact]
    public void HostFacingTypes_ExposeNoInternalTypeInTheirSignatures()
    {
        const BindingFlags members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var leaks = new List<string>();
        foreach (var type in typeof(Option).Assembly.GetExportedTypes().Where(type => !IsInternalNamespace(type.Namespace)))
        {
            void Check(string where, Type? referenced)
            {
                if (referenced is not null && ReferencesInternal(referenced))
                    leaks.Add($"{type.FullName}.{where}: {referenced}");
            }

            Check("base type", type.BaseType);
            foreach (var implemented in type.GetInterfaces().Where(implemented => implemented.IsVisible))
                Check("interface", implemented);
            foreach (var argument in type.IsGenericTypeDefinition ? type.GetGenericArguments() : [])
                foreach (var constraint in argument.GetGenericParameterConstraints())
                    Check("constraint", constraint);
            foreach (var member in type.GetMembers(members).Where(IsHostVisible))
            {
                switch (member)
                {
                    case MethodBase method:
                        if (method is MethodInfo info)
                            Check(info.Name, info.ReturnType);
                        foreach (var parameter in method.GetParameters())
                            Check(method.Name, parameter.ParameterType);
                        foreach (var argument in method.IsGenericMethodDefinition ? method.GetGenericArguments() : [])
                            foreach (var constraint in argument.GetGenericParameterConstraints())
                                Check(method.Name, constraint);
                        break;
                    case PropertyInfo property:
                        Check(property.Name, property.PropertyType);
                        foreach (var index in property.GetIndexParameters())
                            Check(property.Name, index.ParameterType);
                        break;
                    case FieldInfo field:
                        Check(field.Name, field.FieldType);
                        break;
                    case EventInfo @event:
                        Check(@event.Name, @event.EventHandlerType);
                        break;
                }
            }
        }

        Assert.Empty(leaks);
    }

    private static bool IsHostVisible(MemberInfo member) => member switch
    {
        MethodBase method => method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly,
        FieldInfo field => field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly,
        PropertyInfo property => property.GetAccessors(nonPublic: true).Any(IsHostVisible),
        EventInfo @event => @event.AddMethod is { } add && IsHostVisible(add),
        _ => false,
    };

    private static bool ReferencesInternal(Type type)
    {
        if (type.HasElementType)
            return ReferencesInternal(type.GetElementType()!);
        if (type.IsGenericParameter)
            return false;
        if (IsInternalNamespace(type.Namespace) && type.Assembly == typeof(Option).Assembly)
            return true;
        return type.IsGenericType && type.GetGenericArguments().Any(ReferencesInternal);
    }

    private static bool IsInternalNamespace(string? ns) =>
        ns is not null && (ns == "Trulic.Runtime.Internal" || ns.StartsWith("Trulic.Runtime.Internal.", StringComparison.Ordinal));
}
