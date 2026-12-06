# Open questions about the specification

1. **(2026-12-06) The Phase 1 gate failed: R4 cannot be met under R1** (`docs/BLOCKERS.md`). The
   plan says "stop feature work"; spec section 4 says "finish everything else". My reading, as the
   conservative one: no plugin features (they could only ship a product that knowingly breaks R4.2
   and R5.3), but finish the host-independent library, which is unblocked and useful for any future
   design. Open: relax R4/R5.3 to what the spike design can do (see the table in
   BLOCKERS.md) and build it as a plugin, or not.
2. **(2026-12-06) Acceptance counts.** With no plugin, T1-T14 cannot run against a plugin and are
   counted as failing ("a test that cannot run counts as failing"). T15 ran at library level
   (the same code the plugin would use); I report it separately and do not count it as a pass.
