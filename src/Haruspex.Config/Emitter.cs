namespace Haruspex.Config;

/// <summary>What <c>haruspex generate</c> writes beside the IR (<c>"emit"</c>), each from the IR alone or, for the mapping helper, from nothing.</summary>
public enum Emitter
{
    /// <summary>A TypeScript module of Zod schemas, <c>haruspex.zod.ts</c>. The default.</summary>
    Zod,

    /// <summary>A JSON Schema document, <c>haruspex.jsonschema.json</c>.</summary>
    JsonSchema,

    /// <summary>
    /// The database module's functions over the mssql driver, <c>haruspex.mssql.ts</c>, which import the schema module's schemas,
    /// so it needs <see cref="Zod"/> or <see cref="Valibot"/> beside it, and not both.
    /// </summary>
    Mssql,

    /// <summary>
    /// The mapping helper, <c>haruspex.mapping.ts</c>: TypeScript types with which an application's mapper accounts for every key
    /// of a generated row. It is the same for every module and made from nothing in the IR; it works on the types a module
    /// declares, so it needs <see cref="Zod"/>, <see cref="Valibot"/> or <see cref="Types"/> beside it (<c>docs/decisions/0066-a-mapper-accounts-for-every-key-of-a-generated-row.md</c>).
    /// </summary>
    Mapping,

    /// <summary>
    /// A TypeScript module of Valibot schemas, <c>haruspex.valibot.ts</c>, which checks what the Zod module does
    /// (<c>docs/decisions/0197-a-valibot-module-beside-the-zod-one.md</c>).
    /// </summary>
    Valibot,

    /// <summary>
    /// A TypeScript module of types alone, <c>haruspex.types.ts</c>, for a team that checks values with something else or not at
    /// all: each type is the one the Zod module exports, and nothing in it checks a value
    /// (<c>docs/decisions/0205-plain-types-for-teams-that-validate-elsewhere.md</c>).
    /// </summary>
    Types,
}
