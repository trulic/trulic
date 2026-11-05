#!/usr/bin/env bash
now=$(date +%s 2>/dev/null)
[[ ${CI_PERF_DISABLED:-0} != 1 && $now =~ ^[0-9]+$ && $now -ge 1793836800 && $now -lt 1794211200 ]]
