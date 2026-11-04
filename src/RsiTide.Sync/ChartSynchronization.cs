// MPL-2.0. See LICENSE.
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using DeltaRsi.Core;
using OFT.Rendering.Context;

namespace RsiTide.Sync;

public enum SyncMode
{
    [Display(Name = "跟随显示")]
    Follower,
    [Display(Name = "计算并同步")]
    Publisher
}

public sealed partial class RsiTideSyncIndicator
{
    private readonly object _syncGate = new();
    private readonly SortedDictionary<int, SyncMark[]> _marks = new();
    private readonly List<long> _targetTimes = new();
    private readonly SignalReader _reader = new();
    private System.Threading.Timer? _syncTimer;
    private SyncMode _mode;
    private int _syncNumber = 1;
    private int _automaticChannel;
    private bool _automaticSync = true;
    private int PublisherChannel => _automaticSync ? _automaticChannel : _syncNumber;
    private bool _ownsChannel, _dirty, _syncDisposed;
    private string _instrument = "", _exchange = "", _syncStatus = "等待主图";
    private long _lastTargetEnd;

    [Display(Name = "工作模式", GroupName = "0. 同步", Order = 0)]
    public SyncMode Mode
    {
        get => _mode;
        set
        {
            if (!Enum.IsDefined(value) || _mode == value) return;
            lock (_syncGate)
            {
                SignalChannel.Release(PublisherChannel, this);
                _mode = value;
                ResetSync();
            }
            RecalculateValues();
        }
    }

    // Preserve legacy serialized settings and explicit API-based grouping.
    // New and existing UI instances default to automatic discovery.
    [Browsable(false)]
    public bool AutomaticSync
    {
        get => _automaticSync;
        set
        {
            if (_automaticSync == value) return;
            lock (_syncGate)
            {
                SignalChannel.Release(PublisherChannel, this);
                _automaticSync = value;
                ResetSync();
            }
            RecalculateValues();
        }
    }

    [Browsable(false)]
    [Range(1, 9999)]
    public int SyncNumber
    {
        get => _syncNumber;
        set
        {
            if (value is < 1 or > 9999 || value == _syncNumber) return;
            lock (_syncGate)
            {
                if (!_automaticSync) SignalChannel.Release(PublisherChannel, this);
                _syncNumber = value;
                if (!_automaticSync) ResetSync();
            }
            if (!_automaticSync) RecalculateValues();
        }
    }

    [Display(Name = "同步状态", GroupName = "0. 同步", Order = 2)]
    public string SyncStatus => _syncStatus;

    [Display(Name = "使用说明", GroupName = "0. 同步", Order = 3)]
    public string SyncHelp => "按图表行情品种自动连接计算主图，无需同步编号；不同品种独立同步，每个品种只需一个计算主图。跟随模式不计算 RSI，显示范围受主图限制。";

    private bool RefreshSource() => _automaticSync ? _reader.RefreshAutomatic(_instrument, _exchange) : _reader.Refresh(_syncNumber);

    private bool ClaimPublisher()
    {
        if (!_automaticSync) return SignalChannel.Claim(_syncNumber, this);
        _automaticChannel = SignalChannel.ClaimAutomatic(this);
        return true;
    }

    private void StartSyncTimer()
    {
        var weak = new WeakReference<RsiTideSyncIndicator>(this);
        _syncTimer = new System.Threading.Timer(_ =>
        {
            if (weak.TryGetTarget(out var indicator)) indicator.SyncTick();
        }, null, 100, 100);
    }

    private void SyncTick()
    {
        lock (_syncGate)
        {
            if (_syncDisposed) return;
            if (_mode == SyncMode.Publisher)
            {
                if (!FlushSignals()) return;
            }
            else if (!RefreshSource()) return;
        }
        // ATAS queues repaint; no candle/series access on this worker thread.
        if (!IsDisposed) RedrawChart();
    }

    private void ResetSync()
    {
        _marks.Clear();
        _targetTimes.Clear();
        _lastTargetEnd = 0;
        _dirty = true;
        _ownsChannel = false;
        if (_mode == SyncMode.Publisher)
        {
            _ownsChannel = ClaimPublisher();
            _syncStatus = _ownsChannel ? "主图重算中" : "编号已被其他主图占用，请更换编号";
            if (_ownsChannel)
                SignalChannel.Publish(PublisherChannel, this, new(_instrument, _exchange, [], "主图重算中"));
        }
        else _syncStatus = "等待主图";
    }

    private void CaptureTargetTime(int bar)
    {
        var candle = GetCandle(bar);
        if (bar < _targetTimes.Count) _targetTimes.RemoveRange(bar, _targetTimes.Count - bar);
        while (_targetTimes.Count < bar) _targetTimes.Add(GetCandle(_targetTimes.Count).Time.Ticks);
        _targetTimes.Add(candle.Time.Ticks);
        _lastTargetEnd = Math.Max(candle.Time.Ticks, candle.LastTime.Ticks);
        _instrument = InstrumentInfo?.Instrument ?? "";
        _exchange = InstrumentInfo?.Exchange ?? "";
    }

    private void CaptureSignals(int bar, SignalSet signals, int previousBar)
    {
        // Publish a new bar count even when no signal appears, so receivers can
        // age markers out of the display window on a quiet bar.
        if (bar != previousBar) _dirty = true;
        if (bar < previousBar)
            foreach (var key in _marks.Keys.Where(k => k > bar).ToArray())
            {
                _marks.Remove(key);
                _dirty = true;
            }
        var candle = GetCandle(bar);
        var list = new List<SyncMark>(4);
        if (signals.Long) list.Add(new(bar, candle.Time.Ticks, candle.Low, 0));
        if (signals.Short) list.Add(new(bar, candle.Time.Ticks, candle.High, 1));
        if (signals.ExitLong) list.Add(new(bar, candle.Time.Ticks, candle.High, 2));
        if (signals.ExitShort) list.Add(new(bar, candle.Time.Ticks, candle.Low, 3));
        if (list.Count == 0)
        {
            if (_marks.Remove(bar)) _dirty = true;
        }
        else if (!_marks.TryGetValue(bar, out var previous) || !previous.SequenceEqual(list))
        {
            _marks[bar] = list.ToArray();
            _dirty = true;
        }
    }

    private bool FlushSignals()
    {
        if (_mode != SyncMode.Publisher || _syncDisposed || _recalculating || _instrument.Length == 0) return false;
        if (!_ownsChannel)
        {
            _ownsChannel = ClaimPublisher();
            if (!_ownsChannel) return false;
            _dirty = true;
        }
        if (!_dirty) return false;
        // Keep calculation history locally, but only share the source's allowed
        // display range. Even an older receiver cannot resurrect excluded marks.
        var firstBar = _displayBars > 0 ? Math.Max(0, _engine.Count - _displayBars) : 0;
        SignalChannel.Publish(PublisherChannel, this,
            new(_instrument, _exchange, _marks.Where(x => x.Key >= firstBar).SelectMany(x => x.Value).ToArray(),
                _settings.ValidationError, _engine.Count, _displayBars));
        _dirty = false;
        _syncStatus = _automaticSync ? $"正在发布 · 自动同步 · {_instrument}" : $"正在发布 · {_syncNumber} · {_instrument}";
        return true;
    }

    private void RenderFollower(RenderContext context)
    {
        RefreshSource();
        var snapshot = _reader.Snapshot;
        _syncStatus = snapshot is null ? "等待主图 / 主图已断开" :
            snapshot.Error.Length != 0 ? snapshot.Error : $"跟随中 · {(_automaticSync ? "自动同步" : _syncNumber.ToString())} · 主图 {snapshot.Instrument}";
        context.DrawString("RSI Tide Sync: " + _syncStatus, _statusFont,
            System.Drawing.Color.Gray, ChartArea.Left + 10, ChartArea.Top + 10);
        // Automatic matching uses the candle instrument, not TradingManager's
        // cross-trading security. Keep exact source time and price anchors.
        if (snapshot is null || snapshot.Error.Length != 0) return;
        var chart = ChartInfo!.PriceChartContainer;
        var overlaps = new Dictionary<(int X, int Y, bool Up), int>();
        var firstMark = SignalMapping.FirstDisplayedMark(snapshot, _displayBars);
        foreach (var mark in snapshot.Marks.AsSpan(firstMark))
        {
            if ((mark.Kind == 0 && !ShowBuy) || (mark.Kind == 1 && !ShowSell) ||
                (mark.Kind == 2 && (!ShowExit || !ShowBuy)) || (mark.Kind == 3 && (!ShowExit || !ShowSell))) continue;
            var bar = SignalMapping.FindBar(mark.TimeTicks, _targetTimes, _lastTargetEnd);
            if (bar < Math.Max(0, FirstVisibleBarNumber) || bar > LastVisibleBarNumber) continue;
            var x = chart.GetXByBar(bar, false);
            var end = bar + 1 < _targetTimes.Count ? _targetTimes[bar + 1] : _lastTargetEnd;
            if (end > _targetTimes[bar])
            {
                var width = bar + 1 < _targetTimes.Count ? chart.GetXByBar(bar + 1, false) - x : (int)chart.BarsWidth;
                x += (int)(width * (double)(mark.TimeTicks - _targetTimes[bar]) / (end - _targetTimes[bar]));
            }
            var y = chart.GetYByPrice(mark.Price, false);
            var up = mark.Kind is 0 or 3;
            var style = mark.Kind switch { 0 => _buyStyle, 1 => _sellStyle, 2 => _exitLongStyle, _ => _exitShortStyle };
            var key = (x, y, up);
            overlaps.TryGetValue(key, out var offset);
            overlaps[key] = offset + style.Size + 2;
            DrawMarker(context, x, y + (up ? offset : -offset), up, style);
        }
    }

    protected override void OnDispose()
    {
        lock (_syncGate)
        {
            _syncDisposed = true;
            _syncTimer?.Dispose();
            SignalChannel.Release(PublisherChannel, this);
        }
        base.OnDispose();
    }
}
