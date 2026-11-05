#!/usr/bin/env bash
set -u
root=$1
probe=$2
proc=${3:-/proc}
trace=''
sleeper=''
cleanup() {
    [[ -z $sleeper ]] || { kill "$sleeper" 2>/dev/null; wait "$sleeper" 2>/dev/null; }
    [[ -z $trace ]] || { kill -TERM "$trace" 2>/dev/null; wait "$trace" 2>/dev/null; }
    return 0
}
trap cleanup EXIT
trap 'exit 143' TERM
trap 'exit 130' INT
printf 'cpu_attribution=unknown (portable EventPipe; no privileged perf collection)\n' > "$probe.trace-status"
command -v dotnet-trace >/dev/null || { echo 'trace=unknown (tool unavailable)' >> "$probe.trace-status"; exit 0; }
for ((attempt=0; attempt<360; attempt++)); do
    for host in "$root"/host.*; do
        [[ -f $host ]] || continue
        read -r pid start < "$host"
        [[ $pid =~ ^[0-9]+$ && $start =~ ^[0-9]+$ ]] || continue
        current=$(awk '{print $22}' "$proc/$pid/stat" 2>/dev/null)
        [[ $current == "$start" ]] || continue
        mkdir "$root/trace-claimed" 2>/dev/null || exit 0
        timeout -k 1s 2s dotnet-trace --version >> "$probe.trace-status" 2>&1 &
        trace=$!
        wait "$trace"
        version_status=$?
        trace=''
        echo "version_exit=$version_status" >> "$probe.trace-status"
        if [[ $version_status != 0 ]]; then
            echo 'trace=unknown (version probe failed)' >> "$probe.trace-status"
            exit 0
        fi
        {
            echo "pid=$pid start_ticks=$start phase=first-instrumented-compilation-helper"
            echo 'profiles=gc-verbose,dotnet-sampled-thread-time; startup/discovery and later phases unobserved'
            date -u +%FT%TZ
        } >> "$probe.trace-status" 2>&1
        (ulimit -f 49152; exec timeout -k 5s 10s dotnet-trace collect --process-id "$pid" \
            --profile gc-verbose,dotnet-sampled-thread-time --buffersize 8 \
            --duration 00:00:00:05 --output "$probe.nettrace") > "$probe.trace-log" 2>&1 &
        trace=$!
        wait "$trace"
        echo "collector_exit=$?" >> "$probe.trace-status"
        trace=''
        exit 0
    done
    sleep 1 &
    sleeper=$!
    wait "$sleeper"
    sleeper=''
done
echo 'trace=unknown (no eligible live helper host)' >> "$probe.trace-status"
