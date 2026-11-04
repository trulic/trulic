# Sampling round 1 repair: S1-1

Reviewed base: 7078e94e2dfcb3f69eda653e19f9b0e5000d45dd. Original base: 013ceae5171cb6b94436da628ec575e9da634c0d. Approved fe42ff6c numeric foundation and 97fca985 shared-fault commits remain separate ancestors. This is the round 1 CHANGES repair, ready for round 2 after affected validation; the unpublished correction allowance remains unused. No review ledger reset. Usage unavailable.

Read sampling-review.md in full, compiler/binder and testing guides, existing TypedModule/Conversion ownership, emitter conversion use, interpreter call/storage/payload paths and probe capture rules. No delegate, extra checkout, publication or external action. SmtEncoder.cs, SmtEncoder.Outcomes.cs and the primary's transition files remain excluded. No root baseline, generated documentation, schema or persistence change.

## Cause and repair

The interpreter chose arithmetic from CLR value representation but copied raw Integer values into slots whose typed conversion is Decimal. Both versions could then share an invented Integer overflow, or one side could invent a counterexample. The same omission affected typed lets, return values, record fields and rejection payloads. Special-casing a callee parameter name or its type spelling would leave the other positions wrong.

ConjectureSampler.Interpreter.Eval now consumes the typed table's RecordedConversionOf before returning a value to its caller or running landing checks. ConversionFor reads the current analysis by node reference. For a foreign alias/record check, the canonical ForeignCheckOwner selects the declaring module's typed table, cached within the interpreter. For an imported body run by the ordinary witness adapter, the executing function's declaration selects its module. This also closes separately demonstrated failures through an imported alias check's private Decimal helper and an imported witness body's typed let. No function spelling selects a conversion.

ConjectureSampler.Conversions.cs interprets the existing closed Conversion model. None, erased alias reads/entries, Integer-to-Decimal widening and supported Paths preserve the existing value representation. Alias checks still run at the existing landing owner. The interpreter prepares a conversion before evaluating its value: an unsupported conversion declines before it could manufacture fault evidence. ToTrait and ToCase remain unsupported and refuse honestly. Malformed direction/carrier, out-of-interpreter-range values and unsupported composed steps raise InterpreterUnknownException, never a modeled runtime defect. No conversion relation, scope or type is inferred from source spelling.

## Cause sweep and coverage

| Boundary | Evidence |
|---|---|
| Function argument | Verbatim review probe plus an agreeing control, with real SMT-first fallback. Emitted/compiled/executed Decimal results independently distinguish the mutation at Integer.MaxValue. |
| Typed let | Six storage rows include a Decimal annotation and an alias path. The ordinary interpreter and sampled comparison agree with emitted execution at Integer.MaxValue. |
| Return | Integer return into Decimal helper, then Decimal multiplication/division. |
| Record fields | Construction and `with` assignment into a Decimal field. |
| Branch result | Both Integer branches stored in a Decimal slot, including repeated conversion handling. |
| Rejection payload | The emitted Result.Error carries a Decimal payload; sampled payload comparison agrees and loses no inputs. |
| Imported/UFCS calls | Both direct imported calls and UFCS with an exact Integer receiver plus a widened Decimal argument use the recorded lowered call slot. |
| Foreign checks | Imported Guarded alias check calls its own private Decimal helper; the current module cannot supply its conversion. The declaring table prevents invented shared overflow. |
| Ordinary forall/pipeline | The 1000-case identity is Verified by the ordinary sampler; the complete verification pipeline independently executes all three rows/claims successfully. Ordinary safety/refusal contracts remain covered by the full affected suites. |
| Ordinary imported witness | The existing callable-map adapter executes an imported body. Its typed let needs the executing callee's table, even though the interpreter was created for the caller. Returned Decimal value and type agree with emitted execution. |
| Closed conversion mapping | Independently derive all seven nested Conversion kinds; assert five interpreted kinds and two declined kinds, runtime result type and value, plus five invalid-conversion controls. |

FieldDecl.Default was inspected. ParseFieldDeclInternal and ParseVariantFieldDecl always supply null, and the inspected extern-contract FieldDecl constructors supply null. The source language cannot express the attempted default-field fixture. It is not regression evidence or a supported source axis. No invented default syntax or foreign-default execution capability was added.

The first UFCS fixture attempted an Integer receiver for a Decimal first parameter. That fixture produces TRULIC2123. The final UFCS cell uses the admitted receiver domain and widens a separate argument. Parser-invalid/default and analysis-invalid calibration attempts are excluded from red proof.

## Evidence and boundary

See sampling-r1-validation.md and the separate native-count/source-identity JSON files. The permanent probe is src/Trulic.Compiler.Tests.E2E/probes/1285-sampled-call-conversion; its classification covers analysis/host compilation, and SampledConversionTests adds actual execution and interpreter/equivalence assertions. The historical migration fixture and root acceptance population remain preserved. Any new measured verdict change must be reported rather than changing an expectation to hide it.

Next action: independent sampling round 2 review. #1280 persistence/counts/rendering, unchanged-build evidence, acceptance schema/path removal, root baseline/docs regeneration and the integrated gate remain required. This repair does not claim whole #1285 or publication readiness.
