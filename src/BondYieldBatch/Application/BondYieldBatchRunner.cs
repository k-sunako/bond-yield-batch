using BondYieldBatch.Infrastructure;

namespace BondYieldBatch.Application;

public sealed class BondYieldBatchRunner(
    PostgresYieldRepository repository,
    BondYieldCalculator calculator)
{
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var requests = await repository.ListPendingRequestsAsync(cancellationToken);
        if (requests.Count == 0)
        {
            Console.WriteLine("No pending yield requests.");
            return 0;
        }

        var failureCount = 0;
        foreach (var request in requests)
        {
            try
            {
                var input = await repository.LoadInputAsync(request, cancellationToken);
                var result = calculator.Calculate(input);
                await repository.SaveSucceededAsync(request.RequestId, result, cancellationToken);
                Console.WriteLine(
                    $"request={request.RequestId} bond={request.BondId} " +
                    $"yield={result.YieldRate:P6} dirty={result.DirtyPricePer100:F8} " +
                    $"residual={result.PricingResidualPer100:E2}");
            }
            catch (Exception exception)
            {
                failureCount++;
                var message = $"{exception.GetType().Name}: {exception.Message}";
                await repository.MarkFailedAsync(request.RequestId, message, cancellationToken);
                Console.Error.WriteLine($"request={request.RequestId} failed: {message}");
            }
        }

        Console.WriteLine($"Processed {requests.Count} request(s); failures={failureCount}.");
        return failureCount == 0 ? 0 : 1;
    }
}
