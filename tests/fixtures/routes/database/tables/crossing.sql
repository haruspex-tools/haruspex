-- A crossing from one stop to another: an edge of the graph.
CREATE TABLE transit.crossing (
    minutes int NOT NULL,
    toll money NULL,
    note varchar(20) NULL
) AS EDGE;
