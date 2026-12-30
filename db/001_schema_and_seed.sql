BEGIN;

CREATE TABLE IF NOT EXISTS bonds (
    bond_id text PRIMARY KEY,
    annual_coupon_rate numeric(12, 10) NOT NULL CHECK (annual_coupon_rate >= 0),
    payment_frequency smallint NOT NULL CHECK (payment_frequency IN (1, 2, 4)),
    day_count_convention text NOT NULL,
    currency char(3) NOT NULL DEFAULT 'JPY',
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS bond_cashflows (
    bond_id text NOT NULL REFERENCES bonds(bond_id),
    payment_date date NOT NULL,
    coupon_amount_per_100 numeric(18, 10) NOT NULL CHECK (coupon_amount_per_100 >= 0),
    principal_amount_per_100 numeric(18, 10) NOT NULL CHECK (principal_amount_per_100 >= 0),
    PRIMARY KEY (bond_id, payment_date)
);

CREATE TABLE IF NOT EXISTS yield_requests (
    request_id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    bond_id text NOT NULL REFERENCES bonds(bond_id),
    settlement_date date NOT NULL,
    clean_price_per_100 numeric(18, 8) NOT NULL CHECK (clean_price_per_100 > 0),
    status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'completed', 'failed')),
    error_message text,
    requested_at timestamptz NOT NULL DEFAULT now(),
    processed_at timestamptz
);

CREATE INDEX IF NOT EXISTS ix_yield_requests_pending
    ON yield_requests (request_id) WHERE status = 'pending';

CREATE TABLE IF NOT EXISTS yield_results (
    request_id bigint PRIMARY KEY REFERENCES yield_requests(request_id),
    yield_rate numeric(20, 14) NOT NULL,
    accrued_interest_per_100 numeric(20, 12) NOT NULL,
    dirty_price_per_100 numeric(20, 12) NOT NULL,
    repriced_dirty_price_per_100 numeric(20, 12) NOT NULL,
    pricing_residual_per_100 numeric(20, 12) NOT NULL,
    calculation_version text NOT NULL,
    calculated_at timestamptz NOT NULL DEFAULT now()
);

-- Paraphrased numeric example from the supplied book's Chapter 4; issuer identity is omitted.
INSERT INTO bonds (bond_id, annual_coupon_rate, payment_frequency, day_count_convention)
VALUES ('BOOK-CH04-DEMO', 0.0037, 2, '30/360-BondBasis')
ON CONFLICT (bond_id) DO NOTHING;

INSERT INTO bond_cashflows (bond_id, payment_date, coupon_amount_per_100, principal_amount_per_100)
VALUES
    ('BOOK-CH04-DEMO', DATE '2022-07-28', 0.185, 0),
    ('BOOK-CH04-DEMO', DATE '2023-01-30', 0.185, 0),
    ('BOOK-CH04-DEMO', DATE '2023-07-28', 0.185, 0),
    ('BOOK-CH04-DEMO', DATE '2024-01-29', 0.185, 0),
    ('BOOK-CH04-DEMO', DATE '2024-07-29', 0.185, 0),
    ('BOOK-CH04-DEMO', DATE '2025-01-28', 0.185, 0),
    ('BOOK-CH04-DEMO', DATE '2025-07-28', 0.185, 100)
ON CONFLICT (bond_id, payment_date) DO NOTHING;

INSERT INTO yield_requests (bond_id, settlement_date, clean_price_per_100)
SELECT 'BOOK-CH04-DEMO', DATE '2022-08-23', 97.00
WHERE NOT EXISTS (
    SELECT 1 FROM yield_requests
    WHERE bond_id = 'BOOK-CH04-DEMO'
      AND settlement_date = DATE '2022-08-23'
      AND clean_price_per_100 = 97.00
);

COMMIT;
