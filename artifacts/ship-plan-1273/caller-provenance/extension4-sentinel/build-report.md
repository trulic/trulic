# Build and execution identity

The source repair is 873e6f44b6ed87d29d34b88afd15c74b1a5dbc26. The demonstrated-red test source is 822abaf188792a263ba5ae05a35601b1817b6800. Earlier observation/control runs execute52444 plus their saved dirty patches. The final evidence descendant does not become a new build or execution head.

The normal command is `dotnet build src/Trulic.Lsp.Tests/Trulic.Lsp.Tests.csproj -c Release -m:1 -nr:false -p:UseSharedCompilation=false`. It exits0 with zero warnings/errors. The fresh collector invokes the unmodified normal test host with `--no-build --no-restore`, `xUnit.MaxParallelThreads=4`, `RunConfiguration.TreatNoTestsAsError=true`, sampled grids and processor count4. No temporary observer remains in source or managed method inventory.

The native test and collector statuses are separate receipts. Complete command arguments, wall-clock times, raw TRX and all runtime image/configuration hashes are in the archive routes. The managed audit records version attributes/MVIDs separately from body/resource/reference equality. It does not assert arbitrary whole binary or PDB equality.

The staged corpus uses the existing unchanged a0f3 E2E host. It executes against the current source and staged authored tree. No new E2E host build or whole49103-case execution is claimed. All non-LSP test sources and measured production bodies remain unchanged. The retention mapping and its R1 limitations are in `impact.md`.
