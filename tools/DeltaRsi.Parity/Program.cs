using System.Globalization;
using System.Text;
using DeltaRsi.Core;

if (args.Length == 0)
{
    Console.Error.WriteLine("Usage: dotnet run --project tools/DeltaRsi.Parity -- export.csv [absoluteTolerance]");
    return 2;
}
var tolerance = args.Length > 1 ? double.Parse(args[1], CultureInfo.InvariantCulture) : 1e-8;
if (!double.IsFinite(tolerance) || tolerance < 0) throw new ArgumentException("Invalid tolerance.");
var rows = ReadCsv(File.ReadAllText(args[0]));
if (rows.Count < 2) throw new ArgumentException("CSV is empty.");
var header = rows[0];
int Column(string name)
{
    var matches = Enumerable.Range(0, header.Length).Where(i =>
        header[i].Trim().Equals(name, StringComparison.OrdinalIgnoreCase)
        || header[i].Trim().EndsWith(": " + name, StringComparison.OrdinalIgnoreCase)).ToArray();
    if (matches.Length != 1) throw new ArgumentException($"Expected one '{name}' column; found {matches.Length}. Use tools/TradingViewParity.pine.");
    return matches[0];
}
double Number(string[] row, string name)
{
    var text = row[Column(name)].Trim();
    return text.Length == 0 || text.Equals("NaN", StringComparison.OrdinalIgnoreCase) || text == "n/a"
        ? double.NaN : double.Parse(text, CultureInfo.InvariantCulture);
}
var first = rows[1];
var settings = new DeltaRsiSettings
{
    Degree = (int)Number(first, "Parity Order"),
    RsiLength = (int)Number(first, "Parity RSI Length"),
    Window = (int)Number(first, "Parity Window"),
    SignalLength = (int)Number(first, "Parity Signal Length"),
    UseRmse = Number(first, "Parity Use RMSE") == 1,
    RmseThresholdPercent = Number(first, "Parity RMSE Threshold Percent"),
    BuyCondition = (SignalCondition)(int)Number(first, "Parity Buy Mode"),
    SellCondition = (SignalCondition)(int)Number(first, "Parity Sell Mode"),
    ExitCondition = (SignalCondition)(int)Number(first, "Parity Exit Mode")
};
if (settings.ValidationError.Length != 0) throw new ArgumentException(settings.ValidationError);
var engine = new DeltaRsiEngine(settings);
var failures = 0;
var maxErrors = new Dictionary<string, double>();
var modeNames = new[] { "RSI", "D-RSI", "Signal", "NRMSE" };
var firstNaMismatches = new Dictionary<string, int>();
for (var index = 1; index < rows.Count; index++)
{
    var row = rows[index];
    if (row.Length != header.Length) throw new ArgumentException($"Malformed CSV row {index + 1}.");
    var bar = index - 1;
    if (Number(row, "Parity Bar Index") != bar)
        throw new ArgumentException("Export must start at Pine bar_index=0 and contain every bar. Cropped history cannot reproduce recursive RSI/EMA initialization.");
    var result = engine.Calculate(bar, Number(row, "Parity Close"));
    double[] actualValues = [result.Rsi, result.Drsi, result.SignalLine, result.NormalizedRmse];
    for (var field = 0; field < modeNames.Length; field++)
    {
        var name = modeNames[field];
        var expected = Number(row, "Parity " + name);
        var actual = actualValues[field];
        var naMismatch = double.IsNaN(expected) != double.IsNaN(actual);
        if (naMismatch)
        {
            firstNaMismatches.TryAdd(name, bar);
            Fail($"bar {bar} {name}: expected {expected:R}, actual {actual:R} (NA mismatch)");
        }
        else if (!double.IsNaN(expected))
        {
            var error = Math.Abs(expected - actual);
            maxErrors[name] = Math.Max(maxErrors.GetValueOrDefault(name), error);
            if (error > tolerance) Fail($"bar {bar} {name}: expected {expected:R}, actual {actual:R}, error {error:R}");
        }
    }
    bool[] signals = [result.Signals.Long, result.Signals.Short, result.Signals.ExitLong, result.Signals.ExitShort];
    string[] signalNames = ["Long", "Short", "Exit Long", "Exit Short"];
    for (var i = 0; i < signals.Length; i++)
        if (signals[i] != (Number(row, "Parity " + signalNames[i]) == 1))
            Fail($"bar {bar} {signalNames[i]} mismatch");
    void Fail(string message)
    {
        failures++;
        if (failures <= 15) Console.Error.WriteLine(message);
    }
}
Console.WriteLine($"Bars: {rows.Count - 1}; mismatches: {failures}; absolute tolerance: {tolerance:R}");
foreach (var item in maxErrors) Console.WriteLine($"Max {item.Key} error: {item.Value:R}");
foreach (var item in firstNaMismatches) Console.WriteLine($"First {item.Key} NA mismatch: bar {item.Value}");
Console.WriteLine(failures == 0 ? "PASS: reference CSV parity." : "FAIL: reference CSV parity; inspect initialization, inputs and rounding.");
return failures == 0 ? 0 : 1;

static List<string[]> ReadCsv(string content)
{
    var rows = new List<string[]>();
    var fields = new List<string>();
    var value = new StringBuilder();
    var quoted = false;
    content = content.TrimStart('\uFEFF');
    for (var i = 0; i < content.Length; i++)
    {
        var c = content[i];
        if (c == '"')
        {
            if (quoted && i + 1 < content.Length && content[i + 1] == '"') { value.Append('"'); i++; }
            else quoted = !quoted;
        }
        else if (c == ',' && !quoted) { fields.Add(value.ToString()); value.Clear(); }
        else if ((c == '\n' || c == '\r') && !quoted)
        {
            if (c == '\r' && i + 1 < content.Length && content[i + 1] == '\n') i++;
            fields.Add(value.ToString()); value.Clear();
            if (fields.Any(f => f.Length > 0)) rows.Add(fields.ToArray());
            fields.Clear();
        }
        else value.Append(c);
    }
    if (quoted) throw new ArgumentException("Unclosed CSV quote.");
    if (value.Length > 0 || fields.Count > 0) { fields.Add(value.ToString()); rows.Add(fields.ToArray()); }
    return rows;
}
