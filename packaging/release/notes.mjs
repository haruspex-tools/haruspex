// The text of a GitHub Release, from the release's notes in docs/releases. A Release's text is read on GitHub's release page,
// where a link relative to the file means nothing, so each relative link is made absolute at the release's tag; in the
// repository the links stay relative, where MarkdownLinkTests checks that each resolves.
//
//   node packaging/release/notes.mjs <notes, from the repository root> <version>   (prints the body)
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const repository = "https://github.com/haruspex-tools/haruspex";

/**
 * The Release's text: the notes without their first heading, which the Release shows as its title, and each relative link
 * resolved from the notes' folder and pointed at the file at tag `v<version>`. Links inside code are left alone.
 */
export function releaseBody(text, notesPath, version) {
  const folder = path.posix.dirname(notesPath);
  let fenced = false;
  const lines = text.replace(/^# [^\n]*\n\n?/, "").split("\n").map((line) => {
    if (/^\s*```/.test(line)) fenced = !fenced;
    if (fenced || line.trimStart().startsWith("```")) return line;
    // Split on inline code so that a link written as code stays code.
    return line
      .split(/(`[^`]*`)/)
      .map((part, i) =>
        i % 2 === 1
          ? part
          : part.replace(/\]\(([^)\s]+)\)/g, (whole, target) =>
              /^([a-z][a-z0-9+.-]*:|#)/i.test(target)
                ? whole
                : `](${repository}/blob/v${version}/${path.posix.normalize(path.posix.join(folder, target))})`,
            ),
      )
      .join("");
  });
  return lines.join("\n");
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const [notes, version] = process.argv.slice(2);
  try {
    if (!notes || !version) throw new Error("give the notes' path from the repository root and the version");
    process.stdout.write(releaseBody(fs.readFileSync(notes, "utf8"), notes, version));
  } catch (error) {
    console.error(`notes: ${error.message}`);
    process.exitCode = 1;
  }
}
