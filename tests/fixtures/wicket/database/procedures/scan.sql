-- An empty code is refused with NULL by one test, TRUE for both; the holder's test is a message only.
CREATE PROCEDURE wicket.scan @code nvarchar(20), @holder nvarchar(40)
AS
IF ISNULL(@code, N'') = N'' THROW 50003, N'code is required', 1;
IF @holder IS NULL RAISERROR(N'no holder given', 10, 1);
SELECT t.ticket_id, t.holder FROM wicket.ticket AS t WHERE t.code = @code;
