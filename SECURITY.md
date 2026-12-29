# Security policy

## Reporting a vulnerability

Report a vulnerability privately, through GitHub's private vulnerability reporting: on the repository's **Security** tab,
choose **Report a vulnerability**, or go straight to <https://github.com/haruspex-tools/haruspex/security/advisories/new>. Please
don't open a public issue or pull request for it. Say what an attacker could do, which commit you found it at, and how to
reproduce it, with an invented example where you can rather than a real database's code.

This is a personal project with [no support commitment](SUPPORT.md), so there is no promised response time. A confirmed
vulnerability is fixed in the open once the fix is ready, with a security advisory that credits you unless you would rather
not be named.

## Supported versions

The tool is pre-release and has no released versions yet; the only builds are previews, the npm packages a CI run makes. A
fix goes to the latest commit on `main`, and nowhere else.

## What haruspex touches

As a static analyser, haruspex reads a database's source and writes code, and that is all it does.

- **It reads the files listed here, and no others.** `haruspex generate` and `haruspex check` read a config file, `haruspex.json`:
  each one `--config` names, or with `--all` each one in the folder given and the folders below it, or else the first one in the working
  directory and the folders above it. They read the JSON Schema files it names and those the SQL names (the extended property
  `haruspex.jsonSchema`), the files of declared results the SQL names (`haruspex.results`) and the OpenAPI documents its `services`
  name, each with the files it names in turn, by a `$ref` or as a declared result's schema; the source it is given (a folder of `.sql` files, a `.sqlproj` with the scripts, MSBuild files and
  DACPACs its build would read, or a DACPAC with the packages it refers to, looked for beside it, in the folders the config
  file lists, and at the path recorded when it was built); the application's query files that `queries` names; and, to find a
  referenced DACPAC, the folders the config file lists and the NuGet package folders (`NUGET_PACKAGES`, `.nuget/packages` in
  your home folder, or the project's `RestorePackagesPath`). Given a baseline, they read it too: an IR file, or a source as
  above. Both also read the files already in the output folder, to compare with them or to say what changed. `haruspex explain`
  reads the IR file, the config file, found the same way, with the JSON Schema files it names, and the lines of SQL the IR refers to. `haruspex init` looks through the folders below the
  working directory, four deep, for the database, and reads the one it finds to list its schemas.
- **It never connects to a database.** It needs no credentials and reads no data
  ([decision 0001](docs/decisions/0001-infer-from-source-never-a-live-database.md)).
- **It opens one kind of network connection, to fetch an OpenAPI document of a service the config file declares.** Where a service's
  `openapi` is a URL, `generate` and `check` fetch that document. Where a `$ref` in a service's document, or in one it refers to, is
  a URL, they fetch that too, though the document that holds it is a local file. Both happen on every run
  ([decision 0156](docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md)). `explain` and `init`
  fetch nothing.
  - A fetch is over `https`, to any host, or over `http` to this machine only. It sends no credentials or cookies to the service,
    follows no redirect and stops after 30 seconds.
  - A fetch over `https` goes through the proxy the environment or the system names, if any (`HTTPS_PROXY`, for example), as
    other programs' do. One over `http` never does, so it stays on this machine.
  - Whoever writes the document, not only whoever writes the config file, chooses hosts: a `$ref` may name any `https` URL. Name a
    document, by URL or by a copy of it, only where you trust its author with that.
  - To keep a run off the network, name a copy of the document beside the config file, and see that no `$ref` in it, or in a
    file it refers to, is a URL.
- **It follows no path to a share that you didn't name.** A path a DACPAC records for a package it refers to is never followed
  when it names a share or a device (`\\server\share\…`, `//server/share/…`, `\\?\…`, `\\.\…`, `\??\…`), since on Windows
  looking for a file there contacts that server; the warning that the package isn't found says so. Nor is such a path in a `$ref` of a
  JSON Schema or a local OpenAPI document, in an extended property that names a file, or in a results file that names its schema: each is refused, saying so. Any other path haruspex
  reads, whether a package recorded it or you gave it on the command line or in a config file, is read through whatever the
  file system puts behind it: a recorded `Z:\build\…` on a mapped network drive is read from that drive, and a share you name
  yourself is read from the share.
- **It runs nothing it reads.** No SQL is executed, a project file is evaluated by haruspex itself without MSBuild (so no
  task or property function in it runs), and the binary starts no process. The npm package's launcher starts one: the
  haruspex binary from the platform package installed beside it, with the arguments it was given and no shell. Neither npm
  package has an install script.
- **It writes only what it is asked for.** `generate` writes to its output folder, `out` in the config file or `--out`:
  `haruspex.ir.json`, beside it the files `emit` names (`haruspex.zod.ts`, `haruspex.valibot.ts`, `haruspex.types.ts`,
  `haruspex.jsonschema.json`, `haruspex.mssql.ts` and `haruspex.mapping.ts`), in folders below it where the output is split,
  and `haruspex.files.json`, the list of them. Each is first written to a temporary file in that folder and then moved into
  place. It removes a file the last run's list names that this run doesn't write, and no other. It creates the folder if it
  isn't there, and writes nothing when the input, the command line or the config file has an error. A run stopped while it
  writes can leave its temporary files in that folder, as [the command line's
  README](src/Haruspex.Cli/README.md#what-it-guarantees) says. `check` and `explain` write no file. `init` writes one,
  `haruspex.json` in the working directory, and never over one that is there. The report goes to standard output and standard
  error, in every `--format`.
- **It doesn't show what your SQL's strings hold**, since one may be a password. A message, a report, a reason in the IR or
  the JSON Schema, and a crash report show `'…'` in place of a string literal, and `0x…` in place of a binary one
  ([decision 0267](docs/decisions/0267-a-message-shows-no-string-the-sql-holds.md)). Some output holds a string because that is what it
  is for:
  - **A query file's SQL is written out whole**, in `haruspex.ir.json` and `haruspex.mssql.ts`, which runs it. So a password in a query file,
    such as the login of an `OPENROWSET`, is in the files you commit, and in the application's code. Keep it in the database instead, in a
    linked server or a credential.
  - A string that a procedure or a query file returns, or keeps only the equal rows for, is the value's type, in every generated file.
  - A description, such as an object's `MS_Description`, is in the comments of the generated code.
  - A `CHECK` constraint of a table type is in the IR as written.
  - `haruspex explain` prints lines of the source.
  - What a string names is shown as a name is: a JSON path and the keys in it, a key of JSON that the SQL writes, the type given to XML's
    `value()`, and the file that `haruspex.jsonSchema` or `haruspex.results` gives. Where text isn't JSON, a message may give its first character.
  - `check --baseline` with an IR file repeats the reasons in it, so a file that a version before this rule wrote may show a string.

  Names, numbers and comments aren't hidden where one is shown: a password written as one can be, and so can one written without its quotation marks.

The tests are another matter: the differential tests deploy fixtures to a SQL Server you name, as
[CONTRIBUTING.md](CONTRIBUTING.md#differential-tests-against-sql-server) explains, and some tests run Node.js and npm. None of
that is part of the tool.

So a vulnerability is anything that breaks one of the statements above: for example, a project, DACPAC or config file that
makes haruspex write outside its output folder, read files beyond those listed, or run code. The generated code counts too:
SQL whose names or comments make a generated module do something other than what it is for is a vulnerability, such as code
injected through an identifier, a schema that accepts what its type doesn't, or a function in `haruspex.mssql.ts` that sends
anything but the procedure or query file it is named for, with the parameters it checked.
