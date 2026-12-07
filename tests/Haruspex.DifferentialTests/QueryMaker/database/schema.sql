-- The query maker's schema: an invented network of weather stations, small enough to read, with a spread of types, keys,
-- foreign keys, CHECK constraints, nullable and not-null columns and computed columns for the generator to combine.
CREATE SCHEMA qm;
GO

CREATE TABLE qm.station
(
    station_id   int           NOT NULL CONSTRAINT pk_station PRIMARY KEY,
    code         char(4)       NOT NULL CONSTRAINT uq_station_code UNIQUE,
    name         nvarchar(40)  NOT NULL,
    region       varchar(12)   NULL CONSTRAINT ck_station_region CHECK (region IN ('north', 'south', 'east', 'west')),
    elevation_m  smallint      NULL CONSTRAINT ck_station_elevation CHECK (elevation_m BETWEEN -400 AND 8800),
    opened       date          NOT NULL,
    active       bit           NOT NULL CONSTRAINT df_station_active DEFAULT 1,
    label        AS (code + N':' + name)
);
GO

CREATE TABLE qm.instrument
(
    instrument_id  bigint         NOT NULL CONSTRAINT pk_instrument PRIMARY KEY,
    station_id     int            NULL CONSTRAINT fk_instrument_station REFERENCES qm.station (station_id),
    kind           tinyint        NOT NULL CONSTRAINT ck_instrument_kind CHECK (kind BETWEEN 1 AND 5),
    serial         varchar(20)    NULL,
    calibrated_at  datetime2(3)   NULL,
    tolerance      decimal(9, 4)  NULL CONSTRAINT ck_instrument_tolerance CHECK (tolerance >= 0),
    tag            uniqueidentifier NOT NULL,
    fingerprint    varbinary(16)  NULL,
    kind_name      AS CASE kind WHEN 1 THEN 'thermometer' WHEN 2 THEN 'barometer' WHEN 3 THEN 'hygrometer'
                       WHEN 4 THEN 'anemometer' WHEN 5 THEN 'rain gauge' END PERSISTED
);
GO

CREATE TABLE qm.reading
(
    reading_id     int               NOT NULL IDENTITY CONSTRAINT pk_reading PRIMARY KEY,
    instrument_id  bigint            NOT NULL CONSTRAINT fk_reading_instrument REFERENCES qm.instrument (instrument_id),
    taken_at       datetimeoffset(2) NOT NULL,
    value          float             NULL,
    quality        real              NULL,
    cost           money             NULL,
    flag           char(1)           NOT NULL CONSTRAINT ck_reading_flag CHECK (flag IN ('A', 'B', 'X')),
    batch          smallint          NULL,
    note           nvarchar(max)     NULL,
    taken_day      AS CAST(taken_at AS date),
    CONSTRAINT uq_reading_instrument_taken UNIQUE (instrument_id, taken_at)
);
GO

-- A heap with no key: duplicate rows, a table often left empty. And JSON, as text a CHECK holds to JSON and as the json type.
CREATE TABLE qm.memo
(
    memo_id  int             NOT NULL,
    body     varchar(max)    NULL,
    at       time(0)         NULL,
    weight   decimal(38, 10) NULL,
    ord      bigint          NULL,
    doc      nvarchar(max)   NULL CONSTRAINT ck_memo_doc CHECK (ISJSON(doc) = 1),
    spec     json            NULL
);
GO
