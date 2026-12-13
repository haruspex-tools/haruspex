// The rules of the format a JSON Schema can't say: what compares one place in the document with another. Each is the rule
// haruspex's own reader holds a document to (src/Haruspex.Ir/IrJsonReader.cs), and the tests hold the two to one verdict.
import { IrFormatError } from "./error.mjs";
import { pathKey } from "./names.mjs";
import { children, references } from "./walk.mjs";

/** @typedef {import("../types.d.mts").IrDocument} IrDocument */
/** @typedef {import("../types.d.mts").IrType} IrType */

/** @param {IrDocument} document */
export function checkRules(document) {
  builds(document.source, "$.source");
  if (document.source.baseline !== undefined) builds(document.source.baseline, "$.source.baseline");
  namedOnce(document);
  namesResolve(document);
  fieldsAgree(document);
  unnamedInRows(document);
  declarations(document);
  tableTypes(document);
  userTypes(document);
}

/** @param {string} path @param {string} problem @returns {never} */
const refuse = (path, problem) => {
  throw new IrFormatError(path, problem);
};

/** @param {string} text */
const quoted = (text) => JSON.stringify(text);

/**
 * A name as the server compares it: in capitals, character by character, where a capital is one character too.
 * @param {string} name
 */
const folded = (name) => name.replace(/[^]/g, (c) => (c.toUpperCase().length === 1 ? c.toUpperCase() : c));

/** The place of the first of `names` that an earlier one is; undefined names are none. @param {readonly (string | undefined)[]} names */
const repeated = (names) => {
  const seen = new Set();
  return names.findIndex((name) => name !== undefined && (seen.has(name) || !seen.add(name)));
};

/** @param {{ readonly builds?: readonly string[], readonly package?: string, readonly references?: IrDocument["source"]["references"] }} source @param {string} path */
function builds(source, path) {
  for (const [i, name] of (source.builds ?? []).entries()) {
    const found = name === source.package || (source.references ?? []).some((reference) => reference.package === name && reference.sha256 !== undefined);
    if (!found) refuse(`${path}.builds[${i}]`, `is ${quoted(name)}, which names no package the source read: a build is its package or a reference found.`);
  }
}

/** @param {IrDocument} document */
function namedOnce(document) {
  const object = repeated(document.objects.map((o) => o.id));
  if (object >= 0) refuse(`$.objects[${object}].id`, "is an id an earlier object has: each object's id is its own.");
  for (const [i, { parameters, results }] of document.objects.entries()) {
    const parameter = repeated(parameters.map((p) => p.name));
    if (parameter >= 0) refuse(`$.objects[${i}].parameters[${parameter}].name`, "is the name of an earlier parameter: each parameter's name is its own.");
    const names = (results ?? []).map((r) => r.name);
    if (repeated(names) >= 0) refuse(`$.objects[${i}].results`, `names two sets ${quoted(names[repeated(names)] ?? "")}; each set's name is its own.`);
  }
  for (const [name, type] of Object.entries(document.types)) {
    const field = repeated(type.fields.map((f) => f.name));
    if (field >= 0) refuse(`$.types${pathKey(name)}.fields[${field}].name`, "is the name of an earlier field: a type's fields are named apart.");
  }
}

/** What a field says is of the kind of field it is, and what a null is for of a value that isn't a parameter. @param {IrDocument} document */
function fieldsAgree(document) {
  for (const [name, type] of Object.entries(document.types)) {
    const at = type.fields.findIndex((field) => field.mayBeRequired === true && field.presence !== "optional");
    if (at >= 0) refuse(`$.types${pathKey(name)}.fields[${at}].mayBeRequired`, "is given on a key that is always there: it says of an optional key that a read may require it.");
  }

  // Wherever a list of reasons is, under whatever key: only a parameter's own list, acceptedBecause, is of this one.
  /** @param {unknown} value @param {string} path */
  const reasons = (value, path) => {
    if (Array.isArray(value)) for (const [i, item] of value.entries()) reasons(item, `${path}[${i}]`);
    else if (typeof value === "object" && value !== null) {
      for (const [key, held] of Object.entries(value)) {
        if (key.endsWith("Because") && key !== "acceptedBecause" && Array.isArray(held)) {
          const at = held.findIndex((reason) => reason?.rule === "null-accepted");
          if (at >= 0) refuse(`${path}${pathKey(key)}[${at}].rule`, 'is "null-accepted", a reason only a parameter is given.');
        }
        reasons(held, path + pathKey(key));
      }
    }
  };
  reasons(document.objects, "$.objects");
  reasons(document.types, "$.types");
}

/** Every reference names a type, and every fold a fold. @param {IrDocument} document */
function namesResolve(document) {
  /** @param {IrType} type @param {string} path */
  const check = (type, path) => {
    if ("ref" in type) {
      if (!Object.hasOwn(document.types, type.ref)) refuse(`${path}.ref`, `is ${quoted(type.ref)}, which names no type in $.types.`);
      return;
    }
    if ("values" in type && type.kind !== "record" && type.values?.fold !== undefined && !Object.hasOwn(document.folds, type.values.fold)) {
      refuse(`${path}.values.fold`, `is ${quoted(type.values.fold)}, which names no fold in $.folds.`);
    }
    for (const child of children(type)) check(child.type, path + stepTo(child));
  };
  for (const [i, object] of document.objects.entries()) {
    for (const [j, parameter] of object.parameters.entries()) {
      const at = `$.objects[${i}].parameters[${j}]`;
      check(parameter.type, `${at}.type`);
      if (parameter.content !== undefined) check(parameter.content, `${at}.content`);
      if (parameter.inferredContent !== undefined) check(parameter.inferredContent, `${at}.inferredContent`);
    }
    for (const [j, result] of (object.results ?? []).entries()) check(result.type, `$.objects[${i}].results[${j}].type`);
  }
  for (const [name, type] of Object.entries(document.types)) {
    for (const [i, field] of type.fields.entries()) check(field.type, `$.types${pathKey(name)}.fields[${i}].type`);
  }
  for (const [key, type] of Object.entries(document.tableTypes ?? {})) {
    for (const [i, column] of type.columns.entries()) if (column.type !== undefined) check(column.type, `$.tableTypes${pathKey(key)}.columns[${i}].type`);
  }
}

/** A child's step in the file's own path. @param {import("../api.d.mts").IrChild} child */
const stepTo = ({ step, index }) => ({ item: ".items", element: `.items[${index}].type`, value: ".values", variant: `.variants[${index}]`, content: ".content" })[step];

/** A column without a name is a column of a rowset's row, and of nothing else. @param {IrDocument} document */
function unnamedInRows(document) {
  const rows = new Set(
    document.objects
      .flatMap((object) => object.results ?? [])
      .filter((result) => result.encoding === "rowset")
      .flatMap(({ type }) => ("kind" in type && type.kind === "union" ? type.variants : [type]))
      .flatMap((type) => ("kind" in type && type.kind === "array" && "ref" in type.items ? [type.items.ref] : [])),
  );
  for (const [name, type] of Object.entries(document.types)) {
    const unnamed = type.fields.findIndex((field) => field.unnamed === true);
    if (unnamed >= 0 && !rows.has(name)) refuse(`$.types${pathKey(name)}.fields[${unnamed}].unnamed`, "is given in a type that is no rowset's row: only a result column may have no name.");
  }
}

/** What a function's declaration declares, as a claim names it. @param {{ readonly function: string, readonly column?: string }} declaration */
const functionDeclared = ({ function: name, column }) =>
  column === undefined ? name : `${name}.${/[.[\]]/.test(column) ? `[${column.replaceAll("]", "]]")}]` : column}`;

/**
 * Each declaration is given once and lists its own file, and each claim that rests on one names one the document holds.
 * @param {IrDocument} document
 */
function declarations(document) {
  const { columns = [], endpoints = [], parameters = [], functions = [] } = document.declarations ?? {};
  /**
   * @param {string} list
   * @param {string} key
   * @param {readonly { readonly schema: string, readonly files: { readonly [file: string]: string } }[]} declared
   * @param {readonly string[]} names
   */
  const each = (list, key, declared, names) => {
    for (const [i, { schema, files }] of declared.entries()) {
      if (!Object.hasOwn(files, schema)) refuse(`$.declarations.${list}[${i}].files`, `has no hash of ${quoted(schema)}, the schema file itself: it lists every file the declaration read.`);
    }
    const twice = repeated(names);
    if (twice >= 0) refuse(`$.declarations.${list}[${twice}].${key}`, `declares ${names[twice]} twice: each is declared once.`);
    return new Set(names);
  };
  const known = {
    "column-json": { list: "columns", names: each("columns", "column", columns, columns.map((c) => c.column)) },
    "endpoint-json": { list: "endpoints", names: each("endpoints", "url", endpoints, endpoints.map((e) => `${e.method} ${e.url}`)) },
    "parameter-json": { list: "parameters", names: each("parameters", "parameter", parameters, parameters.map((p) => p.parameter)) },
    "function-json": { list: "functions", names: each("functions", "function", functions, functions.map(functionDeclared)) },
  };
  for (const [i, { schema, document: service }] of endpoints.entries()) {
    if (service !== undefined && service.openapi !== schema) refuse(`$.declarations.endpoints[${i}].schema`, `is ${quoted(schema)}, but an operation's schema is its document, ${quoted(service.openapi)}.`);
  }
  if (parameters.length === 0 && document.objects.some((object) => object.parameters.some((parameter) => parameter.content !== undefined))) {
    refuse("$.declarations.parameters", "is missing: a document that gives a parameter's declared content lists the parameters it declares.");
  }
  for (const [i, { setting, via }] of document.overrides.entries()) {
    if (!(setting in known)) continue;
    const { list, names } = known[/** @type {keyof typeof known} */ (setting)];
    if (via === undefined || !names.has(via)) refuse(`$.overrides[${i}].via`, `${via === undefined ? "is missing" : `is ${quoted(via)}`}, but a ${quoted(setting)} claim names what it rests on in $.declarations.${list}.`);
  }
}

/** Each table type named is held, and each held is named and whole. @param {IrDocument} document */
function tableTypes(document) {
  const held = document.tableTypes ?? {};
  const named = new Set();
  for (const [i, object] of document.objects.entries()) {
    for (const [j, parameter] of object.parameters.entries()) {
      const at = `$.objects[${i}].parameters[${j}]`;
      if (parameter.tableType !== undefined && !Object.hasOwn(held, parameter.tableType)) refuse(`${at}.tableType`, `is ${quoted(parameter.tableType)}, which names no table type in $.tableTypes.`);
      named.add(parameter.tableType);
      const { type } = parameter;
      const row = "kind" in type && type.kind === "array" && "ref" in type.items ? document.types[type.items.ref] : undefined;
      const ofItsRows = row?.identity?.tableType !== undefined && row.identity.tableType === parameter.tableType;
      if (references(type).length > 0 && !ofItsRows) refuse(`${at}.type`, "refers to a named type, which only a table-valued parameter does: an array of the rows of the table type its tableType names.");
    }
  }
  for (const [name, type] of Object.entries(document.types)) {
    const key = type.identity?.tableType;
    if (key === undefined) continue;
    if (!Object.hasOwn(held, key)) refuse(`$.types${pathKey(name)}.identity.tableType`, `is ${quoted(key)}, which names no table type in $.tableTypes.`);
    const other = type.fields.findIndex((field) => !isColumnType(field.type));
    if (other >= 0) refuse(`$.types${pathKey(name)}.fields[${other}].type`, "is neither a scalar nor JSON text, but a column of a table type's row is one of the two.");
  }
  for (const [key, type] of Object.entries(held)) {
    const at = `$.tableTypes${pathKey(key)}`;
    if (!named.has(key)) refuse(at, "is a table type no parameter takes; a document defines only those its parameters take.");
    const columns = type.columns.map((column) => folded(column.name));
    if (repeated(columns) >= 0) refuse(`${at}.columns`, "names a column twice; a table type's columns are named apart, ignoring case.");
    const unknown = type.keys.findIndex((k) => k.columns.some((column) => !columns.includes(folded(column))));
    if (unknown >= 0) refuse(`${at}.keys[${unknown}].columns`, "names a column the type doesn't have.");
  }
}

/** Whether a type is one a table type's column has: a scalar or JSON text. @param {IrType} type */
const isColumnType = (type) => "kind" in type && !["array", "tuple", "record", "union", "any-json", "import", "unknown"].includes(type.kind);

/**
 * The definitions of the users' types a parameter or a column names: each named is held, a collection as the one the type's SQL
 * names, and each held is named; and each assembly held is one a CLR type's class is in, or one such an assembly refers to.
 * @param {IrDocument} document
 */
function userTypes(document) {
  const { xmlSchemaCollections: collections = {}, clrTypes = {}, assemblies = {} } = document;
  const named = { collections: new Set(), clrTypes: new Set() };
  /**
   * @param {string} at
   * @param {{ readonly type?: IrType, readonly xmlSchemaCollection?: string, readonly clrType?: string }} typed
   */
  const check = (at, { type, xmlSchemaCollection: collection, clrType }) => {
    if (collection !== undefined) {
      const definition = Object.hasOwn(collections, collection) ? collections[collection] : undefined;
      if (definition === undefined) return refuse(`${at}.xmlSchemaCollection`, `is ${quoted(collection)}, which names no collection in $.xmlSchemaCollections.`);
      const sql = type !== undefined && "kind" in type && type.kind === "xml" ? type.sql : undefined;
      const typedBy = /^xml\((?:DOCUMENT )?([^]*)\)$/i.exec(sql ?? "")?.[1];
      if (typedBy === undefined || folded(typedBy) !== folded(`${definition.schema}.${definition.name}`)) refuse(`${at}.xmlSchemaCollection`, `is ${quoted(collection)}, but the type isn't xml typed by that collection.`);
      named.collections.add(collection);
    }
    if (clrType !== undefined) {
      if (!Object.hasOwn(clrTypes, clrType)) refuse(`${at}.clrType`, `is ${quoted(clrType)}, which names no type in $.clrTypes.`);
      named.clrTypes.add(clrType);
    }
  };
  for (const [i, object] of document.objects.entries()) {
    for (const [j, parameter] of object.parameters.entries()) {
      const at = `$.objects[${i}].parameters[${j}]`;
      check(at, parameter);
    }
  }
  for (const [key, type] of Object.entries(document.tableTypes ?? {})) {
    for (const [i, column] of type.columns.entries()) check(`$.tableTypes${pathKey(key)}.columns[${i}]`, column);
  }
  for (const key of Object.keys(collections)) if (!named.collections.has(key)) refuse(`$.xmlSchemaCollections${pathKey(key)}`, "is a collection nothing is typed by; a document defines only those its parameters take.");
  for (const key of Object.keys(clrTypes)) if (!named.clrTypes.has(key)) refuse(`$.clrTypes${pathKey(key)}`, "is a type nothing is of; a document defines only those its parameters take.");

  const reached = new Set();
  const pending = Object.values(clrTypes).map((type) => type.assembly);
  for (let name = pending.pop(); name !== undefined; name = pending.pop()) {
    // An assembly the document doesn't hold is the server's own, which it leaves out.
    const assembly = Object.hasOwn(assemblies, name) ? assemblies[name] : undefined;
    if (assembly === undefined || reached.has(name)) continue;
    reached.add(name);
    pending.push(...assembly.references);
  }
  for (const [key, assembly] of Object.entries(assemblies)) {
    if (repeated(assembly.references.map(folded)) >= 0) refuse(`$.assemblies${pathKey(key)}.references`, "names an assembly twice; its references are each listed once, ignoring case as the server compares them.");
    if (!reached.has(key)) refuse(`$.assemblies${pathKey(key)}`, "is an assembly no CLR type's class is in or depends on; a document holds only those.");
  }
}
