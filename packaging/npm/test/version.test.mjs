import { test } from "node:test";
import assert from "node:assert/strict";
import { previewVersion, releaseVersion, builtFrom } from "../version.mjs";

const commit = "250ced9cf25efd9ec2e16ef8097da6b11961ec92";

// semver.org's own pattern for a version, which npm refuses a package.json without.
const semver =
  /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-((?:0|[1-9]\d*|\d*[a-zA-Z-][0-9a-zA-Z-]*)(?:\.(?:0|[1-9]\d*|\d*[a-zA-Z-][0-9a-zA-Z-]*))*))?(?:\+([0-9a-zA-Z-]+(?:\.[0-9a-zA-Z-]+)*))?$/;

test("a preview's version names the commit it was built from", () => {
  assert.equal(previewVersion(commit), "0.0.0-preview-250ced9c");
});

test("a commit of digits alone with a leading zero still gives a valid version", () => {
  // As a dot-separated identifier, 01234567 would be a number with a leading zero, which semver forbids.
  const version = previewVersion("0123456789012345678901234567890123456789");
  assert.equal(version, "0.0.0-preview-01234567");
  assert.match(version, semver);
  assert.match(previewVersion(commit), semver);
});

test("only a full commit hash makes a version", () => {
  for (const bad of ["250ced9c", "HEAD", `${commit}\n`, commit.toUpperCase(), ""]) {
    assert.throws(() => previewVersion(bad), /40/, JSON.stringify(bad));
  }
});

test("a binary is built from the commit its version string names, at the packages' version", () => {
  const bytes = Buffer.from(`\0\0..10.0.15+8e0f8ed2312954727f8919d7d1c2f78b483b4ee7\0\0${previewVersion(commit)}+${commit}\0`);
  assert.equal(builtFrom(bytes, commit), true);
  assert.equal(builtFrom(bytes, "8e0f8ed2312954727f8919d7d1c2f78b483b4ee8"), false);
  assert.equal(builtFrom(Buffer.from(commit), commit), false, "the hash alone, without the + of a version, is not enough");
});

test("a binary whose version isn't the packages' is refused, though it names the commit", () => {
  // What the binary said before its version was the preview's: --version and the package disagreed.
  assert.equal(builtFrom(Buffer.from(`\0 0.1.0-dev+${commit}\0`), commit), false);
});

// A release's packages carry the tag's version, and its binary says that version and the commit: `0.1.0+<commit>`.

test("a release's version is a plain major.minor.patch", () => {
  for (const good of ["0.1.0", "1.0.0", "0.10.2", "12.0.31"]) assert.equal(releaseVersion(good), good);
});

test("a release's version with a pre-release suffix, build metadata, a leading zero or a v is refused", () => {
  // A pre-release would sort below the release it names and install for no range that names the release itself; the build
  // (Haruspex.Cli.csproj) refuses a suffix on a release too, so the binary could never say it.
  for (const bad of ["0.1.0-rc.1", "0.1.0+abc", "v0.1.0", "0.1", "0.01.0", "01.1.0", "0.1.0 ", "", "0.0.0-preview"]) {
    assert.throws(() => releaseVersion(bad), /major\.minor\.patch/, JSON.stringify(bad));
  }
});

test("0.0.0 is the preview's and never a release's", () => {
  assert.throws(() => releaseVersion("0.0.0"), /0\.0\.0/);
});

test("a release's binary is built from the commit at the release's version", () => {
  const bytes = Buffer.from(`\0\0..10.0.15+8e0f8ed2312954727f8919d7d1c2f78b483b4ee7\0\x2e0.1.0+${commit}\0`);
  assert.equal(builtFrom(bytes, commit, "0.1.0"), true);
  assert.equal(builtFrom(bytes, commit, "0.2.0"), false, "another version");
  assert.equal(builtFrom(bytes, "8e0f8ed2312954727f8919d7d1c2f78b483b4ee8", "0.1.0"), false, "another commit");
});

test("a preview's binary is refused for a release, and a release's for a preview", () => {
  const preview = Buffer.from(`\0?${previewVersion(commit)}+${commit}\0`);
  const release = Buffer.from(`\0.0.1.0+${commit}\0`);
  assert.equal(builtFrom(preview, commit, "0.1.0"), false);
  assert.equal(builtFrom(release, commit), false);
  assert.equal(builtFrom(preview, commit), true);
});

test("a release's version found inside a longer one is not the release's", () => {
  // 10.1.0 ends in 0.1.0. In the binary, the version is a UTF-8 string after its length's encoding, so that byte may be any
  // value; but the byte before 0.1.0 inside 10.1.0 is a digit and not that length.
  const longer = Buffer.from(`\0\x2f10.1.0+${commit}\0`);
  assert.equal(builtFrom(longer, commit, "0.1.0"), false);
  assert.equal(builtFrom(longer, commit, "10.1.0"), true);
  // A length byte that happens to be a digit is still the length: "10.10.0+<commit>" is 48 bytes, "0".
  assert.equal(builtFrom(Buffer.from(`\0\x3010.10.0+${commit}\0`), commit, "10.10.0"), true);
  // And as a Native AOT binary encodes it, twice the length: 92 before the 46 bytes of 0.1.0+<commit>.
  assert.equal(builtFrom(Buffer.from(`\0\x5c0.1.0+${commit}\0`), commit, "0.1.0"), true);
});
