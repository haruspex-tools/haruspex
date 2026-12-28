INSERT silo.bin (bin_id, label, tonnes) VALUES (1, 'north', 120), (2, 'south', 80);
INSERT silo.delivery (delivery_id, ticket, bin_id, tonnes) VALUES (1, 'D-1', 1, 20), (2, 'D-2', 2, 15), (3, 'D-3', 1, 9);
INSERT silo.sale (sale_id, invoice, tonnes) VALUES (1, 'S-1', 12), (2, 'S-2', 7);
