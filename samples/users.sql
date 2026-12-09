-- seed users
INSERT INTO users (id, full_name, email, phone, city, created_at, is_admin, balance)
VALUES
  (1, 'Margaret Hamilton', 'margaret@apollo.nasa.gov', '555-0100', 'Boston', '2024-01-05 10:15:00', TRUE, 1200.50),
  (2, 'Katherine O''Brien', 'kobrien@langley.org', '555-0101', 'Hampton', '2024-02-11 16:40:00', FALSE, 87.25);
UPDATE users SET email = 'm.hamilton@mit.edu', city = 'Cambridge' WHERE id = 1;
