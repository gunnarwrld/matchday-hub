# CORS

SignalR's `negotiate` request is a cross-origin POST, so the browser blocks the sample page unless the API returns CORS headers.

Allowed origins come from configuration (`Cors:AllowedOrigins`). The sample uses credentialed requests, so the policy sends `Access-Control-Allow-Credentials`. That means explicit origins only, never a wildcard.

`appsettings.Development.json` ships with localhost defaults for the common static file servers:

```jsonc
"Cors": {
  "AllowedOrigins": [
    "http://localhost:8080", "http://127.0.0.1:8080",   // python -m http.server 8080 / npx serve -l 8080
    "http://localhost:5500", "http://127.0.0.1:5500"     // VS Code "Live Server"
  ]
}
```

Serve the sample from one of those origins and `connection.start()` succeeds. A page opened as a file sends `Origin: null`, which a credentialed policy cannot allow, so `file://` fails.

To use another origin, add it to the list or set `Cors__AllowedOrigins__0`.

The container profile (`docker compose --profile full up --build`) runs without the development settings, so it has none of these origins.
