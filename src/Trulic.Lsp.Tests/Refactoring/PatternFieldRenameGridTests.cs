using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Handlers;
using Trulic.Lsp.Refactoring;

namespace Trulic.Lsp.Tests.Refactoring;

/// <summary>
/// A field renamed is renamed at every place a pattern writes it, and nowhere
/// else (§4.7.6). The fixtures are templates whose renamable names are
/// markers (<c>«IN»</c> for <c>Box.In</c>, <c>«A»</c> for <c>Inner.A</c>,
/// <c>«ITEM»</c> for the error field <c>Fault.Bad.Item</c>), so the expected
/// edits, the rewritten modules and the definition of every written
/// occurrence come from the template, never from the symbol graph.
/// <para>
/// GENERAL axes: ten contexts a record pattern stands in (an arm, a table
/// cell, a record field, <c>Some(…)</c>, a union case's positional payload
/// bare and qualified, a handling kind's positional payload bare and
/// qualified, and the same kind bound whole, <c>Bad e(…)</c>, bare and
/// qualified) × four spellings (an explicit nested record, a headless nested
/// record, a path, and paths that share a head around a same-named field of
/// the outer record) × the two renamed fields. NAMED axes: a named handling
/// kind, bare, qualified, and bound whole (<c>Bad e { … }</c>) bare and
/// qualified, × three spellings of its record field × the three renamed
/// fields. Both are crossed with where the owner is declared
/// (this module, a normal import, a selective import) and with a same-named
/// decoy (absent, or a local record whose fields share the renamed names,
/// used in a pattern of the same module). Every cell: the modules analyse
/// clean, the rename edits exactly the marked places, references with the
/// declaration are the same set, every marked place goes to its declaration,
/// and the rewritten modules analyse clean.
/// </para>
/// <para>
/// The axes are hand-kept: no owner enumerates the places a pattern stands,
/// so a context missing here is a cell no test runs. The wrapper depth is one;
/// <see cref="MixedDepth_RenamesThroughBothWrappers"/> holds two mixed-depth
/// controls. The decoy axis is a same-named field of another record. A
/// same-named type is not a decoy axis: under a normal import it meets a local
/// one as TRULIC2003, and beside a selective import that leaves it out only an
/// explicit nested head changes meaning (TRULIC2147), while the path and the
/// headless spelling stay legal. Those cases are their own controls:
/// <see cref="ARename_DoesNotReachASameNamedTypeOfAnotherModule"/> and
/// <see cref="ARename_DistinguishesAHiddenImportedTypeFromALocalOne"/>.
/// </para>
/// </summary>
public class PatternFieldRenameGridTests
{
    public enum Field { BoxIn, InnerA, BadItem, ChannelEmail, LocalA }

    private static readonly Field[] PatternFields = [Field.BoxIn, Field.InnerA];
    private static readonly Field[] MarkedFields =
        [.. PatternFields, Field.BadItem, Field.ChannelEmail, Field.LocalA];

    private static readonly (string Id, string Body)[] Contexts =
    [
        ("arm", "return match b {\n    «P» => 1\n    _ => 0\n  };"),
        ("table-cell", "return match (b, b) {\n    («P», _) => 1,\n    (_, _) => 0\n  };"),
        ("record-field", "return match h {\n    Holder { Bx: «P» } => 1\n    _ => 0\n  };"),
        ("some", "return match o {\n    Some(«P») => 1\n    _ => 0\n  };"),
        ("union-payload", "return match w {\n    Boxed(«P») => 1\n    _ => 0\n  };"),
        ("qualified-union-payload", "return match w {\n    Wrap.Boxed(«P») => 1\n    _ => 0\n  };"),
        ("handling-payload", "return match Check(b) {\n    Bad(«P») => 1\n    Worse => 2\n    v => v\n    _ => 0\n  };"),
        ("qualified-handling-payload", "return match Check(b) {\n    Fault.Bad(«P») => 1\n    Fault.Worse => 2\n    v => v\n    _ => 0\n  };"),
        ("bound-handling-payload", "return match Check(b) {\n    Bad e(«P») => 1\n    Worse => 2\n    v => v\n    _ => 0\n  };"),
        ("bound-qualified-handling-payload", "return match Check(b) {\n    Fault.Bad e(«P») => 1\n    Fault.Worse => 2\n    v => v\n    _ => 0\n  };"),
    ];

    private static readonly (string Id, string Pattern)[] Spellings =
    [
        ("explicit-nested", "Box { «IN»: Inner { «A»: 1 } }"),
        ("headless-nested", "Box { «IN»: { «A»: 1 } }"),
        ("path", "Box { «IN».«A»: 1 }"),
        ("shared-head-around-a-same-named-field", "Box { «IN».«A»: 1, A: 2, «IN».B: 3 }"),
    ];

    private static readonly (string Id, string Head, string Worse, string Pattern)[] NamedKinds =
    [
        ("bare-explicit", "Bad", "Worse", "Bad { «ITEM»: Box { «IN»: { «A»: 1 } } }"),
        ("bare-path-in-record", "Bad", "Worse", "Bad { «ITEM»: Box { «IN».«A»: 1 } }"),
        ("bare-path", "Bad", "Worse", "Bad { «ITEM».«IN».«A»: 1 }"),
        ("qualified-explicit", "Fault.Bad", "Fault.Worse", "Fault.Bad { «ITEM»: Box { «IN»: { «A»: 1 } } }"),
        ("qualified-path-in-record", "Fault.Bad", "Fault.Worse", "Fault.Bad { «ITEM»: Box { «IN».«A»: 1 } }"),
        ("qualified-path", "Fault.Bad", "Fault.Worse", "Fault.Bad { «ITEM».«IN».«A»: 1 }"),
        ("bound-explicit", "Bad e", "Worse", "Bad e { «ITEM»: Box { «IN»: { «A»: 1 } } }"),
        ("bound-path-in-record", "Bad e", "Worse", "Bad e { «ITEM»: Box { «IN».«A»: 1 } }"),
        ("bound-path", "Bad e", "Worse", "Bad e { «ITEM».«IN».«A»: 1 }"),
        ("bound-qualified-explicit", "Fault.Bad e", "Fault.Worse", "Fault.Bad e { «ITEM»: Box { «IN»: { «A»: 1 } } }"),
        ("bound-qualified-path-in-record", "Fault.Bad e", "Fault.Worse", "Fault.Bad e { «ITEM»: Box { «IN».«A»: 1 } }"),
        ("bound-qualified-path", "Fault.Bad e", "Fault.Worse", "Fault.Bad e { «ITEM».«IN».«A»: 1 }"),
    ];

    private static readonly string[] Resolutions = ["local", "import", "selective-import"];

    private const string Owner = """
        shape Inner {
          «A»: Integer
          B: Integer
        }

        shape Box {
          «IN»: Inner
          A: Integer
        }

        shape Holder {
          Bx: Box
        }

        union Wrap {
          Boxed(B: Box)
        }

        error Fault {
          Bad(«ITEM»: Box)
          Lost(Opt: Option<Box>)
          Worse
        }

        pure Check(b: Box): Integer
          rejects Fault
        {
          if (b.A == 0) {
            reject Fault.Bad(b);
          }
          if (b.A < 0) {
            reject Fault.Worse;
          }
          if (b.A == 9) {
            reject Fault.Lost(Some(b));
          }
          return b.A;

          verify "checks" {
            (Box { «IN»: Inner { «A»: 1, B: 1 }, A: 1 }) == 1
            (Box { «IN»: Inner { «A»: 1, B: 1 }, A: 0 }) rejects Fault.Bad
            (Box { «IN»: Inner { «A»: 1, B: 1 }, A: -1 }) rejects Fault.Worse
            (Box { «IN»: Inner { «A»: 1, B: 1 }, A: 9 }) rejects Fault.Lost
          }
        }
        """;

    private const string Decoy = """


        shape Shelf {
          In: Integer
          A: Integer
          Item: Integer
        }

        pure Shelve(s: Shelf): Integer {
          return match s {
            Shelf { In: 1, A: 2, Item: 3 } => 1
            _ => 0
          }
        }
        """;

    public static TheoryData<string, string, Field, string, bool> GeneralCells()
    {
        var data = new TheoryData<string, string, Field, string, bool>();
        foreach (var (context, _) in Contexts)
            foreach (var (spelling, _) in Spellings)
                foreach (var field in PatternFields)
                    foreach (var resolution in Resolutions)
                        foreach (var decoy in new[] { false, true })
                            data.Add(context, spelling, field, resolution, decoy);
        return data;
    }

    public static TheoryData<string, Field, string, bool> NamedCells()
    {
        var data = new TheoryData<string, Field, string, bool>();
        foreach (var (kind, _, _, _) in NamedKinds)
            foreach (var field in new[] { Field.BadItem, Field.BoxIn, Field.InnerA })
                foreach (var resolution in Resolutions)
                    foreach (var decoy in new[] { false, true })
                        data.Add(kind, field, resolution, decoy);
        return data;
    }

    [Theory]
    [MemberData(nameof(GeneralCells))]
    public void APatternField_IsRenamedAtEveryWrittenPlace(
        string context, string spelling, Field field, string resolution, bool decoy)
    {
        var body = Contexts.Single(c => c.Id == context).Body
            .Replace("«P»", Spellings.Single(s => s.Id == spelling).Pattern, StringComparison.Ordinal);
        AssertCell(body, field, resolution, decoy);
    }

    [Theory]
    [MemberData(nameof(NamedCells))]
    public void ANamedHandlingKindsField_IsRenamedAtEveryWrittenPlace(
        string kind, Field field, string resolution, bool decoy)
    {
        var (_, _, worse, pattern) = NamedKinds.Single(k => k.Id == kind);
        AssertCell($"return match Check(b) {{\n    {pattern} => 1\n    {worse} => 2\n    v => v\n    _ => 0\n  }};", field, resolution, decoy);
    }

    /// <summary>Two mixed-depth controls: <c>Some</c> inside a named handling
    /// payload's record, and a named union payload inside <c>Some</c>. The
    /// grid's wrapper depth is one; these hold that a walk does not stop at
    /// the second wrapper.</summary>
    [Theory]
    [InlineData("return match Check(b) {\n    Lost { Opt: Some(Box { «IN».«A»: 1 }) } => 1\n    Worse => 2\n    v => v\n    _ => 0\n  };", Field.InnerA)]
    [InlineData("return match ow {\n    Some(Wrap.Boxed { B: Box { «IN».«A»: 1 } }) => 1\n    _ => 0\n  };", Field.InnerA)]
    [InlineData("return match ow {\n    Some(Boxed(Box { «IN».«A»: 1 })) => 1\n    _ => 0\n  };", Field.BoxIn)]
    public void MixedDepth_RenamesThroughBothWrappers(string body, Field field) =>
        AssertCell(body, field, "import", decoy: false);

    /// <summary>A record of this module with a field of the renamed name,
    /// beside a selectively imported owner: renaming the imported
    /// <c>Inner.A</c> leaves the local <c>Local.A</c> and its pattern
    /// alone.</summary>
    [Fact]
    public void ASameNamedLocalRecord_IsNotTheImportedOne()
    {
        const string extra = "\n\nshape Local {\n  A: Integer\n}\n\npure Near(l: Local): Integer {\n  return match l {\n    Local { A: 4 } => 1\n    _ => 0\n  }\n}\n";
        AssertCell("return match b {\n    Box { «IN».«A»: 1 } => 1\n    _ => 0\n  };", Field.InnerA, "selective-import", decoy: false, hostExtra: extra);
    }

    /// <summary>
    /// A rename does not reach a type of the same name in another module.
    /// <c>Rn.Decoy</c> declares its own <c>Inner</c> and <c>Box</c>, with a
    /// pattern over them, and the host imports it only for <c>Spare</c>.
    /// Renaming the host's <c>Inner.A</c> edits only the host's places, and
    /// the decoy module stays as it was. A normal import of a module whose
    /// <c>Inner</c> meets a local <c>Inner</c> is TRULIC2003, so that is no
    /// cell (see <see cref="ARename_DistinguishesAHiddenImportedTypeFromALocalOne"/>
    /// for a selective import beside a local <c>Inner</c>).
    /// </summary>
    [Fact]
    public void ARename_DoesNotReachASameNamedTypeOfAnotherModule()
    {
        const string decoyModule = "module Rn.Decoy\n\nshape Inner {\n  A: Integer\n}\n\nshape Box {\n  In: Inner\n}\n\nshape Spare {\n  Z: Integer\n}\n\npure Far(b: Box): Integer {\n  return match b {\n    Box { In.A: 5 } => 1\n    _ => 0\n  }\n}\n";
        AssertCell("return match b {\n    Box { «IN».«A»: 1 } => 1\n    _ => 0\n  };", Field.InnerA, "local", decoy: true,
            hostExtra: "\n\npure Spared(s: Spare): Integer {\n  return s.Z\n}\n", hostImport: "import Rn.Decoy { Spare }\n\n",
            extraDocs: [("file:///decoy.trulic", decoyModule)]);
    }

    /// <summary>
    /// A selective import that leaves out <c>Rn.Lib</c>'s <c>Inner</c>, beside
    /// a local <c>Inner</c> with a field of the same name: the path and the
    /// headless spelling over <c>Box.In</c> read the imported <c>Inner</c>
    /// (legal), and only an explicit <c>Inner { … }</c> head would name the
    /// local one (TRULIC2147). Renaming the imported <c>Inner.A</c> edits the
    /// library and the path's and the headless destructure's <c>A</c>;
    /// renaming the local <c>Inner.A</c> edits the local declaration and its
    /// own pattern. Neither reaches the other.
    /// </summary>
    [Theory]
    [InlineData(Field.InnerA)]
    [InlineData(Field.LocalA)]
    public void ARename_DistinguishesAHiddenImportedTypeFromALocalOne(Field field)
    {
        const string library = "module Rn.Lib\n\nshape Inner {\n  «A»: Integer\n}\n\nshape Box {\n  In: Inner\n}\n";
        const string host = "module Rn.Host\n\nimport Rn.Lib { Box }\n\nshape Inner {\n  «LA»: Integer\n}\n\n"
            + "pure Pick(b: Box, l: Inner): Integer {\n  return match b {\n    Box { In.«A»: 1 } => 1\n"
            + "    Box { In: { «A»: 3 } } => 3\n    _ => match l {\n      Inner { «LA»: 2 } => 2\n      _ => 0\n    }\n  };\n}\n";
        var templates = field == Field.InnerA
            ? new List<(string, string)> { (OwnerUri, library), (HostUri, host) }
            : [(HostUri, host), (OwnerUri, library)];
        AssertTemplates(templates, field);
    }

    private const string FormsOwner = """


        shape Other {
          Z: Integer
        }

        union Gen<T> {
          Held(V: T)
          Empty
        }

        type BoxA: Box

        union Hold(Box, Other)

        enum Channel {
          «EMAIL»
          Sms
        }

        union Tag {
          Via(C: Channel)
        }
        """;

    /// <summary>
    /// Further pattern forms, each with the path and the nested spelling where
    /// the language takes it, under a normal import: a whole-pattern binding,
    /// a path of three segments, a generic union's payload at the instance the
    /// arm matches, a position typed by an alias of the record, a record a
    /// type case holds, and an enum case in a positional payload. A binder,
    /// a field and a case keep separate references.
    /// </summary>
    [Theory]
    [InlineData("binding-path", "match w {\n    Boxed bx(Box { «IN».«A»: 1 }) => 1\n    _ => 0\n  }", "w: Wrap", Field.InnerA)]
    [InlineData("binding-nested", "match w {\n    Boxed bx(Box { «IN»: { «A»: 1 } }) => 1\n    _ => 0\n  }", "w: Wrap", Field.BoxIn)]
    [InlineData("three-segments", "match h {\n    Holder { Bx.«IN».«A»: 1 } => 1\n    _ => 0\n  }", "h: Holder", Field.InnerA)]
    [InlineData("generic-payload-path", "match g {\n    Held(Box { «IN».«A»: 1 }) => 1\n    _ => 0\n  }", "g: Gen<Box>", Field.InnerA)]
    [InlineData("generic-payload-nested", "match g {\n    Held(Box { «IN»: { «A»: 1 } }) => 1\n    _ => 0\n  }", "g: Gen<Box>", Field.BoxIn)]
    [InlineData("alias-position-path", "match ba {\n    { «IN».«A»: 1 } => 1\n    _ => 0\n  }", "ba: BoxA", Field.InnerA)]
    [InlineData("type-case-path", "match hd {\n    Box { «IN».«A»: 1 } => 1\n    _ => 0\n  }", "hd: Hold", Field.InnerA)]
    [InlineData("type-case-nested", "match hd {\n    Box { «IN»: { «A»: 1 } } => 1\n    _ => 0\n  }", "hd: Hold", Field.BoxIn)]
    [InlineData("enum-case-in-payload", "match t {\n    Via(«EMAIL») => 1\n    _ => 0\n  }", "t: Tag", Field.ChannelEmail)]
    [InlineData("alias-position-named-head", "match ba {\n    BoxA { «IN».«A»: 1 } => 1\n    _ => 0\n  }", "ba: BoxA", Field.InnerA)]
    public void AFurtherPatternForm_IsRenamedAtEveryWrittenPlace(string id, string match, string parameter, Field field)
    {
        Assert.False(string.IsNullOrEmpty(id));
        var extra = $"\n\npure Form({parameter}): Integer {{\n  return {match}\n}}\n";
        AssertCell("return 0;", field, "import", decoy: false, hostExtra: extra, ownerExtra: FormsOwner);
    }

    public static TheoryData<string, Field, string> GenericPayloadCells()
    {
        var data = new TheoryData<string, Field, string>();
        foreach (var spelling in GenericPayloadSpellings.Keys)
            foreach (var field in PatternFields)
                foreach (var resolution in Resolutions)
                    data.Add(spelling, field, resolution);
        return data;
    }

    private static readonly Dictionary<string, string> GenericPayloadSpellings = new(StringComparer.Ordinal)
    {
        ["positional-path"] = "Held(Box { «IN».«A»: 1 })",
        ["positional-nested"] = "Held(Box { «IN»: { «A»: 1 } })",
        ["named-path"] = "Held { V.«IN».«A»: 1 }",
        ["named-nested"] = "Held { V: Box { «IN»: { «A»: 1 } } }",
        ["named-path-in-record"] = "Held { V: Box { «IN».«A»: 1 } }",
    };

    /// <summary>
    /// A generic union's payload is read at the instance the arm matches: over
    /// a <c>Gen&lt;Box&gt;</c>, the payload <c>V: T</c> is a <c>Box</c>, so a
    /// path or a nested destructure through it renames <c>Box.In</c> and
    /// <c>Inner.A</c>, positional and named, under each owner resolution.
    /// </summary>
    [Theory]
    [MemberData(nameof(GenericPayloadCells))]
    public void AGenericPayloadsField_IsRenamedAtTheInstance(string spelling, Field field, string resolution)
    {
        var extra = $"\n\npure Form(g: Gen<Box>): Integer {{\n  return match g {{\n    {GenericPayloadSpellings[spelling]} => 1\n    _ => 0\n  }}\n}}\n";
        AssertCell("return 0;", field, resolution, decoy: false, hostExtra: extra, ownerExtra: FormsOwner, selectiveExtra: ", Gen");
    }

    /// <summary>
    /// The routes beside a match pattern read the same fields: a transition's
    /// target construction and a guard over a source's whole binder or its
    /// record binding, a fact head that binds a record field, a type-case fact
    /// head that destructures its held record, an ordinary construction, and a
    /// verify row's <c>is { … }</c> expectation with a path or a nested block,
    /// whose items share the names before it. A path or a
    /// nested destructure in a source or a head is refused (TRULIC1014).
    /// </summary>
    [Theory]
    [InlineData("record-binding-source", """


        union Door {
          Open(Room: Inner)
          Shut

          transitions {
            Close {
              Open { Room: r } => Shut when r.«A» > 0
              Open => Shut
            }
          }
        }
        """, Field.InnerA)]
    [InlineData("fact-heads", """


        union Ev(Box) {
          Moved(Room: Inner)
          Stop
        }

        union Machine {
          Idle
          Running

          transitions {
            init Idle
            Ev {
              Moved { Room: r }: Idle => Running when r.«A» > 0
              Moved { Room: r }: _ => unchanged
              Box { «IN»: i }: Idle => Running when i.«A» > 0
              Box { «IN»: i }: _ => unchanged
              Stop: _ => unchanged
            }
          }
        }
        """, Field.InnerA)]
    [InlineData("type-case-fact-head", """


        union Ev(Box) {
          Stop
        }

        union Machine {
          Idle
          Running

          transitions {
            init Idle
            Ev {
              Box { «IN»: i }: Idle => Running when i.«A» > 0
              Box { «IN»: i }: _ => unchanged
              Stop: _ => unchanged
            }
          }
        }
        """, Field.BoxIn)]
    [InlineData("transition", """


        union Door {
          Open(Room: Inner)
          Shut

          transitions {
            Close {
              Open o => Shut when o.Room.«A» > 0
              Open => Shut
            }
            Reopen: Shut => Open(Inner { «A»: 1, B: 2 })
          }
        }
        """, Field.InnerA)]
    [InlineData("construction-and-expectation", """


        pure Make(n: Integer): Box
        {
          return Box { «IN»: Inner { «A»: n, B: 2 }, A: 3 };

          verify "makes" {
            (1) is { «IN».«A»: 1 }
          }
        }
        """, Field.InnerA)]
    [InlineData("nested-expectation", """


        shape Crate { Box: Box }

        pure Make(n: Integer): Crate
        {
          return Crate { Box: Box { «IN»: Inner { «A»: n, B: 2 }, A: 3 } };

          verify "makes" {
            (1) is { Box: { «IN»: { «A»: 1, B: > 1 }, A: 3 } }
          }
        }
        """, Field.InnerA)]
    [InlineData("nested-expectation-outer-name", """


        shape Crate { Box: Box }

        pure Make(n: Integer): Crate
        {
          return Crate { Box: Box { «IN»: Inner { «A»: n, B: 2 }, A: 3 } };

          verify "makes" {
            (1) is { Box: { «IN»: { «A»: 1, B: > 1 }, A: 3 } }
          }
        }
        """, Field.BoxIn)]
    [InlineData("nested-payload", """


        union Log { Kept(Box: Box, N: Integer) }
        error Full { Over(Box: Box, N: Integer) }

        pure Keep(b: Box, n: Integer): Integer rejects Full
        {
          if (n > 1) { reject Full.Over { Box: b, N: n } }
          emit Log.Kept { Box: b, N: n }
          return n

          verify "keeps" {
            (Box { «IN»: Inner { «A»: 1, B: 2 }, A: 3 }, 1) == 1 emits [Log.Kept { Box: { «IN»: { «A»: 1, B: 2 }, A: 3 }, N: 1 }]
            (Box { «IN»: Inner { «A»: 1, B: 2 }, A: 3 }, 1) == 1 emits [Kept { Box: { «IN»: { «A»: 1, B: > 1 } }, N: > 0 }]
            (Box { «IN»: Inner { «A»: 1, B: 2 }, A: 3 }, 2) rejects Full.Over { Box: { «IN»: { «A»: 1, B: > 1 }, A: 3 } }
            (Box { «IN»: Inner { «A»: 1, B: 2 }, A: 3 }, 2) rejects Over { Box.«IN».«A»: 1, Box: { «IN»: { B: 2 } } }
          }
        }
        """, Field.InnerA)]
    [InlineData("nested-payload-outer-name", """


        union Log { Kept(Box: Box, N: Integer) }
        error Full { Over(Box: Box, N: Integer) }

        pure Keep(b: Box, n: Integer): Integer rejects Full
        {
          if (n > 1) { reject Full.Over { Box: b, N: n } }
          emit Log.Kept { Box: b, N: n }
          return n

          verify "keeps" {
            (Box { «IN»: Inner { «A»: 1, B: 2 }, A: 3 }, 1) == 1 emits [Log.Kept { Box: { «IN»: { «A»: 1, B: 2 }, A: 3 }, N: 1 }]
            (Box { «IN»: Inner { «A»: 1, B: 2 }, A: 3 }, 1) == 1 emits [Kept { Box: { «IN»: { «A»: 1, B: > 1 } }, N: > 0 }]
            (Box { «IN»: Inner { «A»: 1, B: 2 }, A: 3 }, 2) rejects Full.Over { Box: { «IN»: { «A»: 1, B: > 1 }, A: 3 } }
            (Box { «IN»: Inner { «A»: 1, B: 2 }, A: 3 }, 2) rejects Over { Box.«IN».«A»: 1, Box: { «IN»: { B: 2 } } }
          }
        }
        """, Field.BoxIn)]
    public void AnAdjacentRoute_ReadsTheSameField(string id, string ownerExtra, Field field)
    {
        Assert.False(string.IsNullOrEmpty(id));
        AssertCell("return 0;", field, "import", decoy: false, ownerExtra: ownerExtra.ReplaceLineEndings("\n"));
    }

    // -----------------------------------------------------------------------

    private const string OwnerUri = "file:///lib.trulic";
    private const string HostUri = "file:///host.trulic";

    private static string Marker(Field field) => field switch
    {
        Field.BoxIn => "«IN»",
        Field.InnerA => "«A»",
        Field.ChannelEmail => "«EMAIL»",
        Field.LocalA => "«LA»",
        _ => "«ITEM»",
    };

    private static string Name(Field field) => field switch
    {
        Field.BoxIn => "In",
        Field.InnerA => "A",
        Field.ChannelEmail => "Email",
        Field.LocalA => "A",
        _ => "Item",
    };

    private static string Renamed(Field field) => Name(field) + "Renamed";

    /// <summary>A document rendered from a template: its text with each
    /// marker replaced, and where each occurrence of the renamed marker
    /// stands.</summary>
    private sealed record Rendered(string Uri, string Text, List<(int Line, int Column)> Places);

    private static Rendered Render(string uri, string template, Field renamed, bool apply)
    {
        var text = new StringBuilder();
        var places = new List<(int, int)>();
        var line = 1;
        var column = 1;
        for (var i = 0; i < template.Length;)
        {
            var marker = MarkedFields
                .FirstOrDefault(f => string.CompareOrdinal(template, i, Marker(f), 0, Marker(f).Length) == 0, (Field)(-1));
            if ((int)marker >= 0)
            {
                var name = marker == renamed && apply ? Renamed(marker) : Name(marker);
                if (marker == renamed) places.Add((line, column));
                text.Append(name);
                column += name.Length;
                i += Marker(marker).Length;
                continue;
            }
            var c = template[i++];
            text.Append(c);
            if (c == '\n') { line++; column = 1; }
            else column++;
        }
        return new Rendered(uri, text.ToString(), places);
    }

    private static List<(string Uri, string Template)> Templates(
        string body, string resolution, bool decoy, string hostExtra, string ownerExtra, string hostImport, string selectiveExtra)
    {
        var pick = "pure Pick(b: Box, h: Holder, o: Option<Box>, w: Wrap, ow: Option<Wrap>): Integer {\n  " + body + "\n}\n"
            + (decoy ? Decoy.ReplaceLineEndings("\n") : "") + hostExtra;
        var owner = Owner.ReplaceLineEndings("\n") + ownerExtra.ReplaceLineEndings("\n");
        return resolution switch
        {
            "local" => [(HostUri, "module Rn.Host\n\n" + hostImport + owner + "\n\n" + pick)],
            "import" => [(OwnerUri, "module Rn.Lib\n\n" + owner + "\n"), (HostUri, "module Rn.Host\n\nimport Rn.Lib\n\n" + hostImport + pick)],
            _ => [(OwnerUri, "module Rn.Lib\n\n" + owner + "\n"),
                (HostUri, "module Rn.Host\n\nimport Rn.Lib { Inner, Box, Holder, Wrap, Fault, Check" + selectiveExtra + " }\n\n" + hostImport + pick)],
        };
    }

    private static void AssertCell(
        string body, Field field, string resolution, bool decoy, string hostExtra = "", string ownerExtra = "",
        string hostImport = "", IReadOnlyList<(string Uri, string Text)>? extraDocs = null, string selectiveExtra = "")
    {
        var templates = Templates(body, resolution, decoy, hostExtra, ownerExtra, hostImport, selectiveExtra);
        templates.AddRange(extraDocs ?? []);
        AssertTemplates(templates, field);
    }

    /// <summary>The cell's assertions over documents given as templates; the
    /// declaration is the first marked place.</summary>
    private static void AssertTemplates(List<(string Uri, string Template)> templates, Field field)
    {
        var before = templates.Select(t => Render(t.Uri, t.Template, field, apply: false)).ToList();
        var after = templates.Select(t => Render(t.Uri, t.Template, field, apply: true)).ToList();
        AssertClean(before.Select(d => d.Text), "before the rename");

        var workspace = new TrulicWorkspace();
        foreach (var document in before)
            workspace.OpenDocument(document.Uri, document.Text);
        var declaration = before.SelectMany(d => d.Places.Select(p => (d.Uri, p.Line, p.Column))).First();
        var written = before.SelectMany(d => d.Places.Select(p => (d.Uri, p.Line, p.Column))).ToList();

        var outcome = RenameEngine.Rename(workspace, declaration.Uri, declaration.Line, declaration.Column, Renamed(field));
        Assert.Null(outcome.Refusal);
        Assert.Equal(
            written.OrderBy(p => p.Uri, StringComparer.Ordinal).ThenBy(p => p.Line).ThenBy(p => p.Column).ToList(),
            outcome.Edits!.Select(e => (e.Uri, e.Line, e.Column))
                .OrderBy(p => p.Uri, StringComparer.Ordinal).ThenBy(p => p.Line).ThenBy(p => p.Column).ToList());
        Assert.All(outcome.Edits!, e => Assert.Equal((Name(field).Length, Renamed(field)), (e.Length, e.NewText)));

        var references = ReferencesResolver.Resolve(workspace, declaration.Uri, declaration.Line, declaration.Column, includeDeclaration: true);
        Assert.Equal(
            written.OrderBy(p => p.Uri, StringComparer.Ordinal).ThenBy(p => p.Line).ThenBy(p => p.Column).ToList(),
            references.Select(r => (r.Uri, r.Line, r.Column))
                .OrderBy(p => p.Uri, StringComparer.Ordinal).ThenBy(p => p.Line).ThenBy(p => p.Column).ToList());

        foreach (var (uri, line, column) in written)
        {
            var definition = DefinitionResolver.Resolve(workspace, uri, line, column);
            Assert.True(definition is not null, $"no definition at {uri}:{line}:{column}");
            Assert.Equal(declaration, (definition.Uri, definition.Line, definition.Column));
        }

        foreach (var document in after)
        {
            var source = before.Single(d => d.Uri == document.Uri).Text;
            Assert.Equal(document.Text, Apply(source, outcome.Edits!, document.Uri));
        }
        AssertClean(after.Select(d => d.Text), "after the rename");
    }

    private static void AssertClean(IEnumerable<string> sources, string when)
    {
        var errors = SemanticAnalyzer.Analyze([.. sources.Select(TrulicParser.Parse)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
        Assert.True(errors.Count == 0, $"{when}:\n" + string.Join("\n", errors.Select(d => $"  {d.Code} {d.Location}: {d.Message}")));
    }

    private static string Apply(string source, IReadOnlyList<RenameEdit> edits, string uri)
    {
        var lines = source.Split('\n').ToList();
        foreach (var edit in edits.Where(e => e.Uri == uri).OrderByDescending(e => e.Line).ThenByDescending(e => e.Column))
        {
            var line = lines[edit.Line - 1];
            lines[edit.Line - 1] = line[..(edit.Column - 1)] + edit.NewText + line[(edit.Column - 1 + edit.Length)..];
        }
        return string.Join("\n", lines);
    }
}
