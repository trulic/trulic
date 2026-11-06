# Build and execution attribution

Fresh immutable source/build/test head: `5eb496917cfe73e9fedbf1653733eff53b7b889b`. Build command, arguments, UTC boundaries and immediate exit are in normal-build.json. The native test and collector have separate receipts. The build starts at 2026-11-06T21:41:46.806640+00:00 and ends at 2026-11-06T21:46:20.217726+00:00, exit0, zero warnings and zero errors. The compiler/runtime/LSP dependencies use normal Release analyzers; no analyzer bypass occurs. Explicit build flags are `-m:1 -nr:false -p:UseSharedCompilation=false`.

Both RED and normal runs use Windows .NET10, sampled grids, DOTNET_PROCESSOR_COUNT=4 and four xUnit threads. The full run has no filter, observer or altered runtime knobs. The repository configuration and existing deadlines remain intact. No SDK, heap, timeout, concurrency, population, exclusion, global pool or resource-policy change occurs.

The RED build uses starting bb339 plus red.patch; build0, test1. The saved patch agrees with committed RED e773ae03d597931a1d5b32b7406fdd1b007733d5. The fix.patch agrees with the complete 0de3e9c4 delta. negative-scope.patch then strengthens the final-wait exception boundary at5eb49691. Both passing source revisions retain separate native records; no unchanged failure retry occurs. No evidence commit is falsely called a new execution.

normal-source-inputs.json captures all3472 raw tracked non-artifact inputs. normal-runtime.json captures88 Release DLL/PDB/JSON files before the normal run. The final receipt checks both inventories again. closure.json compares37 normal managed images and51 configuration/reference inputs against actual20c3. Only the LSP test assembly has changed method representations; all other method representations, all references and all resources agree. Version attributes and MVID values remain explicit. No arbitrary whole-PE, PDB, launch-JSON or package-byte equality follows.

R1's original prebuild-order claim remains withdrawn. The earlier parent four-case retake proves only Release DLL/PDB results; both distinct launch JSON records remain. This test-only batch does not repeat or reattribute compiler child builds.
