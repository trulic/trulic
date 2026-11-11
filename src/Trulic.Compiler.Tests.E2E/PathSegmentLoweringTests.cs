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
    /// byte-string table, as on a value. The collection <c>Reverse</c> over a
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
              return Box.Full.Blob.Reverse;
            }

            pure Lengths(): Integer
              verify "two bytes and one" {
                () == 3
              }
            {
              return Box.Full.Blob.Reverse.Length + Box.Full.Blob.take(1).Length;
            }
            """));
    }

    /// <summary>A time component before another member on a value-headed
    /// path: each segment lowers in turn, the component by its table and
    /// <c>Text</c> by its own. <c>Text</c> was written verbatim (CS1061). A
    /// lowercase head parses as a member access, so the head is
    /// capitalised.</summary>
    [Fact]
    public void ATimeComponent_ThenAMember_LowersEachSegment()
    {
        AssertRuns(1, ("M.trulic", """
            module Test.PathTemporal

            pure Digits(day: Date): Integer
              verify "a four-digit year" {
                (Date("2024-01-02")) == 4
              }
            {
              return day.Year.Text.Length;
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

            pure NextMonth(at: LocalDateTime, span: CalendarDuration): Date
              verify "clamps to the last day" {
                (LocalDateTime("2024-01-31T00:00:00"), CalendarDuration.Months(1)) == Date("2024-02-29")
              }
            {
              return at.Date.plusClamping(span);
            }
            """));
    }

    /// <summary>The call form of a zero-argument member at the end of a path
    /// reads as <c>s.Reverse</c> does on a value.</summary>
    [Fact]
    public void TheCallFormOfAZeroArgumentMember_OnAPath_Runs()
    {
        AssertRuns(1, ("M.trulic", """
            module Test.PathCall

            shape Subject {
              Label: String
              Items: List<Integer>

              example Sample {
                Label: "ab"
                Items: [3, 1]
              }
            }

            pure Same(s: String, xs: List<Integer>): Boolean
              verify "the path and the value agree" {
                ("ab", [3, 1]) == true
              }
            {
              return Subject.Sample.Label.Reverse.Length == s.Reverse.Length && Subject.Sample.Items.Head == xs.Head && Subject.Sample.Items.FirstOrNone == xs.FirstOrNone;
            }
            """));
    }

    /// <summary>
    /// A union's name, followed by a variant of that union and a member,
    /// beside a value spelled like the union less its case (a value name
    /// starts lowercase, #1241, D16, so the value can no longer be spelled
    /// <c>Status</c>): it renders the variant, not the value. For an imported
    /// union the value-headed reading was CS0176; the local union is the
    /// control.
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
                pure Named(status: Status): Boolean
                  verify "the path renders the variant" {
                    (Status.Ready(1)) == true
                  }
                {
                  let draft = Status.Draft;
                  return Status.Draft.Text == draft.Text;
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

    /// <summary>
    /// A built-in type's name, followed by a built-in value of that type and
    /// a member, beside a value spelled like the type less its case (D16),
    /// reads the static value as the two-part spelling does (#1094). The
    /// value-headed reading was CS0176. The values come from the tables the
    /// emitter lowers and the constructor surface.
    /// </summary>
    [Theory]
    [MemberData(nameof(ColorColorBuiltInValues))]
    public void AColorColorBuiltInValue_WithAMemberAfterIt_KeepsTheStaticReading(string head, string value)
    {
        AssertRuns(1, ("App.trulic", $$"""
            module Test.App

            pure Rendered({{Trulic.Compiler.Analysis.ValueNameCase.Suggest(head)}}: {{head}}): Boolean
              verify "the path renders the built-in value" {
                ({{BuiltInValueInputs[head]}}) == true
              }
            {
              let bare = {{head}}.{{value}};
              return {{head}}.{{value}}.Text == bare.Text;
            }
            """));
    }

    /// <summary>A value of each head that is not the built-in value, so the
    /// row also tells a value read from the static one.</summary>
    private static readonly Dictionary<string, string> BuiltInValueInputs = new(StringComparer.Ordinal)
    {
        ["Bytes"] = "Bytes.FromHex(\"00ff\")",
        ["Uuid"] = "Uuid(\"6f9619ff-8b86-d011-b42d-00cf4fc964ff\")",
        ["Zone"] = "Zone.Of(\"Europe/Stockholm\")",
    };

    public static TheoryData<string, string> ColorColorBuiltInValues()
    {
        var data = new TheoryData<string, string>();
        foreach (var (head, value) in Trulic.Compiler.CodeGen.ExpressionEmitter.IntrinsicValueNames
                     .Concat(Trulic.Compiler.Analysis.BuiltInConstructors.All.SelectMany(owner =>
                         owner.Constructors.Where(c => c.IsValue).Select(c => (owner.Name, c.Name))))
                     .Distinct())
            data.Add(head, value);
        return data;
    }

    [Fact]
    public void EveryBuiltInValueHead_HasAnInput()
    {
        // An input equal to the static value cannot tell a lowering that reads
        // the parameter from the static one.
        foreach (var row in ColorColorBuiltInValues())
            Assert.NotEqual($"{row[0]}.{row[1]}", BuiltInValueInputs[(string)row[0]]);
        Assert.Equal(
            BuiltInValueInputs.Keys.Order(StringComparer.Ordinal),
            ColorColorBuiltInValues().Select(row => (string)row[0]).Distinct().Order(StringComparer.Ordinal));
    }

    /// <summary>The acceptance spellings of #1094: a member after the
    /// built-in value lowers and returns the value's member, and a head of
    /// another type stays value-headed and reads its field.</summary>
    [Fact]
    public void ABuiltInValuePath_ReadsTheTypeAndAnotherTypeReadsTheValue()
    {
        AssertRuns(3, ("App.trulic", """
            module Test.App

            shape Blob {
              Empty: String
            }

            pure Size(bytes: Bytes): Integer
              verify "the empty byte string" { (Bytes.FromHex("00ff")) == 0 }
            {
              return Bytes.Empty.Length;
            }

            pure Text(uuid: Uuid): Integer
              verify "the empty identifier" { (Uuid.Empty) == 36 }
            {
              return Uuid.Empty.Text.Length;
            }

            pure Field(bytes: Blob): Integer
              verify "the field of the value" { (Blob { Empty: "abc" }) == 3 }
            {
              return bytes.Empty.Length;
            }
            """));
    }

    /// <summary>
    /// A member after a zero-argument intrinsic on a path reads like the same
    /// member on a value (#1085): <c>Head</c> gives an <c>Option</c>, and
    /// <c>.Value</c> on it needs a guard (#1360), so the unguarded path is
    /// refused at <c>Value</c>, not at <c>Head</c>.
    /// </summary>
    [Fact]
    public void AMember_AfterAnIntrinsicOnAPath_ReadsLikeAValue()
    {
        File.WriteAllText(Path.Combine(_root, "M.trulic"), """
            module Test.PathMember

            shape Box {
              Items: List<Integer>

              example Full {
                Items: [3, 1]
              }
            }

            pure First(): Integer
              verify "the first item" {
                () == 3
              }
            {
              return Box.Full.Items.Head.Value;
            }
            """.ReplaceLineEndings("\n"));

        var diagnostic = Assert.Single(VerifyRunner.Run(_root).Diagnostics);
        Assert.Equal(
            ("TRULIC2186", 16, 30),
            (diagnostic.Code, diagnostic.Location.Line, diagnostic.Location.Column));
    }

    /// <summary>A member the intrinsic's result does not declare is still
    /// refused on a path (TRULIC2123), at that member.</summary>
    [Fact]
    public void AnUndeclaredMember_AfterAnIntrinsicOnAPath_IsRefused()
    {
        File.WriteAllText(Path.Combine(_root, "M.trulic"), """
            module Test.PathMember

            shape Box {
              Items: List<Integer>

              example Full {
                Items: [3, 1]
              }
            }

            pure First(): Integer
              verify "the first item" {
                () == 3
              }
            {
              return Box.Full.Items.Length.Missing;
            }
            """.ReplaceLineEndings("\n"));

        var diagnostic = Assert.Single(VerifyRunner.Run(_root).Diagnostics);
        Assert.Equal("TRULIC2123", diagnostic.Code);
        Assert.Equal("Member 'Missing' is not declared for this value", diagnostic.Message);
        Assert.Equal(16, diagnostic.Location.Line);
    }

    /// <summary>
    /// A member after an intrinsic whose result the binder cannot type is not
    /// judged, but a later prefix the binder types again (<c>.Text</c> gives a
    /// <c>String</c>) is: the member after it is refused on a path as on a
    /// value.
    /// </summary>
    [Theory]
    [InlineData("xs: List<Integer>", "xs.Head.Text.Missing", 24)]
    [InlineData("xs: List<Integer>", "Box.Full.Items.Head.Text.Missing", 36)]
    [InlineData("s: String", "s.Reverse.Text.Missing", 26)]
    [InlineData("s: String", "Box.Full.Label.Reverse.Text.Missing", 39)]
    public void AMemberAfterARetypedPrefix_IsRefused(string parameter, string expression, int column)
    {
        File.WriteAllText(Path.Combine(_root, "M.trulic"), $$"""
            module Test.Retyped

            shape Box {
              Items: List<Integer>
              Label: String

              example Full {
                Items: [3, 1]
                Label: "ab"
              }
            }

            pure F({{parameter}}): Integer {
              let x = {{expression}};
              return 0;
            }
            """.ReplaceLineEndings("\n"));

        var diagnostic = Assert.Single(VerifyRunner.Run(_root).Diagnostics, d => d.Code != "TRULIC3001");
        Assert.Equal("TRULIC2123", diagnostic.Code);
        Assert.Equal("Member 'Missing' is not declared for this value", diagnostic.Message);
        Assert.Equal(14, diagnostic.Location.Line);
        Assert.Equal(column, diagnostic.Location.Column);
    }

    /// <summary>
    /// <c>Head</c> and <c>FirstOrNone</c> over a <c>List</c> give an
    /// <c>Option</c> of the element (#1081). A rendering, a <c>match</c> and
    /// a comparison after one still lower and run, on a value and on a path.
    /// The match on a path reads a parameter's member rather than an
    /// example's: over a constant list its <c>None</c> arm is an outcome no
    /// row can take (#302).
    /// </summary>
    [Fact]
    public void ATypedHeadResult_StillRendersMatchesAndUnwraps()
    {
        AssertRuns(6, ("M.trulic", """
            module Test.HeadResult

            shape Box {
              Items: List<Integer>

              example Full {
                Items: [3, 1]
              }
            }

            pure Rendered(xs: List<Integer>): Boolean
              verify "the rendering of the first item" { ([3, 1]) == true }
            {
              return xs.Head.Text == Box.Full.Items.FirstOrNone.Text;
            }

            pure Matched(xs: List<Integer>): Integer
              verify "a match over the first item" {
                ([3, 1]) == 3
                ([]) == 0
              }
            {
              return match xs.Head {
                Some(n) => n
                None => 0
              };
            }

            pure MatchedOnAPath(b: Box): Integer
              verify "a match over the first item on a path" {
                (Box.Full) == 3
                (Box { Items: [] }) == 0
              }
            {
              return match b.Items.FirstOrNone {
                Some(n) => n
                None => 0
              };
            }

            pure Compared(xs: List<Integer>): Boolean
              verify "the first and the last item" { ([3, 1]) == true }
            {
              return xs.Head == Some(3) && Box.Full.Items.Last == Some(1);
            }
            """));
    }

    /// <summary>
    /// A user function named like a LINQ member (<c>Last</c>, <c>Any</c>) is
    /// emitted as an extension method. The lowering of <c>Head</c>,
    /// <c>FirstOrNone</c> and <c>Last</c> calls LINQ statically, so the user
    /// function does not capture it (#1102). A user <c>First</c> captured the
    /// call too, and recursed until the process overflowed its stack, so no
    /// in-process row can hold that spelling.
    /// </summary>
    [Fact]
    public void AUserFunctionNamedLikeALinqMember_DoesNotCaptureTheLowering()
    {
        AssertRuns(4, ("M.trulic", """
            module Test.Capture

            pure Last(xs: List<Integer>): Integer
              verify "the user function" { ([7, 2]) == 0 }
            {
              return 0;
            }

            pure Any(xs: List<Integer>): Boolean
              verify "the user function" { ([7, 2]) == false }
            {
              return false;
            }

            pure TheLast(xs: List<Integer>): Boolean
              verify "the last item" { ([7, 2]) == true }
            {
              return xs.Last == Some(2);
            }

            pure TheFirst(xs: List<Integer>): Boolean
              verify "the first item" { ([7, 2]) == true }
            {
              return xs.Head == Some(7) && xs.FirstOrNone == Some(7);
            }
            """));
    }

    /// <summary>
    /// <c>Head</c> and <c>FirstOrNone</c> over a sequence the binder cannot
    /// type (the result of <c>map</c> over a <c>Map</c>) keep the lowering
    /// they had before they had a signature (#1102).
    /// </summary>
    [Fact]
    public void AHeadOverAnUntypedSequence_KeepsItsLowering()
    {
        AssertRuns(2, ("M.trulic", """
            module Test.Untyped

            pure Head(m: Map<String, Integer>): Boolean
              verify "the first mapped value" { (Map<String, Integer> { "a": 1 }) == true }
            {
              return m.map(kv => 1).Head == Some(1);
            }

            pure First(m: Map<String, Integer>): Boolean
              verify "the first mapped value" { (Map<String, Integer> { "a": 1 }) == true }
            {
              return m.map(kv => 1).FirstOrNone == Some(1);
            }
            """));
    }

    /// <summary>
    /// The binder gives <c>toLower(l)</c>, <c>toUpper(l)</c> and
    /// <c>Text</c> a <c>String</c> result (#1102), so each member that a
    /// <c>String</c> carries lowers and runs after them. Untyped, <c>slice</c>
    /// and <c>startsWith</c> stayed verbatim (CS1061), and a member of the
    /// first item of a <c>map</c> over them was not declared (TRULIC2123).
    /// </summary>
    [Fact]
    public void AStringACallProduces_RunsItsStringMembers()
    {
        AssertRuns(7, ("M.trulic", """
            module Test.StringCall

            pure Length(s: String): Integer
              verify "the length" { ("AB") == 2 }
            {
              return s.toLower(Locale.Invariant).Length;
            }

            pure Take(s: String): String
              verify "the first character" { ("AB") == "a" }
            {
              return s.toLower(Locale.Invariant).take(1);
            }

            pure Slice(s: String): String
              verify "the slice" { ("ab") == "A" }
            {
              return s.toUpper(Locale.Invariant).slice(0, 1);
            }

            pure Starts(s: String): Boolean
              verify "the prefix" { ("ab") == true }
            {
              return s.toUpper(Locale.Invariant).startsWith("A");
            }

            pure Digits(n: Integer): Integer
              verify "the digits" { (12) == 2 }
            {
              return n.Text.Length;
            }

            pure FirstLength(xs: List<String>): Integer
              verify "the first mapped length" {
                (["AB"]) == 2
                ([]) == 0
              }
            {
              return match xs.map(x => x.toLower(Locale.Invariant)).Head {
                Some(x) => x.Length
                None => 0
              };
            }
            """));
    }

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
                (1, Moment: "2026-01-01T00:00:00Z") == true
              }
            {
              let m = Moment;
              return Moment.Text == m.Text;
            }
            """));
    }

    /// <summary>
    /// A parameter spelled like a capability, in a function that declares no
    /// capability, is the parameter: at the head of a path and standing alone.
    /// The spelling alone mapped both to a capability parameter the function
    /// does not have (CS0103). A value name starts lowercase (D16), so the
    /// parameter is the capability's spelling less its case, which is how a
    /// verify row names the capability's input.
    /// </summary>
    [Theory]
    [InlineData("return moment.Text == other.Text;")]
    [InlineData("return moment == other;")]
    public void AParameterSpelledLikeACapability_IsTheParameter(string body)
    {
        AssertRuns(1, ("M.trulic", $$"""
            module Test.CapabilitySpelling

            pure Same(moment: Instant, other: Instant): Boolean
              verify "the parameter is read" {
                (moment: Instant("2026-01-01T00:00:00Z"), other: Instant("2026-01-01T00:00:00Z")) == true
              }
            {
              {{body}}
            }
            """));
    }

    /// <summary>
    /// A member a <c>String</c> shares with a collection and whose result is
    /// its receiver gives a <c>String</c>, counted in code points as
    /// <c>Length</c> is (#1084): on a value, on a path from an example, after
    /// the rendering of a constructor, and as an intermediate segment. The
    /// collection lowering gave a sequence of characters (CS0029).
    /// </summary>
    [Theory]
    [InlineData("s.take(2)", "ab")]
    [InlineData("s.drop(2)", "c👍")]
    [InlineData("s.Reverse", "👍cba")]
    [InlineData("s.take(0) + s.drop(9)", "")]
    [InlineData("Subject.Sample.Label.take(1)", "a")]
    [InlineData("Subject.Sample.Label.Reverse", "👍cba")]
    [InlineData("Subject.Sample.Label.Reverse.take(1)", "👍")]
    [InlineData("Zone.Utc.Text.take(1)", "U")]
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
