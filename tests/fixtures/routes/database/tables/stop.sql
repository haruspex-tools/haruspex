-- A ferry stop: a node of the graph.
CREATE TABLE transit.stop (
    stop_id int NOT NULL PRIMARY KEY,
    name nvarchar(40) NOT NULL,
    kiosk nvarchar(20) NULL,
    fare decimal(5,2) NULL
) AS NODE;
