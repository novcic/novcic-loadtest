# nk.ax results • 13 December 2026 UTC

These runs targeted the isolated deployment via an SSH tunnel from one Windows client. Each folder includes the configuration, raw timings and Prometheus snapshot series. Times below are milliseconds. The target is the rate after ramp-up.

| UTC report | Traders | Target /s | Seconds / ramp | Accepted orders | Order p50 / p95 / p99 | Health p95 before → during → after |
| --- | ---: | ---: | --- | ---: | --- | --- |
| [15:07 spot](20261213-150730/report.json) | 5 | 1 | 15 / 0 | 15 | 105 / 344 / 344 | 97 → 188 → 127 |
| [15:09 mixed](20261213-150918/report.json) | 30 | 20 | 60 / 10 | 1,118 | 145 / 191 / 254 | 113 → 179 → 114 |
| [15:12 spot](20261213-151204/report.json) | 100 | 50 | 90 / 15 | 4,172 | 167 / 246 / 296 | 127 → 156 → 201 |
| [15:14 spot, stopped](20261213-151409/report.json) | 250 | 100 | 60 planned / 15 | 848 | 620 / 1,049 / 1,258 | 120 → 231 → 126 |
| [15:29 spot](20261213-152944/report.json) | 50 | 30 | 60 / 0 | 1,800 | 153 / 585 / 1,022 | 149 → 213 → 661 |
| [15:32 mixed](20261213-153201/report.json) | 30 | 20 | 45 / 5 | 868 | 155 / 232 / 376 | 122 → 162 → 178 |
| [15:57 spot](20261213-155743/report.json) | 50 | 30 | 60 / 0 | 1,800 | 145 / 209 / 305 | 113 → 247 → 114 |

## Interpretation

* All submitted orders received HTTP 200. At 100 traders, the 50/s target produced 46.21 accepted orders/s across ramp and drain. The 250-trader run hit the protective backlog limit after 18.44 seconds including drain. Queue delay reached 2.55 seconds. **100 orders/s was not sustained.** These short runs cannot establish a production capacity guarantee.
* The 50-trader test overlapped an image deployment on the same host. Its worst observed 30-second p95 writer wait was 398 ms. The later 30-trader mixed test measured up to 22 ms. Shared resources, other host activity and the evolving database affect these comparisons.
* The first four runs used exchange revision 25e4b92. Disregard the original 4.75 s writer estimates because the first bucket was too wide. The following two tests used 60af71f with narrower buckets. The first baseline divided 15 submissions by 14.2 seconds through the last response. Later runs use at least the scheduled duration unless stopped.
* In the first five reports, inspect status codes directly. The old unexpected counter included transport failures, 429 and server failures only. Cancellation HTTP 400 responses were not classified by body. In the final mixed run the updated client confirmed 18 orders had already closed, 39 cancellations succeeded, 18 binary stakes were accepted, and all 30 cleanup calls succeeded. No unexpected failures occurred in that run.
* The final spot test used f2fb2fe. All 1,800 orders, 180 balance requests and 50 cleanup operations succeeded. The client received a confirmed already-closed response for all 105 attempted cancellations. The peak rolling p95 writer wait was 70 ms. The 209 ms order p95 compares with 585 ms in the earlier 50-trader run. Both runs shared host resources with deployment activity and the private instance had its own order book. These results cannot isolate the effect of any one code change.
* Health percentiles have only 5 baseline samples and 12 recovery samples per run. RTT includes network and queueing at the server. Client scheduling delays are recorded separately. Prometheus quantiles are bucket estimates over rolling windows across service requests, so subtracting them from per-route RTT cannot isolate network delay.
