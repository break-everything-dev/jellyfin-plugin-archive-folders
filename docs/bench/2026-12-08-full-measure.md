# Stage 3 measurements, 2026-12-08 (kickoff 4, separate views)

Script: `scripts/experiments/full_measure.py memory|helpers|throughput` (current build, one
server at a time on :8096, data under /var/tmp/measure; films are hard links of one fixture file).
Raw results: the three `2026-12-08-full-measure-*.json` files beside this one.

## 1. Peak server memory (VmHWM) vs library size
One library of N films, scan, (Full: owner turns Full mode on), rescan, 1 MiB read of every
10th film through the server. Films: a 3 MB mkv (no plugin) or a stored zip holding it.

| films | no plugin | Basic | Full (incl. the switch) | Full switch time |
|---|---|---|---|---|
| 100 | 390 MB | 369 MB | 391 MB | 17.5 s |
| 400 | 391 MB | 386 MB | 426 MB | 45.7 s |
| 1600 | 409 MB | 432 MB | 463 MB | 160.7 s |

Scan times (no plugin / Basic / Full before the switch): 17/28/30 s, 42/86/86 s, 138/317/315 s.
What it depends on: mostly the server itself (about 390 MB flat). Basic adds about 15 MB per
1000 films here. In Full mode the extra peak comes from the one-time switch: it revalidates the
library and carries user data item by item (about 55 MB at 1600 films). Steady state after the
switch is close to Basic. The plugin's decompression budget stayed at 0: stored zips need no
decoder. Compressed formats add up to the configured cap (default 256 MB). T13 measures that
and stays a reported failure.

## 2. Helper processes for N views
| views | FUSE mounts | processes besides the server | server threads |
|---|---|---|---|
| 1 | 1 | 1 (crash guard, /bin/sh) | 30 |
| 10 | 10 | 1 | 65 |
| 40 | 40 | 1 | 204 |

One helper for any number of views; no fusermount3 stays running. The FUSE request loops run as
threads inside the server process: libfuse's multi-threaded loop, at most 10 workers per view by
default, started on demand.

When the guard is killed, the plugin's 30-second check starts a new one 10.3 s later and logs
"crash guard had stopped". When the server is then killed with kill -9, 0 of 40 mounts are left
and links stand at all 40 view paths after 2.0 s.

## 3. A large ordinary file through a view vs direct
File level: an 8 GB file (more than the 6 GB container, so mostly from disk), sequential 1 MiB
reads plus 200 random 64 KiB reads, two rounds with the order alternated.

| path | MB/s | first MiB | random 64 KiB read |
|---|---|---|---|
| direct | 796, 753 | 0.68 / 0.27 ms | 0.81 / 0.78 ms |
| view | 219, 217 | 2.5 / 0.66 ms | 0.91 / 1.11 ms |

Jellyfin level: the same 1.0 GB film (static stream over HTTP) from a Full library and from a
plain control library, three rounds with alternating order.
- Full: 76 ms then 13 and 16 ms to the first byte; 290, 518 and 556 MB/s.
- Control: 16, 14 and 13 ms; 1047, 1166 and 1196 MB/s.

Sequential reads through a view are about 3.5 times slower than direct (each 128 KiB request
round-trips through user space). Random access and time to first byte, once warm, are about the
same. 217 MB/s is about 17 times the rate of a 100 Mbit/s 4K remux. Downloads and copies of large
files out of a Full library are the case that feels it.
