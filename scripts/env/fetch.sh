#!/bin/bash
# fetch URL OUT [EXPECTED_SIZE] - resumable download with retries
url="$1"; out="$2"; want="${3:-}"
for i in $(seq 1 30); do
  curl -sSL --retry 5 --retry-all-errors --connect-timeout 20 -C - -o "$out" "$url" 2>/dev/null
  have=$(stat -c %s "$out" 2>/dev/null || echo 0)
  if [ -n "$want" ]; then [ "$have" = "$want" ] && { echo "ok $out $have"; exit 0; }
  else
    # no expected size: ask server for length
    len=$(curl -sSIL "$url" | grep -i '^content-length' | tail -1 | tr -dc 0-9)
    [ -n "$len" ] && [ "$have" = "$len" ] && { echo "ok $out $have"; exit 0; }
  fi
  sleep 2
done
echo "FAILED $out $have/$want"; exit 1
