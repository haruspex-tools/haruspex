-- The lines nested as JSON under FOR JSON AUTO: a CLR table function is no table to AUTO, so each line's keys are flat.
CREATE PROCEDURE shop.stock_lines AS
SELECT p.id, l.line_no, json_query(l.payload) AS line
FROM shop.plan_request AS p
CROSS APPLY io.read_lines(p.customer) AS l
FOR JSON AUTO;
