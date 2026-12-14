# A backend is held to rows recorded from SQL Server

**Date:** 14 Dec 2026

**Decision.** The rows SQL Server returns for each fixture's runs are committed beside the IR
([the fixtures' README](../../tests/fixtures/README.md#the-rows-sql-server-returned)), and the IR package ships them with a runner,
`@haruspex.tools/ir/conformance`. A backend must accept each result and keep its keys, and must refuse two kinds of value made from
them that the IR excludes: a null where none can be, and an always-present key left out.

**Context.** The differential tests hold haruspex's own emitters to a real server. A backend written elsewhere
([decision 0206](0206-a-backend-in-any-language-reads-the-ir-through-a-package.md)) had nothing but the specification, and the
mistakes that matter are about values: how a driver hands over a `bigint`, or which column was null.

**The rows are claims the server makes.** Only `RecordedRowsTests` writes them, from the server's answers, and it fails when the
server answers otherwise. A run whose answer isn't the same each time is left out by name, with the reason. Two runs that agree don't
show that a value is stable, so the reasons come from reading the SQL: an `IDENTITY` value agreed twice, and depends on which tests
ran before it.

**The form belongs to no driver.** A value is kept as the server writes it in JSON, with the column's SQL type, and the kit works out
what the `mssql` driver would hand over. A test calls each procedure through that driver and compares the two. XML is written by the
server too, since SqlClient, which reads the rows, rewrites it. A `float` is the
exception: `FOR JSON` writes 16 digits, and two fixtures hold a value that needs 17, so the server's lossless form is kept instead.

**A refusal the kit asks for must be right.** A broken value is sent only where nothing the IR allows could be it. In a union, a row
without a key of one variant may be a row of another, so the value is tried against them all, and one that may fit is not sent. The
variants share paths, so each variant's claims are broken in rows of its own: broken once a path, the later variants' went unsent.

**A value handed back is compared as far as its form allows.** A check may turn a string into a `Date` or a null into `undefined`,
so only a value in the form it was given, or a number in any form, can be called another one. What a string holds is left alone: a
check may well trim it or change its case, and the kit can't tell that from a mistake.

**What a target can't express is said, not assumed.** The backend gives a reason for a value it lets by, and the report prints each
place. The first use found one in haruspex's own output: Valibot's `object` takes a list for an object, so a union of a list and an
object with no required key lets a broken list through as the object.

**Alternatives.**

- *The cases fetched when the kit runs.* The package would be 183 kB smaller to download, and a run would need the network and the
  right version. Shipped with the IR they were made from, the two can't differ.
- *The cases committed again in the package's folder.* A second copy could differ from the first.
- *Values past a bound, a length or a value set sent too.* Many targets widen those on purpose, as the Zod module does for a wide
  decimal in a rowset, so most of a report would be reasons. The page says they aren't checked.
- *The kit failing on anything accepted that the IR excludes.* A target that can't express one claim could then never pass, and its
  author would stop running the kit.
