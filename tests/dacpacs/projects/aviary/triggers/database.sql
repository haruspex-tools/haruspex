-- Turns a check off in its body, which a package holds as the trigger's text.
CREATE TRIGGER relax_grades ON DATABASE FOR CREATE_ROLE
AS
ALTER TABLE aviary.nest NOCHECK CONSTRAINT ck_nest_grade;
GO
-- Writes a table, for a group of events, which a package writes out as its events.
CREATE TRIGGER log_tables ON DATABASE FOR DDL_TABLE_EVENTS
AS
SET NOCOUNT ON;
INSERT INTO aviary.nest_log (note) VALUES (N'A table changed.');
GO
-- Undoes what the statement's transaction did, and leaves one open in its place.
CREATE TRIGGER undo_changes ON DATABASE FOR ALTER_TABLE, ALTER_INDEX
AS
ROLLBACK TRANSACTION;
BEGIN TRANSACTION;
GO
-- Returns rows, but is disabled, which a package records.
CREATE TRIGGER show_new_tables ON DATABASE FOR CREATE_TABLE
AS
SELECT N'A table was created.' AS note;
GO
DISABLE TRIGGER show_new_tables ON DATABASE;
