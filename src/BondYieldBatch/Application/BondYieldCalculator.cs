using BondYieldBatch.Domain;

namespace BondYieldBatch.Application;

/// <summary>
/// Educational YTM calculator for regular coupon schedules. It intentionally
/// supports only the documented 30/360 sample subset and periodic compounding.
/// </summary>
public sealed class BondYieldCalculator
{
    private const double PriceTolerance = 1e-11;
    private const int MaximumIterations = 256;
    private const double MinimumBaseEpsilon = 1e-9;

    public YieldCalculationResult Calculate(YieldCalculationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Validate(input);

        var accruedDays = Thirty360Days(input.PreviousCouponDate, input.SettlementDate);
        var periodDays = 360.0 / input.PaymentFrequency;
        var accruedFraction = accruedDays / periodDays;
        if (accruedFraction < 0.0 || accruedFraction >= 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(input), "Settlement must fall within the current coupon period.");
        }

        var couponPerPeriod = 100.0 * (double)input.AnnualCouponRate / input.PaymentFrequency;
        var accruedInterest = couponPerPeriod * accruedFraction;
        var dirtyPrice = (double)input.CleanPricePer100 + accruedInterest;
        var cashflows = input.FutureCashflowsPer100.Select(value => (double)value).ToArray();

        var yieldRate = SolveYield(dirtyPrice, cashflows, input.PaymentFrequency, accruedFraction);
        var repricedDirty = PriceFromYield(yieldRate, cashflows, input.PaymentFrequency, accruedFraction);

        return new YieldCalculationResult(
            (decimal)yieldRate,
            (decimal)accruedInterest,
            (decimal)dirtyPrice,
            (decimal)repricedDirty,
            (decimal)(repricedDirty - dirtyPrice));
    }

    private static void Validate(YieldCalculationInput input)
    {
        if (input.CleanPricePer100 <= 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "Clean price must be positive.");
        if (input.AnnualCouponRate < 0m)
            throw new ArgumentOutOfRangeException(nameof(input), "Coupon rate cannot be negative.");
        if (input.PaymentFrequency is not (1 or 2 or 4))
            throw new NotSupportedException("Supported payment frequencies are annual, semiannual, and quarterly.");
        if (input.DayCountConvention != "30/360-BondBasis")
            throw new NotSupportedException($"Unsupported day-count convention: {input.DayCountConvention}");
        if (input.SettlementDate < input.PreviousCouponDate)
            throw new ArgumentException("Settlement date precedes the previous coupon date.", nameof(input));
        if (input.FutureCashflowsPer100.Count == 0 || input.FutureCashflowsPer100.Any(value => value < 0m))
            throw new ArgumentException("At least one non-negative future cash flow is required.", nameof(input));
        if (input.FutureCashflowsPer100.All(value => value == 0m))
            throw new ArgumentException("Future cash flows cannot all be zero.", nameof(input));
    }

    private static double SolveYield(
        double targetDirtyPrice,
        IReadOnlyList<double> cashflows,
        int frequency,
        double accruedFraction)
    {
        // With positive cash flows, price decreases monotonically for y > -frequency.
        var low = -frequency + MinimumBaseEpsilon;
        var high = 0.05;
        var priceAtLow = PriceFromYield(low, cashflows, frequency, accruedFraction);
        if (priceAtLow < targetDirtyPrice)
            throw new InvalidOperationException("Could not bracket a yield below the lower search bound.");

        while (PriceFromYield(high, cashflows, frequency, accruedFraction) > targetDirtyPrice && high < 1_000_000.0)
            high = high * 2.0 + 0.05;

        if (PriceFromYield(high, cashflows, frequency, accruedFraction) > targetDirtyPrice)
            throw new InvalidOperationException("Could not bracket a yield below the upper search bound.");

        for (var iteration = 0; iteration < MaximumIterations; iteration++)
        {
            var middle = (low + high) / 2.0;
            var modelPrice = PriceFromYield(middle, cashflows, frequency, accruedFraction);
            if (Math.Abs(modelPrice - targetDirtyPrice) <= PriceTolerance)
                return middle;

            if (modelPrice > targetDirtyPrice)
                low = middle;
            else
                high = middle;
        }

        return (low + high) / 2.0;
    }

    private static double PriceFromYield(
        double annualYield,
        IReadOnlyList<double> cashflows,
        int frequency,
        double accruedFraction)
    {
        var periodicBase = 1.0 + annualYield / frequency;
        if (periodicBase <= 0.0)
            return double.PositiveInfinity;

        var price = 0.0;
        for (var index = 0; index < cashflows.Count; index++)
        {
            var periodExponent = index + 1.0 - accruedFraction;
            price += cashflows[index] / Math.Pow(periodicBase, periodExponent);
        }

        return price;
    }

    private static int Thirty360Days(DateOnly start, DateOnly end)
    {
        // This subset is sufficient for the chapter's 2022-07-28 to 2022-08-23
        // example. February and day-31 edge rules are deliberately rejected until
        // they are verified against the book/QuantLib convention.
        if (start.Month == 2 || end.Month == 2 || start.Day == 31 || end.Day == 31)
        {
            throw new NotSupportedException(
                "February and day-31 30/360 edge cases are not implemented in this learning version.");
        }

        var startDay = Math.Min(start.Day, 30);
        var endDay = Math.Min(end.Day, 30);
        return 360 * (end.Year - start.Year)
             + 30 * (end.Month - start.Month)
             + endDay - startDay;
    }
}
