# ADR-0035: Opt-in Z3 proof artifacts

**Status:** Accepted

**Date:** 2026-09-15

**Amended:** 2026-10-21 (#922): the option is `trulic compile --report proofs=<DIR>`; it was `compile verify --proof-artifacts <DIR>`.

**Amended:** 2026-12-18 (#1886) to bind proof artifacts to one build.

**Issues:** #892, #1886

## Context

A `Verified` proof records the Trulic encoder and Z3 result. It does not retain
the exact SMT query or a checkable proof log.

Z3 proof-log generation uses process-global parameters. An invalid proof can
also terminate the native checker with exit code 0 before control returns to
managed code. A parent process therefore cannot use the exit code as proof of
a successful check.

## Decision

`trulic compile --report proofs=<DIR>` bypasses the proof cache to obtain the
exact primary query. The verifier captures it after the claim and its separate
defect-freedom check succeed. Only a `forall` claim that remains proven after
the runtime cross-check can supply a proof.

The separate [caller diagnostic history contract](../language-reference.md#caller-diagnostic-history)
still applies when this report is selected.

Each claim gets a unique directory with these files:

- `query.smt2` contains the canonical primary query that Z3 discharged.
- `proof.smt2` contains the Z3 proof log.
- `check-result.json` conforms to `docs/spec/proof-check-result.schema.json`.

The generation worker owns the global Z3 settings in a child process. A
separate child process runs the Z3 proof checker. The parent accepts a check
only when the child writes a private random completion token after the managed
checker call returns.

Before the self-check, an inspection pass accepts only declarations,
definitions, `assume`, `infer`, and `del` commands. It requires an empty inferred
clause and at least one assumption from the original query. Each assumption
must match a typed Boolean part of the query. The inspector also accepts a
literal `(not false)` from Z3. It counts this assumption only if it matches the
query. For each match, it folds numeric constants exactly and keeps the SMT sort
of each folded subterm. The eligible forms are unary minus, addition,
multiplication, binary subtraction, Real division by a nonzero constant, and
conversions between Int and Real. It fails closed on unsupported transformations.
The inspection callback never runs in the self-check process because Z3
disables its checker when that callback is present.

The requested artifact operation fails explicitly if no verified proof query
exists, generation fails, inspection rejects the log, the checker does not
return, or the deadline expires. Existing verification rows and the four-state
result schema do not change. An ordinary run creates no proof artifact.

## Publication

A change to a helper can turn a proven claim into a sample. A failed example
can skip the claim. In either case, a search for checked files can still find
a proof from an earlier build (#1886).

Reserve `<DIR>/trulic-proofs/` for the export. One writer holds the folder
lock from before project discovery through publication. It removes the previous
`current.json` before it reads the project. It stages a whole run under a
unique build ID. After all checks and the build verdict, it renames the run
and publishes its [manifest](../spec/proof-manifest.schema.json) as
`current.json` with one same-volume file move. Readers need a file system
with exclusive writer locks and atomic rename.

The manifest records the guide's source digest, the verification toolchain
fingerprint, the Z3 version and the final outcome of each claim. A checked
claim includes the SHA-256 digest of each file. Assumption digests identify
the global premises and each row's premises in query order. Each digest
covers one standalone SMT-LIB expression in UTF-8. These are the encoded
premises, including those unnecessary for the proof. A digest keeps the
expression out of the manifest. The query itself can contain sensitive data.

A failed build can still check an unrelated claim. Its manifest says
`failed`. A run with no eligible query publishes its outcomes and fails the
request. An abort before verification, a proof worker failure or an interruption
before publication leaves no current manifest. If the CLI cannot acquire the
folder or invalidate the old manifest, it rejects the request. Only the build
ID that the CLI reports at publication identifies that invocation.

The build folder retains `manifest.json` so a reader can finish a previous
run after a new export starts. This costs disk space. A failed attempt can
also leave an incomplete folder. Deleting the destination would destroy
unrelated files. Replacing claim folders individually would mix builds.

## Trust boundary

The artifact covers the primary claim query. The query includes the claim
domain and the negated proof goal. The artifact does not cover the separate
defect-freedom solve, concrete `verify` rows, samples, runtime cross-checks or module conditions.

Z3 validates its own proof log. Some theory steps can fall back to a general
SMT check, so this is not an independent theorem prover. The
[Z3 proof-log guide](https://microsoft.github.io/z3guide/programming/Proof%20Logs/)
documents this fallback. The pinned Z3 source also shows that an `OnClause`
callback disables self-checking in
[`proof_cmds.cpp`](https://github.com/Z3Prover/z3/blob/z3-5.1.0/src/cmd_context/extra_cmds/proof_cmds.cpp)
and that a failed inference can call `exit(0)` in
[`euf_proof_checker.cpp`](https://github.com/Z3Prover/z3/blob/z3-5.1.0/src/sat/smt/euf_proof_checker.cpp).

The opt-in artifact does not strengthen the global meaning of `Verified`.

## Measured cost

`ProofDischargeBenchmarks` replays three canonical queries exported by the real
verification runner. Its setup excludes source parsing, analysis, code
generation, query capture, and the original primary verification. The bare
case parses and solves the exported query in-process. Generation adds one child
process and file output. Checking adds inspection and a second child process.

| Query | Bare mean ± SD | Generate mean ± SD | Generate and check mean ± SD | Log size |
| :--- | ---: | ---: | ---: | ---: |
| Integer | 4.943 ± 0.034 ms | 74.434 ± 0.653 ms | 148.789 ± 1.242 ms | 1,644 bytes |
| Decimal | 4.953 ± 0.041 ms | 75.111 ± 0.124 ms | 161.800 ± 3.963 ms | 4,023 bytes |
| Multiple rows | 4.931 ± 0.005 ms | 74.179 ± 1.762 ms | 152.774 ± 3.260 ms | 2,080 bytes |

The benchmark uses one launch, three warmups, and three measured iterations on
.NET 10.0.12 and Z3 5.1.0. It does not allocate the added time among worker
launch, proof work, inspection, checking, completion handling, and file I/O.
The checked-replay minus bare-replay delta is neither isolated startup cost nor
full CLI cost.
Keep artifacts opt-in because the measured checked replay adds 143.8–156.8 ms
to bare replay. Do not add checking to every discharge by default.

## Rejected alternatives

- In-process generation would mutate global Z3 settings in the CLI and LSP.
- Exit-code validation would accept the native checker's `exit(0)` failure.
- One callback pass would disable Z3 self-checking.
- The full CLI cost of default artifact generation was not measured.
