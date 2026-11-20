using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using DiagnosticSeverity = Trulic.Compiler.Diagnostics.DiagnosticSeverity;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The silence corpus for #636's qualified-head refusal, at the altitude that
/// matters: legal programs must analyse with <b>zero</b> diagnostics AND emit
/// C# that Roslyn accepts.
/// <para>
/// The rule fires on every dotted expression in every program and is a
/// non-overridable band-2 error, so a false positive has no escape hatch — and
/// a new refusal gets no evidence from the in-tree corpus, which holds only
/// code written before it. These modules are that evidence, written
/// deliberately against the rule: one legal head from every source the resolver
/// consults, each spelled the way a real program spells it.
/// </para>
/// <para>
/// Analysis-clean alone would not do. A head admitted for the wrong reason
/// (say, a spelling accepted blanket rather than resolved) leaves the reference
/// unemittable, so the same modules are compiled through Roslyn — the pairing
/// that would have caught the defect this issue reports in the first place.
/// </para>
/// </summary>
public class QualifiedHeadSilenceE2ETests
{
    private const string EventLib = """
        module Probe.Lib.Ev

        union Tick {
          Beat
          Rest
        }
        """;

    private const string ContactLib = """
        module Probe.Contact

        shape Email {
          Address: String
        }
        """;

    /// <summary>
    /// The three import spellings — the <c>as</c> alias, the module path's last
    /// segment, and the FULL dotted path, which no symbol table registers and
    /// which is therefore the one head a table-only resolver refuses.
    /// </summary>
    private const string ImportSpellings = """
        module Consumer.Spellings

        import Probe.Lib.Ev as L

        pure ByAlias(n: Integer): Tick
          verify "alias" {
            (0) == Tick.Beat
          }
        {
          return L.Tick.Beat;
        }

        pure ByShortName(n: Integer): Tick
          verify "short name" {
            (0) == Tick.Rest
          }
        {
          return Ev.Tick.Rest;
        }

        pure ByFullPath(n: Integer): Tick
          verify "full path" {
            (0) == Tick.Beat
          }
        {
          return Probe.Lib.Ev.Tick.Beat;
        }
        """;

    /// <summary>
    /// One head name, two readings: <c>Contact</c> is a FIELD here and the last
    /// segment of <c>import Probe.Contact</c> at the same time. Both readings
    /// must stay silent — the segments never say which one a path meant.
    /// </summary>
    private const string FieldAndImportCollide = """
        module Probe.Collide

        import Probe.Contact

        error HolderError {
          Blank
        }

        shape Holder {
          Contact: String

          example Low {
            Contact: "a@b.c"
          }

          check Contact.Length > 0 rejects HolderError.Blank
        }

        pure AddressOf(e: Email): String
          verify "reads through the import spelling" {
            (Email { Address: "here" }) == "here"
          }
        {
          return e.Address;
        }
        """;

    /// <summary>
    /// Heads rooted on a binder, in each shape the binder can take, plus a
    /// four-segment field path (the deep-path case a segment-count heuristic
    /// gets wrong) and a head that names a declaration rather than a value.
    /// </summary>
    private const string BindersAndOwners = """
        module Probe.Binders

        shape Address {
          City: String
        }

        shape Person {
          Home: Address
          Name: String

          example Ann {
            Home: Address { City: "Oslo" }
            Name: "Ann"
          }
        }

        union Boxed {
          Full(Inner: Person)
          Empty
        }

        error DeepError {
          NoCity
        }

        shape Envelope {
          Sender: Person

          example Sealed {
            Sender: Person.Ann
          }

          check Sender.Home.City.Length > 0 rejects DeepError.NoCity
        }

        pure CityOfLet(p: Person): String
          verify "let-bound head" {
            (Person.Ann) == "Oslo"
          }
        {
          let local = p;
          return local.Home.City;
        }

        pure CitiesOf(ps: List<Person>): List<String>
          verify "lambda-parameter head" {
            ([Person.Ann]) == ["Oslo"]
          }
        {
          return ps.map(q => q.Home.City);
        }

        pure CityOfArm(b: Boxed): String
          verify "match-arm binding head" {
            (Boxed.Full(Person.Ann)) == "Oslo"
            (Boxed.Empty) == ""
          }
        {
          return match b {
            Full(held) => held.Home.City
            Empty => ""
          };
        }

        pure CityOfRow(b: Boxed, flag: Boolean): String
          verify "table-row binding head" {
            (Boxed.Full(Person.Ann), true) == "Oslo"
            (Boxed.Empty, false) == ""
          }
        {
          return table (b, flag) {
            (Full(held), true) => held.Home.City
            (_, _) => ""
          };
        }

        pure OwnerHeads(n: Integer): String
          verify "declaration-name heads" {
            (0) == "Oslo"
            (1) == "x"
          }
        {
          return match n {
            0 => Envelope.Sealed.Sender.Home.City
            _ => "x"
          };
        }
        """;

    /// <summary>
    /// A verify row's <c>is { … }</c> field path roots on a field of the
    /// SUBJECT'S RESULT — here a type this module imports — so it is a field
    /// path by grammar and never a module qualifier.
    /// </summary>
    private const string RowPatternFieldPath = """
        module Probe.RowPattern

        import Probe.Contact

        pure Wrap(text: String): Email
          verify "wraps" {
            ("here") is { Address: "here" }
          }
        {
          return Email { Address: text };
        }
        """;

    /// <summary>
    /// A visible alias whose chain runs through a HIDDEN hop.
    /// `import Probe.Chain.Lib { Public }` gives the consumer's table `Public`
    /// but not `Mid`, so a head collection that takes one hop off each visible
    /// alias never reaches the terminal `Status` — that name must come from
    /// the alias owner's walk, which continues in the declaring module's scope
    /// (#620). A case VALUE is spelled through the visible alias,
    /// `Public.Draft`: `Status` is not visible here, so `Status.Draft` names
    /// nothing (TRULIC2002, D67), as the `620-selective-alias-hidden-base`
    /// probe now spells it for the one-hop shape.
    /// </summary>
    private const string HiddenChainLib = """
        module Probe.Chain.Lib

        union Status {
          Draft
          Active(Level: Integer)
        }

        type Mid: Status

        type Public: Mid
        """;

    private const string HiddenChainConsumer = """
        module Consumer.Chain

        import Probe.Chain.Lib { Public }

        pure Bare(s: Public): Integer
          verify "terminal union head through a hidden chain" {
            (Public.Draft) == 0
            (Public.Active(3)) == 9
          }
        {
          return match s {
            Status.Draft => 0
            _ => 9
          };
        }
        """;

    /// <summary>
    /// A head named only inside a reachable alias base's TYPE
    /// ARGUMENT. `import A.GenLib { Mid }` over `type Mid: List&lt;Foo&gt;`
    /// leaves `Foo` out of the consumer's table, and the chain's head is the
    /// built-in `List`, so a head-only admission never sees `Foo` — yet the
    /// emitted `using` for the declaring module is namespace-wide, so `Foo.Low`
    /// lowers and compiles. This corpus is where that is proved rather than
    /// argued: it emits through Roslyn.
    /// </summary>
    private const string GenericArgLib = """
        module Probe.GenLib

        shape Foo {
          N: Integer

          example Low {
            N: 1
          }
        }

        type Mid: List<Foo>
        """;

    private const string GenericArgConsumer = """
        module Consumer.GenArg

        import Probe.GenLib { Mid }

        pure First(m: Mid): Integer
          verify "reads the element type's example" {
            ([Foo.Low]) == 1
          }
        {
          return Foo.Low.N;
        }
        """;

    private static IReadOnlyList<ModuleDecl> Corpus() =>
        [
            TrulicParser.Parse(EventLib),
            TrulicParser.Parse(ContactLib),
            TrulicParser.Parse(ImportSpellings),
            TrulicParser.Parse(FieldAndImportCollide),
            TrulicParser.Parse(BindersAndOwners),
            TrulicParser.Parse(RowPatternFieldPath),
            TrulicParser.Parse(HiddenChainLib),
            TrulicParser.Parse(HiddenChainConsumer),
            TrulicParser.Parse(GenericArgLib),
            TrulicParser.Parse(GenericArgConsumer),
        ];

    [Fact]
    public void LegalQualifiedHeads_ProduceNoDiagnostics()
    {
        var diagnostics = SemanticAnalyzer.Analyze(Corpus()).Diagnostics
            .Where(d => d.Code != DiagnosticCodes.FileNotFormatted)
            .ToList();

        Assert.True(diagnostics.Count == 0,
            "The qualified-head silence corpus must analyse clean, at every severity:\n"
            + string.Join(Environment.NewLine, diagnostics.Select(
                d => $"  {d.Code} ({d.Location.Line},{d.Location.Column}) {d.Severity}: {d.Message}")));
    }

    [Fact]
    public void LegalQualifiedHeads_EmitCompilableCSharp()
    {
        var modules = Corpus();
        var errors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.Empty(errors);

        var emitted = new List<(string HintName, string SourceText)>();
        foreach (var module in modules)
        {
            emitted.AddRange(CSharpEmitter.Emit(module, modules));
            emitted.AddRange(ManifestEmitter.Emit(module, modules));
        }
        Assert.NotEmpty(emitted);

        var compilation = CSharpCompilation.Create(
            "QualifiedHeadSilence_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            RoslynReferences.NrtStrictOptions);

        RoslynCompilationAssert.NoErrors(
            compilation, emitted,
            "A legal qualified head emitted C# the host compiler rejected");
    }

    /// <summary>
    /// The turnstile: the issue's repro is refused in Trulic vocabulary, so it
    /// never reaches the emitters at all. Asserted against the same pipeline the
    /// silence corpus runs through, so the two cannot drift apart.
    /// </summary>
    [Fact]
    public void UndefinedQualifiedHead_IsRefusedBeforeEmit()
    {
        var diagnostics = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Probe.Ta4

            union Marker {
              Other
              Same
            }

            error HolderError {
              Bad(Why: String)
            }

            shape Holder {
              Level: Integer

              example Low {
                Level: 1
              }

              check Nonsense.Marker.Level == 0 rejects HolderError.Bad("nonsense")
            }
            """)]).Diagnostics;

        var error = Assert.Single(diagnostics, d => d.Code == DiagnosticCodes.UndefinedSymbol);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("'Nonsense'", error.Message);
    }
}
