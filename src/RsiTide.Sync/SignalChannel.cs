// MPL-2.0. See LICENSE. Original Delta-RSI calculation: © tbiktag.
using System.Collections.Concurrent;
using System.Text.Json;

#if HEATMAP_RECEIVER
namespace RsiTide.Sync.Heatmap;
#else
namespace RsiTide.Sync;
#endif

public sealed record SyncMark(int SourceBar, long TimeTicks, decimal Price, int Kind);
public sealed record SyncSnapshot(string Instrument, string Exchange, SyncMark[] Marks, string Error,
    int SourceBarCount = 0, int SourceDisplayBars = 0);

/// <summary>
/// Process-local transport. Only framework types cross plugin load contexts.
/// The owner is weak and a disposed publisher removes its channel immediately.
/// </summary>
public static class SignalChannel
{
    private const string Key = "RsiTide.Sync.Transport.v1";
    private static readonly ConcurrentDictionary<int, object[]> Channels = GetChannels();

    private static ConcurrentDictionary<int, object[]> GetChannels()
    {
        lock (string.Intern(Key))
        {
            if (AppDomain.CurrentDomain.GetData(Key) is ConcurrentDictionary<int, object[]> existing)
                return existing;
            var channels = new ConcurrentDictionary<int, object[]>();
            AppDomain.CurrentDomain.SetData(Key, channels);
            return channels;
        }
    }

    public static bool Claim(int channel, object owner)
    {
        lock (Channels)
        {
            if (Channels.TryGetValue(channel, out var entry) && ((WeakReference)entry[0]).Target is object current)
                return ReferenceEquals(current, owner);
            Channels[channel] = [new WeakReference(owner), "", Guid.NewGuid().ToString("N")];
            return true;
        }
    }

    public static int ClaimAutomatic(object owner)
    {
        lock (Channels)
        {
            foreach (var pair in Channels)
                if (ReferenceEquals(((WeakReference)pair.Value[0]).Target, owner)) return pair.Key;
            // Negative IDs cannot collide with legacy manually configured numbers.
            var channel = -1;
            while (Channels.TryGetValue(channel, out var entry) && ((WeakReference)entry[0]).IsAlive) channel--;
            Channels[channel] = [new WeakReference(owner), "", Guid.NewGuid().ToString("N")];
            return channel;
        }
    }

    public static (int Channel, string Revision, string Json) ReadAutomatic(string? instrument = null, string? exchange = null)
    {
        lock (Channels)
        {
            foreach (var pair in Channels)
                if (!((WeakReference)pair.Value[0]).IsAlive) Channels.TryRemove(pair.Key, out _);
            var matches = Channels.Where(pair => instrument is null || MatchesTarget(pair.Value, instrument, exchange)).ToArray();
            if (matches.Length == 0) return (0, "", "");
            if (matches.Length > 1)
                return (0, "multiple", JsonSerializer.Serialize(new SyncSnapshot("", "", [],
                    "同一品种存在多个计算主图，请每个品种只保留一个“计算并同步”")));
            var source = matches[0];
            return (source.Key, (string)source.Value[2], (string)source.Value[1]);
        }
    }

    private static bool MatchesTarget(object[] entry, string instrument, string? exchange)
    {
        if (string.IsNullOrWhiteSpace(instrument) || ((string)entry[1]).Length == 0) return false;
        string sourceInstrument, sourceExchange;
        if (entry.Length >= 5)
        {
            sourceInstrument = (string)entry[3];
            sourceExchange = (string)entry[4];
        }
        else
        {
            // Read old plugin snapshots without deserializing their signal history.
            using var json = JsonDocument.Parse((string)entry[1]);
            sourceInstrument = json.RootElement.GetProperty("Instrument").GetString() ?? "";
            sourceExchange = json.RootElement.GetProperty("Exchange").GetString() ?? "";
        }
        return SignalMapping.SameSymbol(sourceInstrument, instrument) &&
            (string.IsNullOrEmpty(exchange) || string.IsNullOrEmpty(sourceExchange) ||
             string.Equals(sourceExchange, exchange, StringComparison.OrdinalIgnoreCase));
    }

    public static bool Publish(int channel, object owner, SyncSnapshot snapshot)
    {
        var json = JsonSerializer.Serialize(snapshot);
        lock (Channels)
        {
            if (!Channels.TryGetValue(channel, out var entry) || !ReferenceEquals(((WeakReference)entry[0]).Target, owner))
                return false;
            // Framework strings allow symbol discovery across plugin load contexts.
            Channels[channel] = [entry[0], json, Guid.NewGuid().ToString("N"), snapshot.Instrument, snapshot.Exchange];
            return true;
        }
    }

    public static (string Revision, string Json) Read(int channel)
    {
        lock (Channels)
        {
            if (!Channels.TryGetValue(channel, out var entry)) return ("", "");
            if (!((WeakReference)entry[0]).IsAlive)
            {
                Channels.TryRemove(channel, out _);
                return ("", "");
            }
            return ((string)entry[2], (string)entry[1]);
        }
    }

    public static void Release(int channel, object owner)
    {
        lock (Channels)
            if (Channels.TryGetValue(channel, out var entry) && ReferenceEquals(((WeakReference)entry[0]).Target, owner))
                Channels.TryRemove(channel, out _);
    }
}

public sealed class SignalReader
{
    private string _revision = "?";
    private int _channel;
    public SyncSnapshot? Snapshot { get; private set; }
    public bool Refresh(int channel)
    {
        var (revision, json) = SignalChannel.Read(channel);
        return Apply(channel, revision, json);
    }
    public bool RefreshAutomatic(string? instrument = null, string? exchange = null)
    {
        var (channel, revision, json) = SignalChannel.ReadAutomatic(instrument, exchange);
        return Apply(channel, revision, json);
    }
    private bool Apply(int channel, string revision, string json)
    {
        if (_channel == channel && revision == _revision) return false;
        _channel = channel;
        _revision = revision;
        Snapshot = json.Length == 0 ? null : JsonSerializer.Deserialize<SyncSnapshot>(json);
        return true;
    }
}

public static class SignalMapping
{
    public static bool SameSymbol(string source, string target)
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target)) return false;
        var a = source.Trim().TrimStart('#').Split('@', 2);
        var b = target.Trim().TrimStart('#').Split('@', 2);
        if (a[0].Length == 0 || b[0].Length == 0) return false;
        // Classic ATAS can expose a root (GC), while Heatmap exposes its dated
        // contract (GCZ6@COMEX). Match root to date, but never two different dates
        // or a micro contract. Keep explicit venue qualifiers distinct.
        return (string.Equals(a[0], b[0], StringComparison.OrdinalIgnoreCase) ||
                IsDatedContractOf(a[0], b[0]) || IsDatedContractOf(b[0], a[0])) &&
            (a.Length == 1 || b.Length == 1 || string.Equals(a[1], b[1], StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsDatedContractOf(string contract, string root)
    {
        if (root.Length == 0 || !contract.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
        var suffix = contract.AsSpan(root.Length);
        // Exchange month letter followed by a one-, two- or four-digit year.
        if (suffix.Length is not (2 or 3 or 5) || "FGHJKMNQUVXZ".IndexOf(char.ToUpperInvariant(suffix[0])) < 0) return false;
        foreach (var digit in suffix[1..]) if (digit is < '0' or > '9') return false;
        return true;
    }

    // Marks are published in source-bar order. Skip the old prefix without
    // visiting every historic marker on each repaint. Duplicate bars are kept.
    public static int FirstDisplayedMark(SyncSnapshot snapshot, int displayBars)
    {
        // Zero is unlimited. A receiver can narrow the publisher's range,
        // but must never expand it, including when its own limit is zero.
        if (snapshot.SourceDisplayBars > 0)
            displayBars = displayBars <= 0 ? snapshot.SourceDisplayBars : Math.Min(displayBars, snapshot.SourceDisplayBars);
        if (displayBars <= 0 || snapshot.SourceBarCount <= 0) return 0;
        var firstBar = Math.Max(0, snapshot.SourceBarCount - displayBars);
        var low = 0;
        var high = snapshot.Marks.Length;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (snapshot.Marks[mid].SourceBar < firstBar) low = mid + 1; else high = mid;
        }
        return low;
    }

    // ATAS candle timestamps are used in their raw UTC timeline, before display-zone conversion.
    public static long ToUnixNanos(long ticks) => checked((ticks - DateTime.UnixEpoch.Ticks) * 100);

    public static int FindBar(long time, IReadOnlyList<long> starts, long lastEnd)
    {
        if (starts.Count == 0 || time < starts[0] || time > lastEnd) return -1;
        var low = 0;
        var high = starts.Count - 1;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (starts[mid] <= time) low = mid; else high = mid - 1;
        }
        return low;
    }

    public static bool Matches(SyncSnapshot source, string instrument, string? exchange = null) =>
        !string.IsNullOrWhiteSpace(instrument) &&
        string.Equals(source.Instrument, instrument, StringComparison.Ordinal) &&
        (string.IsNullOrEmpty(exchange) || string.IsNullOrEmpty(source.Exchange) ||
         string.Equals(source.Exchange, exchange, StringComparison.Ordinal));

    public static bool MatchesHeatmap(SyncSnapshot source, string instrument)
    {
        return SameSymbol(source.Instrument, instrument);
    }
}
