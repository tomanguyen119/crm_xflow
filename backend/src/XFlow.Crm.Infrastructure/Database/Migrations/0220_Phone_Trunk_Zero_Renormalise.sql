-- Phone normalisation fix (trunk zero after the country code).
-- Before this release "+84 0912 345 678" / "0084 0912345678" were stored as '00912345678' (11 digits) and
-- "84 0912345678" / "+84 (0) 912 345 678" variants could fail to normalise (NULL). The application now maps all of them to
-- '0912345678'. Re-normalise the stored values so duplicate detection and consent lookups match old rows too.

-- crm.Customers
UPDATE crm.Customers SET NormalizedPhone = SUBSTRING(NormalizedPhone, 2, 10)
WHERE NormalizedPhone LIKE '00[1-9]%' AND LEN(NormalizedPhone) = 11 AND NormalizedPhone NOT LIKE '%[^0-9]%';
WITH d AS (
    SELECT NormalizedPhone,
           REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(Phone, ' ', ''), '.', ''), '-', ''), '(', ''), ')', ''), '+', '') AS Digits
    FROM crm.Customers WHERE NormalizedPhone IS NULL AND Phone IS NOT NULL)
UPDATE d SET NormalizedPhone = '0' + CASE WHEN Digits LIKE '0084%' THEN SUBSTRING(Digits, 6, 20) ELSE SUBSTRING(Digits, 4, 20) END
WHERE Digits NOT LIKE '%[^0-9]%'
  AND ((Digits LIKE '840[1-9]%' AND LEN(Digits) IN (12, 13)) OR (Digits LIKE '00840[1-9]%' AND LEN(Digits) IN (14, 15)));

-- crm.Contacts
UPDATE crm.Contacts SET NormalizedPhone = SUBSTRING(NormalizedPhone, 2, 10)
WHERE NormalizedPhone LIKE '00[1-9]%' AND LEN(NormalizedPhone) = 11 AND NormalizedPhone NOT LIKE '%[^0-9]%';
WITH d AS (
    SELECT NormalizedPhone,
           REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(Phone, ' ', ''), '.', ''), '-', ''), '(', ''), ')', ''), '+', '') AS Digits
    FROM crm.Contacts WHERE NormalizedPhone IS NULL AND Phone IS NOT NULL)
UPDATE d SET NormalizedPhone = '0' + CASE WHEN Digits LIKE '0084%' THEN SUBSTRING(Digits, 6, 20) ELSE SUBSTRING(Digits, 4, 20) END
WHERE Digits NOT LIKE '%[^0-9]%'
  AND ((Digits LIKE '840[1-9]%' AND LEN(Digits) IN (12, 13)) OR (Digits LIKE '00840[1-9]%' AND LEN(Digits) IN (14, 15)));

-- crm.Leads
UPDATE crm.Leads SET NormalizedPhone = SUBSTRING(NormalizedPhone, 2, 10)
WHERE NormalizedPhone LIKE '00[1-9]%' AND LEN(NormalizedPhone) = 11 AND NormalizedPhone NOT LIKE '%[^0-9]%';
WITH d AS (
    SELECT NormalizedPhone,
           REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(Phone, ' ', ''), '.', ''), '-', ''), '(', ''), ')', ''), '+', '') AS Digits
    FROM crm.Leads WHERE NormalizedPhone IS NULL AND Phone IS NOT NULL)
UPDATE d SET NormalizedPhone = '0' + CASE WHEN Digits LIKE '0084%' THEN SUBSTRING(Digits, 6, 20) ELSE SUBSTRING(Digits, 4, 20) END
WHERE Digits NOT LIKE '%[^0-9]%'
  AND ((Digits LIKE '840[1-9]%' AND LEN(Digits) IN (12, 13)) OR (Digits LIKE '00840[1-9]%' AND LEN(Digits) IN (14, 15)));
GO
