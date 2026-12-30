using BondYieldBatch.Application;
using BondYieldBatch.Domain;
using Xunit;

namespace BondYieldBatch.Tests;

public sealed class BondYieldCalculatorTests
{
    private readonly BondYieldCalculator _calculator = new();

    [Fact]
    public void ChapterFourSemiannualExample_ReproducesApproximateBookYield()
    {
        var input = new YieldCalculationInput(
            CleanPricePer100: 97.00m,
            AnnualCouponRate: 0.0037m,
            PaymentFrequency: 2,
            SettlementDate: new DateOnly(2022, 8, 23),
            PreviousCouponDate: new DateOnly(2022, 7, 28),
            DayCountConvention: "30/360-BondBasis",
            FutureCashflowsPer100: [0.185m, 0.185m, 0.185m, 0.185m, 0.185m, 100.185m]);

        var result = _calculator.Calculate(input);

        Assert.InRange((double)result.YieldRate, 0.01417, 0.01420);
        Assert.InRange((double)result.AccruedInterestPer100, 0.02568, 0.02571);
        Assert.InRange((double)result.DirtyPricePer100, 97.02568, 97.02571);
        Assert.InRange(Math.Abs((double)result.PricingResidualPer100), 0.0, 1e-9);
    }

    [Fact]
    public void SettlementOnPreviousCouponDate_HasNoAccruedInterest()
    {
        var input = new YieldCalculationInput(
            CleanPricePer100: 100m,
            AnnualCouponRate: 0.04m,
            PaymentFrequency: 2,
            SettlementDate: new DateOnly(2024, 1, 30),
            PreviousCouponDate: new DateOnly(2024, 1, 30),
            DayCountConvention: "30/360-BondBasis",
            FutureCashflowsPer100: [2m, 102m]);

        var result = _calculator.Calculate(input);

        Assert.Equal(0m, result.AccruedInterestPer100);
        Assert.Equal(100m, result.DirtyPricePer100);
    }

    [Fact]
    public void FebruaryDayCountEdgeCase_IsExplicitlyRejected()
    {
        var input = new YieldCalculationInput(
            CleanPricePer100: 97m,
            AnnualCouponRate: 0.0037m,
            PaymentFrequency: 2,
            SettlementDate: new DateOnly(2023, 2, 15),
            PreviousCouponDate: new DateOnly(2023, 1, 30),
            DayCountConvention: "30/360-BondBasis",
            FutureCashflowsPer100: [0.185m, 100.185m]);

        Assert.Throws<NotSupportedException>(() => _calculator.Calculate(input));
    }
}
