# Haruspex.Yaml

Reads a YAML document into JSON text, by YAML 1.2's core schema, and does nothing else. It is the one place haruspex reads YAML,
for a service's OpenAPI document written in it
([decision 0156](../../docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md)). The config
layer reads the JSON it gives as it reads a JSON document, so nothing past this layer knows the document was YAML. JSON is
preferred: every other input (the config file, schema files, `unlisted`) is JSON only. It is the only project that refers to
YamlDotNet (`ArchitectureTests`), and uses only its parser's events, never its object mapping, which reflects.

## How data flows through it

The parser's events build a tree, each anchor's node kept for the aliases that name it, and the tree is written as JSON, an
alias written out where it stands.

```mermaid
flowchart LR
    bytes["YAML bytes"] --> parser["YamlDotNet's parser: events"]
    parser --> composer["YamlDocumentReader: a tree, plain scalars typed by the core schema"]
    composer --> json["YamlReading: JSON text, or the problem and where"]
```

## Example

```csharp
var reading = Haruspex.Yaml.YamlDocumentReader.Read(System.Text.Encoding.UTF8.GetBytes("openapi: 3.1.0\nversion: 1\nflag: yes\n"));
Console.WriteLine(reading.Json);   // {"openapi":"3.1.0","version":1,"flag":"yes"}
```

## What it guarantees

- **One document's JSON, or a problem**, never both, the problem naming the line and column where it has one.
- **A plain scalar typed by YAML 1.2's core schema**: null, a boolean, an integer (decimal, `0o`, `0x`) or a float is a number,
  anything else a string, so `yes` and `on` are strings and `0123` is 123, as any YAML 1.2 reader gives them. A number is
  written as JSON writes one, without a leading zero. A quoted or block scalar is a string, and a key is its text.
- **Refused, never guessed**: a key twice in a mapping, a tag other than the core schema's, a key that isn't a scalar, more than
  one document or none, an alias inside the node its anchor names or to no anchor, `.inf` and `.nan`, and aliases that write
  out to more than `YamlDocumentReader.MostNodes` nodes.

## What it deliberately doesn't do

- **No meaning**: it doesn't know OpenAPI, JSON Schema or the config file; the config layer reads the JSON.
- **No YAML 1.1**: no merge keys (`<<` is a key like any other), no sexagesimal or `yes` booleans.
- **No files and no network**: it reads the bytes it is given.

How haruspex works, layer by layer, is in [the guide](../../docs/internals/README.md). Tested in `YamlDocumentReaderTests`.
