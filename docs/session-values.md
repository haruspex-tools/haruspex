# Session values

This page is a section of the [README of `Haruspex.SqlServer.Inference`](../src/Haruspex.SqlServer.Inference/README.md), whose file names and terms it uses.

The values a call reads from its session or its database have the type the server fixes, and are nullable unless they are
never NULL in any state: where the statement stands narrows nothing, so a value that is NULL outside a `CATCH` is nullable
inside one too ([decision 0146](decisions/0146-a-session-value-is-nullable-unless-it-is-never-null-in-any-state.md)).
Observed in `FunctionObservationTests.Session.cs`, `FunctionObservationTests.SessionAndServer.cs` and
`FunctionObservationTests.ServerAndStorage.cs`.

- **`@@ROWCOUNT`**, **`@@TRANCOUNT`** and **`@@ERROR`** are `int`, and **`ROWCOUNT_BIG()`** is `bigint`, never null: at the
  start of a batch, after a query of no rows, in a `CATCH`, and inside a scalar function
  (`Rowcount_trancount_and_error_are_int_rowcount_big_a_bigint_and_none_is_ever_null`).
- **The configuration functions and the session's own values** are their types and never null: `@@SPID`, `@@LANGID`
  `smallint`; `@@PROCID`, `@@NESTLEVEL`, `@@OPTIONS`, `@@TEXTSIZE`, `@@LOCK_TIMEOUT`, `@@MAX_CONNECTIONS` and
  `CURRENT_REQUEST_ID()` `int`; `CURRENT_TRANSACTION_ID()` `bigint`; `@@MAX_PRECISION` `tinyint`; `HOST_ID()` `char(10)`;
  `@@LANGUAGE` `nvarchar(128)`; `@@VERSION` `nvarchar(300)`; and `@@DBTS` and `MIN_ACTIVE_ROWVERSION()` `varbinary(8)`, values
  rather than a `rowversion` column's `binary(8)`. Each was a value in a batch, a procedure, each kind of function, a trigger,
  dynamic SQL, after `SET TEXTSIZE`, `LOCK_TIMEOUT` and `LANGUAGE`, in an explicit transaction under snapshot isolation and an
  implicit one, in a read-only database, in a procedure a Service Broker queue activates, and in a startup procedure, the last
  two in sessions no client opened. A batch has a `@@PROCID` of its own, never NULL
  (`The_session_and_server_values_are_never_null_in_a_batch_a_module_a_trigger_dynamic_sql_a_transaction_or_activation`,
  `A_startup_procedure_gets_every_value_and_servername_is_null_on_a_server_with_no_local_name`). The server describes
  `@@VERSION`, `@@LANGUAGE` and `CURRENT_TRANSACTION_ID()` as nullable; they are typed against that, as `XACT_STATE()` is
  ([decision 0173](decisions/0173-a-session-or-server-value-is-typed-as-observed-in-every-state-a-client-can-make.md)).
  None claims a range: `@@NESTLEVEL` is never negative, but only its type's range is claimed.
- **`APP_NAME()`** and **`HOST_NAME()`** are `nvarchar(128)`, never null, though the server describes them as nullable: a
  client whose login carries no application name or no host name gets the empty string, not NULL, as does a startup
  procedure, and an activated procedure gets a value
  (`App_name_and_host_name_are_nvarchar_128_and_empty_not_null_for_a_client_that_sends_neither`, the two above).
- **`@@SERVERNAME`** is `nvarchar(128)`, `session-state`: NULL on a server whose local name was dropped (`sp_dropserver`, then
  a restart). **`@@SERVICENAME`** is not modelled: every server observed gave its name, but a named instance needs Windows,
  which wasn't observed
  (`A_startup_procedure_gets_every_value_and_servername_is_null_on_a_server_with_no_local_name`).
- **The server's counters**, `@@CONNECTIONS`, `@@CPU_BUSY`, `@@IDLE`, `@@IO_BUSY`, `@@PACK_RECEIVED`, `@@PACK_SENT`,
  `@@PACKET_ERRORS`, `@@TOTAL_ERRORS`, `@@TOTAL_READ` and `@@TOTAL_WRITE`, are `int`, `arithmetic-overflow`. The server describes
  each as never null, and each had a value wherever it was read, but each counts from the server's start, and **what it gives
  once it passes the largest `int` was not observed**. Microsoft's reference says that `@@CPU_BUSY` and `@@IO_BUSY` overflow after
  about 49 days of the processors' time, with a warning, and the server gives NULL for other arithmetic that overflows with a
  warning, so NULL is allowed. It is allowed whatever the config file's `"session"` declares, since what the session's options
  do to a counter was not observed either. `ISNULL` with a value never null removes it. **`@@TIMETICKS`** is `int`, never null: the
  microseconds in a tick, which the machine fixes and nothing adds to
  (`The_servers_counters_are_int_with_a_value_wherever_they_are_read_and_past_an_int_were_not_observed`).
- **`PUBLISHINGSERVERNAME()`** is `nvarchar(128)`, `session-state`: NULL on a server with no local name, as `@@SERVERNAME` is. No
  replication was observed (`Publishingservername_is_nvarchar_128_the_servers_own_name_outside_replication`).
  **`GET_FILESTREAM_TRANSACTION_CONTEXT()`** is not modelled: it needs FILESTREAM, which runs only on Windows
  (`Get_filestream_transaction_context_is_refused_where_filestream_is_off_as_it_is_on_linux`).
- **`CURRENT_TIMEZONE()`** and **`CURRENT_TIMEZONE_ID()`** are `nvarchar(128)`, `session-state`. Neither was seen to be NULL, but
  the server takes its zone from its host and describes both as nullable, and only servers on Linux were observed. One on
  Windows, where a host's zone can be missing or its own, was not, so neither is claimed never null, and the reason says only
  that (`The_servers_time_zone_is_nvarchar_128_and_no_null_was_seen_on_linux`).
- **The login functions** (`CURRENT_USER`, `SESSION_USER`, `SYSTEM_USER`, `USER`, `SUSER_ID`, `SUSER_SID`, `SUSER_NAME`,
  `SUSER_SNAME`, `ORIGINAL_LOGIN`) are not modelled until a login through a Windows group is observed.
- **`CONTEXT_INFO()`** is `varbinary(128)`, `session-state`: NULL until `SET CONTEXT_INFO` gives it a value of at least one
  byte, and `SET CONTEXT_INFO 0x` leaves it NULL; once set, its value is padded to 128 bytes
  (`Context_info_is_varbinary_128_and_null_until_set_to_a_value_of_some_bytes`). **`@@REMSERVER`** is `nvarchar(128)`,
  `session-state`: NULL unless a remote server called the procedure
  (`Remserver_is_nvarchar_128_and_null_without_a_remote_caller`).
- **`GETANSINULL()`** is `smallint`, 0 or 1 as the session's options say, never null; **`GETANSINULL(name)`** of a string is
  `out-of-range`, NULL for a name no database has, which the project can't say. A NULL or empty name is the current database,
  so the argument's own reasons are not the call's
  (`Getansinull_is_a_smallint_of_0_or_1_and_null_only_for_a_database_it_cannot_find`).
- **`SESSION_CONTEXT`**, **`CONNECTIONPROPERTY`** and **`SESSIONPROPERTY`** give `sql_variant`, which is not modelled, so
  each is unknown for the type's own reason, `unsupported-sql-type`
  (`Session_context_connectionproperty_and_sessionproperty_are_sql_variant`). **`NEWSEQUENTIALID()`** is unknown: the server
  takes it only in a `uniqueidentifier` column's default, and refuses a procedure that calls it (302;
  `Newsequentialid_is_refused_outside_a_columns_default`).
- Each of these is there at every compatibility level from 100
  (`The_session_and_server_functions_are_there_at_every_compatibility_level`).
- **`XACT_STATE()`** is `smallint`, never null, and -1, 0 or 1, as a range and as a closed set, so the Zod is
  `z.literal([-1, 0, 1])`: 0 outside a transaction, 1 in one that can commit (a trigger's statement among them) and -1 in one
  that can only be rolled back, in a batch, a procedure, a function, a trigger and a `CATCH`. The server describes it as
  nullable, as it does `ISDATE`, but gave a value in every state
  (`Xact_state_is_a_smallint_of_minus_1_0_or_1_and_never_null_in_any_state`).
- **`SCOPE_IDENTITY()`** and **`@@IDENTITY`** are `numeric(38,0)`, `session-state`: NULL before an insert gives an identity, in
  the scope or the session, and again after an insert into a table without one, even when an insert before it gave one. An
  insert of no rows leaves either as it was. A procedure called after an insert sees `@@IDENTITY` but not `SCOPE_IDENTITY()`
  (`Scope_identity_and_the_last_identity_are_numeric_38_0_and_null_after_an_insert_into_a_table_without_one`). So neither is
  non-null straight after an `INSERT`, whatever it inserts into.
- **`ERROR_MESSAGE()`** is `nvarchar(4000)`, **`ERROR_PROCEDURE()`** `nvarchar(128)`, and **`ERROR_NUMBER()`**,
  **`ERROR_SEVERITY()`**, **`ERROR_STATE()`** and **`ERROR_LINE()`** `int`, each `session-state`: NULL outside a `CATCH`, and
  `ERROR_PROCEDURE()` inside one too, for an error raised outside a module
  (`Error_functions_are_null_outside_a_catch_and_error_procedure_inside_one_for_an_error_outside_a_module`). Inside a `CATCH`
  the others hold the error's values, but where a value is read narrows nothing, so they are nullable there as well.
- **`IDENT_CURRENT(name)`** of a string is `numeric(38,0)`, the type of every identity the server reports, and always
  `out-of-range`: NULL for a name that names no table, a table without an identity, and a table the caller isn't allowed to
  see, which depends on the caller, not the project, so a table the project defines with an identity is no exception
  (`Ident_current_is_numeric_38_0_and_null_for_a_table_without_an_identity_a_missing_one_or_one_the_caller_cannot_see`).
  **`IDENT_SEED(name)`** and **`IDENT_INCR(name)`** are the same: `numeric(38,0)`, always `out-of-range`, NULL for a table without
  an identity, a name that names nothing and a table the caller has no permission on; a view that reads an identity column
  gives its table's
  (`Ident_seed_and_ident_incr_are_numeric_38_0_and_null_for_a_table_without_an_identity_a_missing_one_or_one_the_caller_cannot_see`).
- **`USER_NAME(id)`** of an integer is `nvarchar(128)`, `out-of-range`: NULL for an id that names no user of the database. The
  id is converted to `int`, so a wider one may overflow (`User_name_of_an_id_is_nvarchar_128_and_null_for_an_id_that_names_no_user`).
- **`NEXT VALUE FOR sequence`** is the sequence's type, an alias type's base type, `bigint` for one that declares none, and never
  null: a sequence without `CYCLE` that has given its last value fails (11728) rather than giving NULL, under any options
  (`Next_value_for_is_its_sequences_type_never_null_and_an_error_once_a_sequence_without_cycle_is_spent`). A name without a
  schema is the module's schema's sequence, or else `dbo`'s, whoever calls, as a table's name is
  (`An_unqualified_sequence_in_a_procedure_is_looked_for_in_the_procedures_schema_then_dbo`); in a query file the caller's
  default schema decides, so it is the one sequence of that name if only one schema has it. A sequence the project doesn't
  define, one in another database, and `NEXT VALUE FOR … OVER` are not modelled.
- **`@@DATEFIRST`** is `tinyint`, 1 to 7, never null, though the server describes it as nullable: `SET DATEFIRST` refuses any
  other, a NULL variable (2742) and a NULL literal (2743), and `SET LANGUAGE` sets the language's own, though an earlier
  `SET DATEFIRST` holds over it within the same batch
  (`Datefirst_is_a_tinyint_from_1_to_7_never_null_and_set_datefirst_refuses_others`), and it was a value in each state above.
- **`SQL_VARIANT_PROPERTY`** gives `sql_variant`, whose value's type depends on the property, so it is unknown as
  `unsupported-sql-type` (`Session_context_connectionproperty_and_sessionproperty_are_sql_variant`).
