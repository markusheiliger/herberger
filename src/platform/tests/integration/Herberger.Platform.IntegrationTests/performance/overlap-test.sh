#!/usr/bin/env bash
set -euo pipefail

gate="$(dirname "${BASH_SOURCE[0]}")/overlap.awk"
samples=$'media 100 105 10:1 11:1\nmedia 120 125 10:1 11:1\nmedia 150 155 10:1 11:1'

verify() {
  printf '%s\n' "$@" | awk -f "$gate"
}

reject() {
  local output
  if output=$(verify "$@" 2>&1) ||
     [[ $output != 'No successful batch from ten distinct Staff Managers overlapped two live Platform media processes.' ]]; then
    printf 'Expected the overlap gate to reject these observations:\n%s\n%s\n' "$@" "$output" >&2
    exit 1
  fi
}

verify "$samples" 'manager-batch 110 140 10' >/dev/null
reject "$samples" 'manager-batch 130 160 10'
reject "$samples" 'manager-batch 110 140 9'
reject $'media 100 105 10:1 11:1\nmedia 150 155 10:1 11:2' 'manager-batch 110 140 10'
reject $'media 100 105 10:1\nmedia 150 155 10:1' 'manager-batch 110 140 10'
