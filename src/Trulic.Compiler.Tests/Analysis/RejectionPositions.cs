using System;
using System.Linq;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Every position that writes a rejection, so each rule over a written
/// rejection reads one population. Each position builds the rejection its
/// caller receives; a verify row, which builds nothing, is not one of them.
/// The module declares <c>error E { Neg(At: Integer)  Range(Lo: Integer, Hi: Integer)  Zero }</c>
/// and places the position's declaration after it.
/// </summary>
public static class RejectionPositions
{
    public static readonly string[] Names =
    [
        "function check", "reject statement", "alias check", "shape check",
        "arrow check", "otherwise", "fact check", "decorating check",
    ];

    public static TheoryData<string> All() => new(Names);

    /// <summary>The lines before the declaration in <see cref="Module"/>.</summary>
    private const int Preamble = 8;

    public static string Module(string position, string member) => $"""
        module Test.Rejection

        error E {"{"}
          Neg(At: Integer)
          Range(Lo: Integer, Hi: Integer)
          Zero
        {"}"}

        {Declaration(position, member)}
        """;

    /// <summary>Where <paramref name="member"/> is written, 1-based. The
    /// member must be written once in the declaration.</summary>
    public static (int Line, int Column) LocationOf(string position, string member)
    {
        var source = Declaration(position, member);
        var at = source.IndexOf(member, StringComparison.Ordinal);
        if (at < 0 || at != source.LastIndexOf(member, StringComparison.Ordinal))
            throw new ArgumentException($"'{member}' is not written once at the {position}.", nameof(member));
        return (source[..at].Count(c => c == '\n') + Preamble + 1, at - source.LastIndexOf('\n', at));
    }

    private static string Declaration(string position, string member) => position switch
    {
        "function check" => $$"""
            pure F(a: Integer): Integer
              rejects E
              check a >= 0 rejects {{member}}
            {
              return a

              verify "f" {
                (1) == 1
                (2) == 2
                (-1) rejects Neg
              }
            }
            """,
        "reject statement" => $$"""
            pure F(a: Integer): Integer
              rejects E
            {
              if (a < 0) {
                reject {{member}}
              }
              return a

              verify "f" {
                (1) == 1
                (2) == 2
                (-1) rejects Neg
              }
            }
            """,
        "alias check" => $$"""
            type Count: Integer
              check value >= 0 rejects {{member}}
            """,
        "shape check" => $$"""
            shape Item {
              Count: Integer
              check Count >= 0 rejects {{member}}
            }
            """,
        "arrow check" => $$"""
            union Status {
              Open
              Paid

              transitions {
                init Open
                Go(n: Integer): Open => Paid
                  check n > 0 rejects {{member}}
              }
            }
            """,
        "otherwise" => $$"""
            union Status {
              Open
              Paid

              transitions {
                init Open
                Go(n: Integer) {
                  Open => Paid when n > 0
                  otherwise rejects {{member}}
                }
              }
            }
            """,
        "fact check" => $$"""
            union Ev {
              Surge
              Restored
            }

            union Lamp {
              Off
              On

              transitions {
                init Off
                Ev {
                  Surge: _ => On
                    check false rejects {{member}}
                  Restored: _ => unchanged
                }
              }
            }
            """,
        "decorating check" => $$"""
            union Status {
              Open
              Paid

              transitions {
                init Open
                Go(n: Integer): Open => Paid
              }
            }

            shape Item {
              State: Status

              transitions on State {
                Go
                  check n > 0 rejects {{member}}
              }
            }
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(position)),
    };
}
