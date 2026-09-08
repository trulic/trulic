import io, sys

def patch(path, pairs):
    src = io.open(path, encoding="utf-8").read()
    for old, new in pairs:
        if src.count(old) != 1:
            print("MISS in %s (%d):\n%s" % (path, src.count(old), old[:300]))
            sys.exit(1)
        src = src.replace(old, new)
    io.open(path, "w", encoding="utf-8").write(src)

# ------------------------------------------------- N1: the magnitude, not its square
patch("src/Trulic.Verification/Smt/ConjectureSampler.cs", [(
'''    /// <summary>The magnitude whose square leaves the <c>Decimal</c> range:
    /// <c>10³⁰</c> against a bound near <c>7.9 × 10²⁸</c>. Written as a power of
    /// ten so a reader can check the arithmetic against
    /// <see cref="SmtTypeMapping.DecimalCoefficientBound"/>.</summary>
    private const decimal SquareOverflowsDecimal = 1000000000000000m;

''', ''
)])

# ------------------------------------------------- N2/N3: the encoder's two figures
patch("src/Trulic.Verification/Smt/SmtExprEncoder.cs", [
(
'''            // No arithmetic row in `ClassifyTemporalArithmetic` yields a
            // timeline result over Real operands, so `temporalResult` is null
            // here by construction and this range is the only one a Real term
            // takes. The day a row does yield one, checking a `Duration`
            // against the Decimal range would be a bound 34 times too loose, so
            // this seam declines instead — it is unreachable, and no surface
            // describes it as behaviour.''',
'''            // No arithmetic row in `ClassifyTemporalArithmetic` yields a
            // timeline result over Real operands, so `temporalResult` is null
            // here by construction and this range is the only one a Real term
            // takes. The seam declines rather than checking a `Duration`
            // against a range 2³³ times its own. Unreachable, and no surface
            // describes it as behaviour.'''
),
(
'''    /// <summary>The range a <c>Real</c> arithmetic result is checked against
    /// (#910). One range serves every <c>Real</c>-encoded name: <c>Decimal</c>,
    /// <c>Money</c> and any alias over them share the host representation.</summary>''',
'''    /// <summary>The range a <c>Real</c> arithmetic result is checked against
    /// (#910). One range serves every <c>Real</c>-encoded name: <c>Decimal</c>,
    /// <c>Money</c> and any alias over them denote one type, whose magnitude
    /// §3.1.4 states as <c>2⁹⁶ − 1</c>.</summary>'''
),
])

# ---------------------------------------------- F5: the changelog's stale sentence
patch("CHANGELOG.md", [
(
'''    inside that range, as a timeline input is assumed inside its host domain, so
    `a * 0.5` still discharges. An unbounded `a + b` is now **Refused** with
    **TRULIC3016** and the bound-the-input hint, which is what the integer
    sibling already reported. Where the tier can state no range for a term it
    declines the claim rather than checking it against the wrong one.''',
'''    inside that range, as a timeline input is assumed inside its host domain, so
    `a * 0.5` still discharges. An unbounded `a + b` is now **Refused** with
    **TRULIC3016** and the bound-the-input hint, which is what the integer
    sibling already reported.'''
),
(
'''  - **The corpus moved by one claim.** `examples/PropertyVerification.trulic`'s
    `Sum` proof "addition commutes" carried no `where` bound and is over a body
    that overflows. Its parameters take a refined alias that states the domain
    once, so the example teaches the remedy that belongs in a domain model
    beside the `where` clause its `Integer` sibling carries. `stdlib/` and
    `patterns/` declare no `proof` or `conjecture`, so neither could move.''',
'''  - **The corpus moved by one claim.** `examples/PropertyVerification.trulic`'s
    `Sum` proof "addition commutes" carried no `where` bound and is over a body
    that overflows. Its parameters take a refined alias that states the domain
    once, so the example teaches the remedy that belongs in a domain model
    beside the `where` clause its `Integer` sibling carries. That alias adds one
    check VC of its own, so `examples/` reports 98 Verified where it reported 97
    — one moved claim and one added obligation, not two moved claims. `stdlib/`
    and `patterns/` declare no `proof` or `conjecture`, so neither could move.'''
),
(
'''  - **A conjecture could not witness a `Decimal` overflow at all.** The
    generator's widest `Decimal` draw was a magnitude of 1024 against a range
    near `7.9 × 10²⁸` — the same clamp ADR-0009 removed for `Integer`, which
    made the defect unwitnessable. `a * a` and `a + b` were `refused` in the
    proof tier and `verified` in this one. The `Decimal` draw now carries the
    type's extremes, a magnitude whose square leaves the range, and the scale
    extreme, so a two-operand body reaches the defect. The `Integer` and
    `Int32` streams are unchanged.''',
'''  - **A conjecture could not witness an overflow that needed two large
    operands.** The `Decimal` generator's widest draw was a magnitude of 1024
    against a range near `7.9 × 10²⁸` — the same clamp ADR-0009 removed for
    `Integer` — and the boundary interleave gave each binding a fixed offset, so
    two bindings could never hold two same-sign extremes at once. `a * a` and
    `a + b` were `refused` in the proof tier and `verified` in this one, for
    `Integer` as well as `Decimal`. Every numeric boundary set is now DERIVED
    from the type's range model, carrying its extremes, a magnitude whose square
    leaves the range, and (for `Decimal`) the scale extreme; and the cases walk
    the boundaries in sweeps whose number is the offset between bindings, so two
    bindings reach every ordered pair. A single binding takes the pass it had.'''
),
(
'''    total: an exception in the closed defect set (ADR-0009) is a counter-example
    and the row is `failed` with the defect named, and every other exception a
    sample raises is a limit of the sampler, so the row is `unverified` and
    carries the raised type, message and assignment. No sample takes the process
    down.''',
'''    total: an exception in the closed defect set (ADR-0009) is a counter-example
    and the row is `failed` with the defect named, and every other exception a
    sample raises is a limit of the sampler, so the row is `unverified` and
    carries the raised type, message and assignment. A defect raised by the
    claim's own domain filter is a counter-example too, naming the site: the
    filter is part of what the claim states, and discarding those samples
    reported `verified` beside a `refused` proof. A fault in the GENERATOR is
    neither — nothing of the program ran, so the row is `unverified` naming the
    generator. No sample takes the process down.'''
),
])

# ------------------------------------------------------- F11: the sibling row
patch("docs/testing/harness-altitude-audit.md", [(
'''| `ConjectureSamplerTests` | 3 | none | low | Same |''',
'''| `ConjectureSamplerTests` | 3 | none | high | Asserts sampler outcomes and their messages per fixture, on fixtures no gate admits — the same shape as the three rows above |'''
)])
print("ok")
