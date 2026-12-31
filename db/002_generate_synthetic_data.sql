-- Generate reproducible, valid synthetic requests for the learning batch.
-- Usage (defaults: 1,000 rows, seed 0.42):
--   docker compose exec -T db psql -U bond_app -d bond_yield \
--     -v row_count=1000 -v seed=0.42 < db/002_generate_synthetic_data.sql
-- Allowed row_count: 1..10,000. PostgreSQL random() seeds are session-local.

\set ON_ERROR_STOP on
\set timing on

\if :{?row_count}
\else
  \set row_count 1000
\endif

\if :{?seed}
\else
  \set seed 0.42
\endif

SELECT (:'row_count'::integer BETWEEN 1 AND 10000) AS row_count_valid \gset
\if :row_count_valid
\else
  \echo row_count must be an integer from 1 through 10000.
  \quit 2
\endif

SELECT (:'seed'::double precision BETWEEN -1.0 AND 1.0) AS seed_valid \gset
\if :seed_valid
\else
  \echo seed must be a number from -1 through 1.
  \quit 2
\endif

SELECT setseed(:'seed'::double precision);

BEGIN;

-- A transaction ID gives this generation run a collision-resistant ID without
-- requiring uuid-ossp or another PostgreSQL extension.
SELECT txid_current()::text AS synthetic_run_id \gset
\echo Synthetic run ID: :synthetic_run_id

CREATE TABLE IF NOT EXISTS synthetic_yield_targets (
    request_id bigint PRIMARY KEY
        REFERENCES yield_requests(request_id) ON DELETE CASCADE,
    run_id text NOT NULL,
    expected_yield numeric(12, 10) NOT NULL
        CHECK (expected_yield > -1.0),
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_synthetic_yield_targets_run_id
    ON synthetic_yield_targets (run_id, request_id);

-- Every generated bond settles on 2026-08-20. Previous coupon dates are chosen
-- so both endpoints avoid February and day 31, the currently unsupported
-- 30/360 cases. All payment dates fall on day 15 and follow regular schedules.
CREATE TEMP TABLE _synthetic_bonds ON COMMIT DROP AS
WITH generated AS (
    SELECT
        series.sequence_no,
        (ARRAY[1, 2, 4])[1 + floor(random() * 3)::integer]::smallint
            AS payment_frequency,
        (0.005 + random() * 0.075)::numeric(12, 10)
            AS annual_coupon_rate,
        (3 + floor(random() * 8)::integer)::integer
            AS term_years,
        (0.0025 + random() * 0.0725)::numeric(12, 10)
            AS expected_yield
    FROM generate_series(1, :'row_count'::integer) AS series(sequence_no)
), dated AS (
    SELECT
        generated.*,
        CASE
            WHEN payment_frequency = 1 THEN DATE '2026-01-15'
            ELSE DATE '2026-07-15'
        END AS previous_coupon_date,
        DATE '2026-08-20' AS settlement_date
    FROM generated
)
SELECT
    'SYNTH-' || :'synthetic_run_id' || '-' || lpad(sequence_no::text, 6, '0')
        AS bond_id,
    annual_coupon_rate,
    payment_frequency,
    '30/360-BondBasis'::text AS day_count_convention,
    term_years,
    expected_yield,
    previous_coupon_date,
    settlement_date,
    (
        30 * (extract(month FROM settlement_date)::integer
              - extract(month FROM previous_coupon_date)::integer)
        + extract(day FROM settlement_date)::integer
        - extract(day FROM previous_coupon_date)::integer
    )::double precision / (360.0 / payment_frequency)
        AS accrued_fraction
FROM dated;

CREATE TEMP TABLE _synthetic_cashflows ON COMMIT DROP AS
SELECT
    bond.bond_id,
    period.period_no::integer AS period_no,
    (bond.previous_coupon_date
        + ((12 / bond.payment_frequency) * period.period_no) * INTERVAL '1 month')::date
        AS payment_date,
    (100.0 * bond.annual_coupon_rate / bond.payment_frequency)::numeric(18, 10)
        AS coupon_amount_per_100,
    CASE
        WHEN period.period_no = bond.term_years * bond.payment_frequency
            THEN 100.0::numeric(18, 10)
        ELSE 0.0::numeric(18, 10)
    END AS principal_amount_per_100
FROM _synthetic_bonds AS bond
CROSS JOIN LATERAL generate_series(
    1,
    bond.term_years * bond.payment_frequency
) AS period(period_no);

-- Prices are constructed from a known positive yield and the same regular
-- periodic-compounding equation used by the C# example. The reference yield is
-- kept separately so the batch result can be checked after processing.
CREATE TEMP TABLE _synthetic_prices ON COMMIT DROP AS
WITH dirty_prices AS (
    SELECT
        bond.bond_id,
        bond.expected_yield,
        bond.accrued_fraction,
        bond.annual_coupon_rate,
        bond.payment_frequency,
        sum(
            (cashflow.coupon_amount_per_100
                + cashflow.principal_amount_per_100)::double precision
            / power(
                1.0 + bond.expected_yield::double precision / bond.payment_frequency,
                cashflow.period_no::double precision - bond.accrued_fraction
            )
        ) AS dirty_price
    FROM _synthetic_bonds AS bond
    JOIN _synthetic_cashflows AS cashflow USING (bond_id)
    GROUP BY
        bond.bond_id,
        bond.expected_yield,
        bond.accrued_fraction,
        bond.annual_coupon_rate,
        bond.payment_frequency
)
SELECT
    bond_id,
    expected_yield,
    (
        dirty_price
        - 100.0 * annual_coupon_rate / payment_frequency * accrued_fraction
    ) AS clean_price
FROM dirty_prices;

INSERT INTO bonds (
    bond_id, annual_coupon_rate, payment_frequency, day_count_convention, currency
)
SELECT
    bond_id, annual_coupon_rate, payment_frequency, day_count_convention, 'JPY'
FROM _synthetic_bonds;

-- Keep the last coupon as historical schedule data. The batch infers the
-- previous coupon date from cashflows on or before the settlement date.
INSERT INTO bond_cashflows (
    bond_id, payment_date, coupon_amount_per_100, principal_amount_per_100
)
SELECT
    bond.bond_id,
    bond.previous_coupon_date,
    (100.0 * bond.annual_coupon_rate / bond.payment_frequency)::numeric(18, 10),
    0::numeric(18, 10)
FROM _synthetic_bonds AS bond;

INSERT INTO bond_cashflows (
    bond_id, payment_date, coupon_amount_per_100, principal_amount_per_100
)
SELECT
    bond.bond_id,
    cashflow.payment_date,
    cashflow.coupon_amount_per_100,
    cashflow.principal_amount_per_100
FROM _synthetic_cashflows AS cashflow
JOIN _synthetic_bonds AS bond USING (bond_id);

INSERT INTO yield_requests (bond_id, settlement_date, clean_price_per_100)
SELECT
    bond.bond_id,
    bond.settlement_date,
    round(price.clean_price::numeric, 8)
FROM _synthetic_bonds AS bond
JOIN _synthetic_prices AS price USING (bond_id);

INSERT INTO synthetic_yield_targets (request_id, run_id, expected_yield)
SELECT
    request.request_id,
    :'synthetic_run_id',
    price.expected_yield
FROM _synthetic_prices AS price
JOIN _synthetic_bonds AS bond USING (bond_id)
JOIN yield_requests AS request
    ON request.bond_id = bond.bond_id;

SELECT
    :'synthetic_run_id' AS synthetic_run_id,
    count(*) AS generated_requests,
    sum(bond.term_years * bond.payment_frequency) AS generated_cashflows,
    min(round(price.clean_price::numeric, 8)) AS min_clean_price,
    max(round(price.clean_price::numeric, 8)) AS max_clean_price
FROM _synthetic_bonds AS bond
JOIN _synthetic_prices AS price USING (bond_id);

COMMIT;
