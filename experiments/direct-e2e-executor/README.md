# Direct E2E executor experiment

This isolated prototype calls two existing synchronous E2E theories directly.
The repository keeps xUnit as its test framework. Original test methods,
MemberData providers, xUnit discovery identities, assertions, and fresh fixture
instances remain unchanged. Unsupported fixture and lifecycle shapes fail closed.

On Windows, install the repository's .NET 10 SDK and Python 3.12 or later. From
the repository root, run the complete inexpensive theory and protocol controls:

```powershell
python experiments/direct-e2e-executor/run.py --label cheap-1
```

The optional generated-code slice runs all 756 LocalBody rows:

```powershell
python experiments/direct-e2e-executor/run.py --scope local --label local-1
```

Each label must be new. The runner builds the normal E2E project and this host,
generates a fresh passing xUnit TRX, and derives a typed ledger through public
xUnit discovery and the unchanged providers. It checks complete row identities,
arguments, outcomes, counters, journal entries, and loaded dependency hashes.
Protocol checks distinguish assertion failures, wrapped assertion failures,
errors, and success. Four malformed ledgers must fail before any body starts.
Logs and receipts stay under `artifacts/direct-e2e-executor/<label>`.

Every command has a 600-second limit inside a private Windows process job.
Timeout cleanup drains owned descendants. Synchronous bodies cannot be safely
interrupted in process; cancellation takes effect between rows. Source files,
inputs, and executable outputs used by each execution remain hash-pinned.

This is not a general xUnit implementation. It supports only the two named
theories without fixtures, hooks, disposal, asynchronous methods, skips, or
custom data attributes. The host retains a separate degree-two mode, but the
runner validates serial execution only. TRX publication order does not establish
xUnit execution-start order. Discovery, process startup, validation, hashing,
and journal writes prevent these checks from establishing a speedup. No
full-suite, Linux, CI, mutation, or framework migration claim follows.
