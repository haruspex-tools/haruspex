# The null rule `session-state`

A null rule, `IrNullRule.SessionState` in the IR's model. A value may be null because it reads the state of the session or the server, which holds no value in some states.

## What it means

It reads the state of the session, the call or the server (0.38; the server since 5 Dec 2026, with no change to the format), which in
some states holds no value, so the server gives NULL: `SCOPE_IDENTITY()` and `@@IDENTITY` before an insert gives an identity, and
after an insert into a table without one; `ERROR_MESSAGE()` and the other error functions outside a `CATCH`, and `ERROR_PROCEDURE()`
inside one for an error raised outside a module; `CONTEXT_INFO()` until it is set; `@@REMSERVER` without a remote caller; and
`@@SERVERNAME` and `PUBLISHINGSERVERNAME()` on a server with no local name; `SCHEMA_ID()` and `SCHEMA_NAME()` for a user whose default schema
does not exist; and `COLUMNS_UPDATED()` outside a DML trigger and `EVENTDATA()` outside a DDL trigger, in a procedure a trigger
runs too, since whether a call runs inside a trigger is the call's state. The reason's detail says which states.

`CURRENT_TIMEZONE()` and `CURRENT_TIMEZONE_ID()` have it for another reason: neither was seen to be NULL. They read the zone of the
server's host, the server describes them as nullable, and only servers on Linux were observed, not one on Windows, so their detail says
that no NULL was observed rather than when there is one.

Where the value is read never removes it: `ERROR_MESSAGE()` inside a
`CATCH`, and `SCOPE_IDENTITY()` straight after an `INSERT`, have it too
([decision 0146](../decisions/0146-a-session-value-is-nullable-unless-it-is-never-null-in-any-state.md)). `ISNULL` or
`COALESCE` with a value never null removes it, as for any reason.

## What it rests on

Observed against SQL Server in `Scope_identity_and_the_last_identity_are_numeric_38_0_and_null_after_an_insert_into_a_table_without_one` (`FunctionObservationTests`),
for the error functions in `Error_functions_are_null_outside_a_catch_and_error_procedure_inside_one_for_an_error_outside_a_module`
(`FunctionObservationTests`), for `CONTEXT_INFO()` in `Context_info_is_varbinary_128_and_null_until_set_to_a_value_of_some_bytes`,
for `@@REMSERVER` in `Remserver_is_nvarchar_128_and_null_without_a_remote_caller`, and for `@@SERVERNAME` and `PUBLISHINGSERVERNAME()` in
`A_startup_procedure_gets_every_value_and_servername_is_null_on_a_server_with_no_local_name`, on a server of the test's own, and for `SCHEMA_ID()` and `SCHEMA_NAME()` in
`Schema_id_and_schema_name_without_an_argument_are_null_for_a_user_whose_default_schema_does_not_exist` (`FunctionObservationTests`), and for
`COLUMNS_UPDATED()` and `EVENTDATA()` in `Columns_updated_is_varbinary_4000_and_null_outside_a_dml_trigger_even_in_a_procedure_one_runs`
and `Eventdata_is_untyped_xml_and_null_outside_a_ddl_trigger_even_in_a_procedure_one_runs` (`FunctionObservationTests`).
That `CURRENT_TIMEZONE()` and `CURRENT_TIMEZONE_ID()` had a value on Linux is in `The_servers_time_zone_is_nvarchar_128_and_no_null_was_seen_on_linux`.

See [why a type is what it is](README.md) for how `haruspex explain` and the generated comments use this code.
