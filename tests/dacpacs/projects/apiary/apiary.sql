CREATE SCHEMA apiary;
GO
CREATE FUNCTION apiary.weigh (@n int) RETURNS int AS BEGIN RETURN @n END
GO
CREATE SEQUENCE apiary.tag AS int START WITH 1;
GO
CREATE TABLE apiary.yard (id int NOT NULL PRIMARY KEY, name nvarchar(40) NULL);
GO
CREATE TABLE apiary.hive (id int NOT NULL CONSTRAINT pk_hive PRIMARY KEY, yard_id int NULL, w int NULL, tag int NOT NULL CONSTRAINT df_tag DEFAULT (NEXT VALUE FOR apiary.tag), heavy AS (apiary.weigh(w)),
 CONSTRAINT fk_yard FOREIGN KEY (yard_id) REFERENCES apiary.yard (id) ON DELETE SET NULL ON UPDATE CASCADE, CONSTRAINT ck_w CHECK (apiary.weigh(w) > 0));
GO
CREATE TABLE apiary.frame (id int NOT NULL PRIMARY KEY, hive_id int NULL CONSTRAINT df_h DEFAULT 1, CONSTRAINT fk_hive FOREIGN KEY (hive_id) REFERENCES apiary.hive (id) ON DELETE SET DEFAULT);
GO
CREATE NONCLUSTERED INDEX ix_w ON apiary.hive (w) WHERE w > 3;
GO
CREATE TABLE apiary.bee (id int NOT NULL PRIMARY KEY) AS NODE;
GO
CREATE TABLE apiary.flower (id int NOT NULL PRIMARY KEY) AS NODE;
GO
CREATE TABLE apiary.visits (n int NULL, CONSTRAINT ec_visits CONNECTION (apiary.bee TO apiary.flower, apiary.bee TO apiary.bee) ON DELETE CASCADE) AS EDGE;
GO
CREATE QUEUE apiary.arrivals;
GO
CREATE PROCEDURE apiary.take_arrival AS SELECT 1 AS n;
GO
CREATE QUEUE apiary.departures WITH STATUS = ON, ACTIVATION (STATUS = ON, PROCEDURE_NAME = apiary.take_arrival, MAX_QUEUE_READERS = 1, EXECUTE AS SELF);
GO
CREATE DEFAULT apiary.no_name AS 'none';
GO
CREATE RULE apiary.positive AS @v > 0;
GO
CREATE TYPE apiary.weight FROM int;
GO
EXEC sp_bindefault 'apiary.no_name', 'apiary.yard.name';
GO
EXEC sp_bindrule 'apiary.positive', 'apiary.weight';
GO
CREATE VIEW apiary.v WITH SCHEMABINDING AS SELECT id, w FROM apiary.hive;
GO
CREATE UNIQUE CLUSTERED INDEX ix_v ON apiary.v (id);
GO
CREATE FUNCTION apiary.pick (@n int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok WHERE @n > 0;
GO
CREATE SECURITY POLICY apiary.keep ADD FILTER PREDICATE apiary.pick(w) ON apiary.hive, ADD BLOCK PREDICATE apiary.pick(w) ON apiary.hive AFTER INSERT;
GO
CREATE TABLE apiary.past (id int NOT NULL, a datetime2 NOT NULL, b datetime2 NOT NULL);
GO
CREATE TABLE apiary.now (id int NOT NULL PRIMARY KEY, a datetime2 GENERATED ALWAYS AS ROW START NOT NULL, b datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (a, b)) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = apiary.past));
GO
CREATE SYNONYM apiary.home FOR apiary.hive;
GO
