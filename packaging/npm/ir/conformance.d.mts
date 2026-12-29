// Holds a backend to what SQL Server returned, with no server: the rows recorded for haruspex's fixtures, each with its IR.
import type { IrDocument, IrResult } from "./types.d.mts";

/** A value's check, as a backend's output does it. */
export type ConformanceBackend = {
  /**
   * Checks what a procedure returned, with what the backend wrote for it. An answer with no issue accepts, and must hold the
   * value the check hands back, which the kit reads for what it lost or changed. An answer may be what a Standard Schema's `validate` gives.
   * A Promise is waited for. Return a refusal, don't throw it: a check that throws fails.
   * @param procedure The object's id in the document: `sales.get_order`.
   * @param value The procedure's one result, or a list of them in order when its IR lists several. What each is: `view`. It is
   * the check's own copy.
   */
  check(procedure: string, value: unknown): ConformanceAnswer | PromiseLike<ConformanceAnswer>;
};

/** What a check answers: the value it hands back, or at least one issue. */
export type ConformanceAnswer =
  | { readonly issues?: undefined | readonly []; readonly value: unknown }
  | { readonly issues: readonly { readonly message: string; readonly path?: readonly unknown[] | undefined }[]; readonly value?: unknown };

/** A value the IR excludes that the kit sent, and where in the procedure's results it was wrong. */
export type ConformancePlace = {
  /** The procedure's id. */
  readonly object: string;
  /** Where, as the IR writes a path: `results[0][].note`, and `<json>` for what JSON text parses to. */
  readonly path: string;
  /** Which claim the value breaks: it holds a null where none can be, or lacks a key that is always there. */
  readonly claim: "never-null" | "always-present";
  /** How the result arrives. */
  readonly encoding: IrResult["encoding"];
  /** Whether the place is inside a string that holds JSON. */
  readonly inJsonText: boolean;
};

export type ConformanceOptions = {
  /**
   * What `check` is given.
   * - `"mssql"`: what the `mssql` driver hands a Node application: a `Date`, a `Buffer`, a `bigint` as a string, and a JSON result
   *   parsed, as `recordset[0]` holds it from a pool made with `parseJSON: true`. A `decimal` is worked out as the driver does, so its last digit may not be the nearest number's. It needs Node. One
   *   thing differs: a byte of a `varchar` that its code page gives no character is U+FFFD from the driver, and here the control
   *   character SQL Server makes of it.
   * - `"json"`: the results' JSON as a string, with every digit SQL Server wrote: for a backend that parses for itself, or whose
   *   output runs in another process. A rowset is a list of objects, each value as `FOR JSON` writes it, and nulls included. A
   *   number handed back as a bigint or a string must have every digit; a JavaScript number may be the nearest one.
   *   What `check` hands back is values here too, not text: parse what your own process wrote.
   *
   * In both, a JSON result with no value is null, and a rowset that didn't arrive is an empty list. A rowset's columns with no name
   * share the key `""`, as the `mssql` driver's `execute()` gives them: one is its value, several are a list, and nulls before the
   * first value are dropped. On its default back end, tedious, its `query()` and `batch()` keep those nulls.
   */
  readonly view: "json" | "mssql";
  /**
   * Runs the backend on one document and gives the check of what it wrote. Each document holds one procedure.
   * @param document The document, as `readIr` gives it.
   * @param text The same as the text of its file, for a backend that reads one itself.
   */
  readonly load: (document: IrDocument, text: string) => ConformanceBackend | PromiseLike<ConformanceBackend>;
  /**
   * Asked of each value the IR excludes and the backend accepted: why the target can't express the claim there, or undefined if it
   * can, which is a failure. Every answer is printed, with each place it was given for.
   */
  readonly cannotRefuse?: (place: ConformancePlace) => string | undefined;
  /** Which procedures to run, by id; every one unless given. A run of none fails. */
  readonly only?: (procedure: string) => boolean;
  /** Given the report's text; `console.log` unless given. */
  readonly print?: (text: string) => void;
};

export type ConformanceReport = {
  /** Whether nothing failed. */
  readonly passed: boolean;
  /** Each failure, in words, with the procedure, the run or path, and the value. */
  readonly failures: readonly string[];
  /** Each value accepted that the IR excludes, with the reason `cannotRefuse` gave. */
  readonly notRefused: readonly (ConformancePlace & { readonly reason: string })[];
  /** How many procedures were run. */
  readonly procedures: number;
  /** How many runs' results were accepted with nothing lost. */
  readonly accepted: number;
  /** How many values that the IR excludes were refused. */
  readonly refused: number;
  /** All of it, as it was printed. */
  readonly text: string;
};

/**
 * Runs a backend over every recorded run. It must accept what SQL Server returned and keep every key of it, and refuse the values
 * the kit makes that the IR excludes: a null where none can be, and a key left out that is always there. It sends no value past a
 * bound, a length, a number of items or a value set, doesn't compare what strings hold, and checks nothing a backend does with
 * parameters.
 */
export declare function conformance(options: ConformanceOptions): Promise<ConformanceReport>;
