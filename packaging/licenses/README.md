# The licences that go with the binary

The native binary that CI builds (Native AOT, in the `native` job) is more than haruspex. It contains the .NET runtime,
with the third-party components the runtime's own notices list, and the libraries the command uses: ScriptDom, which
parses T-SQL, System.CommandLine, which reads the command's arguments, YamlDotNet, which parses a service's OpenAPI
document written in YAML, and Corvus.Text.Json's validator, which checks each file the command writes against its schema,
with the two libraries it brings, Corvus.Regex.Ecma262 and NodaTime. Each is under a licence that asks for its
copyright notice and licence text to go with every copy, so every copy of the binary carries them: the `native` job's
artifact and each platform's npm package hold a `licenses` folder beside the binary, and haruspex's own `LICENSE`.

That folder has one folder per package, named as NuGet names a package's folder, `<id>.<version>`:

| Folder | Holds | From |
|---|---|---|
| `Microsoft.NETCore.App.Runtime.NativeAOT.<rid>.<version>` | the .NET runtime's `LICENSE.TXT` and `THIRD-PARTY-NOTICES.TXT` | the runtime pack the publish linked, copied at publish |
| `runtime.<rid>.Microsoft.DotNet.ILCompiler.<version>` | the AOT compiler's `THIRD-PARTY-NOTICES.TXT` | the compiler package the publish used, copied at publish |
| `Microsoft.SqlServer.TransactSql.ScriptDom.180.140.0` | `LICENSE` and `NOTICE.txt` | this folder |
| `System.CommandLine.2.0.14` | `LICENSE.txt` | this folder |
| `YamlDotNet.18.1.0` | `LICENSE.txt` | this folder |
| `Corvus.Text.Json.5.8.12` | `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt` | this folder |
| `Corvus.Text.Json.Validator.5.8.12` | `LICENSE.txt` | this folder |
| `Corvus.Regex.Ecma262.1.0.15` | `LICENSE.txt` | this folder |
| `NodaTime.3.3.1` | `LICENSE.txt` and `NOTICE.txt` | this folder |

The .NET packages carry their licence files, so the publish copies them from the packages it restored
(a target in `src/Haruspex.Cli/Haruspex.Cli.csproj`), and they can't drift from the runtime that was linked.
The compiler's notices are the runtime's, word for word today; both are kept, since they are two packages' notices and
could part.

## The libraries' texts

The libraries' packages name their licence only as an expression (`MIT`, `Apache-2.0`) and hold no licence file, so their
texts are committed here, taken byte for byte from the upstream repositories:

- **ScriptDom 180.140.0**: `LICENSE` and `NOTICE.txt` (the notice for the parser generator whose code ScriptDom's parser
  incorporates) from [microsoft/SqlScriptDOM](https://github.com/microsoft/SqlScriptDOM) at commit `3ea69b6fc1ed76b63eca6df868f3d1347b92e9fb`
  (`main` on 22 Nov 2026). The package names commit `9286938f832f746ae50ca5f5a7b6bcc2c89aa465` as its source, which the
  public repository doesn't hold, so the files come from the public `main`. Neither has changed there since before
  180.140.0: `LICENSE` last changed in commit `6384406f` (29 Sep 2022) and `NOTICE.txt` in `84926d40` (24 Apr 2023).
- **System.CommandLine 2.0.14**: `src/command-line-api/LICENSE.md` from [dotnet/dotnet](https://github.com/dotnet/dotnet)
  at commit `0427b9abbead3fa64c6655eb4290c537397131fa`, the commit the package names as its source. It is saved as
  `LICENSE.txt`, so that the prose checks, which read the repository's Markdown, leave Microsoft's text alone.
- **YamlDotNet 18.1.0**: `LICENSE.txt` from [YamlDotNet's repository](https://github.com/aaubry/YamlDotNet) at commit
  `748334a8fa7c227740018b284b71ad95cc6b7fc7`, the commit the package names as its source.
- **Corvus.Text.Json 5.8.12 and Corvus.Text.Json.Validator 5.8.12**: `LICENSE` from
  [corvus-dotnet/Corvus.JsonSchema](https://github.com/corvus-dotnet/Corvus.JsonSchema) at commit
  `d1cc55ff066ed5234b53031159fdb4573432f027`, the commit both packages name as their source, saved as `LICENSE.txt` in each
  package's folder. The Apache License's text holds no copyright line; the packages name theirs as "Copyright (c) Endjin
  Limited 2023". Corvus.Text.Json's `THIRD-PARTY-NOTICES.txt` is the one its package holds, copied from it as it is: it gives
  the Unicode License V3 of the Unicode data compiled into that assembly.
- **Corvus.Regex.Ecma262 1.0.15**: `LICENSE` from [corvus-dotnet/Corvus.Regex.Ecma262](https://github.com/corvus-dotnet/Corvus.Regex.Ecma262)
  at commit `b76d5073a0e538c3c99720685d6e40ca3f836c02`, the commit the package names, saved as `LICENSE.txt`.
- **NodaTime 3.3.1**: `LICENSE.txt` and `NOTICE.txt` from [NodaTime's repository](https://github.com/nodatime/nodatime) at commit
  `832acdf7e040478d0a2105f577884c97cb245d10`, the commit the package names. The Apache License asks for a project's
  `NOTICE` to go with every copy, so it does.

## When a dependency changes

The test `The_committed_licenses_are_those_of_the_packages_the_command_ships`
(`tests/Haruspex.Tests/Packaging/LicenseTests.cs`) reads the packages the command depends on from its lock file
(`src/Haruspex.Cli/packages.lock.json`) and fails unless this folder has a folder for each, at its locked version, and
none besides. So a new version of any of these libraries, or a new package, fails it until its licence is
fetched from upstream again and this page says where from. The .NET folders follow the SDK by themselves.

The pack script (`packaging/npm/pack.mjs`) refuses a binary whose folder doesn't hold `LICENSE` and every one of these
licences, so a platform's npm package can't be made without them, in CI or by hand.
