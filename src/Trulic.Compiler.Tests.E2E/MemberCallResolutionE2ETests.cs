namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The silence half of the qualified-call and argument-count rules (#1036
/// U1). Each program is analysis-clean, and its emitted C# compiles and runs
/// its verify rows, so a call these rules accept is a call the emitter
/// lowers. <c>MemberCallResolutionTests</c> holds the fire half.
/// </summary>
public sealed class MemberCallResolutionE2ETests
{
    private const string Lib = """
        module Test.Lib

        union Status {
          Draft
          Ready(N: Integer)
        }

        pure Other(s: String): Integer
          verify "one" {
            ("a") == 1
          }
        {
          return 1;
        }
        """;

    /// <summary>
    /// A declared function reached in each call form: bare, on a receiver, on
    /// a capitalized value, through the module's own path, and through each
    /// spelling of an import.
    /// </summary>
    [Fact]
    public void EveryCallFormOfADeclaredFunction_Compiles()
    {
        BuiltInHeadE2ETests.AssertEveryRowPasses(7, """
            module Test.App

            import Test.Lib as Foo

            shape Blob {
              A: Integer
            }

            pure Twice(b: Blob, x: Integer, y: Integer): Integer
              verify "adds" {
                (Blob { A: 1 }, 1, 2) == 3
              }
            {
              return x + y;
            }

            pure Bare(v: Blob): Integer
              verify "bare" {
                (Blob { A: 1 }) == 3
              }
            {
              return Twice(v, 1, 2);
            }

            pure OnAReceiver(v: Blob): Integer
              verify "on a receiver" {
                (Blob { A: 1 }) == 3
              }
            {
              return v.Twice(1, 2);
            }

            pure OnAValue(Blobby: Blob): Integer
              verify "on a capitalized value" {
                (Blob { A: 1 }) == 3
              }
            {
              return Blobby.Twice(1, 2);
            }

            pure OwnPath(v: Blob): Integer
              verify "through the module's own path" {
                (Blob { A: 1 }) == 3
              }
            {
              return Test.App.Twice(v, 1, 2);
            }

            pure Alias(s: String): Integer
              verify "through the import alias" {
                ("a") == 1
              }
            {
              return Foo.Other(s);
            }

            pure FullPath(s: String): Integer
              verify "through the import's full path" {
                ("a") == 1
              }
            {
              return Test.Lib.Other(s);
            }
            """, Lib);
    }

    /// <summary>
    /// A Color Color value keeps the static reading, for a local union, an
    /// imported union and a built-in constructor.
    /// </summary>
    [Fact]
    public void AColorColorValue_ConstructsThroughItsType()
    {
        BuiltInHeadE2ETests.AssertEveryRowPasses(3, """
            module Test.Color

            import Test.Lib

            union Local {
              Idle
              Busy(N: Integer)
            }

            pure MakeLocal(Local: Local): Local
              verify "local" {
                (Local.Idle) == Local.Busy(1)
              }
            {
              return Local.Busy(1);
            }

            pure MakeImported(Status: Status): Status
              verify "imported" {
                (Status.Draft) == Status.Ready(1)
              }
            {
              return Status.Ready(1);
            }

            pure Utc(Zone: Zone): String
              verify "built-in" {
                (Zone.Utc) == "UTC"
              }
            {
              return Zone.Of("UTC").text;
            }
            """, Lib);
    }

    /// <summary>
    /// A capability is passed by the emitter, so a contextual call written
    /// with only its declared parameters compiles.
    /// </summary>
    [Fact]
    public void AContextualCall_Compiles()
    {
        BuiltInHeadE2ETests.AssertEveryRowPasses(2, """
            module Test.Contextual

            contextual Sorted(values: List<String>): List<String>
              using [Collation]
              verify "sorted" { (["b", "a"], "sv-SE") == ["a", "b"] }
            {
              return values.sort(value => value, Collation);
            }

            contextual First(values: List<String>): List<String>
              using [Collation]
              verify "calls the sort" { (["b", "a"], "sv-SE") == ["a", "b"] }
            {
              return Sorted(values);
            }
            """);
    }
}
