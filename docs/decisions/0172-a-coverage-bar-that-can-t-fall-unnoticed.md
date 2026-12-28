# A coverage bar that can't fall unnoticed

**Date:** 4 Dec 2026

**Decision.** 1.0 states a coverage bar over the public corpora ([decision 0020](0020-public-figures-come-from-public-corpora.md)),
held by a test, at two levels.

- **A promise** over the ten corpora written as applications' databases (the two vendored ones and the eight fetched ones the
  harvest lists under "Coverage"), summed: haruspex types **at least 99.5% of their fields** and describes **at least 95% of
  their procedures**. A procedure is described when its results can be listed and none of them is of unknown shape, as
  [the corpus figures](../corpus-figures.md#how-the-figures-are-counted) count it. On 4 Dec 2026 the figures were 7,066 of
  7,084 fields (99.7%) and 1,286 of 1,352 procedures (95.1%). The three corpora written as tools are left out of the promise:
  they are built on dynamic SQL and system views, so few of their procedures return a shape that can be known before they run.
- **A floor for each of the thirteen corpora**, tools included, as counts at the corpus's pinned commit: its fields and those
  typed, its procedures and those described, and those that return fields and those fully typed. None of these may fall, and
  nor may what they leave unknown rise (fields not typed, procedures not described, procedures that return fields not fully
  typed). Holding both sides catches a fall that takes procedures or fields away, which leaves nothing more unknown. The
  floors started at the figures of 4 Dec 2026, and they are a ratchet: a corpus whose figures improve fails until its floor is
  raised to them, so a later fall back to the old figures can't pass unnoticed. "Fully typed" has a floor and never a promise.

The bar is one file, `tests/corpus/coverage-bar.json`, read by `CoverageBarTests`. Each list in it, the promise and each
corpus's floors, is a history, oldest first, and only ever appended to; its last entry holds.

- **Raising the bar** is an entry with the new counts, in an ordinary commit.
- **Lowering a floor** is an entry with a reason, a sentence naming the decision or the change that lowered it. A lower entry
  without one fails.
- **Lowering the promise** needs a reason and a decision of its own, newer than the one it lowers, which must have a record
  here.
- **A refreshed corpus**, moved to another commit, fails until its bar has an entry at the new commit. The new commit's
  figures may be lower for reasons that have nothing to do with haruspex, and the entry says so: a refresh is never read as
  haruspex falling, and never passes silently.
- **A new corpus** fails until it has its first entry, its figures on the day it was added.

The pages state the promise and today's figures in a sentence their tests write.

**Context.** The figures were already measured on every build, and a change to them already failed the pages' tests. That made
a fall visible in review but didn't stop it: the same commit could rewrite the page with the lower figure. Nor was there one
figure across the corpora, or a stated bar. Fields typed is near 100% on every corpus; the larger gap is procedures whose
results can't be described at all, which add no fields to count, so a bar on fields alone would say little.

**Alternatives.**
- *The sum alone.* Bitwarden holds 73% of the fields counted, so two more fields lost in AdventureWorks (34 fields) would move
  AdventureWorks by 6 points and the sum by 0.03, too little to show. The promise is the figure a reader quotes; the floors are
  what catch a fall.
- *Floors as shares with some slack.* Fewer changes to the bar, but a small corpus could lose a whole procedure unnoticed.
- *Comparing the bar with `main`'s.* CI checks out one commit, without `main`, so it couldn't tell a lowered bar from a raised
  one. The file holds its own history instead. An entry edited in place, rather than appended, is the one thing that history
  can't show; a test compares the file with `main`'s where the branch left it, and is skipped where git's history isn't there,
  as in CI.
- *Floors that may stay above today's figures.* A gain would leave room for a later loss of the same size to pass.
- *Floors on what isn't typed alone.* A fall that stops reading some procedures, or takes their fields away, leaves no more
  unknown than before, and would pass.

**Reason.** A promise in the documentation is only as good as the test that holds it. With the bar in one file that only grows,
a fall fails until a commit says why, in the place a reviewer reads, and the figures a reader is promised are the ones the
build checks.

**In the code:** `CoverageBar` and `CoverageBarTests` in `tests/Haruspex.Tests/Corpus/`, `tests/corpus/coverage-bar.json`, and
[the corpus README](../../tests/corpus/README.md#the-coverage-bar).
