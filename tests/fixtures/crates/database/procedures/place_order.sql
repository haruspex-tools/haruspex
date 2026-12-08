-- The order is passed whole to crate.place_lines, certain to run: it takes what place_lines reads, sku required.
CREATE PROCEDURE crate.place_order @order nvarchar(max)
AS
SET NOCOUNT ON;
EXEC crate.place_lines @lines = @order;
