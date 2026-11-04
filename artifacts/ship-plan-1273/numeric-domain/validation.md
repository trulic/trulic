# Native validation record

Working directory: C:/Users/ander/.t3/worktrees/trulic/t3-82b4f041. Windows, PowerShell, .NET 10.0.400. Base `013ceae5171cb6b94436da628ec575e9da634c0d`; tested source is that base plus the staged source patch `tested.patch`, SHA256 `da35691aeca00603119c6c157aadd0a350e15be0423ec40303d9829fa25777e3`. All successful checks apply to this source patch; no source changes follow them. Reports retain dirty-source attribution, not a claim of execution on the final commit. Final artifact-only edits do not invalidate the runs.

Commands below capture `$LASTEXITCODE` immediately into the same-name `.exit` file, with complete output in `.log`. Test commands use `--logger 'trx;LogFileName=<id>.trx' --results-directory artifacts/ship-plan-1273/numeric-domain`. TRX native counters are also in test-counts.json. All reported runs completed, with no aborts/skips.

| ID | Full command (plus test reporting arguments above) | Exit | Executed/pass/fail |
|---|---|---:|---|
| red | dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj -c Release --filter FullyQualifiedName~NumericArithmeticDomainTests | 1 | 1/0/1 |
| bootstrap-final-update | UPDATE_GOLDENS=1 dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj -c Release --no-build --filter FullyQualifiedName~BootstrapSnapshotTests | 0 | 1/1/0 |
| green | dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj -c Release --filter 'FullyQualifiedName~NumericArithmeticDomainTests\|FullyQualifiedName~BootstrapSnapshotTests' | 0 | 8/8/0 |
| compiler | TRULIC_GRIDS=sampled dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj -c Release --no-build | 0 | 12353/12353/0 |
| e2e | TRULIC_GRIDS=sampled dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj -c Release --filter 'FullyQualifiedName~ScalarArithmeticGridTests\|FullyQualifiedName~OperandTypeGridTests\|FullyQualifiedName~ScalarSlotFitTests' | 0 | 6308/6308/0 |
| dogfood | TRULIC_GRIDS=sampled dotnet test src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj -c Release --filter FullyQualifiedName~VerificationPolicyCorpusTests | 0 | 1/1/0 |
| build | dotnet build src/Trulic.sln -c Release -m:1 | 0 | all solution projects; zero warnings/errors |
| format | dotnet run --no-build -c Release --project src/Trulic.Cli -- compile fix --check | 0 | 36 files; nothing to fix |

Red proof: before production edits, the contract fact fails at expected NumericKind, actual String. Its first fact is unchanged in the final test. The remaining mapping tests are added after the demonstrated red. bootstrap-update is an intermediate failed generation (lowercase Some/None and three unmigrated row operands); bootstrap-update2 succeeds on an intermediate classifier design. Neither supersedes the final update or green comparison. Their logs/TRX remain local, with exact counters preserved.

R1/R2: green, compiler, build. R3: red, full compiler, affected E2E and dogfood. R4: acceptance-preservation.json verifies semantic identity against the pinned baseline; all 12 Accepted entries remain. git diff --cached --check passes. Source audit: rg for NumericResult/SumResult finds only the direct ExpressionTypes adapter, the three internal SumResult calls, generated manifest and focused tests. Generated output matches emission without UPDATE_GOLDENS in green and compiler. RecordBranchTaken site/index sequence equals the pinned output. No other generated module has a content change.

No root mutation compile or docs regeneration runs: the user reserves these shared outputs for integration. No full release-readiness claim. Other OS checks are CI-only; no Ubuntu restart or local waiver. Full parent local gate and independent review remain required after integration.
