// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// Original Delta-RSI Oscillator Strategy: © tbiktag.

using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using ATAS.Indicators;
using DeltaRsi.Core;
using OFT.Rendering.Context;
using OFT.Rendering.Tools;
using MediaColor = System.Windows.Media.Color;

namespace RsiTide.Sync;

public enum TradeCondition
{
    [Display(Name = "Zero-Crossing")]
    ZeroCrossing,
    [Display(Name = "Signal Line Crossing")]
    SignalLineCrossing,
    [Display(Name = "Direction Change")]
    DirectionChange
}

public enum AlertFrequency
{
    [Display(Name = "每根 K 线一次（盘中）")]
    OncePerBar,
    [Display(Name = "每根 K 线收盘一次")]
    OncePerBarClose
}

public enum SignalShape
{
    [Display(Name = "标签")]
    Label,
    [Display(Name = "箭头")]
    Arrow,
    [Display(Name = "三角")]
    Triangle,
    [Display(Name = "圆点")]
    Circle,
    [Display(Name = "方块")]
    Square,
    [Display(Name = "菱形")]
    Diamond,
    [Display(Name = "叉号")]
    Cross
}

[DisplayName("RSI Tide Sync")]
[Category("Custom")]
[Description("tbiktag 的 Pine v4 D-RSI 移植：RSI 多项式拟合末端导数；在主图显示买卖与退出信号。")]
public sealed partial class RsiTideSyncIndicator : Indicator
{
    private const string ModelGroup = "1. Model Parameters";
    private const string ShowGroup = "2. Show Signals";
    private const string ConditionsGroup = "3. Entry and Exit Conditions";
    private const string ErrorGroup = "4. RSI Fitting Error Filter";
    private const string AlertsGroup = "5. Alerts";
    private const string BuyStyleGroup = "6. 买入信号外观";
    private const string SellStyleGroup = "7. 卖出信号外观";
    private const string ExitLongStyleGroup = "8. 退出多头信号外观";
    private const string ExitShortStyleGroup = "9. 退出空头信号外观";
    private static readonly Color DefaultBuyColor = Color.FromArgb(0x2E, 0x7C, 0x13);
    private static readonly Color DefaultSellColor = Color.FromArgb(0xBF, 0x21, 0x7C);
    private readonly MarkerStyle _buyStyle = new(20, DefaultBuyColor, SignalShape.Label);
    private readonly MarkerStyle _sellStyle = new(20, DefaultSellColor, SignalShape.Label);
    private readonly MarkerStyle _exitLongStyle = new(10, DefaultBuyColor, SignalShape.Cross);
    private readonly MarkerStyle _exitShortStyle = new(10, DefaultSellColor, SignalShape.Cross);
    private readonly RenderFont _statusFont = new("Arial", 11);
    private readonly ValueDataSeries _buy = HiddenSeries("Buy", "Buy");
    private readonly ValueDataSeries _sell = HiddenSeries("Sell", "Sell");
    private readonly ValueDataSeries _exitLong = HiddenSeries("ExitLong", "Exit Long");
    private readonly ValueDataSeries _exitShort = HiddenSeries("ExitShort", "Exit Short");
    private readonly ValueDataSeries _rsi = HiddenSeries("Rsi", "RSI");
    private readonly ValueDataSeries _drsi = HiddenSeries("Drsi", "D-RSI");
    private readonly ValueDataSeries _signal = HiddenSeries("Signal", "Signal Line");
    private readonly ValueDataSeries _nrmse = HiddenSeries("Nrmse", "Normalized RMSE");
    private readonly int[] _lastAlertBar = [-1, -1, -1, -1];
    private static DeltaRsiSettings InitialSettings() => new()
    {
        Degree = 2, RsiLength = 14, Window = 10, SignalLength = 5,
        BuyCondition = SignalCondition.SignalLineCrossing,
        SellCondition = SignalCondition.SignalLineCrossing,
        ExitCondition = SignalCondition.DirectionChange
    };
    private DeltaRsiSettings _settings = InitialSettings();
    private DeltaRsiEngine _engine = new(InitialSettings());
    private bool _showBuy = true;
    private bool _showSell = true;
    private bool _showExit = true;
    private int _displayBars = 100;
    private bool _recalculating = true;
    private int _lastProcessedBar = -1;

    [Display(Name = "Polynomial Order", GroupName = ModelGroup, Order = 10)]
    [Range(1, int.MaxValue)]
    public int PolynomialOrder
    {
        get => _settings.Degree;
        set { if (value >= 1) UpdateSettings(_settings with { Degree = value }); }
    }

    [Display(Name = "RSI Length", GroupName = ModelGroup, Order = 20)]
    [Range(1, int.MaxValue)]
    public int RsiLength
    {
        get => _settings.RsiLength;
        set { if (value >= 1) UpdateSettings(_settings with { RsiLength = value }); }
    }

    [Display(Name = "Length (> Order)", GroupName = ModelGroup, Order = 30)]
    [Range(2, int.MaxValue)]
    public int Length
    {
        get => _settings.Window;
        set { if (value >= 2) UpdateSettings(_settings with { Window = value }); }
    }

    [Display(Name = "Signal Length", GroupName = ModelGroup, Order = 40)]
    [Range(1, int.MaxValue)]
    public int SignalLength
    {
        get => _settings.SignalLength;
        set { if (value >= 1) UpdateSettings(_settings with { SignalLength = value }); }
    }

    [Display(Name = "Buy", GroupName = ShowGroup, Order = 10)]
    public bool ShowBuy
    {
        get => _showBuy;
        set { _showBuy = value; RecalculateValues(); }
    }

    [Display(Name = "Sell", GroupName = ShowGroup, Order = 20)]
    public bool ShowSell
    {
        get => _showSell;
        set { _showSell = value; RecalculateValues(); }
    }

    [Display(Name = "Exit", GroupName = ShowGroup, Order = 30)]
    public bool ShowExit
    {
        get => _showExit;
        set { _showExit = value; RecalculateValues(); }
    }

    [Display(Name = "显示最近K线数（0=全部）", GroupName = ShowGroup, Order = 40)]
    [Description("按计算主图的 K 线计数，不截断 RSI 计算。主图限制所有接收图的最大范围；跟随图只能进一步缩小，0 表示不额外限制。")]
    [Range(0, int.MaxValue)]
    public int DisplayBars
    {
        get => _displayBars;
        set
        {
            if (value < 0 || value == _displayBars) return;
            lock (_syncGate)
            {
                _displayBars = value;
                if (_mode == SyncMode.Publisher)
                {
                    _dirty = true;
                    FlushSignals();
                }
            }
            RedrawChart();
        }
    }

    [Display(Name = "Buy", GroupName = ConditionsGroup, Order = 10)]
    public TradeCondition BuyCondition
    {
        get => (TradeCondition)_settings.BuyCondition;
        set => UpdateSettings(_settings with { BuyCondition = (SignalCondition)value });
    }

    [Display(Name = "Sell", GroupName = ConditionsGroup, Order = 20)]
    public TradeCondition SellCondition
    {
        get => (TradeCondition)_settings.SellCondition;
        set => UpdateSettings(_settings with { SellCondition = (SignalCondition)value });
    }

    [Display(Name = "Exit", GroupName = ConditionsGroup, Order = 30)]
    public TradeCondition ExitCondition
    {
        get => (TradeCondition)_settings.ExitCondition;
        set => UpdateSettings(_settings with { ExitCondition = (SignalCondition)value });
    }

    [Display(Name = "启用拟合误差过滤", GroupName = ErrorGroup, Order = 10)]
    public bool UseRmseFilter
    {
        get => _settings.UseRmse;
        set => UpdateSettings(_settings with { UseRmse = value });
    }

    [Display(Name = "RSI fitting Error Threshold, %", GroupName = ErrorGroup, Order = 20)]
    [Range(0, double.MaxValue)]
    public double RmseThresholdPercent
    {
        get => _settings.RmseThresholdPercent;
        set { if (double.IsFinite(value) && value >= 0) UpdateSettings(_settings with { RmseThresholdPercent = value }); }
    }

    [Display(Name = "Long Signal", GroupName = AlertsGroup, Order = 10)]
    public bool AlertLong { get; set; }

    [Display(Name = "Short Signal", GroupName = AlertsGroup, Order = 20)]
    public bool AlertShort { get; set; }

    [Display(Name = "Exit Long Signal", GroupName = AlertsGroup, Order = 30)]
    public bool AlertExitLong { get; set; }

    [Display(Name = "Exit Short Signal", GroupName = AlertsGroup, Order = 40)]
    public bool AlertExitShort { get; set; }

    [Display(Name = "警报频率", GroupName = AlertsGroup, Order = 50)]
    public AlertFrequency Frequency { get; set; }

    [Display(Name = "警报声音", GroupName = AlertsGroup, Order = 60)]
    public string AlertFile { get; set; } = "alert1";

    [Display(Name = "大小（像素）", GroupName = BuyStyleGroup, Order = 10)]
    [Range(2, 100)]
    public int BuySignalSize
    {
        get => _buyStyle.Size;
        set => SetSize(_buyStyle, value);
    }

    [Display(Name = "颜色", GroupName = BuyStyleGroup, Order = 20)]
    public MediaColor BuySignalColor
    {
        get => ToMediaColor(_buyStyle.Color);
        set => SetColor(_buyStyle, value);
    }

    [Display(Name = "形状", GroupName = BuyStyleGroup, Order = 30)]
    public SignalShape BuySignalShape
    {
        get => _buyStyle.Shape;
        set => SetShape(_buyStyle, value);
    }

    [Display(Name = "大小（像素）", GroupName = SellStyleGroup, Order = 10)]
    [Range(2, 100)]
    public int SellSignalSize
    {
        get => _sellStyle.Size;
        set => SetSize(_sellStyle, value);
    }

    [Display(Name = "颜色", GroupName = SellStyleGroup, Order = 20)]
    public MediaColor SellSignalColor
    {
        get => ToMediaColor(_sellStyle.Color);
        set => SetColor(_sellStyle, value);
    }

    [Display(Name = "形状", GroupName = SellStyleGroup, Order = 30)]
    public SignalShape SellSignalShape
    {
        get => _sellStyle.Shape;
        set => SetShape(_sellStyle, value);
    }

    [Display(Name = "大小（像素）", GroupName = ExitLongStyleGroup, Order = 10)]
    [Range(2, 100)]
    public int ExitLongSignalSize
    {
        get => _exitLongStyle.Size;
        set => SetSize(_exitLongStyle, value);
    }

    [Display(Name = "颜色", GroupName = ExitLongStyleGroup, Order = 20)]
    public MediaColor ExitLongSignalColor
    {
        get => ToMediaColor(_exitLongStyle.Color);
        set => SetColor(_exitLongStyle, value);
    }

    [Display(Name = "形状", GroupName = ExitLongStyleGroup, Order = 30)]
    public SignalShape ExitLongSignalShape
    {
        get => _exitLongStyle.Shape;
        set => SetShape(_exitLongStyle, value);
    }

    [Display(Name = "大小（像素）", GroupName = ExitShortStyleGroup, Order = 10)]
    [Range(2, 100)]
    public int ExitShortSignalSize
    {
        get => _exitShortStyle.Size;
        set => SetSize(_exitShortStyle, value);
    }

    [Display(Name = "颜色", GroupName = ExitShortStyleGroup, Order = 20)]
    public MediaColor ExitShortSignalColor
    {
        get => ToMediaColor(_exitShortStyle.Color);
        set => SetColor(_exitShortStyle, value);
    }

    [Display(Name = "形状", GroupName = ExitShortStyleGroup, Order = 30)]
    public SignalShape ExitShortSignalShape
    {
        get => _exitShortStyle.Shape;
        set => SetShape(_exitShortStyle, value);
    }

    [Display(Name = "参数状态", GroupName = ModelGroup, Order = 50)]
    public string ConfigurationStatus => _settings.ValidationError.Length == 0 ? "OK" : _settings.ValidationError;

    public RsiTideSyncIndicator() : base(true)
    {
        DenyToChangePanel = true;
        Panel = IndicatorDataProvider.CandlesPanel;
        EnableCustomDrawing = true;
        DrawAbovePrice = true;
        DataSeries[0] = _buy;
        DataSeries.Add(_sell);
        DataSeries.Add(_exitLong);
        DataSeries.Add(_exitShort);
        DataSeries.Add(_rsi);
        DataSeries.Add(_drsi);
        DataSeries.Add(_signal);
        DataSeries.Add(_nrmse);
        SubscribeToDrawingEvents(DrawingLayouts.Final);
        StartSyncTimer();
    }

    protected override void OnRecalculate()
    {
        lock (_syncGate)
        {
            _recalculating = true;
            Reset();
            ResetSync();
        }
    }

    protected override void OnFinishRecalculate()
    {
        lock (_syncGate)
        {
            _recalculating = false;
            _lastProcessedBar = _engine.Count - 1;
            FlushSignals();
        }
    }

    protected override void OnCalculate(int bar, decimal value)
    {
        lock (_syncGate)
        {
            if (bar == 0)
            {
                Reset();
                ResetSync();
            }

            CaptureTargetTime(bar);
            if (Mode == SyncMode.Follower) return;

            var previousProcessedBar = _lastProcessedBar;
            var candle = GetCandle(bar);
            var result = _engine.Calculate(bar, (double)candle.Close);
            _rsi[bar] = SeriesValue(result.Rsi);
            _drsi[bar] = SeriesValue(result.Drsi);
            _signal[bar] = SeriesValue(result.SignalLine);
            _nrmse[bar] = SeriesValue(result.NormalizedRmse);
            var signals = result.Signals;
            CaptureSignals(bar, signals, previousProcessedBar);
            _buy[bar] = signals.Long && ShowBuy ? candle.Low : 0;
            _sell[bar] = signals.Short && ShowSell ? candle.High : 0;
            _exitLong[bar] = signals.ExitLong && ShowExit && ShowBuy ? candle.High : 0;
            _exitShort[bar] = signals.ExitShort && ShowExit && ShowSell ? candle.Low : 0;
            _lastProcessedBar = bar;

            // No alerts during history replay/recalculation. Display toggles do not
            // suppress raw alerts: this is intentional parity with alertcondition().
            if (_recalculating || bar != CurrentBar - 1 || !_ownsChannel)
                return;

            if (Frequency == AlertFrequency.OncePerBar)
                SendAlerts(bar, signals);
            else if (bar > previousProcessedBar && bar > 0)
                SendAlerts(bar - 1, _engine[bar - 1].Signals);
        }
    }

    protected override void OnRender(RenderContext context, DrawingLayouts layout)
    {
        if (ChartInfo is null || !Visible)
            return;
        lock (_syncGate)
        {
            if (Mode == SyncMode.Follower)
            {
                RenderFollower(context);
                return;
            }
            if (!_ownsChannel)
            {
                context.DrawString("RSI Tide Sync: " + _syncStatus, _statusFont, DefaultSellColor,
                    ChartArea.Left + 10, ChartArea.Top + 10);
                return;
            }
            if (_settings.ValidationError.Length != 0)
            {
                context.DrawString("RSI Tide Sync: " + _settings.ValidationError, _statusFont, DefaultSellColor,
                    ChartArea.Left + 10, ChartArea.Top + 10);
                return;
            }

            var first = Math.Max(0, FirstVisibleBarNumber);
            if (_displayBars > 0) first = Math.Max(first, _engine.Count - _displayBars);
            var last = Math.Min(LastVisibleBarNumber, _engine.Count - 1);
            var chart = ChartInfo.PriceChartContainer;
            for (var bar = first; bar <= last; bar++)
            {
                var x = chart.GetXByBar(bar, false);
                if (_buy[bar] != 0)
                    DrawMarker(context, x, chart.GetYByPrice(_buy[bar], false), true, _buyStyle);
                if (_sell[bar] != 0)
                    DrawMarker(context, x, chart.GetYByPrice(_sell[bar], false), false, _sellStyle);
                if (_exitLong[bar] != 0)
                    DrawMarker(context, x, chart.GetYByPrice(_exitLong[bar], false), false, _exitLongStyle);
                if (_exitShort[bar] != 0)
                    DrawMarker(context, x, chart.GetYByPrice(_exitShort[bar], false), true, _exitShortStyle);
            }
        }
    }

    private static void DrawMarker(RenderContext context, int x, int priceY, bool up, MarkerStyle style)
    {
        var direction = up ? 1 : -1;
        var size = style.Size;
        var half = size / 2;
        var y = priceY + direction * (style.Shape == SignalShape.Cross ? Math.Max(8, half + 2) : 8);
        var tip = Math.Max(1, (int)Math.Round(size / 4.0));
        var tail = Math.Max(2, (int)Math.Round(size * 14.0 / 16));
        Point At(int dx, int dy) => new(x + dx, y + direction * dy);
        var bounds = new Rectangle(x - half, up ? y : y - size, size, size);
        switch (style.Shape)
        {
            case SignalShape.Label:
                // Default 16px geometry is identical to the original port.
                context.FillPolygon(style.Color,
                [At(0, 0), At(tip, tip), At(half, tip), At(half, tail),
                    At(-half, tail), At(-half, tip), At(-tip, tip)]);
                break;
            case SignalShape.Arrow:
                var neck = Math.Max(1, size / 5);
                context.FillPolygon(style.Color,
                [At(0, 0), At(half, half), At(neck, half), At(neck, size),
                    At(-neck, size), At(-neck, half), At(-half, half)]);
                break;
            case SignalShape.Triangle:
                context.FillPolygon(style.Color, [At(0, 0), At(half, size), At(-half, size)]);
                break;
            case SignalShape.Circle:
                context.FillEllipse(style.Color, bounds);
                break;
            case SignalShape.Square:
                context.FillRectangle(style.Color, bounds);
                break;
            case SignalShape.Diamond:
                context.FillPolygon(style.Color, [At(0, 0), At(half, half), At(0, size), At(-half, half)]);
                break;
            case SignalShape.Cross:
                context.DrawLine(style.Pen, x - half, y - half, x + half, y + half);
                context.DrawLine(style.Pen, x - half, y + half, x + half, y - half);
                break;
        }
    }

    private void SendAlerts(int bar, SignalSet signals)
    {
        Send(0, AlertLong && signals.Long, "RSI Tide Sync: Long Signal", _buyStyle.Color);
        Send(1, AlertShort && signals.Short, "RSI Tide Sync: Short Signal", _sellStyle.Color);
        Send(2, AlertExitLong && signals.ExitLong, "RSI Tide Sync: Exit Long", _exitLongStyle.Color);
        Send(3, AlertExitShort && signals.ExitShort, "RSI Tide Sync: Exit Short", _exitShortStyle.Color);
        void Send(int index, bool enabled, string message, Color color)
        {
            if (!enabled || _lastAlertBar[index] == bar || InstrumentInfo is null)
                return;
            AddAlert(AlertFile, InstrumentInfo.Instrument, message,
                ToMediaColor(color), System.Windows.Media.Colors.White);
            _lastAlertBar[index] = bar;
        }
    }

    private sealed class MarkerStyle(int size, Color color, SignalShape shape)
    {
        public int Size = size;
        public Color Color = color;
        public SignalShape Shape = shape;
        public RenderPen Pen = new(color, 2);
    }

    private void SetSize(MarkerStyle style, int value)
    {
        if (value is < 2 or > 100 || style.Size == value) return;
        style.Size = value;
        style.Pen = new(style.Color, Math.Max(1, (int)Math.Round(value / 3.0)));
        RedrawChart();
    }

    private void SetColor(MarkerStyle style, MediaColor value)
    {
        var color = Color.FromArgb(value.A, value.R, value.G, value.B);
        if (style.Color == color) return;
        style.Color = color;
        style.Pen = new(color, Math.Max(1, (int)Math.Round(style.Size / 3.0)));
        RedrawChart();
    }

    private void SetShape(MarkerStyle style, SignalShape value)
    {
        if (!Enum.IsDefined(value) || style.Shape == value) return;
        style.Shape = value;
        style.Pen = new(style.Color, Math.Max(1, (int)Math.Round(style.Size / 3.0)));
        RedrawChart();
    }

    private static MediaColor ToMediaColor(Color color) => MediaColor.FromArgb(color.A, color.R, color.G, color.B);

    private void UpdateSettings(DeltaRsiSettings settings)
    {
        if (_settings == settings)
            return;
        _settings = settings;
        _engine = new(settings);
        RecalculateValues();
    }

    private void Reset()
    {
        _engine.Clear();
        _lastProcessedBar = -1;
        Array.Fill(_lastAlertBar, -1);
        foreach (var series in DataSeries)
            series.Clear();
    }

    private static decimal SeriesValue(double value) =>
        double.IsFinite(value) && Math.Abs(value) <= (double)decimal.MaxValue ? (decimal)value : 0;

    private static ValueDataSeries HiddenSeries(string id, string name) => new(id, name)
    {
        VisualType = VisualMode.Hide,
        IsHidden = true,
        ShowZeroValue = false,
        ShowCurrentValue = false,
        ShowTooltip = false,
        ScaleIt = false,
        IgnoredByAlerts = true
    };
}
