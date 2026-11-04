using RsiTide.Core;

var checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new Exception(message);
}
void Near(double actual, double expected, double tolerance, string message)
{
    Check(double.IsNaN(expected) ? double.IsNaN(actual) : Math.Abs(actual - expected) <= tolerance,
        $"{message}: expected {expected:R}, actual {actual:R}");
}
void Equal(RsiTideResult a, RsiTideResult b, string message)
{
    Near(a.Rsi, b.Rsi, 1e-12, message + " RSI");
    Near(a.RsiSlope, b.RsiSlope, 1e-12, message + " RSI slope");
    Near(a.SignalLine, b.SignalLine, 1e-12, message + " signal");
    Near(a.NormalizedRmse, b.NormalizedRmse, 1e-12, message + " error");
    Check(a.Signals == b.Signals, message + " signals");
}

// Known mathematical polynomials, not a second copy of the port's QR routine.
foreach (var (window, degree) in new[] { (21, 1), (21, 2), (15, 3), (25, 4), (2, 1) })
{
    var fit = new PolynomialDifferentiator(window, degree);
    for (var power = 0; power <= degree; power++)
    {
        var scale = Math.Pow(window, power);
        var y = Enumerable.Range(0, window).Select(x => 40 + Math.Pow(x, power) / scale).ToArray();
        var expected = power == 0 ? 0 : power * Math.Pow(window - 1, power - 1) / scale;
        var (slope, rmse) = fit.Evaluate(y);
        Near(slope, expected, 2e-9, $"polynomial w={window} d={degree} power={power}");
        Near(rmse, 0, 2e-10, "exact polynomial residual");
    }
}

// Independent centered normal-equation fit with pivoted Gaussian elimination.
// This checks arbitrary non-polynomial samples against a different formulation.
var random = new Random(71321);
foreach (var degree in new[] { 1, 2, 3, 4 })
{
    var fit = new PolynomialDifferentiator(21, degree);
    for (var trial = 0; trial < 20; trial++)
    {
        var y = Enumerable.Range(0, 21).Select(_ => 10 + random.NextDouble() * 80).ToArray();
        var expected = IndependentFit(y, degree);
        var actual = fit.Evaluate(y);
        Near(actual.Derivative, expected.Slope, 2e-8, "independent derivative");
        Near(actual.NormalizedRmse, expected.Error, 2e-10, "independent residual");
    }
}

// Warmup: first valid RSI uses exactly length close changes, not bar-zero=0.
var seedEngine = new RsiTideEngine(new() { RsiLength = 3, Window = 3, Degree = 2, SignalLength = 2 });
double[] seedPrices = [100, 103, 102, 104, 100];
for (var bar = 0; bar < seedPrices.Length; bar++)
{
    var result = seedEngine.Calculate(bar, seedPrices[bar]);
    if (bar < 3) Near(result.Rsi, double.NaN, 0, "RSI warmup");
    if (bar == 3) Near(result.Rsi, 100 - 100 / 6.0, 1e-12, "SMA-seeded RMA RSI");
    if (bar == 4) Near(result.Rsi, 100 - 100 / (1 + (10.0 / 9) / (14.0 / 9)), 1e-12, "recursive Wilder RSI");
}
var defaultEngine = new RsiTideEngine(new());
for (var bar = 0; bar <= 41; bar++)
{
    var result = defaultEngine.Calculate(bar, 100 + Math.Sin(bar * .3) * 3);
    if (bar < 21) Check(double.IsNaN(result.Rsi), "default RSI requires 21 changes");
    if (bar < 41) Check(double.IsNaN(result.RsiSlope), "default RSI slope requires 21 valid RSI samples");
    if (bar == 41)
    {
        Check(double.IsFinite(result.RsiSlope), "default RSI slope first valid bar index=41");
        Near(result.SignalLine, result.RsiSlope, 0, "EMA seeds at first valid RSI slope");
        Check(result.Signals == default, "no crossover against missing previous RSI slope");
    }
}

// Live rollback parity: provisional intrabar ticks must not enter RSI/EMA twice.
foreach (var condition in Enum.GetValues<SignalCondition>())
foreach (var filter in new[] { false, true })
{
    var settings = new RsiTideSettings
    {
        BuyCondition = condition, SellCondition = condition, ExitCondition = condition,
        UseRmse = filter
    };
    var history = new RsiTideEngine(settings);
    var live = new RsiTideEngine(settings);
    var longCount = 0;
    var shortCount = 0;
    var prices = Enumerable.Range(0, 500)
        .Select(i => 100 + 6 * Math.Sin(i * .19) + 2 * Math.Cos(i * .61) + i * .002).ToArray();
    for (var bar = 0; bar < prices.Length; bar++)
    {
        var expected = history.Calculate(bar, prices[bar]);
        for (var tick = 0; tick < 7; tick++)
            live.Calculate(bar, prices[bar] + Math.Sin(tick) * 2);
        var actual = live.Calculate(bar, prices[bar]);
        Equal(actual, expected, $"live rollback {condition}/{filter}/{bar}");
        if (actual.Signals.Long) longCount++;
        if (actual.Signals.Short) shortCount++;
        Check(actual.Signals.Long == actual.Signals.ExitShort, "default same-mode long/exit-short identity");
        Check(actual.Signals.Short == actual.Signals.ExitLong, "default same-mode short/exit-long identity");
    }
    Check(longCount > 0 && shortCount > 0, "exercise both signal directions");
    live.Clear();
    Check(live.Count == 0, "clear discards prior state");
    for (var bar = 0; bar < prices.Length; bar++)
        Equal(live.Calculate(bar, prices[bar]), history[bar], "full history replay");
    for (var bar = 100; bar < prices.Length; bar++)
        Equal(live.Calculate(bar, prices[bar]), history[bar], "earlier-bar suffix recalculation");
}

// Equality and unavailable-value boundaries in crossover/crossunder and threshold rules.
var zero = new RsiTideSettings();
Check(RsiTideEngine.EvaluateSignals(zero, 1, 0, -1, 0, 0, 0).Long, "cross from equal zero");
Check(!RsiTideEngine.EvaluateSignals(zero, 0, -1, -2, 0, 0, 0).Long, "touch zero is not cross");
Check(!RsiTideEngine.EvaluateSignals(zero, 1, double.NaN, -1, 0, 0, 0).Long, "missing previous value never crosses");
var direction = zero with { BuyCondition = SignalCondition.DirectionChange, SellCondition = SignalCondition.DirectionChange };
Check(RsiTideEngine.EvaluateSignals(direction, -2, -4, -3, 0, 0, 0).Long, "direction turn while negative");
Check(!RsiTideEngine.EvaluateSignals(direction, -2, -4, -4, 0, 0, 0).Long, "equal-value plateau is not turn");
Check(!RsiTideEngine.EvaluateSignals(direction, 3, 2, 4, 0, 0, 0).Long, "positive valley excluded");
var crossing = zero with { BuyCondition = SignalCondition.SignalLineCrossing };
Check(RsiTideEngine.EvaluateSignals(crossing, -1, -3, -4, -2, -3, 0).Long, "EMA cross can be below zero");
var filtered = zero with { UseRmse = true, RmseThresholdPercent = 10 };
Check(!RsiTideEngine.EvaluateSignals(filtered, 1, -1, -2, 0, 0, .1).Long, "threshold equality rejected");
Check(RsiTideEngine.EvaluateSignals(filtered, 1, -1, -2, 0, 0, .099).Long, "strictly below threshold accepted");
Check(!RsiTideEngine.EvaluateSignals(filtered, 1, -1, -2, 0, 0, double.NaN).ExitShort, "NA error blocks exits too");
Check(RsiTideEngine.EvaluateSignals(zero, 1, -1, -2, 0, 0, double.NaN).ExitShort, "disabled filter ignores NA error");
var mixed = zero with { SellCondition = SignalCondition.DirectionChange, ExitCondition = SignalCondition.SignalLineCrossing };
var mixedResult = RsiTideEngine.EvaluateSignals(mixed, .1, -.1, -.2, .5, .5, 0);
Check(mixedResult.Long && !mixedResult.ExitShort, "entry and exit modes remain independent");
var invalid = new RsiTideEngine(zero with { Window = 2, Degree = 2 });
Check(invalid.Settings.ValidationError.Length > 0, "invalid dimensions explained");
Check(double.IsNaN(invalid.Calculate(0, 100).RsiSlope), "invalid dimensions never emit unstable numbers");
var zeroFit = new PolynomialDifferentiator(21, 2).Evaluate(new double[21]);
Check(double.IsNaN(zeroFit.NormalizedRmse), "zero RSI mean remains NA");
foreach (var step in new[] { -1, 0, 1 })
{
    var boundary = new RsiTideEngine(new() { RsiLength = 3, Window = 3, Degree = 1 });
    for (var bar = 0; bar < 10; bar++)
    {
        var result = boundary.Calculate(bar, 100 + step * bar);
        if (bar >= 3) Near(result.Rsi, step < 0 ? 0 : 100, 0, "RSI one-sided/flat boundary");
    }
}
Console.WriteLine($"PASS: {checks} assertions. Mathematical fit, RSI warmup, signal modes, RMSE boundaries, realtime rollback and replay.");

static (double Slope, double Error) IndependentFit(double[] y, int degree)
{
    var n = y.Length;
    var m = degree + 1;
    var half = (n - 1) / 2.0;
    var matrix = new double[m, m + 1];
    for (var row = 0; row < m; row++)
    {
        for (var column = 0; column < m; column++)
            matrix[row, column] = Enumerable.Range(0, n).Sum(i => Math.Pow((i - half) / half, row + column));
        matrix[row, m] = Enumerable.Range(0, n).Sum(i => y[i] * Math.Pow((i - half) / half, row));
    }
    for (var k = 0; k < m; k++)
    {
        var pivot = k;
        for (var i = k + 1; i < m; i++)
            if (Math.Abs(matrix[i, k]) > Math.Abs(matrix[pivot, k])) pivot = i;
        for (var j = k; j <= m; j++)
            (matrix[k, j], matrix[pivot, j]) = (matrix[pivot, j], matrix[k, j]);
        var div = matrix[k, k];
        for (var j = k; j <= m; j++) matrix[k, j] /= div;
        for (var i = 0; i < m; i++)
        {
            if (i == k) continue;
            var factor = matrix[i, k];
            for (var j = k; j <= m; j++) matrix[i, j] -= factor * matrix[k, j];
        }
    }
    var derivative = Enumerable.Range(1, degree).Sum(i => i * matrix[i, m]) / half;
    var mse = Enumerable.Range(0, n).Average(i =>
    {
        var estimate = Enumerable.Range(0, m).Sum(j => matrix[j, m] * Math.Pow((i - half) / half, j));
        return Math.Pow(y[i] - estimate, 2);
    });
    return (derivative, Math.Sqrt(mse) / y.Average());
}
