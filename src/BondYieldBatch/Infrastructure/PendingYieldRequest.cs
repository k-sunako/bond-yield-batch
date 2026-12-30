namespace BondYieldBatch.Infrastructure;

public sealed record PendingYieldRequest(
    long RequestId,
    string BondId,
    DateOnly SettlementDate,
    decimal CleanPricePer100);
