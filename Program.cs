using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Globalization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var keys = new HashSet<string>(StringComparer.Ordinal) {
    "--traders","--orders-per-second","--duration","--seed","--ramp","--cancel-percent","--mix","--revision"
};
for (int i = 0; i < args.Length; i += 2)
    if (i + 1 == args.Length || !keys.Remove(args[i]) || args[i + 1].StartsWith("--"))
        throw new ArgumentException("Unknown, repeated or incomplete option. See README.");
string Option(string key, string fallback) => Array.IndexOf(args, "--" + key) is var i && i >= 0 ? args[i + 1] : fallback;
int traders = int.Parse(Option("traders", "5")), rate = int.Parse(Option("orders-per-second", "1"));
string duration = Option("duration", "30s");
if (!System.Text.RegularExpressions.Regex.IsMatch(duration, "^[0-9]+[ms]$")) throw new ArgumentException("Use e.g. 30s or 2m.");
int seconds = checked(int.Parse(duration[..^1]) * (duration.EndsWith('m') ? 60 : 1));
int seed = int.Parse(Option("seed", "42")), ramp = int.Parse(Option("ramp", "0")), cancel = int.Parse(Option("cancel-percent", "10"));
string mode = Option("mix", "spot");
if (traders is < 2 or > 250 || rate is < 1 or > 100 || seconds is < 5 or > 3600 || ramp < 0 || ramp >= seconds ||
    cancel is < 0 or > 100 || mode is not ("spot" or "mixed")) throw new ArgumentException("Invalid workload. See README.");
using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
{ BaseAddress = new Uri("http://127.0.0.1:28182/api/"), Timeout = TimeSpan.FromSeconds(10) };
using var monitor = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
{ BaseAddress = new Uri("http://127.0.0.1:29090/api/v1/"), Timeout = TimeSpan.FromSeconds(5) };
var watch = new Stopwatch();
var rows = new ConcurrentBag<Sample>();
var random = new Random(seed);
var run = Guid.NewGuid().ToString("N");
var clients = new List<Actor>();
var limited = new SemaphoreSlim(48);
var phase = "setup";
var stopReason = "";
async Task<JsonElement> Send(Actor? actor, string path, object? body = null, double? scheduled = null)
{
    using var req = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, path);
    if (actor != null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", actor.Token);
    if (body != null) { req.Content = JsonContent.Create(body); req.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString()); }
    var start = watch.Elapsed.TotalMilliseconds;
    int status = 0;
    var closed = false;
    try
    {
        using var response = await http.SendAsync(req);
        status = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode)
        {
            if (phase == "setup") throw new Exception($"Setup failed at {path} ({status})");
            if (status == 400 && path.EndsWith("/cancel"))
                closed = (await response.Content.ReadAsStringAsync()).Contains("This order is no longer open.", StringComparison.Ordinal);
            return default;
        }
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    catch (Exception) when (phase != "setup") { status = 0; return default; }
    finally
    {
        if (phase != "setup") rows.Add(new(phase, path.EndsWith("/cancel") ? "cancel" : path, status,
            start, watch.Elapsed.TotalMilliseconds - start, Math.Max(0, start - (scheduled ?? start)), closed));
    }
}
async Task<double> Metric(string expr)
{
    var res = await monitor.GetFromJsonAsync<JsonElement>("query?query=" + Uri.EscapeDataString(expr));
    var series = res.GetProperty("data").GetProperty("result");
    return series.GetArrayLength() == 0 ? -1 : double.Parse(series[0].GetProperty("value")[1].GetString()!);
}
if (await Metric("sum(up{job=~\"api|matching|host\"})") != 3) throw new Exception("Monitoring is not healthy");
var products = await Send(null, "binary/market");
var prints = products.GetProperty("points");
if (prints.GetArrayLength() == 0) throw new Exception("No recent Bybit spot price. Wait for the feed.");
var price = prints[prints.GetArrayLength() - 1].GetProperty("price").GetString();
for (int i = 0; i < traders; i++) clients.Add(new Actor($"bench-{run}-{i}@example.com", Guid.NewGuid().ToString("N") + "A9"));
await Parallel.ForEachAsync(clients, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (actor, ct) =>
{

    var session = await Send(null, "auth/register", new { actor.Email, actor.Password, country = "RS" });
    actor.Set(session);
    await Send(actor, "faucet", new { });
    foreach (var asset in new[] { "BTC", "USDT" })
        await Send(actor, "transfer", new { asset, from = "Funding", to = "Unified Trading", amount = asset == "BTC" ? "10" : "500000" });
});
Console.WriteLine($"Funded {traders} traders");
async Task Place(int index, int draw, double target)
{
    await limited.WaitAsync();
    try
    {
        var actor = clients[index % traders];
        await actor.Gate.WaitAsync();
        try
        {
            if (actor.Expires < DateTime.UtcNow.AddMinutes(1))
            {
                var session = await Send(null, "auth/login", new { actor.Email, actor.Password });
                if (session.ValueKind != JsonValueKind.Object) return;
                actor.Set(session);
            }
            var side = (index % traders) % 2 == 0 ? "Buy" : "Sell";
            var instrument = mode == "mixed" && draw % 5 == 0 ? "BTC-PERP" : "BTCUSDT";
            var result = await Send(actor, "orders", new { side, type = "Limit", quantity = "0.0001", price, instrument }, target);
            if (result.TryGetPropertySafe("status", out var state) && state.GetString() == "Open" && draw % 100 < cancel)
                await Send(actor, "orders/" + result.GetProperty("id").GetString() + "/cancel", new { });
            if (index % 10 == 0) await Send(actor, "balances");
            if (mode == "mixed" && index % 50 == 0) await Send(actor, "binary", new { direction = side == "Buy" ? "Up" : "Down", stake = "1" });
        }
        finally { actor.Gate.Release(); }
    }
    finally { limited.Release(); }
}
var metrics = new List<object>();
async Task Probe()
{
    await Send(null, "health");
    try
    {
        var cpu = await Metric("100-avg(rate(node_cpu_seconds_total{mode=\"idle\"}[30s]))*100");
        var ram = await Metric("node_memory_MemAvailable_bytes");
        var p95 = await Metric("histogram_quantile(0.95,sum by(le)(rate(http_server_request_duration_seconds_bucket{job=\"api\"}[30s])))");
        var wait = await Metric("histogram_quantile(0.95,sum by(le)(rate(novcic_writer_wait_seconds_bucket[30s])))");
        lock (metrics) metrics.Add(new { phase, elapsed = watch.Elapsed.TotalSeconds, cpu, ram, p95 = double.IsFinite(p95) ? p95 : -1, wait = double.IsFinite(wait) ? wait : -1 });
        if (cpu > 85 || ram < 4e9 || await Metric("sum(up{job=~\"api|matching|host\"})") != 3) stopReason = "Resource or monitoring limit";
    }
    catch { stopReason = "Monitoring unavailable"; }
}
phase = "baseline"; watch.Start();
for (int i = 0; i < 5; i++) { await Probe(); await Task.Delay(500); }
if (stopReason != "") throw new Exception("Baseline failed: " + stopReason);
phase = "stress";
var start = watch.Elapsed.TotalMilliseconds;
var requests = new List<Task>();
using var abort = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; abort.Cancel(); };
var nextProbe = start;
int index = 0;
double due = start;
while (due < start + seconds * 1000 && stopReason == "")
{
    var now = watch.Elapsed.TotalMilliseconds;
    if (now < due) await Task.Delay(TimeSpan.FromMilliseconds(due - now));
    now = watch.Elapsed.TotalMilliseconds;
    if (now >= nextProbe)
    {
        requests.Add(Probe());
        nextProbe = now + 5000;
        var recent = rows.Where(r => r.Phase == "stress" && r.Start > now - 10000).ToList();
        if (recent.Count >= 10 && recent.Count(r => r.Status != 200 && !r.Closed) > recent.Count * .05)
            stopReason = "Elevated error rate";
        if (now - due > 2000 || requests.Count(t => !t.IsCompleted) > 100) stopReason = "Client falling behind";
        Console.WriteLine($"{(now - start) / 1000:F1}s: {rows.Count} samples");
    }
    if (abort.IsCancellationRequested) stopReason = "Operator interruption";
    if (stopReason != "") break;
    requests.Add(Place(index++, random.Next(10000), due));
    due += 1000d / (ramp == 0 ? rate : Math.Max(1, rate * Math.Min(1, (due - start + 1000) / (1000 * ramp))));
}
await Task.WhenAll(requests);
var elapsed = Math.Max(stopReason == "" ? seconds : 0, (watch.Elapsed.TotalMilliseconds - start) / 1000);
phase = "recovery";
for (int i = 0; i < 12; i++) { await Probe(); await Task.Delay(1000); }
phase = "cleanup";
await Parallel.ForEachAsync(clients, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (actor, ct) => { await Send(actor, "cancel-all", new { }); });
Report.Write(rows.OrderBy(x => x.Start).ToArray(), metrics, new
{
    traders,
    rate,
    seconds,
    ramp,
    seed,
    cancel,
    mode,
    elapsed,
    stopReason,
    revision = Option("revision", "unknown"),
    target = "nk.ax / novcic-load",
    started = DateTime.UtcNow - watch.Elapsed
}, elapsed);
if (stopReason != "" || rows.Any(r => r.Status != 200 && !r.Closed)) Environment.ExitCode = 2;

record Sample(string Phase, string Route, int Status, double Start, double Rtt, double Queue, bool Closed);
class Actor(string email, string password)
{
    public string Email => email;
    public string Password => password;
    public string Token = "";
    public DateTime Expires;
    public SemaphoreSlim Gate = new(1);
    public void Set(JsonElement session) { Token = session.GetProperty("accessToken").GetString()!; Expires = session.GetProperty("expiresAt").GetDateTime(); }
}
static class JsonHelpers
{
    public static bool TryGetPropertySafe(this JsonElement e, string key, out JsonElement value)
    {
        value = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out value);
    }
}
