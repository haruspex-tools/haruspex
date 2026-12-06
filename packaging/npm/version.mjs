// The version of a preview's or a release's packages, and the check that a binary was built from the commit and says that
// version.

/**
 * The version every package of a preview carries: 0.0.0, so that any release sorts above it, and the commit's first eight
 * hex digits joined to "preview" by a hyphen. A hyphen rather than a dot keeps it one identifier, never a number: semver
 * compares a numeric identifier as a number and forbids its leading zero, so "preview.01234567" would not be a version.
 */
export function previewVersion(commit) {
  checkCommit(commit);
  return `0.0.0-preview-${commit.slice(0, 8)}`;
}

/**
 * The version every package of a release carries: the tag's, given without its `v`. Only a plain `major.minor.patch` is a
 * release, as the build insists (a release has no suffix, Haruspex.Cli.csproj): a pre-release such as `0.1.0-rc.1` would be
 * a version the binary could never say. 0.0.0 is the preview's, below every release.
 */
export function releaseVersion(version) {
  if (typeof version !== "string" || !/^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/.test(version)) {
    throw new Error(`a release's version is a plain major.minor.patch, such as 0.1.0, not ${JSON.stringify(version)}`);
  }
  if (version === "0.0.0") throw new Error("0.0.0 is a preview's version, and never a release's");
  return version;
}

/**
 * Whether a binary was built from a commit, and so says the version its packages carry: the release's when `release` is
 * given, and otherwise the preview's that the commit names. The build stamps haruspex's informational version into the
 * binary as text: the version, then a `+` and the whole commit (`0.1.0+250ced9c…`, or `0.0.0-preview-250ced9c+250ced9c…`,
 * Directory.Build.props). So the binary's `--version` and the packages' version agree, and a binary stamped with any other
 * version, or another commit, is refused; a preview's binary is never a release's, nor a release's a preview's. The
 * runtime's and libraries' versions are stamped the same way, each with its own repository's commit, which never matches
 * haruspex's.
 */
export function builtFrom(bytes, commit, release) {
  checkCommit(commit);
  const version = release === undefined ? previewVersion(commit) : releaseVersion(release);
  const stamp = Buffer.from(`${version}+${commit}`, "latin1");
  for (let at = bytes.indexOf(stamp); at >= 0; at = bytes.indexOf(stamp, at + 1)) {
    if (standsAlone(bytes, at, stamp.length)) return true;
  }
  return false;
}

/**
 * Whether the stamp found at `at` is the whole version, not the end of a longer one: `0.1.0+<commit>` is inside
 * `10.1.0+<commit>`. The version is stored as a UTF-8 string after its length, so the byte before it is that length's
 * encoding, which may be any value: the length itself in an assembly's metadata (ECMA-335, II.23.3), and twice it in a Native
 * AOT binary (observed: 92 before the 46 bytes of `0.1.0+<commit>` in a linux-x64 release, 6 Dec 2026). A stamp is at least
 * 46 bytes, so twice its length is never a digit, and the length itself is allowed; any other digit before it is the end of
 * a longer version.
 */
function standsAlone(bytes, at, length) {
  if (at === 0) return true;
  const before = bytes[at - 1];
  const digit = before >= 0x30 && before <= 0x39;
  return !digit || before === length;
}

function checkCommit(commit) {
  if (!/^[0-9a-f]{40}$/.test(commit)) {
    throw new Error(`expected a commit as 40 lowercase hex digits, not ${JSON.stringify(commit)}`);
  }
}
