CREATE SCHEMA aviary;
GO
CREATE TABLE aviary.nest (
    id int NOT NULL,
    grade int NOT NULL CONSTRAINT ck_nest_grade CHECK (grade IN (1, 2))
);
GO
CREATE TABLE aviary.nest_log (note nvarchar(200) NOT NULL);
