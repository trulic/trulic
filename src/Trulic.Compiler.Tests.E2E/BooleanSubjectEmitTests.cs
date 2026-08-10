namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Emit-backed twins for the `SubjectIsBoolean` unit tests (#602 review round
/// 12). Twice in this PR a test pinned a defect as intended behaviour, both
/// times by asserting an analyzer-level outcome on a program claimed legal and
/// never emitting it:
/// <list type="bullet">
///   <item>round 6 — `ImportedAliasSubject_MissesTheDeadArmWarning` asserted a
///   missing warning, while the same unresolved subject was making
///   `ContractValidator` demand traces the emitted program could not produce;</item>
///   <item>round 11 — `ImportedFieldType_DoesNotOverride...` asserted
///   `SubjectIsBoolean == false` and called it conservative, while the same
///   decline stopped the `.Value` unwrap and left the literal patterns matching
///   a wrapper (CS9135).</item>
/// </list>
/// The shared mechanism: `false` on that annotation means "not determined", so
/// an assertion about it cannot distinguish "correctly declined" from "failed to
/// resolve, and the emit is broken". Only Roslyn can. AGENTS.md already says to
/// prefer emit → Roslyn over an analyzer-level assertion; these are that rule
/// applied to every case in this area where the program is claimed to be legal.
/// </summary>
public class BooleanSubjectEmitTests
{
    private const string Pick =
        "pure Pick(s: Settings): Integer\n"
        + "  verify \"smoke\" {\n"
        + "    (Settings { Enabled: true }) == 1\n"
        + "    (Settings { Enabled: false }) == 2\n"
        + "  }\n"
        + "{\n  return match s.Enabled {\n    true => 1\n    false => 2\n  };\n}\n";

    public static TheoryData<string, string, string> LegalPrograms() => new()
    {
        // A field typed by an alias the import does NOT expose. Round 11's
        // defect: the type resolved in the consumer's scope, found nothing, and
        // the subject was never unwrapped.
        {
            "hidden alias",
            "module Probe.Lib\ntype Flag: Boolean\nshape Settings {\n  Enabled: Flag\n}\n",
            "module Probe.App\nimport Probe.Lib { Settings }\n\n" + Pick
        },
        // The same, plus an unrelated same-named alias the consumer DID write.
        // Round 12's defect: seeding the hidden name into the consumer's map let
        // the two collide, and poisoning stopped the unwrap.
        {
            "hidden alias + consumer collision",
            "module Probe.Lib\ntype Flag: Boolean\nshape Settings {\n  Enabled: Flag\n}\n",
            "module Probe.App\nimport Probe.Lib { Settings }\ntype Flag: Integer\n\n" + Pick
        },
        // Structurally equal declarations that are nonetheless different
        // declarations — agreeing must not be an accident of comparison.
        {
            "hidden alias + structurally equal consumer alias",
            "module Probe.Lib\ntype Flag: Boolean\nshape Settings {\n  Enabled: Flag\n}\n",
            "module Probe.App\nimport Probe.Lib { Settings }\ntype Flag: Boolean\n\n" + Pick
        },
        // The consumer's own alias must keep working alongside the hidden one.
        {
            "consumer alias still usable",
            "module Probe.Lib\ntype Flag: Boolean\nshape Settings {\n  Enabled: Flag\n}\n",
            "module Probe.App\nimport Probe.Lib { Settings }\ntype Flag: Integer\n"
                + "shape Local {\n  N: Flag\n}\n\n" + Pick
                + "pure Count(l: Local): Integer\n"
                + "  verify \"smoke\" {\n    (Local { N: 1 }) == 1\n    (Local { N: 2 }) == 2\n  }\n"
                + "{\n  return match l.N {\n    1 => 1\n    _ => 2\n  };\n}\n"
        },
    };

    [Fact]
    public void CallResultOverAHiddenAlias_Emits_AndCompiles()
    {
        // The call route, which the grid cannot express: a helper returning the
        // field's alias cannot be written in the CONSUMER when that alias is
        // hidden (it could not name the return type), so the helper lives in the
        // declaring module. Logged in `AliasVisibilityGrid.Route` as the
        // deliberate gap this covers rather than a silent truncation.
        var lib =
            "module Probe.Lib\ntype Flag: Boolean\nshape Settings {\n  Enabled: Flag\n}\n\n"
            + "pure Read(s: Settings): Flag\n"
            + "  verify \"smoke\" {\n    (Settings { Enabled: true }) == true\n  }\n"
            + "{\n  return s.Enabled;\n}\n";
        var app =
            "module Probe.App\nimport Probe.Lib { Settings, Read }\n\n"
            + "pure Pick(s: Settings): Integer\n"
            + "  verify \"smoke\" {\n"
            + "    (Settings { Enabled: true }) == 1\n"
            + "    (Settings { Enabled: false }) == 2\n"
            + "  }\n"
            + "{\n  return match Read(s) {\n    true => 1\n    false => 2\n  };\n}\n";

        var outcome = InvariantClassifier.ClassifySources(
            [("Lib.trulic", lib), ("App.trulic", app)]);

        Assert.True(outcome.Status == "clean",
            "A call result over a hidden alias should analyse cleanly AND emit "
            + $"compilable C#, but classified '{outcome.Render()}'.\n{outcome.Detail}");
    }

    [Theory]
    [MemberData(nameof(LegalPrograms))]
    public void LegalProgram_Emits_AndCompiles(string name, string lib, string app)
    {
        var outcome = InvariantClassifier.ClassifySources(
            [("Lib.trulic", lib), ("App.trulic", app)]);

        Assert.True(outcome.Status == "clean",
            $"'{name}' should analyse cleanly AND emit compilable C#, but classified "
            + $"'{outcome.Render()}'.\n{outcome.Detail}");
    }
}
