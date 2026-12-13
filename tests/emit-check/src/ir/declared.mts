// What the IR package's declarations promise and refuse, checked by tsc alone (tsconfig.ir.json); nothing here runs.
import type * as declared from "../../../../packaging/npm/ir/api.d.mts";
import type { IrDocument, IrField, IrParameter, IrResult, IrType } from "../../../../packaging/npm/ir/api.d.mts";

// The module exports everything declared, of the type declared. Its own names are held to the declared ones by a Node test.
declare const actual: typeof import("../../../../packaging/npm/ir/index.mjs");
export const module: typeof declared = actual;

const field = { name: "id", type: { kind: "number" }, presence: "always" } as const;
export const never: IrField = { ...field, nullable: false };
export const nullable: IrField = { ...field, nullable: true, nullableBecause: [{ rule: "declared", at: "tables/a.sql:1:1" }] };

// @ts-expect-error A value that may be null says why.
export const unexplained: IrField = { ...field, nullable: true };
// @ts-expect-error A value that is never null has no reasons.
export const explained: IrField = { ...field, nullable: false, nullableBecause: [{ rule: "declared", at: "tables/a.sql:1:1" }] };
// @ts-expect-error The presences are a closed set.
export const presence: IrField = { name: "id", type: { kind: "number" }, presence: "sometimes", nullable: false };
// @ts-expect-error A key the format doesn't have.
export const stranger: IrType = { kind: "array", items: { kind: "number" }, length: 3 };
// @ts-expect-error A bound is its digits, never a JavaScript number, which can't hold every one.
export const rounded: IrType = { kind: "number", max: { value: 99999999999999999999999999999999999999, inclusive: true, from: { type: "decimal(38, 0)" } } };
// @ts-expect-error A document is read, not changed.
export const changed = (document: IrDocument) => (document.irVersion = "0.49");

/** A switch over a type's kinds is complete when every kind is in it: a kind the format gains fails here until it is. */
export const kinds = (type: IrType): string => {
  if ("ref" in type) return type.ref;
  switch (type.kind) {
    case "array":
      return kinds(type.items);
    case "tuple":
      return type.items.map((element) => kinds(element.type)).join();
    case "record":
      return kinds(type.values);
    case "union":
      return type.variants.map(kinds).join();
    case "json-text":
      return type.content === undefined ? "" : kinds(type.content);
    case "import":
      return type.from;
    case "unknown":
      return type.reason;
    case "any-json":
      return type.kind;
    default:
      return type.sql ?? type.kind;
  }
};

/** A flag tells TypeScript whether its reasons are there. */
export const because = (result: IrResult, parameter: IrParameter): string | undefined =>
  result.mayBeAbsent ? result.absentBecause[0]?.at : parameter.refusedBy?.[0]?.error;
