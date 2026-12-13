// The named types as a graph. A type's references can lead back to it (a tree a function builds by calling itself), so a walk
// that follows them has to know the cycles: the graph's strongly connected components, found with Tarjan's algorithm (Robert
// Tarjan, "Depth-first search and linear graph algorithms", 1972), whose search also gives the order.
import { children, references, typeNamed } from "./walk.mjs";

/** @typedef {import("../types.d.mts").IrType} IrType */
/** @typedef {import("../types.d.mts").IrResult["encoding"]} Encoding */

/** @type {typeof import("../api.d.mts").typeGraph} */
export const typeGraph = (document) => {
  const names = Object.keys(document.types).sort();
  /** @type {Map<string, string[]>} */
  const edges = new Map(names.map((name) => [name, [...new Set(typeNamed(document, name).fields.flatMap((field) => references(field.type)))]]));
  const objects = [...document.objects].sort((a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));
  const results = objects.flatMap((object) => object.results ?? []);
  const contents = objects.flatMap((object) => object.parameters).flatMap((parameter) => parameter.content ?? parameter.inferredContent ?? []);

  /** @param {string} name */
  const of = (name) => edges.get(name) ?? typeNamedOnly(name);
  /** @param {string} name @returns {never} */
  const typeNamedOnly = (name) => {
    typeNamed(document, name);
    throw new RangeError(name);
  };

  const { finished, component, cycles } = search([...results.map((result) => result.type), ...contents].flatMap(references).concat(names), of);
  const encodings = encodingsFrom(document, [
    ...results.map((result) => ({ type: result.type, encoding: result.encoding })),
    ...contents.map((type) => ({ type, encoding: /** @type {const} */ ("json") })),
  ]);
  /** @param {string} name */
  const isRecursive = (name) => cycles.has(component.get(name) ?? typeNamedOnly(name));
  return {
    dependenciesFirst: finished,
    referencesOf: of,
    reachableFrom: (types) => {
      const reached = new Set();
      const pending = [...types].flatMap(references);
      for (let name = pending.pop(); name !== undefined; name = pending.pop()) {
        if (reached.has(name)) continue;
        reached.add(name);
        pending.push(...of(name));
      }
      return reached;
    },
    isRecursive,
    onOneCycle: (first, second) => isRecursive(first) && component.get(first) === (component.get(second) ?? typeNamedOnly(second)),
    encodingsOf: (name) => encodings.get(name) ?? new Set(),
  };
};

/**
 * Tarjan's search from `roots`, without recursion, so that a long chain of types can't exhaust the stack: the names in the
 * order it finishes them, each name's component, and the components that are cycles.
 * @param {readonly string[]} roots
 * @param {(name: string) => readonly string[]} edges
 */
function search(roots, edges) {
  /** @type {Map<string, number>} */
  const index = new Map();
  /** @type {Map<string, number>} */
  const low = new Map();
  /** @type {Map<string, number>} */
  const component = new Map();
  /** @type {Set<number>} */
  const cycles = new Set();
  /** @type {string[]} */
  const finished = [];
  /** @type {string[]} */
  const open = [];

  /** @param {string} name */
  const enter = (name) => {
    index.set(name, index.size);
    low.set(name, index.size - 1);
    open.push(name);
    return { name, next: edges(name)[Symbol.iterator]() };
  };
  /** @param {string} name @param {number} value */
  const lower = (name, value) => low.set(name, Math.min(/** @type {number} */ (low.get(name)), value));

  for (const root of roots) {
    if (index.has(root)) continue;
    const path = [enter(root)];
    for (let here = path.at(-1); here !== undefined; here = path.at(-1)) {
      const { done, value: target } = here.next.next();
      if (!done) {
        const seen = index.get(target);
        if (seen === undefined) path.push(enter(target));
        else if (!component.has(target)) lower(here.name, seen);
        continue;
      }
      path.pop();
      finished.push(here.name);
      const reached = /** @type {number} */ (low.get(here.name));
      const parent = path.at(-1);
      if (parent !== undefined) lower(parent.name, reached);
      if (reached !== index.get(here.name)) continue;
      // The first of its component: every name entered since and still open is in it.
      const members = open.splice(open.lastIndexOf(here.name));
      for (const member of members) component.set(member, reached);
      if (members.length > 1 || edges(here.name).includes(here.name)) cycles.add(reached);
    }
  }
  return { finished, component, cycles };
}

/**
 * How each named type's values arrive: as what reaches it does, and as JSON inside JSON text.
 * @param {import("../types.d.mts").IrDocument} document
 * @param {{ type: IrType, encoding: Encoding }[]} pending
 */
function encodingsFrom(document, pending) {
  /** @type {Map<string, Set<Encoding>>} */
  const found = new Map();
  for (let next = pending.pop(); next !== undefined; next = pending.pop()) {
    const { type, encoding } = next;
    if ("ref" in type) {
      const known = found.get(type.ref) ?? new Set();
      found.set(type.ref, known);
      if (known.has(encoding)) continue;
      known.add(encoding);
      pending.push(...typeNamed(document, type.ref).fields.map((field) => ({ type: field.type, encoding })));
    }
    pending.push(...children(type).map((child) => ({ type: child.type, encoding: child.step === "content" ? /** @type {const} */ ("json") : encoding })));
  }
  return found;
}
