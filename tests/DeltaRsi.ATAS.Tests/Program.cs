using System.Collections.ObjectModel;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Runtime.InteropServices;
using ATAS.Indicators;
using DeltaRsi.ATAS;
using DeltaRsi.Core;
using Rendering.GDIPlus.Context;
using Rendering.GDIPlus.Control;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var atas = Environment.GetEnvironmentVariable("ATAS_DIRECTORY") ?? @"C:\Program Files (x86)\ATAS Platform";
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            var path = Path.Combine(atas, name.Name + ".dll");
            return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
        };
        Run(args.Length > 0 ? args[0] : Path.GetFullPath("artifacts/test-results/atas-render.png"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string preview)
    {
        var checks = 0;
        void Check(bool condition, string message)
        {
            checks++;
            if (!condition) throw new Exception(message);
        }
        const int count = 180;
        const int visibleFrom = 90;
        var candles = new List<IndicatorCandle>();
        var tick = .01m;
        for (var bar = 0; bar < count; bar++)
        {
            var close = (int)Math.Round((100 + 6 * Math.Sin(bar * .19) + 2 * Math.Cos(bar * .61)) / (double)tick);
            var candle = Mock<IIntCandle>(name => name switch
            {
                "get_Open" => close - 10, "get_Close" => close,
                "get_High" => close + 35, "get_Low" => close - 35,
                "get_BeginTime" or "get_LastTime" => new DateTime(2026, 10, 14).AddMinutes(bar),
                _ => null
            });
            candles.Add(new IndicatorCandle(Mock<ISupportedPriceInfo>(_ => null), candle, tick));
        }
        var creator = Mock<ICandleCreator>(name => name == "get_Candles" ? candles : null);
        var instrument = Mock<IInstrumentInfo>(name => name switch
        {
            "get_Instrument" => "TEST", "get_TickSize" => tick, _ => null
        });
        var region = new Rectangle(0, 0, 1660, 800);
        int PriceY(decimal price) => (int)(600 - (price - 94) * 35);
        var container = Mock<IChartContainer>((name, values) => name switch
        {
            "get_FirstVisibleBarNumber" => visibleFrom,
            "get_LastVisibleBarNumber" => count - 1,
            "get_TotalBars" => candles.Count,
            "get_Region" => region,
            "get_BarsWidth" => 12m,
            "get_Step" => tick,
            "GetXByBar" => 25 + ((int)values![0]! - visibleFrom) * 18,
            "GetYByPrice" => PriceY((decimal)values![0]!),
            _ => null
        });
        var chart = Mock<IChart>(name => name switch
        {
            "get_PriceChartContainer" or "get_ChartContainer" => container,
            "get_DpiX" or "get_DpiY" => 96m,
            _ => null
        });
        var candleSeries = new ObservableCollection<CandlePartSeries>
        {
            new(creator, DataSeriesType.Close)
        };
        var alerts = new List<string>();
        var dataProvider = Mock<IIndicatorDataProvider>((name, values) => name switch
        {
            "get_ChartInfo" => chart,
            "get_InstrumentInfo" => instrument,
            "get_CandlesDataSeries" => candleSeries,
            "get_Panels" => new ObservableCollection<string> { IndicatorDataProvider.CandlesPanel },
            "AddAlert" => CaptureAlert(values),
            _ => null
        });
        object? CaptureAlert(object?[]? values)
        {
            alerts.Add((string)values![2]!);
            return null;
        }

        using var indicator = new DeltaRsiIndicator();
        Check(typeof(DeltaRsiIndicator).GetCustomAttribute<System.ComponentModel.DisplayNameAttribute>()!.DisplayName == "RSI Tide", "indicator renamed RSI Tide");
        Set(indicator, "DataProvider", dataProvider);
        Set(indicator, "SourceDataSeries", candleSeries[0]);
        Check(indicator.Panel == IndicatorDataProvider.CandlesPanel && indicator.DenyToChangePanel, "overlay main price panel");
        Check(indicator.PolynomialOrder == 2 && indicator.RsiLength == 21 && indicator.Length == 21 && indicator.SignalLength == 9, "Pine default parameters");
        Check(indicator.ShowBuy && indicator.ShowSell && indicator.ShowExit && !indicator.UseRmseFilter, "Pine display/filter defaults");
        Check(indicator.DataSeries.Count == 8 && indicator.DataSeries.All(s => s.IsHidden), "hidden numeric series do not draw oscillator");
        Check(indicator.CurrentBar == count, "real ATAS source supplies bar count");
        var reference = new DeltaRsiEngine(new());
        Invoke(indicator, "OnRecalculate");
        indicator.AlertLong = indicator.AlertShort = indicator.AlertExitLong = indicator.AlertExitShort = true;
        for (var bar = 0; bar < count; bar++)
        {
            Invoke(indicator, "OnCalculate", bar, 999999m); // Must use candle.Close, not supplied source.
            var result = reference.Calculate(bar, (double)candles[bar].Close);
            var signals = result.Signals;
            Check(((ValueDataSeries)indicator.DataSeries[0])[bar] == (signals.Long ? candles[bar].Low : 0), "buy price anchor");
            Check(((ValueDataSeries)indicator.DataSeries[1])[bar] == (signals.Short ? candles[bar].High : 0), "sell price anchor");
            Check(((ValueDataSeries)indicator.DataSeries[2])[bar] == (signals.ExitLong ? candles[bar].High : 0), "exit long anchor");
            Check(((ValueDataSeries)indicator.DataSeries[3])[bar] == (signals.ExitShort ? candles[bar].Low : 0), "exit short anchor");
            if (double.IsFinite(result.Drsi))
                Check(Math.Abs((double)((ValueDataSeries)indicator.DataSeries[5])[bar] - result.Drsi) < 1e-12, "adapter numeric D-RSI");
        }
        Check(alerts.Count == 0, "no history alerts");
        Invoke(indicator, "OnFinishRecalculate");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(preview))!);
        using var image = new Bitmap(region.Width, region.Height);
        using (var graphics = Graphics.FromImage(image))
        {
            graphics.Clear(Color.FromArgb(22, 25, 31));
            using var gray = new Pen(Color.FromArgb(150, 155, 164));
            for (var bar = visibleFrom; bar < count; bar++)
            {
                var x = 25 + (bar - visibleFrom) * 18;
                graphics.DrawLine(gray, x, PriceY(candles[bar].High), x, PriceY(candles[bar].Low));
                graphics.DrawRectangle(gray, x - 4, PriceY(candles[bar].Close), 8, 4);
            }
            using var font = new Font("Arial", 13);
            graphics.DrawString("RSI Tide / real ATAS GDI render / synthetic candles", font, Brushes.White, 15, 15);
        }
        var surface = Mock<IGDIPlusRenderSurface>(name => name switch
        {
            "get_Size" => image.Size,
            "get_DpiXScale" or "get_DpiYScale" => 1.0,
            "get_LayoutBitmapManager" => new GDILayoutBitmapManager(),
            _ => null
        });
        var context = new GDIPlusRenderContext(image, surface);
        Invoke(indicator, "OnRender", context, DrawingLayouts.Final);
        image.Save(preview, System.Drawing.Imaging.ImageFormat.Png);
        var greenPixels = 0;
        var pinkPixels = 0;
        for (var x = 0; x < image.Width; x++)
        for (var y = 0; y < image.Height; y++)
        {
            var pixel = image.GetPixel(x, y);
            if (pixel.R == 0x2e && pixel.G == 0x7c && pixel.B == 0x13) greenPixels++;
            if (pixel.R == 0xbf && pixel.G == 0x21 && pixel.B == 0x7c) pinkPixels++;
        }
        Check(greenPixels > 100 && pinkPixels > 100, "production renderer draws original green/pink labels and crosses");

        // Render every shape for every independently styled signal, isolate
        // its layer so simultaneous exit/entry symbols cannot hide the pixels.
        var priceAnchors = Enumerable.Range(0, 4).Select(i => Enumerable.Range(0, count)
            .Select(bar => ((ValueDataSeries)indicator.DataSeries[i])[bar]).ToArray()).ToArray();
        string[] prefixes = ["Buy", "Sell", "ExitLong", "ExitShort"];
        Color[] customColors = [Color.DodgerBlue, Color.Orange, Color.Yellow, Color.Aqua];
        var numericBeforeStyles = Enumerable.Range(4, 4).Select(i => ((ValueDataSeries)indicator.DataSeries[i])[count - 1]).ToArray();
        using var styledImage = new Bitmap(region.Width, region.Height);
        var styledSurface = Mock<IGDIPlusRenderSurface>(name => name switch
        {
            "get_Size" => styledImage.Size,
            "get_DpiXScale" or "get_DpiYScale" => 1.0,
            "get_LayoutBitmapManager" => new GDILayoutBitmapManager(),
            _ => null
        });
        var styledContext = new GDIPlusRenderContext(styledImage, styledSurface);
        for (var group = 0; group < 4; group++)
        {
            var prefix = prefixes[group];
            var color = customColors[group];
            Set(indicator, prefix + "SignalColor", System.Windows.Media.Color.FromArgb(color.A, color.R, color.G, color.B));
            for (var layer = 0; layer < 4; layer++)
            for (var bar = 0; bar < count; bar++)
                ((ValueDataSeries)indicator.DataSeries[layer])[bar] = layer == group ? priceAnchors[layer][bar] : 0;
            foreach (var shape in Enum.GetValues<SignalShape>())
            {
                Set(indicator, prefix + "SignalShape", shape);
                var smallPixels = 0;
                foreach (var size in new[] { 6, 32 })
                {
                    Set(indicator, prefix + "SignalSize", size);
                    using (var graphics = Graphics.FromImage(styledImage)) graphics.Clear(Color.Black);
                    Invoke(indicator, "OnRender", styledContext, DrawingLayouts.Final);
                    var pixels = CountColor(styledImage, color);
                    Check(pixels > 0, $"{prefix} {shape} renders configured color at {size}px");
                    if (size == 6) smallPixels = pixels;
                    else Check(pixels > smallPixels, $"{prefix} {shape} size increases rendered coverage");
                }
            }
            Set(indicator, prefix + "SignalSize", 0);
            Check((int)typeof(DeltaRsiIndicator).GetProperty(prefix + "SignalSize")!.GetValue(indicator)! == 32, "invalid size rejected");
            Set(indicator, prefix + "SignalSize", group < 2 ? 16 : 6);
            Set(indicator, prefix + "SignalShape", group < 2 ? SignalShape.Label : SignalShape.Cross);
            Set(indicator, prefix + "SignalColor", System.Windows.Media.Color.FromRgb(
                group is 0 or 2 ? (byte)0x2e : (byte)0xbf,
                group is 0 or 2 ? (byte)0x7c : (byte)0x21,
                group is 0 or 2 ? (byte)0x13 : (byte)0x7c));
        }
        for (var layer = 0; layer < 4; layer++)
        for (var bar = 0; bar < count; bar++)
            ((ValueDataSeries)indicator.DataSeries[layer])[bar] = priceAnchors[layer][bar];
        Check(Enumerable.Range(4, 4).Select(i => ((ValueDataSeries)indicator.DataSeries[i])[count - 1]).SequenceEqual(numericBeforeStyles), "style changes leave calculation series unchanged");

        // A new final candle forces a long zero-crossing; hidden Buy must still alert.
        indicator.ShowBuy = false;
        indicator.ShowSell = false;
        Invoke(indicator, "OnRecalculate");
        for (var bar = 0; bar < count; bar++) Invoke(indicator, "OnCalculate", bar, 0m);
        Invoke(indicator, "OnFinishRecalculate");
        var longBar = -1;
        for (var bar = count; bar < count + 100; bar++)
        {
            var close = (int)Math.Round((100 + 6 * Math.Sin(bar * .19) + 2 * Math.Cos(bar * .61)) / (double)tick);
            var candle = Mock<IIntCandle>(name => name switch
            {
                "get_Close" or "get_Open" => close,
                "get_High" => close + 35, "get_Low" => close - 35, _ => null
            });
            candles.Add(new IndicatorCandle(Mock<ISupportedPriceInfo>(_ => null), candle, tick));
            Invoke(indicator, "OnCalculate", bar, 0m);
            var expected = reference.Calculate(bar, (double)candles[bar].Close);
            if (!expected.Signals.Long) continue;
            longBar = bar;
            Check(((ValueDataSeries)indicator.DataSeries[0])[bar] == 0 && ((ValueDataSeries)indicator.DataSeries[2])[bar] == 0, "Buy toggle also hides exit-long");
            Check(alerts.Contains("RSI Tide: Long Signal") && alerts.Contains("RSI Tide: Exit Short"), "hidden shapes retain independent raw alerts");
            var alertCount = alerts.Count;
            for (var i = 0; i < 4; i++) Invoke(indicator, "OnCalculate", bar, 0m);
            Check(alerts.Count == alertCount, "once-per-bar alert deduplication");
            break;
        }
        Check(longBar >= count, "exercise adapter realtime long signal");
        indicator.Frequency = AlertFrequency.OncePerBarClose;
        // Use a fresh recalculation so the new alert frequency starts cleanly.
        Invoke(indicator, "OnRecalculate");
        for (var bar = 0; bar < candles.Count; bar++) Invoke(indicator, "OnCalculate", bar, 0m);
        Invoke(indicator, "OnFinishRecalculate");
        alerts.Clear();
        var closeCandle = candles[^1];
        candles.Add(closeCandle);
        Invoke(indicator, "OnCalculate", candles.Count - 1, 0m);
        Check(alerts.Contains("RSI Tide: Long Signal"), "bar-close frequency alerts previous completed signal");
        var closedCount = alerts.Count;
        Invoke(indicator, "OnCalculate", candles.Count - 1, 0m);
        Check(alerts.Count == closedCount, "bar-close alert only on new bar");
        indicator.PolynomialOrder = indicator.Length;
        Check(indicator.ConfigurationStatus != "OK", "adapter invalid dimensions exposed");
        Console.WriteLine($"PASS: {checks} ATAS integration assertions using installed platform assemblies. Preview: {preview}");
    }

    private static int CountColor(Bitmap image, Color color)
    {
        var data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
            System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var pixels = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            var count = 0;
            for (var i = 0; i < pixels.Length; i += 4)
                if (pixels[i] == color.B && pixels[i + 1] == color.G && pixels[i + 2] == color.R) count++;
            return count;
        }
        finally { image.UnlockBits(data); }
    }

    private static void Set(object target, string name, object value) =>
        target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);

    private static void Invoke(object target, string method, params object[] args)
    {
        try { target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args); }
        catch (TargetInvocationException error) { throw error.InnerException ?? error; }
    }

    private static T Mock<T>(Func<string, object?> handler) where T : class => Mock<T>((name, _) => handler(name));
    private static T Mock<T>(Func<string, object?[]?, object?> handler) where T : class
    {
        var result = DispatchProxy.Create<T, TestProxy>();
        ((TestProxy)(object)result).Handler = handler;
        return result;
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
