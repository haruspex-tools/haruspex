-- The stock file's lines, each line's JSON read by OPENJSON: sku and qty typed by the WITH clause, sku required by the schema.
CREATE PROCEDURE shop.stock AS
SELECT l.line_no, j.sku, j.qty
FROM io.read_lines(N'/data/stock.jsonl') AS l
CROSS APPLY OPENJSON(l.payload) WITH (sku nvarchar(20), qty int) AS j;
