using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Each segment of a dotted name is a member access over the segments before
/// it, whatever the root (#823, #809, #1036). These fixtures run the whole
/// pipeline — analysis, emit, Roslyn and the <c>verify</c> rows — for the
/// spellings whose segments need the identity of the path to lower: a byte
/// string's member, a time component before another member, a time member
/// called on a path, the call form of a zero-argument member, a Color Color
/// variant with a member after it, and a capability at the head.
/// </summary>
public sealed class PathSegmentLoweringTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-path-segments-" + Guid.NewGuid().ToString("N"));

    public PathSegmentLoweringTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>Runs the modules and asserts no diagnostic at any severity and
    /// exactly <paramref name="rows"/> rows, each Verified.</summary>
    private void AssertRuns(int rows, params (string File, string Source)[] modules)
    {
        foreach (var (file, source) in modules)
            File.WriteAllText(Path.Combine(_root, file), source.ReplaceLineEndings("\n"));

        var run = VerifyRunner.Run(_root);

        Assert.Empty(run.Diagnostics);
        Assert.Equal(rows, run.Results.Count);
        Assert.All(run.Results, row => Assert.Equal(VerificationState.Verified, row.State));
    }

    /// <summary>
    /// A byte string's member on a path from an example lowers through the
    /// byte-string table, as on a value. The collection <c>reverse</c> over a
    /// <c>TrulicBytes</c> was CS0411, and the result row tells the two
    /// lowerings apart.
    /// </summary>
    [Fact]
    public void AByteStringMember_OnADeclarationPath_LowersAsOnAValue()
    {
        AssertRuns(2, ("M.trulic", """
            module Test.PathBytes

            shape Box {
              Blob: Bytes

              example Full {
                Blob: Bytes.FromHex("0102")
              }
            }

            pure Reversed(): Bytes
              verify "the bytes in reverse order" {
                () == Bytes.FromHex("0201")
              }
            {
              return Box.Full.Blob.reverse;
            }

            pure Lengths(): Integer
              verify "two bytes and one" {
                () == 3
              }
            {
              return Box.Full.Blob.reverse.length + Box.Full.Blob.take(1).length;
            }
            """));
    }

    /// <summary>A time component before another member on a value-headed
    /// path: each segment lowers in turn, the component by its table and
    /// <c>text</c> by its own. <c>text</c> was written verbatim (CS1061). A
    /// lowercase head parses as a member access, so the head is
    /// capitalised.</summary>
    [Fact]
    public void ATimeComponent_ThenAMember_LowersEachSegment()
    {
        AssertRuns(1, ("M.trulic", """
            module Test.PathTemporal

            pure Digits(Day: Date): Integer
              verify "a four-digit year" {
                (Date("2024-01-02")) == 4
              }
            {
              return Day.Year.text.length;
            }
            """));
    }

    /// <summary>A time member called on a value-headed path whose last
    /// receiver segment is a time component keeps that component's lowering.
    /// The receiver was written without it (CS1061).</summary>
    [Fact]
    public void ATimeMember_CalledOnAComponentPath_LowersTheComponent()
    {
        AssertRuns(1, ("M.trulic", """
            module Test.PathCalledTemporal

            pure NextMonth(At: DateTime, span: CalendarDuration): Date
              verify "clamps to the last day" {
                (DateTime("2024-01-31T00:00:00"), CalendarDuration.Months(1)) == Date("2024-02-29")
              }
            {
              return At.Date.plusClamping(span);
            }
            """));
    }

    /// <summary>The call form of a zero-argument member at the end of a path
    /// reads as <c>s.reverse()</c> does on a value.</summary>
    [Fact]
    public void TheCallFormOfAZeroArgumentMember_OnAPath_Runs()
    {
        AssertRuns(1, ("M.trulic", """
            module Test.PathCall

            shape Subject {
              Label: String

              example Sample {
                Label: "ab"
              }
            }

            pure Same(s: String): Boolean
              verify "the path and the value agree" {
                ("ab") == true
              }
            {
              return Subject.Sample.Label.reverse().length == s.reverse().length && Subject.Sample.Label.head() == s.head();
            }
            """));
    }

    /// <summary>
    /// A value named like its union, followed by a variant of that union and a
    /// member, keeps the static reading as the two-part spelling does (Color
    /// Color): it renders the variant, not the value. For an imported union
    /// the value-headed reading was CS0176; the local union is the control.
    /// </summary>
    [Theory]
    [MemberData(nameof(ColorColorUnions))]
    public void AColorColorVariant_WithAMemberAfterIt_KeepsTheStaticReading(string import, string union)
    {
        var modules = new List<(string, string)>
        {
            ("App.trulic", $$"""
                module Test.App
                {{import}}
                {{union}}
                pure Named(Status: Status): Boolean
                  verify "the path renders the variant" {
                    (Status.Ready(1)) == true
                  }
                {
                  let draft = Status.Draft;
                  return Status.Draft.text == draft.text;
                }
                """),
        };
        if (import.Length > 0)
        {
            modules.Add(("Lib.trulic", """
                module Test.Lib

                union Status {
                  Draft
                  Ready(N: Integer)
                }
                """));
        }
        AssertRuns(1, [.. modules]);
    }

    public static TheoryData<string, string> ColorColorUnions() => new()
    {
        { "", "union Status {\n  Draft\n  Ready(N: Integer)\n}\n" },
        { "import Test.Lib as L\n", "" },
    };

    /// <summary>A contextual capability at the head of a path is the
    /// host-supplied value, as it is standing alone. The head was written as
    /// the capability's name (CS0103).</summary>
    [Fact]
    public void ACapability_AtTheHeadOfAPath_IsTheSuppliedValue()
    {
        AssertRuns(1, ("M.trulic", """
            module Test.PathCapability

            contextual Rendered(n: Integer): Boolean
              using [Moment]
              verify "the path and the value agree" {
                (1, moment: "2026-01-01T00:00:00Z") == true
              }
            {
              let m = Moment;
              return Moment.text == m.text;
            }
            """));
    }

    /// <summary>
    /// A parameter spelled like a capability, in a function that declares no
    /// capability, is the parameter: at the head of a path and standing alone.
    /// The spelling alone mapped both to a capability parameter the function
    /// does not have (CS0103).
    /// </summary>
    [Theory]
    [InlineData("return Moment.text == other.text;")]
    [InlineData("return Moment == other;")]
    public void AParameterSpelledLikeACapability_IsTheParameter(string body)
    {
        AssertRuns(1, ("M.trulic", $$"""
            module Test.CapabilitySpelling

            pure Same(Moment: Instant, other: Instant): Boolean
              verify "the parameter is read" {
                (Instant("2026-01-01T00:00:00Z"), Instant("2026-01-01T00:00:00Z")) == true
              }
            {
              {{body}}
            }
            """));
    }

    /// <summary>
    /// A member a <c>String</c> shares with a collection and whose result is
    /// its receiver gives a <c>String</c>, counted in code points as
    /// <c>length</c> is (#1084): on a value, on a path from an example, after
    /// the rendering of a constructor, and as an intermediate segment. The
    /// collection lowering gave a sequence of characters (CS0029).
    /// </summary>
    [Theory]
    [InlineData("s.take(2)", "ab")]
    [InlineData("s.drop(2)", "c👍")]
    [InlineData("s.reverse", "👍cba")]
    [InlineData("s.reverse()", "👍cba")]
    [InlineData("s.take(0) + s.drop(9)", "")]
    [InlineData("Subject.Sample.Label.take(1)", "a")]
    [InlineData("Subject.Sample.Label.reverse", "👍cba")]
    [InlineData("Subject.Sample.Label.reverse.take(1)", "👍")]
    [InlineData("Zone.Utc.text.take(1)", "U")]
    public void AStringMemberWhoseResultIsItsReceiver_GivesAString(string expression, string expected)
    {
        AssertRuns(1, ("M.trulic", $$"""
            module Test.StringSequence

            shape Subject {
              Label: String

              example Sample {
                Label: "abc👍"
              }
            }

            pure Part(s: String): String
              verify "a string" {
                ("abc👍") == "{{expected}}"
              }
            {
              return {{expression}};
            }
            """));
    }
}
