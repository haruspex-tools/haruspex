# A message shows no string the SQL holds

**Date:** 28 Dec 2026

**Decision.** A message or an unknown's reason that shows SQL shows `'…'` in place of each string literal and `0x…` in place of each binary one, whatever the statement.
The rest is shown as written: names, numbers, the shape of the call. The text is cut to 80 characters after that, never before.

`The table source OPENROWSET('…', '…';'…';'…', '…') AS a is not modelled yet.`

**Context.** A reason quoted the source it was about, and that may hold a password: the login of an `OPENROWSET`, the argument of a call to `sp_addlinkedsrvlogin`, the token in the
address of a `BULK` file. Reasons are printed, kept in CI's logs, and written to the IR and the JSON Schema, which most projects commit. Eighty characters are enough for
`OPENROWSET('MSOLEDBSQL', 'server';'login';'password'`.

**Where it holds.**

- **A string written without quotes** is hidden too: `EXEC dbo.p @password = secret` passes the string `secret`.
- **A `"…"`** is hidden unless the syntax tree says that it is a name, since a setting decides which it is.
- **A syntax error** is the parser's own message, which quotes what it stopped at. A string there is hidden. A missing or extra quote makes words of what a string holds, and a
  missing or extra bracket makes a name of the code and the string in it. So a word is quoted only where neither a string nor a name that holds a quotation mark stands before it or is it,
  and where it isn't after a `=` or in an `EXEC`, or where it is one the language reserves, such as `FROM`. Elsewhere the message gives the parser's error number, and the place as always (`SyntaxErrors`).
  A string written without its quotes anywhere else, as in `PRINT my secret`, reads as a name, and is quoted as one.
- **The address and the headers of a REST call** are read to find the endpoint declared for it. A message says that none matches, or names those that do as the config file
  gives them, and never the address sent, which may hold a key.
- **A crash report** gives each exception's type and stack, and not its message, since .NET's name the value at fault, some without quotation marks: a repeated key is
  "An item with the same key has already been added. Key: …". An error of the file system is the exception: its message says what to put right, and what it quotes is hidden.

**What still holds a string,** because it is what the output is for:

- the SQL of the application's own query files, whole, in the IR and in the module `haruspex.mssql.ts`, which runs it;
- a string a query returns or keeps only equal rows for, which is the value's type;
- an object's description, such as its `MS_Description`, in the comments of the generated code;
- the `CHECK` constraints of a table type, which the IR states as written;
- what a string names: a JSON path and its keys, a key of JSON the SQL writes, such as one given twice to `JSON_OBJECT`, the type given to XML's `value()`, and the file that `haruspex.jsonSchema` or
  `haruspex.results` gives, since a message about it is of no use without its name. Text that isn't a JSON path is hidden, and of text that isn't JSON a message gives the first character, since one that can't be seen, such as `U+00A0`, is what the reader must find;
- the reasons in an IR file given as a baseline, which `check` repeats as the version that wrote the file gave them;
- the lines of SQL that `explain` prints, read again from the source on the machine that has it.

**Text that is compared is whole.** Two aggregates are one where their texts are the same (`AggregateKey`), so a hidden string would make two of them one, and `HAVING` would prove
a column that it says nothing of. For the same reason a query file's `@p IN ('a', 'bb')`, which decides no type, is two uses by where each string is, not by how each is shown
(`ParameterUses`). `FragmentText.Normalised` is that text, `FragmentText.OneLine` the text to show, and a test names the files that may read the first.

**Alternatives.**

- *Hide strings only in the statements known to take a password.* `EXEC dbo.connect @password = '…'` runs a procedure that nobody listed. The next such statement would be found by a leak.
- *Name the construct and show none of its SQL.* The place is given already, but two calls in one statement would read alike, and the names and numbers in them tell a reader which is meant.
- *Warn of a password in the source.* What is one can't be told from the text, and the file isn't haruspex's to judge.

**In the code:** `FragmentText`, `SyntaxErrors`, `CrashReport`; tests in `FragmentTextTests`, `SyntaxErrorsTests` and `HiddenStringTests`, which looks for the strings of an invented project in every output.
