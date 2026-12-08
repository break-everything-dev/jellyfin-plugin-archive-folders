# Kickoff prompt 4 (Full mode with separate views)

The owner has read the run 15 report. Full mode working end to end, the bug
you caught in the feature guard, and the plain account of what failed are
all appreciated. `docs/SPEC.md` has changed: read all of it again, above all
R7.1 to R7.3, R5.1, T21 and the note under the tests about T6 and T20. Then
work through the stages below without waiting for input, keeping
`docs/STATUS.md` current.

## Owner answers (record them in DECISIONS.md)

- **Question 7:** in place is not acceptable as a default. Covering a
  library folder locks everything else out of it. Separate views are the
  default; in place becomes an advanced opt-in, off by default (R7.3).
- **The manual step goes away.** The plugin may now repoint a library to its
  view through the public API when the owner turns Full mode on, and it
  repoints back when Full mode is turned off, on uninstall and on disable.
- **Out of the box the plugin is in Basic mode** and changes no setting.
  Full mode is offered when FUSE is present and turned on by the owner
  (R7.1). This replaces "Full automatically when FUSE is present".
- **View paths must never move in normal operation** (R7.3): not on restart,
  reboot, upgrade or port change. Do not build a relocation feature: if the
  owner moves the real folder, treat it as the server does without the
  plugin, a new folder and a rescan.
- **Views take no disk space.** Prove it.
- **T6 and T20 in Full mode:** your finding is accepted. The empty folders
  are the server's own behaviour; the tests now ignore them. Keep the
  measurement that shows it.
- **T11:** timing the server's own scan record is accepted. Keep reporting
  both kinds of sample.
- **T13 memory:** stays a reported failure for now; see Stage 3.
- **Licence:** GPLv3 for the whole repository, one licence.

## Stage 1 - Design
ADR 0004: separate views. Cover the default view root and why it is stable;
how a view's name is assigned and stored; the repointing calls and what the
server does to items, metadata, images and watch state when a library path
changes (measure it, and look for any public way to carry item identity
across the switch so a large library is not re-probed); pass-through for
ordinary files and the exact rule for what counts as archive-owned; how
changes in X reach the view and the library; what stands at V when the view
is not mounted, for each of the four cases in R7.3, with the link idea
measured against alternatives; the in-place opt-in.

## Stage 2 - Build and test
Implement it. Add T21 and the corrected T6/T20 check to the suite. Archives
never modified stays the first test of every run, in every configuration.

## Stage 3 - Questions to answer with measurements
1. Does peak memory grow with library size? Measure at two or three sizes
   in each mode and say what it depends on.
2. How many helper processes does Full mode start for N views? Aim for a
   fixed small number, and say what happens if a helper dies.
3. Throughput and start time of a large ordinary file read through a view,
   against the same file read directly.
4. Confirm in `docs/DEPENDENCIES.md`, for each decoder you wrote (deflate,
   bzip2, the RAR, 7z, zip and tar readers), whether it was written from the
   format specification or adapted from existing code, and name any source.
5. Confirm the repository `LICENSE` is the GPLv3 text and the plugin's
   metadata says the same.

## Stage 4 - Report
Run the whole suite in both modes as the new official run. Rewrite
`docs/REPORT.md` in the same form, update the user guide (the two modes, how
to turn Full mode on, where the views live, what in place does), package,
and leave the test server running in Full mode with separate views. End with
a ten-line summary that starts with the pass, fail and not-run counts for
each mode.
