# A file of SQL is decoded strictly

**Date:** 23 Dec 2026

**Decision.** Every file of SQL (a script, a query file, a deployment script and what it includes, and a DACPAC's deployment scripts) is
decoded by one reader, `SourceText`. A file that starts with a byte order mark is the UTF-8, UTF-16 or UTF-32 the mark says, and any other
is UTF-8. When any of it isn't, or it holds a NUL character, the run stops with an error that names the file, the line and the column:
[HAR1020](../diagnostics/HAR1020.md), or [HAR1005](../diagnostics/HAR1005.md) for a package's. One run names every such file. No other
method may read a file of SQL, which a test checks in the compiled code (`SourceReadsTests`).

**Context.** .NET's readers put U+FFFD where a byte can't be decoded, and say nothing. In a script saved as Windows-1252, a column named `[café]`
became a property named `caf�`, which no row has, and a `CHECK (kind IN ('thé'))` became a type that refuses the value the
table holds. A query file's text is sent to the server, so a comparison with `'café'` was sent as one with `'caf�'`. A strict encoding given to
.NET's stream reader doesn't help: when the file has a byte order mark, the reader sets it aside for a lenient one.

**NUL.** UTF-16 without its mark can't be told from UTF-8 by decoding alone: when all of it is ASCII, its bytes are valid UTF-8, with a NUL beside
each character. SQL's keywords are ASCII, so such a script always holds a NUL. The parser takes a NUL for white space, so it
usually reports the script as wrong SQL. In a deployment script, which is read for what it changes, it could miss a change.

**What it costs.** A script with a NUL in a string literal, which SQL Server and the parser both keep, is refused. It can be written as `NCHAR(0)`. A
script with an accented letter only in a comment is refused too, though nothing generated depends on it: a reader that let some bytes
through would have to know what each byte is part of before it is decoded.

**What a build does.** `Microsoft.Build.Sql` 2.3.0 builds a project of Windows-1252 scripts without an error, and writes U+FFFD into the package
(observed). That package holds what would be deployed, so haruspex reads it as it is, and refuses the project's own scripts.

**Alternatives.**

- *Guess the code page.* Every byte is a character in Windows-1252 and most are in its relatives, so a wrong guess gives a
  wrong name or value without a word.
- *A setting that names the code page.* It would spare a large repository from converting its files. It adds a setting for each source and baseline, and
  the scripts could still be read one way here and another by their build. It can be added later without changing this.
- *A warning, with what the file defines left unknown.* The file's names aren't known, so nothing in the model could be trusted to be complete.
- *HAR1021's warning for a deployment script*, as for one that can't be found. The file is there, and saving it again mends it.

**Reason.** Generated code claims only what the source says, and a file it can't decode says nothing certain. An error that names each
file and place costs one conversion. A character replaced without a word costs an application that refuses the rows of its own database.
