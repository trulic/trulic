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

    /// <summary>
    /// How the field's type reaches a primitive. <c>nested</c> is the AGGREGATE
    /// hop (#602 round 15): the subject travels through a second shape rather
    /// than an alias chain, so the import can hide the intermediate TYPE the
    /// same way it hides an intermediate alias. Both indexes that answer "what
    /// type is this field" — this pass's and <c>ModuleAnalysis</c>'s — scope
    /// themselves to visible declarations, so the hop resolved to nothing and
    /// the subject un-typed.
    /// </summary>
    public static readonly string[] Typing = ["direct", "alias", "chain", "nested"];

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
    /// <para>
    /// <c>index</c> is the ELEMENT route (#602 review round 16): the owner
    /// arrives as an element of a <c>List&lt;Settings&gt;</c> rather than as a
    /// parameter, so the path's head is a subscript. Nothing else in the
    /// resolver descends into a type ARGUMENT, which is why this was the route
    /// still undetermined after the member, <c>let</c> and both call routes
    /// were fixed — and it starved all three consumers, exactly as round 14's
    /// did.
    /// </para>
    public static readonly string[] Route = ["member", "let", "call", "ufcs", "index"];

    public static IReadOnlyList<(string Name, string Source)> Build(
        string where, string typing, string import, string collision, string route = "member")
    {
        var isNested = typing == "nested";
        var isIndexRoute = route == "index";

        // The nested shape carries `example`s so the consumer can name INPUTS
        // without naming the intermediate type — otherwise the hidden-hop cells
        // would be inexpressible for the same reason round 13's call route
        // looked inexpressible: the fixture, not the language, was the limit.
        var decls = typing switch
        {
            "direct" => "shape Settings {\n  Enabled: Boolean\n}\n",
            "alias" => "type Flag: Boolean\n\nshape Settings {\n  Enabled: Flag\n}\n",
            "nested" => "shape Info {\n  Enabled: Boolean\n}\n\nshape Settings {\n  Info: Info\n\n"
                + "  example On {\n    Info: Info { Enabled: true }\n  }\n\n"
                + "  example Off {\n    Info: Info { Enabled: false }\n  }\n}\n",
            _ => "type Bit: Boolean\ntype Flag: Bit\n\nshape Settings {\n  Enabled: Flag\n}\n",
        };

        var isCallRoute = route is "call" or "ufcs";

        // The path the subject reads, and the inputs a verify row can name.
        var path = isNested ? "s.Info.Enabled" : "s.Enabled";
        var indexPath = isNested ? "ss[0].Info.Enabled" : "ss[0].Enabled";
        var onRow = isNested ? "Settings.On" : "Settings { Enabled: true }";
        var offRow = isNested ? "Settings.Off" : "Settings { Enabled: false }";

        // The helper is declared beside the shape, so it can name the field's
        // type even when the consumer's import hides it.
        var fieldType = typing switch { "direct" => "Boolean", "nested" => "Boolean", _ => "Flag" };
        var reader =
            $"pure Read(s: Settings): {fieldType}\n"
            + "  verify \"reads the field\" {\n"
            + $"    ({onRow}) == true\n"
            + $"    ({offRow}) == false\n"
            + "  }\n"
            + $"{{\n  return {path};\n}}\n";
        if (isCallRoute)
            decls += "\n" + reader;

        var body = route switch
        {
            // The subject IS the member access.
            "member" => $"{{\n  return match {path} {{\n    true => 1\n    false => 2\n  }};\n}}\n",
            // The type is stored under a name first, so the owner must travel
            // with it rather than being re-looked-up where it lands.
            "let" => $"{{\n  let e = {path};\n  return match e {{\n    true => 1\n    false => 2\n  }};\n}}\n",
            // The type arrives as a function's declared return type.
            "call" => "{\n  return match Read(s) {\n    true => 1\n    false => 2\n  };\n}\n",
            // Same call, spelled UFCS: a CallExpr whose target is a
            // MemberAccessExpr until the rewrite lowers it.
            "ufcs" => "{\n  return match s.Read() {\n    true => 1\n    false => 2\n  };\n}\n",
            // The owner arrives as a list ELEMENT, so the path's head is a
            // subscript and the type must be read out of a type ARGUMENT.
            _ => $"{{\n  return match {indexPath} {{\n    true => 1\n    false => 2\n  }};\n}}\n",
        };
        var Pick =
            (isIndexRoute ? "pure Pick(ss: List<Settings>): Integer\n" : "pure Pick(s: Settings): Integer\n")
            + "  verify \"smoke\" {\n"
            + $"    ({(isIndexRoute ? $"[{onRow}]" : onRow)}) == 1\n"
            + $"    ({(isIndexRoute ? $"[{offRow}]" : offRow)}) == 2\n"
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
            // `names-alias` exposes whatever the intermediate is — an alias
            // chain's links, or the nested SHAPE.
            "names-alias" => typing switch
            {
                "chain" => $" {{ Settings, Flag, Bit{reads} }}",
                "alias" => $" {{ Settings, Flag{reads} }}",
                "nested" => $" {{ Settings, Info{reads} }}",
                _ => $" {{ Settings{reads} }}",
            },
            _ => $" {{ Settings{reads} }}",
        };

        // The consumer's own same-named declaration. For the nested typing that
        // is a SHAPE, not an alias — `diff` gives it an entirely different field
        // list, which is what proves the hop resolves through the occurrence
        // rather than the name.
        var consumerAlias = (isNested, collision) switch
        {
            (true, "diff") => "shape Info {\n  Label: String\n}\n\n",
            (true, "same") => "shape Info {\n  Enabled: Boolean\n}\n\n",
            (false, "diff") => "type Flag: Integer\n\n",
            (false, "same") => "type Flag: Boolean\n\n",
            _ => "",
        };

        return
        [
            ("Lib.trulic", "module Lib\n\n" + decls),
            ("App.trulic", $"module App\n\nimport Lib{filter}\n\n" + consumerAlias + Pick),
        ];
    }
}
