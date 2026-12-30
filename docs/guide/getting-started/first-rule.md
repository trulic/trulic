# Check a shipping rule

A parcel costs $5 up to 20 kg and $12 above it. Run two examples, find the missing case and fix it.

You need the .NET 11 SDK. Follow the steps below or [give a coding agent the task](#agent).

<a id="setup"></a>

## 1. Create a domain library

Start in an empty directory. Skip the first command if you already have the CLI.

```sh
dotnet tool install --global Trulic.Cli
trulic init Shipping.Domain
cd Shipping.Domain
```

Replace the contents of `domain/Sample.trulic` with the [initial rule](../../../examples/MutationUnderConstrained.trulic). Run `trulic compile fix` to format the copy. The first build fails on purpose.

## 2. Find the missing case

```sh
trulic compile --verbose --report cobertura=coverage.xml
```

Both examples pass. The compiler then tries `>=` in place of `>`. Neither example detects the change.

The build reports `TRULIC3017`. At exactly 20 kg, the two versions disagree. Check the policy before you fill in the blank.

## 3. Check the boundary

Only parcels over 20 kg cost $12. Add `(20) == 5` to the block and repeat the compile command.

Compare the result with the [corrected module](../../../examples/MutationStrengthened.trulic).

Open the module page in `docs/generated/`. Find the 20 kg row and the change it detects.

For your next rule, replace the contents of `domain/Sample.trulic` and run `trulic compile`.

<a id="agent"></a>

## Use a coding agent

Ask the agent to stop at the missing case. Give it the price from the policy.

```text
Work in an empty directory with the .NET 11 SDK and the Trulic CLI.
Run trulic init Shipping.Domain and change into Shipping.Domain.
Replace domain/Sample.trulic with a module named Shipping.Parcels.
Shipping costs $5 up to 20 kg and $12 over 20 kg.
Verify only 10 kg and 30 kg initially.

Run trulic compile --verbose --report cobertura=coverage.xml.
Show me which prices the examples check and which change they miss.
Ask me to confirm the expected fee at the missing weight. Wait for my answer.
Then add the confirmed example, rerun the command and show me the generated documentation and any remaining diagnostics.
```
