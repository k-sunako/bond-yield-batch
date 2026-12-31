using BondYieldBatch.Application;
using BondYieldBatch.Diagnostics;
using BondYieldBatch.Infrastructure;
using Npgsql;

var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("Missing environment variable: ConnectionStrings__Postgres");
    return 2;
}

using var telemetryProviders = BatchTelemetry.ConfigureOpenTelemetry();
try
{
    var dataSourceBuilder = new NpgsqlDataSourceBuilder(connectionString)
    {
        Name = "bond-yield-postgres"
    };
    await using var dataSource = dataSourceBuilder.Build();
    var repository = new PostgresYieldRepository(dataSource);
    var runner = new BondYieldBatchRunner(repository, new BondYieldCalculator());
    return await runner.RunAsync(CancellationToken.None);
}
finally
{
    BatchTelemetry.PrintSummary();
}
