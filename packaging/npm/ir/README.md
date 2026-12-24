# The haruspex IR, for a backend

This package reads `haruspex.ir.json`, the file in which [haruspex](https://github.com/haruspex-tools/haruspex) writes what a SQL
Server database's procedures return: its intermediate representation (IR). It is for the author of a backend, a program that
writes code from that file, in whatever language the code is wanted.

```js
import fs from "node:fs";
import { readIr } from "@haruspex.tools/ir";

const document = readIr(fs.readFileSync("haruspex.ir.json", "utf8"));
```

It holds:

- **`readIr`**, which checks the whole document, its version first, and throws an `IrFormatError` that says where it is wrong.
  Read the file with it and not with `JSON.parse`, which rounds a bound it can't hold.
- **The types** of everything in a document, generated from the format's JSON Schema.
- **Helpers** for what every backend needs: the walk over a type, the named types in an order a module can declare them, which of
  them refer to themselves, a row as a driver keys it, how many items a result has, and the names a TypeScript module can't use.

`@haruspex.tools/ir/conformance` holds a backend to what SQL Server returned: the recorded results of haruspex's own test databases,
each with its IR, and the function that runs a backend over them and reports what it got wrong. They are most of the package's size.
Two of the databases are cut from Microsoft's samples, under the MIT licence, whose notices are in `licenses/adventure-works.txt` and
`licenses/wide-world-importers.txt`. The package itself is under the Apache License 2.0 (`LICENSE`).

It has no dependency, runs nothing when it is installed and uses nothing of Node's own.
[Writing a backend](https://github.com/haruspex-tools/haruspex/blob/main/docs/writing-a-backend.md) explains how to use it, with
a whole backend in one file, and
[the IR's specification](https://github.com/haruspex-tools/haruspex/blob/main/src/Haruspex.Ir/README.md) what each claim means.
