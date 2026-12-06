using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A <c>rejects</c> clause names its owner behind a module qualifier as a
/// check, a row and an arm do (language reference, "Qualified names", §4.2):
/// <c>rejects L.E.Low</c> is the member of the <c>E</c> that <c>L</c> binds,
/// and the same declaration as <c>rejects E.Low</c>.
/// <para>
/// The grid crosses the OWNER kind (a declared error, an alias's own
/// rejection, a record's own rejection) with the QUALIFIER spelling. The
/// qualifiers are read from <see cref="ImportBindings.QualifiersOf"/> for the
/// import the program writes, and the module's own name is a cell of its own,
/// so a qualifier the language adds is a cell this grid runs. The owner kinds
/// are hand-kept: nothing enumerates the domains a clause may name, so a
/// fourth kind is a cell no test runs. Each program holds every position that
/// reads the clause: a function that names the member, one that propagates it
/// under the bare spelling (the channels are one declaration), a handling arm,
/// a clause of two channels, and for a declared error the whole type.
/// </para>
/// </summary>
public class RejectsClauseQualifiedOwnerE2ETests
{
    private const string Import = "import P.Lib as L";

    private const string Library = """
        module P.Lib

        error E { Low }

        type Code: Integer
          check value > 0 rejects Small
          verify "code" {
            (1) == 1
            (0) rejects Small
          }

        shape Acct {
          N: Integer
          check N > 0 rejects Neg
        }

        pure MakeAcct(n: Integer): Integer
          rejects Acct.Neg
          verify "acct" {
            (1) == 1
            (0) rejects Acct.Neg
          }
        {
          let a = Acct { N: n };
          return a.N;
        }

        shape Other {
          N: Integer
        }

        union U { A }
        """;

    /// <summary>Each owner kind, with the member the cells name.</summary>
    private static readonly (string Owner, string Member)[] Owners = [("E", "Low"), ("Code", "Small"), ("Acct", "Neg")];

    /// <summary>The qualifiers <see cref="Import"/> binds, from the owner of
    /// that list.</summary>
    private static IReadOnlyList<string> ImportQualifiers() =>
        ImportBindings.QualifiersOf(TrulicParser.Parse($"module P.Q\n\n{Import}\n").Imports.Single());

    public static TheoryData<string, string, string> Cells()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (owner, member) in Owners)
            foreach (var qualifier in ImportQualifiers())
                data.Add(owner, member, qualifier + ".");
        return data;
    }

    [Fact]
    public void TheQualifierAxis_IsEveryQualifierTheImportBinds()
    {
        Assert.Equal(["L", "Lib", "P.Lib"], ImportQualifiers());
        Assert.Equal(Owners.Length * 3, Cells().Count);
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void AnImportedOwnerBehindAQualifier_IsCleanCompilesAndRuns(string owner, string member, string qualifier)
    {
        var rows = ListSlotElementGridTests.RunRows([Library, Program(owner, member, qualifier, local: false)], withActual: false, fullNames: true);

        Assert.Equal(ExpectedRows(owner, imported: true), rows);
    }

    /// <summary>The module's own name qualifies its own declarations, so a
    /// clause may write <c>P.An.E.Low</c> for a local <c>E</c>.</summary>
    [Theory]
    [InlineData("E", "Low")]
    [InlineData("Code", "Small")]
    [InlineData("Acct", "Neg")]
    public void ALocalOwnerBehindTheModulesOwnName_IsCleanCompilesAndRuns(string owner, string member)
    {
        var rows = ListSlotElementGridTests.RunRows([Program(owner, member, "P.An.", local: true)], withActual: false, fullNames: true);

        Assert.Equal(ExpectedRows(owner, imported: false), rows);
    }

    /// <summary>
    /// Each refusal names the owner as written. A qualifier reaches only the
    /// rejection owners its import brings in, so beside a local <c>E</c>
    /// <c>L.E.Low</c> is refused and never read as the local one. A name that
    /// starts with no module qualifier and no known type, <c>Z.E</c>, is TRULIC2001,
    /// as at a check's head (#1518).
    /// </summary>
    [Theory]
    [InlineData("import P.Lib as L { Other }", "", "L.E.Low", "TRULIC2001",
        "Function 'F' rejects 'L.E.Low', but 'L' does not bring 'E' into scope.", "A qualifier reaches only the names its import brings in.")]
    [InlineData("import P.Lib as L { Other }", "error E { Low }", "L.E.Low", "TRULIC2001",
        "Function 'F' rejects 'L.E.Low', but 'L' does not bring 'E' into scope.", "A qualifier reaches only the names its import brings in.")]
    [InlineData("import P.Lib as L { Other }", "", "L.Code.Small", "TRULIC2001",
        "Function 'F' rejects 'L.Code.Small', but 'L' does not bring 'Code' into scope.", "A qualifier reaches only the names its import brings in.")]
    [InlineData("import P.Lib as L { Other }", "", "L.E", "TRULIC2001",
        "Function 'F' rejects 'L.E', but 'L' does not bring 'E' into scope.", "A qualifier reaches only the names its import brings in.")]
    [InlineData(Import, "", "L.E.Nope", "TRULIC2171",
        "Function 'F' rejects 'L.E.Nope', but 'L.E' declares no rejection 'Nope'.", "'L.E' declares: Low.")]
    [InlineData(Import, "", "L.Other.Low", "TRULIC2171",
        "Function 'F' rejects 'L.Other.Low', but 'L.Other' is not an error type or a type with checks that name a rejection of their own.", null)]
    [InlineData(Import, "", "P.Lib.Other.Low", "TRULIC2171",
        "Function 'F' rejects 'P.Lib.Other.Low', but 'P.Lib.Other' is not an error type or a type with checks that name a rejection of their own.", null)]
    [InlineData(Import, "", "Other.Low", "TRULIC2171",
        "Function 'F' rejects 'Other.Low', but 'Other' is not an error type or a type with checks that name a rejection of their own.", null)]
    [InlineData(Import, "", "Integer.Low", "TRULIC2171",
        "Function 'F' rejects 'Integer.Low', but 'Integer' is not an error type or a type with checks that name a rejection of their own.", null)]
    [InlineData("import P.Lib as L { Other }", "", "E.Low", "TRULIC2171",
        "Function 'F' rejects 'E.Low', but 'E' is not an error type or a type with checks that name a rejection of their own.", null)]
    [InlineData(Import, "", "Z.E.Low", "TRULIC2001", "Function 'F' rejects 'Z.E.Low', but 'Z.E' is not a declared error type.", null)]
    [InlineData(Import, "", "Z.E", "TRULIC2001", "Function 'F' rejects 'Z.E', but 'Z' is not a declared error type.", null)]
    [InlineData(Import, "", "L.Code", "TRULIC2171",
        "Function 'F' rejects 'L.Code', which is a type with checks, not an error type. A rejects clause names each rejection of the type it can reject with.",
        "Write L.Code.Small.")]
    [InlineData(Import, "", "L.Ee", "TRULIC2171",
        "Function 'F' rejects 'L.Ee', but 'L' names module 'P.Lib', which declares no 'Ee'.", null)]
    [InlineData(Import, "", "L.Ee.Low", "TRULIC2171",
        "Function 'F' rejects 'L.Ee.Low', but 'L' names module 'P.Lib', which declares no 'Ee'.", null)]
    [InlineData(Import, "", "L.U", "TRULIC2004", "Function 'F' rejects type 'L.U' which is not an error declaration", null)]
    [InlineData(Import, "union V { A }", "P.An.V", "TRULIC2004", "Function 'F' rejects type 'P.An.V' which is not an error declaration", null)]
    [InlineData(Import, "", "L.Other", "TRULIC2004", "Function 'F' rejects type 'L.Other' which is not an error declaration", null)]
    [InlineData(Import, "shape Mine { N: Integer }", "P.An.Mine", "TRULIC2004", "Function 'F' rejects type 'P.An.Mine' which is not an error declaration", null)]
    public void AClauseOwnerTheQualifierDoesNotName_IsRefusedAtTheClause(
        string import, string local, string clause, string code, string message, string? help)
    {
        var app = $$"""
            module P.An

            {{import}}

            {{local}}

            pure F(n: Integer): Integer
              rejects {{clause}}
              verify "f" {
                (1) == 1
              }
            {
              return n;
            }
            """;

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Library), TrulicParser.Parse(app)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        var error = Assert.Single(errors);
        Assert.Equal((code, message, help), (error.Code, error.Message, error.Help));
        Assert.Equal((8, 11), (error.Location.Line, error.Location.Column));
    }

    /// <summary>A qualifier two imports write is still a qualifier, so an
    /// owner both import lists leave out keeps TRULIC2171 and is not an
    /// unknown owner (#1518).</summary>
    [Fact]
    public void AnOwnerBehindAQualifierTwoImportsWrite_KeepsTRULIC2171()
    {
        var right = """
            module Q.Lib

            error E { High }

            shape Mark { N: Integer }
            """;
        var app = """
            module P.An

            import P.Lib as L { Other }
            import Q.Lib as L { Mark }

            pure F(n: Integer): Integer
              rejects L.E.Low
              verify "f" {
                (1) == 1
              }
            {
              return n;
            }
            """;

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Library), TrulicParser.Parse(right), TrulicParser.Parse(app)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Message, d.Location.Line, d.Location.Column));

        Assert.Equal(
            [(DiagnosticCodes.UnknownRejectionChannel,
                "Function 'F' rejects 'L.E.Low', but 'L.E' is not an error type or a type with checks that name a rejection of their own.", 7, 11)],
            errors);
    }

    /// <summary>A check's head with an unknown qualifier is the same
    /// TRULIC2001, beside a clause and a row that name the visible owner
    /// (#1518).</summary>
    [Fact]
    public void ACheckWithAnUnknownQualifier_IsTRULIC2001_AtTheHead()
    {
        var app = """
            module P.An

            import P.Lib as L

            pure F(n: Integer): Integer
              rejects L.E
              check n > 0 rejects Z.E.Low
              verify "f" {
                (1) == 1
                (0) rejects L.E.Low
              }
            {
              return n;
            }
            """;

        var errors = SemanticAnalyzer.Analyze([TrulicParser.Parse(Library), TrulicParser.Parse(app)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => (d.Code, d.Message, d.Location.Line, d.Location.Column));

        Assert.Equal(
            [(DiagnosticCodes.UndefinedType, "Rejection 'Z.E.Low' in function 'F' names 'Z.E', which is not a declared error type.", 7, 23)],
            errors);
    }

    /// <summary>A member of a whole error the body never raises is dead
    /// (TRULIC3003) under the module's own name as under the bare one.</summary>
    [Theory]
    [InlineData("E2")]
    [InlineData("P.An.E2")]
    public void ADeadMemberOfAWholeError_IsReported_HoweverTheClauseSpellsTheError(string owner)
    {
        var app = $$"""
            module P.An

            error E2 { Low, High }

            pure F(n: Integer): Integer
              rejects {{owner}}
              check n > 0 rejects E2.Low
              verify "f" {
                (1) == 1
                (0) rejects E2.Low
              }
            {
              return n;
            }
            """;

        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse(app)]).Diagnostics
            .Where(d => d.Severity != DiagnosticSeverity.Info)
            .Select(d => (d.Code, d.Message, d.Location.Line, d.Location.Column))
            .ToList();

        Assert.Equal(
            [(DiagnosticCodes.DeadContractMember,
                $"Rejection variant 'High' is declared in '{owner}' but never used in function 'F'", 5, 1)],
            diagnostics);
    }

    private static string Program(string owner, string member, string qualifier, bool local)
    {
        var head = $"{qualifier}{owner}.{member}";
        var bare = $"{owner}.{member}";
        var declarations = !local ? Import : owner switch
        {
            "E" => "error E { Low }",
            "Code" => """
                type Code: Integer
                  check value > 0 rejects Small
                  verify "code" {
                    (1) == 1
                    (0) rejects Small
                  }
                """,
            _ => """
                shape Acct {
                  N: Integer
                  check N > 0 rejects Neg
                }

                pure MakeAcct(n: Integer): Integer
                  rejects Acct.Neg
                  verify "acct" {
                    (1) == 1
                    (0) rejects Acct.Neg
                  }
                {
                  let a = Acct { N: n };
                  return a.N;
                }
                """,
        };
        var whole = owner != "E" ? "" : $$"""

            pure K(n: Integer): Integer
              rejects {{qualifier}}E
              check n > 0 rejects {{head}}
              verify "k" {
                (1) == 1
                (0) rejects {{head}}
              }
            {
              return n;
            }

            pure J(n: Integer): Integer
              rejects E
              verify "j" {
                (1) == 1
                (0) rejects E.Low
              }
            {
              return K(n);
            }
            """;
        return $$"""
            module P.An

            {{declarations}}

            error Wide { Big }

            pure F(n: Integer): Integer
              rejects {{head}}
              check n > 0 rejects {{head}}
              verify "f" {
                (1) == 1
                (0) rejects {{head}}
              }
            {
              return n;
            }

            pure G(n: Integer): Integer
              rejects {{bare}}
              verify "g" {
                (1) == 1
                (0) rejects {{bare}}
              }
            {
              return F(n);
            }

            pure H(n: Integer): Integer
              verify "h" {
                (1) == 1
                (0) == -1
              }
            {
              return match F(n) {
                {{head}} => -1,
                v => v,
              };
            }

            pure M(n: Integer): Integer
              rejects {{head}} | Wide.Big
              check n > 0 rejects {{head}}
              check n < 100 rejects Wide.Big
              verify "m" {
                (1) == 1
                (0) rejects {{head}}
                (100) rejects Wide.Big
              }
              verify "wrong" {
                (0) rejects Wide.Big
              }
            {
              return n;
            }
            {{whole}}
            """;
    }

    /// <summary>Every row of the program, then of its library, in emitted
    /// order: each passes, and the row that names the other channel fails.</summary>
    private static List<string> ExpectedRows(string owner, bool imported)
    {
        string[] mine = ["F_f_Case1", "F_f_Case2", "G_g_Case1", "G_g_Case2", "H_h_Case1", "H_h_Case2",
            "M_m_Case1", "M_m_Case2", "M_m_Case3"];
        string[] whole = owner == "E" ? ["K_k_Case1", "K_k_Case2", "J_j_Case1", "J_j_Case2"] : [];
        string[] library = imported ? ["MakeAcct_acct_Case1", "MakeAcct_acct_Case2", "type_Code_code_Case1", "type_Code_code_Case2"]
            : owner == "Acct" ? ["MakeAcct_acct_Case1", "MakeAcct_acct_Case2"]
            : owner == "Code" ? ["type_Code_code_Case1", "type_Code_code_Case2"]
            : [];
        var before = !imported && owner == "Acct" ? library : [];
        var after = !imported && owner == "Acct" ? [] : library;
        return [.. before.Concat(mine).Select(row => $"{row}: Pass"), "M_wrong: Fail",
            .. whole.Concat(after).Select(row => $"{row}: Pass")];
    }
}
