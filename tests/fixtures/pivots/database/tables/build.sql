-- One bicycle being built, and how many of each part it has taken so far; a part not yet counted is NULL.
CREATE TABLE tally.build
(
    build_id   int         NOT NULL CONSTRAINT pk_build PRIMARY KEY,
    wheels     int         NULL,
    frames     int         NOT NULL,
    saddles    int         NULL,
    paint      varchar(12) NULL,
    tape       varchar(12) NULL
);
