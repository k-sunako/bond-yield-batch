using BondYieldBatch.Application;
using BondYieldBatch.Infrastructure;
using Npgsql;

var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("Missing environment variable: ConnectionStrings__Postgres");
    return 2;
}

await using var dataSource = NpgsqlDataSource.Create(connectionString);
var repository = new PostgresYieldRepository(dataSource);
var runner = new BondYieldBatchRunner(repository, new BondYieldCalculator());
return await runner.RunAsync(CancellationToken.None);
