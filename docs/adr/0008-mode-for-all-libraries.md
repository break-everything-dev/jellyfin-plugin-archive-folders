# ADR 0008 - Mode for all libraries

Date: 2026-12-17. Status: accepted for 0.1.1.0.

## Problem
R7.1 asks that the administrator turns Full mode on "with one action, for all libraries or for chosen
ones". 0.1.0.0 shipped only the second half: the settings page lists libraries with checkboxes and
switches the checked ones. The acceptance suite switched libraries through the API with a full
list, so the missing "all libraries" action was not noticed before release.

Testing for 0.1.1 (`docs/REPORT_0.1.1.md`, folder tests) also showed what per-library modes allow:
- a library folder added to a library in Full mode stays in Basic mode, and the library is then
  reported as Basic although its other views keep running;
- one real folder in two libraries (or one library's folder inside another's) is read in both
  modes at once when only one library is switched, and the switch removes the other library's
  archive items until its next scan (`RemoveBasicLeftovers` looks at the real folder only);
- "Force Basic mode" switched back only libraries entirely in Full mode, not partly switched ones.

## Decision
One setting, "Mode for all libraries", with three choices on the settings page:

- **Choose per library** (default, the 0.1.0 behaviour).
- **Full mode for every library** (`FullModeForAll`): the periodic check (every 30 s) switches
  every library that has any folder not in Full mode, once the library scan is idle and FUSE is
  usable. Libraries and folders added later follow. A library that cannot be switched is retried
  after ten minutes, not on every tick. The settings page also starts the switch at once when the
  choice is saved. Separate views only (in place stays a per-library advanced choice).
- **Basic mode for every library** (`ForceBasicMode`, the 0.1.0 setting): every library with any
  folder in Full mode is switched back, partly switched ones included (fixed), and Full mode is
  not offered.

The per-library buttons are disabled unless "Choose per library" is saved. Each change of mode
asks for confirmation with the R7.2 warning (items re-created once, user data carried).

## Not changed
With "Choose per library", the two overlaps above can still happen; the README and user guide now
say so and point to "Full mode for every library", under which a shared folder is only ever read
through its view. Making the mode a property of each real folder instead of each library would be
a larger change to the switching code and the identity carry, and is left for later.
