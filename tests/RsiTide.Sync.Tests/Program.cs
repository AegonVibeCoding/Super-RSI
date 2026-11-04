using System.Collections.ObjectModel;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using ATAS.Indicators;
using ATAS.Indicators.Heatmap;
using DeltaRsi.Core;
using OFT.Rendering.Heatmap;
using Rendering.GDIPlus.Context;
using Rendering.GDIPlus.Control;
using RsiTide.Sync;
using RsiTideHeatmap = RsiTide.Sync.Heatmap.RsiTideAutoOverlay;
using RsiTideHeatmapSettings = RsiTide.Sync.Heatmap.RsiTideHeatmapSettings;

internal static class Program
{
    private static int _checks;
    private static readonly DateTime Start = new(2026, 10, 14, 0, 0, 0, DateTimeKind.Utc);
    [STAThread]
    private static void Main()
    {
        var atas = Environment.GetEnvironmentVariable("ATAS_DIRECTORY") ?? @"C:\Program Files (x86)\ATAS Platform";
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            var path = Path.Combine(atas, name.Name + ".dll");
            return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
        };
        Run();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run()
    {
        var sourceFeed = new Feed(180, 1);
        var followerFeed = new Feed(36, 5);
        using var source = sourceFeed.Create(71, SyncMode.Publisher);
        using var follower = followerFeed.Create(71, SyncMode.Follower);
        Replay(follower);
        Check(SignalChannel.Read(71).Json.Length != 0, "publisher exposes initial reset state");
        Replay(source);
        var snapshot = Read(71);
        Check(source.PolynomialOrder == 2 && source.RsiLength == 14 && source.Length == 10 && source.SignalLength == 5,
            "requested model defaults");
        Check(source.BuyCondition == TradeCondition.SignalLineCrossing && source.SellCondition == TradeCondition.SignalLineCrossing &&
            source.ExitCondition == TradeCondition.DirectionChange, "requested signal defaults");
        Check(source.BuySignalSize == 20 && source.SellSignalSize == 20 && source.ExitLongSignalSize == 10 && source.ExitShortSignalSize == 10,
            "requested style defaults");
        var engine = new DeltaRsiEngine(new() { RsiLength = 14, Window = 10, SignalLength = 5,
            BuyCondition = SignalCondition.SignalLineCrossing, SellCondition = SignalCondition.SignalLineCrossing,
            ExitCondition = SignalCondition.DirectionChange });
        var expected = new List<SyncMark>();
        for (var bar = 0; bar < sourceFeed.Candles.Count; bar++)
        {
            var candle = sourceFeed.Candles[bar];
            var signals = engine.Calculate(bar, (double)candle.Close).Signals;
            if (signals.Long) expected.Add(new(bar, candle.Time.Ticks, candle.Low, 0));
            if (signals.Short) expected.Add(new(bar, candle.Time.Ticks, candle.High, 1));
            if (signals.ExitLong) expected.Add(new(bar, candle.Time.Ticks, candle.High, 2));
            if (signals.ExitShort) expected.Add(new(bar, candle.Time.Ticks, candle.Low, 3));
            Check(((ValueDataSeries)source.DataSeries[0])[bar] == (signals.Long ? candle.Low : 0), "source calculation unchanged");
        }
        Check(snapshot.Marks.SequenceEqual(expected.Where(m => m.SourceBar >= 80)), "published window equals original engine signals in source range");
        Check(source.DisplayBars == 100 && follower.DisplayBars == 100 && snapshot.SourceBarCount == 180 && snapshot.SourceDisplayBars == 100,
            "display default and published source bar count");
        sourceFeed.Render(source);
        Check(sourceFeed.RenderPrices.SequenceEqual(expected.Where(m => m.SourceBar >= 80).Select(m => m.Price)),
            "default window shows last 100 source candles");
        var numericBeforeRange = ((ValueDataSeries)source.DataSeries[5])[179];
        var revisionBeforeRange = SignalChannel.Read(71).Revision;
        source.DisplayBars = 20;
        sourceFeed.Render(source);
        Check(sourceFeed.RenderPrices.SequenceEqual(expected.Where(m => m.SourceBar >= 160).Select(m => m.Price)),
            "publisher renders only last N candles");
        Check(Get<DeltaRsiEngine>(source, "_engine").Count == 180 && ((ValueDataSeries)source.DataSeries[5])[179] == numericBeforeRange,
            "display range does not reset calculation or change RSI derivative");
        Check(SignalChannel.Read(71).Revision != revisionBeforeRange && Read(71).SourceDisplayBars == 20 &&
            Read(71).Marks.SequenceEqual(expected.Where(m => m.SourceBar >= 160)),
            "source range change immediately republishes only permitted marks without waiting for market data");
        followerFeed.Render(follower);
        Check(followerFeed.RenderPrices.SequenceEqual(sourceFeed.RenderPrices), "receiver 100 cannot exceed source 20");
        follower.DisplayBars = 0;
        followerFeed.Render(follower);
        Check(followerFeed.RenderPrices.SequenceEqual(sourceFeed.RenderPrices), "receiver unlimited still obeys source 20");
        follower.DisplayBars = 10;
        followerFeed.Render(follower);
        Check(followerFeed.RenderPrices.SequenceEqual(expected.Where(m => m.SourceBar >= 170).Select(m => m.Price)),
            "receiver can narrow source range to 10 source candles");
        source.DisplayBars = 0;
        sourceFeed.Render(source);
        Check(sourceFeed.RenderPrices.SequenceEqual(expected.Select(m => m.Price)), "zero restores complete source history immediately");
        Check(Read(71).SourceDisplayBars == 0 && Read(71).Marks.SequenceEqual(expected),
            "source unlimited republishes retained history without recalculation");
        follower.DisplayBars = 25;
        followerFeed.Render(follower);
        Check(followerFeed.RenderPrices.SequenceEqual(expected.Where(m => m.SourceBar >= 155).Select(m => m.Price)),
            "follower window counts source candles despite target timeframe difference");
        follower.DisplayBars = 1;
        followerFeed.Render(follower);
        Check(followerFeed.RenderPrices.SequenceEqual(expected.Where(m => m.SourceBar == 179).Select(m => m.Price)),
            "one candle includes exactly latest source candle");
        follower.DisplayBars = -1;
        Check(follower.DisplayBars == 1, "invalid negative display window ignored");
        follower.DisplayBars = 0;
        followerFeed.Render(follower);
        Check(followerFeed.RenderPrices.SequenceEqual(expected.Select(m => m.Price)), "follower restores full history without replay");
        var initialRevision = SignalChannel.Read(71).Revision;
        Call(source, "OnCalculate", source.CurrentBar - 1, 0m);
        Call(source, "SyncTick");
        Check(SignalChannel.Read(71).Revision == initialRevision, "unchanged signals do not republish full history");
        Check(expected.Count > 10 && expected.Select(m => m.Kind).Distinct().Count() == 4, "exercise all four signal kinds");
        Check(Get<DeltaRsiEngine>(follower, "_engine").Count == 0, "follower never calculates RSI");
        follower.PolynomialOrder = follower.Length; // Invalid LOCAL model must not affect following.
        follower.AlertLong = follower.AlertShort = follower.AlertExitLong = follower.AlertExitShort = true;
        Replay(follower);
        followerFeed.Render(follower, "artifacts/test-results/sync-follower.png");
        Check(followerFeed.RenderPrices.SequenceEqual(expected.Select(m => m.Price)), "different timeframe renders every source price");
        Check(follower.SyncStatus.Contains("跟随中"), "follower connected status");
        Check(followerFeed.Alerts.Count == 0, "follower never emits alerts");
        var compressedFeed = new Feed(1, 180);
        using var compressedFollower = compressedFeed.Create(71, SyncMode.Follower);
        compressedFollower.DisplayBars = 0;
        Replay(compressedFollower);
        compressedFeed.Render(compressedFollower);
        Check(compressedFeed.RenderPrices.SequenceEqual(expected.Select(m => m.Price)), "all source events survive mapping into one target candle");
        using var lateFollower = followerFeed.Create(71, SyncMode.Follower);
        lateFollower.DisplayBars = 0;
        Replay(lateFollower);
        followerFeed.Render(lateFollower);
        Check(followerFeed.RenderPrices.Count == expected.Count, "late follower receives full history immediately");

        var crossFeed = new Feed(36, 5, "MGC");
        using var crossFollower = crossFeed.Create(71, SyncMode.Follower);
        crossFollower.DisplayBars = 0;
        Replay(crossFollower);
        crossFeed.Render(crossFollower);
        Check(crossFollower.SyncStatus.Contains("跟随中") && crossFeed.RenderPrices.SequenceEqual(expected.Select(m => m.Price)),
            "cross-trading follower follows channel and exact source prices despite different receiver name");
        using var conflicting = sourceFeed.Create(71, SyncMode.Publisher);
        Replay(conflicting);
        Check(conflicting.SyncStatus.Contains("占用"), "duplicate publisher visible conflict");
        Check(Read(71).Marks.SequenceEqual(expected), "conflicting publisher cannot overwrite history");
        conflicting.Dispose();
        Check(Read(71).Marks.SequenceEqual(expected), "non-owner disposal cannot disconnect owner");

        // Exercise a live last-bar signal followed by its disappearance.
        source.AlertLong = source.AlertShort = source.AlertExitLong = source.AlertExitShort = true;
        var liveBar = sourceFeed.Candles.Count;
        for (var i = 0; i < 80; i++)
        {
            sourceFeed.Candles.Add(Feed.Candle(liveBar + i, 1));
            Call(source, "OnCalculate", liveBar + i, 999999m);
            Call(source, "SyncTick");
            if (Read(71).Marks.Any(m => m.SourceBar == liveBar + i)) { liveBar += i; break; }
        }
        Check(Read(71).Marks.Any(m => m.SourceBar == liveBar), "live signal published");
        var historyCount = Read(71).Marks.Count(m => m.SourceBar < liveBar);
        var liveTime = sourceFeed.Candles[liveBar].Time;
        var removed = false;
        for (var close = 60; close < 150; close++)
        {
            sourceFeed.Candles[liveBar] = Feed.Candle(liveBar, 1, close);
            Call(source, "OnCalculate", liveBar, 0m);
            Call(source, "SyncTick");
            var current = Read(71);
            if (current.Marks.Any(m => m.SourceBar == liveBar)) continue;
            Check(current.Marks.Count(m => m.SourceBar < liveBar) == historyCount, "retraction preserves previous history");
            removed = true;
            break;
        }
        Check(removed && liveTime == sourceFeed.Candles[liveBar].Time, "same-bar retraction published");
        Call(source, "OnRecalculate");
        Check(Read(71).Marks.Length == 0, "recalculation immediately removes old generation");
        Replay(source);
        var replacement = Read(71);
        Check(replacement.Marks.Length != 0 && replacement.Error.Length == 0, "recalculation replaces history");
        source.SyncNumber = 72;
        Check(SignalChannel.Read(71).Json.Length == 0, "number change releases old channel");
        Replay(source);
        Check(Read(72).Instrument == "TEST", "new channel publishes history");
        followerFeed.Render(follower);
        Check(followerFeed.RenderPrices.Count == 0 && follower.SyncStatus.Contains("断开"), "disconnect clears follower markers");
        follower.SyncNumber = 72;
        Replay(follower);
        followerFeed.Render(follower);
        Check(followerFeed.RenderPrices.Count > 0, "follower reconnects to new channel");
        source.Dispose();
        Check(SignalChannel.Read(72).Json.Length == 0, "source disposal releases channel");

        Check(SignalMapping.FindBar(Start.Ticks - 1, [Start.Ticks], Start.AddMinutes(1).Ticks) == -1, "no mapping before history");
        Check(SignalMapping.FindBar(Start.AddMinutes(1).Ticks + 1, [Start.Ticks], Start.AddMinutes(1).Ticks) == -1, "no mapping after history");
        Check(SignalMapping.FindBar(Start.AddMinutes(3).Ticks, [Start.Ticks, Start.AddMinutes(5).Ticks], Start.AddMinutes(10).Ticks) == 0, "map by time instead of bar index");
        Check(SignalMapping.ToUnixNanos(DateTime.UnixEpoch.Ticks) == 0, "heatmap UTC timestamp origin");
        CrossContext();
        SymbolAliases();
        Heatmap();
        HeatmapPublisherWindow();
        HeatmapDiscovery();
        AutomaticMatching();
        using var invalid = sourceFeed.Create(78, SyncMode.Publisher);
        invalid.PolynomialOrder = invalid.Length;
        Replay(invalid);
        Check(Read(78).Marks.Length == 0 && Read(78).Error.Length != 0, "invalid source clears signals and propagates error");
        QueuedHeatmapUpdates();
        Console.WriteLine($"PASS: {_checks} sync integration assertions (installed ATAS SDK; synthetic market data).");
    }

    private static void CrossContext()
    {
        var context = new AssemblyLoadContext("Sync transport isolation test", isCollectible: true);
        var isolated = context.LoadFromAssemblyPath(typeof(SignalChannel).Assembly.Location);
        var type = isolated.GetType("RsiTide.Sync.SignalChannel")!;
        var owner = new object();
        Check((bool)type.GetMethod("Claim")!.Invoke(null, [81, owner])!, "isolated context acquires channel");
        Check(!SignalChannel.Claim(81, new object()), "ownership shared across load contexts");
        Check(SignalChannel.Publish(81, owner, new("TEST", "", [new(1, Start.Ticks, 100, 0)], "")), "default context publishes isolated-owned channel");
        var read = ((string Revision, string Json))type.GetMethod("Read")!.Invoke(null, [81])!;
        Check(JsonSerializer.Deserialize<SyncSnapshot>(read.Json)!.Marks.Length == 1, "isolated context receives default-context snapshot");
        type.GetMethod("Release")!.Invoke(null, [81, owner]);
        Check(SignalChannel.Read(81).Json.Length == 0, "isolated context release shared");
        context.Unload();
    }

    private static void Heatmap()
    {
        var owner = new object();
        Check(SignalChannel.Claim(91, owner), "heatmap channel claim");
        var marks = Enumerable.Range(0, 4).Select(i => new SyncMark(i, Start.AddMinutes(i).Ticks, 100+i, i)).ToArray();
        SignalChannel.Publish(91, owner, new("TEST", "", marks, "", 4));
        var drawings = new OFT.Rendering.Heatmap.Drawing.HeatmapDrawingObjectCollection();
        var userDrawing = new OFT.Rendering.Heatmap.Drawing.Objects.HeatmapTextLabel { Id = "user-note", Text = "User" };
        drawings.Add(userDrawing);
        var ready = false;
        var overlay = new RsiTide.Sync.Heatmap.NativeHeatmapOverlay(context => ready && context.InstrumentId == "5118" ?
            new RsiTide.Sync.Heatmap.HeatmapOverlayTarget("5118", "TEST@TESTEX", drawings) : null);
        var indicator = new RsiTideHeatmap(overlay);
        Check(new RsiTideHeatmapSettings().DisplayBars == 100, "heatmap default 100 source candles");
        ((IHeatmapIndicator)indicator).ConfigureAsync(new RsiTideHeatmapSettings { AutomaticSync = false, SyncNumber = 91 }, default).GetAwaiter().GetResult();
        var context = Mock<IHeatmapIndicatorContext>(n => n switch { "get_InstrumentId" => "5118", "get_TickSize" => .01m, _ => null });
        ((IHeatmapIndicator)indicator).OnStateResetNotificationAsync(context,
            Mock<IHeatmapIndicatorRuntime>(_ => null), default).GetAwaiter().GetResult();
        void Tick() => indicator.ProcessTimerAsync(new HeatmapIndicatorTimerTick { TimestampNanos = 0 }, default).GetAwaiter().GetResult();
        Tick();
        Check(indicator.SyncStatus.Contains("等待热图窗口"), "host binding waits for initialized native window");
        ready = true;
        Tick();
        Check(indicator.SyncStatus.Contains("跟随中"), "numeric heatmap ID resolves to native host symbol");
        Check(indicator.State.Visuals.Count == 1 && indicator.State.Visuals.Single().Descriptor.Kind == HeatmapIndicatorVisualKind.PriceLine,
            "overlay descriptor has no sub-panel boxes");
        var symbols = drawings.GetSnapshot().OfType<OFT.Rendering.Heatmap.Drawing.Objects.HeatmapTextLabel>().Where(d => d.Id != "user-note").ToArray();
        Check(symbols.Length == 4 && drawings.FindById("user-note") == userDrawing, "draw four source signals and preserve user annotation");
        for (var i=0;i<4;i++)
        {
            Check(symbols[i].Point.TimeNanos == SignalMapping.ToUnixNanos(marks[i].TimeTicks) && symbols[i].Point.Price == marks[i].Price,
                "native symbol anchored to exact source time and price");
            Check(symbols[i].IsLocked && symbols[i].BackgroundColor == 0, "native symbols transparent and locked");
        }
        Check(symbols[0].FontSize == 20 && symbols[2].FontSize == 10 && symbols[2].Text == "×", "default labels and exit crosses");
        var version = drawings.Version;
        Tick();
        Check(drawings.Version == version, "unchanged source avoids native drawing rewrite");
        ((IHeatmapIndicator)indicator).ConfigureAsync(new RsiTideHeatmapSettings { AutomaticSync = false, SyncNumber=91, DisplayBars=2,
            ExitLongSize=26, ExitLongColor=System.Windows.Media.Colors.Blue }, default).GetAwaiter().GetResult();
        Tick();
        Check(drawings.Count == 3 && drawings.FindById("rsitide.sync.91.2.2") is OFT.Rendering.Heatmap.Drawing.Objects.HeatmapTextLabel { FontSize:26, Color:0xFF0000FF },
            "native overlay applies display window and local size/color");
        SignalChannel.Publish(91, owner, new("TEST", "", marks, "", 6));
        Tick();
        Check(drawings.Count == 1, "quiet source bars age native markers out");
        ((IHeatmapIndicator)indicator).ConfigureAsync(new RsiTideHeatmapSettings { AutomaticSync = false, SyncNumber=91, DisplayBars=0 }, default).GetAwaiter().GetResult();
        Tick();
        Check(drawings.Count == 5, "zero restores native history without RSI recalculation");
        SignalChannel.Publish(91, owner, new("OTHER", "", marks, "", 6));
        Tick();
        Check(indicator.SyncStatus.Contains("跟随中") && drawings.Count == 5,
            "cross-trading heatmap keeps source signals despite different receiver symbol");
        SignalChannel.Publish(91, owner, new("TEST", "", marks, "", 6));
        Tick();
        Check(drawings.Count == 5, "matching source reconnect restores markers");
        SignalChannel.Publish(91, owner, new("TEST", "", marks.Take(3).ToArray(), "", 6));
        Tick();
        Check(drawings.Count == 4 && drawings.FindById("rsitide.sync.91.3.3") is null, "native same-bar retraction removes marker");
        SignalChannel.Release(91, owner);
        Tick();
        Check(indicator.SyncStatus.Contains("断开") && drawings.Count == 1, "disconnect removes native markers and retains user note");
        SignalChannel.Claim(91, owner);
        SignalChannel.Publish(91, owner, new("TEST", "", marks, "", 6));
        Tick();
        indicator.DisposeAsync(default).GetAwaiter().GetResult();
        Check(drawings.Count == 1 && drawings.FindById("user-note") == userDrawing, "indicator disposal cleans native markers only");
        SignalChannel.Release(91, owner);
    }
    private static SyncSnapshot Read(int channel) => JsonSerializer.Deserialize<SyncSnapshot>(SignalChannel.Read(channel).Json)!;
    private static void SymbolAliases()
    {
        foreach (var (source, target) in new[] { ("GC", "GCZ6@COMEX"), ("GC", "#GCZ6@COMEX"),
            ("GC", "GCZ26"), ("GC", "GCZ2026"), ("ES", "ESZ6@CME"), ("6E", "6EZ6"),
            ("MGC", "MGCZ6"), (" GC ", "gcz6@COMEX") })
        {
            Check(SignalMapping.SameSymbol(source, target) && SignalMapping.SameSymbol(target, source),
                $"root and dated contract match symmetrically: {source}, {target}");
        }
        foreach (var month in "FGHJKMNQUVXZ")
            Check(SignalMapping.SameSymbol("GC", $"GC{month}6"), "all futures month letters supported");
        foreach (var (source, target) in new[] { ("GC", "MGCZ6"), ("MGC", "GCZ6"), ("ES", "MESZ6"),
            ("GCZ6", "GCG7"), ("GCZ6", "GCZ7"), ("GC", "GCR6"), ("GC", "GCZ666"),
            ("GC", "GCZ6extra"), ("GC", "GCZ"), ("GC", "GC123"), ("", "GC"), ("#", "#"),
            ("GC@VENUE1", "GCZ6@VENUE2"), ("GCZ6@VENUE1", "GCZ6@VENUE2") })
        {
            Check(!SignalMapping.SameSymbol(source, target) && !SignalMapping.SameSymbol(target, source),
                $"unrelated, malformed, or explicit different contracts rejected: {source}, {target}");
        }
        var owner = new object();
        var other = new object();
        SignalChannel.Claim(96, owner);
        SignalChannel.Claim(97, other);
        try
        {
            SignalChannel.Publish(96, owner, new("GC", "COMEX", [], "", 1));
            SignalChannel.Publish(97, other, new("ES", "CME", [], "", 1));
            Check(SignalChannel.ReadAutomatic("GCZ6@COMEX").Channel == 96 &&
                SignalChannel.ReadAutomatic("ESZ6@CME").Channel == 97,
                "actual live GC versus GCZ6 and ES versus ESZ6 names resolve independently");
            // Simulate snapshots still published by an earlier running plugin.
            var channels = (System.Collections.Concurrent.ConcurrentDictionary<int, object[]>)
                AppDomain.CurrentDomain.GetData("RsiTide.Sync.Transport.v1")!;
            lock (channels) channels[96] = [channels[96][0], channels[96][1], channels[96][2]];
            Check(SignalChannel.ReadAutomatic("#GCZ6@COMEX").Channel == 96,
                "root alias matching also reads legacy transport entries without metadata");
            SignalChannel.Publish(96, owner, new("GCZ6", "COMEX", [], "", 1));
            Check(SignalChannel.ReadAutomatic("GCG7@COMEX").Json.Length == 0 &&
                SignalChannel.ReadAutomatic("GCZ6@COMEX").Channel == 96,
                "explicit dated publisher never leaks into a different month");
            SignalChannel.Publish(97, other, new("GCG7", "COMEX", [], "", 1));
            Check(JsonSerializer.Deserialize<SyncSnapshot>(SignalChannel.ReadAutomatic("GC").Json)!.Error.Contains("多个"),
                "root-only receiver refuses to guess when different dated sources exist");
        }
        finally { SignalChannel.Release(96, owner); SignalChannel.Release(97, other); }
    }
    private static void AutomaticMatching()
    {
        var sourceFeed = new Feed(180, 5, "GC", tradingInstrument: "MGC");
        var followerFeed = new Feed(900, 1, "GC", tradingInstrument: "MGC");
        using var follower = followerFeed.Create(123, SyncMode.Follower, automatic: true);
        Replay(follower);
        followerFeed.Render(follower);
        Check(follower.SyncStatus.Contains("等待") && followerFeed.RenderPrices.Count == 0,
            "automatic follower waits when opened before source");
        using var source = sourceFeed.Create(456, SyncMode.Publisher, automatic: true);
        Replay(source);
        source.DisplayBars = 20;
        sourceFeed.Render(source);
        followerFeed.Render(follower);
        Check(source.AutomaticSync && follower.AutomaticSync && follower.SyncStatus.Contains("自动同步") &&
            followerFeed.RenderPrices.SequenceEqual(sourceFeed.RenderPrices) && sourceFeed.RenderPrices.Count > 0,
            "auto matching uses GC candle instrument, ignoring MGC cross-trading and saved legacy numbers");
        var automaticRead = SignalChannel.ReadAutomatic();
        Check(automaticRead.Channel < 0 && JsonSerializer.Deserialize<SyncSnapshot>(automaticRead.Json)!.SourceDisplayBars == 20,
            "automatic publisher uses unique internal channel and preserves source display cap");
        var revision = automaticRead.Revision;
        source.SyncNumber = 789;
        Check(SignalChannel.ReadAutomatic().Revision == revision, "restored legacy number does not disturb automatic publisher");
        Check(System.ComponentModel.TypeDescriptor.GetProperties(source)[nameof(source.SyncNumber)]?.IsBrowsable != true &&
            System.ComponentModel.TypeDescriptor.GetProperties(new RsiTideHeatmapSettings())[nameof(RsiTideHeatmapSettings.SyncNumber)]?.IsBrowsable != true,
            "chart and heatmap hide manual sync number in settings");
        Check(new RsiTideHeatmapSettings().WorkMode.Contains("按行情品种自动连接") && new RsiTideHeatmapSettings().ReceiverVersion == "1.5.3",
            "heatmap settings identify automatic follow mode and installed receiver version");

        var drawings = new OFT.Rendering.Heatmap.Drawing.HeatmapDrawingObjectCollection();
        drawings.Add(new OFT.Rendering.Heatmap.Drawing.Objects.HeatmapTextLabel { Id = "user-auto-note" });
        drawings.Add(new OFT.Rendering.Heatmap.Drawing.Objects.HeatmapTextLabel { Id = "rsitide.sync.1.old" });
        var targetSymbol = "GCZ6@COMEX";
        var overlay = new RsiTide.Sync.Heatmap.NativeHeatmapOverlay(_ => new("5118", targetSymbol, drawings));
        var heatmap = new RsiTideHeatmap(overlay);
        ((IHeatmapIndicator)heatmap).ConfigureAsync(new RsiTideHeatmapSettings(), default).GetAwaiter().GetResult();
        var context = Mock<IHeatmapIndicatorContext>(n => n == "get_InstrumentId" ? "5118" : null);
        ((IHeatmapIndicator)heatmap).OnStateResetNotificationAsync(context,
            Mock<IHeatmapIndicatorRuntime>(_ => null), default).GetAwaiter().GetResult();
        void Tick() => heatmap.ProcessTimerAsync(new HeatmapIndicatorTimerTick { TimestampNanos = 0 }, default).GetAwaiter().GetResult();
        Tick(); // First callback resolves the heatmap's real symbol from its numeric host ID.
        Tick();
        Check(heatmap.SyncStatus.Contains("自动同步") && drawings.Count == sourceFeed.RenderPrices.Count + 1 &&
            drawings.FindById("rsitide.sync.1.old") is null && drawings.FindById("user-auto-note") is not null,
            "native heatmap GCZ6 discovers classic GC across assemblies, applies source cap and retires old markers");
        var settingsAfterMatch = (RsiTideHeatmapSettings)typeof(HeatmapIndicator<RsiTideHeatmapSettings>)
            .GetProperty("Settings", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(heatmap)!;
        Check(settingsAfterMatch.TargetInstrument == "GCZ6@COMEX" && settingsAfterMatch.ConnectionStatus.Contains("主图 GC"),
            "heatmap settings report actual dated target and connected root source");
        source.DisplayBars = 5;
        sourceFeed.Render(source);
        Tick();
        Check(drawings.Count == sourceFeed.RenderPrices.Count + 1, "automatic heatmap obeys live source window changes");

        var esFeed = new Feed(180, 5, "ES");
        using var esSource = esFeed.Create(456, SyncMode.Publisher, automatic: true);
        Replay(esSource);
        esSource.DisplayBars = 7;
        esFeed.Render(esSource);
        using var esFollower = esFeed.Create(123, SyncMode.Follower, automatic: true);
        Replay(esFollower);
        esFeed.Render(esFollower);
        var esMarks = JsonSerializer.Deserialize<SyncSnapshot>(SignalChannel.ReadAutomatic("ES").Json)!.Marks;
        Check(esFollower.SyncStatus.Contains("主图 ES") && esMarks.Length > 0 && esFeed.RenderPrices.SequenceEqual(esMarks.Select(m => m.Price)),
            "second instrument follower automatically finds its own calculation chart");
        followerFeed.Render(follower);
        Tick();
        Check(follower.SyncStatus.Contains("主图 GC") && followerFeed.RenderPrices.SequenceEqual(sourceFeed.RenderPrices) &&
            heatmap.SyncStatus.Contains("主图 GC") && drawings.Count == sourceFeed.RenderPrices.Count + 1,
            "different instrument publisher never blocks or changes GC chart and heatmap");
        var gcRevision = SignalChannel.ReadAutomatic("GC").Revision;
        esSource.DisplayBars = 3;
        Check(SignalChannel.ReadAutomatic("GC").Revision == gcRevision, "unrelated source changes do not invalidate matched source revision");
        Check(SignalChannel.ReadAutomatic("NQ").Json.Length == 0 && SignalChannel.ReadAutomatic("MGC").Json.Length == 0 &&
            SignalChannel.ReadAutomatic("GCZ6").Channel == SignalChannel.ReadAutomatic("GC").Channel,
            "missing or micro instruments never match GC while dated GC resolves its root");

        targetSymbol = "ESZ6@CME";
        ((IHeatmapIndicator)heatmap).OnStateResetNotificationAsync(context,
            Mock<IHeatmapIndicatorRuntime>(_ => null), default).GetAwaiter().GetResult();
        Tick();
        Check(drawings.Count == 1, "heatmap contract switch clears old instrument marks before choosing new source");
        Tick();
        Check(heatmap.SyncStatus.Contains("主图 ES") && drawings.Count == JsonSerializer.Deserialize<SyncSnapshot>(SignalChannel.ReadAutomatic("ES").Json)!.Marks.Length + 1,
            "heatmap contract switch automatically follows ES without numeric identifier");
        targetSymbol = "GCZ6@COMEX";
        ((IHeatmapIndicator)heatmap).OnStateResetNotificationAsync(context,
            Mock<IHeatmapIndicatorRuntime>(_ => null), default).GetAwaiter().GetResult();
        Tick(); Tick();

        using var second = sourceFeed.Create(456, SyncMode.Publisher, automatic: true);
        Replay(second);
        followerFeed.Render(follower);
        Tick();
        Check(follower.SyncStatus.Contains("多个") && followerFeed.RenderPrices.Count == 0 &&
            heatmap.SyncStatus.Contains("多个") && drawings.Count == 1,
            "duplicate same-instrument publishers clear receivers and explain ambiguity");
        esFeed.Render(esFollower);
        Check(esFollower.SyncStatus.Contains("跟随中") && esFeed.RenderPrices.Count > 0,
            "duplicate GC sources do not interrupt unrelated ES follower");
        second.Mode = SyncMode.Follower;
        followerFeed.Render(follower);
        Tick();
        Check(follower.SyncStatus.Contains("跟随中") && followerFeed.RenderPrices.SequenceEqual(sourceFeed.RenderPrices) &&
            drawings.Count == sourceFeed.RenderPrices.Count + 1, "changing extra source to follower automatically reconnects receivers");

        // A legacy/manual source must also be discovered, and counts as a second source.
        var legacyOwner = new object();
        SignalChannel.Claim(333, legacyOwner);
        SignalChannel.Publish(333, legacyOwner, new("GC", "", [], "", 1));
        Tick();
        Check(heatmap.SyncStatus.Contains("多个") && drawings.Count == 1, "legacy source is not silently ignored during auto discovery");
        source.Dispose();
        Tick();
        Check(heatmap.SyncStatus.Contains("跟随中"), "auto discovery follows a unique legacy publisher");
        SignalChannel.Release(333, legacyOwner);
        followerFeed.Render(follower);
        Tick();
        Check(follower.SyncStatus.Contains("断开") && heatmap.SyncStatus.Contains("断开") && drawings.Count == 1,
            "all sources closed clears automatic receivers");

        using var replacement = sourceFeed.Create(111, SyncMode.Publisher, automatic: true);
        Replay(replacement);
        Tick();
        Check(heatmap.SyncStatus.Contains("跟随中") && drawings.Count > 1, "new calculation chart is discovered without receiver reconfiguration");
        heatmap.DisposeAsync(default).GetAwaiter().GetResult();
        Check(drawings.Count == 1, "automatic receiver disposal preserves user annotation");
    }
    private static void HeatmapPublisherWindow()
    {
        var feed = new Feed(180, 5);
        using var source = feed.Create(92, SyncMode.Publisher);
        source.DisplayBars = 0;
        Replay(source);
        var full = Read(92).Marks;
        source.DisplayBars = 20;
        var drawings = new OFT.Rendering.Heatmap.Drawing.HeatmapDrawingObjectCollection();
        var overlay = new RsiTide.Sync.Heatmap.NativeHeatmapOverlay(_ =>
            new RsiTide.Sync.Heatmap.HeatmapOverlayTarget("5118", "MGC@TESTEX", drawings));
        var indicator = new RsiTideHeatmap(overlay);
        var settings = new RsiTideHeatmapSettings { AutomaticSync = false, SyncNumber = 92 }; // Default receiver limit: 100.
        ((IHeatmapIndicator)indicator).ConfigureAsync(settings, default).GetAwaiter().GetResult();
        var context = Mock<IHeatmapIndicatorContext>(n => n == "get_InstrumentId" ? "5118" : null);
        ((IHeatmapIndicator)indicator).OnStateResetNotificationAsync(context,
            Mock<IHeatmapIndicatorRuntime>(_ => null), default).GetAwaiter().GetResult();
        void Tick() => indicator.ProcessTimerAsync(new HeatmapIndicatorTimerTick { TimestampNanos = 0 }, default).GetAwaiter().GetResult();
        void Verify(int firstBar, string message)
        {
            Tick();
            var wanted = full.Where(m => m.SourceBar >= firstBar).Select(m => $"rsitide.sync.92.{m.SourceBar}.{m.Kind}");
            Check(drawings.GetSnapshot().Select(d => d.Id).SequenceEqual(wanted), message);
        }
        Verify(160, "real five-minute publisher 20 bounds native heatmap default 100");
        settings.DisplayBars = 0;
        ((IHeatmapIndicator)indicator).ConfigureAsync(settings, default).GetAwaiter().GetResult();
        Verify(160, "native heatmap unlimited cannot exceed publisher 20");
        settings.DisplayBars = 10;
        ((IHeatmapIndicator)indicator).ConfigureAsync(settings, default).GetAwaiter().GetResult();
        Verify(170, "native heatmap can narrow publisher 20 to 10");
        settings.DisplayBars = 100;
        ((IHeatmapIndicator)indicator).ConfigureAsync(settings, default).GetAwaiter().GetResult();
        source.DisplayBars = 5;
        Verify(175, "shrinking publisher immediately removes old native objects without a new candle");
        source.DisplayBars = 40;
        Verify(140, "expanding publisher restores native history without recalculation");
        source.DisplayBars = 0;
        Verify(80, "unlimited publisher respects native receiver 100");
        settings.DisplayBars = 0;
        ((IHeatmapIndicator)indicator).ConfigureAsync(settings, default).GetAwaiter().GetResult();
        Verify(0, "both unlimited restore complete native history");
        // Protocol range also protects receivers if an external snapshot contains full history.
        var capped = new SyncSnapshot("TEST", "", full, "", 180, 20);
        Check(SignalMapping.FirstDisplayedMark(capped, 100) == SignalMapping.FirstDisplayedMark(capped, 0) &&
            full.Skip(SignalMapping.FirstDisplayedMark(capped, 100)).All(m => m.SourceBar >= 160),
            "receiver mapping honors source cap with untrimmed snapshots");
        indicator.DisposeAsync(default).GetAwaiter().GetResult();
    }
    private static void QueuedHeatmapUpdates()
    {
        var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        var drawings = new OFT.Rendering.Heatmap.Drawing.HeatmapDrawingObjectCollection();
        var userDrawing = new OFT.Rendering.Heatmap.Drawing.Objects.HeatmapTextLabel { Id = "queue-user" };
        drawings.Add(userDrawing);
        var context = Mock<IHeatmapIndicatorContext>(n => n == "get_InstrumentId" ? "5118" : null);
        var overlay = new RsiTide.Sync.Heatmap.NativeHeatmapOverlay(_ => new("5118", "MGC@NYMEX_Com", drawings));
        var mark = new RsiTide.Sync.Heatmap.SyncMark(0, Start.Ticks, 100, 0);
        var first = new RsiTide.Sync.Heatmap.SyncSnapshot("GC", "", [mark], "", 1);
        var newest = first with { Marks = [mark with { Price = 101 }] };
        var settings = new RsiTideHeatmapSettings { AutomaticSync = false, SyncNumber = 95 };
        var submit = Task.Run(() =>
        {
            overlay.UpdateAsync(context, first, settings, true, default).GetAwaiter().GetResult();
            overlay.UpdateAsync(context, newest, settings, false, default).GetAwaiter().GetResult();
        });
        Check(submit.Wait(TimeSpan.FromSeconds(2)), "heatmap callback returns while UI is not pumping");
        Check(drawings.Count == 1, "background submission does not mutate native drawing objects");
        void Pump()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
        Pump();
        Check(drawings.FindById("rsitide.sync.95.0.0") is OFT.Rendering.Heatmap.Drawing.Objects.HeatmapTextLabel { Point.Price: 101 },
            "coalesced UI update paints only the newest snapshot");
        Check(overlay.IsBound && overlay.HasPendingResult, "UI result is published back to the next serialized SDK callback");
        var result = Task.Run(() => overlay.UpdateAsync(context, newest, settings, false, default).GetAwaiter().GetResult()).Result;
        Check(result.Changed && result.Bound && !overlay.HasPendingResult, "SDK callback consumes queued UI result without waiting");
        var dispose = Task.Run(() => overlay.DisposeAsync().GetAwaiter().GetResult());
        Check(dispose.Wait(TimeSpan.FromSeconds(2)), "indicator disposal does not wait for blocked UI thread");
        Pump();
        Check(drawings.Count == 1 && drawings.FindById("queue-user") == userDrawing, "queued cleanup preserves user drawings");
        app.Shutdown();
    }
    private static void HeatmapDiscovery()
    {
        // Exercise the installed platform's real discovery/validation, not only the SDK base class.
        var discovery = new OFT.Platform.ViewModels.Heatmap.HeatmapIndicatorTypeDiscovery();
        discovery.RegisterType(typeof(LegacyHeatmapFixture));
        discovery.RegisterType(typeof(LegacyOverlayFixture));
        var assembly = typeof(RsiTideHeatmap).Assembly;
        Check(assembly.GetName().Name!.StartsWith("ATAS.Indicators", StringComparison.Ordinal), "receiver passes installed heatmap assembly scan filter");
        var result = discovery.Discover([assembly]);
        Check(result.Any(t => t.TypeId == "rsitide.auto-overlay" && t.DisplayName == "RSI Tide Sync Auto（热图自动同步）"), "real platform catalog lists new overlay independently of legacy ID");
        Check(result.Any(t => t.TypeId == "rsitide.sync"), "new overlay registers even while old four-panel ID is cached");
        Check(result.Any(t => t.TypeId == "rsitide.signal-overlay") &&
            discovery.FindByTypeId("rsitide.auto-overlay")!.IndicatorType == typeof(RsiTideHeatmap),
            "automatic receiver registers while old numeric Overlay ID remains cached in real platform catalog");
        Check(discovery.LastValidationResults.All(r => r.Issues.All(i => i.Severity != OFT.Platform.ViewModels.Heatmap.HeatmapIndicatorValidationSeverity.Error)),
            "real platform discovery has no registration errors");
        var source = new SyncSnapshot("GC", "", [], "");
        Check(SignalMapping.MatchesHeatmap(source, "GC@NYMEX_Com"), "classic GC matches heatmap venue qualifier");
        Check(!SignalMapping.MatchesHeatmap(source with { Instrument = "GCZ6" }, "GCG7@NYMEX_Com"), "different contract months stay blocked");
        Check(!SignalMapping.MatchesHeatmap(source with { Instrument = "GC@VENUE1" }, "GC@VENUE2"), "different explicit venues stay blocked");
        var settings = new OFT.Platform.Settings.Heatmap.HeatmapIndicatorHostSettings();
        settings.Indicators.Add(new() { InstanceId = "old", TypeId = "rsitide.sync" });
        settings.Indicators.Add(new() { InstanceId = "old-overlay", TypeId = "rsitide.signal-overlay" });
        settings.Indicators.Add(new() { InstanceId = "new", TypeId = "rsitide.auto-overlay" });
        settings.Indicators.Add(new() { InstanceId = "other", TypeId = "vendor.other" });
        var removed = RsiTide.Sync.Heatmap.LegacyHeatmapMigration.Remove(settings);
        Check(removed.SequenceEqual(["old", "old-overlay"]) && settings.Indicators.Select(i => i.InstanceId).SequenceEqual(["new", "other"]),
            "migration removes both obsolete receivers and preserves auto receiver and unrelated indicators");
    }
    private static void Replay(RsiTideSyncIndicator indicator)
    {
        Call(indicator, "OnRecalculate");
        for (var bar = 0; bar < indicator.CurrentBar; bar++) Call(indicator, "OnCalculate", bar, 999999m);
        Call(indicator, "OnFinishRecalculate");
    }
    private static void Check(bool ok, string message) { _checks++; if (!ok) throw new Exception(message); }
    private static T Get<T>(object target, string field) => (T)target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    private static void Set(object target, string property, object value) => target.GetType().GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(target, value);
    private static void Call(object target, string method, params object[] args)
    {
        try { target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args); }
        catch (TargetInvocationException e) { throw e.InnerException ?? e; }
    }
    private static T Mock<T>(Func<string, object?> handler) where T : class => Mock<T>((name, _) => handler(name));
    private static T Mock<T>(Func<string, object?[]?, object?> handler) where T : class
    {
        var result = DispatchProxy.Create<T, TestProxy>();
        ((TestProxy)(object)result).Handler = handler;
        return result;
    }

    private sealed class Feed
    {
        public readonly List<IndicatorCandle> Candles;
        public readonly List<decimal> RenderPrices = new();
        public readonly List<string> Alerts = new();
        private readonly IIndicatorDataProvider _provider;
        private readonly CandlePartSeries _series;
        public Feed(int count, int minutes, string instrument = "TEST", string? tradingInstrument = null)
        {
            Candles = Enumerable.Range(0, count).Select(i => Candle(i, minutes)).ToList();
            _series = new CandlePartSeries(Mock<ICandleCreator>(n => n == "get_Candles" ? Candles : null), DataSeriesType.Close);
            var region = new Rectangle(0, 0, 1660, 800);
            var container = Mock<IChartContainer>((n, args) => n switch
            {
                "get_FirstVisibleBarNumber" => 0, "get_LastVisibleBarNumber" => Candles.Count - 1,
                "get_TotalBars" => Candles.Count, "get_Region" => region, "get_BarsWidth" => 40m,
                "get_Step" => .01m, "GetXByBar" => 25 + (int)args![0]! * 40,
                "GetYByPrice" => CapturePrice((decimal)args![0]!), _ => null
            });
            var chart = Mock<IChart>(n => n switch { "get_ChartContainer" or "get_PriceChartContainer" => container, "get_DpiX" or "get_DpiY" => 96m, _ => null });
            var info = Mock<IInstrumentInfo>(n => n switch { "get_Instrument" => instrument, "get_Exchange" => "TESTEX", "get_TickSize" => .01m, _ => null });
            var tradingSecurity = new ATAS.DataFeedsCore.Security { SecurityId = tradingInstrument ?? instrument,
                Code = tradingInstrument ?? instrument, Instrument = tradingInstrument ?? instrument };
            var tradingManager = Mock<ITradingManager>(n => n == "get_Security" ? tradingSecurity : null);
            _provider = Mock<IIndicatorDataProvider>((n, args) => n switch
            {
                "get_ChartInfo" => chart, "get_InstrumentInfo" => info,
                "get_TradingManager" => tradingManager,
                "get_CandlesDataSeries" => new ObservableCollection<CandlePartSeries> { _series },
                "get_Panels" => new ObservableCollection<string> { IndicatorDataProvider.CandlesPanel },
                "AddAlert" => CaptureAlert(args), _ => null
            });
        }
        private int CapturePrice(decimal price) { RenderPrices.Add(price); return (int)(600 - (price - 94) * 35); }
        private object? CaptureAlert(object?[]? args) { Alerts.Add((string)args![2]!); return null; }
        public RsiTideSyncIndicator Create(int channel, SyncMode mode, bool automatic = false)
        {
            var result = new RsiTideSyncIndicator();
            Set(result, "DataProvider", _provider);
            Set(result, "SourceDataSeries", _series);
            result.AutomaticSync = automatic;
            result.SyncNumber = channel;
            result.Mode = mode;
            return result;
        }
        public void Render(RsiTideSyncIndicator indicator, string? path = null)
        {
            RenderPrices.Clear();
            using var bitmap = new Bitmap(1660, 800);
            using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.FromArgb(22, 25, 31));
            var surface = Mock<IGDIPlusRenderSurface>(n => n switch
            {
                "get_Size" => bitmap.Size, "get_DpiXScale" or "get_DpiYScale" => 1.0,
                "get_LayoutBitmapManager" => new GDILayoutBitmapManager(), _ => null
            });
            Call(indicator, "OnRender", new GDIPlusRenderContext(bitmap, surface), DrawingLayouts.Final);
            if (path is not null) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); bitmap.Save(path); }
        }
        public static IndicatorCandle Candle(int bar, int minutes, double? price = null)
        {
            var close = (int)Math.Round((price ?? (100 + 6 * Math.Sin(bar * minutes * .19) + 2 * Math.Cos(bar * minutes * .61))) * 100);
            var candle = Mock<IIntCandle>(n => n switch
            {
                "get_Open" or "get_Close" => close, "get_High" => close + 35, "get_Low" => close - 35,
                "get_BeginTime" => Start.AddMinutes(bar * minutes),
                "get_LastTime" => Start.AddMinutes((bar + 1) * minutes).AddTicks(-1), _ => null
            });
            return new IndicatorCandle(Mock<ISupportedPriceInfo>(_ => null), candle, .01m);
        }
    }
}

public class TestProxy : DispatchProxy
{
    public Func<string, object?[]?, object?> Handler { get; set; } = null!;
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        var result = Handler(method!.Name, args);
        if (result is not null || method.ReturnType == typeof(void)) return result;
        return method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;
    }
}







public sealed class LegacyHeatmapFixtureSettings { public int Version { get; set; } = 1; }
[HeatmapIndicator("rsitide.sync", DisplayName="Legacy four-panel fixture")]
public sealed class LegacyHeatmapFixture : HeatmapIndicator<LegacyHeatmapFixtureSettings>, IHeatmapTimerConsumer
{
    private static readonly HeatmapIndicatorDescriptor Definition;
    static LegacyHeatmapFixture()
    {
        var builder=Describe<LegacyHeatmapFixture>();
        for(var i=0;i<4;i++) builder.SubPanelScalar("legacy"+i,"Legacy"+i).Series("values"+i,HeatmapIndicatorSeriesRole.Scalar,HeatmapIndicatorValueKind.Scalar);
        Definition=builder.Done();
    }
    public override HeatmapIndicatorDescriptor Descriptor => Definition;
    public ValueTask ProcessTimerAsync(HeatmapIndicatorTimerTick tick,CancellationToken ct) => ValueTask.CompletedTask;
}

[HeatmapIndicator("rsitide.signal-overlay", DisplayName = "Legacy Overlay fixture")]
public sealed class LegacyOverlayFixture : HeatmapIndicator<LegacyHeatmapFixtureSettings>, IHeatmapTimerConsumer
{
    private static readonly HeatmapIndicatorDescriptor Definition;
    static LegacyOverlayFixture()
    {
        var builder = Describe<LegacyOverlayFixture>();
        builder.PriceLine("legacy-overlay", "Legacy Overlay").Series("anchor", HeatmapIndicatorSeriesRole.Price, HeatmapIndicatorValueKind.Price);
        Definition = builder.Done();
    }
    public override HeatmapIndicatorDescriptor Descriptor => Definition;
    public ValueTask ProcessTimerAsync(HeatmapIndicatorTimerTick tick, CancellationToken ct) => ValueTask.CompletedTask;
}
