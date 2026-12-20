namespace EquityHub.Domain;

public readonly record struct DatedFlow(DateOnly Date, decimal Amount);

public static class XirrCalculator
{
    // ACT/365, from the investor's perspective: deposits are negative, proceeds positive.
    // Return an annual fraction only when there is one representable rate above -100%.
    public static decimal? Calculate(IEnumerable<DatedFlow> flows)
    {
        var daily = flows.AggregateBy(flow => flow.Date, 0m, (sum, flow) => sum + flow.Amount)
            .Where(day => day.Value != 0)
            .Select(day => new DatedFlow(day.Key, day.Value))
            .OrderBy(flow => flow.Date)
            .ToArray();
        if (daily.Length < 2) return null;

        // For gains, q is the daily discount factor. For losses, reverse time and
        // use its reciprocal. Both searches then use powers bounded by one.
        var gains = InteriorRoots(daily);
        if (gains is null || gains.Count > 1) return null;
        Array.Reverse(daily);
        var losses = InteriorRoots(daily);
        if (losses is null) return null;
        var zeroRate = daily.Sum(flow => flow.Amount) == 0;
        if (gains.Count + losses.Count + (zeroRate ? 1 : 0) != 1) return null;
        if (zeroRate) return 0m;
        if (losses.Count == 1)
        {
            var growth = Power(losses[0], 365);
            return growth == 0 ? null : growth - 1;
        }

        try
        {
            return Power(1 / gains[0], 365) - 1;
        }
        catch (OverflowException)
        {
            // Annualizing a large gain over a short period can exceed decimal.MaxValue.
            return null;
        }
    }

    // Solve P(q) = sum(amount[i] * q^days[i]) strictly inside (0, 1).
    private static List<decimal>? InteriorRoots(DatedFlow[] flows)
    {
        var total = 0m;
        var changes = 0;
        var sign = Math.Sign(flows[0].Amount);
        foreach (var flow in flows)
        {
            total += flow.Amount;
            if (total == 0 || Math.Sign(total) == sign) continue;
            sign = -sign;
            changes++;
        }

        // The coefficients of P(q)/(1-q) are the running totals. With one
        // sign change its positive and negative terms can cross at most once.
        if (changes == 0) return [];
        if (changes == 1 && total != 0)
        {
            var root = Bisect(flows, 0, 1, Math.Sign(flows[0].Amount));
            return root is > 0 and < 1 ? [root] : null;
        }

        // Divide P by q^pivot before differentiating. This preserves roots and
        // removes one coefficient and one sign change. The derivative's roots
        // split the interval into monotone pieces, including touching roots.
        var pivot = 0;
        while (Math.Sign(flows[pivot + 1].Amount) == Math.Sign(flows[0].Amount)) pivot++;
        var pivotDay = flows[pivot].Date.DayNumber;
        var span = Math.Abs(flows[^1].Date.DayNumber - flows[0].Date.DayNumber);
        var derivative = new DatedFlow[flows.Length - 1];
        for (var i = 0; i < flows.Length; i++)
        {
            if (i == pivot) continue;
            var weight = (flows[i].Date.DayNumber - pivotDay) / (decimal)span;
            var amount = flows[i].Amount * weight;
            if (amount == 0) return null; // Underflow would change the number of sign changes.
            derivative[i < pivot ? i : i - 1] = flows[i] with { Amount = amount };
        }

        var turningPoints = InteriorRoots(derivative);
        if (turningPoints is null) return null;
        var roots = new List<decimal>();
        var lower = 0m;
        var lowerSign = Math.Sign(flows[0].Amount);
        foreach (var upper in turningPoints.Append(1m))
        {
            var upperSign = Math.Sign(upper == 1 ? total : Evaluate(flows, upper, atTurningPoint: true));
            if (lowerSign * upperSign < 0)
            {
                var root = Bisect(flows, lower, upper, lowerSign);
                if (root == lower || root == upper) return null;
                roots.Add(root);
            }
            if (upperSign == 0 && upper != 1) roots.Add(upper);
            lower = upper;
            lowerSign = upperSign;
        }
        return roots;
    }

    private static decimal Bisect(DatedFlow[] flows, decimal lower, decimal upper, int lowerSign)
    {
        while (true)
        {
            var middle = lower + (upper - lower) / 2;
            if (middle == lower || middle == upper) return middle;
            var sign = Math.Sign(Evaluate(flows, middle));
            if (sign == 0) return middle;
            if (sign == lowerSign) lower = middle;
            else upper = middle;
        }
    }

    private static decimal Evaluate(DatedFlow[] flows, decimal factor, bool atTurningPoint = false)
    {
        // Sparse Horner evaluation: only raise the factor to gaps between dates.
        var value = flows[^1].Amount;
        var magnitude = Math.Abs(value);
        for (var i = flows.Length - 2; i >= 0; i--)
        {
            var days = Math.Abs(flows[i + 1].Date.DayNumber - flows[i].Date.DayNumber);
            var discount = Power(factor, days);
            value = flows[i].Amount + value * discount;
            if (atTurningPoint) magnitude = Math.Abs(flows[i].Amount) + magnitude * discount;
        }
        // A repeated root touches zero without crossing. Allow for decimal
        // cancellation only at a stationary point, not during bisection.
        if (atTurningPoint && Math.Abs(value) <= magnitude * 1e-25m) return 0;
        return value;
    }

    private static decimal Power(decimal value, int exponent)
    {
        var result = 1m;
        while (exponent > 0)
        {
            if ((exponent & 1) != 0) result *= value;
            exponent >>= 1;
            if (exponent != 0) value *= value;
        }
        return result;
    }
}
