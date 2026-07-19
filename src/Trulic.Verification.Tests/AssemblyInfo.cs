using Xunit;

// Serialize this assembly's test collections. These tests exercise the SMT
// tier, which loads and drives the bundled Z3 native library. Running xUnit
// collections in parallel constructs multiple Z3 contexts concurrently, racing
// Z3's one-time native global init and segfaulting the test host (exit 139,
// zero managed failures) — the CI flake tracked in #524 (occurrences 2 and 4
// were Verification-suite host crashes under parallel load). The SMT-tier
// Z3ContextGate serializes context construction in product code; disabling
// collection parallelism here removes the remaining cross-thread native
// activity (concurrent solving, finalizer-driven decref) inside the host that
// actually crashed. The suite has no throughput requirement, so full
// serialization is the correct trade for a stable trust signal.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
