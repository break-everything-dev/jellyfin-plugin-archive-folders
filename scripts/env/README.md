# Environment helper scripts

Copies of the one-off helpers that built the sandbox, kept here because their originals lived
in /tmp and /var/tmp (removed in the 2026-12-07 slim-down, see docs/STATUS.md). They use
hard-coded /tmp paths: copy them back before running (`cp scripts/env/{dl.py,build-jf.py,fetch.sh,nuget-fill.sh,nuget-local.config,build-web3.sh} /tmp/`).

| File | Original | Purpose |
|---|---|---|
| dl.py | /tmp/dl.py | Resumable downloader; `--nuget Id Ver ...` fills the local feed /tmp/nuget-local |
| fetch.sh, nuget-fill.sh | /tmp | Older curl-based versions of the same |
| nuget-local.config | /tmp/nuget-local.config | NuGet config: local feed first, then nuget.org |
| build-jf.py | /tmp/build-jf.py | Restore (with refetch of broken packages) and publish Jellyfin 12.4 to /opt/jellyfin-12.4 |
| build-web3.sh | /tmp/build-web3.sh | Build jellyfin-web 12.4 under the memory cap and install to /opt/jellyfin-web-12.4 |
| bench-make.sh | /var/tmp/bench/make.sh | Generate the benchmark data (also quoted in docs/BENCHMARKS.md) |
| t12-make_big.py | /var/tmp/t12/make_big.py | Sparse 4.5 GiB file + stored ZIP64 used for the >4 GiB bench in docs/BENCHMARKS.md |
