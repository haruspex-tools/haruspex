CREATE TABLE ferry.vessel (
    vessel_id int NOT NULL PRIMARY KEY,
    call_sign varchar(10) NOT NULL UNIQUE,
    berths int NOT NULL
);
