# Reproduce the owner prototype

Run from C:/Users/ander/.t3/worktrees/trulic/t3-39a17f69 with the unchanged repository SDK (10.0.400 selected here). All paths below are ignored diagnostic artifacts. No new Git checkout exists.

1. Download https://api.github.com/repos/spectreconsole/spectre.console.cli/zipball/6f30fcabec457a6e5c10870cefb62fe8259ecb1c. SHA256 must be12EBB5F749EE0E3D5DE8FB84507AFD528217B9A7EB16065E54AF3E145CC6E3C0. Extract to a fresh diagnostic directory; do not apply the script twice.
2. Run `python artifacts/ship-plan-1273/cli-report-registration/dependency/apply-owner-patch.py <extracted-root>`. Its result must match owner055.patch and the normalized-LF hashes in owner055-patch-manifest.json. Disk-byte hashes account for Windows line endings separately.
3. Build the extracted src/Spectre.Console.Cli/Spectre.Console.Cli.csproj with `dotnet build <project> -c Release -f net10.0 -t:Rebuild -m:1 -nr:false -p:UseSharedCompilation=false -p:MinVerVersionOverride=0.55.0-cli-report-1`. Existing restore inputs remain pinned by upstream Directory.Packages.props. The license and original package/tool dependencies remain intact.

The retained contract fixture is dependency/stable-fixture (the historical name remains after the0.55backport). It copies pinned Trulic CLI/test source, imports the normal repository build settings and freezes the original central versions. Relative project/resource references are relocated to their original sources. The copied EditorConfig only relocates src/-scoped patterns; severities/exceptions are unchanged. The fixture's CLI references the owner source project, with AdditionalProperties=MinVerVersionOverride=0.55.0-cli-report-1. Its sole runtime behavior delta is UseStrictParsing on the original root registration; there is no public-root dispatcher.

The latest test source is in the fixture and receipts/*.cs.txt; all snapshots are in its Snapshots directory. Root production sources/tests remain unchanged. The fixture uses the original protected0.55 Execute APIs. Initial0.57 experiments use the recorded public-override API adaptation and aligned central0.57.2 files instead; do not attribute those to the final0.55fixture.

Complete CLI command:

```powershell
$env:TRULIC_GRIDS='sampled'
dotnet test artifacts/ship-plan-1273/cli-report-registration/dependency/stable-fixture/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj -c Release -m:1 -nr:false -p:UseSharedCompilation=false --no-restore --logger 'trx;LogFileName=cli-full-v2.trx' --results-directory artifacts/ship-plan-1273/cli-report-registration/dependency/prototype055 -- xUnit.MaxParallelThreads=4
```

The original-source red run replaces only the two owner files with their official originals, builds with the same metadata, and filters PublicMissingValueProbeTests|SupportedOptions_PreserveTheirCommandHelp. It yields7executed/4pass/3fail. Restoring the exact patched bytes and the same command yields7/7pass. Original logs use original055/ so no green evidence is overwritten.

Upstream command substitutes its src/Spectre.Console.Cli.Tests/Spectre.Console.Cli.Tests.csproj and adds `-f net10.0 -p:MinVerVersionOverride=0.55.0-cli-report-1`. The recorded prototype culture module sets default CurrentCulture/CurrentUICulture to invariant English, matching English snapshots; locale-specific tests keep their explicit cultures. DiffEngine_Disabled=true prevents a diff UI; assertions and all474cases stay active.

Native: native-controls.ps1 verifies a poisoned fixture root/.git boundary and exact no-write population. The native executable is stable-fixture/Trulic.Cli/bin/Release/net10.0/trulic.dll. Real report invocations use native/root with its own trulic.json and .git boundary. final-controls.json/final-reports.log/final-reports.exit and final-input-hashes.json bind final native evidence. All four report options are passed in separate repeated arguments. Whole output files and their hashes are archived. No native init or real repository root is used.

The archive is buildable only as a prototype, not release-ready packaging. Review the recorded build-tool advisory and Source Link metadata limitation before choosing a permanent route. No SDK/audit/analyzer/heap/deadline/thread policy is changed.
