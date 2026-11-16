using System;
using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The cells of <see cref="PayloadCaseGridTests"/>: a payload construction of
/// a case that two modules may both declare, crossed over how the case is
/// spelled, whether the two owners share a name, the order of the imports, the
/// slot the value fills, the mistake in its payload, and whether the owner is
/// a union or an error. The target is always the case
/// <c>Probe.Right</c> declares; <c>Probe.Left</c> declares a case of the same
/// name with another field (<c>H: LInner</c> against <c>N: RInner</c>), so a
/// payload judged against the wrong declaration names the wrong field.
/// <para>
/// The expected outcome of each cell is derived here from the language rules
/// (<see cref="Expected"/>), not from a run of the compiler.
/// </para>
/// </summary>
internal static class PayloadCaseGrid
{
    public static readonly string[] Spellings = ["bare unique", "bare shared", "owner", "module", "alias"];

    public static readonly string[] Owners = ["different", "same"];

    public static readonly string[] Orders = ["left first", "right first"];

    public static readonly string[] Slots =
    [
        "return", "let", "argument", "record field", "with", "expected", "input", "option element",
        "list element", "match arm", "example", "init", "arrow target", "check closed", "check unclosed",
        "unslotted",
    ];

    public static readonly string[] Payloads = ["path", "unknown field", "missing field", "valid"];

    public static readonly string[] Kinds = ["union", "error"];

    /// <summary>Every cell of the raw product, in a fixed order.</summary>
    public static IEnumerable<Cell> All() =>
        from spelling in Spellings
        from owners in Owners
        from order in Orders
        from slot in Slots
        from payload in Payloads
        from kind in Kinds
        select new Cell(spelling, owners, order, slot, payload, kind);

    internal sealed record Cell(string Spelling, string Owners, string Order, string Slot, string Payload, string Kind)
    {
        public bool Same => Owners == "same";

        public bool Union => Kind == "union";

        /// <summary>The owner's name in both modules, or in Right.</summary>
        public string Owner => (Union, Same) switch
        {
            (true, true) => "Status",
            (true, false) => "RStatus",
            (false, true) => "Fault",
            _ => "RFault",
        };

        public string LeftOwner => Same ? Owner : "L" + Owner[1..];

        /// <summary>The target case, and Left's case: the same name unless the
        /// spelling is the bare name only Right declares.</summary>
        public string Case => Union ? "Held" : "Bad";

        public string LeftCase => Spelling == "bare unique" ? (Union ? "Kept" : "Worse") : Case;

        /// <summary>A second value of the owner, payload-free.</summary>
        public string OtherCase => Union ? "Done" : "Spent";

        /// <summary>The alias the slots are typed by.</summary>
        public string SlotType => Union ? "SB" : "FB";

        public override string ToString() => $"{Spelling} | {Owners} | {Order} | {Slot} | {Payload} | {Kind}";
    }

    /// <summary>Why a cell has no program, or null when it has one.</summary>
    public static string? Excluded(Cell cell) => cell switch
    {
        { Slot: "init" or "arrow target", Union: false } =>
            "an error is no transition state: a transitions block runs on a union field",
        { Slot: "init" or "arrow target", Same: true } =>
            "a transitions block names its union by a visible name (an alias is no union there, TRULIC2065), "
            + "and the selective imports that keep two same-named unions legal leave both out",
        { Slot: "check closed", Union: true } => "a union is no rejection channel",
        { Slot: "check closed", Same: true } =>
            "a `rejects` clause names its error by a visible name (a module-qualified clause is TRULIC2171), "
            + "and the selective imports that keep two same-named errors legal leave both out",
        _ => null,
    };

    /// <summary>The written value and where its parts stand in it.</summary>
    public static string Head(Cell cell) => cell.Spelling switch
    {
        "owner" => $"{cell.Owner}.{cell.Case}",
        "module" => $"Probe.Right.{cell.Owner}.{cell.Case}",
        "alias" => $"Right.{cell.Owner}.{cell.Case}",
        _ => cell.Case,
    };

    public static string PayloadText(Cell cell) => cell.Payload switch
    {
        "path" => "{ N.B: 1 }",
        "unknown field" => "{ Nx: RInner { B: 1 } }",
        "missing field" => "{ }",
        _ => "{ N: RInner { B: 7 } }",
    };

    public static string Value(Cell cell) => $"{Head(cell)} {PayloadText(cell)}";

    /// <summary>The value a valid cell builds, spelled through the import
    /// alias: the row compares the cell's value with it.</summary>
    public static string ExpectedValue(Cell cell) => $"Right.{cell.Owner}.{cell.Case} {{ N: RInner {{ B: 7 }} }}";

    public static string OtherValue(Cell cell) => $"Right.{cell.Owner}.{cell.OtherCase}";

    public static string Left(Cell cell) => $$"""
        module Probe.Left

        shape LInner {
          A: Integer
        }

        union {{(cell.Union ? cell.LeftOwner : cell.Same ? "Status" : "LStatus")}} {
          {{(cell.Union ? cell.LeftCase : "Held")}}(H: LInner)
          Done
        }

        error {{(cell.Union ? (cell.Same ? "Fault" : "LFault") : cell.LeftOwner)}} {
          {{(cell.Union ? "Bad" : cell.LeftCase)}}(H: LInner)
          Spent
        }

        type SA: {{(cell.Same ? "Status" : "LStatus")}}

        type FA: {{(cell.Same ? "Fault" : "LFault")}}

        """;

    public static string Right(Cell cell) => $$"""
        module Probe.Right

        shape RInner {
          B: Integer
        }

        union {{(cell.Same ? "Status" : "RStatus")}} {
          Held(N: RInner)
          Done
        }

        error {{(cell.Same ? "Fault" : "RFault")}} {
          Bad(N: RInner)
          Spent
        }

        type SB: {{(cell.Same ? "Status" : "RStatus")}}

        type FB: {{(cell.Same ? "Fault" : "RFault")}}

        """;

    /// <summary>The consumer module, and the offset of the value in it.</summary>
    public static (string Source, int At) Consumer(Cell cell)
    {
        var left = cell.Same ? "import Probe.Left as Left { SA, FA, LInner }" : "import Probe.Left as Left";
        var right = cell.Same ? "import Probe.Right as Right { SB, FB, RInner }" : "import Probe.Right as Right";
        var imports = cell.Order == "left first" ? $"{left}\n{right}" : $"{right}\n{left}";
        var t = cell.SlotType;
        var expect = ExpectedValue(cell);
        var other = OtherValue(cell);
        var body = cell.Slot switch
        {
            "return" => Function(t, expect, "return {V};"),
            "let" => Function(t, expect, $"let s: {t} = {{V}};\n  return s;"),
            "argument" => $"pure Take(s: {t}): {t}\n  verify \"keeps\" {{\n    ({other}) == {other}\n  }}\n{{\n  return s;\n}}\n\n"
                + Function(t, expect, "return Take({V});"),
            "record field" => Box(t) + Function(t, expect, "let b = Box { S: {V} };\n  return b.S;"),
            "with" => Box(t) + Function(t, expect, $"let b = Box {{ S: {other} }};\n  let c = b with {{ S: {{V}} }};\n  return c.S;"),
            "expected" => $"pure F(): {t}\n  verify \"builds\" {{\n    () == {{V}}\n  }}\n{{\n  return {expect};\n}}\n",
            "input" => $"pure F(s: {t}): {t}\n  verify \"builds\" {{\n    ({{V}}) == {expect}\n  }}\n{{\n  return s;\n}}\n",
            "option element" => $"pure F(): Option<{t}>\n  verify \"builds\" {{\n    () == Some({expect})\n  }}\n{{\n  return Some({{V}});\n}}\n",
            "list element" => $"pure F(): List<{t}>\n  verify \"builds\" {{\n    () == [{expect}]\n  }}\n{{\n  return [{{V}}];\n}}\n",
            "match arm" => $"pure F(n: Integer): {t}\n  verify \"builds\" {{\n    (1) == {expect}\n    (2) == {other}\n  }}\n"
                + $"{{\n  return match n {{\n    1 => {{V}}\n    _ => {other}\n  }};\n}}\n",
            "example" => $"shape Box {{\n  S: {t}\n\n  example Ex {{\n    S: {{V}}\n  }}\n}}\n\n"
                + $"pure Read(b: Box): {t}\n  verify \"reads the example\" {{\n    (Box.Ex) == {expect}\n  }}\n{{\n  return b.S;\n}}\n",
            "init" => $"shape M {{\n  St: {cell.Owner}\n\n  transitions on St {{\n    init {{ St: {{V}} }}\n    Go: Held => Done\n\n"
                + $"    verify \"goes\" {{\n      Go(M {{ St: {expect} }}) is {{ St: {other} }}\n    }}\n  }}\n}}\n",
            "arrow target" => $"shape M {{\n  St: {cell.Owner}\n\n  transitions on St {{\n    init {{ St: {other} }}\n    Go: Done => {{V}}\n\n"
                + $"    verify \"goes\" {{\n      Go(M {{ St: {other} }}) is {{ St: {expect} }}\n    }}\n  }}\n}}\n",
            "check closed" => $"pure G(n: Integer): Integer\n  rejects {cell.Owner}\n  check n > 0 rejects {{V}}\n"
                + $"  verify \"checks\" {{\n    (1) == 1\n    (0) rejects {expect}\n  }}\n{{\n  return n;\n}}\n",
            "check unclosed" => "pure G(n: Integer): Integer\n  check n > 0 rejects {V}\n  verify \"checks\" {\n    (1) == 1\n  }\n{\n  return n;\n}\n",
            _ => "pure F(): Boolean\n  verify \"builds\" {\n    () == true\n  }\n{\n  let s = {V};\n  return true;\n}\n",
        };
        var template = $"module Probe.Consumer\n\n{imports}\n\n{body}";
        var at = template.IndexOf("{V}", StringComparison.Ordinal);
        if (at < 0 || template.IndexOf("{V}", at + 1, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException($"The slot '{cell.Slot}' writes the value once.");
        return (template.Remove(at, 3).Insert(at, Value(cell)), at);
    }

    private static string Function(string type, string expect, string body) =>
        $"pure F(): {type}\n  verify \"builds\" {{\n    () == {expect}\n  }}\n{{\n  {body}\n}}\n";

    private static string Box(string type) => $"shape Box {{\n  S: {type}\n}}\n\n";

    /// <summary>
    /// What the language makes of a cell, by its rules, as the errors of the
    /// consumer: each a code, the offset in the value it stands at, and its
    /// message. Empty for a cell that compiles.
    /// <list type="bullet">
    ///   <item>A bare name is the case of its slot's union (§3.15). With no
    ///   slot, or in a check no clause closes, it is the one visible union or
    ///   error that declares it, and two are TRULIC2133.</item>
    ///   <item>A qualified name names the owner its qualifier and type name
    ///   resolve to together; an owner name no import makes visible names
    ///   nothing.</item>
    ///   <item>A resolved case's payload: a path is one TRULIC2010 and its head
    ///   counts as written; an unknown field is two TRULIC2070 (it, and the
    ///   field it leaves out); an omitted field is one TRULIC2070.</item>
    /// </list>
    /// </summary>
    public static IReadOnlyList<(string Code, int Offset, string Message)> Expected(Cell cell)
    {
        if (Unresolved(cell) is { } refusal)
            return [refusal];
        var label = $"Variant '{cell.Owner}.{cell.Case}'";
        var head = Head(cell);
        var field = head.Length + 3;
        return cell.Payload switch
        {
            "path" => [("TRULIC2010", field, "This construction sets 'N.B', a path; it builds the record, so it sets each field whole.")],
            "unknown field" =>
            [
                ("TRULIC2070", 0, $"{label} construction is missing field 'N'."),
                ("TRULIC2070", field, $"{label} has no field 'Nx'. Declared fields: N."),
            ],
            "missing field" => [("TRULIC2070", 0, $"{label} construction is missing field 'N'.")],
            _ => [],
        };
    }

    /// <summary>The value as the messages quote it.</summary>
    private static string Quoted(Cell cell) =>
        $"{Head(cell)} {(cell.Payload == "missing field" ? "{}" : PayloadText(cell))}";

    /// <summary>
    /// The one error a cell whose case does not resolve draws, at its head,
    /// or null when the case resolves. With two same-named owners the
    /// selective imports make neither visible by name:
    /// <list type="bullet">
    ///   <item>A value names a case through its slot or its written owner. An
    ///   owner name no import brings in, or a bare name with no slot, types
    ///   nothing (TRULIC2157). A module or import qualifier reaches the owner
    ///   its module declares.</item>
    ///   <item>A check no clause closes names the owner it writes, which its
    ///   qualifier must bring in (§4.2, TRULIC2001), and the emitter builds a
    ///   bare head by its visible name, so a case only hidden declarations
    ///   declare is TRULIC2001 too.</item>
    /// </list>
    /// </summary>
    private static (string Code, int Offset, string Message)? Unresolved(Cell cell)
    {
        var bare = cell.Spelling.StartsWith("bare", StringComparison.Ordinal);
        if (cell.Same && cell.Slot == "check unclosed")
        {
            if (!bare)
            {
                var owner = Head(cell)[..Head(cell).LastIndexOf('.')];
                return ("TRULIC2001", 0,
                    $"Rejection '{Head(cell)}' in function 'G' names '{owner}', which is not a declared error type.");
            }
            var declares = cell.Spelling == "bare unique"
                ? $"'Probe.Right.{cell.Owner}' declares it"
                : $"'Probe.Left.{cell.Owner}' and 'Probe.Right.{cell.Owner}' each declare it";
            return ("TRULIC2001", 0,
                $"Rejection '{cell.Case}' in function 'G' names no visible union or error: {declares}, "
                + "and no import brings it in by name.");
        }
        if (cell.Same && (cell.Spelling == "owner" || bare && cell.Slot == "unslotted"))
            return ("TRULIC2157", 0, $"the type of `{Quoted(cell)}` cannot be inferred here");
        if (!bare || cell.Slot is not ("unslotted" or "check unclosed") || cell.Spelling == "bare unique")
            return null;
        var (l, r) = (cell.LeftOwner, cell.Owner);
        return ("TRULIC2133", 0,
            $"Variant '{cell.Case}' is written without its union, and its position does not give one union. "
            + $"'{(cell.Order == "left first" ? l : r)}' and '{(cell.Order == "left first" ? r : l)}' each declare it; "
            + $"write the union: '{(cell.Order == "left first" ? l : r)}.{cell.Case}' or '{(cell.Order == "left first" ? r : l)}.{cell.Case}'.");
    }
}
