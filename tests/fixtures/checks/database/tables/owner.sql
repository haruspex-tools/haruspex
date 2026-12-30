CREATE TABLE chk.owner
(
    owner_id  int           NOT NULL CONSTRAINT pk_owner PRIMARY KEY,
    name      nvarchar(20)  NOT NULL CONSTRAINT ck_owner_name CHECK (len(name) >= 2),
    -- Unnamed, so its facts are attributed to where it is declared.
    grade     nchar(1)      NOT NULL CHECK (grade IN (N'A', N'B')),
    -- A fixed length under a binary collation: each value has one form, padded to three.
    band      char(3)       COLLATE Latin1_General_BIN2 NOT NULL CONSTRAINT ck_owner_band CHECK (band IN ('ab', 'xyz'))
);
GO

-- A key added after the table, as many scripts add theirs.
CREATE UNIQUE INDEX ux_owner_name ON chk.owner (name);
