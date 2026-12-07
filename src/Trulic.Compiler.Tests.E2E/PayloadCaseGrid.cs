using System;
using System.Collections.Generic;
using System.Linq;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The cells of <see cref="PayloadCaseGridTests"/>: a payload construction of
/// a case that two modules may both declare, crossed over how the case is
/// spelled, how the two owners are named and imported, the order of the
/// imports, the slot the value fills, the mistake in its payload, and whether
/// the owner is a union or an error. The target is always the case
/// <c>Probe.Right</c> declares; <c>Probe.Left</c> declares a case of the same
/// name with another field (<c>H: LInner</c> against <c>N: RInner</c>), so a
/// payload judged against the wrong declaration names the wrong field.
/// <para>
/// Four supplemental grids (<see cref="Dims"/>) cross one more dimension with
/// the same core, each counted on its own: a generic owner, a positional
/// payload, a slot typed by the owner's own name rather than an alias, and a
/// local union of the same name beside the imported one.
/// </para>
/// <para>
/// The expected outcome of each cell is derived here from the language rules
/// (<see cref="Expected"/>), not from a run of the compiler.
/// </para>
/// </summary>
internal static class PayloadCaseGrid
{
    public static readonly string[] Spellings = ["bare unique", "bare shared", "owner", "module", "alias"];

    /// <summary>How the owners are named and imported: <c>different</c> names,
    /// both imported whole; the <c>same</c> name, each reached only through its
    /// alias; the same name with Right's <c>listed</c> in its import and Left's
    /// reached only through its alias.</summary>
    public static readonly string[] Owners = ["different", "same", "listed"];

    public static readonly string[] Orders = ["left first", "right first"];

    public static readonly string[] Slots =
    [
        "return", "let", "argument", "record field", "with", "expected", "input", "option element",
        "list element", "match arm", "example", "init", "arrow target", "check closed", "check unclosed",
        "unslotted",
    ];

    public static readonly string[] Payloads = ["path", "unknown field", "missing field", "valid"];

    public static readonly string[] Kinds = ["union", "error"];

    /// <summary>The main grid (<c>""</c>) and the supplemental grids.</summary>
    public static readonly string[] Dims = ["", "generic", "positional", "owner-listed", "namesake"];

    /// <summary>The payload forms of the positional grid: a valid one-field
    /// call, a call with no argument, and a two-field case written by
    /// position.</summary>
    public static readonly string[] PositionalPayloads = ["valid", "arity", "two fields"];

    /// <summary>The slots each supplemental grid crosses.</summary>
    public static readonly string[] SupplementalSlots =
        ["return", "argument", "expected", "input", "list element", "check unclosed", "unslotted"];

    /// <summary>Every cell of the main grid's raw product, in a fixed order.</summary>
    public static IEnumerable<Cell> All() => Of("");

    /// <summary>Every cell of one grid's raw product.</summary>
    public static IEnumerable<Cell> Of(string dim) =>
        from spelling in dim == "namesake" ? ["module", "alias"] : Spellings
        from owners in dim == "owner-listed" ? ["different", "listed"] : dim == "namesake" ? ["same"] : Owners
        from order in Orders
        from slot in dim == "" ? Slots : SupplementalSlots
        from payload in dim == "positional" ? PositionalPayloads : Payloads
        from kind in dim == "generic" ? ["union"] : Kinds
        select new Cell(spelling, owners, order, slot, payload, kind, dim);

    internal sealed record Cell(
        string Spelling, string Owners, string Order, string Slot, string Payload, string Kind, string Dim = "")
    {
        public bool Different => Owners == "different";

        /// <summary>Neither owner is visible by name.</summary>
        public bool Hidden => Owners == "same";

        public bool Union => Kind == "union";

        public bool Generic => Dim == "generic";

        public bool Positional => Dim == "positional";

        /// <summary>The owner's name in both modules, or in Right.</summary>
        public string Owner => (Union, Different) switch
        {
            (true, false) => "Status",
            (true, true) => "RStatus",
            (false, false) => "Fault",
            _ => "RFault",
        };

        public string LeftOwner => Different ? "L" + Owner[1..] : Owner;

        /// <summary>The target case, and Left's case: the same name unless the
        /// spelling is the bare name only Right declares.</summary>
        public string Case => Positional && Payload == "two fields" ? (Union ? "Pair" : "Twin") : Union ? "Held" : "Bad";

        public string LeftCase => Spelling == "bare unique" ? (Union ? "Kept" : "Worse") : Case;

        /// <summary>A second value of the owner, payload-free.</summary>
        public string OtherCase => Union ? "Done" : "Spent";

        /// <summary>The type the slots are typed by: the alias, or the owner's
        /// own name in the owner-listed grid.</summary>
        public string SlotType => Dim == "owner-listed" ? Owner + (Generic ? "<RInner>" : "") : Union ? "SB" : "FB";

        public override string ToString() =>
            $"{(Dim == "" ? "" : Dim + " | ")}{Spelling} | {Owners} | {Order} | {Slot} | {Payload} | {Kind}";
    }

    /// <summary>Why a cell has no program, or null when it has one.</summary>
    public static string? Excluded(Cell cell) => cell switch
    {
        { Slot: "init" or "arrow target", Union: false } =>
            "an error is no transition state: a transitions block runs on a union field",
        { Slot: "init" or "arrow target", Hidden: true } =>
            "in the same-name mode neither union is visible by name, and a transitions block names its union "
            + "by a visible name (an alias is no union there, TRULIC2065); the listed mode admits these cells",
        { Slot: "check closed", Union: true } => "a union is no rejection channel",
        { Slot: "check closed", Hidden: true } =>
            "in the same-name mode neither error is visible by name, and a `rejects` clause names its error by a "
            + "visible name (a module-qualified clause is TRULIC2171); the listed mode admits these cells",
        _ => null,
    };

    /// <summary>The written head of the value.</summary>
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
        "arity" => "()",
        "two fields" => "(RInner { B: 7 }, 1)",
        _ => cell.Positional ? "(RInner { B: 7 })" : "{ N: RInner { B: 7 } }",
    };

    public static string Value(Cell cell) =>
        cell.Positional ? $"{Head(cell)}{PayloadText(cell)}" : $"{Head(cell)} {PayloadText(cell)}";

    /// <summary>The value a valid cell builds, spelled through the import
    /// alias: the row compares the cell's value with it.</summary>
    public static string ExpectedValue(Cell cell) =>
        $"Right.{cell.Owner}.{cell.Case} {{ N: RInner {{ B: 7 }}{(cell.Case is "Pair" or "Twin" ? ", M: 1" : "")} }}";

    public static string OtherValue(Cell cell) => $"Right.{cell.Owner}.{cell.OtherCase}";

    private static string TypeParameter(Cell cell) => cell.Generic ? "<T>" : "";

    private static string FieldType(Cell cell, string record) => cell.Generic ? "T" : record;


    public static string Left(Cell cell)
    {
        var union = cell.Different ? "LStatus" : "Status";
        var error = cell.Different ? "LFault" : "Fault";
        // The two-field target case is the positional line below, so the
        // first case keeps its own name: a case declared twice is TRULIC2003.
        var unionCase = cell.Union && cell.LeftCase != "Pair" ? cell.LeftCase : "Held";
        var errorCase = !cell.Union && cell.LeftCase != "Twin" ? cell.LeftCase : "Bad";
        var pair = cell.Positional ? $"\n  {(cell.Union ? (cell.Spelling == "bare unique" ? "Pairs" : "Pair") : "Pair")}(H: LInner, M: Integer)" : "";
        var twin = cell.Positional ? $"\n  {(cell.Union ? "Twin" : cell.Spelling == "bare unique" ? "Twins" : "Twin")}(H: LInner, M: Integer)" : "";
        return $$"""
            module Probe.Left

            shape LInner {
              A: Integer
            }

            union {{union}}{{TypeParameter(cell)}} {
              {{unionCase}}(H: {{FieldType(cell, "LInner")}}){{pair}}
              Done
            }

            error {{error}} {
              {{errorCase}}(H: LInner){{twin}}
              Spent
            }

            type SA: {{union}}{{(cell.Generic ? "<LInner>" : "")}}

            type FA: {{error}}

            """;
    }

    public static string Right(Cell cell)
    {
        var union = cell.Different ? "RStatus" : "Status";
        var error = cell.Different ? "RFault" : "Fault";
        var pair = cell.Positional ? "\n  Pair(N: RInner, M: Integer)" : "";
        var twin = cell.Positional ? "\n  Twin(N: RInner, M: Integer)" : "";
        return $$"""
            module Probe.Right

            shape RInner {
              B: Integer
            }

            union {{union}}{{TypeParameter(cell)}} {
              Held(N: {{FieldType(cell, "RInner")}}){{pair}}
              Done
            }

            error {{error}} {
              Bad(N: RInner){{twin}}
              Spent
            }

            type SB: {{union}}{{(cell.Generic ? "<RInner>" : "")}}

            type FB: {{error}}

            """;
    }

    /// <summary>The local namesake of the namesake grid: Right's owner names,
    /// with a case of each name that holds another field.</summary>
    private const string Namesake =
        "union Status {\n  Held(Q: Integer)\n  Done\n}\n\nerror Fault {\n  Bad(Q: Integer)\n  Spent\n}\n\n";

    /// <summary>The consumer module, and the offset of the value in it.</summary>
    public static (string Source, int At) Consumer(Cell cell) => Consumer(cell, Value(cell));

    /// <summary>The consumer with <paramref name="value"/> written where the
    /// cell writes its value.</summary>
    public static (string Source, int At) Consumer(Cell cell, string value)
    {
        var left = cell.Different ? "import Probe.Left as Left" : "import Probe.Left as Left { SA, FA, LInner }";
        var right = cell.Owners switch
        {
            "different" => "import Probe.Right as Right",
            "listed" => "import Probe.Right as Right { Status, Fault, SB, FB, RInner }",
            _ => "import Probe.Right as Right { SB, FB, RInner }",
        };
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
            // The clause closes over an imported error, so each of its members
            // is produced (ADR-0010): the second check makes the other one.
            "check closed" => $"pure G(n: Integer): Integer\n  rejects {cell.Owner}\n  check n > 0 rejects {{V}}\n"
                + $"  check n < 100 rejects {other}\n"
                + $"  verify \"checks\" {{\n    (1) == 1\n    (0) rejects {expect}\n    (100) rejects {other}\n  }}\n{{\n  return n;\n}}\n",
            "check unclosed" => "pure G(n: Integer): Integer\n  check n > 0 rejects {V}\n  verify \"checks\" {\n    (1) == 1\n  }\n{\n  return n;\n}\n",
            _ => "pure F(): Boolean\n  verify \"builds\" {\n    () == true\n  }\n{\n  let s = {V};\n  return true;\n}\n",
        };
        var template = $"module Probe.Consumer\n\n{imports}\n\n{(cell.Dim == "namesake" ? Namesake : "")}{body}";
        var at = template.IndexOf("{V}", StringComparison.Ordinal);
        if (at < 0 || template.IndexOf("{V}", at + 1, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException($"The slot '{cell.Slot}' writes the value once.");
        return (template.Remove(at, 3).Insert(at, value), at);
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
    ///   field it leaves out); an omitted field is one TRULIC2070. A positional
    ///   payload of the wrong length is TRULIC2096, and one of two fields is
    ///   TRULIC2067.</item>
    /// </list>
    /// </summary>
    public static IReadOnlyList<(string Code, int Offset, string Message)> Expected(Cell cell)
    {
        if (Unresolved(cell) is { } refusal)
            return [refusal];
        // A case value names a visible owner. In the same-name mode the owner
        // is visible only as the union the slot's alias renames (#1374).
        IReadOnlyList<(string, int, string)> hidden = cell.Hidden && cell.Spelling == "owner" && cell.Positional
            ? [("TRULIC2002", 0, $"Qualified name '{cell.Owner}.{cell.Case}' is not defined: '{cell.Owner}' is not "
                + $"visible here; it is the union the imported alias '{cell.SlotType}' renames. Write "
                + $"'{cell.SlotType}.{cell.Case}', or import '{cell.Owner}' from 'Probe.Right'")]
            : [];
        return [.. hidden, .. PayloadErrors(cell)];
    }

    private static IReadOnlyList<(string Code, int Offset, string Message)> PayloadErrors(Cell cell)
    {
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
            "arity" => [("TRULIC2096", 0, $"{label} has 1 payload field (N: {(cell.Generic ? "T" : "RInner")}) but is applied to 0 arguments.")],
            "two fields" =>
            [
                ("TRULIC2067", 0, $"{label} has 2 payload fields; write it by name, "
                    + "with its fields N, M, not positionally. A positional payload can silently swap two same-typed fields (ADR-0013)."),
            ],
            _ => [],
        };
    }

    /// <summary>
    /// The repair grid: a positional two-field case written bare or under its
    /// owner, declared in the consumer or imported, of a plain or a generic
    /// union, with or without explicit type arguments, beside a shape of the
    /// case's name or not, beside another union that declares the case or
    /// not, and at a slot. The shape is the consumer's (in scope), or another
    /// module's: imported with a list that hides it, or not imported, so no
    /// type of the case's name is in scope. The slot is a function's
    /// <c>return</c>, a <c>let</c> with none, an arrow's target or a block's
    /// <c>init</c>; a transition holds a plain union's state. A generic
    /// union's case uses its parameter in one field (<c>pinned</c>), in no
    /// field (<c>phantom</c>, which another case uses), or in both with two
    /// field types to join (<c>mixed</c>). A bare call carries no type
    /// arguments, and a plain union takes none, so those cells are not
    /// written.
    /// </summary>
    public static IEnumerable<RepairCell> RepairCells() =>
        from spelling in new[] { "bare", "owner" }
        from declared in new[] { "consumer", "imported" }
        from generic in new[] { "none", "pinned", "phantom", "mixed" }
        from typeArguments in new[] { "none", "explicit" }
        from shape in new[] { "none", "local", "hidden", "unimported" }
        from other in new[] { false, true }
        from slot in new[] { "return", "unslotted", "arrow target", "init" }
        where typeArguments == "none" || spelling == "owner" && generic != "none"
        where slot is "return" or "unslotted" || generic == "none"
        select new RepairCell(spelling, declared, generic, typeArguments, shape, other, slot);

    internal sealed record RepairCell(
        string Spelling, string Declared, string Generic, string TypeArguments, string Shape, bool Other, string Slot)
    {
        /// <summary>Whether TRULIC2067's help writes a record literal, stated
        /// here and not read from the help: it does, except where no slot
        /// types the literal and it infers the owner's parameter otherwise
        /// than the call does, from no field (<c>phantom</c>, TRULIC2157) or
        /// from its first field alone (<c>mixed</c>, an <c>Integer</c> where
        /// the call joins to a <c>Decimal</c>).</summary>
        public bool Repairs => Refused && !(Slot == "unslotted" && Generic is "phantom" or "mixed");

        /// <summary>Whether the call names the case and draws TRULIC2067: a
        /// bare call with no slot names nothing beside a type of its name
        /// (TRULIC2157) or a second union that declares it (TRULIC2133).</summary>
        public bool Refused => !(Spelling == "bare" && Slot == "unslotted" && (Shape == "local" || Other));

        /// <summary>The literal's head: the call's own spelling without its
        /// type arguments, or the case under its owner where a bare literal
        /// is the type of the case's name in scope.</summary>
        private string Head => Spelling == "owner" || Shape == "local" ? "Status.Pair" : "Pair";

        /// <summary>The type arguments of the slot's instance.</summary>
        private string Instance => Generic switch
        {
            "none" => "",
            "mixed" => "<Decimal>",
            _ => "<Integer>",
        };

        private string Arguments => TypeArguments == "explicit" ? Instance : "";

        private string Union => Generic switch
        {
            "none" => "union Status {\n  Pair(X: Integer, Y: Integer)\n  Done\n}\n\n",
            "pinned" => "union Status<T> {\n  Pair(X: T, Y: Integer)\n  Done\n}\n\n",
            "phantom" => "union Status<T> {\n  Pair(X: Integer, Y: Integer)\n  Full(V: T)\n  Done\n}\n\n",
            _ => "union Status<T> {\n  Pair(X: T, Y: T)\n  Done\n}\n\n",
        };

        private string Payload => Generic == "mixed" ? "(1, 2.5)" : "(1, 2)";

        public string Value => Spelling == "bare" ? $"Pair{Payload}" : $"Status{Arguments}.Pair{Payload}";

        /// <summary>The consumer with the help's literal in place of the
        /// call.</summary>
        public string Followed => Consumer.Replace(Value, Brace, StringComparison.Ordinal);

        /// <summary>The record literal TRULIC2067's help writes where it
        /// writes one.</summary>
        public string Brace => $"{Head} {{ X: 1, Y: {(Generic == "mixed" ? "2.5" : "2")} }}";

        /// <summary>The module that declares the case, when it is not the
        /// consumer.</summary>
        public string? Right => Declared == "imported" ? $"module Probe.Right\n\n{Union}" : null;

        /// <summary>The module that declares the shape namesake, when it is
        /// not the consumer.</summary>
        public string? Elsewhere => Shape is "hidden" or "unimported"
            ? "module Probe.Elsewhere\n\nshape Pair {\n  Q: Integer\n}\n\nshape Thing {\n  T: Integer\n}\n"
            : null;

        /// <summary>Every module of the cell, by file name, the consumer's
        /// written as <paramref name="consumer"/>.</summary>
        public IEnumerable<(string Name, string Source)> Files(string consumer)
        {
            if (Right is { } right) yield return ("Right.trulic", right);
            if (Elsewhere is { } elsewhere) yield return ("Elsewhere.trulic", elsewhere);
            yield return ("Consumer.trulic", consumer);
        }

        public string Consumer => "module Probe.Consumer\n\n"
            + (Declared == "imported" ? "import Probe.Right\n" : "")
            + (Shape == "hidden" ? "import Probe.Elsewhere { Thing }\n" : "")
            + (Declared == "imported" || Shape == "hidden" ? "\n" : "")
            + (Declared == "consumer" ? Union : "")
            + (Shape == "local" ? "shape Pair {\n  X: Integer\n  Y: Integer\n}\n\n" : "")
            + (Other ? "union Other {\n  Pair(A: Integer, B: Integer)\n  Nil\n}\n\n" : "")
            + Slot switch
            {
                "return" => $"pure F(): Status{Instance}\n  verify \"builds\" {{\n    () != Status{Instance}.Done\n  }}\n{{\n  return {Value};\n}}\n",
                "unslotted" => $"pure F(): Integer\n  verify \"builds\" {{\n    () == 1\n  }}\n{{\n  let s = {Value};\n  return 1;\n}}\n",
                "arrow target" => "shape M {\n  St: Status\n\n  transitions on St {\n    init { St: Status.Done }\n"
                    + $"    Go: Done => {Value}\n\n    verify \"goes\" {{\n"
                    + "      Go(M { St: Status.Done }) is { St: Status.Pair { X: 1, Y: 2 } }\n    }\n  }\n}\n",
                _ => $"shape M {{\n  St: Status\n\n  transitions on St {{\n    init {{ St: {Value} }}\n"
                    + "    Go: Pair => Done\n\n    verify \"goes\" {\n"
                    + "      Go(M { St: Status.Pair { X: 1, Y: 2 } }) is { St: Status.Done }\n    }\n  }\n}\n",
            };

        public override string ToString() =>
            $"{Spelling} | {Declared} | {Generic} | {TypeArguments} | shape {Shape} | {(Other ? "other" : "no other")} | {Slot}";
    }

    /// <summary>The value as the messages quote it.</summary>
    private static string Quoted(Cell cell) =>
        cell.Positional ? Value(cell) : $"{Head(cell)} {(cell.Payload == "missing field" ? "{}" : PayloadText(cell))}";

    /// <summary>
    /// The one error a cell whose case does not resolve draws, at its head,
    /// or null when the case resolves.
    /// <list type="bullet">
    ///   <item>A value names a case through its slot or its written owner. An
    ///   owner name no import brings in, or a bare name with no slot and no
    ///   visible owner, types nothing (TRULIC2157), and a brace names each
    ///   owner an import list leaves out. A module or import
    ///   qualifier reaches the owner its module declares.</item>
    ///   <item>A check no clause closes names the owner it writes, which its
    ///   qualifier must bring in (§4.2, TRULIC2001), and the emitter builds a
    ///   bare head by its visible name, so a case only hidden declarations
    ///   declare is TRULIC2001 too.</item>
    ///   <item>In the listed mode only Right's owner is visible, so a bare name
    ///   with no slot names Right's case.</item>
    /// </list>
    /// </summary>
    private static (string Code, int Offset, string Message)? Unresolved(Cell cell)
    {
        var bare = cell.Spelling.StartsWith("bare", StringComparison.Ordinal);
        var unslotted = cell.Slot == "unslotted";
        if (cell.Hidden && cell.Slot == "check unclosed")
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
                $"Rejection '{cell.Case}' in function 'G' names no visible declaration: {declares}, "
                + "and no import brings it in by name.");
        }
        // A bare call with no slot names a visible case or nothing.
        if (cell.Positional && cell.Hidden && bare && unslotted)
            return ("TRULIC2002", 0, $"Function '{cell.Case}' is not defined");
        // A case through a hidden owner names nothing: a brace anywhere, and a
        // call no slot types. A call at a slot is bound to the slot's union, and
        // Expected adds its TRULIC2002 beside the payload's errors.
        if (cell.Hidden && cell.Spelling == "owner" && (!cell.Positional || unslotted))
            return ("TRULIC2002", 0, $"Qualified name '{cell.Owner}.{cell.Case}' is not defined: '{cell.Owner}' names "
                + "no binding, field, type, function, variant, or import visible here");
        if (cell.Hidden && cell.Spelling == "owner")
            return null;
        if (cell.Hidden && bare && unslotted)
        {
            // Each owner of the case is public, and its import list leaves it out (#1518).
            var (o, c) = (cell.Owner, cell.Case);
            return ("TRULIC2157", 0, $"the type of `{Quoted(cell)}` cannot be inferred here: `{c}` is a case of "
                + (cell.Spelling == "bare unique"
                    ? $"`Probe.Right.{o}`, which the import list of `Probe.Right` leaves out; write `Right.{o}.{c} {{ … }}`"
                    : $"`Probe.Left.{o}` and `Probe.Right.{o}`, which the import lists of `Probe.Left` and `Probe.Right` "
                        + $"leave out; write `Left.{o}.{c} {{ … }}` or `Right.{o}.{c} {{ … }}`"));
        }
        if (bare && cell.Different && cell.Spelling == "bare shared" && (unslotted || cell.Slot == "check unclosed"))
        {
            var (l, r) = (cell.LeftOwner, cell.Owner);
            var (first, second) = cell.Order == "left first" ? (l, r) : (r, l);
            return ("TRULIC2133", 0,
                $"Variant '{cell.Case}' is written without its union, and its position does not give one union. "
                + $"'{first}' and '{second}' each declare it; write the union: '{first}.{cell.Case}' or '{second}.{cell.Case}'.");
        }
        // A generic case with no slot, or in a check no clause closes, takes its
        // instance from its fields; a payload that sets no valid `N` pins none.
        if (cell.Generic && cell.Payload != "valid" && (unslotted || cell.Slot == "check unclosed"))
            return ("TRULIC2157", 0,
                $"cannot infer `T` of `{cell.Owner}` for `{Head(cell)} {{ … }}`: nothing here pins it. "
                + $"Use the value where a slot states its type, such as a `let` written `: {cell.Owner}<…>`");
        return null;
    }
}
