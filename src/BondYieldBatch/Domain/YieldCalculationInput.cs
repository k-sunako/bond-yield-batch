namespace BondYieldBatch.Domain;

/// <summary>
/// One clean-price observation plus its regular future cash-flow schedule.
/// Prices and cash flows are quoted per 100 of nominal amount.
/// </summary>
public sealed record YieldCalculationInput(
    decimal CleanPricePer100,
    decimal AnnualCouponRate,
    int PaymentFrequency,
    DateOnly SettlementDate,
    DateOnly PreviousCouponDate,
    string DayCountConvention,
    IReadOnlyList<decimal> FutureCashflowsPer100);
