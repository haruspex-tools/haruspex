// What a backend reads haruspex's IR with. The document's own types are generated from its JSON Schema (types.d.mts).
import type { IrDocument, IrField, IrObjectType, IrParameter, IrReasons, IrResult, IrType } from "./types.d.mts";

export type * from "./types.d.mts";

/**
 * The document an IR file holds, checked whole: the JSON, its version, every rule of the schema and the rules a schema can't
 * say (each reference names a type, each claim a declaration). Read a file with this and not with `JSON.parse`, which rounds a
 * bound it can't hold: a check written with the rounded digits would refuse a value the server may return. A number that is a
 * fact about a value comes back as its digits, an `IrNumber`; a count comes back as a JavaScript number.
 * @param text The file's text.
 * @throws {IrFormatError} The text isn't an IR document of a version this reads. The error says where and why.
 */
export declare function readIr(text: string): IrDocument;

/** The IR versions `readIr` reads, oldest first. A file of any other is refused before anything else in it is read. */
export declare const readableVersions: readonly IrDocument["irVersion"][];

/** The version a file says it is, without reading the rest; null when it isn't JSON or names none. */
export declare function versionOf(text: string): string | null;

/** Why a text isn't an IR document `readIr` reads. */
export declare class IrFormatError extends Error {
  constructor(path: string, problem: string);
  /** Where in the document, as a JSON path: `$.types.Order.fields[0].type`. */
  readonly path: string;
}

/** A type directly inside another, and how a value of the one holds a value of the other. */
export type IrChild = {
  readonly type: IrType;
  /** An array's item, a tuple's element (at `index`), a record's value, a union's variant, or what a JSON text parses to. */
  readonly step: "item" | "element" | "value" | "variant" | "content";
  /** The element's or variant's place, from 0; left out for the others. */
  readonly index?: number;
};

/**
 * The types directly inside a type, in order; none for a scalar, a reference or any other leaf. A walk built on this meets
 * every kind of node the format has. It doesn't follow references, which may lead back to where they started: `typeGraph`
 * knows where.
 */
export declare function children(type: IrType): readonly IrChild[];

/** A type and every type inside it at any depth, itself first, without following references. */
export declare function within(type: IrType): readonly IrType[];

/** The names of the types a type refers to, each once, in the order they are met. */
export declare function references(type: IrType): readonly string[];

/**
 * The object type a reference names.
 * @throws {RangeError} The document has no type of that name, which can't be for a reference of a document `readIr` read.
 */
export declare function typeNamed(document: IrDocument, name: string): IrObjectType;

/** A document's named types as a graph. */
export type IrTypeGraph = {
  /**
   * Every named type, each after the types it refers to unless they share a cycle: an order a module can declare them in. Those
   * the results and the parameters' JSON reach come first, as a walk from them finishes each, then the rest by name.
   */
  readonly dependenciesFirst: readonly string[];
  /** The types a type's fields refer to directly, each once, in the order its fields meet them. */
  referencesOf(name: string): readonly string[];
  /** The names of every type reachable from these types, through references at any depth. */
  reachableFrom(types: Iterable<IrType>): ReadonlySet<string>;
  /** Whether a type refers to itself, directly or through others. */
  isRecursive(name: string): boolean;
  /** Whether each of two types reaches the other; for a type and itself, whether it is recursive. */
  onOneCycle(first: string, second: string): boolean;
  /**
   * How a type's values arrive, from what reaches it: as a rowset's rows, which a driver gives as JavaScript values, or inside
   * JSON text. Empty for a type that no result and no parameter's JSON reaches.
   */
  encodingsOf(name: string): ReadonlySet<IrResult["encoding"]>;
};

/** The graph of a document's named types, computed once. */
export declare function typeGraph(document: IrDocument): IrTypeGraph;

/** A field of a row as a reader that keys a row by column name receives it: an `IrField` whose name is always given. */
export type IrRowField = {
  /** The key; `""` for what the columns without a name arrive as. */
  readonly name: string;
  readonly type: IrType;
  readonly presence: IrField["presence"];
  readonly nullable: boolean;
  readonly nullableBecause?: IrReasons;
  readonly description?: string;
  readonly mayBeRequired?: true;
  readonly reads?: IrField["reads"];
  readonly from?: IrField["from"];
  readonly sides?: IrField["sides"];
};

/**
 * A row's fields as a reader that keys a row by column name receives them, as the mssql driver's `execute()` does. Every column without a name
 * comes under the key `""`: one as itself; several as a tuple of them all when the first is never null; and as an unknown (of
 * the reason `unnamed-column`) when the first may be null, since the driver then drops nulls and what arrives changes row by
 * row. The fields of a type without such a column come back as they are.
 */
export declare function rowFields(type: IrObjectType): readonly IrRowField[];

/**
 * The fewest items an array result has, read as haruspex's own functions read it (a JSON result that returned no row as null,
 * a missing rowset as `[]`): null when none is proved, or the result isn't an array.
 */
export declare function fewestItems(result: IrResult): number | null;

/** The most items an array result has; null when no most is proved, or the result isn't an array. */
export declare function mostItems(result: IrResult): number | null;

/** Whether a name is an identifier as the IR has them: ASCII letters, digits, `_` and `$`, not starting with a digit. */
export declare function isIdentifier(name: string): boolean;

/** Whether a name can't name a binding in a TypeScript module: a reserved word, or a built-in type's name. A key may be one. */
export declare function isReserved(name: string): boolean;

/** Whether a key can't be a key of an object literal: `__proto__`, which there sets the object's prototype. */
export declare function isUnusableKey(key: string): boolean;

/** Whether every plain object inherits a member of this name, so that `{}[name]` is defined before anything is assigned. */
export declare function isInheritedMember(name: string): boolean;

/** A key as a step of a path: `.key`, or `["a key"]` for one that isn't an identifier. */
export declare function pathKey(key: string): string;

/** The name haruspex's modules give a type's schema: `OrderSchema` for `Order`. */
export declare function schemaName(name: string): string;

/** The name haruspex's modules give the type of a procedure's parameters: `GetOrderParams` for `GetOrder`. */
export declare function parametersName(name: string): string;

/** The name haruspex's modules give the type of what a procedure's OUTPUT parameters hold: `RingUpOutput` for `RingUp`. */
export declare function outputName(name: string): string;

/** A parameter's key, its name without the `@`. */
export declare function parameterKey(parameter: Pick<IrParameter, "name">): string;
