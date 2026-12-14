# Novčić load test

A standalone .NET 10 console client for the disposable Novčić deployment on nk.ax. The target is fixed to two loopback ports. The exchange, its independent Prometheus scrapes, and its on-chain demo assets live in the separate `novcic-load` project.

## Run

Use a trusted SSH host key and an operator account with permission to forward the private ports. Start the following tunnel and leave it running. Do not forward the public demo or a real-money exchange.

```sh
ssh -N -o ExitOnForwardFailure=yes -o StrictHostKeyChecking=yes -L 127.0.0.1:28182:127.0.0.1:18182 -L 127.0.0.1:29090:127.0.0.1:19090 nk.ax
```

In this repository, check the server revision with the operator and record it in the report.

```sh
dotnet build -c Release
dotnet run -c Release --no-build -- --traders 30 --orders-per-second 20 --duration 45s --ramp 5 --mix mixed --revision 60af71f
```

| Option | Default | Meaning |
| --- | --- | --- |
| --traders | 5 | 2–250 fresh accounts, rotated in order |
| --orders-per-second | 1 | 1–100 scheduled limit orders/s, plus probes and secondary operations |
| --duration | 30s | 5 seconds through 60 minutes, e.g. 90s or 2m |
| --ramp | 0 | Seconds within the duration spent increasing rate |
| --mix | spot | spot or mixed. Mixed adds about 20% perpetual orders and one Up/Down stake per 50 orders |
| --cancel-percent | 10 | 0–100% of open responses selected for cancellation |
| --seed | 42 | Deterministic workload choices. IDs, passwords and market conditions vary |
| --revision | unknown | Exchange source revision supplied by the operator |

Accounts register, receive test assets via the private faucet and move BTC and USDT into Unified Trading. The initial BTC price comes from the exchange's Bybit feed. Alternating buyers and sellers submit 0.0001 BTC at that fixed price. There is one balance read per ten orders. Approaching expiry, clients sign in again. Funding, baseline probes, recovery probes and cancellation of outstanding orders are outside the scheduled test. Each account serializes its commands and concurrency is capped at 48. Accounts, settled trades and positions remain on the isolated test deployment. Budget for database growth and allow expiry before subsequent comparisons.

The tool checks all three scrape targets and stops scheduling on inadequate available memory, host CPU above 85%, monitoring loss, elevated unexpected errors, or client backlog. Ctrl+C requests a drain. A normal run with exceptions or a safety stop exits 2. Check all status codes even for an exit of 0. An order can close before cancellation. Only the explicit no-longer-open response is counted separately.

## Read a report

Each UTC folder contains an offline HTML overview, machine-readable JSON and request-level CSV. No emails, credentials, headers or response bodies are recorded. RTT includes SSH, HTTP, service time and reading the response. Queue time starts at the planned order time. Accepted orders/s includes ramp and drain. HTTP 200 counts successful submission, not necessarily execution. Server p95 and writer wait are histogram estimates in seconds over the preceding 30 seconds. CPU and available RAM are host-wide. A missing estimate uses -1. Use the [run comparison](reports/README.md) for measurements and limitations.
