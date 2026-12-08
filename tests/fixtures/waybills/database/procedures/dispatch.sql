-- A declared parameter passed whole to a procedure certain to run, whose strict read requires each line's sku.
CREATE PROCEDURE ship.dispatch @order nvarchar(max) AS
EXEC ship.load_lines @lines = @order;
