using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Xunit;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The judgment of a written rejection head (<c>RejectionHeads.Judge</c>)
/// across every kind of subject that has channels, every position that writes
/// a head, both forms and each head syntax the subject's member can take
/// (language reference §4.2). Each cell states its complete outcome: a legal
/// cell is compiled and run, and its row names the member the head resolved
/// to; a refused cell pins its one diagnostic and where it stands; a cell the
/// language cannot write is counted with the reason. The transition and fact
/// positions, which take no bare head, are <c>BareRejectionMemberTests</c>'.
/// <para>
/// The subjects, positions, forms and syntaxes are hand-kept, not derived: a
/// subject kind or a rejection position the language adds is not crossed until
/// a row names it.
/// </para>
/// </summary>
public sealed class RejectionHeadFamilyGridTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "trulic-head-family-" + Guid.NewGuid().ToString("N"));

    public RejectionHeadFamilyGridTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    /// <summary>One kind of subject: the owner a qualified head writes, its
    /// clause (an extern's <c>Result</c> error), and the head syntaxes its
    /// member can take.</summary>
    private sealed record Subject(string Name, string Owner, string Clause, bool Extern, string[] Syntaxes);

    private const string Function = "function";
    private const string ExternBare = "extern, bare return";
    private const string ExternDeclared = "extern, Result of a declared error";
    private const string ExternFault = "extern, Result of ExternFault";
    private const string BuiltIn = "built-in error channel";
    private const string AliasChannel = "alias channel";
    private const string MemberClause = "member clause";
    private const string Later = "several channels, a later one carries it";
    private const string Both = "several channels, two carry it";
    private const string BothReversed = "several channels, two carry it, reversed";
    private const string Twice = "several channels, one named twice";
    private const string None = "several channels, none carries it";

    private static readonly Subject[] Subjects =
    [
        new(Function, "E", "E", false, ["name", "positional", "braced"]),
        new(ExternBare, "ExternFault", "", true, ["name", "braced"]),
        new(ExternDeclared, "E", "E", true, ["name", "positional", "braced"]),
        new(ExternFault, "ExternFault", "ExternFault", true, ["name", "braced"]),
        new(BuiltIn, "DaylightSavingFault", "DaylightSavingFault", false, ["name"]),
        new(AliasChannel, "WireId", "WireId.OutOfRange", false, ["name"]),
        new(MemberClause, "E", "", false, ["name", "positional", "braced"]),
        new(Later, "Late", "E | Late", false, ["name", "positional", "braced"]),
        new(Both, "E", "E | Late", false, ["name", "positional", "braced"]),
        new(BothReversed, "E", "Late | E", false, ["name", "positional", "braced"]),
        new(Twice, "E", "E | E", false, ["name", "positional", "braced"]),
        new(None, "Other", "E | Late", false, ["name", "positional", "braced"]),
    ];

    private static readonly string[] Positions = ["check", "reject", "row", "arm", "otherwise"];
    private static readonly string[] HeadForms = ["bare", "qualified"];

    public static TheoryData<string, string, string, string> Cells()
    {
        var cells = new TheoryData<string, string, string, string>();
        foreach (var subject in Subjects)
            foreach (var position in Positions)
                foreach (var form in HeadForms)
                    foreach (var syntax in subject.Syntaxes)
                        cells.Add(subject.Name, position, form, syntax);
        return cells;
    }

    /// <summary>The member's name and declaration in one syntax: a fieldless
    /// member for a name, one with a field for a payload.</summary>
    private static (string Name, string Declaration) MemberOf(Subject subject, string syntax) => subject.Name switch
    {
        ExternBare or ExternFault => ("Unexpected", ""),
        BuiltIn => ("SkippedByDaylightSaving", ""),
        AliasChannel => ("OutOfRange", ""),
        _ => syntax == "name" ? ("Zero", "Zero") : ("Neg", "Neg(At: Integer)"),
    };

    /// <summary>The head in one syntax: as a check or a <c>reject</c> writes
    /// it, as a row expects it, and as an arm matches it with the arm's
    /// value.</summary>
    private static (string Written, string Row, string Arm, string ArmValue) Head(Subject subject, string syntax, string form)
    {
        var prefix = form == "qualified" ? subject.Owner + "." : "";
        var name = MemberOf(subject, syntax).Name;
        return syntax switch
        {
            "positional" => ($"{prefix}{name}(a)", $"{prefix}{name}(-1)", $"{prefix}{name}(at)", "at"),
            "braced" when name == "Unexpected" => (
                $"{prefix}{name} {{ Extern: \"F\", ExceptionType: \"Check\", Detail: \"negative\" }}",
                $"{prefix}{name} {{ Detail: \"negative\" }}",
                $"{prefix}{name} {{ Extern: _, ExceptionType: _, Detail: d }}", "0"),
            "braced" => ($"{prefix}{name} {{ At: a }}", $"{prefix}{name} {{ At: -1 }}", $"{prefix}{name} {{ At: at }}", "at"),
            _ => ($"{prefix}{name}", $"{prefix}{name}", $"{prefix}{name}", "0"),
        };
    }

    /// <summary>
    /// The errors one module declares, each carrying only what its subject
    /// raises, so no carried member is dead. <c>Other</c> declares the member
    /// too and is in no clause: a visible type outside the clause changes
    /// nothing (§4.2).
    /// </summary>
    private static string Errors(Subject subject, string syntax)
    {
        var member = MemberOf(subject, syntax).Declaration;
        var other = $"error Other {{\n  {(member.Length > 0 ? member : "Zero")}\n}}\n";
        return subject.Name switch
        {
            Later => $"error E {{\n  Keep\n}}\n\nerror Late {{\n  {member}\n}}\n\n{other}",
            Both or BothReversed => $"error E {{\n  {member}\n}}\n\nerror Late {{\n  {member}\n}}\n",
            None => $"error E {{\n  Keep\n}}\n\nerror Late {{\n  Spare\n}}\n\nerror Other {{\n  {member}\n}}\n",
            ExternBare or ExternFault or BuiltIn or AliasChannel => other,
            _ => $"error E {{\n  {member}\n}}\n\n{other}",
        };
    }

    /// <summary>The checks and rows a subject needs beyond the member under
    /// test: every other carried member is raised and demonstrated.</summary>
    private static (string Checks, string Rows) Extras(Subject subject, string syntax)
    {
        var member = MemberOf(subject, syntax).Name;
        return subject.Name switch
        {
            Later => ("  check a != 5 rejects E.Keep\n", "    (5) rejects E.Keep\n"),
            BuiltIn => ("  check a != 5 rejects DaylightSavingFault.AmbiguousByDaylightSaving\n",
                "    (5) rejects DaylightSavingFault.AmbiguousByDaylightSaving\n"),
            Both or BothReversed => ($"  check a != 5 rejects Late.{(member == "Neg" ? "Neg(a)" : member)}\n", $"    (5) rejects Late.{member}\n"),
            None => ("  check a != 5 rejects E.Keep\n  check a != 6 rejects Late.Spare\n",
                "    (5) rejects E.Keep\n    (6) rejects Late.Spare\n"),
            _ => ("", ""),
        };
    }

    private const string Alias =
        "type WireId: Integer\n  check value >= 0 rejects OutOfRange(\"a wire id is not negative\")\n"
        + "  verify \"w\" {\n    (1) == 1\n    (-1) rejects OutOfRange\n  }\n\n";

    /// <summary>The module of one cell, the host body of an extern, and the
    /// module that holds an arm over an extern's call.</summary>
    private static (string Source, string? Impl, string? Use) Module(Subject subject, string position, string form, string syntax)
    {
        var head = Head(subject, syntax, form);
        // Every other position spells the member qualified, so only the
        // position under test writes the head the cell judges.
        var owned = Head(subject, syntax, "qualified");
        var name = MemberOf(subject, syntax).Name;
        // An extern of ExternFault rejects through its host; a subject whose
        // clause carries no such member raises it only where the cell writes it.
        var raisedElsewhere = subject.Name is not (ExternBare or ExternFault or None);
        var rejectsAt = position == "check"
            ? $"  check a >= 0 rejects {head.Written}\n"
            : raisedElsewhere && position != "reject" ? $"  check a >= 0 rejects {owned.Written}\n" : "";
        var (extraChecks, extraRows) = Extras(subject, syntax);
        var rowHead = position == "row" ? head.Row : owned.Row;
        // A second row names the member without its payload, so the member is
        // demonstrated whatever the row under test states. A clause that does
        // not carry the member owes no row of it.
        var rows = "  verify \"f\" {\n    (1) == 1\n    (2) == 2\n"
            + (subject.Name == None && position != "row" ? "" : $"    (-1) rejects {rowHead}\n")
            + (subject.Name == None ? "" : $"    (-2) rejects {subject.Owner}.{name}\n")
            + $"{extraRows}  }}\n";
        var clause = subject.Name == MemberClause ? $"E.{name}" : subject.Clause;

        string declaration;
        if (subject.Extern)
        {
            var returns = subject.Name == ExternBare ? "Integer" : $"Result<Integer, {clause}>";
            declaration = $"public extern F(a: Integer): {returns}\n{rejectsAt}{rows}";
        }
        else
        {
            var body = position == "reject"
                ? $"{{\n  if (a < 0) {{\n    reject {head.Written};\n  }}\n  return a;\n}}\n"
                : "{ return a; }\n";
            declaration = $"pure F(a: Integer): Integer\n  rejects {clause}\n{rejectsAt}{extraChecks}{rows}{body}";
        }

        var caller = "";
        if (position == "arm")
        {
            // A caller of several channels hands on the kinds its arm leaves.
            var several = subject.Name is Later or Both or BothReversed or None;
            caller = $"\npure C(x: Integer): Integer\n{(several ? $"  rejects {clause}\n" : "")}"
                + $"  verify \"c\" {{\n    (1) == 1\n    (-1) == {(head.ArmValue == "at" ? "-1" : "0")}\n"
                + (several ? extraRows : "")
                + $"  }}\n{{\n  return match F(x) {{\n    {head.Arm} => {head.ArmValue}\n    _ => x\n  }};\n}}\n";
        }

        var subjectModule = subject.Extern ? "extern module Test.Grid impl \"Grid.impl.cs\"" : "module Test.Grid";
        var declarations = subject.Name == AliasChannel ? Alias : "";
        // An extern module declares externs only, so an arm over an extern's
        // call is written in a module that imports it.
        var source = $"{subjectModule}\n\n{Errors(subject, syntax)}\n{declarations}{declaration}{(subject.Extern ? "" : caller)}";
        var use = subject.Extern && caller.Length > 0 ? $"module Test.Use\n\nimport Test.Grid\n{caller}" : null;
        if (!subject.Extern)
            return (source, null, null);
        var resultType = subject.Name == ExternBare ? "long" : $"Result<long, {clause}>";
        var bodyText = subject.Name switch
        {
            ExternBare => "a < 0 ? throw new System.InvalidOperationException(\"negative\") : a",
            ExternFault => "a < 0 ? throw new System.InvalidOperationException(\"negative\") : Result.Ok<long, ExternFault>(a)",
            _ => $"Result.Ok<long, {clause}>(a)",
        };
        var impl = "using Trulic.Runtime;\nnamespace Test.Grid;\npublic static partial class GridFunctions\n{\n"
            + $"    private static partial {resultType} F__Impl(long a) => {bodyText};\n}}\n";
        return (source, impl, use);
    }

    /// <summary>The reason a cell cannot be written, or null.</summary>
    private static string? NotWritable(Subject subject, string position) => position switch
    {
        "otherwise" => "`otherwise rejects` belongs to a transition, which takes no bare head (TRULIC2095, BareRejectionMemberTests)",
        "reject" when subject.Extern => "an extern has no body to hold a `reject`",
        _ => null,
    };

    /// <summary>The known gap a cell falls in, or null: written, but the
    /// language has no rule for it yet.</summary>
    private static string? KnownGap(Subject subject, string position) =>
        position == "arm" && subject.Name is Later or Both or BothReversed or None
            ? "known gap: no handling form for several owners (PR G / prepared decision)"
            : null;

    /// <summary>One cell's outcome: not writable, run with every result
    /// verified, run with the row's false claim failing, or refused with these
    /// codes at these markers.</summary>
    private sealed record Outcome(string Kind, string? Reason = null, (string Code, string Marker, int Offset)[]? Refusals = null);

    /// <summary>
    /// The outcome §4.2 states for a cell. A bare head is the one carried kind
    /// of its name; two carried kinds are TRULIC2170 and none is TRULIC3004. A
    /// member of another written owner is TRULIC3004 where it builds a
    /// rejection, and a false claim that fails where a row expects it. A
    /// member with fields written without them is TRULIC2157, and a check on
    /// an extern with a bare return is TRULIC2064.
    /// </summary>
    private static Outcome Expected(Subject subject, string position, string form, string syntax)
    {
        if (NotWritable(subject, position) is { } reason)
            return new("n/a", reason);
        if (KnownGap(subject, position) is { } gap)
            return new("gap", gap);
        var head = Head(subject, syntax, form);
        var atHead = ("check a >= 0 rejects " + head.Written, "check a >= 0 rejects ".Length);
        var atStatement = ($"reject {head.Written};", 0);
        var atRow = ("(-1) rejects " + head.Row, "(-1) rejects ".Length);
        (string Code, string Marker, int Offset) At(string code, (string Marker, int Offset) where) => (code, where.Marker, where.Offset);
        var bare = form == "bare";
        switch (subject.Name)
        {
            case ExternFault when position == "check" && syntax == "name":
                return Refused(At(DiagnosticCodes.TypeNotInferred, atHead));
            case ExternBare when position == "check":
                var refusals = new List<(string, string, int)> { At(DiagnosticCodes.ExternCheckRequiresResultReturn, ("check a >= 0 rejects", 0)) };
                if (syntax == "name")
                    refusals.Add(At(DiagnosticCodes.TypeNotInferred, atHead));
                return Refused([.. refusals]);
            case Both or BothReversed when bare:
                var ambiguous = At(DiagnosticCodes.AmbiguousRejection,
                    position switch { "check" => atHead, "reject" => atStatement, _ => atRow });
                return position == "row" ? Refused(ambiguous)
                    : Refused(ambiguous, (DiagnosticCodes.DeadContractMember, "pure F(", 0));
            case None:
                return position switch
                {
                    "check" => Refused(At(DiagnosticCodes.ClosedRejectionSetViolation, atHead)),
                    "reject" => Refused(At(DiagnosticCodes.ClosedRejectionSetViolation, atStatement)),
                    _ when bare => Refused(At(DiagnosticCodes.ClosedRejectionSetViolation, atRow)),
                    _ => new("row fails"),
                };
            default:
                return new("run");
        }

        static Outcome Refused(params (string, string, int)[] refusals) => new("refused", Refusals: refusals);
    }

    internal static void AHead_HasTheOutcomeItsSubjectsChannelsGiveIt(string root, string subjectName, string position, string form, string syntax)
    {
        var subject = Subjects.Single(s => s.Name == subjectName);
        var expected = Expected(subject, position, form, syntax);
        if (expected.Kind is "n/a" or "gap")
            return;
        var (source, impl, use) = Module(subject, position, form, syntax);
        List<Trulic.Compiler.Ast.ModuleDecl> modules = [TrulicParser.Parse(source)];
        if (use is not null)
            modules.Add(TrulicParser.Parse(use));
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Location.Line, d.Location.Column))
            .ToList();
        if (expected.Kind == "refused")
        {
            var stated = expected.Refusals!
                .Select(r => (r.Code, LocationOf(source, r.Marker, r.Offset)))
                .Select(r => (r.Code, r.Item2.Line, r.Item2.Column))
                .ToList();
            Assert.Equal(stated, errors);
            return;
        }

        Assert.Empty(errors);
        var dir = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Grid.trulic"), source);
        if (impl is not null)
            File.WriteAllText(Path.Combine(dir, "Grid.impl.cs"), impl);
        if (use is not null)
            File.WriteAllText(Path.Combine(dir, "Use.trulic"), use);
        var run = VerifyRunner.Run(dir);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Message}"));
        var failed = run.Results.Where(r => r.State != VerificationState.Verified).ToList();
        if (expected.Kind == "run")
        {
            Assert.NotEmpty(run.Results);
            Assert.Empty(failed.Select(r => $"{r.State} {r.EntryName}: {r.Message}"));
        }
        else
        {
            // The row's member is another owner's, which the call can never
            // raise: the row is the one result that fails.
            var row = Assert.Single(failed);
            Assert.Equal(VerificationState.Failed, row.State);
            Assert.Equal(LocationOf(source, "(-1) rejects ", 0).Line, row.Line);
        }
    }

    private static (int Line, int Column) LocationOf(string source, string marker, int offset)
    {
        var at = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0 && at == source.LastIndexOf(marker, StringComparison.Ordinal), $"'{marker}' is written once.");
        at += offset;
        return (source[..at].Count(c => c == '\n') + 1, at - source.LastIndexOf('\n', at));
    }

    /// <summary>The totals, from the axes: every cell is counted once, under
    /// the outcome its subject's channels give it.</summary>
    [Fact]
    public void TheGrid_HasItsDeclaredTotals()
    {
        Assert.Equal(12, Subjects.Length);
        Assert.Equal(5, Positions.Length);
        var outcomes = Subjects
            .SelectMany(s => Positions.SelectMany(p => HeadForms.SelectMany(f => s.Syntaxes.Select(x => Expected(s, p, f, x).Kind))))
            .GroupBy(kind => kind)
            .ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(Subjects.Sum(s => Positions.Length * HeadForms.Length * s.Syntaxes.Length), Cells().Count);
        Assert.Equal(new Dictionary<string, int>
        {
            ["run"] = 160,
            ["refused"] = 39,
            ["row fails"] = 3,
            ["n/a"] = 74,
            ["gap"] = 24,
        }, outcomes);
    }

    /// <summary>
    /// How a qualified head writes its owner, and what that owner is to the
    /// writing module. The module declares its own <c>error E { Zero }</c> and
    /// imports a library that declares <c>E { Zero }</c> too, off the import
    /// list, and <c>Fault { Zero }</c>, on it. A qualifier in a rejection
    /// reaches only the names its import brings in (§6.1.3), so the library's
    /// <c>E</c> is an owner the module cannot name, through the import's alias
    /// or through the module path alike; <c>L.Fault</c> is one it can name,
    /// outside the clause.
    /// </summary>
    private static readonly (string Name, string Head, string Reach)[] Owners =
    [
        ("the library's, off the import list, through the import's alias", "L.E.Zero", "unbound"),
        ("the library's, off the import list, through the module path", "Probe.Lib.E.Zero", "unbound"),
        ("the library's, on the import list", "L.Fault.Zero", "foreign"),
        ("the module's own", "E.Zero", "own"),
    ];

    private static readonly string[] OwnerPositions = ["check", "reject", "extern check", "several channels", "row"];

    public static TheoryData<string, string> OwnerCells()
    {
        var cells = new TheoryData<string, string>();
        foreach (var (name, _, _) in Owners)
            foreach (var position in OwnerPositions)
                cells.Add(name, position);
        return cells;
    }

    private const string Library =
        "module Probe.Lib\n\nerror E {\n  Zero\n}\n\nerror Fault {\n  Zero\n}\n\nshape Other {\n  N: Integer\n}\n";

    private const string OwnerImport = "import Probe.Lib as L { Other, Fault }\n\n";

    /// <summary>The module of one owner cell, and the host body of an
    /// extern.</summary>
    private static (string Source, string? Impl) OwnerModule(string head, string position)
    {
        var raised = position is "row" ? "E.Zero" : head;
        var row = position is "row" ? head : "E.Zero";
        var several = position == "several channels";
        var errors = "error E {\n  Zero\n}\n\n" + (several ? "error Late {\n  Spare\n}\n\n" : "");
        var check = position == "reject" ? "" : $"  check a >= 0 rejects {raised}\n";
        var rows = $"  verify \"f\" {{\n    (1) == 1\n    (2) == 2\n    (-1) rejects {row}\n"
            + (position is "row" ? "    (-2) rejects E.Zero\n" : "")
            + (several ? "    (5) rejects Late.Spare\n" : "") + "  }\n";
        if (position == "extern check")
        {
            var source = "extern module Probe.Use impl \"Use.impl.cs\"\n\n" + OwnerImport + errors
                + $"public extern F(a: Integer): Result<Integer, E>\n{check}{rows}";
            const string impl = "using Trulic.Runtime;\nnamespace Probe.Use;\npublic static partial class UseFunctions\n{\n"
                + "    private static partial Result<long, E> F__Impl(long a) => Result.Ok<long, E>(a);\n}\n";
            return (source, impl);
        }
        var body = position == "reject"
            ? $"{{\n  if (a < 0) {{\n    reject {raised};\n  }}\n  return a;\n}}\n"
            : "{ return a; }\n";
        return ("module Probe.Use\n\n" + OwnerImport + errors
            + $"pure F(a: Integer): Integer\n  rejects {(several ? "E | Late" : "E")}\n{check}"
            + (several ? "  check a != 5 rejects Late.Spare\n" : "") + $"{rows}{body}", null);
    }

    /// <summary>
    /// A qualified head is judged in the scope of the module that writes it:
    /// its module qualifier and type resolve as a pair, never as a member of
    /// the clause's <c>E</c> by its last two segments (D-R20). An owner the
    /// qualifier does not bring in is <c>TRULIC2001</c>, wherever it is
    /// written; an owner it does bring in, outside the clause, is
    /// <c>TRULIC3004</c> where it is raised and a claim the call can never meet
    /// in a row, so the row fails (a second row expecting the module's own
    /// <c>E.Zero</c> keeps the check covered, so that row is the only failure).
    /// The module's own <c>E.Zero</c> runs. A refusal stands at the head, at
    /// the statement for a <c>reject</c>, as the family grid places it.
    /// </summary>
    [Theory]
    [MemberData(nameof(OwnerCells))]
    public void AQualifiedOwner_IsResolvedInTheWritingModulesScope(string ownerName, string position)
    {
        var (_, head, reach) = Owners.Single(o => o.Name == ownerName);
        var (source, impl) = OwnerModule(head, position);
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Library), TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Location.Line, d.Location.Column))
            .ToList();
        if (reach == "unbound" || reach == "foreign" && position != "row")
        {
            var at = position switch
            {
                "reject" => LocationOf(source, $"reject {head};", 0),
                "row" => LocationOf(source, $"(-1) rejects {head}", "(-1) rejects ".Length),
                _ => LocationOf(source, $"check a >= 0 rejects {head}", "check a >= 0 rejects ".Length),
            };
            var code = reach == "unbound" ? DiagnosticCodes.UndefinedType : DiagnosticCodes.ClosedRejectionSetViolation;
            var expected = new List<(string, int, int)> { (code, at.Line, at.Column) };
            if (position == "several channels")
            {
                var function = LocationOf(source, "pure F(", 0);
                expected.Add((DiagnosticCodes.DeadContractMember, function.Line, function.Column));
            }
            Assert.Equal(expected, errors);
            return;
        }

        Assert.Empty(errors);
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Lib.trulic"), Library);
        File.WriteAllText(Path.Combine(dir, "Use.trulic"), source);
        if (impl is not null)
            File.WriteAllText(Path.Combine(dir, "Use.impl.cs"), impl);
        var run = VerifyRunner.Run(dir);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Message}"));
        var failed = run.Results.Where(r => r.State != VerificationState.Verified).ToList();
        if (reach == "own")
        {
            Assert.Empty(failed.Select(r => $"{r.State} {r.EntryName}: {r.Message}"));
            return;
        }
        var failedRow = Assert.Single(failed);
        Assert.Equal(VerificationState.Failed, failedRow.State);
        Assert.Equal(LocationOf(source, "(-1) rejects ", 0).Line, failedRow.Line);
    }

    /// <summary>
    /// An opaque rejection (an alias's check) owes its payload by the owner
    /// its qualifier and type name as one pair, not by the type's last
    /// segment (CP-D1). Each module is refused by its import rule first; the
    /// payload rule adds TRULIC2157 only where the owner the head names has
    /// fields. The member has fields on one side of the name clash only.
    /// </summary>
    public static TheoryData<string> PayloadOwnerCases() => new("B2", "A1", "A4");

    private static (string[] Libraries, string Use, (string Code, int Line, int Column)[] Errors) PayloadOwnerCase(string name)
    {
        const string alias = "type Count: Integer\n  check value >= 0 rejects {0}\n  verify \"c\" {{\n    (1) == 1\n    (-1) rejects {0}\n  }}\n";
        return name switch
        {
            // Two imports list `E`: Y's Bad has no fields, X's has one.
            "B2" => (
                ["module Probe.A\n\nerror E {\n  Bad(N: Integer)\n}\n", "module Probe.B\n\nerror E {\n  Bad\n}\n"],
                "module Probe.Use\n\nimport Probe.A as X { E }\nimport Probe.B as Y { E }\n\n" + string.Format(alias, "Y.E.Bad"),
                [(DiagnosticCodes.CrossImportCollision, 4, 1)]),
            // The local E's Bad has a field; the imported E's, which L.E names, has none.
            "A1" => (
                ["module Probe.Lib\n\nerror E {\n  Bad\n}\n"],
                "module Probe.Use\n\nimport Probe.Lib as L { E }\n\nerror E {\n  Bad(N: Integer)\n}\n\n" + string.Format(alias, "L.E.Bad"),
                [(DiagnosticCodes.DuplicateDeclaration, 3, 1)]),
            // The reverse: the imported Bad, which L.E names, has the field.
            "A4" => (
                ["module Probe.Lib\n\nerror E {\n  Bad(N: Integer)\n}\n"],
                "module Probe.Use\n\nimport Probe.Lib as L { E }\n\nerror E {\n  Bad\n}\n\n" + string.Format(alias, "L.E.Bad"),
                [(DiagnosticCodes.DuplicateDeclaration, 3, 1), (DiagnosticCodes.TypeNotInferred, 10, 28)]),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
    }

    [Theory]
    [MemberData(nameof(PayloadOwnerCases))]
    public void AnOpaqueRejectionsPayload_IsOwedByTheOwnerItsQualifierNames(string name)
    {
        var (libraries, use, expected) = PayloadOwnerCase(name);
        var errors = SemanticAnalyzer.Analyze([.. libraries.Select(TrulicParser.Parse), TrulicParser.Parse(use)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Location.Line, d.Location.Column))
            .OrderBy(e => e.Line).ThenBy(e => e.Column)
            .ToList();
        Assert.Equal(expected, errors);
    }

    /// <summary>The owner axis's totals: 10 unknown owners and 4 foreign ones
    /// refused, 1 false-claim row, 5 that run.</summary>
    [Fact]
    public void TheOwnerAxis_HasItsDeclaredTotals()
    {
        Assert.Equal(4 * 5, OwnerCells().Count);
        var unknown = Owners.Count(o => o.Reach == "unbound") * OwnerPositions.Length;
        var foreign = Owners.Count(o => o.Reach == "foreign") * (OwnerPositions.Length - 1);
        var falseRows = Owners.Count(o => o.Reach == "foreign");
        var runs = Owners.Count(o => o.Reach == "own") * OwnerPositions.Length;
        Assert.Equal((10, 4, 1, 5), (unknown, foreign, falseRows, runs));
        Assert.Equal(OwnerCells().Count, unknown + foreign + falseRows + runs);
    }

    /// <summary>
    /// The positions no <c>rejects</c> clause closes, where a head names the
    /// error it raises by its owner alone: a command's arrow check (one line
    /// and in a block), its <c>otherwise rejects</c>, a decorating block's
    /// check, a fact's check, an alias's and a record's check, and the rows of
    /// a transitions block and of an alias.
    /// </summary>
    private static readonly string[] UnclosedPositions =
    [
        "arrow check", "command check", "otherwise", "decorating check", "fact check",
        "transition row", "alias check", "alias row", "record check",
    ];

    public static TheoryData<string, string> UnclosedOwnerCells()
    {
        var cells = new TheoryData<string, string>();
        foreach (var (name, _, _) in Owners)
            foreach (var position in UnclosedPositions)
                cells.Add(name, position);
        return cells;
    }

    /// <summary>The module of one unclosed cell, with the text that marks the
    /// head it raises (null for a row position, whose check raises the
    /// module's own <c>E.Zero</c>) and the row that expects it.</summary>
    private static (string Source, string? Raised, string Row) UnclosedModule(string head, string reach, string position)
    {
        var lead = "module Probe.Use\n\n" + OwnerImport + "error E {\n  Zero\n}\n\n";
        switch (position)
        {
            case "arrow check" or "transition row":
            {
                var raised = position == "transition row" ? "E.Zero" : head;
                var row = $"Go(Open, 0) rejects {head}";
                return (lead + "union Status {\n  Open\n  Paid\n\n  transitions {\n    init Open\n"
                    + $"    Go(n: Integer): Open => Paid\n      check n > 0 rejects {raised}\n\n"
                    + $"    verify \"go\" {{\n      Go(Open, 1) == Paid\n      {row}\n"
                    + (position == "transition row" ? "      Go(Open, -1) rejects E.Zero\n" : "")
                    + "    }\n  }\n}\n",
                    position == "transition row" ? null : $"check n > 0 rejects {head}", row);
            }
            case "command check":
            {
                var row = $"Go(Open, 0) rejects {head}";
                return (lead + "union Status {\n  Open\n  Paid\n\n  transitions {\n    init Open\n"
                    + $"    Go(n: Integer) {{\n      Open => Paid\n        check n > 0 rejects {head}\n    }}\n\n"
                    + $"    verify \"go\" {{\n      Go(Open, 1) == Paid\n      {row}\n    }}\n  }}\n}}\n",
                    $"check n > 0 rejects {head}", row);
            }
            case "otherwise":
            {
                var row = $"Go(Open, 0) rejects {head}";
                return (lead + "union Status {\n  Open\n  Paid\n\n  transitions {\n    init Open\n"
                    + $"    Go(n: Integer) {{\n      Open => Paid when n > 0\n      otherwise rejects {head}\n    }}\n\n"
                    + $"    verify \"go\" {{\n      Go(Open, 1) == Paid\n      {row}\n    }}\n  }}\n}}\n",
                    $"otherwise rejects {head}", row);
            }
            case "decorating check":
            {
                var row = $"Go(Item {{ State: Status.Open }}, 0) rejects {head}";
                return (lead + "union Status {\n  Open\n  Paid\n\n  transitions {\n    init Open\n"
                    + "    Go(n: Integer): Open => Paid\n\n    verify \"go\" {\n      Go(Open, 1) == Paid\n    }\n  }\n}\n\n"
                    + "shape Item {\n  State: Status\n\n  transitions on State {\n"
                    + $"    Go\n      check n > 0 rejects {head}\n\n    verify \"item\" {{\n"
                    + "      Go(Item { State: Status.Open }, 1) == Item { State: Status.Paid }\n"
                    + $"      {row}\n    }}\n  }}\n}}\n",
                    $"check n > 0 rejects {head}", row);
            }
            case "fact check":
            {
                var row = $"[Ev.Surge(0)] rejects {head}";
                return (lead + "union Ev {\n  Surge(N: Integer)\n  Restored\n}\n\n"
                    + "union Lamp {\n  Off\n  On\n\n  transitions {\n    init Off\n"
                    + $"    Ev {{\n      Surge(n): _ => On\n        check n > 0 rejects {head}\n"
                    + "      Restored: _ => unchanged\n    }\n\n"
                    + $"    verify \"facts\" {{\n      [Ev.Surge(1)] == On\n      {row}\n    }}\n  }}\n}}\n",
                    $"check n > 0 rejects {head}", row);
            }
            case "alias check" or "alias row":
            {
                var raised = position == "alias row" ? "E.Zero" : head;
                var row = $"(-1) rejects {head}";
                return (lead + $"type Count: Integer\n  check value >= 0 rejects {raised}\n"
                    + $"  verify \"c\" {{\n    (1) == 1\n    {row}\n"
                    + (position == "alias row" ? "    (-2) rejects E.Zero\n" : "") + "  }\n",
                    position == "alias row" ? null : $"check value >= 0 rejects {head}", row);
            }
            case "record check":
            {
                // The record's check raises where a function builds it, so
                // the function's clause names the owner the check raises; an
                // owner nothing can name leaves it the module's own.
                var row = $"(-1) rejects {head}";
                return (lead + $"shape Item {{\n  Count: Integer\n  check Count >= 0 rejects {head}\n}}\n\n"
                    + $"pure Make(n: Integer): Integer\n  rejects {(reach == "foreign" ? "Fault" : "E")}\n"
                    + $"  verify \"m\" {{\n    (1) == 1\n    {row}\n  }}\n"
                    + "{\n  let item = Item { Count: n };\n  return item.Count;\n}\n",
                    $"check Count >= 0 rejects {head}", row);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(position));
        }
    }

    /// <summary>
    /// A qualified head where no clause closes the set is judged in the
    /// writing module's scope too (D-R26), never emitted unjudged. An owner the
    /// qualifier does not bring in is <c>TRULIC2001</c> at the head and at each
    /// row that writes it. A listed owner the position may raise runs: a
    /// transitions block's channel is the owner its checks name, and so is an
    /// alias's or a record's. Expected by a row where the subject raises the
    /// module's own <c>E.Zero</c>, it is a false claim: a transition row fails,
    /// and an alias row, whose set its checks close, is <c>TRULIC3004</c>. The
    /// module's own <c>E.Zero</c> runs everywhere.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnclosedOwnerCells))]
    public void AQualifiedOwnerNoClauseCloses_IsJudgedInTheWritingModulesScope(string ownerName, string position)
    {
        var (_, head, reach) = Owners.Single(o => o.Name == ownerName);
        var (source, raised, row) = UnclosedModule(head, reach, position);
        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Library), TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Location.Line, d.Location.Column))
            .OrderBy(e => e.Line)
            .ToList();
        var rowAt = LocationOf(source, row, row.Length - head.Length);
        if (reach == "unbound")
        {
            var expected = new List<(string, int, int)>();
            if (raised is not null)
            {
                var at = LocationOf(source, raised, raised.Length - head.Length);
                expected.Add((DiagnosticCodes.UndefinedType, at.Line, at.Column));
            }
            if (position == "record check")
            {
                var function = LocationOf(source, "pure Make(", 0);
                expected.Add((DiagnosticCodes.DeadContractMember, function.Line, function.Column));
            }
            expected.Add((DiagnosticCodes.UndefinedType, rowAt.Line, rowAt.Column));
            Assert.Equal(expected, errors);
            return;
        }
        if (reach == "foreign" && position == "alias row")
        {
            Assert.Equal([(DiagnosticCodes.ClosedRejectionSetViolation, rowAt.Line, rowAt.Column)], errors);
            return;
        }

        Assert.Empty(errors);
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Lib.trulic"), Library);
        File.WriteAllText(Path.Combine(dir, "Use.trulic"), source);
        var run = VerifyRunner.Run(dir);
        Assert.Empty(run.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"{d.Code} {d.Message}"));
        var failed = run.Results.Where(r => r.State != VerificationState.Verified).ToList();
        if (reach == "foreign" && position == "transition row")
        {
            var failedRow = Assert.Single(failed);
            Assert.Equal(VerificationState.Failed, failedRow.State);
            Assert.Equal(rowAt.Line, failedRow.Line);
            return;
        }
        Assert.Empty(failed.Select(r => $"{r.State} {r.EntryName}: {r.Message}"));
        Assert.NotEmpty(run.Results);
    }

    /// <summary>The unclosed axis's totals: 18 unknown owners refused (at the
    /// head and the row, or at the row alone for a row position), 1 foreign
    /// alias row refused, 1 false-claim transition row, 16 that run.</summary>
    [Fact]
    public void TheUnclosedOwnerAxis_HasItsDeclaredTotals()
    {
        Assert.Equal(4 * 9, UnclosedOwnerCells().Count);
        var unknown = Owners.Count(o => o.Reach == "unbound") * UnclosedPositions.Length;
        var foreignRefused = Owners.Count(o => o.Reach == "foreign") * UnclosedPositions.Count(p => p == "alias row");
        var falseRows = Owners.Count(o => o.Reach == "foreign") * UnclosedPositions.Count(p => p == "transition row");
        var runs = UnclosedOwnerCells().Count - unknown - foreignRefused - falseRows;
        Assert.Equal((18, 1, 1, 16), (unknown, foreignRefused, falseRows, runs));
    }

    public abstract class PartBase : IDisposable
    {
        protected string Root { get; } =
            Path.Combine(Path.GetTempPath(), "trulic-head-family-" + Guid.NewGuid().ToString("N"));

        protected PartBase() => Directory.CreateDirectory(Root);

        public void Dispose()
        {
            GC.SuppressFinalize(this);
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { /* best-effort */ }
            catch (UnauthorizedAccessException) { /* best-effort */ }
        }
    }

    [GridPart]
    public sealed class AHead_HasTheOutcomeItsSubjectsChannelsGiveIt_Part0 : PartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(RejectionHeadFamilyGridTests.Cells(), 0);
        [Theory, MemberData(nameof(Cells))]
        public void AHead_HasTheOutcomeItsSubjectsChannelsGiveIt(string subjectName, string position, string form, string syntax) =>
            RejectionHeadFamilyGridTests.AHead_HasTheOutcomeItsSubjectsChannelsGiveIt(Root, subjectName, position, form, syntax);
    }

    [GridPart]
    public sealed class AHead_HasTheOutcomeItsSubjectsChannelsGiveIt_Part1 : PartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(RejectionHeadFamilyGridTests.Cells(), 1);
        [Theory, MemberData(nameof(Cells))]
        public void AHead_HasTheOutcomeItsSubjectsChannelsGiveIt(string subjectName, string position, string form, string syntax) =>
            RejectionHeadFamilyGridTests.AHead_HasTheOutcomeItsSubjectsChannelsGiveIt(Root, subjectName, position, form, syntax);
    }

    [GridPart]
    public sealed class AHead_HasTheOutcomeItsSubjectsChannelsGiveIt_Part2 : PartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(RejectionHeadFamilyGridTests.Cells(), 2);
        [Theory, MemberData(nameof(Cells))]
        public void AHead_HasTheOutcomeItsSubjectsChannelsGiveIt(string subjectName, string position, string form, string syntax) =>
            RejectionHeadFamilyGridTests.AHead_HasTheOutcomeItsSubjectsChannelsGiveIt(Root, subjectName, position, form, syntax);
    }

    [GridPart]
    public sealed class AHead_HasTheOutcomeItsSubjectsChannelsGiveIt_Part3 : PartBase
    {
        public static IEnumerable<object[]> Cells() => GridPartition.Of(RejectionHeadFamilyGridTests.Cells(), 3);
        [Theory, MemberData(nameof(Cells))]
        public void AHead_HasTheOutcomeItsSubjectsChannelsGiveIt(string subjectName, string position, string form, string syntax) =>
            RejectionHeadFamilyGridTests.AHead_HasTheOutcomeItsSubjectsChannelsGiveIt(Root, subjectName, position, form, syntax);
    }
}
