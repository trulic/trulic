using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public class MemberSurfaceAnalyzerTests
{
    [Theory]
    [InlineData(1, "Text")]
    [InlineData(2, "Text")]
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
            pure Read(h: Holder): String
            {
              return h.Item.{{spelling}}

              verify "text" { (Holder.Sample) == "wire" }
            }
            """;
        Assert.Empty(Analyze(source));
    }

    [Theory]
    [InlineData(1, "HostMember")]
    [InlineData(2, "HostMember")]
    [InlineData(1, "Text.HostMember")]
    [InlineData(2, "Text.HostMember")]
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
              return Holder.Sample.Item.{{suffix}}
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
            {
              return String.TrulicOnly.N

              verify "reads" { () == 1 }
            }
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
            {
              return i.UtcDateTime.Hour

              verify "hour" { (Instant("2026-01-01T00:00:00Z")) == 0 }
            }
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
            pure Read(w: Wrapped): Integer { return w.UtcDateTime.Hour }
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
            {
              return String.Empty.N

              verify "reads" { () == 1 }
            }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'Empty'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BuiltInStaticHostMembers_AreRejected()
    {
        var errors = Analyze("""
            module Test.StaticHost
            pure Text(): String { return String.Empty }
            pure Now(): LocalDateTime { return LocalDateTime.Now }
            pure Id(): Uuid { return Uuid.NewGuid() }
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
            pure Text(): String { return String.Empty.Length.Text }
            pure Now(): Integer { return LocalDateTime.Now.Year }
            pure Id(): Integer { return Uuid.Empty.GetHashCode() }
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
            {
              return LocalDateTime.Now

              verify "closed" { () == LocalDateTime("2026-01-01T00:00:00") }
            }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'Now'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BuiltInStaticLanguageMembers_RemainLegal()
    {
        var errors = Analyze("""
            module Test.StaticLanguage
            pure EmptyId(): Uuid { return Uuid.Empty }
            pure EmptyData(): Bytes { return Bytes.Empty }
            pure Repeat(n: Integer): List<Decimal> { return List.Repeat(1.0, n) }
            pure Sunday(): DayOfWeek { return DayOfWeek.Sunday }
            pure Culture(): Locale { return Locale.Invariant }
            pure Fixed(): Zone { return Zone.FixedOffset(1, 30) }
            pure Span(): CalendarDuration { return CalendarDuration.Of(1, 2, 3) }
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
            pure Read(): String { return {{head}}.HostMember }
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
                  let padding = 0
                  let morePadding = 0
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
              return s.{{member}}()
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
            {
              return s.HostText

              verify "closed" {
                ("x".HostLength) == 0
              }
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
            {
              return 0

              verify "proof" forall (x) {
                (x.ProofHost) == 0
              }
              verify "conjecture" forall (x) {
                (x.ConjectureHost) == 0
              }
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
              return items.map(item => item.Name)
            }

            pure Read(item: Option<Item>): String {
              return match item {
                Some(value) => value.Name
                None => ""
              }
            }
            """);

        Assert.DoesNotContain(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
    }

    // Retired (#744, D5): ProjectionState_UsesItsDeclaredInitFields typed a
    // projection's implicit `state` from its `init` fields. A read model is
    // its shape's `transitions` block now, and reads the shape's fields.

    [Fact]
    public void SeparateUndeclaredMembers_AreAllReported()
    {
        var errors = Analyze("""
            module Test.MemberAggregation
            pure Read(left: String, right: String): String {
              let a = left.HostOne
              return right.HostTwo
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

            pure Normalize(s: String): String { return s.toUpper(Locale.Invariant) }
            pure Read(o: Outer): String {
              return o.Inner.Name.Normalize().Text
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
              return e.At.LocalDateTime.Hour
            }
            """);

        var error = Assert.Single(errors, d => d.Code == DiagnosticCodes.UndeclaredMember);
        Assert.Contains("'LocalDateTime'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("pure Read(Tier: Integer): Tier { return Tier.Gold }")]
    [InlineData("pure Read(): Boolean { return [1].any(Tier => Tier.Gold == 1) }")]
    // An arm binder is lowercase (#1241, D16): `Number(Tier)` names a case,
    // so the bound head is spelled `tier` and reads the payload.
    [InlineData("pure Read(h: Holder): Boolean { return match h { Number(tier) => tier.Gold == 1 } }")]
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
    [InlineData("pure Read(Tier: Tier): Tier { return Tier.Gold }")]
    [InlineData("pure Read(): Boolean { return [Tier.Basic].any(Tier => Tier.Gold == Tier.Gold) }")]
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
            {
              return Event.Basic.At.LocalDateTime.Hour

              verify "closed" { () == 0 }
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
            {
              return 0

              verify "closed" forall (x) {
                (x.HostValue) == 0
              }
            }
            """);

        var error = Assert.Single(errors, d => d.Code == "TRULIC2123");
        Assert.Contains("'HostValue'", error.Message, StringComparison.Ordinal);
    }

    // Retired with the implicit `state` (#744, D5):
    // ProjectionInitState_IsRefusedOnceAndNotAsAMember and
    // StateMemberInAProjectionVerifyRow_StaysRefused (#619). A block's
    // `init { … }` and its rows bind no accumulator to decline over.

    /// <summary>
    /// A binder an author writes in a block's <c>init { … }</c> is a value
    /// like any other, whatever its name, and its members answer to this
    /// analyzer. Re-expressed from a projection's <c>init</c> (#744, D5).
    /// </summary>
    [Fact]
    public void InitRecordArmBindingNamedState_HasItsMembersChecked()
    {
        var errors = Analyze("""
            module Test.MemberInitArmState
            union Ev { Tick }
            shape Inner { Amount: Integer }
            union Seed { Holds(Payload: Inner), Empty }
            shape Box {
              Count: Integer

              transitions {
                init {
                  Count: match Seed.Empty {
                    Holds(state) => state.Missing
                    Empty => 0
                  }
                }

                Ev {
                  Tick: _ => unchanged
                }
              }
            }
            """);

        Assert.Equal(
            ["TRULIC2123"],
            errors.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Code).Distinct(StringComparer.Ordinal)
                .OrderBy(code => code, StringComparer.Ordinal));
    }

    /// <summary>The same question for the other binder <c>init</c> admits.</summary>
    [Fact]
    public void InitRecordLambdaParameterNamedState_HasItsMembersChecked()
    {
        var errors = Analyze("""
            module Test.MemberInitLambdaState
            union Ev { Tick }
            shape Inner { Amount: Integer }
            shape Box {
              Count: Integer

              transitions {
                init {
                  Count: [Inner { Amount: 1 }].map(state => state.Missing).Length
                }

                Ev {
                  Tick: _ => unchanged
                }
              }
            }
            """);

        Assert.Equal(
            ["TRULIC2123"],
            errors.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Code).Distinct(StringComparer.Ordinal)
                .OrderBy(code => code, StringComparer.Ordinal));
    }

    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var module = TrulicParser.Parse(source);
        return SemanticAnalyzer.Analyze([module]).Diagnostics;
    }
}
