# Cross-check probes

The probe corpus of the encoder cross-check (#1049). `CrossCheckProbeTests`
runs every `.trulic` file here through the forall pipeline, and the run must
confirm every answer Z3 gives.

## Rules

- One module per file, named `Probes.CrossCheck.<Construct>`. The file name
  names the construct in kebab case.
- Each claim's label starts with `holds:` or `fails:`. Z3 must prove a
  `holds:` claim and fail a `fails:` claim. A claim Z3 refuses is a broken
  probe, because the run then has no Z3 answer to check.
- The run must confirm each answer: it samples a proven claim, and it runs
  Z3's counterexample of a failed claim. A claim whose bindings the sampler
  cannot draw is also a broken probe.
- The module must analyze without errors.

## When to add a probe

Add one in the same change that teaches the encoder a new construct (the
#1254 children: datatypes, `List`, `String`, `Map`, exact `rounded`,
cross-module lemmas). Give it one `holds:` and one `fails:` claim over the
new construct, so a wrong encoding shows as a disagreement (`TRULIC3024`)
before the change ships.
