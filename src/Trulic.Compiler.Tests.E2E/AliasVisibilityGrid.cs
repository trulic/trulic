namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Fixture generator for the alias-visibility grid (#602). The axes are crossed
/// mechanically rather than hand-written, so a NEW axis crosses with every
/// existing one automatically. Rounds 10 and 11 each missed a cell because the
/// rows were hand-picked from the axes of the round being fixed: round 1 tested
/// a LOCAL owner with a DIRECTLY typed field, round 10 fixed the imported owner
/// but still tested only the direct typing, and round 11's composition — an
/// imported owner whose field is typed by an alias the import does not expose —
/// was the hole.
/// </summary>
internal static class AliasVisibilityGrid
{
    /// <summary>Where the field owner is declared.</summary>
    public static readonly string[] Where = ["local", "imported"];

    /// <summary>How the field's type reaches a primitive.</summary>
    public static readonly string[] Typing = ["direct", "alias", "chain"];

    /// <summary>What the consumer's import list exposes.</summary>
    public static readonly string[] Import = ["unfiltered", "names-alias", "hides-alias"];

    /// <summary>Whether the consumer declares its own alias of the same simple
    /// name, and if so whether its base agrees.</summary>
    public static readonly string[] Collision = ["none", "diff", "same"];

    /// <summary>
    /// How the subject REACHES the field's declared type. Round 12 fixed the
    /// member-access route and left the others resolving in the consumer's
    /// scope — the same defect mirrored — so the route is an axis, not a
    /// spelling detail (#602 review round 13).
    /// </summary>
    /// <para>
    /// The two CALL routes are the SUBJECT-SPELLING axis (#602 review round 14).
    /// A round-13 note logged the call route as inexpressible, but that was
    /// about a helper written in the CONSUMER over a hidden alias; putting the
    /// helper in the DECLARING module and exposing only its name makes every
    /// cell expressible — including the hidden-alias one, which is now the
    /// strongest cell rather than a logged gap. The distinction matters because
    /// <c>ufcs</c> is where the fix was: <c>s.Read()</c> parses as a call whose
    /// target is a member access, so a resolver reading the pre-lowering node
    /// cannot type it while <c>Read(s)</c> types fine — the same program,
    /// two spellings, two answers.
    /// </para>
    public static readonly string[] Route = ["member", "let", "call", "ufcs"];

    public static IReadOnlyList<(string Name, string Source)> Build(
        string where, string typing, string import, string collision, string route = "member")
    {
        var decls = typing switch
        {
            "direct" => "shape Settings {\n  Enabled: Boolean\n}\n",
            "alias" => "type Flag: Boolean\n\nshape Settings {\n  Enabled: Flag\n}\n",
            _ => "type Bit: Boolean\ntype Flag: Bit\n\nshape Settings {\n  Enabled: Flag\n}\n",
        };

        var isCallRoute = route is "call" or "ufcs";

        // The helper is declared beside the shape, so it can name the field's
        // type even when the consumer's import hides it.
        var fieldType = typing == "direct" ? "Boolean" : "Flag";
        var reader =
            $"pure Read(s: Settings): {fieldType}\n"
            + "  verify \"reads the field\" {\n"
            + "    (Settings { Enabled: true }) == true\n"
            + "    (Settings { Enabled: false }) == false\n"
            + "  }\n"
            + "{\n  return s.Enabled;\n}\n";
        if (isCallRoute)
            decls += "\n" + reader;

        var body = route switch
        {
            // The subject IS the member access.
            "member" => "{\n  return match s.Enabled {\n    true => 1\n    false => 2\n  };\n}\n",
            // The type is stored under a name first, so the owner must travel
            // with it rather than being re-looked-up where it lands.
            "let" => "{\n  let e = s.Enabled;\n  return match e {\n    true => 1\n    false => 2\n  };\n}\n",
            // The type arrives as a function's declared return type.
            "call" => "{\n  return match Read(s) {\n    true => 1\n    false => 2\n  };\n}\n",
            // Same call, spelled UFCS: a CallExpr whose target is a
            // MemberAccessExpr until the rewrite lowers it.
            _ => "{\n  return match s.Read() {\n    true => 1\n    false => 2\n  };\n}\n",
        };
        var Pick =
            "pure Pick(s: Settings): Integer\n"
            + "  verify \"smoke\" {\n"
            + "    (Settings { Enabled: true }) == 1\n"
            + "    (Settings { Enabled: false }) == 2\n"
            + "  }\n"
            + body;

        if (where == "local")
            return [("App.trulic", "module App\n\n" + decls + "\n" + Pick)];

        // The helper's NAME is always exposed; the alias's name follows the
        // import axis. That is what keeps the hidden-alias call cell expressible.
        var reads = isCallRoute ? ", Read" : "";
        var filter = import switch
        {
            "unfiltered" => "",
            "names-alias" => typing == "chain"
                ? $" {{ Settings, Flag, Bit{reads} }}"
                : typing == "alias" ? $" {{ Settings, Flag{reads} }}" : $" {{ Settings{reads} }}",
            _ => $" {{ Settings{reads} }}",
        };

        var consumerAlias = collision switch
        {
            "diff" => "type Flag: Integer\n\n",
            "same" => "type Flag: Boolean\n\n",
            _ => "",
        };

        return
        [
            ("Lib.trulic", "module Lib\n\n" + decls),
            ("App.trulic", $"module App\n\nimport Lib{filter}\n\n" + consumerAlias + Pick),
        ];
    }
}
