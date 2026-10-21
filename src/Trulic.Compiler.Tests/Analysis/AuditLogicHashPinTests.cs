using Trulic.Compiler.Analysis;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// Turnstile pin for #979: the Logic Hash reads formatting-only AST
/// properties, so a trailing comma changes it. The audit records the
/// consequences — proof-cache invalidation and the mutation ratchet firing on
/// an edit that changed no logic — and the remediation plan's Phase 7.6 is
/// scheduled on that premise. Nothing re-measured it, so a hasher or parser
/// change could have retired the finding and the premise together while every
/// other gate stayed green.
///
/// <para>Asserted as a DIFFERENCE rather than as the two hash values the audit
/// prints. The values are the measurement's result, and pinning them would
/// redden on any deliberate hashing change; the property the finding is about
/// is that two spellings of one program do not agree. Retire by asserting they
/// do.</para>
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
