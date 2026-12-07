using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// A trailing comma changes the Logic Hash (#979), which invalidates the proof
/// cache and can trigger the mutation ratchet after a formatting edit.
/// </summary>
public class AuditLogicHashPinTests
{
    private const string WithoutTrailingComma = """
        module Q7

        shape Pair {
          A: Integer
          B: Integer
        }

        pure Mk(a: Integer): Pair
          verify "mk" { (1) is { A: 1, B: 2 } }
        {
          return Pair { A: a, B: 2 };
        }
        """;

    private const string WithTrailingComma = """
        module Q7

        shape Pair {
          A: Integer
          B: Integer
        }

        pure Mk(a: Integer): Pair
          verify "mk" { (1) is { A: 1, B: 2 } }
        {
          return Pair { A: a, B: 2, };
        }
        """;

    [Fact]
    public void TrailingComma_ChangesTheLogicHash_ThoughTheProgramIsTheSame()
    {
        var without = LogicHasher.ComputeTargetHashes([TrulicParser.Parse(WithoutTrailingComma)]);
        var with = LogicHasher.ComputeTargetHashes([TrulicParser.Parse(WithTrailingComma)]);

        Assert.NotEqual(without["Q7.Mk"], with["Q7.Mk"]);
    }

    /// <summary>
    /// The paired direction, so a green run above cannot mean the hasher
    /// stopped distinguishing anything: re-parsing one spelling twice agrees.
    /// </summary>
    [Fact]
    public void TheSameSpelling_HashesTheSame_Twice()
    {
        var first = LogicHasher.ComputeTargetHashes([TrulicParser.Parse(WithoutTrailingComma)]);
        var second = LogicHasher.ComputeTargetHashes([TrulicParser.Parse(WithoutTrailingComma)]);

        Assert.Equal(first["Q7.Mk"], second["Q7.Mk"]);
    }
}
