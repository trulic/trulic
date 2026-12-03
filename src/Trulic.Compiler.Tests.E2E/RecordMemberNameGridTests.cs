using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A name a declaration gives to a member of a C# record is refused exactly
/// when the host fails on it (language reference §2.3, §3.5). Each position
/// (a case of a union or an error, a transition, a record field, an example,
/// an inline rejection) is crossed with every member name of the control's
/// compiled types, declared or inherited from <c>object</c>; an explicit
/// interface member counts by its own name, and a record's copy method
/// <c>&lt;Clone&gt;$</c> as <c>Clone</c>, the name C# keeps for it (CS8859).
/// Each cell is analysed and emitted past analysis: a refused cell has one
/// error naming it at its line and fails C#, and an accepted cell compiles.
/// The names refused although C# compiles are the §2.3 holds, listed with
/// their reason; any other disagreement fails. The positions are hand-kept:
/// a position a new construct emits is not crossed until a row names it.
/// </summary>
public sealed class RecordMemberNameGridTests
{
    private sealed record Position(
        string Id, Func<string, string> Body, int Line, string[] Codes, string[] Template);


    private static readonly Position[] Positions =
    [
        new("union case", n => $"union Pick {{\n  {n}(K: Integer)\n  Nothing\n}}\n", 4,
            ["TRULIC2169", "TRULIC2058"], ["Pick", "Nothing", "K"]),
        new("union case without a payload", n => $"union Pick {{\n  {n}\n  Other\n}}\n", 4,
            ["TRULIC2169", "TRULIC2058"], ["Pick", "Other"]),
        new("error case", n => $"error Fault {{\n  {n}(K: Integer)\n  Worse\n}}\n", 4,
            ["TRULIC2169", "TRULIC2058"], ["Fault", "Worse", "K"]),
        new("error case without a payload", n => $"error Fault {{\n  {n}\n  Worse\n}}\n", 4,
            ["TRULIC2169", "TRULIC2058"], ["Fault", "Worse"]),
        new("type union case", n => $"shape Card {{\n  M: Integer\n}}\n\nunion Pay(Card) {{\n  {n}(K: Integer)\n}}\n", 8,
            ["TRULIC2169", "TRULIC2058"], ["Card", "Pay", "M", "K"]),
        new("type union case without a payload", n => $"shape Card {{\n  M: Integer\n}}\n\nunion Pay(Card) {{\n  {n}\n}}\n", 8,
            ["TRULIC2169", "TRULIC2058"], ["Card", "Pay", "M"]),
        new("transition with a parameter",
            n => $"shape Door {{\n  Q: Integer\n\n  transitions {{\n    init {{ Q: 0 }}\n\n    {n}(x: Integer) {{\n      _ => with {{ Q: x }}\n    }}\n  }}\n}}\n",
            9, ["TRULIC2169", "TRULIC2104"], ["Door", "Q", "X"]),
        new("transition without a parameter",
            n => $"union St {{\n  Open\n  Shut\n\n  transitions {{\n    init Shut\n\n    {n} {{\n      Open => Shut\n    }}\n  }}\n}}\n",
            10, ["TRULIC2169", "TRULIC2104"], ["St", "Open", "Shut"]),
        new("shape field", n => $"shape S {{\n  {n}: Integer\n  K: Integer\n}}\n", 4, ["TRULIC2169"], ["S", "K"]),
        new("generic shape field", n => $"shape S<T> {{\n  {n}: Integer\n  V: T\n}}\n", 4, ["TRULIC2169"], ["S", "V", "T"]),
        new("case field", n => $"union U {{\n  A({n}: Integer)\n  B\n}}\n", 4, ["TRULIC2169"], ["U", "A", "B"]),
        new("transition parameter",
            n => $"shape Door {{\n  Q: Integer\n\n  transitions {{\n    init {{ Q: 0 }}\n\n    Go({char.ToLowerInvariant(n[0])}{n[1..]}: Integer) {{\n      _ => with {{ Q: 1 }}\n    }}\n  }}\n}}\n",
            9, ["TRULIC2169"], ["Door", "Q", "Go"]),
        new("example", n => $"shape S {{\n  K: Integer\n  example {n} {{\n    K: 1\n  }}\n}}\n", 5, ["TRULIC2169"], ["S", "K"]),
        new("generic example", n => $"shape S<T> {{\n  K: Integer\n  V: T\n  example {n}: S<Integer> {{\n    K: 1\n    V: 2\n  }}\n}}\n",
            6, ["TRULIC2169"], ["S", "K", "V", "T"]),
        new("shape inline rejection", n => $"shape S {{\n  K: Integer\n  check K > 0 rejects {n}\n}}\n", 5,
            ["TRULIC2003"], ["S", "K"]),
        new("alias inline rejection", n => $"type A: Integer\n  check value > 0 rejects {n}\n", 4, ["TRULIC2003"], ["A"]),
        new("generic shape inline rejection", n => $"shape S<T> {{\n  K: Integer\n  V: T\n  check K > 0 rejects {n}\n}}\n", 6,
            ["TRULIC2003"], ["S", "K", "V", "T"]),
    ];

    /// <summary>
    /// The names refused although the emitted C# compiles, each a rule of
    /// §2.3 or §3.5.3 rather than a collision: a shape's <c>Create</c> is held
    /// without a check; and a transition may not take the name of
    /// <c>Apply</c>, <c>Replay</c> or <c>IsTerminal</c>, which
    /// the block generates (TRULIC2104), though the entry compiles as an
    /// overload of either.
    /// </summary>
    private static readonly Dictionary<string, string[]> Holds = new(StringComparer.Ordinal)
    {
        ["shape field"] = ["Create"],
        ["generic shape field"] = ["Create"],
        ["example"] = ["Create"],
        ["transition with a parameter"] = ["Apply", "Replay"],
        ["transition without a parameter"] = ["Apply", "Replay"],
    };

    /// <summary>The names and the refused cells of each position, so a member
    /// an emitter adds or drops changes a count here.</summary>
    private static readonly Dictionary<string, (int Names, int Refused)> Counts = new(StringComparer.Ordinal)
    {
        ["union case"] = (55, 11),
        ["union case without a payload"] = (54, 13),
        ["error case"] = (14, 11),
        ["error case without a payload"] = (13, 10),
        ["type union case"] = (59, 12),
        ["type union case without a payload"] = (59, 15),
        ["transition with a parameter"] = (59, 13),
        ["transition without a parameter"] = (61, 12),
        ["shape field"] = (53, 13),
        ["generic shape field"] = (57, 13),
        ["case field"] = (55, 10),
        ["transition parameter"] = (59, 10),
        ["example"] = (53, 13),
        ["generic example"] = (57, 6),
        ["shape inline rejection"] = (59, 17),
        ["alias inline rejection"] = (62, 21),
        ["generic shape inline rejection"] = (62, 11),
    };

    public static TheoryData<string> PositionIds() => new(Positions.Select(p => p.Id));

    internal static void ANameIsRefusedExactlyWhenTheHostFailsOnIt(string id)
    {
        var position = Positions.Single(p => p.Id == id);
        var control = Source(position, "Zed", 0);
        Assert.Empty(Errors(control));
        var controlRun = Compile([(0, control)]);
        Assert.True(controlRun.Assembly is not null, $"{id} control: {string.Join("; ", controlRun.Failed.Values)}");

        var names = MemberNames(controlRun.Assembly!, "Test.C0")
            .Where(name => name != "Zed" && !position.Template.Contains(name))
            .ToList();
        var holds = Holds.GetValueOrDefault(id) ?? [];
        var failures = new List<string>();
        var refused = new List<(int Index, string Source)>();
        var accepted = new List<(int Index, string Source)>();
        for (var index = 0; index < names.Count; index++)
        {
            var name = names[index];
            var source = Source(position, name, index + 1);
            var errors = Errors(source);
            if (errors.Count == 0)
            {
                accepted.Add((index + 1, source));
                continue;
            }
            if (errors is not [var only] || !position.Codes.Contains(only.Code) || only.Location.Line != position.Line
                || !only.Message.Contains(name, StringComparison.Ordinal))
                failures.Add($"{name}: expected one {string.Join(" or ", position.Codes)} naming it at line {position.Line}, got "
                    + string.Join("; ", errors.Select(e => $"{e.Code} {e.Location.Line}: {e.Message}")));
            else if (!holds.Contains(name))
                refused.Add((index + 1, source));
        }

        var acceptedRun = Compile(accepted);
        foreach (var (index, _) in accepted.Where(cell => acceptedRun.Failed.ContainsKey(cell.Index)))
            failures.Add($"{names[index - 1]}: analysis accepts it, and the host fails: {acceptedRun.Failed[index]}");
        var refusedRun = Compile(refused);
        foreach (var (index, _) in refused.Where(cell => !refusedRun.Failed.ContainsKey(cell.Index)))
            failures.Add($"{names[index - 1]}: refused, but its C# compiles past analysis");
        var heldRun = Compile(names.Select((name, i) => (i + 1, name)).Where(c => holds.Contains(c.name))
            .Select(c => (c.Item1, Source(position, c.name, c.Item1))).ToList());
        foreach (var name in holds.Where(names.Contains))
            if (heldRun.Failed.ContainsKey(names.IndexOf(name) + 1))
                failures.Add($"{name}: listed as a hold, but its C# fails; it is a collision, not a hold");

        Assert.True(failures.Count == 0, $"{id}: {failures.Count} of {names.Count} cells disagree:\n" + string.Join("\n", failures));
        (int Names, int Refused) counts = (names.Count, refused.Count);
        Assert.True(Counts.TryGetValue(id, out var expected) && expected == counts,
            $"{id}: {counts.Names} names, {counts.Refused} refused; the table says {expected}");
    }

    /// <summary>
    /// A case declared twice is TRULIC2003 at the second, and its C# fails
    /// past analysis (the record and the member are declared twice); two
    /// cases of different names compile.
    /// </summary>
    [Theory]
    [InlineData("union Pick {\n  A(X: Integer)\n  A\n}\n", true)]
    [InlineData("union Pick {\n  A\n  A\n}\n", true)]
    [InlineData("error Fault {\n  A(X: Integer)\n  A(Y: Integer)\n}\n", true)]
    [InlineData("union Pick {\n  A(X: Integer)\n  B\n}\n", false)]
    [InlineData("error Fault {\n  A\n  B(Y: Integer)\n}\n", false)]
    public void ACaseDeclaredTwice_IsRefused_AndItsCSharpFails(string body, bool repeated)
    {
        var source = "module Test.C1\n\n" + body;
        var errors = Errors(source);
        var run = Compile([(1, source)]);
        if (!repeated)
        {
            Assert.Empty(errors);
            Assert.NotNull(run.Assembly);
            return;
        }
        var error = Assert.Single(errors);
        Assert.Equal(("TRULIC2003", 5), (error.Code, error.Location.Line));
        Assert.Contains("'A' more than once", error.Message, StringComparison.Ordinal);
        Assert.True(run.Failed.ContainsKey(1), "the repeated case compiles past analysis");
    }

    /// <summary>
    /// A union may take the name of a payload field of its own case:
    /// the field's local in the boundary parser, the case's record and the
    /// factories hides no spelling of the union. Each cell analyses clean,
    /// compiles and runs every row Verified, over a positional and a record
    /// payload, a generic union, a union with type cases, a state of a union's
    /// transitions block, and a command parameter of that block. An error of
    /// the same shape, which has no parser, is the control.
    /// </summary>
    [Theory]
    [InlineData("positional payload", 2)]
    [InlineData("record payload", 2)]
    [InlineData("generic union", 2)]
    [InlineData("type union", 2)]
    [InlineData("transition state", 1)]
    [InlineData("command parameter", 1)]
    [InlineData("error control", 2)]
    public void AUnionNamedLikeItsOwnCasesField_CompilesAndRunsItsRows(string cell, int rows)
    {
        AssertCompilesAndRuns(cell, "module Test.C1\n\n" + NamedLikeItsField[cell], rows);
    }

    /// <summary>The module analyses clean, compiles, and runs exactly
    /// <paramref name="rows"/> rows, each Verified.</summary>
    private static void AssertCompilesAndRuns(string cell, string source, int rows)
    {
        var errors = Errors(source);
        Assert.True(errors.Count == 0, $"{cell}: " + string.Join("; ", errors.Select(e => $"{e.Code} {e.Location.Line}: {e.Message}")));
        var run = Compile([(1, source)]);
        Assert.True(run.Assembly is not null, $"{cell}: {string.Join("; ", run.Failed.Values)}");
        var states = Trulic.Verification.VerificationExecutor.Run(EmittedManifest.EntriesIn(run.Assembly!))
            .Where(r => r.Claim == Trulic.Verification.ModuleVcClaim.None)
            .Select(r => r.State)
            .ToList();
        Assert.Equal(rows, states.Count);
        Assert.All(states, state => Assert.Equal(Trulic.Verification.VerificationState.Verified, state));
    }

    /// <summary>
    /// A union may take the name of a member of <c>object</c>: the generated
    /// code names the union from <c>global::</c> where that member could hide
    /// it, so a union of inline cases and a union with type cases of each such
    /// name analyse clean, compile and run every row Verified, built, matched
    /// and verified from a function.
    /// </summary>
    [Theory]
    [InlineData("GetType", false)]
    [InlineData("GetType", true)]
    [InlineData("MemberwiseClone", false)]
    [InlineData("MemberwiseClone", true)]
    [InlineData("ReferenceEquals", false)]
    [InlineData("ReferenceEquals", true)]
    [InlineData("Finalize", false)]
    [InlineData("Finalize", true)]
    public void AUnionNamedLikeAMemberOfObject_CompilesAndRunsItsRows(string name, bool typeCases)
    {
        var body = typeCases
            ? $"shape Card {{\n  M: Integer\n}}\n\nunion {name}(Card) {{\n  Other(K: Integer)\n}}\n\n"
              + $"pure Read(k: {name}): Integer\n  verify \"read\" {{\n    (Card {{ M: 2 }}) == 2\n    (Other(3)) == 3\n  }}\n"
              + "{\n  return match k {\n    Card c => c.M\n    Other(x) => x\n  };\n}\n"
            : $"union {name} {{\n  Other(K: Integer)\n  Nothing\n}}\n\n"
              + $"pure Read(k: {name}): Integer\n  verify \"read\" {{\n    ({name}.Other(3)) == 3\n    ({name}.Nothing) == 0\n  }}\n"
              + $"{{\n  return match k {{\n    {name}.Other(x) => x\n    {name}.Nothing => 0\n  }};\n}}\n";
        AssertCompilesAndRuns(name, "module Test.C1\n\n" + body, rows: 2);
    }

    /// <summary>
    /// An error kind may take the name of a member of <c>object</c> and stand
    /// beside another owner in one function's <c>rejects</c>: the rejection
    /// union's variant record for it is named <c>GetType_</c> (or
    /// <c>MemberwiseClone_</c>, <c>ReferenceEquals_</c>), since a record named
    /// <c>GetType</c> would hide the member <c>object</c> gives its
    /// <c>Variants</c> class (CS0108). The module analyses clean, compiles with
    /// the hiding warnings as errors, and runs a row for each owner Verified.
    /// </summary>
    [Theory]
    [InlineData("GetType")]
    [InlineData("MemberwiseClone")]
    [InlineData("ReferenceEquals")]
    public void ARejectionUnionOwnerNamedLikeAMemberOfObject_NamesItsVariantApart(string name)
    {
        var source = "module Test.C1\n\n"
            + $"error {name} {{ Bad }}\n\nerror Fault {{ Worse }}\n\n"
            + $"pure Pick(x: Integer): Integer\n  rejects {name}.Bad | Fault.Worse\n"
            + $"  check x != 0 rejects {name}.Bad\n  check x != 1 rejects Fault.Worse\n"
            + $"  verify \"pick\" {{\n    (2) == 2\n    (0) rejects {name}.Bad\n    (1) rejects Fault.Worse\n  }}\n"
            + "{\n  return x;\n}\n";
        var errors = Errors(source);
        Assert.True(errors.Count == 0, string.Join("; ", errors.Select(e => $"{e.Code} {e.Location.Line}: {e.Message}")));
        var run = Compile([(1, source)]);
        Assert.True(run.Assembly is not null, string.Join("; ", run.Failed.Values));
        var variants = run.Assembly!.GetTypes()
            .Where(type => type.DeclaringType is { Name: "Variants" })
            .Select(type => type.Name)
            .ToList();
        Assert.Contains(name + "_", variants);
        Assert.Contains("Fault", variants);
        Assert.DoesNotContain(name, variants);
        var states = Trulic.Verification.VerificationExecutor.Run(EmittedManifest.EntriesIn(run.Assembly!))
            .Where(r => r.Claim == Trulic.Verification.ModuleVcClaim.None)
            .Select(r => r.State)
            .ToList();
        Assert.Equal(3, states.Count);
        Assert.All(states, state => Assert.Equal(Trulic.Verification.VerificationState.Verified, state));
    }

    /// <summary>
    /// An inline case with a payload of a union with type cases may take the
    /// name of a method its struct declares (<c>Parse</c>, <c>ParseDraft</c>,
    /// <c>ParseAt</c>, <c>TryGet</c>): its factory is an overload of that
    /// method, as a plain union's is. Each analyses clean, compiles and
    /// runs every row Verified, built, matched and verified from a function.
    /// </summary>
    [Theory]
    [InlineData("Parse")]
    [InlineData("ParseDraft")]
    [InlineData("ParseAt")]
    [InlineData("TryGet")]
    public void ATypeUnionCaseWithAPayloadNamedLikeAStructMethod_CompilesAndRunsItsRows(string name)
    {
        var body = $"shape Card {{\n  M: Integer\n}}\n\nunion Pay(Card) {{\n  {name}(K: Integer)\n}}\n\n"
            + $"pure Read(p: Pay): Integer\n  verify \"read\" {{\n    (Card {{ M: 2 }}) == 2\n    ({name}(3)) == 3\n  }}\n"
            + $"{{\n  return match p {{\n    Card c => c.M\n    {name}(x) => x\n  }};\n}}\n";
        AssertCompilesAndRuns(name, "module Test.C1\n\n" + body, rows: 2);
    }

    private static readonly Dictionary<string, string> NamedLikeItsField = new(StringComparer.Ordinal)
    {
        ["positional payload"] =
            "union K {\n  Other(K: Integer)\n  Nothing\n}\n\n"
            + "pure Read(k: K): Integer\n  verify \"read\" {\n    (K.Other(3)) == 3\n    (K.Nothing) == 0\n  }\n"
            + "{\n  return match k {\n    K.Other(n) => n\n    K.Nothing => 0\n  };\n}\n",
        ["record payload"] =
            "union K {\n  Other(K: Integer, M: Integer)\n  Nothing\n}\n\n"
            + "pure Read(k: K): Integer\n  verify \"read\" {\n    (K.Other { K: 3, M: 4 }) == 7\n    (K.Nothing) == 0\n  }\n"
            + "{\n  return match k {\n    K.Other { K: a, M: b } => a + b\n    K.Nothing => 0\n  };\n}\n",
        ["generic union"] =
            "union K<T> {\n  Other(K: T)\n  Nothing\n}\n\n"
            + "pure Read(k: K<Integer>): Integer\n  verify \"read\" {\n    (K.Other(3)) == 3\n    (K.Nothing) == 0\n  }\n"
            + "{\n  return match k {\n    K.Other(n) => n\n    K.Nothing => 0\n  };\n}\n",
        ["type union"] =
            "shape Card {\n  M: Integer\n}\n\nunion K(Card) {\n  Other(K: Integer)\n}\n\n"
            + "pure Read(k: K): Integer\n  verify \"read\" {\n    (Card { M: 2 }) == 2\n    (Other(3)) == 3\n  }\n"
            + "{\n  return match k {\n    Card c => c.M\n    Other(n) => n\n  };\n}\n",
        ["transition state"] =
            "union K {\n  Open(K: Integer)\n  Done\n\n  transitions {\n    Finish {\n      Open => Done\n    }\n\n"
            + "    verify \"finish\" {\n      Finish(K.Open(1)) is K.Done\n    }\n  }\n}\n",
        ["command parameter"] =
            "union K {\n  Open\n  Done\n\n  transitions {\n    init Open\n\n    Finish(k: Integer) {\n      Open => Done\n    }\n\n"
            + "    verify \"finish\" {\n      Finish(K.Open, 1) is K.Done\n    }\n  }\n}\n",
        ["error control"] =
            "error K {\n  Bad(K: Integer)\n  Worse\n}\n\n"
            + "pure Make(a: Integer): Integer\n  rejects K.Bad\n  check a != 3 rejects K.Bad(a)\n"
            + "  verify \"make\" {\n    (1) == 1\n    (3) rejects K.Bad\n  }\n{\n  return a;\n}\n",
    };

    /// <summary>
    /// A transition may not take the name of a member its block emits beside
    /// its entries (TRULIC2104), and only of one it emits. A block with facts
    /// emits <c>Apply(state, fact)</c> and <c>Replay(state, facts)</c> whether
    /// or not it generates commands; a block that generates commands adds
    /// <c>Apply(state, command)</c>, <c>Replay</c> and the nested
    /// <c>Command</c>; a generic block, or one whose transitions overload a
    /// name, generates no commands. Each cell is compiled past analysis:
    /// <c>fails</c> is refused and its C# fails, <c>held</c> is refused by name
    /// though its C# compiles as an overload, and <c>free</c> analyses clean and
    /// compiles.
    /// </summary>
    [Theory]
    [InlineData("facts", "Apply", "fails")]
    [InlineData("facts", "Replay", "held")]
    [InlineData("facts", "Command", "fails")]
    [InlineData("overloaded facts", "Apply", "fails")]
    [InlineData("overloaded facts", "Replay", "held")]
    [InlineData("overloaded facts", "Command", "free")]
    [InlineData("generic", "Apply", "free")]
    [InlineData("generic", "Replay", "free")]
    [InlineData("generic", "Command", "free")]
    [InlineData("overloaded", "Apply", "free")]
    [InlineData("overloaded", "Replay", "free")]
    [InlineData("overloaded", "Command", "free")]
    [InlineData("decorating", "Apply", "held")]
    [InlineData("decorating", "Replay", "free")]
    [InlineData("decorating", "Command", "fails")]
    [InlineData("whole record", "IsTerminal", "free")]
    [InlineData("generic", "GetType", "free")]
    [InlineData("overloaded", "ToString", "free")]
    [InlineData("overloaded", "IsTerminal", "held")]
    public void ATransitionNamedLikeABlockMember_IsRefusedExactlyWhereTheBlockEmitsIt(string block, string name, string outcome)
    {
        var source = "module Test.C1\n\n" + BlockWithTransition(block, name);
        var errors = Errors(source);
        var run = Compile([(1, source)]);
        if (outcome == "free")
        {
            Assert.True(errors.Count == 0, $"{block} {name}: " + string.Join("; ", errors.Select(e => $"{e.Code} {e.Location.Line}: {e.Message}")));
            Assert.True(run.Assembly is not null, $"{block} {name}: {string.Join("; ", run.Failed.Values)}");
            return;
        }
        Assert.True(errors.Count > 0 && errors.All(e => e.Code == "TRULIC2104"),
            $"{block} {name}: expected TRULIC2104, got " + string.Join("; ", errors.Select(e => $"{e.Code} {e.Location.Line}: {e.Message}")));
        Assert.Contains(errors, e => e.Message.Contains($".{name}'", StringComparison.Ordinal));
        if (outcome == "fails")
            Assert.True(run.Failed.ContainsKey(1), $"{block} {name}: refused, but its C# compiles past analysis");
        else
            Assert.True(run.Assembly is not null, $"{block} {name}: listed as held, but its C# fails: {string.Join("; ", run.Failed.Values)}");
    }

    private static string BlockWithTransition(string block, string n) => block switch
    {
        "facts" or "overloaded facts" =>
            "union Ev {\n  Bumped\n  Reset\n}\n\nunion St {\n  Open\n  Shut\n\n  transitions {\n    init Open\n    Go: Open => Shut\n"
            + (block == "overloaded facts" ? "    Go(x: Integer): Open => Shut\n" : "")
            + $"    {n}(e: Ev): Open => Shut\n    Ev {{\n      Bumped: _ => unchanged\n      Reset: _ => Open\n    }}\n  }}\n}}\n",
        "generic" =>
            $"shape Door<T> {{\n  Q: Integer\n  V: T\n\n  transitions {{\n    {n}(x: Integer) {{\n      _ => with {{ Q: x }}\n    }}\n  }}\n}}\n",
        "overloaded" =>
            "union St {\n  Open\n  Shut\n\n  transitions {\n    init Open\n    Go: Open => Shut\n    Go(x: Integer): Open => Shut\n"
            + $"    {n}(x: Integer): Open => Shut\n  }}\n}}\n",
        "whole record" =>
            $"shape Door {{\n  Q: Integer\n\n  transitions {{\n    init {{ Q: 0 }}\n\n    {n}(x: Integer) {{\n      _ => with {{ Q: x }}\n    }}\n  }}\n}}\n",
        "decorating" =>
            $"union St {{\n  Open\n  Shut\n\n  transitions {{\n    init Open\n    {n}(x: Integer): Open => Shut\n  }}\n}}\n\n"
            + $"shape Door {{\n  State: St\n  N: Integer\n\n  transitions on State {{\n    {n}\n      with {{ N: 1 }}\n  }}\n}}\n",
        _ => throw new ArgumentOutOfRangeException(nameof(block), block, null),
    };

    /// <summary>
    /// A transition or a function emits a static method; where that method
    /// takes no argument and no type parameter, a name that <c>object</c>'s
    /// own parameterless methods use (<c>GetType</c>, <c>MemberwiseClone</c>
    /// CS0108; <c>ToString</c>, <c>GetHashCode</c> CS0114) hides one, and the
    /// name is TRULIC2169. That is a creation transition without
    /// parameters in a block without capabilities, whatever else the block
    /// generates, and a function without parameters. With parameters, or for
    /// a transition that takes its state, the method is an overload and the
    /// name is free: so is a generic block's entry, whose method carries the
    /// declaring type's parameters, a block's entry that takes its
    /// capabilities, and a contextual function that takes its capability.
    /// Where the block generates <c>Command</c>, the transition's record
    /// hides the member anyway. A refusal names the warning the host gives:
    /// CS0114 where a method hides the virtual <c>ToString</c> or
    /// <c>GetHashCode</c>, CS0108 otherwise. Each cell is compiled past
    /// analysis.
    /// </summary>
    [Theory]
    [InlineData("overloaded creation", "GetType", "", "refused")]
    [InlineData("overloaded creation", "ToString", "", "refused")]
    [InlineData("overloaded creation", "GetHashCode", "", "refused")]
    [InlineData("overloaded creation", "MemberwiseClone", "", "refused")]
    [InlineData("overloaded creation", "GetType", "(x: Integer)", "free")]
    [InlineData("overloaded creation", "ToString", "(x: Integer)", "free")]
    [InlineData("overloaded", "GetType", "", "free")]
    [InlineData("overloaded", "ToString", "", "free")]
    [InlineData("decorated creation", "GetType", "", "refused")]
    [InlineData("decorated creation", "ToString", "", "refused")]
    [InlineData("decorated creation", "GetType", "(x: Integer)", "free")]
    [InlineData("commands creation", "GetType", "", "refused")]
    [InlineData("commands creation", "GetType", "(x: Integer)", "refused")]
    [InlineData("function", "GetType", "", "refused")]
    [InlineData("function", "ToString", "", "refused")]
    [InlineData("function", "GetHashCode", "", "refused")]
    [InlineData("function", "MemberwiseClone", "", "refused")]
    [InlineData("function", "GetType", "(a: Integer)", "free")]
    [InlineData("function", "ToString", "(a: Integer)", "free")]
    [InlineData("generic creation", "GetType", "", "free")]
    [InlineData("capability creation", "GetType", "", "free")]
    [InlineData("contextual function", "GetType", "", "free")]
    public void AMethodTakingNoArgument_IsRefusedWhereItHidesAMethodOfObject(
        string form, string name, string parameters, string outcome)
    {
        var source = "module Test.C1\n\n" + ParameterlessForm(form, name, parameters);
        var errors = Errors(source);
        var run = Compile([(1, source)]);
        if (outcome == "free")
        {
            Assert.True(errors.Count == 0, $"{form} {name}{parameters}: " + string.Join("; ", errors.Select(e => $"{e.Code} {e.Location.Line}: {e.Message}")));
            Assert.True(run.Assembly is not null, $"{form} {name}{parameters}: {string.Join("; ", run.Failed.Values)}");
            return;
        }
        Assert.True(errors is [{ Code: "TRULIC2169" } only] && only.Message.Contains($"`{name}`", StringComparison.Ordinal),
            $"{form} {name}{parameters}: expected one TRULIC2169 naming it, got " + string.Join("; ", errors.Select(e => $"{e.Code} {e.Location.Line}: {e.Message}")));
        Assert.True(run.Failed.ContainsKey(1), $"{form} {name}{parameters}: refused, but its C# compiles past analysis");
        if (form != "commands creation")
        {
            var warning = name is "ToString" or "GetHashCode" ? "CS0114" : "CS0108";
            Assert.Contains($"({warning})", errors[0].Message, StringComparison.Ordinal);
            Assert.StartsWith(warning, run.Failed[1], StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A generic record's example named <c>ToString</c> or <c>GetHashCode</c>
    /// is a static property of its companion, not a method, so it hides the
    /// virtual member with CS0108, not CS0114: the refusal names CS0108, as
    /// the host does.
    /// </summary>
    [Theory]
    [InlineData("ToString")]
    [InlineData("GetHashCode")]
    public void AStaticPropertyHidingAVirtualMethod_NamesCS0108(string name)
    {
        var source = "module Test.C1\n\n"
            + $"shape S<T> {{\n  K: Integer\n  V: T\n  example {name}: S<Integer> {{\n    K: 1\n    V: 2\n  }}\n}}\n";
        var errors = Errors(source);
        var refusal = Assert.Single(errors);
        Assert.Equal("TRULIC2169", refusal.Code);
        Assert.Contains($"`{name}`", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("(CS0108)", refusal.Message, StringComparison.Ordinal);
        var run = Compile([(1, source)]);
        Assert.True(run.Failed.TryGetValue(1, out var why), "refused, but its C# compiles past analysis");
        Assert.StartsWith("CS0108", why, StringComparison.Ordinal);
    }

    private static string ParameterlessForm(string form, string n, string parameters) => form switch
    {
        "overloaded creation" =>
            "union St {\n  Open\n  Shut\n\n  transitions {\n    Go: Open => Shut\n    Go(x: Integer): Open => Shut\n"
            + $"    {n}{parameters}: init => Open\n  }}\n}}\n",
        "overloaded" =>
            "union St {\n  Open\n  Shut\n\n  transitions {\n    init Open\n    Go: Open => Shut\n    Go(x: Integer): Open => Shut\n"
            + $"    {n}{parameters}: Shut => Open\n  }}\n}}\n",
        "decorated creation" =>
            $"union St {{\n  Open\n  Shut\n\n  transitions {{\n    {n}{parameters}: init => Open\n    Go: Open => Shut\n  }}\n}}\n\n"
            + "shape Door {\n  State: St\n  N: Integer\n\n  transitions on State {\n    Go\n      with { N: 1 }\n  }\n}\n",
        "commands creation" =>
            $"union St {{\n  Open\n  Shut\n\n  transitions {{\n    {n}{parameters}: init => Open\n    Go: Open => Shut\n  }}\n}}\n",
        "generic creation" =>
            $"union Box<T> {{\n  Empty\n  Full(V: T)\n\n  transitions {{\n    {n}{parameters}: init => Empty\n    Clear: Full => Empty\n  }}\n}}\n",
        "capability creation" =>
            "union St {\n  Open\n  Shut\n\n  transitions {\n    using [Moment]\n    Go: Open => Shut\n    Go(x: Integer): Open => Shut\n"
            + $"    {n}{parameters}: init => Open\n  }}\n}}\n",
        "contextual function" =>
            $"contextual {n}(): Instant\n  using [Moment]\n  verify \"f\" {{\n    (Moment: \"2026-06-11T09:30:00Z\") == \"2026-06-11T09:30:00Z\"\n  }}\n{{\n  return Moment;\n}}\n",
        "function" =>
            $"pure {n}{(parameters.Length == 0 ? "()" : parameters)}: Integer\n  verify \"f\" {{\n    ({(parameters.Length == 0 ? "" : "1")}) == 1\n  }}\n{{\n  return 1;\n}}\n",
        _ => throw new ArgumentOutOfRangeException(nameof(form), form, null),
    };

    private static string Source(Position position, string name, int index) =>
        $"module Test.C{index}\n\n" + position.Body(name);

    private static List<Diagnostics.Diagnostic> Errors(string source) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)];

    /// <summary>The names of every member the module's types declare or
    /// inherit from <c>object</c>, by the name a Trulic declaration spells.</summary>
    private static List<string> MemberNames(Assembly assembly, string module)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static
            | BindingFlags.DeclaredOnly;
        var names = new SortedSet<string>(StringComparer.Ordinal);
        var members = assembly.GetTypes().Where(t => t.Namespace == module)
            .SelectMany(t => t.GetMembers(all).Select(m => m.Name).Append(t.Name))
            .Concat(typeof(object).GetMembers(all).Select(m => m.Name));
        foreach (var member in members)
        {
            var name = member[(member.LastIndexOf('.') + 1)..];
            if (Regex.Match(name, "^<([A-Z][A-Za-z0-9]*)>\\$$") is { Success: true } kept)
                name = kept.Groups[1].Value;
            if (Regex.IsMatch(name, "^[A-Z][A-Za-z0-9]*$"))
                names.Add(name);
        }
        return [.. names];
    }

    private sealed record Run(Assembly? Assembly, Dictionary<int, string> Failed);

    /// <summary>Emits each cell past analysis as its own module and compiles
    /// them together; a host error names the cell its file belongs to. A
    /// member that hides one <c>object</c> gives (CS0108, or CS0114 for a
    /// virtual one) is an error here, as in a host that treats warnings as
    /// errors: the generated files carry no suppression, so the warning
    /// reaches the host's build.</summary>
    private static Run Compile(IReadOnlyList<(int Index, string Source)> cells)
    {
        if (cells.Count == 0)
            return new Run(null, []);
        var trees = new List<SyntaxTree>();
        var failed = new Dictionary<int, string>();
        foreach (var (index, source) in cells)
        {
            try
            {
                var modules = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Modules;
                foreach (var (hint, text) in CodeGenPipeline.EmitProject(modules, [$"C{index}.trulic"], config: null))
                    trees.Add(CSharpSyntaxTree.ParseText(text, path: $"C{index}/{hint}"));
            }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException)
            {
                failed[index] = $"the emitter throws {e.GetType().Name}";
            }
        }
        var compilation = RoslynReferences.CreateCompilationWithHiddenMemberErrors(trees);
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        foreach (var error in result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
        {
            var cell = error.Location.SourceTree?.FilePath.Split('/')[0] ?? "";
            if (cell.StartsWith('C') && int.TryParse(cell[1..], out var index))
                failed.TryAdd(index, $"{error.Id} {error.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}");
        }
        return new Run(result.Success ? Assembly.Load(stream.ToArray()) : null, failed);
    }

    [GridPart]
    public sealed class ANameIsRefusedExactlyWhenTheHostFailsOnIt_Part0
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(RecordMemberNameGridTests.PositionIds(), 0);
        [Theory, MemberData(nameof(Cells))]
        public void ANameIsRefusedExactlyWhenTheHostFailsOnIt(string id) =>
            RecordMemberNameGridTests.ANameIsRefusedExactlyWhenTheHostFailsOnIt(id);
    }

    [GridPart]
    public sealed class ANameIsRefusedExactlyWhenTheHostFailsOnIt_Part1
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(RecordMemberNameGridTests.PositionIds(), 1);
        [Theory, MemberData(nameof(Cells))]
        public void ANameIsRefusedExactlyWhenTheHostFailsOnIt(string id) =>
            RecordMemberNameGridTests.ANameIsRefusedExactlyWhenTheHostFailsOnIt(id);
    }

    [GridPart]
    public sealed class ANameIsRefusedExactlyWhenTheHostFailsOnIt_Part2
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(RecordMemberNameGridTests.PositionIds(), 2);
        [Theory, MemberData(nameof(Cells))]
        public void ANameIsRefusedExactlyWhenTheHostFailsOnIt(string id) =>
            RecordMemberNameGridTests.ANameIsRefusedExactlyWhenTheHostFailsOnIt(id);
    }

    [GridPart]
    public sealed class ANameIsRefusedExactlyWhenTheHostFailsOnIt_Part3
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(RecordMemberNameGridTests.PositionIds(), 3);
        [Theory, MemberData(nameof(Cells))]
        public void ANameIsRefusedExactlyWhenTheHostFailsOnIt(string id) =>
            RecordMemberNameGridTests.ANameIsRefusedExactlyWhenTheHostFailsOnIt(id);
    }
}
