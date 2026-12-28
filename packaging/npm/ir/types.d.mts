// Written by packaging/npm/generate-ir.mjs from https://haruspex.tools/schemas/ir/0.49.schema.json. Don't edit it.

/**
 * A number the IR gives as a fact about a value (a bound, a step, a member of a value set), as its exact decimal text. A
 * JavaScript number can't hold every one: 99999999999999999999999999999999999999, the most a decimal(38, 0) holds, becomes the
 * double below it, and a check written with those digits would refuse a value the server may return.
 */
export type IrNumber = {
  readonly text: string;
};

/**
 * An IR file of version 0.49, 0.48, 0.47 or 0.46: the shapes haruspex inferred for a set of database objects, of
 * one database or combining two, (0.47) a combined field's side that says optional, (0.48) the definitions of the
 * xml schema collections, CLR types and assemblies its parameters take, and (0.49) a parameter's JSON inferred
 * from what the body reads, a whole number, a number's step and a compatibility level declared in the config
 * file. The format is described in src/Haruspex.Ir/README.md.
 * Wider than the format: the reader also checks `allOf`, `anyOf`, `dependentRequired`.
 */
export type IrDocument = {
  /**
   * The IR's version, which a reader checks before anything else, the oldest that says all the document says: 0.49
   * for a document in which a parameter has inferred content or says why it hasn't, a number is whole or has a
   * step, a table type's column is JSON text, a value may be null for a key it can't use (key-unusable) or in a row
   * its table never checked (proposed-row), a value or a result is unknown because the database refuses its SQL
   * (refused), or a source's compatibility level is declared, its collation is given or something is assumed of it,
   * else 0.48 for one holding the definition of an xml schema collection, a CLR type or an assembly, else 0.47 for
   * one in which a field's side says optional, else 0.46.
   */
  readonly "irVersion": "0.46" | "0.47" | "0.48" | "0.49";
  /**
   * Where the shapes were inferred from.
   * Wider than the format: the reader also checks `dependentRequired`, `not`.
   */
  readonly "source": {
    /** The SQL dialect, such as tsql. */
    readonly "dialect": string;
    readonly "writtenBy"?: IrBuild;
    /**
     * Where the source was read from, as the config file names it: relative to its folder, /-separated (0.25). Left
     * out when not known, and for a source read from several folders.
     */
    readonly "path"?: string;
    /**
     * For a source read from several folders of scripts as one database, the folders, each by its name as found on
     * disk relative to the config file's folder, /-separated, as the locations name it, sorted (0.32). Every location
     * into the source's scripts is then relative to the config file's folder, and so begins with the folder listed,
     * rather than relative to one folder read. Left out for a source read from one folder, a project or a package,
     * which path names.
     * Wider than the format: the reader also checks `minItems`, `uniqueItems`.
     */
    readonly "paths"?: ReadonlyArray<string>;
    /**
     * The file name of the package the source was read from, such as a DACPAC. Left out for a source that is not a
     * package.
     */
    readonly "package"?: string;
    /**
     * The SHA-256 of the package's bytes. Given exactly when package is.
     * Wider than the format: the reader also checks `pattern`.
     */
    readonly "sha256"?: string;
    /**
     * The packages the package refers to, found or not, sorted by name and then database. Left out when there are
     * none.
     * Wider than the format: the reader also checks `minItems`.
     */
    readonly "references"?: ReadonlyArray<IrPackageReference>;
    /**
     * The packages the config file declared builds, of those the source read: its package and the references found,
     * by the names they give them, sorted (0.31). Their primary keys and unique constraints are claimed on the user's
     * word. Left out when none is declared.
     * Wider than the format: the reader also checks `minItems`, `uniqueItems`.
     */
    readonly "builds"?: ReadonlyArray<string>;
    /**
     * The database's compatibility level as the config file declares it, such as 120, for a source that doesn't
     * record one (0.49). Every claim assumes it. Left out when none is declared, and when the source records its own,
     * which is used instead.
     * Wider than the format: the reader also checks `maximum`, `minimum`.
     */
    readonly "compatibilityLevel"?: number;
    /**
     * The database's default collation, such as Latin1_General_100_CI_AS (0.49), whose code page decides which
     * characters a char or varchar keeps. Given only where a parameter is one, or a key of a parameter's JSON is read
     * as one without a collation of its own. In a document that has one, leaving it out says that it isn't known; in
     * any other, that nothing needs it.
     * Wider than the format: the reader also checks `minLength`.
     */
    readonly "collation"?: string;
    /**
     * What the config file has the tool assume of the database, though the server doesn't promise it, by the
     * dialect's name for each, such as scansFindEachKeyOnce, sorted (0.49). The claims rest on each. Left out when
     * nothing is assumed.
     * Wider than the format: the reader also checks `minItems`, `uniqueItems`.
     */
    readonly "assumptions"?: ReadonlyArray<string>;
    /**
     * The options the callers' sessions are declared to set, by the dialect's name for each: true for on, false for
     * off. Left out when none is declared.
     * Wider than the format: the reader also checks `minProperties`.
     */
    readonly "session"?: {
      readonly [key: string]: boolean;
    };
    /**
     * The SHA-256 of each script file the document's locations point into, by its path as a location writes it
     * (relative to the folder read, or to the config file's folder when paths is given), of its text with LF line
     * endings in UTF-8 (0.25). Left out when there are none.
     * Wider than the format: the reader also checks `minProperties`.
     */
    readonly "files"?: {
      readonly [key: string]: string;
    };
    /**
     * For a document combining two databases (0.24), where the other, the baseline, was read from.
     * Wider than the format: the reader also checks `dependentRequired`, `not`.
     */
    readonly "baseline"?: {
      /** The SQL dialect, such as tsql. */
      readonly "dialect": string;
      readonly "writtenBy"?: IrBuild;
      /**
       * Where the source was read from, as the config file names it: relative to its folder, /-separated (0.25). Left
       * out when not known, and for a source read from several folders.
       */
      readonly "path"?: string;
      /**
       * For a source read from several folders of scripts as one database, the folders, each by its name as found on
       * disk relative to the config file's folder, /-separated, as the locations name it, sorted (0.32). Every location
       * into the source's scripts is then relative to the config file's folder, and so begins with the folder listed,
       * rather than relative to one folder read. Left out for a source read from one folder, a project or a package,
       * which path names.
       * Wider than the format: the reader also checks `minItems`, `uniqueItems`.
       */
      readonly "paths"?: ReadonlyArray<string>;
      /**
       * The file name of the package the source was read from, such as a DACPAC. Left out for a source that is not a
       * package.
       */
      readonly "package"?: string;
      /**
       * The SHA-256 of the package's bytes. Given exactly when package is.
       * Wider than the format: the reader also checks `pattern`.
       */
      readonly "sha256"?: string;
      /**
       * The packages the package refers to, found or not, sorted by name and then database. Left out when there are
       * none.
       * Wider than the format: the reader also checks `minItems`.
       */
      readonly "references"?: ReadonlyArray<IrPackageReference>;
      /**
       * The packages the config file declared builds, of those the source read: its package and the references found,
       * by the names they give them, sorted (0.31). Their primary keys and unique constraints are claimed on the user's
       * word. Left out when none is declared.
       * Wider than the format: the reader also checks `minItems`, `uniqueItems`.
       */
      readonly "builds"?: ReadonlyArray<string>;
      /**
       * The database's compatibility level as the config file declares it, such as 120, for a source that doesn't
       * record one (0.49). Every claim assumes it. Left out when none is declared, and when the source records its own,
       * which is used instead.
       * Wider than the format: the reader also checks `maximum`, `minimum`.
       */
      readonly "compatibilityLevel"?: number;
      /**
       * The database's default collation, such as Latin1_General_100_CI_AS (0.49), whose code page decides which
       * characters a char or varchar keeps. Given only where a parameter is one, or a key of a parameter's JSON is read
       * as one without a collation of its own. In a document that has one, leaving it out says that it isn't known; in
       * any other, that nothing needs it.
       * Wider than the format: the reader also checks `minLength`.
       */
      readonly "collation"?: string;
      /**
       * What the config file has the tool assume of the database, though the server doesn't promise it, by the
       * dialect's name for each, such as scansFindEachKeyOnce, sorted (0.49). The claims rest on each. Left out when
       * nothing is assumed.
       * Wider than the format: the reader also checks `minItems`, `uniqueItems`.
       */
      readonly "assumptions"?: ReadonlyArray<string>;
      /**
       * The options the callers' sessions are declared to set, by the dialect's name for each: true for on, false for
       * off. Left out when none is declared.
       * Wider than the format: the reader also checks `minProperties`.
       */
      readonly "session"?: {
        readonly [key: string]: boolean;
      };
      /**
       * The SHA-256 of each script file the document's locations point into, by its path as a location writes it
       * (relative to the folder read, or to the config file's folder when paths is given), of its text with LF line
       * endings in UTF-8 (0.25). Left out when there are none.
       * Wider than the format: the reader also checks `minProperties`.
       */
      readonly "files"?: {
        readonly [key: string]: string;
      };
    };
  };
  readonly "objects": ReadonlyArray<IrObject>;
  /** The named object types, by name. */
  readonly "types": {
    readonly [key: string]: IrObjectType;
  };
  /**
   * The table types the parameters take, by the key a parameter's tableType names (0.26). Given exactly when a
   * parameter takes a table type.
   * Wider than the format: the reader also checks `minProperties`.
   */
  readonly "tableTypes"?: {
    readonly [key: string]: IrTableType;
  };
  /**
   * The xml schema collections the parameters and table types' columns are typed by, where the source gives their
   * schemas, by the key an xmlSchemaCollection names (0.48). Given exactly when something names one.
   * Wider than the format: the reader also checks `minProperties`.
   */
  readonly "xmlSchemaCollections"?: {
    readonly [key: string]: IrXmlSchemaCollection;
  };
  /**
   * The CLR user-defined types the parameters and table types' columns are of, by the key a clrType names (0.48).
   * Given exactly when something names one.
   * Wider than the format: the reader also checks `minProperties`.
   */
  readonly "clrTypes"?: {
    readonly [key: string]: IrClrType;
  };
  /**
   * The assemblies the CLR types' classes are in, and every one those reference that SQL Server doesn't provide
   * itself, by name (0.48). Given exactly when clrTypes is.
   * Wider than the format: the reader also checks `minProperties`.
   */
  readonly "assemblies"?: {
    readonly [key: string]: IrAssembly;
  };
  readonly "declarations"?: IrDeclarations;
  readonly "unknowns": ReadonlyArray<IrUnknown>;
  readonly "overrides": ReadonlyArray<IrOverride>;
  /** The folds the canonical value sets name, by name: how a collation compares a column's strings (0.20). */
  readonly "folds": {
    readonly [key: string]: IrFold;
  };
};

/**
 * The build of the tool that wrote the source's claims (0.30). Every document the command line writes names its
 * own; one a program writes through the library may leave it out, and a baseline's is left out when not known. A
 * document that names its baseline's names its own.
 */
export type IrBuild = {
  /**
   * The tool's version, as it says it, without the commit.
   * Wider than the format: the reader also checks `minLength`.
   */
  readonly "version": string;
  /**
   * The whole commit the build was made from; left out when the build didn't know it.
   * Wider than the format: the reader also checks `pattern`.
   */
  readonly "commit"?: string;
};

/** A package the source's package refers to. */
export type IrPackageReference = {
  /** Its file name, as the referring package names it. */
  readonly "package": string;
  /**
   * The SHA-256 of the package read for it; left out when none was found.
   * Wider than the format: the reader also checks `pattern`.
   */
  readonly "sha256"?: string;
  /**
   * Left out for the same database; otherwise the other database, by name or SQLCMD variable, as the reference
   * names it.
   */
  readonly "database"?: string;
};

/** A typed object: a procedure of the database, or a query file of the application. */
export type IrObject = {
  /** Its identity: a procedure's name in the database, or a query file's path relative to its config file's folder. */
  readonly "id": string;
  /** The name settled for generated code. */
  readonly "name": string;
  readonly "kind": "procedure" | "query";
  /** Where it is defined, as path:line:column. */
  readonly "at": string;
  /**
   * The database's description of the procedure (0.33), from an extended property; left out when it has none.
   * Wider than the format: the reader also checks `minLength`.
   */
  readonly "description"?: string;
  /** What a query runs, as one batch, with LF line endings; only a query has it, and a query always does. */
  readonly "text"?: string;
  /** Whether a call may end with a return code other than 0. */
  readonly "returnsCode": boolean;
  readonly "parameters": ReadonlyArray<IrParameter>;
  /** Its result sets in order, or null when they cannot be listed; named all or none. */
  readonly "results": null | ReadonlyArray<IrResult>;
} & (
  | { readonly "kind": "query"; readonly "text": string }
  | { readonly "kind": "procedure"; readonly "text"?: never }
);

/**
 * A named object type.
 * Wider than the format: the reader also checks `if`, `then`.
 */
export type IrObjectType = {
  readonly "kind": "object";
  /** Whether the type refers to itself; left out when it doesn't. */
  readonly "recursive"?: boolean;
  /** Whether the config file gave the type its name; left out when the naming rules did. */
  readonly "nameDeclared"?: boolean;
  /**
   * Whether its values may hold keys it doesn't list, of any value (0.28): JSON a column is declared to hold; left
   * out when they hold only its fields' keys.
   */
  readonly "open"?: boolean;
  readonly "identity"?: IrIdentity;
  readonly "fields": ReadonlyArray<IrField>;
};

/** A table type's definition (0.26): what a table-valued parameter of it takes. */
export type IrTableType = {
  /** The schema it is defined in. */
  readonly "schema": string;
  /** Its name within its schema. */
  readonly "name": string;
  /** Where it is defined, as path:line:column. */
  readonly "at": string;
  /**
   * Its columns in the order declared, which is the order a client sends them in.
   * Wider than the format: the reader also checks `minItems`.
   */
  readonly "columns": ReadonlyArray<IrTableColumn>;
  readonly "keys": ReadonlyArray<IrTableKey>;
  /** Its CHECK constraints' conditions, each as written, on one line. */
  readonly "checks": ReadonlyArray<string>;
};

/** An xml schema collection's definition (0.48): each of its schema documents, as the digest of a canonical form. */
export type IrXmlSchemaCollection = {
  /** The schema it is defined in. */
  readonly "schema": string;
  /** Its name within its schema. */
  readonly "name": string;
  /** Where it is created, as path:line:column. */
  readonly "at": string;
  /**
   * Its schema documents in the order given: those it was created with, then those each ALTER XML SCHEMA COLLECTION
   * ... ADD gave it.
   * Wider than the format: the reader also checks `minItems`.
   */
  readonly "schemas": ReadonlyArray<IrXmlSchema>;
};

/** A CLR user-defined type's definition (0.48): the assembly and class its values come from. */
export type IrClrType = {
  /** The schema it is defined in. */
  readonly "schema": string;
  /** Its name within its schema. */
  readonly "name": string;
  /** Where it is created, as path:line:column. */
  readonly "at": string;
  /** The name of the assembly its class is in, a key of assemblies. */
  readonly "assembly": string;
  /** Its class, with its namespace. */
  readonly "class": string;
};

/**
 * An assembly a CLR type's class is in, or one such an assembly references (0.48). A document that holds a CLR
 * type holds every assembly its values come from.
 */
export type IrAssembly = {
  /** Where it is created, as path:line:column. */
  readonly "at": string;
  /** Its version, as its own metadata gives it. */
  readonly "version": string;
  /**
   * The SHA-256 of its bytes, in lower-case hexadecimal.
   * Wider than the format: the reader also checks `pattern`.
   */
  readonly "sha256": string;
  readonly "permissionSet": "safe" | "external-access" | "unsafe";
  /**
   * The assemblies it references that SQL Server doesn't provide itself, by name, sorted by ordinal order: each a
   * key of assemblies.
   */
  readonly "references": ReadonlyArray<string>;
};

/**
 * What the document declares JSON to be (0.28, 0.36, 0.37, 0.40): each list a person's declarations of one kind,
 * with the files each read. Left out when nothing is declared, and each list in it left out when empty.
 * Wider than the format: the reader also checks `minProperties`.
 */
export type IrDeclarations = {
  /**
   * The columns the config file declares to hold JSON of a schema, sorted by column (0.28).
   * Wider than the format: the reader also checks `minItems`.
   */
  readonly "columns"?: ReadonlyArray<IrColumnDeclaration>;
  /**
   * The external REST endpoints the config file declares a response for, sorted by method and then url (0.36).
   * Wider than the format: the reader also checks `minItems`.
   */
  readonly "endpoints"?: ReadonlyArray<IrEndpointDeclaration>;
  /**
   * The procedures' and functions' parameters declared to hold JSON of a schema, sorted by parameter (0.37).
   * Wider than the format: the reader also checks `minItems`.
   */
  readonly "parameters"?: ReadonlyArray<IrParameterDeclaration>;
  /**
   * The CLR functions' values and table functions' columns declared to return JSON of a schema, sorted by function
   * and then column, a value before any column (0.40).
   * Wider than the format: the reader also checks `minItems`.
   */
  readonly "functions"?: ReadonlyArray<IrFunctionDeclaration>;
};

/**
 * A place whose claim rests on something that could not be typed: its type is unknown, or its type is known and
 * it may be null because of the unknown.
 */
export type IrUnknown = {
  /** The id of the object it belongs to. */
  readonly "object": string;
  /** Where in the object, in the IR's path syntax. */
  readonly "path": string;
  readonly "reason": "unsupported-statement" | "external-code" | "redefined" | "unsupported-query" | "unsupported-expression" | "unsupported-source" | "unsupported-sql-type" | "unresolved-table" | "unresolved-column" | "unnamed-column" | "duplicate-column" | "unresolved-recursion" | "json-shape-unknown" | "caller-temp-table" | "varying-results" | "dynamic-sql" | "procedure-variable" | "system-procedure" | "missing-procedure" | "ambiguous-procedure" | "trigger-results" | "hidden-column" | "encrypted-definition" | "sqlcmd-variable" | "undecided-parameter" | "refused";
  /** A human-readable explanation. */
  readonly "detail": string;
  /** The source location of the construct. */
  readonly "at": string;
};

/** A claim the config file made rather than inference. */
export type IrOverride = {
  /** The id of the object it applies to. */
  readonly "object": string;
  /** Where in the object, in the IR's path syntax. */
  readonly "path": string;
  readonly "setting": "not-null" | "type" | "exact-values" | "results" | "column-json" | "endpoint-json" | "parameter-json" | "function-json";
  /**
   * What the claim rests on, when not the object's own declaration: the procedure whose declared results it
   * includes, or (0.28) the declared column it reads.
   */
  readonly "via"?: string;
  /** The reason given in the config file. */
  readonly "why"?: string;
};

/**
 * How a collation compares a column's strings. A string's canonical form drops each character of ignored, puts a
 * class's name in place of each character of that class, keeps every other character, and then drops trailing
 * spaces (U+0020), in that order.
 */
export type IrFold = {
  /** The characters ignored, in ordinal order. */
  readonly "ignored": string;
  /** The characters of each class, in ordinal order, by the class's name, which is what they become. */
  readonly "classes": {
    readonly [key: string]: string;
  };
};

/**
 * A declared parameter.
 * Wider than the format: the reader also checks `dependentRequired`, `dependentSchemas`, `if`, `not`, `then`.
 */
export type IrParameter = {
  /** Its name as declared, with its sigil. */
  readonly "name": string;
  /**
   * The database's description of the parameter (0.33), from an extended property; left out when it has none.
   * Wider than the format: the reader also checks `minLength`.
   */
  readonly "description"?: string;
  readonly "type": IrType;
  /** For a table-valued parameter (0.26), the key of its type's definition in tableTypes; left out for any other. */
  readonly "tableType"?: string;
  /**
   * For a parameter of xml typed by a collection whose definition the document holds (0.48), the key of that
   * definition in xmlSchemaCollections; left out for any other.
   */
  readonly "xmlSchemaCollection"?: string;
  /**
   * For a parameter of a CLR user-defined type whose definition the document holds (0.48), the key of that
   * definition in clrTypes; left out for any other.
   */
  readonly "clrType"?: string;
  /**
   * For a parameter declared to hold JSON of a schema (0.37), what a non-null value of it parses to, as declared;
   * left out for any other.
   */
  readonly "content"?: IrType;
  /**
   * For a parameter no declaration covers whose every use is a read of it as JSON that inference follows (0.49),
   * what a non-null value of it parses to, as those reads take it; never beside content, and left out for any
   * other.
   */
  readonly "inferredContent"?: IrType;
  readonly "contentNotInferred"?: IrContentNotInferred;
  /** Whether the caller may omit it. */
  readonly "hasDefault": boolean;
  /** Whether it is an output parameter. */
  readonly "output": boolean;
  /**
   * True when a NULL argument fails every call (0.43), given with refusedBy, and never written false: left out, the
   * parameter may be NULL.
   */
  readonly "refusesNull"?: true;
  /**
   * When refusesNull is true (0.43), each statement that ends a path a NULL argument takes with an error, in the
   * order of the body: at least one.
   * Wider than the format: the reader also checks `minItems`.
   */
  readonly "refusedBy"?: ReadonlyArray<IrRefusal>;
  /**
   * When the body tests the parameter for NULL but a NULL may still not fail the call (0.43), why: reasons of the
   * rule null-accepted. Never beside refusesNull; it explains, and claims nothing its absence doesn't.
   * Wider than the format: the reader also checks `minItems`.
   */
  readonly "acceptedBecause"?: ReadonlyArray<IrAcceptedNull>;
  /**
   * For a refused parameter (refusesNull) whose declared default is the literal NULL (0.45): a call that leaves it
   * out sends NULL and fails, so it may not be left out. Written only there: its absence says nothing of what the
   * default is.
   */
  readonly "defaultRefused"?: true;
};

/**
 * One result set.
 * Wider than the format: the reader also checks `not`.
 */
export type IrResult = {
  /**
   * The set's name, a key of the object its function returns; left out when the object's sets are unnamed, and
   * given for all of them or none.
   * Wider than the format: the reader also checks `pattern`.
   */
  readonly "name"?: string;
  readonly "encoding": "rowset" | "json";
  readonly "type": IrType;
  /** Whether the result can arrive with no value at all, as FOR JSON over no rows does, though its set arrives. */
  readonly "mayBeAbsent": boolean;
  /**
   * Why the result can arrive with no value at all: no-rows.
   * Wider than the format: the reader also checks `minItems`.
   */
  readonly "absentBecause"?: ReadonlyArray<IrReason>;
  /** Whether the result set may be missing from what arrives, so that the sets after it arrive in its place. */
  readonly "mayBeMissing": boolean;
  /**
   * Why the result set may be missing: not-run, not-in-both or declared.
   * Wider than the format: the reader also checks `minItems`.
   */
  readonly "missingBecause"?: ReadonlyArray<IrReason>;
  readonly "cardinality": "many" | "at-most-one" | "one";
} & (
  | { readonly "mayBeAbsent": true; readonly "mayBeMissing": true; readonly "absentBecause": ReadonlyArray<IrReason>; readonly "missingBecause": ReadonlyArray<IrReason> }
  | { readonly "mayBeAbsent": true; readonly "mayBeMissing": false; readonly "absentBecause": ReadonlyArray<IrReason>; readonly "missingBecause"?: never }
  | { readonly "mayBeAbsent": false; readonly "mayBeMissing": true; readonly "missingBecause": ReadonlyArray<IrReason>; readonly "absentBecause"?: never }
  | { readonly "mayBeAbsent": false; readonly "mayBeMissing": false; readonly "absentBecause"?: never; readonly "missingBecause"?: never }
);

/**
 * Where a type comes from: the database object it belongs to, keyed by the object's kind, and the path to it
 * there.
 * Wider than the format: the reader also checks `maxProperties`.
 */
export type IrIdentity = {
  /** The procedure the type belongs to. */
  readonly "procedure"?: string;
  /** The function the type belongs to. */
  readonly "function"?: string;
  /** The query the type belongs to. */
  readonly "query"?: string;
  /** The tableType the type belongs to. */
  readonly "tableType"?: string;
  /** The path to the type, in the IR's path syntax. */
  readonly "path": string;
} & (
  | { readonly "procedure": string }
  | { readonly "function": string }
  | { readonly "query": string }
  | { readonly "tableType": string }
);

/**
 * A field of an object type.
 * Wider than the format: the reader also checks `dependentSchemas`, `not`.
 */
export type IrField = {
  /** The key or column name; left out for a result column without one, which says it is unnamed. */
  readonly "name"?: string;
  /**
   * A result column without a name, which SQL Server sends with the empty name and describes with none (0.44): it
   * is a column of a rowset's row, read by its place, and has no name. Left out for a field with a name.
   */
  readonly "unnamed"?: true;
  /**
   * The database's description of the one column the field is, unchanged (0.33), from an extended property; left
   * out when it has none, and for a field derived from several columns or an expression.
   * Wider than the format: the reader also checks `minLength`.
   */
  readonly "description"?: string;
  readonly "type": IrType;
  readonly "presence": "always" | "omitted-when-null" | "optional";
  /**
   * For an optional key of a parameter's inferred JSON (0.49): a strict read would require it, where none is
   * certain to run, so a value without it may fail. Left out when false.
   */
  readonly "mayBeRequired"?: true;
  /** Whether the value can be null. */
  readonly "nullable": boolean;
  readonly "nullableBecause"?: IrReasons;
  /**
   * For a key of a parameter's inferred JSON (0.49): each way the procedure reads its value as a scalar, no two
   * alike, sorted by how, then by SQL type and then by collation. Left out for every other field and for a key read
   * only as an object or an array. On a key that takes a scalar, a list left out means that the reads aren't given,
   * never that there are none.
   * Wider than the format: the reader also checks `minItems`.
   */
  readonly "reads"?: ReadonlyArray<IrKeyRead>;
  readonly "from"?: IrFrom;
  /**
   * In a document combining two databases (0.25), the field as each gave it; a side is left out where that database
   * doesn't return the key.
   * Wider than the format: the reader also checks `minProperties`.
   */
  readonly "sides"?: {
    readonly "baseline"?: IrSide;
    readonly "candidate"?: IrSide;
  };
} & (
  | { readonly "nullable": true; readonly "nullableBecause": IrReasons }
  | { readonly "nullable": false; readonly "nullableBecause"?: never }
);

/**
 * A column of a table type.
 * Wider than the format: the reader also checks `dependentSchemas`.
 */
export type IrTableColumn = {
  /** Its name as declared. */
  readonly "name": string;
  /** Its type as the database spells it; left out only for a computed column. */
  readonly "sql"?: string;
  /**
   * Its type: a scalar, or for a column of json or vector(n) JSON text (0.49), as a parameter of that type is; left
   * out when it isn't modelled.
   */
  readonly "type"?: IrScalar | IrJsonText;
  /** Whether a row may hold NULL in it. */
  readonly "nullable": boolean;
  readonly "generated"?: "identity" | "computed" | "rowversion";
  /** The collation its strings compare under, when known; left out otherwise. */
  readonly "collation"?: string;
  /**
   * For a column of xml typed by a collection whose definition the document holds (0.48), the key of that
   * definition in xmlSchemaCollections; left out otherwise.
   */
  readonly "xmlSchemaCollection"?: string;
  /**
   * For a column of a CLR user-defined type whose definition the document holds (0.48), the key of that definition
   * in clrTypes; left out otherwise.
   */
  readonly "clrType"?: string;
} & (
  | { readonly "sql": string }
  | { readonly "generated": "computed" }
);

/** A key of a table type: columns whose values no two rows may share. */
export type IrTableKey = {
  /** Wider than the format: the reader also checks `minItems`. */
  readonly "columns": ReadonlyArray<string>;
  /** Whether a row whose key another has is dropped without an error; left out when false. */
  readonly "ignoresDuplicates"?: boolean;
};

/** One schema document of a collection (0.48). */
export type IrXmlSchema = {
  /** Its targetNamespace, empty when it has none. */
  readonly "targetNamespace": string;
  /**
   * The SHA-256 of its canonical form, in lower-case hexadecimal.
   * Wider than the format: the reader also checks `pattern`.
   */
  readonly "sha256": string;
};

/** A column the config file declares to hold JSON of a schema (0.28). */
export type IrColumnDeclaration = {
  /** The column, as schema.table.column. */
  readonly "column": string;
  /** The schema file, relative to the folder of the config file, /-separated. */
  readonly "schema": string;
  /** The JSON Pointer to the schema used inside the file, when not the whole file. */
  readonly "pointer"?: string;
  /**
   * The SHA-256 of every schema file the declaration read, by its path, written as schema is.
   * Wider than the format: the reader also checks `minProperties`.
   */
  readonly "files": {
    readonly [key: string]: string;
  };
};

/**
 * An external REST endpoint the config file declares a response for (0.36): the type of the body a call of
 * sp_invoke_external_rest_endpoint reads into result.
 */
export type IrEndpointDeclaration = {
  /** The HTTP method. */
  readonly "method": "GET" | "POST" | "PUT" | "PATCH" | "DELETE";
  /**
   * The URL as the declaration writes it, each {name} standing for one segment of its path or one value of its
   * query.
   */
  readonly "url": string;
  /**
   * The schema file, relative to the folder of the config file, /-separated; for an operation of a service's
   * document, the document as the config file names it, which may be a URL.
   */
  readonly "schema": string;
  /**
   * The JSON Pointer to the schema used inside the file, when not the whole file; for an operation of a service's
   * document, its responses.
   */
  readonly "pointer"?: string;
  /**
   * The SHA-256 of every schema file the declaration read, by its path, written as schema is; for an operation,
   * every document it read, a URL by the URL.
   * Wider than the format: the reader also checks `minProperties`.
   */
  readonly "files": {
    readonly [key: string]: string;
  };
  readonly "document"?: IrServiceDocument;
};

/**
 * A procedure's or function's parameter declared to hold JSON of a schema (0.37): a claim about every caller,
 * which the body's reads of it take as given.
 */
export type IrParameterDeclaration = {
  /** The parameter, as schema.object.@name, a part that holds a dot or a bracket in brackets. */
  readonly "parameter": string;
  /** The schema file, relative to the folder of the config file, /-separated. */
  readonly "schema": string;
  /** The JSON Pointer to the schema used inside the file, when not the whole file. */
  readonly "pointer"?: string;
  /**
   * The SHA-256 of every schema file the declaration read, by its path, written as schema is.
   * Wider than the format: the reader also checks `minProperties`.
   */
  readonly "files": {
    readonly [key: string]: string;
  };
};

/**
 * JSON a CLR function is declared to return (0.40): a scalar function's value, or a table function's column. A
 * claim about the function's .NET code, which the generated code checks on every value; NULL stays the value's
 * own.
 */
export type IrFunctionDeclaration = {
  /** The function, as schema.function, a part that holds a dot or a bracket in brackets. */
  readonly "function": string;
  /** The table function's column; left out for a scalar function's value. */
  readonly "column"?: string;
  /** The schema file, relative to the folder of the config file, /-separated. */
  readonly "schema": string;
  /** The JSON Pointer to the schema used inside the file, when not the whole file. */
  readonly "pointer"?: string;
  /**
   * The SHA-256 of every schema file the declaration read, by its path, written as schema is.
   * Wider than the format: the reader also checks `minProperties`.
   */
  readonly "files": {
    readonly [key: string]: string;
  };
};

/** A type node: a reference to a named type, or a kind. */
export type IrType = IrRef | IrScalar | IrArray | IrTuple | IrRecord | IrUnion | IrJsonText | IrAnyJson | IrImport | IrUnknownType;

/**
 * For a parameter the body reads as JSON whose JSON isn't inferred (0.49), the first use that stops it; never
 * beside content or inferredContent, and left out for any other.
 */
export type IrContentNotInferred = {
  /** What kind of use it is. */
  readonly "because": "other-use" | "isjson-test" | "path-not-read" | "callee";
  /** The use, in words. */
  readonly "detail": string;
  /** Where it is, as path:line:column. */
  readonly "at": string;
};

/**
 * A statement that ends a path a NULL argument takes with an error the caller is handed (0.43). For people: only
 * refusesNull is compared.
 */
export type IrRefusal = {
  /** Where the statement is, as path:line:column. */
  readonly "at": string;
  /** The statement and its error in words from the SQL: THROW 50001, THROW, or RAISERROR severity 16. */
  readonly "error": string;
};

/** Why a NULL argument for a parameter the body tests for NULL may not fail the call (0.43). */
export type IrAcceptedNull = {
  readonly "rule": "null-accepted";
  /** The statement a NULL's path reaches that lets it through, as path:line:column. */
  readonly "at": string;
  /** What happens there, in words. */
  readonly "detail"?: string;
};

/** One reason a value can be null. A parameter's reason null-accepted is an acceptedNull, and no other value's. */
export type IrReason = {
  readonly "rule": "nullable-column" | "unmatched-row" | "unmatched-lateral-row" | "empty-subquery" | "all-fields-null" | "empty-aggregate" | "function-result" | "parameter" | "null-input" | "no-rows" | "not-run" | "variable" | "count-overflow" | "arithmetic-overflow" | "precision-loss" | "failed-conversion" | "subtotal-row" | "missing-for-action" | "proposed-row" | "no-branch-matched" | "null-literal" | "out-of-range" | "read-twice" | "null-when-equal" | "json-null-or-absent" | "empty-frame" | "window-edge" | "domain-error" | "too-few-values" | "unknown" | "declared" | "not-in-both" | "xml-value" | "session-state" | "computed-again" | "key-unusable";
  /** What the rule applies to: a column or a source location. */
  readonly "at": string;
  /**
   * What makes it so, in words, when there is more to say than the rule (0.29): for a value read from JSON at a
   * path, the steps that may find nothing or null.
   */
  readonly "detail"?: string;
};

/**
 * Why a value can be null, or a result absent: at least one reason.
 * Wider than the format: the reader also checks `minItems`.
 */
export type IrReasons = ReadonlyArray<IrReason>;

/** One way the procedure reads a key of a parameter's inferred JSON (0.49). */
export type IrKeyRead = {
  /**
   * with-column: a column of OPENJSON … WITH. json-value: JSON_VALUE, whose text of over 4,000 characters is NULL
   * and isn't cut. object: a read that keeps an object around the key whole, so the key's value is returned as it
   * was sent, converted to no type.
   */
  readonly "by": "with-column" | "json-value" | "object";
  /**
   * The scalar it is read as. Left out for a with-column whose type isn't known, which may keep any value; and for
   * every object, which isn't that: it has no type because it keeps the value whole.
   */
  readonly "type"?: IrScalar;
  /**
   * The collation a with-column writes for its column (COLLATE), whose code page decides which characters a char or
   * varchar keeps. Left out where it writes none: its text is then in the database's own.
   */
  readonly "collation"?: string;
  /** The read is certain to run in every call that sends the key. Left out when false. */
  readonly "certain"?: true;
} & (
  | { readonly "by": "with-column" }
  | { readonly "by": "json-value"; readonly "type": IrScalar; readonly "collation"?: never }
  | { readonly "by": "object"; readonly "type"?: never; readonly "collation"?: never }
);

/**
 * The table columns a value is read from, in the order the SQL first reads them (0.25). Left out when it reads
 * none directly.
 * Wider than the format: the reader also checks `minItems`.
 */
export type IrFrom = ReadonlyArray<IrSourceColumn>;

/**
 * A field as one of the two combined databases gives it (0.25). Optional (0.47) where that database may leave the
 * key out whatever its value.
 */
export type IrSide = {
  readonly "presence": "always" | "omitted-when-null" | "optional";
  /** Whether that database's value can be null. */
  readonly "nullable": boolean;
  readonly "nullableBecause"?: IrReasons;
  /** The value's SQL type there, when it is a scalar. */
  readonly "sql"?: string;
  readonly "from"?: IrFrom;
} & (
  | { readonly "nullable": true; readonly "nullableBecause": IrReasons }
  | { readonly "nullable": false; readonly "nullableBecause"?: never }
);

/**
 * A scalar with its logical kind, the SQL type it came from, and its facets.
 * Wider than the format: the reader also checks `anyOf`, `dependentSchemas`, `not`.
 */
export type IrScalar = {
  readonly "kind": "string" | "number" | "boolean" | "date" | "time" | "datetime" | "uuid" | "bytes" | "xml";
  readonly "format"?: "uint8" | "int16" | "int32" | "int64" | "decimal" | "float" | "local" | "offset";
  /** The source's own type, as written. */
  readonly "sql"?: string;
  readonly "length"?: IrLength;
  readonly "maxLength"?: IrLength;
  readonly "minLength"?: IrMinLength;
  readonly "digits"?: IrDigits;
  readonly "min"?: IrBound;
  readonly "max"?: IrBound;
  readonly "values"?: IrValues;
  readonly "whole"?: IrWhole;
  readonly "step"?: IrStep;
};

/** A string that holds JSON, with what it parses to when that is known. */
export type IrJsonText = {
  readonly "kind": "json-text";
  readonly "content"?: IrType;
};

/**
 * The service an endpoint is an operation of (0.42), when it is one of the service's OpenAPI document rather than
 * declared in endpoints; the endpoint's schema is then the document.
 */
export type IrServiceDocument = {
  /** The service's URL, as the SQL calls it, which each of the document's paths follows. */
  readonly "url": string;
  /** The OpenAPI document as the config file names it: a file relative to its folder, /-separated, or a URL. */
  readonly "openapi": string;
};

/** A reference to a named object type. */
export type IrRef = {
  /** The type's name in types. */
  readonly "ref": string;
};

/**
 * An array of items.
 * Wider than the format: the reader also checks `dependentSchemas`.
 */
export type IrArray = {
  readonly "kind": "array";
  readonly "items": IrType;
  /** Whether an item can be null; left out when none can. */
  readonly "itemsNullable"?: boolean;
  readonly "itemsNullableBecause"?: IrReasons;
  /**
   * For an array of a parameter's inferred JSON (0.49) whose items may be null: a strict read would fail on a null
   * item, where none is certain to run. Left out when false.
   */
  readonly "itemsMayBeNonNull"?: true;
  /** Wider than the format: the reader also checks `maximum`, `minimum`. */
  readonly "minItems"?: number;
  /** Wider than the format: the reader also checks `maximum`, `minimum`. */
  readonly "maxItems"?: number;
} & (
  | { readonly "itemsNullable": true; readonly "itemsNullableBecause": IrReasons }
  | { readonly "itemsNullable"?: false; readonly "itemsNullableBecause"?: never }
);

/** An array of a fixed length whose every position has its own type. */
export type IrTuple = {
  readonly "kind": "tuple";
  readonly "items": ReadonlyArray<IrElement>;
};

/** An object whose keys are data, every value of one type. */
export type IrRecord = {
  readonly "kind": "record";
  readonly "values": IrType;
  /** Whether a value can be null. */
  readonly "valuesNullable": boolean;
  readonly "valuesNullableBecause"?: IrReasons;
} & (
  | { readonly "valuesNullable": true; readonly "valuesNullableBecause": IrReasons }
  | { readonly "valuesNullable": false; readonly "valuesNullableBecause"?: never }
);

/** A value that has one of several types. */
export type IrUnion = {
  readonly "kind": "union";
  /** Wider than the format: the reader also checks `minItems`. */
  readonly "variants": ReadonlyArray<IrType>;
};

/** Any JSON value (0.28): an object, an array, a string, a number, a boolean or null, of any content. */
export type IrAnyJson = {
  readonly "kind": "any-json";
  /** Whether it is only ever an object or an array; left out when it may be any JSON value. */
  readonly "objectOrArray"?: boolean;
};

/** A schema the application already has, which the config file declared. */
export type IrImport = {
  readonly "kind": "import";
  /** The exported name. */
  readonly "name": string;
  /** The module it is exported by. */
  readonly "from": string;
};

/** A value whose type is not known. */
export type IrUnknownType = {
  readonly "kind": "unknown";
  readonly "reason": "unsupported-statement" | "external-code" | "redefined" | "unsupported-query" | "unsupported-expression" | "unsupported-source" | "unsupported-sql-type" | "unresolved-table" | "unresolved-column" | "unnamed-column" | "duplicate-column" | "unresolved-recursion" | "json-shape-unknown" | "caller-temp-table" | "varying-results" | "dynamic-sql" | "procedure-variable" | "system-procedure" | "missing-procedure" | "ambiguous-procedure" | "trigger-results" | "hidden-column" | "encrypted-definition" | "sqlcmd-variable" | "undecided-parameter" | "refused";
};

/** A table column a value is read from (0.25). */
export type IrSourceColumn = {
  /** The column, as schema.table.column. */
  readonly "column": string;
  /** The column's type as a scalar's sql is written; left out when it is not a scalar the IR types. */
  readonly "sql"?: string;
  /** Where the column is declared, as path:line:column. */
  readonly "at": string;
};

/** A string's length: a maximum (maxLength) or a fixed length (length). */
export type IrLength = {
  /** Wider than the format: the reader also checks `maximum`, `minimum`. */
  readonly "value": number;
  readonly "unit": "utf16" | "bytes" | "code-points";
  readonly "encoding"?: "single-byte" | "utf-8" | "double-byte";
  readonly "from": IrFactSource;
};

/** A string's minimum length, in UTF-16 code units, or (0.29) in code points when its unit says so. */
export type IrMinLength = {
  /** Wider than the format: the reader also checks `maximum`, `minimum`. */
  readonly "value": number;
  /** What value counts when not UTF-16 code units (0.29). */
  readonly "unit"?: "code-points";
  readonly "from": IrFactSource;
};

/** A decimal's precision and scale. */
export type IrDigits = {
  /** Wider than the format: the reader also checks `maximum`, `minimum`. */
  readonly "precision": number;
  /** Wider than the format: the reader also checks `maximum`, `minimum`. */
  readonly "scale": number;
  readonly "from": IrFactSource;
};

/**
 * A bound on a number: exact decimal text written as a JSON number, in plain form (no exponent), which a reader
 * must not round. JSON Schema can't check a number's form; the reader refuses any other.
 */
export type IrBound = {
  readonly "value": IrNumber;
  /** Whether the bound itself is allowed. */
  readonly "inclusive": boolean;
  readonly "from": IrFactSource;
};

/** A set the value is drawn from. */
export type IrValues = {
  readonly "match": "exact" | "collation" | "padded" | "canonical";
  /**
   * The values: strings, or numbers in plain decimal form (no exponent), which JSON Schema can't check and the
   * reader does.
   */
  readonly "items": ReadonlyArray<string | IrNumber>;
  readonly "from": ReadonlyArray<IrFactSource>;
  /** The name of the fold in folds that gives a value's canonical form: present exactly when the match is canonical. */
  readonly "fold"?: string;
} & (
  | { readonly "match": "canonical"; readonly "fold": string }
  | { readonly "match": "exact" | "collation" | "padded"; readonly "fold"?: never }
);

/** That a number is a whole number, of any size (0.49): its fractional part is zero. It states no range. */
export type IrWhole = {
  readonly "from": IrFactSource;
};

/**
 * That a number is a multiple of a step (0.49): the value divided by it is a whole number, exactly. The step is
 * above 0, exact decimal text written as a JSON number in plain form (no exponent), which a reader must not
 * round.
 */
export type IrStep = {
  /** Wider than the format: the reader also checks `exclusiveMinimum`. */
  readonly "value": IrNumber;
  readonly "from": IrFactSource;
};

/** One position of a tuple. */
export type IrElement = {
  readonly "type": IrType;
  /** Whether the element can be null. */
  readonly "nullable": boolean;
  readonly "nullableBecause"?: IrReasons;
} & (
  | { readonly "nullable": true; readonly "nullableBecause": IrReasons }
  | { readonly "nullable": false; readonly "nullableBecause"?: never }
);

/**
 * Where a fact came from: one property, named for the kind of source, whose value is the type's or constraint's
 * name or a location.
 * Wider than the format: the reader also checks `maxProperties`.
 */
export type IrFactSource = {
  /** The type the fact came from. */
  readonly "type"?: string;
  /** The check the fact came from. */
  readonly "check"?: string;
  /** The engine the fact came from. */
  readonly "engine"?: string;
  /** The expression the fact came from. */
  readonly "expression"?: string;
  /** The declared the fact came from. */
  readonly "declared"?: string;
  /** The xml-schema the fact came from. */
  readonly "xml-schema"?: string;
  /** The filter the fact came from. */
  readonly "filter"?: string;
} & (
  | { readonly "type": string }
  | { readonly "check": string }
  | { readonly "engine": string }
  | { readonly "expression": string }
  | { readonly "declared": string }
  | { readonly "xml-schema": string }
  | { readonly "filter": string }
);
