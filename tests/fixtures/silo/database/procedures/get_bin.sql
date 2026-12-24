-- An ordinary table: the subquery costs nothing.
CREATE PROCEDURE silo.get_bin @label varchar(20) AS
SELECT b.bin_id, b.tonnes, (SELECT COUNT(*) FROM silo.delivery) AS deliveries
FROM silo.bin AS b
WHERE b.label = @label;
