namespace BondYieldBatch.Domain;

/// <summary>Annual nominal yield as a decimal rate (0.014 = 1.4%).</summary>
public sealed record YieldCalculationResult(
    decimal YieldRate,
    decimal AccruedInterestPer100,
    decimal DirtyPricePer100,
    decimal RepricedDirtyPricePer100,
    decimal PricingResidualPer100);
