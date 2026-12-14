using System.Text.Json;
using System.Net;
static class Report
{
    public static void Write(Sample[] samples, List<object> metrics, object config, double elapsed)
    {
        var folder = "reports/" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        Directory.CreateDirectory(folder);
        var groups = samples.GroupBy(r => (r.Phase, r.Route)).Select(g =>
        {
            var times = g.Select(r => r.Rtt).Order().ToArray();
            double P(double q) => Math.Round(times[(int)Math.Ceiling(times.Length * q) - 1], 2);
            return new
            {
                g.Key.Phase,
                g.Key.Route,
                count = times.Length,
                accepted = g.Count(r => r.Status == 200),
                alreadyClosed = g.Count(r => r.Closed),
                unexpected = g.Count(r => r.Status != 200 && !r.Closed),
                p50 = P(.50),
                p95 = P(.95),
                p99 = P(.99),
                queueMax = Math.Round(g.Max(r => r.Queue), 2),
                codes = g.GroupBy(r => r.Status).ToDictionary(r => r.Key, r => r.Count())
            };
        }).ToArray();
        var achieved = samples.Count(r => r.Phase == "stress" && r.Route == "orders" && r.Status == 200) / elapsed;
        var json = JsonSerializer.Serialize(new { config, achieved, groups, metrics }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(folder + "/report.json", json);
        File.WriteAllLines(folder + "/samples.csv", new[] { "phase,route,status,start_ms,rtt_ms,queue_ms,already_closed" }.Concat(samples.Select(r => $"{r.Phase},{r.Route},{r.Status},{r.Start:F2},{r.Rtt:F2},{r.Queue:F2},{r.Closed}")));
        var bars = string.Join("", groups.Select(g => $"<p>{g.Phase} · {g.Route} · {g.accepted}/{g.count} accepted<br><meter min='0' max='{groups.Max(x => x.p95)}' value='{g.p95}'></meter> {g.p95} ms</p>"));
        File.WriteAllText(folder + "/index.html", "<!doctype html><meta charset=utf-8><title>Novčić load report</title><style>body{max-width:850px;margin:3em auto;background:#f6f8f2;color:#203c2d;font:16px system-ui}meter{width:70%}pre{padding:20px;background:white;overflow:auto}</style><h1>Novčić · RTT p95</h1>" + bars + "<h2>Run data</h2><p>RTT and queue in ms. Server histograms in seconds. -1 means unavailable.</p><pre>" + WebUtility.HtmlEncode(json) + "</pre>");
        Console.WriteLine($"{folder}: {achieved:F2} accepted orders/s");
        foreach (var item in groups) Console.WriteLine(JsonSerializer.Serialize(item));
    }
}
