# k6 load tests

Scripts cover the read API and the ingestion path as seen through the live match reads.

k6 is not bundled with this repository. Run pending.

```bash
mkdir -p load/k6/results
k6 run --summary-export load/k6/results/read-api.json load/k6/read-api.js
k6 run --summary-export load/k6/results/ingestion.json load/k6/ingestion.js
```

Set `BASE_URL` when the API is not on `http://localhost:5189`. Raw output stays in `load/k6/results/`, which git ignores. No throughput or latency numbers are published until a named host is available.
