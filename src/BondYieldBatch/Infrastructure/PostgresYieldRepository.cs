using BondYieldBatch.Diagnostics;
using BondYieldBatch.Domain;
using Npgsql;

namespace BondYieldBatch.Infrastructure;

/// <summary>Small ADO.NET repository so the batch's SQL remains visible while learning.</summary>
public sealed class PostgresYieldRepository(NpgsqlDataSource dataSource)
{
    public async Task<IReadOnlyList<PendingYieldRequest>> ListPendingRequestsAsync(
        CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT request_id, bond_id, settlement_date, clean_price_per_100
            FROM yield_requests
            WHERE status = 'pending'
            ORDER BY request_id;
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var requests = new List<PendingYieldRequest>();
        while (await reader.ReadAsync(cancellationToken))
        {
            requests.Add(new PendingYieldRequest(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetFieldValue<DateOnly>(2),
                reader.GetDecimal(3)));
        }

        return requests;
    }

    public async Task<YieldCalculationInput> LoadInputAsync(
        PendingYieldRequest request,
        CancellationToken cancellationToken)
    {
        const string termsSql = """
            SELECT b.annual_coupon_rate,
                   b.payment_frequency,
                   b.day_count_convention,
                   (SELECT max(cf.payment_date)
                    FROM bond_cashflows cf
                    WHERE cf.bond_id = b.bond_id
                      AND cf.payment_date <= @settlement_date) AS previous_coupon_date
            FROM bonds b
            WHERE b.bond_id = @bond_id;
            """;

        decimal annualCouponRate;
        int paymentFrequency;
        string dayCountConvention;
        DateOnly previousCouponDate;

        using (BatchTelemetry.Measure("db.load_bond_terms"))
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(termsSql, connection);
            command.Parameters.AddWithValue("bond_id", request.BondId);
            command.Parameters.AddWithValue("settlement_date", request.SettlementDate);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new InvalidOperationException($"Bond '{request.BondId}' was not found.");
            if (reader.IsDBNull(3))
                throw new InvalidOperationException("No previous coupon date exists for this settlement.");

            annualCouponRate = reader.GetDecimal(0);
            paymentFrequency = reader.GetInt16(1);
            dayCountConvention = reader.GetString(2);
            previousCouponDate = reader.GetFieldValue<DateOnly>(3);
        }

        const string cashflowsSql = """
            SELECT coupon_amount_per_100 + principal_amount_per_100
            FROM bond_cashflows
            WHERE bond_id = @bond_id
              AND payment_date > @settlement_date
            ORDER BY payment_date;
            """;

        var futureCashflows = new List<decimal>();
        using (BatchTelemetry.Measure("db.load_future_cashflows"))
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(cashflowsSql, connection);
            command.Parameters.AddWithValue("bond_id", request.BondId);
            command.Parameters.AddWithValue("settlement_date", request.SettlementDate);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                futureCashflows.Add(reader.GetDecimal(0));
        }

        return new YieldCalculationInput(
            request.CleanPricePer100,
            annualCouponRate,
            paymentFrequency,
            request.SettlementDate,
            previousCouponDate,
            dayCountConvention,
            futureCashflows);
    }

    public async Task SaveSucceededAsync(
        long requestId,
        YieldCalculationResult result,
        CancellationToken cancellationToken)
    {
        const string insertResultSql = """
            INSERT INTO yield_results (
                request_id, yield_rate, accrued_interest_per_100, dirty_price_per_100,
                repriced_dirty_price_per_100, pricing_residual_per_100, calculation_version)
            VALUES (
                @request_id, @yield_rate, @accrued_interest, @dirty_price,
                @repriced_dirty_price, @pricing_residual, 'ytm-regular-30-360-v1')
            ON CONFLICT (request_id) DO UPDATE SET
                yield_rate = EXCLUDED.yield_rate,
                accrued_interest_per_100 = EXCLUDED.accrued_interest_per_100,
                dirty_price_per_100 = EXCLUDED.dirty_price_per_100,
                repriced_dirty_price_per_100 = EXCLUDED.repriced_dirty_price_per_100,
                pricing_residual_per_100 = EXCLUDED.pricing_residual_per_100,
                calculation_version = EXCLUDED.calculation_version,
                calculated_at = now();
            """;
        const string markCompletedSql = """
            UPDATE yield_requests
            SET status = 'completed', error_message = NULL, processed_at = now()
            WHERE request_id = @request_id;
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var command = new NpgsqlCommand(insertResultSql, connection, transaction))
        {
            command.Parameters.AddWithValue("request_id", requestId);
            command.Parameters.AddWithValue("yield_rate", result.YieldRate);
            command.Parameters.AddWithValue("accrued_interest", result.AccruedInterestPer100);
            command.Parameters.AddWithValue("dirty_price", result.DirtyPricePer100);
            command.Parameters.AddWithValue("repriced_dirty_price", result.RepricedDirtyPricePer100);
            command.Parameters.AddWithValue("pricing_residual", result.PricingResidualPer100);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var command = new NpgsqlCommand(markCompletedSql, connection, transaction))
        {
            command.Parameters.AddWithValue("request_id", requestId);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task MarkFailedAsync(
        long requestId,
        string message,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE yield_requests
            SET status = 'failed', error_message = @error_message, processed_at = now()
            WHERE request_id = @request_id AND status = 'pending';
            """;

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("request_id", requestId);
        command.Parameters.AddWithValue("error_message", message);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
