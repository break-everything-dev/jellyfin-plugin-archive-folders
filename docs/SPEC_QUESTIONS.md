# Questions for the owner

1. **(2026-12-06) The Phase 1 gate failed: R4 cannot be met under R1** (`docs/BLOCKERS.md`). The
   kickoff says "stop feature work"; spec section 4 says "finish everything else". My reading, as the
   conservative one: no plugin features (they could only ship a product that knowingly breaks R4.2
   and R5.3), but finish the host-independent library, which is unblocked and useful for any future
   design. Would you rather relax R4/R5.3 to what the spike design can do (see the table in
   BLOCKERS.md) and have it built as a plugin, or pursue an upstream server change?
2. **(2026-12-06) Acceptance counts.** With no plugin, T1-T14 cannot run against a plugin and are
   counted as failing ("a test that cannot run counts as failing"). T15 ran at library level
   (the same code the plugin would use); I report it separately and do not count it as a pass.
3. **(2026-12-07) Basic mode: a loopback-only listener.** R7.6 requires that archive items keep
   their IDs and watch state when the server's port or base URL changes, with no rescan. Item IDs
   are MD5(type + path) and are reassigned on every resolve (ResolverHelper.cs:36,76), so a path
   containing the server's port would change every ID on the next scan. My design (ADR 0002 §1)
   serves archive bytes from the plugin's own listener on `127.0.0.1:<stored port>` with a secret
   token, so paths never contain the server's port. Reading taken: R5.7 ("no network connections,
   no telemetry") forbids outbound connections and data leaving the host; a listener bound only to
   the loopback interface, reachable only by processes on the same machine and only with the token,
   does not breach it. If you read R5.7 as forbidding any socket, the alternative is the server's own
   endpoint plus a start-up rewrite, which loses watch state for items without provider IDs on the
   next scan after a port change (T18 would fail).
