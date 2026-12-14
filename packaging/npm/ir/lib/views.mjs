// What a backend is handed for a recorded run, in each view.
import { Digits, parse } from "./parse.mjs";

/** @typedef {import("../types.d.mts").IrResult} IrResult */
/** @typedef {{ readonly json: string | null } | { readonly columns: readonly { readonly name: string, readonly type: string }[], readonly rows: readonly (readonly unknown[])[] }} ResultSet */
/**
 * A result as a value, with the text SQL Server wrote when it is a JSON result nothing was changed in.
 * @typedef {{ readonly value: unknown, readonly text?: string }} Result
 */

/** The recorded runs of a procedure, each number in them its digits. @param {string} rows */
export function runsOf(rows) {
  const { procedure, runs } = /** @type {{ procedure: string, runs: { run: string, results: ResultSet[] }[] }} */ (parse(rows).value);
  return { procedure, runs: runs.map(({ run, results }) => ({ run, sets: results })) };
}

/**
 * Every result the IR lists, as a reader pads them: a JSON result with no value is null, and a rowset that didn't arrive is empty.
 * In the json view a value's numbers are still digits; in the other it is as the application has it.
 * @param {readonly IrResult[]} listed
 * @param {readonly ResultSet[]} sets
 * @param {"json" | "mssql"} view
 * @returns {Result[]}
 */
export const resultsOf = (listed, sets, view) =>
  listed.map(({ encoding }, i) => {
    const set = sets[i];
    if (set === undefined) return { value: encoding === "json" ? null : [] };
    if ("json" in set) return set.json === null ? { value: null } : { value: view === "json" ? parse(set.json).value : JSON.parse(set.json), text: set.json };
    const { columns, rows } = set;
    return { value: rows.map((row) => keyed(columns.map(({ name, type }, c) => [name, view === "json" ? row[c] : driven(row[c], type)]))) };
  });

/**
 * A row by its columns' names. Those without one share the key "", by the driver's rule: a null before the first value is
 * dropped, one value is itself and several are a list.
 * @param {readonly (readonly [string, unknown])[]} columns
 */
function keyed(columns) {
  const unnamed = columns.filter(([name]) => name === "").map(([, value]) => value);
  const first = unnamed.findIndex((value) => value !== null);
  const kept = first < 0 ? [null] : unnamed.slice(first);
  const row = columns.filter(([name]) => name !== "");
  return Object.fromEntries(unnamed.length === 0 ? row : [...row, ["", kept.length === 1 ? kept[0] : kept]]);
}

/**
 * What `check` is given for these results, and the same as the kit's own values, to find what an issue's path names and what was
 * lost. A check may change what it is given, so that is a copy, and in the json view the kit's own has the digits of each number.
 * @param {readonly Result[]} results
 * @param {"json" | "mssql"} view
 */
export function handedOver(results, view) {
  if (view === "mssql") {
    const values = results.map(({ value }) => value);
    const value = values.length === 1 ? values[0] : values;
    return { value: copied(value), plain: value };
  }
  const texts = results.map(({ value, text }) => text ?? textOf(value));
  const value = texts.length === 1 ? /** @type {string} */ (texts[0]) : `[${texts.join(",")}]`;
  return { value, plain: parse(value).value };
}

/** A value of the mssql view again, nothing of it shared. @param {unknown} value @returns {unknown} */
function copied(value) {
  if (Array.isArray(value)) return value.map(copied);
  if (value instanceof Date) return new Date(value);
  if (value instanceof Uint8Array) return /** @type {any} */ (globalThis).Buffer.from(value);
  if (typeof value !== "object" || value === null) return value;
  return Object.fromEntries(Object.entries(value).map(([key, held]) => [key, copied(held)]));
}

/** A value as JSON, each number by its digits. @param {unknown} value @returns {string} */
export function textOf(value) {
  if (value instanceof Digits) return value.text;
  if (Array.isArray(value)) return `[${value.map(textOf).join(",")}]`;
  if (typeof value !== "object" || value === null || Object.getPrototypeOf(value) !== Object.prototype) return JSON.stringify(value);
  return `{${Object.entries(value).map(([key, held]) => `${JSON.stringify(key)}:${textOf(held)}`).join(",")}}`;
}

/**
 * A column's value as the mssql driver hands it over, from what SQL Server wrote and the column's type.
 * @param {unknown} value
 * @param {string} type
 */
function driven(value, type) {
  if (value === null) return null;
  const text = value instanceof Digits ? value.text : String(value);
  const name = type.replace(/\(.*/, "");
  switch (name) {
    case "bigint":
      return text;
    case "tinyint":
    case "smallint":
    case "int":
    case "float":
      return Number(text);
    case "decimal":
    case "numeric":
      return divided(text, Number(/,(\d+)\)$/.exec(type)?.[1]));
    case "money":
    case "smallmoney":
      return divided(text, 4);
    case "real":
      return Math.fround(Number(text));
    case "bit":
      return value;
    // The driver's Date holds whole milliseconds; what is finer is cut off.
    case "date":
      return new Date(`${text}T00:00:00.000Z`);
    case "time":
      return new Date(`1970-01-01T${milliseconds(text)}Z`);
    case "datetime":
    case "datetime2":
    case "smalldatetime":
      return new Date(`${milliseconds(text)}Z`);
    case "datetimeoffset":
      return new Date(milliseconds(text));
    case "binary":
    case "varbinary":
    case "image":
    case "timestamp":
      return /** @type {any} */ (globalThis).Buffer.from(text, "base64");
    case "char":
    case "varchar":
    case "nchar":
    case "nvarchar":
    case "text":
    case "ntext":
    case "uniqueidentifier":
    case "xml":
    case "json":
      return text;
    default:
      throw new Error(`The kit doesn't know how the mssql driver hands over a column of the type ${type}.`);
  }
}

/**
 * An exact number as the driver works it out, which can be a last digit away from the nearest double: the whole number of its
 * units, added up from 32 bits at a time, over the power of ten. `0.05` as a `decimal(38,37)` is 0.049999999999999996.
 * @param {string} text
 * @param {number} scale
 */
function divided(text, scale) {
  const [, sign, whole = "", fraction = ""] = /^(-?)(\d+)(?:\.(\d+))?$/.exec(text) ?? [];
  let units = BigInt(whole + fraction.padEnd(scale, "0"));
  let sum = 0;
  for (let unit = 1; units > 0n; unit *= 2 ** 32, units >>= 32n) sum += unit * Number(units & 0xffffffffn);
  return (sign === "-" ? -sum : sum) / 10 ** scale;
}

/** A time's text with exactly three digits of its fraction, the rest cut off. @param {string} text */
const milliseconds = (text) => text.replace(/(:\d\d)(?:\.(\d+))?(?=$|Z|[+-]\d\d:\d\d$)/, (_, seconds, fraction = "") => `${seconds}.${fraction.slice(0, 3).padEnd(3, "0")}`);
