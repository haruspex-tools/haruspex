namespace Haruspex.Emit.TypeScript.Printing;

/// <summary>
/// The helpers a generated schema module defines where its schemas need them, written alike whichever library checks the values:
/// they are plain TypeScript, and name no library. Each printer appends the ones its module uses.
/// </summary>
internal static class TypeScriptHelpers
{
    /// <summary>
    /// JSON text with every UTF-16 code unit past U+007F in a string value written as a JSON escape, and keys as written: a path never
    /// finds a key written as an escape (observed by ann3-review), so a key the code page holds must arrive as itself, and one it
    /// lacks folds, which the reads allow for (<c>CodePageText</c>). Every string token is matched from the left, so each match starts at a real
    /// opening quote, and in <c>JSON.stringify</c>'s output one followed by <c>:</c> is a key and any other a value. It leaves no unit below U+0020, so the class of every unit but U+0020 to U+007F is
    /// those past U+007F, and a regular expression without the <c>u</c> flag matches each unit: a character outside the Basic
    /// Multilingual Plane becomes the escapes of its two surrogates, which the server reads back as the character (observed:
    /// <c>CodePageObservationTests</c>, <c>MssqlFunctionTests</c>).
    /// </summary>
    public const string EscapedJson = "JSON.stringify(value).replace(/\"(?:[^\"\\\\]|\\\\.)*\"(:?)/g, (s: string, key: string) => key === \":\" ? s : s.replace(/[^ -\\x7f]/g, (c) => \"\\\\u\" + c.charCodeAt(0).toString(16).padStart(4, \"0\")))";

    /// <summary>
    /// A canonical value set's mapping (a schema's <c>Canonical</c> expression), by a fold as the IR README defines its canonical
    /// form: a value becomes the item whose canonical form it has, the first (the ordinally least, as the items are written) where
    /// two share one; any other is left as it is, for the enum to refuse. Each UTF-16 code unit is looked at alone, as the IR's fold
    /// is.
    /// </summary>
    /// <remarks>
    /// It names no type: a fold's shape is written out, its classes as pairs of a name and its characters, so neither a name of its
    /// own (<c>Fold</c>) nor a global generic (<c>Record</c>, <c>Map</c>) can be taken from it by a procedure or type the module
    /// declares under that name, which a type alias of the same name would shadow (<c>EmitCheckTests</c> compiles such a module). Its values, <c>canonicalOf</c>
    /// and <c>folds</c>, can't clash with a declaration's names, which are types and <c>…Schema</c> constants.
    /// </remarks>
    public const string CanonicalHelper = $$"""

        // A value set's canonical form, by a fold the IR gives for a column's collation: drop the characters it ignores, put each
        // class's name for its characters, keep the rest, then drop trailing spaces. A value maps to the first item whose canonical
        // form it has; any other value is left as it is, for the enum to refuse.
        const canonicalOf = (
          fold: { readonly ignored: string; readonly classes: readonly (readonly [string, string])[] },
          items: readonly string[],
        ): ((value: unknown) => unknown) => {
          const formOf = (value: string): string => {
            let form = ''
            for (let i = 0; i < value.length; i++) {
              const unit = value.charAt(i)
              if (fold.ignored.includes(unit)) continue
              form += fold.classes.find(([, units]) => units.includes(unit))?.[0] ?? unit
            }
            return form.replace(/ +$/, '')
          }
          const forms = items.map(formOf)
          return (value: unknown) => (typeof value === 'string' ? (items[forms.indexOf(formOf(value))] ?? value) : value)
        }

        """;

    /// <summary>
    /// The step check's helper (a schema's <c>MultipleOfStep</c> expression): whether the text <c>JSON.stringify</c> writes of a number,
    /// which <c>String</c> writes alike, is a multiple of a step, exactly. The text is read as a whole number and a power of ten, and
    /// both it and the step are scaled to the lesser power, so the question is whether one whole number divides another, which a
    /// <c>bigint</c> answers exactly. Why: docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md.
    /// </summary>
    public const string MultipleOfHelper = $$"""

        // Whether the number JSON.stringify writes for a value is a multiple of digits * 10 ** exponent, exactly: the text's digits and
        // exponent are read as whole numbers, so nothing is rounded.
        const {{TypeScriptModuleNames.MultipleOfHelperName}} = (value: number, digits: bigint, exponent: number): boolean => {
          const parts = /^-?(\d+)(?:\.(\d+))?(?:e([+-]\d+))?$/.exec(String(value))
          if (parts === null) return false
          const fraction = parts[2] ?? ''
          const units = BigInt((parts[1] ?? '') + fraction)
          const power = Number(parts[3] ?? '0') - fraction.length
          return power >= exponent
            ? (units * 10n ** BigInt(power - exponent)) % digits === 0n
            : units % (digits * 10n ** BigInt(exponent - power)) === 0n
        }

        """;

    /// <summary>
    /// The <c>json</c> type's helper (a schema's <c>JsonTypeKeeps</c> expression): the first number in JSON text whose value SQL Server's
    /// <c>json</c> type would not keep, said, or <c>undefined</c> when it keeps every one. Each string token is matched from the left, so
    /// each match starts at a real opening quote, and a number inside a string or a key is never read as one. The type keeps a number
    /// written without an exponent as written; one written with an exponent it reads as a double and keeps rounded half away from zero
    /// to 10 decimal places, refusing one 10^28 or more in size (error 1007), observed: <c>JsonTypeNumberObservationTests</c>. On the
    /// text <c>JSON.stringify</c> writes, whose exponent is negative only below 1e-6 and positive only from 1e21, that keeps the
    /// double's value exactly where a negative exponent's number has at most 10 decimal places, and a positive one's is at most the
    /// double 1e28 in size, the largest below 10^28. Why: docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md.
    /// </summary>
    public const string JsonTypeHelper = $$"""

        // The first number in JSON text that SQL Server's json type would not keep as the double it was written from, or undefined. The type
        // reads a number with an exponent as a double, keeps that double rounded to 10 decimal places and refuses one of 10^28 or more
        // (error 1007); it keeps any other as written. Exact on the text JSON.stringify writes.
        const {{TypeScriptModuleNames.JsonTypeHelperName}} = (text: string): string | undefined => {
          for (const [token, fraction, exponent] of text.matchAll(/"(?:[^"\\]|\\.)*"|-?\d+(?:\.(\d+))?(?:[eE]([+-]?\d+))?/g)) {
            if (exponent === undefined) continue
            const power = Number(exponent)
            if (power < 0 && (fraction ?? '').length - power > 10) return `The json type rounds ${token} to 10 decimal places`
            if (power >= 0 && Math.abs(Number(token)) > 1e28) return `The json type refuses ${token}, past 1e28 (error 1007)`
          }
          return undefined
        }

        """;
}
