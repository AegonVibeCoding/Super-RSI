// MPL-2.0. See LICENSE.
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using ATAS.Indicators.Heatmap;
using OFT.Platform.ViewModels.Heatmap;
using OFT.Rendering.Heatmap.Drawing;
using OFT.Rendering.Heatmap.Drawing.Objects;

namespace RsiTide.Sync.Heatmap;

internal sealed record HeatmapOverlayTarget(string InstrumentId, string Symbol, HeatmapDrawingObjectCollection Drawings);
internal sealed record HeatmapOverlayResult(string Status, bool Bound, bool Changed, SyncMark? LastMark, string Symbol = "");

/// <summary>Uses the Windows host's public native drawing collection; no panel, no RSI calculation.</summary>
internal sealed class NativeHeatmapOverlay
{
    private readonly Func<IHeatmapIndicatorContext, HeatmapOverlayTarget?> _resolve;
    private readonly object _queueGate = new();
    private sealed record PendingUpdate(IHeatmapIndicatorContext Context, SyncSnapshot? Snapshot,
        RsiTideHeatmapSettings Settings, bool Force);
    private PendingUpdate? _pending;
    private bool _queued;
    private HeatmapOverlayResult _lastResult = new("等待热图窗口", false, false, null);
    private int _publishedVersion;
    private int _consumedVersion;
    private WeakReference<HeatmapViewModel>? _model;
    private HeatmapOverlayTarget? _target;
    private SyncMark[] _shown = [];
    private HeatmapTextLabel[] _ownedObjects = [];
    private string _prefix = "";
    private volatile bool _disposed;
    public bool IsBound => Volatile.Read(ref _lastResult).Bound;
    public string Symbol => Volatile.Read(ref _lastResult).Symbol;
    public bool HasPendingResult => Volatile.Read(ref _publishedVersion) != _consumedVersion;
    public NativeHeatmapOverlay() => _resolve = Resolve;
    internal NativeHeatmapOverlay(Func<IHeatmapIndicatorContext, HeatmapOverlayTarget?> resolve) => _resolve = resolve;

    public ValueTask<HeatmapOverlayResult> UpdateAsync(IHeatmapIndicatorContext context, SyncSnapshot? snapshot,
        RsiTideHeatmapSettings settings, bool force, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            PublishResult(Update(context, snapshot, settings, force));
            return ValueTask.FromResult(ConsumeResult());
        }
        lock (_queueGate)
        {
            if (!_disposed && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            {
                // Keep only the newest snapshot. Never wait for the UI inside an
                // ATAS indicator callback: close/apply may be waiting on us.
                _pending = new(context, snapshot, settings.Snapshot(), force || (_pending?.Force ?? false));
                ScheduleLocked(dispatcher);
            }
            return ValueTask.FromResult(ConsumeResult());
        }
    }

    private void ScheduleLocked(System.Windows.Threading.Dispatcher dispatcher)
    {
        if (_queued || _pending is null || _disposed || dispatcher.HasShutdownStarted) return;
        _queued = true;
        dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(PumpPending));
    }

    private void PumpPending()
    {
        PendingUpdate? update;
        lock (_queueGate) { update = _pending; _pending = null; }
        try
        {
            if (!_disposed && update is not null)
                PublishResult(Update(update.Context, update.Snapshot, update.Settings, update.Force));
        }
        catch (Exception error)
        {
            PublishResult(new("热图叠加错误：" + error.GetBaseException().Message, false, false, null));
        }
        finally
        {
            lock (_queueGate)
            {
                _queued = false;
                if (Application.Current?.Dispatcher is { } dispatcher) ScheduleLocked(dispatcher);
            }
        }
    }

    private void PublishResult(HeatmapOverlayResult result)
    {
        lock (_queueGate)
        {
            var previous = _lastResult;
            Volatile.Write(ref _lastResult, result);
            if (result.Changed || previous.Status != result.Status || previous.Bound != result.Bound || previous.LastMark != result.LastMark || previous.Symbol != result.Symbol)
                Interlocked.Increment(ref _publishedVersion);
        }
    }

    private HeatmapOverlayResult ConsumeResult()
    {
        lock (_queueGate)
        {
            var version = _publishedVersion;
            var changed = version != _consumedVersion;
            _consumedVersion = version;
            return _lastResult with { Changed = changed };
        }
    }

    private HeatmapOverlayResult Update(IHeatmapIndicatorContext context, SyncSnapshot? snapshot,
        RsiTideHeatmapSettings settings, bool force)
    {
        if (_disposed) return new("已移除", false, false, null);
        var target = _resolve(context);
        var prefix = settings.AutomaticSync ? "rsitide.sync.auto." : $"rsitide.sync.{settings.SyncNumber}.";
        var switched = _target?.Drawings != target?.Drawings || _prefix != prefix;
        if (switched)
        {
            ClearOwned();
            _target = target;
            _prefix = prefix;
            _shown = [];
            force = true;
        }
        if (target is null) return new($"等待热图窗口 · ID {context.InstrumentId}", false, false, null);
        // The window may have switched contracts since the SDK callback selected
        // a snapshot. Never paint that snapshot on a different instrument.
        if (settings.AutomaticSync && snapshot is not null && snapshot.Error.Length == 0 &&
            !SignalMapping.SameSymbol(snapshot.Instrument, target.Symbol)) snapshot = null;
        // Symbol discovery selects the source, preserving its exact time/price.
        // Manual legacy channels may intentionally cross different symbol names.
        var status = snapshot is null ? "等待主图 / 主图已断开" :
            snapshot.Error.Length != 0 ? snapshot.Error : $"跟随中 · {(settings.AutomaticSync ? "自动同步" : settings.SyncNumber.ToString())} · 主图 {snapshot.Instrument}";
        var first = snapshot is null ? 0 : SignalMapping.FirstDisplayedMark(snapshot, Math.Max(0, settings.DisplayBars));
        var shown = snapshot is not null && snapshot.Error.Length == 0 ? snapshot.Marks.AsSpan(first).ToArray()
            .Where(m => m.Kind switch { 0 => settings.ShowBuy, 1 => settings.ShowSell,
                2 => settings.ShowExit && settings.ShowBuy, 3 => settings.ShowExit && settings.ShowSell, _ => false }).ToArray() : [];
        var changed = force || !_shown.SequenceEqual(shown);
        if (changed)
        {
            var symbols = shown.Select(m => MakeSymbol(m, settings, prefix)).ToArray();
            // Keep user drawings and other channels intact. Also replace orphaned
            // objects of this channel restored from a previously saved workspace.
            var legacyPrefix = $"rsitide.sync.{settings.SyncNumber}.";
            var keep = target.Drawings.GetSnapshot().Where(d => !d.Id.StartsWith(prefix, StringComparison.Ordinal) &&
                !(settings.AutomaticSync && d.Id.StartsWith(legacyPrefix, StringComparison.Ordinal)));
            target.Drawings.ReplaceAll(keep.Concat(symbols));
            _ownedObjects = symbols;
            _shown = shown;
        }
        return new(status, true, changed, shown.Length == 0 ? null : shown[^1], target.Symbol);
    }

    internal static HeatmapTextLabel MakeSymbol(SyncMark mark, RsiTideHeatmapSettings settings, string prefix)
    {
        var (size, color, shape) = mark.Kind switch
        {
            0 => (settings.BuySize, settings.BuyColor, settings.BuyShape),
            1 => (settings.SellSize, settings.SellColor, settings.SellShape),
            2 => (settings.ExitLongSize, settings.ExitLongColor, settings.ExitLongShape),
            _ => (settings.ExitShortSize, settings.ExitShortColor, settings.ExitShortShape)
        };
        var up = mark.Kind is 0 or 3;
        var text = shape switch { HeatmapSignalShape.Arrow => up ? "↑" : "↓",
            HeatmapSignalShape.Circle => "●", HeatmapSignalShape.Square => "■",
            HeatmapSignalShape.Diamond => "◆", HeatmapSignalShape.Cross => "×",
            HeatmapSignalShape.Triangle => up ? "△" : "▽", _ => up ? "▲" : "▼" };
        return new HeatmapTextLabel
        {
            Id = prefix + mark.SourceBar + "." + mark.Kind,
            Point = new HeatmapPoint(SignalMapping.ToUnixNanos(mark.TimeTicks), mark.Price),
            Text = text, FontSize = Math.Clamp(size, 2, 100),
            Color = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B,
            BackgroundColor = 0, IsLocked = true, IsVisible = true, ZOrder = 1000
        };
    }

    private HeatmapOverlayTarget? Resolve(IHeatmapIndicatorContext context)
    {
        if (_model?.TryGetTarget(out var cached) == true && ReferenceEquals(cached.HeatmapIndicators.Context, context))
            return Target(cached);
        if (Application.Current is null) return null;
        foreach (Window window in Application.Current.Windows)
        {
            var model = Find(window, context);
            if (model is null) continue;
            _model = new(model);
            RemoveLegacyReceiver(model);
            return Target(model);
        }
        return null;
    }
    private static void RemoveLegacyReceiver(HeatmapViewModel model)
    {
        // New ID avoids the host's stale registered descriptor. Remove only our
        // obsolete receiver from this same heatmap; preserve every other tool.
        var settings = model.IndicatorHostSettings.Clone();
        var removed = LegacyHeatmapMigration.Remove(settings);
        if (removed.Length != 0) model.ApplyHeatmapIndicatorSettings(settings, removed);
    }
    private static HeatmapOverlayTarget? Target(HeatmapViewModel model)
    {
        var contract = model.SelectedInstrument?.ContractDescription;
        return contract is null ? null : new(contract.InstrumentId.ToString(CultureInfo.InvariantCulture),
            contract.SecurityId, model.DrawingObjects);
    }
    private static HeatmapViewModel? Find(DependencyObject node, IHeatmapIndicatorContext context)
    {
        if (node is FrameworkElement element && element.DataContext is HeatmapViewModel model &&
            model.SelectedInstrument?.ContractDescription.InstrumentId.ToString(CultureInfo.InvariantCulture) == context.InstrumentId &&
            ReferenceEquals(model.HeatmapIndicators.Context, context)) return model;
        if (node is not Visual && node is not System.Windows.Media.Media3D.Visual3D) return null;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var childModel = Find(VisualTreeHelper.GetChild(node, i), context);
            if (childModel is not null) return childModel;
        }
        return null;
    }
    private void ClearOwned()
    {
        if (_target is null || _prefix.Length == 0) return;
        var owned = new HashSet<HeatmapDrawingObjectBase>(_ownedObjects);
        _target.Drawings.ReplaceAll(_target.Drawings.GetSnapshot().Where(d => !owned.Contains(d)));
        _ownedObjects = [];
    }
    public ValueTask DisposeAsync()
    {
        lock (_queueGate) { _disposed = true; _pending = null; }
        var dispatcher = Application.Current?.Dispatcher;
        void Cleanup() { ClearOwned(); _target = null; _model = null; }
        if (dispatcher is null || dispatcher.CheckAccess()) Cleanup();
        else if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(Cleanup));
        return ValueTask.CompletedTask;
    }
}

internal static class LegacyHeatmapMigration
{
    public static string[] Remove(OFT.Platform.Settings.Heatmap.HeatmapIndicatorHostSettings settings)
    {
        var ids = settings.Indicators.Where(i => i.TypeId is "rsitide.sync" or "rsitide.signal-overlay").Select(i => i.InstanceId).ToArray();
        settings.Indicators.RemoveAll(i => i.TypeId is "rsitide.sync" or "rsitide.signal-overlay");
        return ids;
    }
}
