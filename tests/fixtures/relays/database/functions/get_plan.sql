-- A CLR wrapper of a REST service: the reply's body, as text. Its JSON is declared in haruspex.json.
CREATE FUNCTION rest.get_plan(@id int) RETURNS nvarchar(max)
    AS EXTERNAL NAME RestTools.[Rest].GetPlan;
