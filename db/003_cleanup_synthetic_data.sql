-- Remove one generated synthetic-data run by the run ID printed by
-- db/002_generate_synthetic_data.sql.
-- Usage:
--   docker compose exec -T db psql -U bond_app -d bond_yield \
--     -v run_id=12345 < db/003_cleanup_synthetic_data.sql

\set ON_ERROR_STOP on
\set timing on

\if :{?run_id}
\else
  \echo Supply -v run_id=<Synthetic run ID>.
  \quit 2
\endif

SELECT (:'run_id' ~ '^[0-9]+$') AS run_id_valid \gset
\if :run_id_valid
\else
  \echo run_id must contain only digits.
  \quit 2
\endif

BEGIN;

DELETE FROM yield_results AS result
USING yield_requests AS request
WHERE result.request_id = request.request_id
  AND request.bond_id LIKE 'SYNTH-' || :'run_id' || '-%';

-- synthetic_yield_targets rows are removed by their ON DELETE CASCADE FK.
DELETE FROM yield_requests
WHERE bond_id LIKE 'SYNTH-' || :'run_id' || '-%';

DELETE FROM bond_cashflows AS cashflow
USING bonds AS bond
WHERE cashflow.bond_id = bond.bond_id
  AND bond.bond_id LIKE 'SYNTH-' || :'run_id' || '-%';

DELETE FROM bonds
WHERE bond_id LIKE 'SYNTH-' || :'run_id' || '-%';

COMMIT;
