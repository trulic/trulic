namespace Trulic.Compiler.Tests.E2E.ConstructMatrix;

/// <summary>
/// One cell of the construct matrix (#615): a small generated module (or
/// module set) placing a variant reference in a specific combination of
/// subject kind, spelling, hosting scope, position, and binding environment,
/// with the cell's <b>intent</b> classification.
/// </summary>
/// <param name="Id">Stable cell id, <c>family/axis/axis</c>.</param>
/// <param name="Sources">The module set; single-module cells have one entry.</param>
/// <param name="ExpectLegal">
/// The cell's intent: <c>true</c> — this is legal Trulic and must analyse
/// clean AND compile under Roslyn; <c>false</c> — this is invalid and must be
/// refused with a Trulic diagnostic (never a raw Roslyn error). Intent is
/// judged from the language reference, not from current behaviour — the
/// committed baseline records where behaviour disagrees.
/// </param>
/// <param name="RequiredCode">
/// For a rejected-intent cell whose refusing diagnostic exists, the code that
/// must be among the errors — "any semantic error" alone would let an
/// unrelated analyzer's diagnostic mask a regression in the construct-specific
/// check. Null on rejected-intent cells whose refusal is not implemented yet;
/// a null-code cell can NEVER match intent (an incidental analyzer error must
/// not satisfy the error-path oracle), so it stays baselined until the fix
/// lands AND its code is pinned here — retiring the baseline entry without
/// pinning the code is mechanically impossible.
/// </param>
internal sealed record MatrixCell(
    string Id,
    IReadOnlyList<(string Name, string Source)> Sources,
    bool ExpectLegal,
    string? RequiredCode = null,
    string? RequiredWarningCode = null)
{
    public MatrixCell(
        string id,
        string source,
        bool expectLegal,
        string? requiredCode = null,
        string? requiredWarningCode = null)
        : this(id, [(id.Replace('/', '-') + ".trulic", source)], expectLegal, requiredCode, requiredWarningCode) { }
}

/// <summary>
/// Deterministic enumeration of the matrix. Axes and their deliberate
/// exclusions are documented on each family method; every exclusion is named
/// with a reason (no-silent-caps). All functions carry a happy-path verify
/// row so the contract-obligation diagnostics (TRULIC3001/3005) never pollute
/// a cell's classification — the matrix isolates the variant-construct axes,
/// not the verification-obligation rules, which have their own suite
/// (ContractValidatorTests).
/// </summary>
internal static class MatrixCells
{
    public static IReadOnlyList<MatrixCell> All() =>
    [
        .. PatternSpellingBySubjectKind(),
        .. HostingScopes(),
        .. ValuePositions(),
        .. InvalidByIntent(),
        .. ExhaustivenessAndGuards(),
        .. SubjectTyping(),
        .. BindingEnvironments(),
        .. QualifiedNameHeads(),
        .. HostInstants(),
        .. CapabilityScopes(),
        .. BindersThatSpellACase(),
    ];

    // ---------------------------------------------------------------------
    // Family 15: A BINDER THAT SPELLS A CASE (#1364) — hosting scope × the
    // spelling at the top of an arm. A lowercase name that spells a case of
    // its position binds every value and is legal with TRULIC2190; the case
    // itself and a name that spells no case are clean. The positions below
    // the top and the owners of cases are crossed in BinderSpellsCaseTests.
    // ---------------------------------------------------------------------
    private static IEnumerable<MatrixCell> BindersThatSpellACase()
    {
        var spellings = new (string Spelling, string Function, string Lambda, string Fact, string? Warning)[]
        {
            ("spells-the-case", "draft => 1", "draft => x", "draft => Drafts + 1", "TRULIC2190"),
            ("the-case", "Draft => 1\n    Active(k) => k", "Draft => x\n    _ => 0", "Draft => Drafts + 1\n              Live => Drafts", null),
            ("another-name", "other => 1", "other => x", "other => Drafts", null),
        };
        foreach (var (spelling, function, lambda, fact, warning) in spellings)
        {
            yield return new MatrixCell($"binder-case/function-body/{spelling}", $$"""
                module Matrix.Cell

                union Status {
                  Draft
                  Active(Level: Integer)
                }

                pure F(s: Status): Integer
                  verify "smoke" {
                    (Status.Draft) == 1
                  }
                {
                  return match s {
                    {{function}}
                  };
                }
                """, expectLegal: true, requiredWarningCode: warning);

            yield return new MatrixCell($"binder-case/lambda-body/{spelling}", $$"""
                module Matrix.Cell

                union Status {
                  Draft
                  Active(Level: Integer)
                }

                pure F(s: Status, items: List<Integer>): List<Integer>
                  verify "maps" {
                    (Status.Draft, [1]) == [1]
                  }
                {
                  return items.map(x => match s {
                    {{lambda}}
                  });
                }
                """, expectLegal: true, requiredWarningCode: warning);

            yield return new MatrixCell($"binder-case/fact-with-value/{spelling}", $$"""
                module Matrix.Cell

                union DocState {
                  Draft
                  Live
                }

                union DocEvent {
                  Changed(S: DocState)
                }

                shape Tally {
                  Drafts: Integer

                  transitions {
                    init { Drafts: 0 }

                    DocEvent {
                      Changed evt: _ => with {
                        Drafts: match evt.S {
                          {{fact}}
                        }
                      }
                    }

                    verify "counts drafts" {
                      [ DocEvent.Changed { S: DocState.Draft } ] is { Drafts: 1 }
                    }
                  }
                }
                """, expectLegal: true, requiredWarningCode: warning);
        }
    }

    // ---------------------------------------------------------------------
    // Family 10: CAPABILITY SCOPE AT A CALL (#655 last paragraph, #657) — "a
    // call is filled from the CALLER's `using [...]` clause". One relation
    // axis crossed with the SPELLING axis, because the emitter resolves a call
    // target three ways — a bare name, a qualified name's last segment, and a
    // member access's member name — and a rule keyed on one of them would be
    // conditional on something no test could see.
    //
    // The relation axis carries both directions, and three of its five rows
    // are legal: a new non-overridable error gets no evidence from a corpus
    // written before it existed, so the silence half is written out rather
    // than assumed. The callee that declares NO capability is the row that
    // keeps the rule off `contextual` itself.
    //
    // The POSITION axis carries the third value the relation can be written
    // in: a pattern head, which is a binder and not a call. Both its cells are
    // legal, and the variant carries a payload — a payload-less one never
    // parses as a call, so a cell built from one could not fail.
    //
    // TransitionCapabilityThreadingTests crosses transition hosts, expression
    // positions, capability relations and spellings. ContextualCapabilityThreadingTests
    // pins the remaining scopes outside CallCapabilityAnalyzer.
    // ---------------------------------------------------------------------
    private static IEnumerable<MatrixCell> CapabilityScopes()
    {
        var relations = new[]
        {
            ("pure-caller", "using [Moment]", "pure Caller(s: String): String", false),
            ("pure-caller-callee-needs-nothing", "", "pure Caller(s: String): String", true),
            ("caller-covers", "using [Moment]", "contextual Caller(s: String): String using [Moment]", true),
            ("caller-covers-more", "using [Moment]",
                "contextual Caller(s: String): String using [Moment, CauseId]", true),
            ("caller-lacks-one", "using [Moment, CauseId]",
                "contextual Caller(s: String): String using [Moment]", false),
        };

        foreach (var (axis, calleeClause, caller, legal) in relations)
        {
            foreach (var (spelling, call) in new[] { ("bare", "Stamp(s)"), ("member-call", "s.Stamp()") })
            {
                yield return new MatrixCell(
                    $"capability-scope/{axis}/{spelling}",
                    $$"""
                    module Matrix.Cell

                    contextual Stamp(s: String): String {{calleeClause}}
                      verify "stamp" {
                        ("x") == "x"
                      }
                    {
                      return s;
                    }

                    {{caller}}
                      verify "caller" {
                        ("p") == "p"
                      }
                    {
                      return {{call}};
                    }
                    """,
                    expectLegal: legal,
                    requiredCode: legal ? null : "TRULIC2119");
            }
        }

        // The qualified spelling needs the callee in another module, so it is
        // two sources and crosses the relation axis at its two ends only.
        foreach (var (axis, caller, legal) in new[]
        {
            ("pure-caller", "pure Caller(s: String): String", false),
            ("caller-covers", "contextual Caller(s: String): String using [Moment]", true),
        })
        {
            yield return new MatrixCell(
                $"capability-scope/{axis}/qualified",
                [
                    ("capability-scope-lib.trulic", """
                        module Matrix.Lib

                        contextual Stamp(s: String): String using [Moment]
                          verify "stamp" {
                            ("x") == "x"
                          }
                        {
                          return s;
                        }
                        """),
                    ($"capability-scope-{axis}-qualified.trulic", $$"""
                        module Matrix.Cell

                        import Matrix.Lib

                        {{caller}}
                          verify "caller" {
                            ("p") == "p"
                          }
                        {
                          return Lib.Stamp(s);
                        }
                        """),
                ],
                ExpectLegal: legal,
                RequiredCode: legal ? null : "TRULIC2119");
        }

        foreach (var (position, body) in new[]
        {
            ("match-arm", """
                  return match s {
                    Ready(a) => a
                    Idle => 0
                  };
                """),
            ("table-row", """
                  return table (s, flag) {
                    (Ready(a), true) => a
                    (Ready(a), _) => a
                    (Idle, _) => 0
                  };
                """),
        })
        {
            yield return new MatrixCell($"capability-scope/pattern-head/{position}", $$"""
                module Matrix.Cell

                union Signal {
                  Ready(Amount: Integer)
                  Idle
                }

                contextual Ready(n: Integer): Boolean using [Moment]
                  verify "ready" {
                    (1) == true
                  }
                {
                  return n > 0;
                }

                pure Fold(s: Signal, flag: Boolean): Integer
                  verify "folds" {
                    (Signal.Ready(2), true) == 2
                    (Signal.Idle, false) == 0
                  }
                {
                {{body}}
                }
                """, expectLegal: true);
        }
    }

    // ---------------------------------------------------------------------
    // Family 9: HOST INSTANTS (#724) — "the offset comes from the value, never
    // from the machine". Two new non-overridable errors, each crossed on its
    // own axis, and each with its legal twin.
    //
    // TRULIC2105 axis — the TEXT a `LocalDateTime` literal carries: zoned (legal),
    // zone-missing, and outside the instant formats entirely. The POSITION axis
    // is crossed in `HostInstantEmitRuleTests.LiteralPositions` rather than
    // here, because the matrix classifies whole modules and the position axis
    // needs nine of them to say one thing.
    //
    // TRULIC2106 axis — the OTHER OPERAND of a `String +`: an instant, a
    // number, a value whose rendering is culture-INSENSITIVE (still refused —
    // the rule is over the mechanism, not over culture), and a `String`, which
    // is the one operand whose text the domain chose.
    //
    // Excluded, with reasons: an operand the binder cannot type declines by
    // design and is pinned by `AnUntypeableOperand_Declines`, which asserts
    // silence on a program the matrix would classify only as "clean" — the same
    // verdict a cell with no rule at all would earn, so it would say nothing
    // here.
    // ---------------------------------------------------------------------
    private static IEnumerable<MatrixCell> HostInstants()
    {
        foreach (var (axis, text, legal) in new[]
        {
            ("zoned", "2026-01-01T00:00:00Z", true),
            ("offset", "2026-01-01T02:00:00+02:00", true),
            ("zone-missing", "2026-01-01T00:00:00", false),
            ("date-only", "2026-01-01", false),
            ("not-an-instant", "01/01/2026 00:00:00 +02:00", false),
        })
        {
            yield return new MatrixCell($"instant-literal/{axis}/field-and-verify-row", $$"""
                module Matrix.Cell

                shape Event {
                  At: Instant

                  example Sample { At: "{{text}}" }
                }

                pure Stamp(): Instant
                  verify "stamps" {
                    () == "{{text}}"
                  }
                {
                  return "{{text}}";
                }
                """, expectLegal: legal, requiredCode: legal ? null : "TRULIC2105");
        }

        foreach (var (axis, field, operand, legal) in new[]
        {
            ("instant", "At: Instant", "s.At", false),
            ("date", "At: Date", "s.At", false),
            ("decimal", "At: Decimal", "s.At", false),
            ("integer", "At: Integer", "s.At", false),
            ("culture-insensitive", "At: Boolean", "s.At", false),
            ("string-field", "At: String", "s.At", true),
            ("string-literal", "At: String", "\"!\"", true),
            // The EXPLICIT replacement, crossed on the same axis as the
            // refusals: a rule that stopped firing once `.Text` existed would
            // be the worse outcome, so both live in one family.
            ("text-of-instant", "At: Instant", "s.At.Text", true),
            ("text-of-decimal", "At: Decimal", "s.At.Text", true),
            ("text-of-boolean", "At: Boolean", "s.At.Text", true),
        })
        {
            yield return new MatrixCell($"implicit-rendering/{axis}/function-body", $$"""
                module Matrix.Cell

                shape Stamped {
                  Label: String
                  {{field}}
                }

                pure Render(s: Stamped): String
                  verify "renders" {
                    (Stamped { Label: "x", At: {{MatrixSample(field)}} }) == "x"
                  }
                {
                  return s.Label + {{operand}};
                }
                """, expectLegal: legal, requiredCode: legal ? null : "TRULIC2106");
        }
    }

    /// <summary>A legal value for the declared field type, so the verify row
    /// the matrix requires does not itself decide the cell.</summary>
    private static string MatrixSample(string field) => field switch
    {
        "At: Instant" => "\"2026-01-01T00:00:00Z\"",
        "At: Date" => "\"2026-01-01\"",
        "At: Decimal" => "1.5",
        "At: Boolean" => "true",
        "At: String" => "\"y\"",
        _ => "1",
    };

    // ---------------------------------------------------------------------
    // Family 5b: MATCH SUBJECT KIND (#603) — the axis that decides whether the
    // totality rule can run at all. Each kind appears twice over the same
    // union: once with `Cancelled` left to a guard (invalid — TRULIC2097), once
    // fully covered (legal). Both directions are required: a widened
    // non-overridable diagnostic gets no evidence from a corpus written before
    // it existed, so the silence half is written out rather than assumed.
    // The guard reads a String, which the guard-cover proof cannot state, so
    // TRULIC2097 keeps the open cells (#605).
    //
    // Excluded, with reasons: an ALIAS-typed union subject is deliberately
    // declined (see `TransitionAnalyzer.ResolveSubjectDomain`) and already
    // pinned by `GuardedArm_AliasOfUnionSubject_IsSkipped_WhetherTotalOrNot`;
    // a match in a lambda body takes the same coverage rules (#610) and is
    // covered by `LambdaParameterSubject_IsTRULIC2097`. Neither adds a
    // lowering path this family would exercise.
    // ---------------------------------------------------------------------
    private static IEnumerable<MatrixCell> SubjectTyping()
    {
        const string preamble = """
            module Matrix.Cell

            union Status {
              Draft
              Active
              Cancelled
            }

            shape Holder {
              S: Status
            }

            pure StatusOf(n: Integer): Status
              verify "smoke" {
                (1) == Status.Active
                (0) == Status.Draft
              }
            {
              return if (n > 0) { Status.Active } else { Status.Draft };
            }
            """;

        const string nonTotalArms = """
                    Draft => 0
                    Active => 1
                    _ when p == "y" => 2
            """;

        const string totalArms = """
                    Draft => 0
                    Active => 1
                    Cancelled => 2
                    _ when p == "y" => 3
            """;

        var kinds = new (string Axis, string Params, string Prelude, string Subject, string Row1, string Row2)[]
        {
            ("parameter", "s: Status, p: String", "", "s",
                "Status.Draft, \"y\"", "Status.Active, \"y\""),
            ("shape-field", "h: Holder, p: String", "", "h.S",
                "Holder { S: Status.Draft }, \"y\"", "Holder { S: Status.Active }, \"y\""),
            ("call-result", "n: Integer, p: String", "", "StatusOf(n)",
                "0, \"y\"", "1, \"y\""),
            ("let-of-parameter", "s: Status, p: String", "let t = s;", "t",
                "Status.Draft, \"y\"", "Status.Active, \"y\""),
            ("let-of-call", "n: Integer, p: String", "let t = StatusOf(n);", "t",
                "0, \"y\"", "1, \"y\""),
        };

        foreach (var (axis, parameters, prelude, subject, row1, row2) in kinds)
        {
            yield return new MatrixCell($"subject-kind/{axis}/guard-only-closure", $$"""
                {{preamble}}

                pure F({{parameters}}): Integer
                  verify "smoke" {
                    ({{row1}}) == 0
                    ({{row2}}) == 1
                  }
                {
                  {{prelude}}
                  return match {{subject}} {
                {{nonTotalArms}}
                  };
                }
                """, expectLegal: false, requiredCode: "TRULIC2097");

            yield return new MatrixCell($"subject-kind/{axis}/fully-covered", $$"""
                {{preamble}}

                pure F({{parameters}}): Integer
                  verify "smoke" {
                    ({{row1}}) == 0
                    ({{row2}}) == 1
                  }
                {
                  {{prelude}}
                  return match {{subject}} {
                {{totalArms}}
                  };
                }
                """, expectLegal: true);
        }

        // A COMPUTED (comparison) subject has no union: its domain is the
        // Boolean pair, which only `true` + `false` — or an unguarded `_` —
        // closes.
        yield return new MatrixCell("subject-kind/comparison/guard-only-closure", """
            module Matrix.Cell

            pure F(x: Integer, p: Boolean): Integer
              verify "smoke" {
                (1, true) == 0
              }
            {
              return match (x > 0) {
                true => 0
                _ when p => 1
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2097");

        yield return new MatrixCell("subject-kind/comparison/fully-covered", """
            module Matrix.Cell

            pure F(x: Integer, p: Boolean): Integer
              verify "smoke" {
                (1, true) == 0
                (0, true) == 2
              }
            {
              return match (x > 0) {
                true => 0
                _ when p => 1
                _ => 2
              };
            }
            """, expectLegal: true);

        // A `let` over a DIVISION — the one arithmetic form `ExpressionTypes`
        // deliberately refuses to type — is the untypeable subject that still
        // makes a legal module. It must analyse clean and lower: declining to
        // type a subject may never break code the rule cannot judge.
        yield return new MatrixCell("subject-kind/untypeable-division/fully-covered", """
            module Matrix.Cell

            pure F(n: Integer, p: Boolean): Integer
              verify "smoke" {
                (2, true) == 0
                (4, true) == 1
              }
            {
              let m = n / 2;
              return match m {
                1 => 0
                _ when p => 1
                _ => 2
              };
            }
            """, expectLegal: true);
    }

    // ---------------------------------------------------------------------
    // Family 1: pattern spelling × subject kind, in a function body.
    //
    // Arms carry a trailing `_` catch-all so this family stays orthogonal to
    // the exhaustiveness family below — a cell here fails on lowering or
    // qualification, never on totality.
    //
    // Excluded, with reasons: comparison-predicate arms (`> 100 =>`) are
    // pinned by MatchWithComparisonPredicates_Compiles and siblings; String
    // and Decimal open-domain subjects behave as Integer does for the
    // literal/wildcard spellings and add no new lowering path.
    // ---------------------------------------------------------------------
    private static IEnumerable<MatrixCell> PatternSpellingBySubjectKind()
    {
        const string unionDecl = """
            union Status {
              Draft
              Active(Level: Integer)
            }
            """;

        var unionSpellings = new (string Spelling, string Arms, string Expected)[]
        {
            ("bare-nullary", "Draft => 0\n    _ => 1", "0"),
            ("qualified-nullary", "Status.Draft => 0\n    _ => 1", "0"),
            ("positional-payload", "Active(k) => k\n    _ => 0", "0"),
            ("named-record-payload", "Active { Level: k } => k\n    _ => 0", "0"),
            ("qualified-positional", "Status.Active(k) => k\n    _ => 0", "0"),
            ("wildcard-only", "_ => 9", "9"),
        };
        foreach (var (spelling, arms, expected) in unionSpellings)
        {
            yield return new MatrixCell($"pattern/union/{spelling}", $$"""
                module Matrix.Cell

                {{unionDecl}}

                pure F(s: Status): Integer
                  verify "smoke" {
                    (Status.Draft) == {{expected}}
                  }
                {
                  return match s {
                    {{arms}}
                  };
                }
                """, expectLegal: true);
        }

        // Error-typed subject (#613): declared variant, both spellings, plus
        // the payload form. All legal — an error union is a union.
        var errorSpellings = new (string Spelling, string Arms, string Expected)[]
        {
            ("bare-nullary", "Nope => 0\n    _ => 1", "0"),
            ("qualified-nullary", "Rej.Nope => 0\n    _ => 1", "0"),
            ("positional-payload", "Deep(k) => k\n    _ => 0", "0"),
        };
        foreach (var (spelling, arms, expected) in errorSpellings)
        {
            yield return new MatrixCell($"pattern/error-union/{spelling}", $$"""
                module Matrix.Cell

                error Rej {
                  Nope
                  Deep(Code: Integer)
                }

                pure F(e: Rej): Integer
                  verify "smoke" {
                    (Rej.Nope) == {{expected}}
                  }
                {
                  return match e {
                    {{arms}}
                  };
                }
                """, expectLegal: true);
        }

        // Alias-of-union subject (#620): the alias RENAMES the union, so every
        // pattern spelling legal over `Status` is legal over `StatusAlias`.
        // Each spelling fails differently when it breaks — bare CS0103 (no
        // union resolved, so the pattern stays unqualified), positional
        // CS8121 and qualified CS9135 (pattern qualified, subject not unwrapped
        // to the union the alias struct wraps) — so all three are cells.
        foreach (var (spelling, arms, expected) in unionSpellings)
        {
            yield return new MatrixCell($"pattern/alias-of-union/{spelling}", $$"""
                module Matrix.Cell

                {{unionDecl}}

                type StatusAlias: Status

                pure F(s: StatusAlias): Integer
                  verify "smoke" {
                    (Status.Draft) == {{expected}}
                  }
                {
                  return match s {
                    {{arms}}
                  };
                }
                """, expectLegal: true);
        }

        // Alias over an ERROR union: same rename, and the effective variant set
        // (extern faults) is the owner's, not the
        // declared list's.
        yield return new MatrixCell("pattern/alias-of-error-union/bare-nullary", """
            module Matrix.Cell

            error Rej {
              Nope
              Deep(Code: Integer)
            }

            type RejAlias: Rej

            pure F(e: RejAlias): Integer
              verify "smoke" {
                (Rej.Nope) == 0
              }
            {
              return match e {
                Nope => 0
                _ => 1
              };
            }
            """, expectLegal: true);

        // A CHAIN of aliases renames the union just as one hop does, and the
        // subject needs one `.Value` unwrap per hop.
        yield return new MatrixCell("pattern/alias-chain-of-union/bare-nullary", $$"""
            module Matrix.Cell

            {{unionDecl}}

            type StatusAlias: Status
            type StatusAlias2: StatusAlias

            pure F(s: StatusAlias2): Integer
              verify "smoke" {
                (Status.Draft) == 0
              }
            {
              return match s {
                Draft => 0
                _ => 1
              };
            }
            """, expectLegal: true);

        // An alias-typed column in a decision TABLE is the same question with a
        // different host: the column's `.Value` unwrap was already
        // unconditional, so only the qualification was missing (CS0103).
        yield return new MatrixCell("pattern/alias-of-union/table-column", $$"""
            module Matrix.Cell

            {{unionDecl}}

            type StatusAlias: Status

            pure F(s: StatusAlias): Integer
              verify "smoke" {
                (Status.Draft) == 0
                (Status.Active(3)) == 1
              }
            {
              return table (s) {
                (Draft) => 0
                (_) => 1
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("pattern/boolean/literal", """
            module Matrix.Cell

            pure F(n: Boolean): Integer
              verify "smoke" {
                (true) == 1
              }
            {
              return match n {
                true => 1
                _ => 2
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("pattern/alias-of-boolean/literal", """
            module Matrix.Cell

            type Flag: Boolean

            pure F(n: Flag): Integer
              verify "smoke" {
                (true) == 1
              }
            {
              return match n {
                true => 1
                _ => 2
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("pattern/integer/literal", """
            module Matrix.Cell

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 10
              }
            {
              return match n {
                1 => 10
                _ => 0
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("pattern/shape-field-union/bare-nullary", $$"""
            module Matrix.Cell

            {{unionDecl}}

            shape Doc {
              S: Status
            }

            pure F(d: Doc): Integer
              verify "smoke" {
                (Doc { S: Status.Draft }) == 0
              }
            {
              return match d.S {
                Draft => 0
                _ => 1
              };
            }
            """, expectLegal: true);

        // Match SUBJECT = a match-arm payload binding (#664): the inner match's
        // union comes from the OUTER arm's payload typing, not from any
        // declared name in scope. Bare and qualified inner spellings fail
        // differently when they break — bare CS0103 (patterns left unqualified),
        // qualified CS9135 (the factory value is not a constant pattern) — and
        // the positional inner payload adds the destructuring axis. The outer
        // binding is spelled positionally and as a named record, since each
        // reaches the payload typing through a different reader branch.
        var payloadSubjectCells = new (string Spelling, string Outer, string InnerArms)[]
        {
            ("bare-nullary", "Distinguished(channel)", "RowFailure => 1\n      _ => 2"),
            ("qualified-nullary", "Distinguished(channel)", "Channel.RowFailure => 1\n      _ => 2"),
            ("positional-payload", "Distinguished(channel)", "Defect(k) => k\n      _ => 0"),
            ("named-record-outer", "Distinguished { Via: channel }", "RowFailure => 1\n      _ => 2"),
        };
        foreach (var (spelling, outer, innerArms) in payloadSubjectCells)
        {
            var smoke = spelling == "positional-payload"
                ? "(Outcome.Distinguished { Via: Channel.Defect(3) }) == 3"
                : "(Outcome.Distinguished { Via: Channel.RowFailure }) == 1";
            yield return new MatrixCell($"pattern/arm-payload-subject/{spelling}", $$"""
                module Matrix.Cell

                union Channel {
                  RowFailure
                  Defect(Code: Integer)
                }

                union Outcome {
                  Distinguished(Via: Channel)
                  Missed
                }

                pure F(o: Outcome): Integer
                  verify "smoke" {
                    {{smoke}}
                  }
                {
                  return match o {
                    {{outer}} => match channel {
                      {{innerArms}}
                    }
                    _ => 0
                  };
                }
                """, expectLegal: true);
        }

        yield return new MatrixCell("pattern/imported-union/bare-nullary",
            [
                ("Statuses.trulic", """
                    module Matrix.Statuses

                    union Status {
                      Draft
                      Active(Level: Integer)
                    }
                    """),
                ("Consumer.trulic", """
                    module Matrix.Cell

                    import Matrix.Statuses { Status }

                    pure F(s: Status): Integer
                      verify "smoke" {
                        (Status.Draft) == 0
                      }
                    {
                      return match s {
                        Draft => 0
                        _ => 1
                      };
                    }
                    """),
            ], ExpectLegal: true);
    }

    // ---------------------------------------------------------------------
    // Family 2: hosting scope × spelling, over a union subject.
    //
    // Excluded, with reasons: a match inside a `verify` block body is not a
    // code root at all today (#600) — there is no defined classification to
    // pin until that lands. A lambda inside a transition arrow (#614) has
    // cells for both arrow roots, the `check` condition and the `with` value.
    // ---------------------------------------------------------------------
    private static IEnumerable<MatrixCell> HostingScopes()
    {
        // A read model's fact (#744), re-expressed from a projection
        // handler (D5): a match over the payload binding in a `with` value.
        const string factPreamble = """
            union DocState {
              Draft
              Live
            }

            union DocEvent {
              Changed(S: DocState)
            }
            """;

        var factSpellings = new (string Spelling, string Arms)[]
        {
            ("bare-nullary", "Draft => Drafts + 1\n              Live => Drafts"),
            ("qualified-nullary", "DocState.Draft => Drafts + 1\n              DocState.Live => Drafts"),
        };
        foreach (var (spelling, arms) in factSpellings)
        {
            yield return new MatrixCell($"scope/fact/{spelling}", $$"""
                module Matrix.Cell

                {{factPreamble}}

                shape Tally {
                  Drafts: Integer

                  transitions {
                    init { Drafts: 0 }

                    DocEvent {
                      Changed evt: _ => with {
                        Drafts: match evt.S {
                          {{arms}}
                        }
                      }
                    }

                    verify "counts drafts" {
                      [ DocEvent.Changed { S: DocState.Draft } ] is { Drafts: 1 }
                    }
                  }
                }
                """, expectLegal: true);
        }

        var lambdaSpellings = new (string Spelling, string Arms)[]
        {
            ("bare-nullary", "Draft => x\n    _ => 0"),
            ("positional-payload", "Active(k) => k + x\n    _ => x"),
        };
        foreach (var (spelling, arms) in lambdaSpellings)
        {
            yield return new MatrixCell($"scope/lambda-body/{spelling}", $$"""
                module Matrix.Cell

                union Status {
                  Draft
                  Active(Level: Integer)
                }

                pure F(s: Status, items: List<Integer>): List<Integer>
                  verify "maps" {
                    (Status.Draft, [1]) == [1]
                  }
                {
                  return items.map(x => match s {
                    {{arms}}
                  });
                }
                """, expectLegal: true);
        }

        var arrowRoots = new (string Root, string Arrow, string EmptyRow)[]
        {
            ("check",
                "check Items.filter(x => (match S {\n        ARMS\n      }) >= 0).Length > 0\n        rejects DocError.Bad(\"none\")",
                "Go(Doc.Empty) rejects DocError.Bad(\"none\")"),
            ("with",
                "with { N: Items.map(x => match S {\n        ARMS\n      }).Length }",
                "Go(Doc.Empty) is { N: 0 }"),
        };
        foreach (var (root, arrow, emptyRow) in arrowRoots)
            foreach (var (spelling, arms) in lambdaSpellings)
            {
                yield return new MatrixCell($"scope/transition-{root}-lambda-body/{spelling}", $$"""
                    module Matrix.Cell

                    union Status {
                      Draft
                      Active(Level: Integer)
                    }

                    union Stage {
                      Idle
                      Live
                    }

                    error DocError {
                      Bad(Reason: String)
                    }

                    shape Doc {
                      S: Status
                      Items: List<Integer>
                      N: Integer
                      Stage: Stage

                      example Ready {
                        S: Status.Draft
                        Items: [1]
                        N: 0
                        Stage: Stage.Idle
                      }

                      example Empty {
                        S: Status.Draft
                        Items: []
                        N: 0
                        Stage: Stage.Idle
                      }

                      transitions on Stage {
                        Go {
                          Idle => Live
                            {{arrow.Replace("ARMS", arms, StringComparison.Ordinal)}}
                        }

                        verify "go" {
                          Go(Doc.Ready) is { Stage: Stage.Live }
                          {{emptyRow}}
                        }
                      }
                    }
                    """, expectLegal: true);
            }

        yield return new MatrixCell("scope/shape-check-clause/bare-nullary", """
            module Matrix.Cell

            union Status {
              Draft
              Active(Level: Integer)
            }

            error DocError {
              Bad(Reason: String)
            }

            shape Doc {
              S: Status
              N: Integer
              check (match S {
                Draft => true
                _ => N > 0
              }) rejects DocError.Bad("bad")
            }
            """, expectLegal: true);

        yield return new MatrixCell("scope/refined-alias-check/literal", """
            module Matrix.Cell

            type Small: Integer
              check (match value {
                1 => true
                _ => value >= 0
              }) rejects InvalidSmall("must be non-negative")
            """, expectLegal: true);
    }

    // ---------------------------------------------------------------------
    // Family 3: a variant reference in VALUE position (#612's axis): return,
    // with-update, and construction field — crossed with where the variant
    // comes from (the declared union, a foreign union, an error union).
    //
    // Call arguments and variant payload fields joined with #612's fix
    // (TRULIC2099 owns value-position assignability), completing the
    // position axis. No exclusions remain in this family.
    // ---------------------------------------------------------------------
    private static IEnumerable<MatrixCell> ValuePositions()
    {
        const string preamble = """
            union Other {
              Draft
              Active
              Nix
            }

            union Status {
              Draft
              Active
            }

            error Rej {
              Nope
            }

            shape Doc {
              S: Status
            }
            """;

        static string Module(string body) => $$"""
            module Matrix.Cell

            {{preamble}}

            {{body}}
            """;

        yield return new MatrixCell("value/return/same-union", Module("""
            pure F(flag: Boolean): Status
              verify "smoke" {
                (true) is Status.Active
              }
            {
              return Status.Active;
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/return/foreign-union", Module("""
            pure F(flag: Boolean): Status
              verify "smoke" {
                (true) is Status.Active
              }
            {
              return Other.Active;
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        yield return new MatrixCell("value/return/error-as-union", Module("""
            pure F(flag: Boolean): Status
              verify "smoke" {
                (true) is Status.Active
              }
            {
              return Rej.Nope;
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        yield return new MatrixCell("value/with-update/same-union", Module("""
            pure F(d: Doc): Doc
              verify "smoke" {
                (Doc { S: Status.Draft }) is { S: Status.Active }
              }
            {
              return d with { S: Status.Active };
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/with-update/foreign-union", Module("""
            pure F(d: Doc): Doc
              verify "smoke" {
                (Doc { S: Status.Draft }) is { S: Status.Active }
              }
            {
              return d with { S: Other.Active };
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        yield return new MatrixCell("value/construct-field/same-union", Module("""
            pure F(flag: Boolean): Doc
              verify "smoke" {
                (true) is { S: Status.Active }
              }
            {
              return Doc { S: Status.Active };
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/construct-field/foreign-union", Module("""
            pure F(flag: Boolean): Doc
              verify "smoke" {
                (true) is { S: Status.Active }
              }
            {
              return Doc { S: Other.Active };
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        const string callTarget = """
            pure Weight(s: Status): Integer
              verify "weighs" {
                (Status.Draft) is 1
              }
            {
              return 1;
            }
            """;

        yield return new MatrixCell("value/call-argument/same-union", Module(callTarget + """

            pure F(flag: Boolean): Integer
              verify "smoke" {
                (true) is 1
              }
            {
              return Weight(Status.Draft);
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/call-argument/foreign-union", Module(callTarget + """

            pure F(flag: Boolean): Integer
              verify "smoke" {
                (true) is 1
              }
            {
              return Weight(Other.Nix);
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        const string wrapUnion = """
            union Wrap {
              Boxed(Inner: Status)
            }
            """;

        yield return new MatrixCell("value/payload-field/same-union", Module(wrapUnion + """

            pure F(flag: Boolean): Wrap
              verify "smoke" {
                (true) is Wrap.Boxed { Inner: Status.Draft }
              }
            {
              return Wrap.Boxed(Status.Draft);
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/payload-field/foreign-union", Module(wrapUnion + """

            pure F(flag: Boolean): Wrap
              verify "smoke" {
                (true) is Wrap.Boxed { Inner: Status.Draft }
              }
            {
              return Wrap.Boxed(Other.Nix);
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        // Implicit returns (the body's trailing expression statement),
        // annotated lets, example-block fields, and the fields of a block's `init` record.
        yield return new MatrixCell("value/implicit-return/same-union", Module("""
            pure F(flag: Boolean): Status
              verify "smoke" {
                (true) is Status.Draft
              }
            {
              Status.Draft;
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/implicit-return/foreign-union", Module("""
            pure F(flag: Boolean): Status
              verify "smoke" {
                (true) is Status.Draft
              }
            {
              Other.Draft;
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        yield return new MatrixCell("value/annotated-let/same-union", Module("""
            pure F(flag: Boolean): Status
              verify "smoke" {
                (true) is Status.Active
              }
            {
              let s: Status = Status.Active;
              return s;
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/annotated-let/foreign-union", Module("""
            pure F(flag: Boolean): Status
              verify "smoke" {
                (true) is Status.Active
              }
            {
              let s: Status = Other.Active;
              return s;
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        const string examplePreamble = """
            union Other {
              Draft
              Active
              Nix
            }

            union Status {
              Draft
              Active
            }
            """;

        yield return new MatrixCell("value/example-field/same-union", $$"""
            module Matrix.Cell

            {{examplePreamble}}

            shape Doc {
              S: Status

              example Start {
                S: Status.Draft
              }
            }
            """, expectLegal: true);

        yield return new MatrixCell("value/example-field/foreign-union", $$"""
            module Matrix.Cell

            {{examplePreamble}}

            shape Doc {
              S: Status

              example Start {
                S: Other.Draft
              }
            }
            """, expectLegal: false, requiredCode: "TRULIC2099");

        // A block's `init { … }` record (#744), re-expressed from a
        // projection's `init` (D5).
        const string initRecordPreamble = """
            union Ev {
              Reset
              Bump
            }

            union Other {
              Nix
            }
            """;

        static string InitRecordCell(string value) => $$"""
            module Matrix.Cell

            {{initRecordPreamble}}

            shape Counter {
              Latest: Ev

              transitions {
                init { Latest: {{value}} }

                Ev {
                  Bump: _ => unchanged
                  Reset: _ => unchanged
                }
              }
            }
            """;

        yield return new MatrixCell("value/init-record/same-union", InitRecordCell("Ev.Reset"), expectLegal: true);

        yield return new MatrixCell("value/init-record/foreign-union", InitRecordCell("Other.Nix"),
            expectLegal: false, requiredCode: "TRULIC2099");

        // #629: an alias-QUALIFIED variant value. Legal by intent — an alias
        // renames the union, so `SA.Draft` should denote `Status.Draft` — but
        // codegen emits it verbatim against a wrapper type with no static
        // variant members (CS0117), in BOTH directions. Deliberately NOT
        // TRULIC2099's business: the value denotes no variant at all, so
        // claiming an owning union would be a falsehood.
        yield return new MatrixCell("value/alias-qualified-value/same-union", Module("""
            type StatusAlias: Status

            pure F(flag: Boolean): Status
              verify "smoke" {
                (true) is Status.Draft
              }
            {
              return StatusAlias.Draft;
            }
            """), expectLegal: true);

        // A declared dependency type behind a SELECTIVE import, and a GENERIC
        // construction's instantiated field.
        yield return new MatrixCell("value/selective-import-parameter/same-union",
            [
                ("Lib.trulic", """
                    module Matrix.Lib

                    union Status {
                      Draft
                      Active
                    }

                    pure Take(s: Status): Integer
                      verify "takes" {
                        (Status.Draft) is 1
                      }
                    {
                      return 1;
                    }
                    """),
                ("Consumer.trulic", """
                    module Matrix.Cell

                    import Matrix.Lib { Take, Status }

                    pure F(flag: Boolean): Integer
                      verify "smoke" {
                        (true) is 1
                      }
                    {
                      return Take(Status.Draft);
                    }
                    """),
            ], ExpectLegal: true);

        yield return new MatrixCell("value/selective-import-parameter/foreign-union",
            [
                ("Lib.trulic", """
                    module Matrix.Lib

                    union Status {
                      Draft
                      Active
                    }

                    pure Take(s: Status): Integer
                      verify "takes" {
                        (Status.Draft) is 1
                      }
                    {
                      return 1;
                    }
                    """),
                ("Consumer.trulic", """
                    module Matrix.Cell

                    import Matrix.Lib { Take }

                    union Other {
                      Nix
                    }

                    pure F(flag: Boolean): Integer
                      verify "smoke" {
                        (true) is 1
                      }
                    {
                      return Take(Other.Nix);
                    }
                    """),
            ], ExpectLegal: false, RequiredCode: "TRULIC2099");

        const string genericPreamble = """
            union Other {
              Nix
            }

            union Status {
              Draft
              Active
            }

            shape Box<T> {
              Value: T
            }
            """;

        static string GenericCell(string value) => $$"""
            module Matrix.Cell

            {{genericPreamble}}

            pure F(flag: Boolean): Box<Status>
              verify "smoke" {
                (true) is { Value: Status.Draft }
              }
            {
              return Box<Status> { Value: {{value}} };
            }
            """;

        yield return new MatrixCell("value/generic-construct-field/same-union",
            GenericCell("Status.Draft"), expectLegal: true);

        yield return new MatrixCell("value/generic-construct-field/foreign-union",
            GenericCell("Other.Nix"), expectLegal: false, requiredCode: "TRULIC2099");

        // Indexed `with` paths, a CONSTRUCTED `with` base, and an ALIAS-typed
        // target.
        const string indexedPreamble = """
            union Other {
              Draft
              Active
              Nix
            }

            union Status {
              Draft
              Active
            }

            shape Box {
              Items: List<Status>
            }
            """;

        static string IndexedCell(string value) => $$"""
            module Matrix.Cell

            {{indexedPreamble}}

            pure F(b: Box): Box
              verify "smoke" {
                (Box { Items: [Status.Draft] }) is { Items: [{{value}}] }
              }
            {
              return b with { Items[0]: {{value}} };
            }
            """;

        yield return new MatrixCell("value/indexed-with-path/same-union",
            IndexedCell("Status.Active"), expectLegal: true);

        yield return new MatrixCell("value/indexed-with-path/foreign-union",
            IndexedCell("Other.Nix"), expectLegal: false, requiredCode: "TRULIC2099");

        yield return new MatrixCell("value/constructed-with-base/same-union", Module("""
            pure F(flag: Boolean): Doc
              verify "smoke" {
                (true) is { S: Status.Active }
              }
            {
              return Doc { S: Status.Draft } with { S: Status.Active };
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/constructed-with-base/foreign-union", Module("""
            pure F(flag: Boolean): Doc
              verify "smoke" {
                (true) is { S: Status.Active }
              }
            {
              return Doc { S: Status.Draft } with { S: Other.Active };
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        yield return new MatrixCell("value/alias-typed-target/same-union", Module("""
            type StatusAlias: Status

            pure F(flag: Boolean): StatusAlias
              verify "smoke" {
                (true) is Status.Active
              }
            {
              return Status.Active;
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/alias-typed-target/foreign-union", Module("""
            type StatusAlias: Status

            pure F(flag: Boolean): StatusAlias
              verify "smoke" {
                (true) is Status.Active
              }
            {
              return Other.Active;
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        // Typed CONTAINER elements — the
        // emitter coerces a literal into its declared element type, so an
        // element answers to that type, not to the container.
        yield return new MatrixCell("value/list-element/same-union", Module("""
            pure F(flag: Boolean): List<Status>
              verify "smoke" {
                (true) is [Status.Draft]
              }
            {
              return [Status.Draft];
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/list-element/foreign-union", Module("""
            pure F(flag: Boolean): List<Status>
              verify "smoke" {
                (true) is [Status.Draft]
              }
            {
              return [Other.Nix];
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        yield return new MatrixCell("value/option-element/same-union", Module("""
            pure F(flag: Boolean): Option<Status>
              verify "smoke" {
                (true) is Some(Status.Draft)
              }
            {
              return Some(Status.Draft);
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/option-element/foreign-union", Module("""
            pure F(flag: Boolean): Option<Status>
              verify "smoke" {
                (true) is Some(Status.Draft)
              }
            {
              return Some(Other.Nix);
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        // If-statement branch implicit returns, transition verify-row inputs,
        // rows of facts' events.
        yield return new MatrixCell("value/if-branch-return/same-union", Module("""
            pure F(flag: Boolean): Status
              verify "smoke" {
                (true) is Status.Active
                (false) is Status.Draft
              }
            {
              if (flag) {
                Status.Active;
              }
              return Status.Draft;
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/if-branch-return/foreign-union", Module("""
            pure F(flag: Boolean): Status
              verify "smoke" {
                (false) is Status.Draft
              }
            {
              if (flag) {
                Other.Nix;
              }
              return Status.Draft;
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        const string verifyTransitionPreamble = """
            union Ev {
              Reset
              Bump
            }

            union Other {
              Nix
            }

            union Lvl {
              Low
              High
            }
            """;

        static string TransitionVerifyCell(string arg) => $$"""
            module Matrix.Cell

            {{verifyTransitionPreamble}}

            shape Doc {
              State: Ev
              Level: Lvl

              example Start {
                State: Ev.Reset
                Level: Lvl.Low
              }

              transitions on State {
                Go(next: Lvl) {
                  Reset => Bump
                    with { Level: next }
                }

                verify "goes" {
                  Go(Doc.Start, {{arg}}) is { State: Ev.Bump }
                }
              }
            }
            """;

        yield return new MatrixCell("value/transition-verify-input/same-union",
            TransitionVerifyCell("Lvl.High"), expectLegal: true);

        yield return new MatrixCell("value/transition-verify-input/foreign-union",
            TransitionVerifyCell("Other.Nix"), expectLegal: false, requiredCode: "TRULIC2099");

        // A row of facts' event (#744), re-expressed from a projection
        // verify row's event (D5).
        const string factRowPreamble = """
            union Ev {
              Reset
              Bump
            }

            union Other {
              Nix
            }
            """;

        static string FactRowCell(string evt) => $$"""
            module Matrix.Cell

            {{factRowPreamble}}

            shape Counter {
              Latest: Ev

              transitions {
                init { Latest: Ev.Reset }

                Ev {
                  Bump: _ => unchanged
                  Reset: _ => unchanged
                }

                verify "folds" {
                  [ {{evt}} ] is { Latest: Ev.Reset }
                }
              }
            }
            """;

        yield return new MatrixCell("value/fact-row-event/same-union",
            FactRowCell("Ev.Bump"), expectLegal: true);

        yield return new MatrixCell("value/fact-row-event/foreign-union",
            FactRowCell("Other.Nix"), expectLegal: false, requiredCode: "TRULIC2099");

        // A transition arrow's own `with { Field: … }` update, and a verify
        // row's inputs (the subject application's arguments) — the two value
        // positions outside the code-root walk.
        const string transitionPreamble = """
            union Ev {
              Reset
              Bump
            }

            union Other {
              Draft
              Active
              Nix
            }

            union Status {
              Draft
              Active
            }
            """;

        yield return new MatrixCell("value/transition-update/same-union", $$"""
            module Matrix.Cell

            {{transitionPreamble}}

            shape Doc {
              State: Ev
              S: Status

              example Start {
                State: Ev.Reset
                S: Status.Draft
              }

              transitions on State {
                Go {
                  Reset => Bump
                    with { S: Status.Active }
                }

                verify "goes" {
                  Go(Doc.Start) is { State: Ev.Bump, S: Status.Active }
                }
              }
            }
            """, expectLegal: true);

        yield return new MatrixCell("value/transition-update/foreign-union", $$"""
            module Matrix.Cell

            {{transitionPreamble}}

            shape Doc {
              State: Ev
              S: Status

              example Start {
                State: Ev.Reset
                S: Status.Draft
              }

              transitions on State {
                Go {
                  Reset => Bump
                    with { S: Other.Active }
                }

                verify "goes" {
                  Go(Doc.Start) is { State: Ev.Bump }
                }
              }
            }
            """, expectLegal: false, requiredCode: "TRULIC2099");

        yield return new MatrixCell("value/verify-input/same-union", Module("""
            pure F(s: Status): Integer
              verify "smoke" {
                (Status.Draft) is 1
              }
            {
              return 1;
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/verify-input/foreign-union", Module("""
            pure F(s: Status): Integer
              verify "smoke" {
                (Other.Nix) is 1
              }
            {
              return 1;
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");

        // Ordering axis: the capability is named before the parameter, so the
        // parameter must be named too; positionals form a prefix.
        yield return new MatrixCell("value/verify-input-named-capability/same-union", Module("""
            contextual F(s: Status): Integer
              using [Moment]
              verify "smoke" {
                (Moment: "2026-01-20T12:00:00Z", s: Status.Draft) is 1
              }
            {
              return 1;
            }
            """), expectLegal: true);

        yield return new MatrixCell("value/verify-input-named-capability/foreign-union", Module("""
            contextual F(s: Status): Integer
              using [Moment]
              verify "smoke" {
                (Moment: "2026-01-20T12:00:00Z", s: Other.Nix) is 1
              }
            {
              return 1;
            }
            """), expectLegal: false, requiredCode: "TRULIC2099");
    }

    // ---------------------------------------------------------------------
    // Family 4: invalid by intent in PATTERN position — the tool must refuse
    // these in Trulic vocabulary, never leak a Roslyn error.
    // ---------------------------------------------------------------------
    private static IEnumerable<MatrixCell> InvalidByIntent()
    {
        static string Module(string arms) => $$"""
            module Matrix.Cell

            union Status {
              Draft
              Active(Level: Integer)
            }

            pure F(s: Status): Integer
              verify "smoke" {
                (Status.Draft) == 0
              }
            {
              return match s {
                {{arms}}
              };
            }
            """;

        // #592 — the pattern names a variant NO union declares. Every spelling
        // leaked a different raw Roslyn error (bare CS0103, positional
        // CS0246 + CS0103, union-qualified CS0117); all are TRULIC2100.
        yield return new MatrixCell("invalid-pattern/unknown-variant/bare",
            Module("Bogus => 1\n    _ => 0"), expectLegal: false, requiredCode: "TRULIC2100");

        yield return new MatrixCell("invalid-pattern/unknown-variant/positional",
            Module("Bogus(x) => x\n    _ => 0"), expectLegal: false, requiredCode: "TRULIC2100");

        yield return new MatrixCell("invalid-pattern/unknown-variant/named-record",
            Module("Bogus { Level: k } => k\n    _ => 0"), expectLegal: false, requiredCode: "TRULIC2100");

        // Qualified with the SUBJECT's own union: the claim is read off the
        // qualifier, so it holds without consulting any other declaration.
        yield return new MatrixCell("invalid-pattern/unknown-variant/qualified-own-union",
            Module("Status.Bogus => 1\n    _ => 0"), expectLegal: false, requiredCode: "TRULIC2100");

        // Qualified with a DIFFERENT visible union that also does not declare
        // it — unknown, not foreign: TRULIC2098's claim ("is a variant of X")
        // would be false.
        yield return new MatrixCell("invalid-pattern/unknown-variant/qualified-other-union", """
            module Matrix.Cell

            union Other {
              Nix
            }

            union Status {
              Draft
              Active(Level: Integer)
            }

            pure F(s: Status): Integer
              verify "smoke" {
                (Status.Draft) == 0
              }
            {
              return match s {
                Other.Bogus => 1
                _ => 0
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2100");

        // Same refusal in a decision TABLE row — one walk, both hosts.
        yield return new MatrixCell("invalid-pattern/unknown-variant/table-row", """
            module Matrix.Cell

            union Status {
              Draft
              Active(Level: Integer)
            }

            pure F(s: Status): Integer
              verify "smoke" {
                (Status.Draft) == 0
                (Status.Active(2)) == 0
              }
            {
              return table (s) {
                (Bogus) => 1
                (_) => 0
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2100");

        // An ALIAS-typed subject resolves to the union it renames (#620), so
        // both pattern refusals now reach it — they declined while the
        // construct did not lower at all.
        yield return new MatrixCell("invalid-pattern/unknown-variant/alias-subject", """
            module Matrix.Cell

            union Status {
              Draft
              Active(Level: Integer)
            }

            type StatusAlias: Status

            pure F(s: StatusAlias): Integer
              verify "smoke" {
                (Status.Draft) == 0
              }
            {
              return match s {
                Bogus => 1
                _ => 0
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2100");

        yield return new MatrixCell("invalid-pattern/foreign-variant/alias-subject", """
            module Matrix.Cell

            union Other {
              Nix
            }

            union Status {
              Draft
              Active(Level: Integer)
            }

            type StatusAlias: Status

            pure F(s: StatusAlias): Integer
              verify "smoke" {
                (Status.Draft) == 0
              }
            {
              return match s {
                Nix => 1
                _ => 0
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2098");

        yield return new MatrixCell("invalid-pattern/foreign-variant/bare", $$"""
            module Matrix.Cell

            union Other {
              Nix
            }

            union Status {
              Draft
              Active(Level: Integer)
            }

            pure F(s: Status): Integer
              verify "smoke" {
                (Status.Draft) == 0
              }
            {
              return match s {
                Nix => 1
                _ => 0
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2098");

        yield return new MatrixCell("invalid-pattern/wrong-arity/positional",
            Module("Active(a, b) => a\n    _ => 0"), expectLegal: false, requiredCode: "TRULIC2096");
    }

    // ---------------------------------------------------------------------
    // Family 5: exhaustiveness and guards — the axis #602/#598/#599 live on.
    // ---------------------------------------------------------------------
    private static IEnumerable<MatrixCell> ExhaustivenessAndGuards()
    {
        // An ALIAS-typed union subject answers to the same totality rule as the
        // union it renames (#620 made these lower, so a guarded-and-open match
        // now compiles and throws instead of failing to build). Three cells:
        // open must be refused, and each of the two closers must silence it.
        // An open cell's guard reads a String, which the guard-cover proof
        // cannot state, so TRULIC2097 keeps it (#605).
        const string aliasedUnion = """
            union Status {
              Draft
              Active(Level: Integer)
            }

            type StatusAlias: Status
            """;

        yield return new MatrixCell("exhaustive/alias-of-union/guarded-open", $$"""
            module Matrix.Cell

            {{aliasedUnion}}

            pure F(s: StatusAlias, n: String): Integer
              verify "smoke" {
                (Status.Draft, "y") == 0
              }
            {
              return match s {
                Draft when n == "y" => 0
                Active(k) => k
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2097");

        yield return new MatrixCell("exhaustive/alias-of-union/guarded-plus-full-cover", $$"""
            module Matrix.Cell

            {{aliasedUnion}}

            pure F(s: StatusAlias, n: Integer): Integer
              verify "smoke" {
                (Status.Draft, 1) == 9
                (Status.Active(3), 1) == 3
              }
            {
              return match s {
                Draft when n > 0 => 9
                Draft => 0
                Active(k) => k
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/alias-of-union/guarded-plus-wildcard", $$"""
            module Matrix.Cell

            {{aliasedUnion}}

            pure F(s: StatusAlias, n: Integer): Integer
              verify "smoke" {
                (Status.Draft, 1) == 9
                (Status.Active(3), 1) == 0
              }
            {
              return match s {
                Draft when n > 0 => 9
                _ => 0
              };
            }
            """, expectLegal: true);

        // The same axis over an alias of an ERROR union, whose effective
        // variants are the owner's rather than the declared list's.
        yield return new MatrixCell("exhaustive/alias-of-error-union/guarded-open", """
            module Matrix.Cell

            error Rej {
              Nope
              Deep(Code: Integer)
            }

            type RejAlias: Rej

            pure F(e: RejAlias, n: String): Integer
              verify "smoke" {
                (Rej.Nope, "y") == 0
              }
            {
              return match e {
                Nope when n == "y" => 0
                Deep(c) => c
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2097");

        yield return new MatrixCell("exhaustive/boolean-pair/no-wildcard", """
            module Matrix.Cell

            pure F(n: Boolean): Integer
              verify "smoke" {
                (true) == 1
                (false) == 2
              }
            {
              return match n {
                true => 1
                false => 2
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/boolean-pair/guarded-extra", """
            module Matrix.Cell

            pure F(n: Boolean, p: Boolean): Integer
              verify "smoke" {
                (true, false) == 1
                (false, false) == 2
              }
            {
              return match n {
                true => 1
                false => 2
                _ when p => 3
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/union-total/bare", """
            module Matrix.Cell

            union Status {
              Draft
              Active(Level: Integer)
            }

            pure F(s: Status): Integer
              verify "smoke" {
                (Status.Draft) == 0
              }
            {
              return match s {
                Draft => 0
                Active(k) => k
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/guarded-only-closure/union", """
            module Matrix.Cell

            union Status {
              Draft
              Active(Level: Integer)
            }

            pure F(s: Status, p: String): Integer
              verify "smoke" {
                (Status.Draft, "y") == 0
              }
            {
              return match s {
                Draft => 0
                _ when p == "y" => 1
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2097");

        // The Boolean closer's SUBJECT axis (#602): the emitted switch is
        // exhausted only when the subject is positively typed as Boolean, so
        // every spelling of "a Boolean subject" is its own cell. Each one is a
        // legal, total program whose emitted C# must compile.
        yield return new MatrixCell("exhaustive/boolean-pair/alias-subject", """
            module Matrix.Cell

            type Flag: Boolean

            pure F(n: Flag): Integer
              verify "smoke" {
                (true) == 1
                (false) == 2
              }
            {
              return match n {
                true => 1
                false => 2
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/boolean-pair/field-subject", """
            module Matrix.Cell

            shape Doc {
              Flag: Boolean
            }

            pure F(d: Doc): Integer
              verify "smoke" {
                (Doc { Flag: true }) == 1
                (Doc { Flag: false }) == 2
              }
            {
              return match d.Flag {
                true => 1
                false => 2
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/boolean-pair/computed-subject", """
            module Matrix.Cell

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 1
                (0) == 2
              }
            {
              return match (n > 0) {
                true => 1
                false => 2
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/boolean-pair/call-subject", """
            module Matrix.Cell

            pure Positive(n: Integer): Boolean
              verify "smoke" {
                (1) == true
                (0) == false
              }
            {
              return n > 0;
            }

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 1
                (0) == 2
              }
            {
              return match Positive(n) {
                true => 1
                false => 2
              };
            }
            """, expectLegal: true);

        // The SPELLING sub-axis of the call subject. The
        // cell above and these three are the same program; only the surface
        // syntax of the call differs. A UFCS call parses as a CallExpr whose
        // target is a MemberAccessExpr, so any resolver reading the subject
        // BEFORE the rewrite lowers it types the direct spelling and declines
        // the UFCS one — and declining silently re-synthesizes the wildcard
        // arm, which is #602 itself.
        yield return new MatrixCell("exhaustive/boolean-pair/ufcs-call-subject", """
            module Matrix.Cell

            pure Positive(n: Integer): Boolean
              verify "smoke" {
                (1) == true
                (0) == false
              }
            {
              return n > 0;
            }

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 1
                (0) == 2
              }
            {
              return match n.Positive() {
                true => 1
                false => 2
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/boolean-pair/ufcs-alias-call-subject", """
            module Matrix.Cell

            type Flag: Boolean

            pure Positive(n: Integer): Flag
              verify "smoke" {
                (1) == true
                (0) == false
              }
            {
              return n > 0;
            }

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 1
                (0) == 2
              }
            {
              return match n.Positive() {
                true => 1
                false => 2
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/boolean-pair/ufcs-call-let-subject", """
            module Matrix.Cell

            pure Positive(n: Integer): Boolean
              verify "smoke" {
                (1) == true
                (0) == false
              }
            {
              return n > 0;
            }

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 1
                (0) == 2
              }
            {
              let b = n.Positive();
              return match b {
                true => 1
                false => 2
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/boolean-pair/let-subject", """
            module Matrix.Cell

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 1
                (0) == 2
              }
            {
              let positive = n > 0;
              return match positive {
                true => 1
                false => 2
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/boolean-pair/statement-shaped", """
            module Matrix.Cell

            pure F(n: Boolean): Integer
              verify "smoke" {
                (true) == 1
                (false) == 2
              }
            {
              match n {
                true => { return 1; }
                false => { return 2; }
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/boolean-pair/statement-guarded-extra", """
            module Matrix.Cell

            pure F(n: Boolean, p: Boolean): Integer
              verify "smoke" {
                (true, false) == 1
                (false, false) == 2
              }
            {
              match n {
                true => { return 1; }
                false => { return 2; }
                _ when p => { return 3; }
              };
            }
            """, expectLegal: true);

        // The silence corpus for the closer: shapes it must NOT treat as
        // closed, so the synthesised fallback stays and the program still
        // compiles. A single literal leaves half the domain open; a GUARDED
        // literal may fail to fire, so it can never count towards the cover —
        // which is exactly what TRULIC2097 says about the second cell.
        yield return new MatrixCell("exhaustive/boolean-single/true-only", """
            module Matrix.Cell

            pure F(n: Boolean): Integer
              verify "smoke" {
                (true) == 1
              }
            {
              return match n {
                true => 1
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/boolean-guarded-literal/no-closure", """
            module Matrix.Cell

            pure F(n: Boolean, p: Boolean): Integer
              verify "smoke" {
                (true, true) == 1
                (false, true) == 2
              }
            {
              return match n {
                true when p => 1
                false => 2
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2097");

        // The alias-visibility axis. The Boolean test and the `.Value` unwrap
        // read one alias index; an index keyed project-wide by the SIMPLE name
        // lets an unimported module's same-named alias decide both — and they
        // disagree.
        yield return new MatrixCell("exhaustive/boolean-pair/cross-module-alias",
            [
                ("Types.trulic", """
                    module Matrix.Types

                    type Flag: Boolean
                    """),
                ("Cell.trulic", """
                    module Matrix.Cell

                    import Matrix.Types { Flag }

                    pure F(n: Flag): Integer
                      verify "smoke" {
                        (true) == 1
                        (false) == 2
                      }
                    {
                      return match n {
                        true => 1
                        false => 2
                      };
                    }
                    """),
            ], ExpectLegal: true);

        yield return new MatrixCell("exhaustive/boolean-pair/alias-name-collision",
            [
                // Sorts BEFORE the imported one, and is not imported at all.
                ("AOther.trulic", """
                    module Matrix.AOther

                    type Flag: Integer
                    """),
                ("Types.trulic", """
                    module Matrix.Types

                    type Flag: Boolean
                    """),
                ("Cell.trulic", """
                    module Matrix.Cell

                    import Matrix.Types { Flag }

                    pure F(n: Flag): Integer
                      verify "smoke" {
                        (true) == 1
                        (false) == 2
                      }
                    {
                      return match n {
                        true => 1
                        false => 2
                      };
                    }
                    """),
            ], ExpectLegal: true);

        // The silence twin for VISIBILITY: an identically-named alias in a
        // module the consumer does not import must not reach its scope at all.
        //
        // This cell does NOT exercise poison-on-conflict, and saying so
        // matters. Both declarations are never in one scope here,
        // so the same-base comparison is never reached; a program where they
        // ARE both visible is refused before codegen (TRULIC2003 / TRULIC2082),
        // which is why that comparison is pinned at the unit level instead, by
        // `BooleanMatchExhaustionTests.VisibleAliasIndex_ComparesBasesStructurally`.
        yield return new MatrixCell("exhaustive/boolean-pair/alias-duplicate-same-base",
            [
                ("AOther.trulic", """
                    module Matrix.AOther

                    type Flag: Boolean
                    """),
                ("Types.trulic", """
                    module Matrix.Types

                    type Flag: Boolean
                    """),
                ("Cell.trulic", """
                    module Matrix.Cell

                    import Matrix.Types { Flag }

                    pure F(n: Flag): Integer
                      verify "smoke" {
                        (true) == 1
                        (false) == 2
                      }
                    {
                      return match n {
                        true => 1
                        false => 2
                      };
                    }
                    """),
            ], ExpectLegal: true);

        // No Boolean anywhere: the same index drives the unwrap DEPTH, so a
        // collision emitted `a.Value.Value` over a one-link alias.
        yield return new MatrixCell("exhaustive/alias-collision/unwrap-depth",
            [
                ("ALib.trulic", """
                    module Matrix.ALib

                    type Cents: Integer
                    type Amount: Cents
                    """),
                ("Lib.trulic", """
                    module Matrix.Lib

                    type Amount: Decimal
                    """),
                ("Cell.trulic", """
                    module Matrix.Cell

                    import Matrix.Lib { Amount }

                    pure F(a: Amount): Integer
                      verify "smoke" {
                        (100.0) == 1
                        (10.0) == 0
                      }
                    {
                      return match a {
                        >= 100.0 => 1
                        _ => 0
                      };
                    }
                    """),
            ], ExpectLegal: true);

        // The alias-CHAIN axis. Visibility decides which
        // names the consumer may spell; it must not decide how a visible alias
        // unfolds. All four carry a residual CS1503 from #645 (a value never
        // converts into a two-hop chain, which is what makes these cells
        // two-hop at all) — the assertion that bites is the exact fingerprint:
        // a regression re-adds CS9135 (unwrapped too few times) or CS8510 (the
        // chain read as non-Boolean).
        foreach (var (id, consumerPreamble) in new[]
        {
            // The chain's intermediate is filtered out of the import.
            ("alias-chain/selective-import", "import Matrix.Lib { Flag }\n"),
            // ... and the consumer separately declares that same name.
            ("alias-chain/intermediate-collision",
                "import Matrix.Lib { Flag }\n\ntype Bit: Integer\n"),
            // The silence twins: the whole module is imported, so nothing is
            // filtered — these must never gain a chain-related code.
            ("alias-chain/unfiltered-import", "import Matrix.Lib\n"),
        })
        {
            yield return new MatrixCell(id,
                [
                    ("Lib.trulic", """
                        module Matrix.Lib

                        type Bit: Boolean
                        type Flag: Bit
                        """),
                    ("Cell.trulic", $$"""
                        module Matrix.Cell

                        {{consumerPreamble}}
                        shape Doc {
                          F: Flag
                        }

                        pure F(d: Doc): Integer
                          verify "smoke" {
                            (Doc { F: true }) == 1
                            (Doc { F: false }) == 2
                          }
                        {
                          return match d.F {
                            true => 1
                            false => 2
                          };
                        }
                        """),
                ], ExpectLegal: true);
        }

        // The same chain with no imports at all — the control proving the
        // residual CS1503 is independent of visibility.
        yield return new MatrixCell("alias-chain/local", """
            module Matrix.Cell

            type Bit: Boolean
            type Flag: Bit

            shape Doc {
              F: Flag
            }

            pure F(d: Doc): Integer
              verify "smoke" {
                (Doc { F: true }) == 1
                (Doc { F: false }) == 2
              }
            {
              return match d.F {
                true => 1
                false => 2
              };
            }
            """, expectLegal: true);

        // The closer reads the ARMS, not the subject's type, so this cell is
        // what keeps that sound: a Boolean literal pattern over an Integer
        // subject is REFUSED (TRULIC2101, #642) in Trulic's own vocabulary,
        // before Roslyn ever sees the `case true:`.
        yield return new MatrixCell("exhaustive/boolean-literals/integer-subject", """
            module Matrix.Cell

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 3
                (2) == 3
              }
            {
              return match n {
                true => 1
                false => 2
                _ => 3
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2101");

        // The other direction of the same axis: an Integer literal over a
        // Boolean subject. Crossed so the rule cannot be one-sided.
        yield return new MatrixCell("exhaustive/integer-literal/boolean-subject", """
            module Matrix.Cell

            pure F(b: Boolean): Integer
              verify "smoke" {
                (true) == 3
              }
            {
              return match b {
                1 => 1
                _ => 3
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2101");

        // A String literal over an Integer subject — the third class pair, so
        // the classifier is crossed rather than pinned on Boolean alone.
        yield return new MatrixCell("exhaustive/string-literal/integer-subject", """
            module Matrix.Cell

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 3
              }
            {
              return match n {
                "a" => 1
                _ => 3
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2101");

        // SILENCE, same axis: an Integer literal over a DECIMAL subject widens
        // and is legal C#. A classifier that only asked "same class?" would
        // refuse this.
        yield return new MatrixCell("exhaustive/integer-literal/decimal-subject", """
            module Matrix.Cell

            pure F(d: Decimal): Integer
              verify "smoke" {
                (1.0) == 1
                (2.0) == 3
              }
            {
              return match d {
                1 => 1
                _ => 3
              };
            }
            """, expectLegal: true);

        // SILENCE: the subject is an ALIAS over String. The terminal of the
        // alias chain is what types the arms, so a String literal fits — the
        // classifier must follow the chain, not read the alias name.
        yield return new MatrixCell("exhaustive/string-literal/alias-over-string", """
            module Matrix.Cell

            type Code: String

            pure F(c: Code): Integer
              verify "smoke" {
                ("a") == 1
                ("b") == 3
              }
            {
              return match c {
                "a" => 1
                _ => 3
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/option-of-boolean/some-none", """
            module Matrix.Cell

            pure F(n: Option<Boolean>): Integer
              verify "smoke" {
                (Some(true)) == 1
                (None) == 0
              }
            {
              return match n {
                Some(b) => 1
                None => 0
              };
            }
            """, expectLegal: true);

        // #599: an unguarded literal match over an OPEN domain with no
        // catch-all. Legal-with-a-warning rather than rejected: TRULIC2102 is
        // band-2 overridable, mirroring TRULIC2030, because the catch-all it
        // asks for can be dead code under a narrowing Trulic cannot express.
        yield return new MatrixCell("exhaustive/integer-literals/no-catch-all", """
            module Matrix.Cell

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 10
                (2) == 20
              }
            {
              return match n {
                1 => 10
                2 => 20
              };
            }
            """, expectLegal: true, requiredWarningCode: "TRULIC2102");

        // The same rule over the OTHER open scalar domain, so it is not pinned
        // on Integer alone.
        yield return new MatrixCell("exhaustive/string-literals/no-catch-all", """
            module Matrix.Cell

            pure F(s: String): Integer
              verify "smoke" {
                ("a") == 10
                ("b") == 20
              }
            {
              return match s {
                "a" => 10
                "b" => 20
              };
            }
            """, expectLegal: true, requiredWarningCode: "TRULIC2102");

        // A CLOSED domain left open: a Boolean subject with only `true`. The
        // rule is not "open domains need a wildcard" — it is "nothing closes
        // this match", and one Boolean literal closes nothing.
        yield return new MatrixCell("exhaustive/boolean-subject/missing-false", """
            module Matrix.Cell

            pure F(b: Boolean): Integer
              verify "smoke" {
                (true) == 10
              }
            {
              return match b {
                true => 10
              };
            }
            """, expectLegal: true, requiredWarningCode: "TRULIC2102");

        // SILENCE for the same rule: the catch-all is present. A legal cell is
        // only clean when NO analysis error fires, so this also pins that
        // TRULIC2102 does not escalate.
        yield return new MatrixCell("exhaustive/integer-literals/with-catch-all", """
            module Matrix.Cell

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 10
                (9) == 30
              }
            {
              return match n {
                1 => 10
                2 => 20
                _ => 30
              };
            }
            """, expectLegal: true);

        // SILENCE: both Boolean values present closes the match with no
        // wildcard at all, so the rule must stay quiet.
        yield return new MatrixCell("exhaustive/boolean-subject/both-values", """
            module Matrix.Cell

            pure F(b: Boolean): Integer
              verify "smoke" {
                (true) == 10
                (false) == 20
              }
            {
              return match b {
                true => 10
                false => 20
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/integer-guarded/no-catch-all", """
            module Matrix.Cell

            pure F(n: Integer, p: String): Integer
              verify "smoke" {
                (1, "y") == 10
              }
            {
              return match n {
                1 => 10
                _ when p == "y" => 20
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2097");

        // The HEXADECIMAL literal kind is Integral, so a hex literal over a
        // Boolean subject is refused here rather than reaching Roslyn as CS0029.
        yield return new MatrixCell("exhaustive/hex-literal/boolean-subject", """
            module Matrix.Cell

            pure F(b: Boolean): Integer
              verify "smoke" {
                (true) == 3
              }
            {
              return match b {
                0xFF => 1
                _ => 3
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2101");

        // SILENCE, same literal kind: a hex literal IS an integral constant
        // pattern, so over an Integer subject it must stay legal.
        yield return new MatrixCell("exhaustive/hex-literal/integer-subject", """
            module Matrix.Cell

            pure F(n: Integer): Integer
              verify "smoke" {
                (255) == 1
                (1) == 3
              }
            {
              return match n {
                0xFF => 1
                _ => 3
              };
            }
            """, expectLegal: true);

        // The OPAQUE subject family — a built-in scalar with a lowering and no
        // literal spelling. Every classified literal over one is refused, and
        // the advice names a guard or a wildcard: the two remedies that compile
        // for such a subject, where a comparison pattern is CS9135.
        yield return new MatrixCell("exhaustive/integer-literal/date-subject", """
            module Matrix.Cell

            pure F(d: Date): Integer
              verify "smoke" {
                (Date("2026-01-01")) == 3
              }
            {
              return match d {
                1 => 1
                _ => 3
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2101");

        // An ill-typed literal on a DEAD arm. Codegen drops the arm, so there is
        // nothing to refuse — legal, with TRULIC2049 naming it. The mirror of
        // exhaustive/boolean-literals/integer-subject: same arms, opposite order,
        // opposite verdict.
        yield return new MatrixCell("exhaustive/dead-boolean-literal/integer-subject", """
            module Matrix.Cell

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 3
              }
            {
              return match n {
                _ => 3
                true => 1
              };
            }
            """, expectLegal: true);

        // Money is an ordinary declared domain name. The scalar table declines
        // rather than classify its spelling, and the shape rule refuses the
        // literal arm (#1065, probes/673-shape-shadowing-builtin-name).
        yield return new MatrixCell("exhaustive/integer-literal/shape-named-money", """
            module Matrix.Cell

            shape Money { X: Integer }

            pure F(m: Money): Integer
              verify "smoke" {
                (Money { X: 1 }) == 3
              }
            {
              return match m {
                1 => 1
                _ => 3
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2101");

        // The ALIAS half of the same axis, so the decline above is not a blunt
        // "any shadowed name is skipped": an alias HAS a chain, it is walked to
        // a terminal that really is the built-in, and the arm is refused.
        yield return new MatrixCell("exhaustive/integer-literal/alias-named-money", """
            module Matrix.Cell

            type Money: String

            pure F(m: Money): Integer
              verify "smoke" {
                ("a") == 3
              }
            {
              return match m {
                1 => 1
                _ => 3
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2101");

        // The RANGE axis. The classes agree — both integral — and the emitted
        // `case 9223372036854775808:` against a long is CS0031.
        yield return new MatrixCell("exhaustive/oversized-integer-literal/integer-subject", """
            module Matrix.Cell

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 3
              }
            {
              return match n {
                9223372036854775808 => 1
                _ => 3
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2101");

        // The POSITION axis: a literal inside a destructuring payload is lowered
        // to a constant pattern against that field, and is checked against the
        // field's type rather than the subject's.
        yield return new MatrixCell("exhaustive/payload-literal/wrong-type", """
            module Matrix.Cell

            union U { V(N: Integer), W }

            pure F(u: U): Integer
              verify "smoke" {
                (U.W) == 3
              }
            {
              return match u {
                V { N: true } => 1
                _ => 3
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2101");

        // SILENCE on the same position, so the payload types are read and not
        // guessed.
        yield return new MatrixCell("exhaustive/payload-literal/right-type", """
            module Matrix.Cell

            union U { V(N: Integer), W }

            pure F(u: U): Integer
              verify "smoke" {
                (U.W) == 3
              }
            {
              return match u {
                V { N: 1 } => 1
                _ => 3
              };
            }
            """, expectLegal: true);

        // The OWNER axis. A shape and a union variant share the name `V`, so
        // `(V, N)` keys two declarations with two different types and the same
        // pattern text means different things over the two subjects. Both
        // legal cells and the refusal are here, because either fixed precedence
        // passes one and fails the other.
        yield return new MatrixCell("exhaustive/shared-name-position/union-subject", """
            module Matrix.Cell

            shape V { N: String }
            union U { V(N: Integer), W }

            pure F(u: U): Integer
              verify "smoke" {
                (U.W) == 3
              }
            {
              return match u {
                V { N: 1 } => 1
                _ => 3
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/shared-name-position/aggregate-subject", """
            module Matrix.Cell

            shape V { N: String }
            union U { V(N: Integer), W }

            pure F(v: V): Integer
              verify "smoke" {
                (V { N: "x" }) == 3
              }
            {
              return match v {
                V { N: "s" } => 1
                _ => 3
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("exhaustive/shared-name-position/aggregate-wrong-type", """
            module Matrix.Cell

            shape V { N: String }
            union U { V(N: Integer), W }

            pure F(v: V): Integer
              verify "smoke" {
                (V { N: "x" }) == 3
              }
            {
              return match v {
                V { N: 1 } => 1
                _ => 3
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2101");

        // The ALIAS axis. The position resolves through the chain, so the class
        // question is answered against the base. This cell is the REFUSAL, which
        // #679's emitter gap does not touch — the classes disagree either way.
        yield return new MatrixCell("exhaustive/alias-payload-literal/wrong-type", """
            module Matrix.Cell

            type Count: Integer
            union U { V(N: Count), W }

            pure F(u: U): Integer
              verify "smoke" {
                (U.W) == 3
              }
            {
              return match u {
                V { N: true } => 1
                _ => 3
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2101");

        // The same axis over a FRACTIONAL subject: decimal has a bound too, and
        // the classes agree just as they do for the integral widths.
        yield return new MatrixCell("exhaustive/oversized-decimal-literal/decimal-subject", """
            module Matrix.Cell

            pure F(d: Decimal): Integer
              verify "smoke" {
                (1.5) == 3
              }
            {
              return match d {
                79228162514264337593543950336.0 => 1
                _ => 3
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2101");

        // SILENCE at the boundary, so the range is not off by one on a
        // non-overridable error.
        yield return new MatrixCell("exhaustive/boundary-integer-literal/integer-subject", """
            module Matrix.Cell

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 3
              }
            {
              return match n {
                9223372036854775807 => 1
                _ => 3
              };
            }
            """, expectLegal: true);

        // The residual is suppressed by ANY diagnostic for the match, not only
        // the totality ones: colliding literals over an open domain report
        // TRULIC2087 and no TRULIC2102.
        yield return new MatrixCell("exhaustive/colliding-literals/no-catch-all", """
            module Matrix.Cell

            pure F(s: String): Integer
              verify "smoke" {
                ("a") == 1
              }
            {
              return match s {
                "a" => 1
                "a" => 2
              };
            }
            """, expectLegal: false, requiredCode: "TRULIC2087");
    }

    // ---------------------------------------------------------------------
    // Family 6: binding environment — what surrounds the match, not what is
    // in it (#596's axis, absent from #615's proposed four).
    // ---------------------------------------------------------------------
    private static IEnumerable<MatrixCell> BindingEnvironments()
    {
        yield return new MatrixCell("environment/shadowing-let/positional", """
            module Matrix.Cell

            union Shape {
              Circle(Radius: Integer)
              Point
            }

            pure F(s: Shape, factor: Integer): Integer
              verify "reads the arm binding" {
                (Shape.Circle { Radius: 7 }, 2) == 7
              }
            {
              let r = factor * 2;
              return match s {
                Circle(r) => r
                _ => r
              };
            }
            """, expectLegal: true);

        yield return new MatrixCell("environment/alias-qualified-reject/error-variant",
            [
                ("Lib.trulic", """
                    module Matrix.Lib

                    error SharedError {
                      Boom
                    }
                    """),
                ("Consumer.trulic", """
                    module Matrix.Cell

                    import Matrix.Lib as L { SharedError }

                    pure F(n: Integer): Integer
                      rejects SharedError
                      verify "fires on zero, passes otherwise" {
                        (0) rejects SharedError.Boom
                        (1) == 1
                      }
                    {
                      if (n == 0) {
                        reject L.SharedError.Boom;
                      }
                      return n;
                    }
                    """),
            ], ExpectLegal: true);
    }

    // ---------------------------------------------------------------------
    // Family 7: the HEAD of a qualified name (#636) — head kind × depth ×
    // position. A dotted name lowers to whatever its head denotes, so a head
    // that denotes nothing reaches the host compiler verbatim; a head that
    // denotes ANY of several kinds is legal, which is why the legal half of
    // this family is the larger one.
    //
    // Excluded, with reasons: a `let` name and a lambda parameter are lowercase
    // by the grammar and so can only root a member-access chain, never a
    // qualified name — QualifiedHeadResolutionTests asserts their silence at
    // the analyzer, where the distinction is visible. `self.<field>` is the
    // UfcsRewriter's code-gen vocabulary, not surface syntax.
    // ---------------------------------------------------------------------
    private static IEnumerable<MatrixCell> QualifiedNameHeads()
    {
        const string lib = """
            module Ext.Lib.Ev

            union Tick {
              Beat
              Rest
            }
            """;

        // The three spellings that name one import. Only the full dotted path
        // is a head no symbol table registers.
        var importSpellings = new (string Axis, string Reference)[]
        {
            ("alias", "L.Tick.Beat"),
            ("short-name", "Ev.Tick.Beat"),
            ("full-path", "Ext.Lib.Ev.Tick.Beat"),
        };
        foreach (var (axis, reference) in importSpellings)
        {
            yield return new MatrixCell($"qualified-head/import-{axis}/variant",
                [
                    ("Lib.trulic", lib),
                    ("Consumer.trulic", $$"""
                        module Matrix.Cell

                        import Ext.Lib.Ev as L

                        pure F(n: Integer): Tick
                          verify "smoke" {
                            (0) == Tick.Beat
                          }
                        {
                          return {{reference}};
                        }
                        """),
                ], ExpectLegal: true);
        }

        // A field head, at the depth a segment-count heuristic gets wrong, and
        // the same name doubling as an import's short name.
        yield return new MatrixCell("qualified-head/field/deep-path", """
            module Matrix.Cell

            shape Address {
              City: String
            }

            error DeepError {
              NoCity
            }

            shape Person {
              Home: Address

              example Ann {
                Home: Address { City: "Oslo" }
              }

              check Home.City.Length > 0 rejects DeepError.NoCity
            }

            pure F(p: Person): String
              verify "smoke" {
                (Person.Ann) == "Oslo"
              }
            {
              return p.Home.City;
            }
            """, expectLegal: true);

        yield return new MatrixCell("qualified-head/field-shadowing-import/member-path",
            [
                ("Lib.trulic", """
                    module Matrix.Contact

                    shape Email {
                      Address: String
                    }
                    """),
                ("Consumer.trulic", """
                    module Matrix.Cell

                    import Matrix.Contact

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

                    pure F(e: Email): String
                      verify "smoke" {
                        (Email { Address: "here" }) == "here"
                      }
                    {
                      return e.Address;
                    }
                    """),
            ], ExpectLegal: true);

        yield return new MatrixCell("qualified-head/arm-binding/member-path", """
            module Matrix.Cell

            shape Address {
              City: String
            }

            shape Person {
              Home: Address

              example Ann {
                Home: Address { City: "Oslo" }
              }
            }

            union Boxed {
              Full(Inner: Person)
              Empty
            }

            pure F(b: Boxed): String
              verify "smoke" {
                (Boxed.Full(Person.Ann)) == "Oslo"
              }
            {
              return match b {
                Full(held) => held.Home.City
                Empty => ""
              };
            }
            """, expectLegal: true);

        // A record's `check` names a rejection of its own, written bare
        // (`Bad("must be positive")`), or a member of a declared error
        // (§3.3). A qualified owner no visible type declares is neither: no
        // clause, row or arm could name what it raises, so it is TRULIC2001
        // at the head (§4.2), not a name the head resolver lowers unjudged.
        yield return new MatrixCell("qualified-head/undeclared-rejection-form/shape-check", """
            module Matrix.Cell

            shape Holder {
              Level: Integer

              example Low {
                Level: 1
              }

              check Level > 0 rejects AdHoc.Bad("must be positive")
            }

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 1
              }
            {
              return n;
            }
            """, expectLegal: false, requiredCode: "TRULIC2001");

        // The refusal, at every depth and in each position an emitter lowers a
        // dotted name from.
        var undefinedDepths = new (string Axis, string Reference)[]
        {
            ("two-segments", "Nonsense.Level"),
            ("three-segments", "Nonsense.Marker.Level"),
            ("five-segments", "Nonsense.Marker.Level.Deep.Deeper"),
        };
        foreach (var (axis, reference) in undefinedDepths)
        {
            yield return new MatrixCell($"qualified-head/undefined/{axis}", $$"""
                module Matrix.Cell

                pure F(n: Integer): Integer
                  verify "smoke" {
                    (1) == 1
                  }
                {
                  return {{reference}};
                }
                """, expectLegal: false, requiredCode: "TRULIC2002");
        }

        yield return new MatrixCell("qualified-head/undefined/example-value", """
            module Matrix.Cell

            shape Holder {
              Level: Integer

              example Low {
                Level: Nonsense.Depth.Value
              }
            }

            pure F(n: Integer): Integer
              verify "smoke" {
                (1) == 1
              }
            {
              return n;
            }
            """, expectLegal: false, requiredCode: "TRULIC2002");

        yield return new MatrixCell("qualified-head/undefined/verify-row", """
            module Matrix.Cell

            pure F(n: Integer): Integer
              verify "smoke" {
                (Nonsense.Input.Value) == 1
              }
            {
              return n;
            }
            """, expectLegal: false, requiredCode: "TRULIC2002");

        foreach (var cell in TimeModelCells()) yield return cell;
    }

    // ----------------------------------------------------------------------
    // Family 14: THE TIME MODEL (#793, #835, #854). Three new non-overridable
    // errors, each crossed on the axis its rule keys on, and each with its
    // legal twin.
    //
    // TRULIC2107 axis — the OPERATOR over a civil temporal pair. Ordering two
    // values of one name is the row §3.1 defines; every other operator over
    // them is refused. `Time - Time` is the cell that matters: it COMPILED,
    // into a `TimeSpan` the language never named.
    //
    // TRULIC2114 axis — the TEXT a `Date`, `Time` or `Uuid` literal carries.
    // The three names beside them (`Instant`, `LocalDateTime`, `Duration`) keep
    // their own codes, which is what makes this one a separate claim rather
    // than a fourth spelling of the same sentence.
    //
    // TRULIC2115 axis — the PAIR at a declared scalar slot: identical, a
    // widening, a narrowing, and the zone-inventing pair the host accepted.
    // The FEED axis is crossed in `ScalarSlotFitTests` instead, because the
    // matrix classifies whole modules and a feed axis needs one module each.
    // ----------------------------------------------------------------------
    private static IEnumerable<MatrixCell> TimeModelCells()
    {
        foreach (var (axis, type, op, legal) in new[]
        {
            ("date-order", "Date", "<", true),
            ("time-order", "Time", ">=", true),
            ("datetime-order", "LocalDateTime", "<=", true),
            ("date-subtract", "Date", "-", false),
            ("time-subtract", "Time", "-", false),
            ("datetime-subtract", "LocalDateTime", "-", false),
            ("date-add", "Date", "+", false),
            ("date-scale", "Date", "*", false),
        })
        {
            yield return new MatrixCell($"civil-temporal/{axis}/function-body", $$"""
                module Matrix.Cell

                pure Op(a: {{type}}, b: {{type}}): Boolean
                  verify "the shape of the signature, not its values" {
                    ({{TimeSample(type)}}, {{TimeSample(type)}}) == true
                  }
                {
                  let r = a {{op}} b;
                  return r == r;
                }
                """, expectLegal: legal, requiredCode: legal ? null : "TRULIC2107");
        }

        foreach (var (axis, type, text, legal) in new[]
        {
            ("date-names-a-day", "Date", "2026-01-20", true),
            ("time-names-a-clock", "Time", "12:00:00", true),
            ("uuid-names-an-id", "Uuid", "11111111-1111-1111-1111-111111111111", true),
            ("date-names-nothing", "Date", "abc", false),
            ("time-names-nothing", "Time", "abc", false),
            ("uuid-names-nothing", "Uuid", "abc", false),
        })
        {
            yield return new MatrixCell($"civil-literal/{axis}/field-and-verify-row", $$"""
                module Matrix.Cell

                shape Event {
                  At: {{type}}

                  example Sample { At: "{{text}}" }
                }

                pure Stamp(): {{type}}
                  verify "stamps" {
                    () == "{{text}}"
                  }
                {
                  return "{{text}}";
                }
                """, expectLegal: legal, requiredCode: legal ? null : "TRULIC2114");
        }

        foreach (var (axis, from, to, legal) in new[]
        {
            ("identical", "Integer", "Integer", true),
            ("widening-to-decimal", "Integer", "Decimal", true),
            ("decimal-to-integer", "Decimal", "Integer", false),
            ("unrelated", "Boolean", "Integer", false),
            // The pair the host ACCEPTED, through a conversion that reads
            // TimeZoneInfo.Local. Its cell is the reason this rule exists.
            ("zone-inventing", "LocalDateTime", "Instant", false),
        })
        {
            yield return new MatrixCell($"scalar-slot/{axis}/callee-return", $$"""
                module Matrix.Cell

                pure Source(v: {{from}}): {{from}}
                  verify "the source's own value" {
                    ({{TimeSample(from)}}) == {{TimeSample(from)}}
                  }
                {
                  return v;
                }

                pure Target(v: {{from}}): {{to}}
                  verify "the slot, not the value" {
                    ({{TimeSample(from)}}) == {{TimeSample(to)}}
                  }
                {
                  return Source(v);
                }
                """, expectLegal: legal, requiredCode: legal ? null : "TRULIC2115");
        }
    }

    /// <summary>A value of each name the cells above use, in the spelling a
    /// verify row's input takes.</summary>
    private static string TimeSample(string type) => type switch
    {
        "Boolean" => "true",
        "Integer" => "1",
        "Decimal" => "1.50",
        "Date" => "\"2026-01-20\"",
        "Time" => "\"12:00:00\"",
        "LocalDateTime" => "\"2026-01-20T12:00\"",
        "Instant" => "\"2026-01-20T12:00:00Z\"",
        "Duration" => "\"P180D\"",
        "Uuid" => "\"11111111-1111-1111-1111-111111111111\"",
        _ => throw new System.ArgumentOutOfRangeException(nameof(type), type, "No sample"),
    };
}
