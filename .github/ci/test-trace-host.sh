#!/usr/bin/env bash
set -euo pipefail
helper=$(realpath "$(dirname "$0")/trace-host.sh")
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/root" "$tmp/proc/123" "$tmp/fake"
printf '123 (testhost) S 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 456\n' > "$tmp/proc/123/stat"
printf '122 456\n' > "$tmp/root/host.122"
printf '123 999\n' > "$tmp/root/host.1"
printf '123 456\n' > "$tmp/root/host.123"
cat > "$tmp/fake/dotnet-trace" <<'EOF'
#!/bin/bash
if [[ $1 == --version ]]; then echo 'fixture-version'; exit 0; fi
printf '%s\n' "$*" > "$TRACE_ARGS"
exit 42
EOF
chmod +x "$tmp/fake/dotnet-trace"
export PATH="$tmp/fake:$PATH" TRACE_ARGS="$tmp/args"
bash "$helper" "$tmp/root" "$tmp/probe" "$tmp/proc"
printf 'collect --process-id 123 --profile gc-verbose,dotnet-sampled-thread-time --buffersize 8 --duration 00:00:00:05 --output %s.nettrace\n' "$tmp/probe" > "$tmp/expected"
cmp "$tmp/expected" "$tmp/args"
grep -qx 'collector_exit=42' "$tmp/probe.trace-status"
[[ -d $tmp/root/trace-claimed ]]
echo 'PASS: own-host start identity, stale/reused/disappeared PID refusal, exact profile bounds and failed collector status'

if [[ $(uname -s) == Linux ]]; then
    rmdir "$tmp/root/trace-claimed"
    export TRACE_FILE="$tmp/capped.nettrace"
    cat > "$tmp/fake/dotnet-trace" <<'EOF'
#!/bin/bash
if [[ $1 == --version ]]; then echo fixture-version; exit 0; fi
dd if=/dev/zero of="$TRACE_FILE" bs=1048576 count=50 2>/dev/null
EOF
    bash "$helper" "$tmp/root" "$tmp/cap-probe" "$tmp/proc"
    [[ $(stat -c %s "$TRACE_FILE") -le 50331648 ]]
    ! grep -qx 'collector_exit=0' "$tmp/cap-probe.trace-status"
    rmdir "$tmp/root/trace-claimed"
    export TRACE_PID="$tmp/trace-pid" TRACE_FIFO="$tmp/trace-fifo"
    mkfifo "$TRACE_FIFO"
    cat > "$tmp/fake/dotnet-trace" <<'EOF'
#!/bin/bash
if [[ $1 == --version ]]; then echo fixture-version; exit 0; fi
echo $$ > "$TRACE_PID"
read -r value < "$TRACE_FIFO"
EOF
    bash "$helper" "$tmp/root" "$tmp/cancel-probe" "$tmp/proc" &
    watcher=$!
    for ((attempt=0; attempt<100; attempt++)); do
        [[ ! -s $TRACE_PID ]] || break
        sleep 0.05
    done
    [[ -s $TRACE_PID ]]
    kill -TERM "$watcher"
    status=0
    wait "$watcher" || status=$?
    [[ $status == 143 ]]
    state=$(ps -o stat= -p "$(cat "$TRACE_PID")" || true)
    [[ -z $state || $state == Z* ]]
    echo 'PASS: Linux hard file cap and cancellation drains the collector'
else
    echo 'CI-only: Linux rlimit and collector cancellation'
fi
