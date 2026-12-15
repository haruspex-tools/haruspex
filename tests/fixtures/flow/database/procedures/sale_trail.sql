-- Statements that assign a variable they read: the note of the sale before the last, kept beside the last's in one SELECT,
-- where each row reads what the row before assigned; and a sale carried down a temporary table by an UPDATE, whose column
-- is written after the variable however the list orders them, so a row's carried sale is its own, or NULL when it paid
-- nothing.
CREATE PROCEDURE flow.sale_trail
    @upto int
AS
SET NOCOUNT ON;

DECLARE @note nvarchar(40) = N'none', @before nvarchar(40) = N'none';
SELECT @before = @note, @note = s.note FROM flow.sale AS s WHERE s.sale_id <= @upto ORDER BY s.sale_id;

CREATE TABLE #trail (sale_id int NOT NULL PRIMARY KEY, amount decimal(9, 2) NOT NULL, carried int NULL);
INSERT INTO #trail (sale_id, amount, carried) SELECT s.sale_id, s.amount, 0 FROM flow.sale AS s WHERE s.sale_id <= @upto;
DECLARE @carried int = 0;
UPDATE #trail SET carried = @carried, @carried = IIF(amount = 0, NULL, sale_id);

SELECT @before AS note_before, @note AS last_note;
SELECT t.sale_id, t.carried FROM #trail AS t ORDER BY t.sale_id;
