// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// Original Delta-RSI Oscillator Strategy: © tbiktag.
// C# port of the supplied Pine Script v4, including its uncentered QR fit.

using System;
using System.Collections.Generic;

namespace DeltaRsi.Core;

public enum SignalCondition
{
    ZeroCrossing,
    SignalLineCrossing,
    DirectionChange
}

public sealed record DeltaRsiSettings
{
    public int Degree { get; init; } = 2;
    public int RsiLength { get; init; } = 21;
    public int Window { get; init; } = 21;
    public int SignalLength { get; init; } = 9;
    public SignalCondition BuyCondition { get; init; }
    public SignalCondition SellCondition { get; init; }
    public SignalCondition ExitCondition { get; init; }
    public bool UseRmse { get; init; }
    public double RmseThresholdPercent { get; init; } = 10;

    public string ValidationError => Degree < 1 ? "Polynomial Order must be >= 1."
        : Window < 2 || Window <= Degree ? "Length must be greater than Polynomial Order."
        : RsiLength < 1 ? "RSI Length must be >= 1."
        : SignalLength < 1 ? "Signal Length must be >= 1."
        : !double.IsFinite(RmseThresholdPercent) || RmseThresholdPercent < 0
            ? "RSI fitting Error Threshold must be >= 0."
        : "";
}

public readonly record struct SignalSet(bool Long, bool Short, bool ExitLong, bool ExitShort);

public readonly record struct DeltaRsiResult(
    double Rsi, double Drsi, double SignalLine, double NormalizedRmse, SignalSet Signals);

/// <summary>
/// Pine-compatible chronological calculation. Replacing the current bar always
/// uses the previous bar's committed state, just like Pine realtime rollback.
/// There is deliberately no position state, close confirmation or extra filter.
/// </summary>
public sealed class DeltaRsiEngine
{
    private sealed record BarState(
        double Close, double GainSum, double LossSum,
        double AverageGain, double AverageLoss, DeltaRsiResult Result);

    private readonly List<BarState> _bars = new();
    private readonly PolynomialDifferentiator? _fit;
    public DeltaRsiSettings Settings { get; }
    public int Count => _bars.Count;
    public DeltaRsiResult this[int bar] => _bars[bar].Result;

    public DeltaRsiEngine(DeltaRsiSettings settings)
    {
        Settings = settings;
        if (settings.ValidationError.Length == 0)
            _fit = new(settings.Window, settings.Degree);
    }

    public void Clear() => _bars.Clear();

    public DeltaRsiResult Calculate(int bar, double close)
    {
        if (bar < 0 || bar > Count)
            throw new ArgumentOutOfRangeException(nameof(bar), "Bars must be calculated chronologically.");

        // Recalculation of an earlier bar invalidates the dependent suffix.
        if (bar < Count)
            _bars.RemoveRange(bar, Count - bar);

        var previous = bar == 0 ? null : _bars[bar - 1];
        var gainSum = previous?.GainSum ?? 0;
        var lossSum = previous?.LossSum ?? 0;
        var averageGain = double.NaN;
        var averageLoss = double.NaN;
        var rsi = double.NaN;

        if (_fit is not null && previous is not null)
        {
            var change = close - previous.Close;
            var gain = Math.Max(change, 0);
            var loss = Math.Max(-change, 0);
            if (bar <= Settings.RsiLength)
            {
                gainSum += gain;
                lossSum += loss;
                if (bar == Settings.RsiLength)
                {
                    averageGain = gainSum / Settings.RsiLength;
                    averageLoss = lossSum / Settings.RsiLength;
                }
            }
            else
            {
                var alpha = 1.0 / Settings.RsiLength;
                averageGain = alpha * gain + (1 - alpha) * previous.AverageGain;
                averageLoss = alpha * loss + (1 - alpha) * previous.AverageLoss;
            }

            // TradingView RSI boundary order: down==0 =>100, up==0 =>0.
            // Unseeded RMA values remain na; no artificial RSI=50 at startup.
            rsi = double.IsNaN(averageGain) || double.IsNaN(averageLoss) ? double.NaN
                : averageLoss == 0 ? 100
                : averageGain == 0 ? 0
                : 100 - 100 / (1 + averageGain / averageLoss);
        }

        var drsi = double.NaN;
        var nrmse = double.NaN;
        if (_fit is not null && bar >= Settings.Window - 1)
        {
            var samples = new double[Settings.Window];
            for (var j = 0; j < samples.Length; j++)
            {
                var index = bar - samples.Length + 1 + j;
                samples[j] = index == bar ? rsi : _bars[index].Result.Rsi;
            }
            (drsi, nrmse) = _fit.Evaluate(samples);
        }

        // Pine EMA seeds at the first non-na source and ignores na samples.
        var previousSignal = previous?.Result.SignalLine ?? double.NaN;
        var alphaEma = 2.0 / (Settings.SignalLength + 1.0);
        var signal = double.IsNaN(drsi) ? previousSignal
            : double.IsNaN(previousSignal) ? drsi
            : alphaEma * drsi + (1 - alphaEma) * previousSignal;

        var previousDrsi = previous?.Result.Drsi ?? double.NaN;
        var beforePrevious = bar < 2 ? double.NaN : _bars[bar - 2].Result.Drsi;
        var signals = EvaluateSignals(Settings, drsi, previousDrsi, beforePrevious,
            signal, previousSignal, nrmse);
        var result = new DeltaRsiResult(rsi, drsi, signal, nrmse, signals);
        _bars.Add(new(close, gainSum, lossSum, averageGain, averageLoss, result));
        return result;
    }

    public static SignalSet EvaluateSignals(DeltaRsiSettings settings,
        double drsi, double previous, double beforePrevious,
        double signal, double previousSignal, double nrmse)
    {
        var filter = !settings.UseRmse || nrmse < settings.RmseThresholdPercent / 100;
        var directionUp = drsi > previous && previous < beforePrevious && previous < 0;
        var directionDown = drsi < previous && previous > beforePrevious && previous > 0;
        var zeroUp = drsi > 0 && previous <= 0;
        var zeroDown = drsi < 0 && previous >= 0;
        var signalUp = drsi > signal && previous <= previousSignal;
        var signalDown = drsi < signal && previous >= previousSignal;
        bool Select(SignalCondition condition, bool up) => condition switch
        {
            SignalCondition.DirectionChange => up ? directionUp : directionDown,
            SignalCondition.ZeroCrossing => up ? zeroUp : zeroDown,
            _ => up ? signalUp : signalDown
        };
        return new(Select(settings.BuyCondition, true) && filter,
            Select(settings.SellCondition, false) && filter,
            Select(settings.ExitCondition, false) && filter,
            Select(settings.ExitCondition, true) && filter);
    }
}

/// <summary>
/// Literal column-major translation of matrix_get/set, modified Gram-Schmidt,
/// pinv, diff and norm_rmse. Constant matrices are cached without replacing the
/// Pine arithmetic with centered regression or a different derivative filter.
/// </summary>
public sealed class PolynomialDifferentiator
{
    private readonly int _window;
    private readonly int _degree;
    private readonly double[] _j;
    private readonly double[] _inverse;

    public PolynomialDifferentiator(int window, int degree)
    {
        if (degree < 1 || window <= degree)
            throw new ArgumentException("Require 1 <= degree < window.");
        _window = window;
        _degree = degree;
        _j = new double[checked(window * (degree + 1))];
        for (var i = 0; i < window; i++)
        for (var j = 0; j <= degree; j++)
            Set(_j, Math.Pow(i, j), i, j, window);
        _inverse = PseudoInverse(_j, window, degree + 1);
    }

    public (double Derivative, double NormalizedRmse) Evaluate(double[] samples)
    {
        if (samples.Length != _window)
            throw new ArgumentException("Unexpected sample count.", nameof(samples));
        var coefficients = Multiply(_inverse, samples, _degree + 1, _window, 1);
        var derivative = 0.0;
        for (var i = 1; i <= _degree; i++)
            derivative += i * coefficients[i] * Math.Pow(_window - 1, i - 1);
        var estimate = Multiply(_j, coefficients, _window, _degree + 1, 1);
        var mse = 0.0;
        var sum = 0.0;
        for (var i = 0; i < _window; i++)
        {
            mse += Math.Pow(samples[i] - estimate[i], 2) / _window;
            sum += samples[i];
        }
        return (derivative, Math.Sqrt(mse) / (sum / _window));
    }

    private static double Get(double[] a, int i, int j, int rows) => a[i + rows * j];
    private static void Set(double[] a, double value, int i, int j, int rows) => a[i + rows * j] = value;

    private static double[] Transpose(double[] a, int rows, int columns)
    {
        var result = new double[a.Length];
        for (var i = 0; i < rows; i++)
        for (var j = 0; j < columns; j++)
            Set(result, Get(a, i, j, rows), j, i, columns);
        return result;
    }

    private static double[] Multiply(double[] a, double[] b, int rows, int columns, int bColumns)
    {
        var result = new double[rows * bColumns];
        for (var i = 0; i < rows; i++)
        for (var j = 0; j < bColumns; j++)
        {
            var element = 0.0;
            for (var k = 0; k < columns; k++)
                element += Get(a, i, k, rows) * Get(b, k, j, columns);
            Set(result, element, i, j, rows);
        }
        return result;
    }

    private static double Norm(double[] a)
    {
        var norm = 0.0;
        for (var i = 0; i < a.Length; i++)
            norm += Math.Pow(a[i], 2);
        return Math.Sqrt(norm);
    }

    private static (double[] Q, double[] R) Qr(double[] a, int rows, int columns)
    {
        var q = new double[rows * columns];
        var r = new double[columns * columns];
        var work = new double[rows];
        for (var k = 0; k < columns; k++)
        {
            for (var i = 0; i < rows; i++)
                work[i] = Get(a, i, k, rows);
            for (var j = 0; j < k; j++)
            {
                var projection = 0.0;
                for (var i = 0; i < rows; i++)
                    projection += Get(q, i, j, rows) * work[i];
                Set(r, projection, j, k, columns);
                for (var i = 0; i < rows; i++)
                    work[i] -= projection * Get(q, i, j, rows);
            }
            var diagonal = Norm(work);
            Set(r, diagonal, k, k, columns);
            for (var i = 0; i < rows; i++)
                Set(q, work[i] / diagonal, i, k, rows);
        }
        return (q, r);
    }

    private static double[] PseudoInverse(double[] a, int rows, int columns)
    {
        var (q, r) = Qr(a, rows, columns);
        var qt = Transpose(q, rows, columns);
        var rInverse = new double[columns * columns];
        Set(rInverse, 1 / Get(r, 0, 0, columns), 0, 0, columns);
        for (var j = 1; j < columns; j++)
        {
            for (var i = 0; i < j; i++)
            {
                var value = 0.0;
                for (var k = i; k < j; k++)
                    value += Get(rInverse, i, k, columns) * Get(r, k, j, columns);
                Set(rInverse, value, i, j, columns);
            }
            for (var k = 0; k < j; k++)
                Set(rInverse, -Get(rInverse, k, j, columns) / Get(r, j, j, columns), k, j, columns);
            Set(rInverse, 1 / Get(r, j, j, columns), j, j, columns);
        }
        return Multiply(rInverse, qt, columns, columns, rows);
    }
}
