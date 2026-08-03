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

    public static IReadOnlyList<(string Name, string Source)> Build(
        string where, string typing, string import, string collision)
    {
        var decls = typing switch
        {
            "direct" => "shape Settings {\n  Enabled: Boolean\n}\n",
            "alias" => "type Flag: Boolean\n\nshape Settings {\n  Enabled: Flag\n}\n",
            _ => "type Bit: Boolean\ntype Flag: Bit\n\nshape Settings {\n  Enabled: Flag\n}\n",
        };

        const string Pick =
            "pure Pick(s: Settings): Integer\n"
            + "  verify \"smoke\" {\n"
            + "    (Settings { Enabled: true }) == 1\n"
            + "    (Settings { Enabled: false }) == 2\n"
            + "  }\n"
            + "{\n  return match s.Enabled {\n    true => 1\n    false => 2\n  };\n}\n";

        if (where == "local")
            return [("App.trulic", "module App\n\n" + decls + "\n" + Pick)];

        var filter = import switch
        {
            "unfiltered" => "",
            "names-alias" => typing == "chain"
                ? " { Settings, Flag, Bit }"
                : typing == "alias" ? " { Settings, Flag }" : " { Settings }",
            _ => " { Settings }",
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
