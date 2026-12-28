-- Neither a columnstore index nor an indexed view: SQL Server seeks a key compared with a parameter.
CREATE TABLE silo.bin
(
    bin_id  int         NOT NULL CONSTRAINT pk_bin PRIMARY KEY,
    label   varchar(20) NOT NULL CONSTRAINT uq_bin_label UNIQUE,
    tonnes  int         NOT NULL
);
