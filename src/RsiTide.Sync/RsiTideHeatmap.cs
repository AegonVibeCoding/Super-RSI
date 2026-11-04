// MPL-2.0. See LICENSE.
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using ATAS.Indicators.Heatmap;
using OFT.Rendering.Heatmap;
using System.Windows.Media;

namespace RsiTide.Sync.Heatmap;

public enum HeatmapSignalShape { Label, Arrow, Triangle, Circle, Square, Diamond, Cross }
public sealed class RsiTideHeatmapSettings
{
    internal RsiTideHeatmapSettings Snapshot() => (RsiTideHeatmapSettings)MemberwiseClone();
    [Display(Name = "工作模式", GroupName = "同步", Order = 0)]
    [ReadOnly(true)] public string WorkMode => "跟随显示（按行情品种自动连接）";
    [Display(Name = "接收器版本", GroupName = "同步", Order = 1)]
    [ReadOnly(true)] public string ReceiverVersion => "1.5.3";
    [Display(Name = "行情品种", GroupName = "同步", Order = 2)]
    [ReadOnly(true)] public string TargetInstrument { get; internal set; } = "等待热图初始化";
    [Display(Name = "同步状态", GroupName = "同步", Order = 3)]
    [ReadOnly(true)] public string ConnectionStatus { get; internal set; } = "等待主图";
    [Browsable(false)] public int Version { get; set; } = 3;
    [Browsable(false)] public bool AutomaticSync { get; set; } = true;
    [Browsable(false)]
    [Range(1, 9999)] public int SyncNumber { get; set; } = 1;
    [Display(Name = "显示最近K线数（0=全部）", GroupName = "显示", Order = 0)]
    [Description("按计算主图的 K 线计数，只能进一步缩小主图允许的范围；0 表示不额外限制，仍受主图上限约束。")]
    [Range(0, int.MaxValue)] public int DisplayBars { get; set; } = 100;
    [Display(Name = "显示买入", GroupName = "显示", Order = 1)] public bool ShowBuy { get; set; } = true;
    [Display(Name = "显示卖出", GroupName = "显示", Order = 2)] public bool ShowSell { get; set; } = true;
    [Display(Name = "显示退出", GroupName = "显示", Order = 3)] public bool ShowExit { get; set; } = true;
    [Display(Name = "大小（像素）", GroupName = "买入信号", Order = 0)] [Range(2, 100)] public int BuySize { get; set; } = 20;
    [Display(Name = "颜色", GroupName = "买入信号", Order = 1)] public Color BuyColor { get; set; } = Color.FromRgb(0x2E, 0x7C, 0x13);
    [Display(Name = "形状", GroupName = "买入信号", Order = 2)] public HeatmapSignalShape BuyShape { get; set; } = HeatmapSignalShape.Label;
    [Display(Name = "大小（像素）", GroupName = "卖出信号", Order = 0)] [Range(2, 100)] public int SellSize { get; set; } = 20;
    [Display(Name = "颜色", GroupName = "卖出信号", Order = 1)] public Color SellColor { get; set; } = Color.FromRgb(0xBF, 0x21, 0x7C);
    [Display(Name = "形状", GroupName = "卖出信号", Order = 2)] public HeatmapSignalShape SellShape { get; set; } = HeatmapSignalShape.Label;
    [Display(Name = "大小（像素）", GroupName = "退出多头", Order = 0)] [Range(2, 100)] public int ExitLongSize { get; set; } = 10;
    [Display(Name = "颜色", GroupName = "退出多头", Order = 1)] public Color ExitLongColor { get; set; } = Color.FromRgb(0x2E, 0x7C, 0x13);
    [Display(Name = "形状", GroupName = "退出多头", Order = 2)] public HeatmapSignalShape ExitLongShape { get; set; } = HeatmapSignalShape.Cross;
    [Display(Name = "大小（像素）", GroupName = "退出空头", Order = 0)] [Range(2, 100)] public int ExitShortSize { get; set; } = 10;
    [Display(Name = "颜色", GroupName = "退出空头", Order = 1)] public Color ExitShortColor { get; set; } = Color.FromRgb(0xBF, 0x21, 0x7C);
    [Display(Name = "形状", GroupName = "退出空头", Order = 2)] public HeatmapSignalShape ExitShortShape { get; set; } = HeatmapSignalShape.Cross;
}

[HeatmapIndicator("rsitide.auto-overlay", DisplayName = "RSI Tide Sync Auto（热图自动同步）")]
public sealed class RsiTideAutoOverlay : HeatmapIndicator<RsiTideHeatmapSettings>, IHeatmapTimerConsumer, IHeatmapDisposableIndicator
{
    private static readonly HeatmapIndicatorDescriptor Definition;
    private static readonly HeatmapIndicatorVisualHandle Visual;
    private static readonly HeatmapIndicatorSeriesHandle<decimal> Anchor;
    private readonly SignalReader _reader = new();
    private readonly NativeHeatmapOverlay _overlay;
    private bool _refresh = true;
    private bool _disposed;
    public string SyncStatus { get; private set; } = "等待主图";

    static RsiTideAutoOverlay()
    {
        var builder = Describe<RsiTideAutoOverlay>();
        // A price overlay has no sub-panels. The transparent anchor provides
        // native state/health bookkeeping; visible symbols use drawing objects.
        Visual = builder.PriceLine("signals", "RSI Tide Sync Auto（热图自动同步）",
            new HeatmapIndicatorVisualStyle(Color: "#00000000", ShowPrice: false));
        Anchor = Visual.Series("anchor", HeatmapIndicatorSeriesRole.Price, HeatmapIndicatorValueKind.Price);
        Definition = builder.Done();
    }
    public RsiTideAutoOverlay() : this(new NativeHeatmapOverlay()) { }
    internal RsiTideAutoOverlay(NativeHeatmapOverlay overlay) => _overlay = overlay;
    public override HeatmapIndicatorDescriptor Descriptor => Definition;
    public override ValueTask ConfigureAsync(RsiTideHeatmapSettings settings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _refresh = true;
        return ValueTask.CompletedTask;
    }
    protected override ValueTask OnStateResetCoreAsync(IHeatmapIndicatorContext context, IHeatmapIndicatorRuntime runtime, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _refresh = true;
        return ValueTask.CompletedTask;
    }
    public async ValueTask ProcessTimerAsync(HeatmapIndicatorTimerTick tick, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_disposed) return;
        var changed = Settings.AutomaticSync ? _reader.RefreshAutomatic(_overlay.Symbol) : _reader.Refresh(Settings.SyncNumber);
        if (!changed && !_refresh && _overlay.IsBound && !_overlay.HasPendingResult) return;
        if (Context is null) { SyncStatus = "等待热图初始化"; return; }
        var result = await _overlay.UpdateAsync(Context, _reader.Snapshot, Settings, _refresh, ct);
        SyncStatus = result.Status;
        Settings.ConnectionStatus = result.Status;
        Settings.TargetInstrument = result.Symbol;
        _refresh = !result.Bound;
        if (!result.Changed) return;
        // Clear must commit before an earlier timestamp can be appended on this SDK.
        using (var clear = State.BeginUpdate()) clear.Series(Anchor).Clear();
        using var lease = State.BeginUpdate();
        lease.Visual(Visual).Style = new HeatmapIndicatorVisualStyle(Color: "#00000000", Label: SyncStatus, ShowPrice: false);
        if (result.LastMark is SyncMark mark)
            lease.Series(Anchor).Append(SignalMapping.ToUnixNanos(mark.TimeTicks), mark.Price);
    }
    public async ValueTask DisposeAsync(CancellationToken ct)
    {
        _disposed = true;
        await _overlay.DisposeAsync();
    }
}
