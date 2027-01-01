# The site at haruspex.tools

The site at `https://haruspex.tools` serves every address haruspex writes into a file it doesn't own: the schema a config file
names in `$schema`, the schema each JSON report names, the IR schemas' `$id`, the pages a diagnostic, a reason and the command's
help link to, and SARIF's `informationUri`. Each is built in the code from one constant, `HaruspexSite`
(`src/Haruspex.Ir/HaruspexSite.cs`), so none of them names the repository's host, and the repository can move without one
changing ([decision 0121](../docs/decisions/0121-every-address-haruspex-writes-is-served-from-haruspex-tools.md)).

## What it serves

| Address | What answers it |
|---|---|
| `/` | A page that leads to the repository. |
| `/schemas/main/haruspex.schema.json`, `/schemas/main/haruspex.output.schema.json`, `/schemas/main/haruspex.explain.schema.json`, `/schemas/main/haruspex.graph.schema.json`, `/schemas/main/haruspex.files.schema.json` | `schemas/*.json` on `main`: what a preview build names, and the files list's schema, which no file names but its `$id` gives. |
| `/schemas/v1.2.3/haruspex.schema.json`, and the report's, `explain`'s and `graph`'s | The same files as the tag `v1.2.3` holds them, but for the `$id`, which is this address: what that release names. |
| `/schemas/ir/0.41.schema.json` | Each IR schema in `schemas/ir` on `main`, and any a release tag holds that `main` no longer does (the newest such tag's). |
| `/diagnostics/`, `/diagnostics/HAR2009` | A page that leads to `docs/diagnostics/README.md` or `docs/diagnostics/HAR2009.md` on `main`, on GitHub. |
| `/reasons/`, `/reasons/count-overflow` | A page that leads to `docs/reasons/README.md` or `docs/reasons/count-overflow.md` on `main`. |
| `/docs/`, `/docs/configuration` | A page that leads to `docs/README.md` or `docs/configuration.md` on `main`. |

A release writes these addresses into its users' files, so none of them stops answering when `main` moves on. A page that
`main` no longer holds (a renamed `docs/configuration.md`, say) leads to the page at the newest release tag that holds it, as an
IR schema `main` dropped is still served from the newest release that holds it.

Each schema's `$id` is the address that serves it, so a validator that keeps schemas by `$id` never takes one release's for
another's or for `main`'s. The repository's files name `main`'s address, at a tag too, and the build writes the release's own in
its place ([`schema-id.mjs`](schema-id.mjs)); no other byte changes. A tag's file may also name the release's address already.

The schemas are served as files, so an editor that fetches one gets JSON. The pages are Markdown on GitHub, where they are
written and reviewed. The site leads to them rather than rendering them, which needs no renderer and no second copy, and
leaves their addresses free to be served by pages of the site's own later.
GitHub Pages can't answer with a redirect, so each address of a page is a folder whose `index.html` sends the reader on at once
(`<meta http-equiv="refresh">`), names the page as canonical, and links it. Pages answers `/diagnostics/HAR2009` by sending the
reader to `/diagnostics/HAR2009/`, which serves that file.

`SiteTests` holds the site to the code: built from a copy of the repository tagged `v1.2.3`, it serves exactly the addresses
`HaruspexSite` names, each address the command writes in a preview and in a release, each schema as the repository holds it but for a release's `$id`,
and each page leads to a file of the repository. The script's own tests are in `test/`, run by Node's test runner from the
unit suite.

## How it is built and deployed

```sh
node site/build.mjs <checkout> <out>
```

builds the whole site from a clone whose working tree is `main` and which holds the release tags, into a new folder. It runs
offline: it reads the working tree, and each tag through git. It refuses a shallow clone, which may lack the tags: a site
built without them would take every release's schemas offline. A tag is a release's when it is `v` and a version with no
suffix, as the release build requires ([packaging/npm](../packaging/npm/README.md#a-release)); any other is passed over.

It also refuses a schema whose `$id` is neither of those it may have, naming the file, the tag and the `$id`. The run then
deploys nothing and the last deployment stays up. A tag can't be edited and every build reads every tag, so no later run would
deploy either until `schema-id.mjs` on `main` accepts what the tag holds; a new release alone doesn't mend it. `SiteTests` makes this
build from the repository's own schemas, the IR's included, on every commit, so a wrong `$id` fails there before it is tagged.

The workflow `.github/workflows/site.yml` runs it on every push to `main`, on every tag `v*`, and by hand, and deploys the result
to GitHub Pages from `main` and from tags only. It always checks out `main` with its whole history, whatever started it, so a
tag's run deploys `main`'s site with the tag's schemas in it. A deployment replaces the whole site and nothing is kept from an
earlier one, so the site is always what the repository holds. A lost or broken site is mended by running the workflow again:

```sh
gh workflow run Site --repo haruspex-tools/haruspex --ref main
```

## Setting it up

Once, by the maintainer, in the haruspex-tools organisation and at the domain's DNS:

1. Verify `haruspex.tools` for the organisation (its settings, Pages, "Add a domain"), with the DNS `TXT` record GitHub gives.
   A verified domain can't be taken by another account's Pages site.
2. Point the domain's apex at GitHub Pages: its `A` and `AAAA` records, from GitHub's documentation on the day.
3. In the repository's settings, Pages: source "GitHub Actions", custom domain `haruspex.tools`, and "Enforce HTTPS" once the
   certificate is issued.
4. In the repository's settings, Environments, `github-pages`: allow deployments from tags `v*` as well as from `main`, or a
   release's run will be refused.
