using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// <c>o.Value</c> on an <c>Option</c> needs a guard that proves <c>o</c>
/// holds a value, and under that guard a bare <c>o</c> reads as its payload
/// (#1360, <see cref="OptionPresence"/>). Elsewhere <c>o.Value</c> is
/// TRULIC2186, and on a <c>Result</c> it is TRULIC2186 always.
/// </summary>
public sealed class OptionPresenceTests
{
    private const string Prelude = """
        module Test.Presence
        error E { Bad }
        shape Box {
          O: Option<Integer>
          Xs: List<Integer>
        }
        pure Id(o: Option<Integer>): Option<Integer>
          verify "same" { (None) == None }
        { return o; }

        """;

    /// <summary>Each body in which a guard proves the read holds a value:
    /// no TRULIC2186, and no other error.</summary>
    [Theory]
    [InlineData("if (o != None) { return o.Value; }\n  return 0;")]
    [InlineData("if (None != o) { return o.Value; }\n  return 0;")]
    [InlineData("if (o == None) { return 0; }\n  return o.Value;")]
    [InlineData("if (o == None) { return 0; } else { return o.Value; }")]
    [InlineData("if (o == Some(3)) { return o.Value; }\n  return 0;")]
    [InlineData("return if (o != None) { o.Value } else { 0 };")]
    [InlineData("return if (o != None && o.Value > 0) { 1 } else { 0 };")]
    [InlineData("return if (o == None || o.Value > 0) { 1 } else { 0 };")]
    [InlineData("if (b.O == None) { return 0; }\n  return b.O.Value;")]
    [InlineData("if (b.Xs.Head == None) { return 0; }\n  return b.Xs.Head.Value;")]
    [InlineData("if (o == None) { return 0; }\n  let n = o;\n  return n.Value;")]
    [InlineData("let s = Some(2);\n  return s.Value;")]
    public void AGuardedValue_IsAccepted(string body) =>
        Assert.Empty(Errors(Prelude + $$"""
            pure Read(b: Box, o: Option<Integer>): Integer {
              {{body}}
            }
            """));

    /// <summary>Each body in which no guard proves the read holds a value:
    /// TRULIC2186 at the member.</summary>
    [Theory]
    [InlineData("return o.Value;", 11, 12)]
    [InlineData("if (o != None) { return 0; }\n  return o.Value;", 12, 12)]
    [InlineData("if (o == None) { return o.Value; }\n  return 0;", 11, 29)]
    [InlineData("if (p != None) { return o.Value; }\n  return 0;", 11, 29)]
    [InlineData("return if (o != None || p != None) { o.Value } else { 0 };", 11, 42)]
    [InlineData("if (o == Some(3) || o == None) { return o.Value; }\n  return 0;", 11, 45)]
    [InlineData("return b.O.Value;", 11, 14)]
    [InlineData("return b.Xs.Head.Value;", 11, 20)]
    [InlineData("return Id(o).Value;", 11, 16)]
    [InlineData("if (o == None) { return 0; }\n  let o = p;\n  return o.Value;", 13, 12)]
    public void AnUnguardedValue_IsRefusedAtTheMember(string body, int line, int column)
    {
        var diagnostic = Assert.Single(Errors(Prelude + $$"""
            pure Read(b: Box, o: Option<Integer>, p: Option<Integer>): Integer {
              {{body}}
            }
            """));
        Assert.Equal(
            (DiagnosticCodes.UnwrapRefused, line, column),
            (diagnostic.Code, diagnostic.Location.Line, diagnostic.Location.Column));
    }

    /// <summary>A function's <c>check</c> guards its body and the checks
    /// after it, and a claim's <c>where</c> filter guards its rows; an
    /// unguarded check, row or claim is refused.</summary>
    [Fact]
    public void ChecksAndClaimFilters_GuardWhatFollows()
    {
        var errors = Errors(Prelude + """
            pure Read(o: Option<Integer>): Integer
              rejects E
              check o != None rejects E.Bad
              check o.Value > 0 rejects E.Bad
              verify "law" forall (o: Option<Integer>) where o != None { (o) == o.Value }
              verify "open" forall (o: Option<Integer>) { (o) == o.Value }
              verify "row" {
                (Some(2)) == Some(2).Value
                (None) rejects Bad
              }
            {
              return o.Value;
            }
            """);
        Assert.Equal(
            ["TRULIC2186 15:56"],
            errors.Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column}"));
    }

    /// <summary>A guarded bare read fills a payload slot, an operand and a
    /// <c>let</c> it is read through; it still fills an <c>Option</c> slot,
    /// an equality, an ordering and a <c>match</c> subject as the
    /// <c>Option</c>.</summary>
    [Fact]
    public void AGuardedBareRead_IsThePayloadWhereAPayloadIsWanted()
    {
        Assert.Empty(Errors(Prelude + """
            pure Payload(o: Option<Integer>): Integer {
              if (o == None) { return 0; }
              return o;
            }
            pure Operand(o: Option<Integer>): Integer {
              return if (o != None) { o * 2 } else { 0 };
            }
            pure Bound(o: Option<Integer>): Integer {
              if (o == None) { return 0; }
              let n = o;
              return n + 1;
            }
            pure Kept(o: Option<Integer>, p: Option<Integer>): Option<Integer> {
              if (o == None) { return None; }
              if (o == p) { return o; }
              if (o < Some(9)) { return o; }
              return match o {
                Some(x) => Some(x + 1)
                None => None
              };
            }
            """));
    }

    /// <summary>A member of a guarded <c>Option</c> is its payload's member;
    /// one the payload does not answer, and one with no guard, is still
    /// refused on the <c>Option</c>.</summary>
    [Fact]
    public void AMemberOfAGuardedRead_IsThePayloadsMember()
    {
        var errors = Errors("""
            module Test.PathMembers
            shape Named {
              N: Option<String>
            }
            pure Length(s: Option<String>, b: Named): Integer {
              if (s == None || b.N == None) { return 0; }
              return s.Length + b.N.Length + (if (s.contains("a")) { 1 } else { 0 });
            }
            pure Missing(s: Option<String>): Integer {
              if (s == None) { return 0; }
              return s.Missing;
            }
            pure Open(s: Option<String>): Integer {
              return s.Length;
            }
            """);
        Assert.Equal(
            ["11:12", "14:10"],
            errors.OrderBy(d => d.Location.Line).Select(d => $"{d.Location.Line}:{d.Location.Column}"));
    }

    /// <summary>A shape's, an entity's and a function's <c>check</c> guard
    /// a read as a body does: <c>.Value</c>, a declared field of the payload
    /// read through <c>.Value</c> (<c>I.Value.L</c>) and the same field read
    /// on the guarded <c>Option</c> itself (<c>I.L</c>) all type, with no
    /// error.</summary>
    [Fact]
    public void ADeclarationCheck_GuardsAReadAsAFunctionDoes()
    {
        Assert.Empty(Errors("""
            module Test.DeclarationChecks
            error E { Bad }
            shape Inner {
              L: Integer
            }
            shape Named {
              I: Option<Inner>
              N: Option<String>
              check I == None || I.Value.L > 2 rejects E.Bad
              check I == None || I.L > 2 rejects E.Bad
              check if (I != None) { I.Value.L > 2 } else { true } rejects E.Bad
              check N == None || N.Value.contains("a") rejects E.Bad
              check N == None || N.Length > 0 rejects E.Bad
              check N == None || N.contains("a") rejects E.Bad
            }
            entity Held {
              Id: Uuid
              I: Option<Inner>
              N: Option<String>
              check I == None || I.Value.L > 2 rejects E.Bad
              check I == None || I.L > 2 rejects E.Bad
              check N == None || N.Length > 0 rejects E.Bad
            }
            pure Deep(i: Option<Inner>): Integer
              rejects E
              check i == None || i.Value.L > 2 rejects E.Bad
              verify "rows" {
                (Some(Inner { L: 1 })) rejects Bad
              }
            {
              if (i == None) { return 0; }
              return i.Value.L + i.L;
            }
            """));
    }

    /// <summary>An unguarded read of a payload's field through
    /// <c>.Value</c>, on a name and on a field path, is one TRULIC2186 at
    /// the member and nothing else.</summary>
    [Fact]
    public void AnUnguardedFieldThroughValue_IsOneRefusal()
    {
        var errors = Errors("""
            module Test.FieldThroughValue
            shape Inner {
              L: Integer
            }
            shape Outer {
              I: Option<Inner>
            }
            pure Read(i: Option<Inner>, b: Outer): Integer {
              return i.Value.L + b.I.Value.L;
            }
            """);
        Assert.Equal(
            ["TRULIC2186 9:12", "TRULIC2186 9:26"],
            errors.Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column}"));
    }

    /// <summary>The accumulating boundary parser runs every alias check, so an
    /// earlier alias check proves nothing for a later one; the same check
    /// still guards its read.</summary>
    [Fact]
    public void AnEarlierAliasCheck_GuardsNoLaterRead()
    {
        var errors = Errors("""
            module Test.AliasChecks
            error E { Bad }
            type Positive: Option<Integer>
              check value != None rejects E.Bad
              check value.Value > 0 rejects E.Bad
              check value == None || value.Value < 9 rejects E.Bad
            """);
        Assert.Equal(
            ["TRULIC2186 5:15"],
            errors.Select(d => $"{d.Code} {d.Location.Line}:{d.Location.Column}"));
    }

    /// <summary>A variant of a union whose name a guarded field also
    /// spells still reads the variant: <c>Status.Draft</c> is never
    /// <c>Status.Value.Draft</c>.</summary>
    [Fact]
    public void AVariantNamedLikeAGuardedField_StillReadsTheVariant()
    {
        Assert.Empty(Errors("""
            module Test.VariantBesideField
            error E { Bad }
            union Status {
              Draft
              Live
            }
            shape Doc {
              Status: Option<Status>
              check Status == None || Status != Status.Live rejects E.Bad
            }
            pure IsDraft(d: Doc): Boolean {
              if (d.Status == None) { return false; }
              return d.Status == Status.Draft;
            }
            """));
    }

    /// <summary>An unguarded bare read stays the <c>Option</c>: at an
    /// <c>Integer</c> slot it is TRULIC2115.</summary>
    [Fact]
    public void AnUnguardedBareRead_StaysTheOption()
    {
        var diagnostic = Assert.Single(Errors(Prelude + """
            pure Read(o: Option<Integer>): Integer {
              return o;
            }
            """));
        Assert.Equal(DiagnosticCodes.ScalarSlotTypeMismatch, diagnostic.Code);
    }

    /// <summary><c>.Value</c> on a <c>Result</c> is refused under any guard,
    /// and each message names the receiver and the remedy.</summary>
    [Fact]
    public void TheMessages_NameTheReceiverAndTheRemedy()
    {
        var errors = Errors(Prelude + """
            pure Read(r: Result<Integer, E>): Integer {
              return r.Value;
            }
            pure Other(o: Option<Integer>): Integer {
              return o.Value;
            }
            """).Where(d => d.Code == DiagnosticCodes.UnwrapRefused);
        Assert.Equal(
            [
                "11:12 `r.Value` throws when `r` holds an error. A `Result` has no `.Value`; pass it on whole.",
                "14:12 `o.Value` throws when `o` is `None`, and no guard rules that out here. Rule it out first, "
                + "as `if (o == None) { return …; }`, then read `o` itself as its value, or match `Some(x)`.",
            ],
            errors.Select(d => $"{d.Location.Line}:{d.Location.Column} {d.Message}"));
    }

    /// <summary>A guard proves only a read, so over a call the remedy names
    /// the value first: the guard it would otherwise offer does nothing.</summary>
    [Fact]
    public void OverACall_TheRemedyNamesTheValueFirst()
    {
        var diagnostic = Assert.Single(Errors(Prelude + """
            pure Read(o: Option<Integer>): Integer {
              if (Id(o) == None) { return 0; }
              return Id(o).Value;
            }
            """));
        Assert.Equal(
            "`Id(o).Value` throws when `Id(o)` is `None`, and no guard rules that out here. Name it first, as "
            + "`let x = Id(o);`, then rule out `None` with `if (x == None) { return …; }` and read `x` itself as "
            + "its value, or match `Some(x)`.",
            diagnostic.Message);
    }

    /// <summary><c>.Value</c> on an alias reads its base: over an alias of an
    /// <c>Option</c> it is the <c>Option</c>, with no guard.</summary>
    [Fact]
    public void ValueOnAnAliasOfAnOption_IsTheOption()
    {
        Assert.Empty(Errors("""
            module Test.AliasUnwrap
            type Maybe: Option<Integer>
            pure Read(m: Maybe): Option<Integer> {
              return m.Value;
            }
            """));
    }

    private static List<Diagnostic> Errors(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
}
