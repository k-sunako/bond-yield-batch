using BondYieldBatch.Diagnostics;
using BondYieldBatch.Domain;
using BondYieldBatch.Infrastructure;

namespace BondYieldBatch.Application;

public sealed class BondYieldBatchRunner(
    PostgresYieldRepository repository,
    BondYieldCalculator calculator)
{
    public async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        using var runMeasurement = BatchTelemetry.Measure("batch.run");

        IReadOnlyList<PendingYieldRequest> requests;
        using (BatchTelemetry.Measure("batch.list_pending"))
            requests = await repository.ListPendingRequestsAsync(cancellationToken);

        if (requests.Count == 0)
        {
            runMeasurement.SetOutcome("no_pending");
            using (BatchTelemetry.Measure("batch.log_no_pending"))
                Console.WriteLine("No pending yield requests.");
            return 0;
        }

        var failureCount = 0;
        foreach (var request in requests)
        {
            using var requestMeasurement = BatchTelemetry.Measure("batch.request");
            try
            {
                YieldCalculationInput input;
                using (BatchTelemetry.Measure("batch.load_input"))
                    input = await repository.LoadInputAsync(request, cancellationToken);

                YieldCalculationResult result;
                using (BatchTelemetry.Measure("batch.calculate"))
                    result = calculator.Calculate(input);

                using (BatchTelemetry.Measure("batch.save_succeeded"))
                    await repository.SaveSucceededAsync(request.RequestId, result, cancellationToken);

                using (BatchTelemetry.Measure("batch.log_success"))
                {
                    Console.WriteLine(
                        $"request={request.RequestId} bond={request.BondId} " +
                        $"yield={result.YieldRate:P6} dirty={result.DirtyPricePer100:F8} " +
                        $"residual={result.PricingResidualPer100:E2}");
                }

                requestMeasurement.SetOutcome("completed");
                BatchTelemetry.RecordRequestOutcome("completed");
            }
            catch (Exception exception)
            {
                failureCount++;
                var message = $"{exception.GetType().Name}: {exception.Message}";
                requestMeasurement.SetOutcome("failed");
                BatchTelemetry.RecordRequestOutcome("failed");

                using (BatchTelemetry.Measure("batch.mark_failed"))
                    await repository.MarkFailedAsync(request.RequestId, message, cancellationToken);

                using (BatchTelemetry.Measure("batch.log_failure"))
                    Console.Error.WriteLine($"request={request.RequestId} failed: {message}");
            }
        }

        using (BatchTelemetry.Measure("batch.log_summary"))
            Console.WriteLine($"Processed {requests.Count} request(s); failures={failureCount}.");

        runMeasurement.SetOutcome(failureCount == 0 ? "completed" : "completed_with_failures");
        return failureCount == 0 ? 0 : 1;
    }
}
