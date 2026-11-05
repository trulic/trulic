#!/usr/bin/env bash
set -euo pipefail
helper=$(realpath "$(dirname "$0")/deep-active.sh")
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
printf '#!/bin/bash\necho "$TEST_NOW"\n' > "$tmp/date"
chmod +x "$tmp/date"
export PATH="$tmp:$PATH"
for row in '1793836799 1' '1793836800 0' '1794211199 0' '1794211200 1' 'bad 1'; do
    read -r TEST_NOW expected <<< "$row"
    export TEST_NOW
    actual=0
    bash "$helper" || actual=$?
    [[ $actual == "$expected" ]]
done
export TEST_NOW=1793836800 CI_PERF_DISABLED=1
if bash "$helper"; then exit 1; fi
echo 'PASS: activation boundaries, invalid clock and emergency off'
