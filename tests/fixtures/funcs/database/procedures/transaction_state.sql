CREATE PROCEDURE gym.transaction_state
AS
-- 0 called outside a transaction and 1 inside one, as the two runs are. It ends no transaction, since one of them is the caller's.
SELECT XACT_STATE() AS state, (SELECT XACT_STATE() AS state FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS report;
