# A session or server value is typed as observed in every state a client can make

**Date:** 5 Dec 2026

**Decision.** The session and server functions are typed by the rule of [decision 0146](0146-a-session-value-is-nullable-unless-it-is-never-null-in-any-state.md):
each has the type the server fixes, and is nullable unless it is never NULL in any state. A state that depends on what the client
sent is one of those states, and is made, not assumed. So:

- `APP_NAME()` and `HOST_NAME()` are `nvarchar(128)`, never null: a client whose login carries neither name gets the empty string
  for each, as does a startup procedure, and a procedure a Service Broker queue activates gets a value too.
- `@@VERSION` (`nvarchar(300)`), `@@LANGUAGE` (`nvarchar(128)`) and `CURRENT_TRANSACTION_ID()` (`bigint`) are never null.
- The server describes those five as nullable. They are typed against that description, as `XACT_STATE()` was, because each gave a
  value in every state the tests could make.
- `@@SPID`, `@@PROCID`, `@@NESTLEVEL`, `@@OPTIONS`, `@@TEXTSIZE`, `@@LOCK_TIMEOUT`, `@@MAX_CONNECTIONS`, `@@MAX_PRECISION`,
  `@@LANGID`, `@@DBTS`, `MIN_ACTIVE_ROWVERSION()`, `HOST_ID()`, `CURRENT_REQUEST_ID()` and `GETANSINULL()` are never null, as
  the server also describes them. `GETANSINULL(name)` is `out-of-range`.
- `@@SERVERNAME` is nullable, `session-state`: it is NULL on a server whose local name was dropped. The null rule
  `session-state` now covers the server's state as well as the session's and the call's. That widens what the rule means, with
  no new rule and no new version of the format.
- `CONTEXT_INFO()` (NULL until it is set) and `@@REMSERVER` (NULL without a remote caller) are `session-state`.
- `SESSION_CONTEXT`, `CONNECTIONPROPERTY` and `SESSIONPROPERTY` are `sql_variant`, unknown as `unsupported-sql-type`.
- Three stay unknown, as `unsupported-expression`. `NEWSEQUENTIALID()` is refused in a procedure (302). `@@SERVICENAME` waits for
  a named instance on Windows, which wasn't observed. The login functions (`CURRENT_USER` to `ORIGINAL_LOGIN`) wait for a Windows
  server with a login through a group, as decided on 28 Nov 2026.

**Context.** Observed on SQL Server 2025 RTM-CU10 (`FunctionObservationTests.SessionAndServer.cs`), at every compatibility level
from 100. SqlClient always sends an application name and a host name, so the login that leaves them out is made in Node, by the
driver the mssql package uses, with its login changed. A startup procedure and an unnamed server need a restart, so that test
starts a server of its own. The slice's brief expected `APP_NAME()` to be NULL for a client that sent no name. The server gave
the empty string instead.

**Alternatives.**
- *Type `APP_NAME()` and `HOST_NAME()` nullable, as the server describes them.* Sound, but it claims less than every observed
  state gives, and each client would check for a NULL it never receives. `XACT_STATE()` set the precedent for typing against
  the description where every state was observed.
- *A null rule of the server's own for `@@SERVERNAME`.* It would say the same as `session-state`: a value NULL in some state the
  procedure can't see, named in the detail. A new rule would move the format's version for no difference a reader acts on.
- *Type `@@SERVICENAME` never null, as `@@VERSION` is.* Its value is the instance's name. A named instance exists only on Windows,
  which wasn't observed, so whether some installation gives NULL is unknown.
- *Leave `@@VERSION` unknown with `@@SERVICENAME`.* It is the server's build text, which every state observed gave. No
  installation is documented to lack it.

**Reason.** A claim of never null is a claim about every state, so it is made only where the states a client controls were made
and observed. Where one state can't be reached here, the value stays unknown rather than nullable on a guess.

**What it costs.** A login function used in auditing code (`SUSER_SNAME()`, the fourth most used of these in the public corpora)
stays unknown until a Windows server is observed. `@@SERVICENAME` stays unknown too, though every server observed gave a value.

**In the code:** the session rows of `Typer.FunctionTable.cs`, `Typer.Session.cs`, `IrNullRule.SessionState`;
`FunctionTests.Session.cs`, `FunctionObservationTests.SessionAndServer.cs`, `tests/emit-check/src/login.mjs`; the rules in
[the inference reference](../../src/Haruspex.SqlServer.Inference/README.md#session-values).
