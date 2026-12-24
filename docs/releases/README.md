# Release notes

One file per release, `<version>.md`, written before the release's tag is pushed: the release workflow refuses a tag whose
notes aren't here, and uses them as the GitHub Release's text, with each relative link made absolute at the tag
([`notes.mjs`](../../packaging/release/notes.mjs)). Each says what haruspex is, how to install it, what the release does and
doesn't do, and the IR version it writes, in claims no stronger than the rest of the documentation makes.

Each has a "Type changes" section, which the workflow refuses a release without: every rule that changed what haruspex claims,
which way, why, and an invented example, as [what an upgrade can change](../versioning.md#how-you-find-out) promises. A release
with no such change says so there. What a project has to do to move to the release goes in its row of
[the upgrade guide](../upgrading.md#what-each-release-changes).

| Release | Notes | |
|---|---|---|
| 0.1.0 | [0.1.0.md](0.1.0.md) | not yet released |
