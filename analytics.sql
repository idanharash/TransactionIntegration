-- Analytics on the integrated target model (SQLite).
-- Amounts are aggregated as INTEGER minor units and converted to ILS with 2 decimals only for display.
-- Months and dates use BusinessDate (the local date at the source).

-- Q1: Monthly income, spending and net balance per customer (ILS)
SELECT
    CustomerRef,
    MAX(CustomerFullName)                                                              AS FullName,
    substr(BusinessDate, 1, 7)                                                         AS Month,
    printf('%.2f', SUM(CASE WHEN Direction = 'CREDIT' THEN IlsAmountMinor ELSE 0 END) / 100.0) AS IncomeIls,
    printf('%.2f', SUM(CASE WHEN Direction = 'DEBIT'  THEN IlsAmountMinor ELSE 0 END) / 100.0) AS SpendingIls,
    printf('%.2f', SUM(CASE WHEN Direction = 'CREDIT' THEN IlsAmountMinor ELSE -IlsAmountMinor END) / 100.0) AS NetBalanceIls
FROM Transactions
GROUP BY CustomerRef, substr(BusinessDate, 1, 7)
ORDER BY CustomerRef, Month;

-- Q2: Top 3 spending categories in October 2026 (ILS)
SELECT
    Category,
    printf('%.2f', SUM(IlsAmountMinor) / 100.0) AS SpendingIls
FROM Transactions
WHERE Direction = 'DEBIT'
  AND BusinessDate >= '2026-10-01' AND BusinessDate < '2026-11-01'
GROUP BY Category
ORDER BY SUM(IlsAmountMinor) DESC, Category
LIMIT 3;

-- Q3: Transactions requiring manual review (debits above 10,000 ILS)
SELECT
    TransactionRef,
    SourceSystem,
    CustomerRef,
    CustomerFullName,
    BusinessDate,
    Direction,
    printf('%.2f', OriginalAmountMinor / 100.0) AS OriginalAmount,
    Currency,
    printf('%.2f', IlsAmountMinor / 100.0)      AS IlsAmount,
    Category,
    Description
FROM Transactions
WHERE RequiresReview = 1
ORDER BY BusinessDate, SourceSystem, TransactionRef;
