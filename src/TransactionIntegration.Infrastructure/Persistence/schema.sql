-- Target model. Applied at startup; idempotent (IF NOT EXISTS). No migration framework.
-- Money is stored in INTEGER minor units (2 decimals for every supported currency).

CREATE TABLE IF NOT EXISTS Transactions (
    Id                      INTEGER PRIMARY KEY,
    SourceSystem            TEXT    NOT NULL CHECK (SourceSystem IN ('CORE_BANKING', 'CARD_PROCESSOR')),
    TransactionRef          TEXT    NOT NULL CHECK (length(TransactionRef) > 0),
    CustomerRef             TEXT    NOT NULL CHECK (CustomerRef LIKE 'CUST-%'),
    CustomerFullName        TEXT    NOT NULL CHECK (length(CustomerFullName) > 0),
    TransactionTimestampUtc TEXT    NOT NULL,  -- ISO 8601, UTC ('Z')
    OriginalOffset          TEXT    NOT NULL,  -- e.g. '+03:00'
    BusinessDate            TEXT    NOT NULL,  -- yyyy-MM-dd, local date at the source
    Direction               TEXT    NOT NULL CHECK (Direction IN ('DEBIT', 'CREDIT')),
    OriginalAmountMinor     INTEGER NOT NULL CHECK (OriginalAmountMinor >= 0),
    Currency                TEXT    NOT NULL CHECK (length(Currency) = 3 AND Currency = upper(Currency)),
    IlsAmountMinor          INTEGER NOT NULL CHECK (IlsAmountMinor >= 0),
    Category                TEXT    NOT NULL,
    Description             TEXT    NULL,
    RequiresReview          INTEGER NOT NULL CHECK (RequiresReview IN (0, 1)),
    IngestedAtUtc           TEXT    NOT NULL
);

-- Same-source deduplication: INSERT ... ON CONFLICT (SourceSystem, TransactionRef) DO NOTHING.
CREATE UNIQUE INDEX IF NOT EXISTS UX_Transactions_Source_Ref
    ON Transactions (SourceSystem, TransactionRef);

-- Cross-source potential duplicate lookup (non-unique) and monthly analytics per customer.
CREATE INDEX IF NOT EXISTS IX_Transactions_Customer_Date_Amount
    ON Transactions (CustomerRef, BusinessDate, OriginalAmountMinor, Currency, Direction);

CREATE INDEX IF NOT EXISTS IX_Transactions_RequiresReview
    ON Transactions (RequiresReview) WHERE RequiresReview = 1;

CREATE TABLE IF NOT EXISTS DataQualityIssues (
    Id              INTEGER PRIMARY KEY,
    SourceSystem    TEXT NOT NULL,
    TransactionRef  TEXT NULL,      -- NULL when the source record has no reference
    IssueType       TEXT NOT NULL,  -- specific rule, e.g. MISSING_LAST_NAME, CURRENCY_CASE_NORMALIZED
    Outcome         TEXT NOT NULL CHECK (Outcome IN ('REJECTED', 'CORRECTED', 'DUPLICATE', 'POTENTIAL_DUPLICATE')),
    Reason          TEXT NOT NULL,
    OriginalValue   TEXT NULL,
    CorrectedValue  TEXT NULL,
    RecordContent   TEXT NULL,      -- full source record for rejected and duplicate records
    DetectedAtUtc   TEXT NOT NULL
);

-- At most one issue per record and issue type, so repeated ingestion adds nothing.
-- Records without a reference (NULL) are not deduplicated by this index.
CREATE UNIQUE INDEX IF NOT EXISTS UX_DataQualityIssues_Source_Ref_Type
    ON DataQualityIssues (SourceSystem, TransactionRef, IssueType);
