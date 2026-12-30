namespace Haruspex.Emit.TypeScript.Printing;

/// <summary>
/// The helpers a generated schema module defines where its schemas need them, written alike whichever library checks the values:
/// they are plain TypeScript, and name no library. Each printer appends the ones its module uses.
/// A global type a helper names is written through <c>globalThis</c>, since a procedure or type the module declares may have its name, and
/// would shadow it (<c>EmitCheckTests</c> compiles every helper beside types named as the global ones).
/// </summary>
internal static class TypeScriptHelpers
{
    /// <summary>
    /// The helper that writes JSON text for a <c>char</c> or <c>varchar</c> parameter (a schema's <c>JsonSent</c> expression, escaped): every
    /// UTF-16 code unit past U+007F in a string value written as a JSON escape, and keys as written: a path never
    /// finds a key written as an escape (observed by ann3-review), so a key the code page holds must arrive as itself, and one it
    /// lacks folds, which the reads allow for (<c>CodePageText</c>). In <c>JSON.stringify</c>'s output a string followed by <c>:</c> is a key
    /// and any other a value. That output holds no unit below U+0020, so the class of every unit but U+0020 to U+007F is
    /// those past U+007F, and a regular expression without the <c>u</c> flag matches each unit: a character outside the Basic
    /// Multilingual Plane becomes the escapes of its two surrogates, which the server reads back as the character (observed:
    /// <c>CodePageObservationTests</c>, <c>MssqlFunctionTests</c>). Each string is found by its quotes, to the first one an even number of
    /// backslashes comes before, and not by a regular expression: one with a repeated group overflows the JavaScript engine's stack on a string
    /// of some 10 million characters. Why: docs/decisions/0145-varchar-json-is-read-through-its-code-page.md.
    /// </summary>
    public const string EscapedJsonHelper = $$"""

        // JSON text, from JSON.stringify, with each character past ASCII in a string value written as an escape, which every code page keeps.
        // A key is left as it is, since SQL Server's paths never find one written as an escape.
        const {{TypeScriptModuleNames.EscapedJsonHelperName}} = (text: string): string => {
          let written = ''
          let from = 0
          for (let start = text.indexOf('"'); start !== -1; start = text.indexOf('"', from)) {
            let end = start
            let slashes = 1
            while (slashes % 2 === 1) {
              end = text.indexOf('"', end + 1)
              slashes = 0
              while (text.charAt(end - 1 - slashes) === '\\') slashes++
            }
            const part = text.slice(from, end + 1)
            const key = text.charAt(end + 1) === ':'
            written += key ? part : part.replace(/[^ -\x7f]/g, (c) => `\\u${c.charCodeAt(0).toString(16).padStart(4, '0')}`)
            from = end + 1
          }
          return written + text.slice(from)
        }

        """;

    /// <summary>
    /// The helper that writes the JSON text a parameter's value is sent as (a schema's <c>JsonSent</c> expression), or says why it can't be
    /// sent, so that the text sent is the value checked and the check reports an issue rather than throwing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Refusing a value with a <c>toJSON</c> is enough. The schema copies every object and array whose shape it knows into a new plain one,
    /// reading each property once, so a getter or a proxy at a known key is read into the copy and a prototype's <c>toJSON</c> is left
    /// behind. The copy of an open object (<c>looseObject</c>) also keeps each key it doesn't know, as a plain data property: so an own
    /// <c>toJSON</c> there is kept, and <c>JSON.stringify</c> would send what it gives in place of every key checked: through the driver,
    /// <c>{}</c> in place of a key the procedure requires, so a column claimed never null came back null. That property is data, so the
    /// walk that refuses it reads what <c>JSON.stringify</c> read. A value under an open key, or of unknown content, is the caller's own
    /// and may answer differently each time it is read, but nothing is claimed of it; a <c>toJSON</c> there (its own, a <c>Date</c>'s, a
    /// class's) is refused all the same, so that one rule covers every place. A primitive counts too: <c>JSON.stringify</c> calls a
    /// <c>toJSON</c> given to its prototype, as a global <c>BigInt.prototype.toJSON</c> often is, and a bigint then is sent as whatever
    /// that gives rather than refused.
    /// </para>
    /// <para>
    /// The walk reads again what <c>JSON.stringify</c> read. Only a value under an open key or of unknown content can answer otherwise the
    /// second time, since the schema's copy holds data elsewhere. A getter there that throws on the second read is an issue, as a
    /// <c>JSON.stringify</c> that throws is. A proxy there that gives a <c>toJSON</c> only on the first read has it called and is not
    /// refused; that is sound, since what it changes is content nothing is claimed of, but it is the one way a <c>toJSON</c> gets through.
    /// </para>
    /// <para>
    /// A bigint or a cycle makes <c>JSON.stringify</c> throw, and undefined, a function or a symbol in place of the whole value gives no
    /// text: each is an issue. Below the top, those three are left out of an object and written <c>null</c> in an array, as
    /// <c>JSON.stringify</c> does; that happens only under an open key or in unknown content, which promise nothing of them. The common case
    /// costs one <c>JSON.stringify</c> and a walk, about half as much again; a replacer, about ten times slower than the plain call, runs
    /// only to find where a failure is. Observed: <c>SentJsonTests</c>. The decision and its alternatives:
    /// <c>docs/decisions/0218-json-a-parameter-sends-is-the-value-checked.md</c>.
    /// </para>
    /// </remarks>
    public const string SentJsonHelper = $$"""

        // The JSON text a parameter's value is sent as, which must be the value checked. The schema copies each object and array it
        // knows, so only a value under an open key or of unknown content reaches JSON.stringify as the caller gave it. Any value with
        // a toJSON (its own, a Date's, a class's, one given to a primitive's prototype) would send JSON nothing checked, so it is
        // refused, as is a value JSON.stringify can't write: a bigint, a cycle, or nothing at all. fail says why and where; the text
        // is then empty.
        const {{TypeScriptModuleNames.SentJsonHelperName}} = (value: unknown, fail: (message: string) => void): string => {
          const shown = (path: readonly (string | number)[]): string =>
            path.length === 0 ? 'the value' : `the value at ${path.map((key) => (typeof key === 'number' ? `[${String(key)}]` : `[${JSON.stringify(key)}]`)).join('')}`
          // The path to the first value with a toJSON, looking only where JSON.stringify looks. A primitive counts too: JSON.stringify
          // calls a toJSON its prototype is given, as a global BigInt.prototype.toJSON often is. Once JSON.stringify has written the
          // value, no path it looks along has a cycle, and the walk stops at a toJSON, so it ends.
          const toJsonAt = (item: unknown): (string | number)[] | undefined => {
            if (item === null || item === undefined) return undefined
            if (typeof (item as { toJSON?: unknown }).toJSON === 'function') return []
            if (typeof item !== 'object') return undefined
            if (Array.isArray(item)) {
              for (let i = 0; i < item.length; i++) {
                const path = toJsonAt(item[i])
                if (path !== undefined) return [i, ...path]
              }
              return undefined
            }
            for (const key of Object.keys(item)) {
              const path = toJsonAt(Reflect.get(item, key))
              if (path !== undefined) return [key, ...path]
            }
            return undefined
          }
          // JSON.stringify's own type leaves out the undefined it gives for a value it writes nothing for.
          const write = (item: unknown): string | undefined => JSON.stringify(item)
          let text: string | undefined
          try {
            text = write(value)
          } catch (error) {
            // JSON.stringify again, only on failure, to find a bigint's path; a cycle's message names its property.
            const parents = new WeakMap<object, readonly [object, string]>()
            let at: (string | number)[] | undefined
            try {
              JSON.stringify(value, function (this: object, key: string, item: unknown): unknown {
                if (typeof item === 'object' && item !== null) parents.set(item, [this, key])
                else if (typeof item === 'bigint' && at === undefined) {
                  at = []
                  for (let step: readonly [object, string] | undefined = [this, key]; step !== undefined && parents.has(step[0]); step = parents.get(step[0]))
                    at.unshift(Array.isArray(step[0]) ? Number(step[1]) : step[1])
                }
                return item
              })
            } catch {
              // The same failure again.
            }
            fail(`Expected a value that can be sent as JSON: ${at === undefined ? (error instanceof Error ? error.message : 'JSON.stringify threw') : `${shown(at)} is a bigint, which JSON can't hold`}`)
            return ''
          }
          let at: (string | number)[] | undefined
          try {
            at = toJsonAt(value)
          } catch (error) {
            // The walk reads again what JSON.stringify read, and a getter under an open key may throw only the second time.
            fail(`Expected a value that can be sent as JSON: ${error instanceof Error ? error.message : 'reading it threw'}`)
            return ''
          }
          if (text === undefined || at !== undefined) {
            fail(`Expected a value that can be sent as JSON: ${at === undefined ? 'JSON.stringify writes nothing for it' : `${shown(at)} has a toJSON, which would send other JSON than the value checked`}`)
            return ''
          }
          return text
        }

        """;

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
    /// <c>json</c> type would not keep, said, or <c>undefined</c> when it keeps every one. The text is read from the left and each string
    /// skipped whole, to the first quote after it that an even number of backslashes comes before, so a number inside a string or a key is
    /// never read as one. No regular expression reads a string: one with a repeated group overflows the JavaScript engine's stack on a string
    /// of some 10 million characters, which the server takes.
    /// <para>A number's value is the double JavaScript reads, and it is kept where what the type keeps reads back as that double. So each number
    /// is taken through what the type does to it (<c>JsonTypeNumberObservationTests</c>), and the results compared; how it is written decides only
    /// which of these is done:</para>
    /// <list type="bullet">
    /// <item>One of more than 128 characters is refused (error 13648).</item>
    /// <item>One of at most 38 digits without an exponent is kept as written. The 0 alone before a point isn't a digit here.</item>
    /// <item>One of more digits without an exponent is rounded as it is written, half away from zero, to 10 decimal places.</item>
    /// <item>One with an exponent is read as a double, whose exact value is rounded half away from zero to 10 decimal places, which is
    /// what ECMA-262 says of <c>toFixed(10)</c>, or refused at 10^28 (error 1007). The double 1e28 is the largest below 10^28.</item>
    /// <item>Halfway between two doubles the type reads the one nearer zero, and JavaScript the even one. JavaScript reads a trace less than
    /// the number as the type does, and the number itself where it isn't halfway. This holds of 19 digits or fewer, zeros at either end not counted, and
    /// <c>JSON.stringify</c> writes at most 17. In more, the type reads a number at halfway or very little above it as either, so nothing is said.</item>
    /// </list>
    /// No <c>BigInt</c>: an application whose <c>target</c> is older than ES2020 has no such name, and compiles the rest of the module. Why:
    /// docs/decisions/0214-a-json-number-is-judged-by-what-the-type-keeps-of-it.md.
    /// </summary>
    public const string JsonTypeHelper = $$"""

        // The first number in JSON text whose value SQL Server's json type would not keep, or undefined. The type reads a number with an exponent
        // as a double, rounds it to 10 decimal places and refuses one of 10^28 or more (error 1007); it keeps any other of at most 38 digits as
        // written. So what it keeps is worked out here, and compared with the number JavaScript reads.
        const {{TypeScriptModuleNames.JsonTypeHelperName}} = (text: string): string | undefined => {
          const tokens = /"|-?(\d+)(?:\.(\d+))?(?:[eE]([+-]?\d+))?/g // A string's opening quote, or a number.
          for (let found = tokens.exec(text); found !== null; found = tokens.exec(text)) {
            const [token, whole = '', fraction = '', exponent] = found
            if (token === '"') {
              let end = found.index
              let slashes = 1
              while (slashes % 2 === 1) {
                end = text.indexOf('"', end + 1)
                slashes = 0
                while (text.charAt(end - 1 - slashes) === '\\') slashes++
              }
              if (end > 0) tokens.lastIndex = end + 1 // Always, in JSON text.
              continue
            }
            if (token.length > 128) return `The json type refuses ${token}, a number of more than 128 characters (error 13648)`
            if (exponent === undefined && whole.length + fraction.length - (whole === '0' ? 1 : 0) <= 38) continue // Kept as written.
            const digits = (whole + fraction).replace(/^0+/, '')
            if (digits === '') continue // Zero.
            const value = Math.abs(Number(token))
            if (value > 1e28) return `The json type refuses ${token}, past 1e28 (error 1007)`
            let kept = value
            if (exponent !== undefined && value > 0) {
              // A number halfway between two that JavaScript can hold is stored as the one nearer zero, as a trace less than it would be read.
              // Seen to hold for 19 digits or fewer, not counting zeros at either end.
              const less = digits.replace(/[1-9]0*$/, (end) => `${String(Number(end.charAt(0)) - 1)}${'9'.repeat(end.length + 29)}`)
              const read = digits.replace(/0+$/, '').length > 19 ? value : Number(`${less}e${String(Number(exponent) - fraction.length - 30)}`)
              kept = Number(read.toFixed(10))
              if (kept !== value && read !== value) return `The json type would store ${token} as ${String(Number(token) < 0 ? -kept : kept)}, a slightly different number`
            } else if (fraction.length > 10) {
              const places = `0${whole}${fraction.slice(0, 10)}`
              const up = places.replace(/[0-8]9*$/, (end) => `${String(Number(end.charAt(0)) + 1)}${'0'.repeat(end.length - 1)}`)
              kept = Number(`${fraction.charAt(10) >= '5' ? up : places}e-10`)
            }
            if (kept !== value || value === 0) return `The json type rounds ${token} to 10 decimal places`
          }
          return undefined
        }

        """;

    /// <summary>
    /// The helper that says what SQL Server's <c>json</c> type would refuse in text a caller writes (a schema's <c>JsonTypeRefusesNothing</c>
    /// expression), or in text the schema writes of JSON that may pass the type's limits (<see cref="JsonTypeLimits"/>), or <c>undefined</c> where it finds nothing it was observed to refuse (<c>JsonTextObservationTests</c>). It must never
    /// refuse text the server takes, and never throw:
    /// <list type="bullet">
    /// <item><c>JSON.parse</c> decides the grammar, which is the server's on every text tried, byte order marks, controls and lone surrogates
    /// included.</item>
    /// <item>The server keeps the first of two keys written alike, and checks little but the grammar of the other's value, so nothing in that value is
    /// refused. Keys are alike as written, not as read: <c>a</c> and <c>\u0061</c> are two. It stores a lone surrogate as U+FFFD, so two
    /// different ones are alike.</item>
    /// <item>The server's conversion of text to a double isn't JavaScript's near 1e28, so a number is refused only from the second double
    /// past it.</item>
    /// <item>No regular expression reads a string or a key: one with a repeated group overflows the JavaScript engine's stack on a long string.</item>
    /// </list>
    /// Why: docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md.
    /// </summary>
    public const string JsonTypeRefusalHelper = $$"""

        // What SQL Server's json type would refuse in JSON text, or undefined where nothing it is known to refuse is found.
        // The server keeps the first of two keys written alike and only checks that the other's value is JSON, so no limit is applied there.
        const {{TypeScriptModuleNames.JsonTypeRefusalHelperName}} = (text: string): string | undefined => {
          try {
            const value: unknown = JSON.parse(text)
            if (typeof value !== 'object' || value === null) return 'A scalar at the top, where the json type takes an object or an array (error 13609)'
            const open: globalThis.Set<string>[] = [] // The keys seen in each object open here; an array's is empty.
            let repeated = 0 // How deep the object is whose repeated key's value this is, or 0.
            for (let at = 0; at < text.length; at++) {
              const c = text.charAt(at)
              if (c === '"') {
                const start = at + 1
                let slashes = 1
                while (slashes % 2 === 1) {
                  at = text.indexOf('"', at + 1)
                  slashes = 0
                  while (text.charAt(at - 1 - slashes) === '\\') slashes++
                }
                let next = at + 1
                while (/[ \t\r\n]/.test(text.charAt(next))) next++
                if (repeated > 0 || text.charAt(next) !== ':') continue
                // A lone surrogate is stored as U+FFFD, and takes its 3 bytes.
                const key = text.slice(start, at).replace(/\p{Surrogate}/gu, String.fromCharCode(0xfffd))
                // Counted only where it may be past the limit: the key is as written, escapes included, and a UTF-16 unit of it is at most 3 bytes.
                if (key.length * 3 > 7998 && new TextEncoder().encode(key).length > 7998) return 'A key of more than 7998 bytes of UTF-8 as written, the most the json type takes (error 13646)'
                const keys = open[open.length - 1]
                if (keys?.has(key)) repeated = open.length
                keys?.add(key)
              } else if (c === '{' || c === '[') {
                open.push(new Set())
                if (repeated === 0 && open.length > 128) return 'Nested more than 128 levels deep, the most the json type takes (error 13645)'
              } else if (c === '}' || c === ']' || c === ',') {
                if (repeated === open.length) repeated = 0
                if (c !== ',') open.pop()
              } else if (/[-\d]/.test(c)) {
                const start = at
                while (/[-+.\deE]/.test(text.charAt(at + 1))) at++
                if (repeated > 0) continue
                const token = text.slice(start, at + 1)
                if (token.length > 128) return 'A number of more than 128 characters, the most the json type takes (error 13648)'
                const plain = !/e/i.test(token) && token.replace(/\D/g, '').length <= 38
                if (!plain && Math.abs(Number(token)) > 1.0000000000000002e28) return `The number ${token}, past the 1e28 that is the most the json type takes with an exponent or in more than 38 digits (error 1007)`
              }
            }
            return undefined
          } catch (error) {
            // Any other error is the engine's own limit, not one the server was seen to have, so the server decides.
            return error instanceof SyntaxError ? 'Not JSON text, which is all the json type takes (error 13609)' : undefined
          }
        }

        """;
}
