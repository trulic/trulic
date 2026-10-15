#!/bin/bash
# Times `compile mutate` with main's engine and the spike's engines, and diffs their reports.

S=${SPIKE_OUT:-/tmp/spike-1201-mut}; mkdir -p "$S"
REPO=$(git rev-parse --show-toplevel)
MAIN="dotnet ${MAIN_CLI:?set MAIN_CLI to trulic.dll built from main}"
SPIKE="dotnet $REPO/src/Trulic.Cli/bin/Release/net10.0/trulic.dll"
O=$S/mutruns; rm -rf $O; mkdir -p $O
cd "$REPO"
t() { local out=$1; local err=$2; shift 2; local s=$(date +%s.%N); "$@" > $out 2> $err; echo "$(date +%s.%N)-$s" | bc; }
run() { # label input flags...
  local L=$1 IN=$2; shift 2
  local a=$(t $O/$L.main.txt $O/$L.main.err $MAIN compile mutate --input $IN "$@")
  local b=$(t $O/$L.schema.txt $O/$L.schema.err env TRULIC_MUTATION_ENGINE=schema TRULIC_MUTATION_TIMING=1 $SPIKE compile mutate --input $IN "$@")
  rm -rf $O/cache-$L
  local c=$(t $O/$L.cold.txt $O/$L.cold.err env TRULIC_MUTATION_ENGINE=schema TRULIC_MUTATION_CACHE=$O/cache-$L $SPIKE compile mutate --input $IN "$@")
  local d=$(t $O/$L.warm.txt $O/$L.warm.err env TRULIC_MUTATION_ENGINE=schema TRULIC_MUTATION_TIMING=1 TRULIC_MUTATION_CACHE=$O/cache-$L $SPIKE compile mutate --input $IN "$@")
  local same=identical; for m in schema cold warm; do cmp -s $O/$L.main.txt $O/$L.$m.txt || same="$same DIFF($m)"; done
  local v=$(grep -E "^│ " $O/$L.main.txt | awk -F'│' '{s+=$3} END {print s}')
  local sp=$(grep -o "schema .*" $O/$L.schema.err | head -1)
  echo "$L variants=$v main=${a}s schema=${b}s cache-cold=${c}s cache-warm=${d}s reports=$same [$sp]" | tee -a $O/summary.txt
}
run cli src/Trulic.Cli --with-proofs
run lsp src/Trulic.Lsp --with-proofs
run vexec src/Trulic.Verification.Execution --with-proofs
run verification src/Trulic.Verification --with-proofs
run compiler src/Trulic.Compiler --with-proofs
run examples examples
# A project k times the size of examples/: every copy renames its modules.
for k in 2 4; do
  D=$S/scaled$k; rm -rf $D; mkdir -p $D
  for i in $(seq 1 $k); do mkdir -p $D/c$i; for f in examples/*.trulic; do sed -E "s/\bExamples\./Examples$i./g; s/\bCommerce\.Orders\b/Commerce$i.Orders/g" $f > $D/c$i/$(basename $f); done; done
  run scaled$k $D
done
# A user edit: add a verify row to one function, then rerun with the warm cache.
E=$S/edited; rm -rf $E; cp -r examples $E; rm -rf $E/.trulic
TRULIC_MUTATION_ENGINE=schema TRULIC_MUTATION_CACHE=$O/cache-edit $SPIKE compile mutate --input $E > /dev/null 2>&1
python3 - "$E/Shared.trulic" <<'PY'
import sys; p=sys.argv[1]; s=open(p).read()
s=s.replace('  verify "value in range is unchanged" {','  verify "at the minimum" {\n    (10, 10, 100) == 10\n  }\n  verify "value in range is unchanged" {',1)
open(p,'w').write(s)
PY
x=$(t $O/edit.warm.txt $O/edit.warm.err env TRULIC_MUTATION_ENGINE=schema TRULIC_MUTATION_TIMING=1 TRULIC_MUTATION_CACHE=$O/cache-edit $SPIKE compile mutate --input $E)
y=$(t $O/edit.main.txt $O/edit.main.err $MAIN compile mutate --input $E)
cmp -s $O/edit.main.txt $O/edit.warm.txt && same=identical || same=DIFF
echo "edit-one-declaration main=${y}s cache-after-edit=${x}s reports=$same [$(grep -o 'cache hits=[0-9]* misses=[0-9]*' $O/edit.warm.err)]" | tee -a $O/summary.txt
