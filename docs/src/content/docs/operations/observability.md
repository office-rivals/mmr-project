---
title: Observability
description: Export logs, metrics and traces from the API and the MMR API to any OTLP-compatible backend.
---

The two backend services, the API and the MMR API, emit OpenTelemetry logs, metrics and traces. Each service exports over OTLP directly to the endpoint you configure, with no collector sidecar.

The beta frontend emits no telemetry. It does not use OpenTelemetry or any analytics SDK.

## Turning telemetry on

Both services read `OTEL_EXPORTER_OTLP_ENDPOINT` at startup and only set up OpenTelemetry when it has a value:

- **Unset or empty**: no telemetry is exported. The API writes its logs to the console in the default ASP.NET Core format. The MMR API writes JSON logs to stdout.
- **Set**: the service exports traces, metrics and logs to that endpoint.

When telemetry is on, the MMR API sends its logs to OTLP only. They no longer appear on stdout. The API keeps writing to the console as well.

The Aspire AppHost (`local-dev/MMRProject.AppHost`) sets the endpoint for both services, so a local stack started with it sends telemetry to the Aspire dashboard. A service you start on its own exports nothing unless you set the variable.

## Service names

| Service | `service.name` | `service.version` | Source |
| --- | --- | --- | --- |
| API (ASP.NET Core) | `mmr-project-api` | The assembly version, from `<Version>` in `MMRProject.Api.csproj` | [`OpenTelemetryExtensions.cs`](https://github.com/office-rivals/mmr-project/blob/main/api/MMRProject.Api/Extensions/OpenTelemetryExtensions.cs) |
| MMR API (Go) | `mmr-api` | The `VERSION` build argument of the Docker image, or `dev` when it isn't set | [`telemetry.go`](https://github.com/office-rivals/mmr-project/blob/main/mmr-api/telemetry/telemetry.go) |

The API also sets `service.instance.id` to the machine name. To tell environments apart, add attributes with `OTEL_RESOURCE_ATTRIBUTES`, for example `deployment.environment=staging`.

## Protocols

The two services don't use the same OTLP transport:

- **API**: the OpenTelemetry .NET exporter defaults to **gRPC**. Set `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf` to switch it to HTTP.
- **MMR API**: always uses **HTTP/protobuf**. It uses the Go `otlp*http` exporters, which ignore `OTEL_EXPORTER_OTLP_PROTOCOL`.

So either point the API at your backend's gRPC endpoint and the MMR API at its HTTP endpoint, or set `OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf` on the API and give both services the same HTTP endpoint. The AppHost does the second.

For HTTP, set the base URL. The exporters append `/v1/traces`, `/v1/metrics` and `/v1/logs` themselves.

## Environment variables

The services read the standard OpenTelemetry SDK variables:

| Variable | Used by | Notes |
| --- | --- | --- |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | Both | Turns telemetry on. Set it for each service to match the protocol that service uses. |
| `OTEL_EXPORTER_OTLP_HEADERS` | Both | Headers sent with every export, such as auth headers. Format: `key1=value1,key2=value2`. |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | API only | Optional. `http/protobuf` switches the API from gRPC to HTTP. |
| `OTEL_RESOURCE_ATTRIBUTES` | Both | Attributes added to every signal, such as environment or region. |

For the rest of each service's configuration, see [Environment variables](/configuration/environment-variables/).

## What gets captured

The API:

- **Traces**: incoming ASP.NET Core requests, outgoing `HttpClient` calls (including those to the MMR API) and Entity Framework Core database commands. Requests to `/health`, `/ready` and `/swagger` are left out.
- **Metrics**: ASP.NET Core, `HttpClient` and .NET runtime metrics.
- **Logs**: everything written through `ILogger`, with formatted messages and scopes. This includes the ASP.NET Core HTTP request log: method, path, query, status code and duration for each request.

The MMR API:

- **Traces and metrics**: incoming HTTP requests, through the `otelgin` middleware. Requests to `/health` are left out.
- **Logs**: all `slog` records, through the `otelslog` bridge. This includes one `http.request` record per request from the access-log middleware, which skips `/health` and `/swagger`, and one `mmr calculation` record per calculation (described below).

Both services propagate W3C trace context. When both export to the same backend, a request that makes the API call the MMR API shows up as a single trace.

### The `mmr calculation` record

The MMR API writes one `mmr calculation` record for each calculation: one per request to `/api/v1/mmr-calculation`, and one per match in a request to `/api/v1/mmr-calculation/batch`. Every value is a separate number or boolean field, so you can filter and aggregate on it in your log backend.

| Field | Meaning |
| --- | --- |
| `team1.score`, `team2.score` | The scores sent for each team. |
| `players` | The number of players in the match. |
| `batch.index` | The match's position in a batch request, from 0. Only on batch requests. |
| `max_abs_mmr_change` | The largest MMR change of any player in the match, as a positive number. |

Each player also has a set of fields that starts with `player.<n>.`, where `<n>` numbers the players from 1 in request order, team 1 first:

| Field | Meaning |
| --- | --- |
| `id`, `team` | The player id the caller sent, and the player's team (1 or 2). |
| `mu_in`, `sigma_in` | The rating the caller sent. Absent when the caller sent none. |
| `prev_season` | Whether the caller marked the rating as being from a previous season. |
| `carried` | In a batch, whether the player played an earlier match in the same request. The calculation then starts from that match's result instead of the rating that was sent. |
| `mu_eff`, `sigma_eff`, `mmr_eff` | The rating the calculation started from, after the season soft reset or the batch carry-over. |
| `mu_out`, `sigma_out`, `mmr_out` | The rating the calculation returned. |
| `mmr_change` | `mmr_out` minus `mmr_eff`. A season soft reset is not counted as a change. |

The player ids are only the ones the caller sent: the API numbers the players of each request from 1, so an id does not identify a player on its own. To find the API request a record belongs to, use the record's trace id.

## Turning telemetry off

Leave `OTEL_EXPORTER_OTLP_ENDPOINT` unset or empty on a service to turn telemetry off for it. This is the default when the service runs outside the AppHost.
