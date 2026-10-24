using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class MemberSurfaceAnalyzerTests
{
    [Theory]
    [InlineData(1, "text")]
    [InlineData(1, "text()")]
    [InlineData(2, "text")]
    [InlineData(2, "text()")]
    public void EnumAliasField_PreservesUniversalTextProjection(int depth, string spelling)
    {
        var source = $$"""
            module Test.AliasText
            enum Channel { First as "wire" }
            type A: Channel
            type B: A
            shape Holder {
              Item: {{(depth == 1 ? "A" : "B")}}
              example Sample { Item: Channel.First }
            }
            pure Read(): String
              verify "text" { () == "wire" }
            { return Holder.Sample.Item.{{spelling}}; }
            """;
        Assert.Empty(Analyze(source));
    }

    [Theory]
    [InlineData(1, "HostMember")]
    [InlineData(2, "HostMember")]
    [InlineData(1, "text.HostMember")]
    [InlineData(2, "text.HostMember")]
    public void EnumAliasField_RefusesTheNonUniversalMember(int depth, string suffix)
    {
        var source = $$"""
            module Test.AliasText
            enum Channel { First as "wire" }
            type A: Channel
            type B: A
            shape Holder {
              Item: {{(depth == 1 ? "A" : "B")}}
              example Sample { Item: Channel.First }
            }
            pure Read(): String {
              return Holder.Sample.Item.{{suffix}};
            }
            """;
        var error = Assert.Single(Analyze(source), diagnostic => diagnostic.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Equal("Member 'HostMember' is not declared for this value", error.Message);
        var lines = source.Split('\n');
        var line = Array.FindIndex(lines, text => text.Contains("return", StringComparison.Ordinal));
        Assert.Equal(line + 1, error.Location.Line);
        Assert.Equal(lines[line].IndexOf("HostMember", StringComparison.Ordinal) + 1, error.Location.Column);
    }

    [Fact]
    public void MappedBuiltInDeclarationNonHostStaticValue_DoesNotOwnTheEmittedHead()
    {
        var errors = Analyze("""
            module Test.BuiltInNameOwner
            shape String {
              N: Integer
              example TrulicOnly { N: 1 }
            }
            pure Read(): Integer
              verify "reads" { () == 1 }
            { return String.TrulicOnly.N; }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'TrulicOnly'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MappedBuiltInDeclarationField_DoesNotOwnTheEmittedReceiver()
    {
        var errors = Analyze("""
            module Test.BuiltInInstanceOwner
            shape HostLocal { Hour: Integer }
            shape Instant { UtcDateTime: HostLocal }
            pure Read(i: Instant): Integer
              verify "hour" { (Instant("2026-01-01T00:00:00Z")) == 0 }
            { return i.UtcDateTime.Hour; }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'UtcDateTime'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AliasOfMappedBuiltInDeclaration_DoesNotOpenItsDeclaredFields()
    {
        var errors = Analyze("""
            module Test.BuiltInAliasOwner
            shape HostLocal { Hour: Integer }
            shape Instant { UtcDateTime: HostLocal }
            type Wrapped: Instant
            pure Read(w: Wrapped): Integer { return w.UtcDateTime.Hour; }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'UtcDateTime'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MappedBuiltInDeclarationExample_DoesNotOverrideTheEmittedHostHead()
    {
        var errors = Analyze("""
            module Test.BuiltInNameOwner
            shape String {
              N: Integer
              example Empty { N: 1 }
            }
            pure Read(): Integer
              verify "reads" { () == 1 }
            { return String.Empty.N; }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'Empty'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BuiltInStaticHostMembers_AreRejected()
    {
        var errors = Analyze("""
            module Test.StaticHost
            pure Text(): String { return String.Empty; }
            pure Now(): LocalDateTime { return LocalDateTime.Now; }
            pure Id(): Uuid { return Uuid.NewGuid(); }
            """);

        var members = errors
            .Where(d => d.Code == DiagnosticCodes.UndeclaredMember)
            .Select(d => d.Message)
            .OrderBy(message => message, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(3, members.Count);
        Assert.Contains("'Empty'", members[0], StringComparison.Ordinal);
        Assert.Contains("'NewGuid'", members[1], StringComparison.Ordinal);
        Assert.Contains("'Now'", members[2], StringComparison.Ordinal);
    }

    [Fact]
    public void BuiltInStaticHostPaths_RejectTheFirstUnknownSegment()
    {
        var errors = Analyze("""
            module Test.StaticHostPaths
            pure Text(): String { return String.Empty.Length.text; }
            pure Now(): Integer { return LocalDateTime.Now.Year; }
            pure Id(): Integer { return Uuid.Empty.GetHashCode(); }
            """);

        var members = errors
            .Where(d => d.Code == DiagnosticCodes.UndeclaredMember)
            .Select(d => d.Message)
            .OrderBy(message => message, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(3, members.Count);
        Assert.Contains("'Empty'", members[0], StringComparison.Ordinal);
        Assert.Contains("'GetHashCode'", members[1], StringComparison.Ordinal);
        Assert.Contains("'Now'", members[2], StringComparison.Ordinal);
    }

    [Fact]
    public void NonValueDeclarationCollision_DoesNotOpenABuiltInStaticHostMember()
    {
        var errors = Analyze("""
            module Test.StaticCollision
            tag LocalDateTime
            pure Read(): LocalDateTime
              verify "closed" { () == LocalDateTime("2026-01-01T00:00:00") }
            { return LocalDateTime.Now; }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'Now'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BuiltInStaticLanguageMembers_RemainLegal()
    {
        var errors = Analyze("""
            module Test.StaticLanguage
            pure EmptyId(): Uuid { return Uuid.Empty; }
            pure EmptyData(): Bytes { return Bytes.Empty; }
            pure Repeat(n: Integer): List<Decimal> { return List.Repeat(1.0, n); }
            pure Sunday(): DayOfWeek { return DayOfWeek.Sunday; }
            pure Culture(): Locale { return Locale.Invariant; }
            pure Fixed(): Zone { return Zone.FixedOffset(1, 30); }
            pure Span(): CalendarDuration { return CalendarDuration.Of(1, 2, 3); }
            """);

        Assert.DoesNotContain(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
    }

    [Fact]
    public void EveryMappedBuiltInType_DefaultsToAClosedStaticSurface()
    {
        var heads = SymbolTable.AllBuiltInTypeNames()
            .Where(head => BuiltInConstructors.Of(head) is null && head != "Bytes")
            .OrderBy(head => head, StringComparer.Ordinal)
            .ToList();

        var refused = heads.Count(head => Analyze($$"""
            module Test.Static{{head}}
            pure Read(): String { return {{head}}.HostMember; }
            """).Any(diagnostic => diagnostic.Code == DiagnosticCodes.UndeclaredMember));

        Assert.NotEmpty(heads);
        Assert.Equal(heads.Count, refused);
    }

    [Theory]
    [InlineData("return e.At.LocalDateTime.Hour;", "LocalDateTime", 6)]
    public void HostMembers_AreRejectedAtTheFirstUndeclaredHop(
        string expression, string member, int line)
    {
        var source = $$"""
                module Test.MemberSurface
                shape Event { At: Instant }
                pure Read(e: Event): Integer {
                  let padding = 0;
                  let morePadding = 0;
                  {{expression}}
                }
                """;

        var errors = Analyze(source);

        var error = Assert.Single(errors, d => d.Code == "TRULIC2123");
        Assert.Contains($"'{member}'", error.Message, StringComparison.Ordinal);
        Assert.Equal(line, error.Location.Line);
        Assert.Equal(15, error.Location.Column);
    }

    [Theory]
    [InlineData("ToUpper", "toUpper")]
    [InlineData("GetHashCode", null)]
    public void UnknownHostCalls_KeepTheUndefinedReferenceDiagnostic(
        string member, string? suggestion)
    {
        var errors = Analyze($$"""
            module Test.MemberSurface
            pure Read(s: String): String {
              return s.{{member}}();
            }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Contains($"'{member}'", error.Message, StringComparison.Ordinal);
        if (suggestion is not null)
            Assert.Contains($"'{suggestion}'", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(errors, d => d.Code == "TRULIC2123");
    }

    [Fact]
    public void ExecutableAndMetadataRoots_RejectEveryUndeclaredMember()
    {
        var errors = Analyze("""
            module Test.MemberRoots

            tag Note { Value: Integer }

            shape Item {
              @Note(Value: "x".HostLength)
              Name: String

              example Bad {
                Name: "x".HostText
              }
            }

            pure Read(s: String): String
              verify "closed" {
                ("x".HostLength) == 0
              }
            {
              return s.HostText;
            }
            """);

        var members = errors
            .Where(d => d.Code == "TRULIC2123")
            .Select(d => d.Message)
            .ToList();
        Assert.Equal(4, members.Count);
        Assert.Equal(2, members.Count(message => message.Contains("'HostLength'", StringComparison.Ordinal)));
        Assert.Equal(2, members.Count(message => message.Contains("'HostText'", StringComparison.Ordinal)));
    }

    [Fact]
    public void QuantifiedRoots_RejectEveryUndeclaredMember()
    {
        var errors = Analyze("""
            module Test.MemberClaims

            pure Read(): Integer
              verify "proof" forall (x) {
                (x.ProofHost) == 0
              }
              verify "conjecture" forall (x) {
                (x.ConjectureHost) == 0
              }
            {
              return 0;
            }
            """);

        var members = errors
            .Where(d => d.Code == DiagnosticCodes.UndeclaredMember)
            .Select(d => d.Message)
            .OrderBy(message => message, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(2, members.Count);
        Assert.Contains("'ConjectureHost'", members[0], StringComparison.Ordinal);
        Assert.Contains("'ProofHost'", members[1], StringComparison.Ordinal);
    }

    [Fact]
    public void LambdaAndPatternBindings_UseTheirDeclaredTypes()
    {
        var errors = Analyze("""
            module Test.MemberBindings

            shape Item { Name: String }

            pure Names(items: List<Item>): List<String> {
              return items.map(item => item.Name);
            }

            pure Read(item: Option<Item>): String {
              return match item {
                Some(value) => value.Name
                None => ""
              };
            }
            """);

        Assert.DoesNotContain(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
    }

    [Fact]
    public void ProjectionState_UsesItsDeclaredInitFields()
    {
        var errors = Analyze("""
            module Test.MemberProjection
            union Event { Added(Amount: Integer) }
            projection Counter handles Event {
              init { Total: 0 }
              when Added(evt) {
                return state with { Total: state.Total + evt.Amount };
              }
            }
            """);

        Assert.DoesNotContain(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
    }

    [Fact]
    public void SeparateUndeclaredMembers_AreAllReported()
    {
        var errors = Analyze("""
            module Test.MemberAggregation
            pure Read(left: String, right: String): String {
              let a = left.HostOne;
              return right.HostTwo;
            }
            """);

        var members = errors
            .Where(d => d.Code == DiagnosticCodes.UndeclaredMember)
            .Select(d => d.Message)
            .ToList();
        Assert.Equal(2, members.Count);
        Assert.Single(members, message => message.Contains("'HostOne'", StringComparison.Ordinal));
        Assert.Single(members, message => message.Contains("'HostTwo'", StringComparison.Ordinal));
    }

    [Fact]
    public void DeclaredFields_Intrinsics_AndResolvedFunctionsRemainLegal()
    {
        var errors = Analyze("""
            module Test.MemberSurface

            shape Inner { Name: String }
            shape Outer { Inner: Inner }

            pure Normalize(s: String): String { return s.toUpper(Locale.Invariant); }
            pure Read(o: Outer): String {
              return o.Inner.Name.Normalize().text;
            }
            """);

        Assert.DoesNotContain(errors, d => d.Code == "TRULIC2123");
    }

    [Fact]
    public void QualifiedValuePath_RejectsTheFirstUndeclaredHop()
    {
        var errors = Analyze("""
            module Test.MemberSurface
            shape Event { At: Instant }
            pure Read(e: Event): Integer {
              return e.At.LocalDateTime.Hour;
            }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'LocalDateTime'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pure Read(Tier: Integer): Tier { return Tier.Gold; }")]
    [InlineData("pure Read(): Boolean { return [1].any(Tier => Tier.Gold == 1); }")]
    // An arm binder is lowercase (#1241, D16): `Number(Tier)` names a case,
    // so the bound head is spelled `tier` and reads the payload.
    [InlineData("pure Read(h: Holder): Boolean { return match h { Number(tier) => tier.Gold == 1 }; }")]
    public void BoundHeadNamedAfterADeclaration_DoesNotBecomeAStaticReference(string body)
    {
        var errors = Analyze($$"""
            module Test.MemberCollision
            union Tier { Gold, Basic }
            union Holder { Number(Value: Integer) }
            {{body}}
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Equal("Member 'Gold' is not declared for this value", error.Message);
    }

    [Theory]
    [InlineData("pure Read(Tier: Tier): Tier { return Tier.Gold; }")]
    [InlineData("pure Read(): Boolean { return [Tier.Basic].any(Tier => Tier.Gold == Tier.Gold); }")]
    // No arm row: an arm binder is lowercase (#1241, D16), so it is never
    // spelled like its type; `Tiered(Tier)` names a case.
    public void BoundHeadWithTheDeclarationType_KeepsTheSameTypeStaticReference(string body)
    {
        var errors = Analyze($$"""
            module Test.MemberSameType
            union Tier { Gold, Basic }
            union Holder { Tiered(Value: Tier) }
            {{body}}
            """);

        Assert.DoesNotContain(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
    }

    [Fact]
    public void DeclarationRootedValuePath_RejectsTheFirstUndeclaredHop()
    {
        var errors = Analyze("""
            module Test.MemberSurface
            shape Event {
              At: Instant
              example Basic { At: "2026-01-01T00:00:00Z" }
            }
            pure Read(): Integer
              verify "closed" { () == 0 }
            {
              return Event.Basic.At.LocalDateTime.Hour;
            }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'LocalDateTime'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UntypedBinder_DoesNotOpenMemberPassthrough()
    {
        var errors = Analyze("""
            module Test.MemberSurface
            pure Read(): Integer
              verify "closed" forall (x) {
                (x.HostValue) == 0
              }
            {
              return 0;
            }
            """);

        var error = Assert.Single(errors, d => d.Code == "TRULIC2123");
        Assert.Contains("'HostValue'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// #619 — `state` in an `init` block is refused ONCE. The block binds no
    /// accumulator, so the receiver is not a value and this analyzer declines:
    /// a member refusal beside TRULIC2002 would name `Stage`, which `Box` does
    /// declare. The whole code set is asserted, because a second error here is
    /// exactly the regression. `probes/619-state-in-init` carries the module.
    /// </summary>
    [Fact]
    public void ProjectionInitState_IsRefusedOnceAndNotAsAMember()
    {
        var errors = Analyze("""
            module Test.MemberInitState
            union Phase { Open, Closed }
            union Ev { Tick }
            shape Box { Stage: Phase }
            projection Box handles Ev {
              init {
                Stage: match state.Stage {
                  Open => Phase.Closed
                  Closed => Phase.Open
                },
              }
              when Tick(evt) { return state; }
            }
            """);

        Assert.Equal(
            ["TRULIC2002"],
            errors.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Code).Distinct(StringComparer.Ordinal)
                .OrderBy(code => code, StringComparer.Ordinal));
        Assert.Single(errors, d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>
    /// The decline above asks whether the name is BOUND, not only where it sits.
    /// An author may bind `state` inside `init` as a `match` arm payload, and its
    /// members then answer to this analyzer as any other value's do.
    /// `probes/619-state-outside-init` pins the legal member read through emit.
    /// </summary>
    [Fact]
    public void ProjectionInitArmBindingNamedState_HasItsMembersChecked()
    {
        var errors = Analyze("""
            module Test.MemberInitArmState
            union Ev { Tick }
            shape Inner { Amount: Integer }
            union Seed { Holds(Payload: Inner), Empty }
            shape Box { Count: Integer }
            projection Box handles Ev {
              init {
                Count: match Seed.Empty {
                  Holds(state) => state.Missing
                  Empty => 0
                },
              }
              when Tick(evt) { return state; }
            }
            """);

        Assert.Equal(
            ["TRULIC2123"],
            errors.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Code).Distinct(StringComparer.Ordinal)
                .OrderBy(code => code, StringComparer.Ordinal));
    }

    /// <summary>The same question for the other binder `init` admits.</summary>
    [Fact]
    public void ProjectionInitLambdaParameterNamedState_HasItsMembersChecked()
    {
        var errors = Analyze("""
            module Test.MemberInitLambdaState
            union Ev { Tick }
            shape Inner { Amount: Integer }
            shape Box { Count: Integer }
            projection Box handles Ev {
              init {
                Count: [Inner { Amount: 1 }].map(state => state.Missing).length,
              }
              when Tick(evt) { return state; }
            }
            """);

        Assert.Equal(
            ["TRULIC2123"],
            errors.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Code).Distinct(StringComparer.Ordinal)
                .OrderBy(code => code, StringComparer.Ordinal));
    }

    /// <summary>
    /// The decline above names the POSITION, not "the receiver has no type". A
    /// `verify` row binds no `state` either, and the member form there stays
    /// refused. `VerifyRowStateScopeTests` holds the same pair through emit.
    /// </summary>
    [Fact]
    public void StateMemberInAProjectionVerifyRow_StaysRefused()
    {
        var errors = Analyze("""
            module Test.MemberRowState
            union Ev { Tick }
            shape Box { Count: Integer }
            projection Box handles Ev {
              init { Count: 0, }
              when Tick(evt) { return state with { Count: state.Count + 1 }; }
              verify "a row naming state" {
                [ Ev.Tick ] is { Count: state.Count }
              }
            }
            """);

        Assert.Single(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
    }

    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        return SemanticAnalyzer.Analyze([module]).Diagnostics;
    }
}
