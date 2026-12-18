-- Discovery results: same trunk-zero phone repair as 0220 (crm range), kept in the discovery range because
-- discovery.Results is created by 0700.
-- discovery.Results
UPDATE discovery.Results SET NormalizedPhone = SUBSTRING(NormalizedPhone, 2, 10)
WHERE NormalizedPhone LIKE '00[1-9]%' AND LEN(NormalizedPhone) = 11 AND NormalizedPhone NOT LIKE '%[^0-9]%';
WITH d AS (
    SELECT NormalizedPhone,
           REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(Phone, ' ', ''), '.', ''), '-', ''), '(', ''), ')', ''), '+', '') AS Digits
    FROM discovery.Results WHERE NormalizedPhone IS NULL AND Phone IS NOT NULL)
UPDATE d SET NormalizedPhone = '0' + CASE WHEN Digits LIKE '0084%' THEN SUBSTRING(Digits, 6, 20) ELSE SUBSTRING(Digits, 4, 20) END
WHERE Digits NOT LIKE '%[^0-9]%'
  AND ((Digits LIKE '840[1-9]%' AND LEN(Digits) IN (12, 13)) OR (Digits LIKE '00840[1-9]%' AND LEN(Digits) IN (14, 15)));
GO
