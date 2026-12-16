# Observability: foosball devices

Grafana dashboards and alert rules, as code, for the foosball goal counters and
scoreboards. Their firmware, the digital twin and the interface spec live in the
private repo `office-rivals/mmr-hardware`, and every path into it below is
relative to that repo. The devices send OpenTelemetry logs and metrics as
OTLP/HTTP JSON (`team/INTERFACES.md` §10). Locally they go to
[`grafana/otel-lgtm`](https://github.com/grafana/docker-otel-lgtm), which bundles
an OTel Collector, Prometheus, Loki and Grafana in one container. The AppHost
runs it as the `grafana` resource.

The api and mmr-api still export to the Aspire dashboard. Only the devices use
this stack.

| Path | What |
| --- | --- |
| `prometheus.yaml` | Replaces the image's Prometheus config. Every OTLP resource attribute becomes a label (`device_id`, `foosball_role`, `foosball_table_id`, …), and a 14-day out-of-order window lets the digital twin backfill history |
| `grafana/dashboards/*.json` | **Foosball — fleet** and **Foosball — device** (folder *Foosball*) |
| `grafana/provisioning/dashboards/foosball.yaml` | Loads the dashboards above |
| `grafana/provisioning/alerting/foosball.yaml` | Alert rules plus a placeholder contact point |
| `screenshots/` | The dashboards and alerts with data from the digital twin: `play` on five tables, its `drawer_light` scenario on three days running (`device-beam.png`), and one more table with the reset reason of six reports changed to `panic` (`device-crash.png`: the twin can't crash) |

## Run it

```bash
dotnet run --project local-dev/MMRProject.AppHost
```

The `grafana` resource does **not** start automatically. Most developers never
need it, and the image is large. Click **Start** on it in the Aspire dashboard,
and once it is running (about 30 s) open its `http` link. The login is
anonymous admin, which is fine for local use only. Data lives in the
`grafana-lgtm-data` Docker volume. To start empty, stop the AppHost and run
`docker volume rm grafana-lgtm-data`.

Dashboards and alert rules are loaded from these files at startup. You can edit
a dashboard in the UI, but save the change by exporting the JSON (*Export → Save
to file*) over the file here. Otherwise it is lost when the volume is removed.
Alert rules are read-only in the UI. Edit the YAML and restart the resource.

### Pointing devices at it

The OTLP/HTTP endpoint is `http://<host>:4318`. Devices append `/v1/logs` and
`/v1/metrics` themselves.

- **Digital twin / mock (same machine):** use `--otlp http://127.0.0.1:4318`.
  This works by default. Example with three days of history, one silent device
  and one low battery:

  ```bash
  cd twin && make   # in an mmr-hardware checkout
  ./build/twin --base <rest-base-url> --otlp http://127.0.0.1:4318 \
    --start -3d play --tables 5 --hours 72 --silent 1@24 --low-batt 1
  ```

- **Real devices on the LAN:** by default the AppHost binds port 4318 to
  `127.0.0.1` only. The endpoint has **no authentication**, so open it to the
  network only on a trusted network:

  ```bash
  FOOSBALL_OTLP_LAN=true dotnet run --project local-dev/MMRProject.AppHost
  ```

  Then set `OTLP_ENDPOINT` to `http://<your-machine's-LAN-IP>:4318` in the
  gitignored `firmware/include/secrets.h`, and leave `OTLP_HEADER_NAME` empty.
  Make sure your OS firewall allows inbound TCP 4318.

## What's on the dashboards

Devices export metrics once per session end and on the heartbeat (at least every
24 h), not continuously. Every "current value" is therefore the newest sample
in a long window. Firmware version, table and goal are labels, so a device
starts a new series when one of them changes and the old series keeps its last
value for the rest of the window. The queries take the newest sample across a
device's series (`last_over_time((max by (device_id) (…))[14d:5m])`, or `topk by
(device_id)` on the sample timestamp where the labels are needed), so a new
report shows up to 5 min late. Counters are cumulative since power-on and are
plotted as reported, one point per report: `increase()` needs two samples in
its window and a device may report once a day.

"Low battery" is the device's own flag (`foosball.battery.low`: below its warn
level), on the dashboards and in the alert. The voltage colours are the firmware
defaults: orange below 3.75 V (warn), red below 3.65 V (cutoff, where the device
sends one last report and stops). If firmware changes them, change the colour
steps in both dashboards.

- **Fleet:** devices reporting, silent > 36 h, low battery, and goals in the
  time range. A device table shows role, table, goal/end, battery, last seen,
  RSSI and firmware, with a link to the drill-down. It also has a low-battery
  list, battery voltage per device, and goals per table per hour. Goals per hour
  come from the `goal counted` log records, and the table is the device's
  `table_id`, or its `device_id` until it is configured.
- **Device:** battery, last seen, RSSI, wake count, and identity. It also shows
  battery and Wi-Fi (RSSI and connect time) over time, problem counters since power-on
  (rejected beam blocks, stuck-beam events, queue drops, Wi-Fi retries and
  dropped logs), reports by reset reason, and the device's logs with a level
  filter. Goal counters also get beam health, mode, margin and ambient light,
  the beam readings over time, and **ambient light by hour of day**: the last
  24 h with yesterday, 2 days and 7 days ago laid over the same clock times
  (from the beam summary log record). Link straight to that panel with
  `/d/foosball-device?var-device=<device_id>&viewPanel=panel-15`.

Beam health is decided on the device from server config
(mmr-hardware `firmware/beam-health-firmware-2026-10-16.md` §4). The fleet table shows it as
the *Beam* column.

## Alerts

| Rule | Condition | Severity |
| --- | --- | --- |
| Battery low | the newest report in 36 h has `foosball.battery.low` set: the device's own warn level (low-battery thresholds, mmr-hardware `team/INTERFACES.md` §3) | warning |
| No telemetry for 36 h | sent metrics in the last 14 days, none in the last 36 h | critical |
| Repeated abnormal resets | ≥ 3 reports with reset reason panic / *wdt / brownout / other in 24 h | warning |
| Daylight on the beam two days running | `health ambient_high` began within the last 2 h and within the same 2 h of the clock yesterday | warning |
| Beam blocked for 10 min during play | the newest state record older than 10 min is `health blocked`, with no other state and no end of session since (10–15 min with the 5-min log flush). It stays up for as long as the beam stays blocked | critical |
| Beam sensor dead | `sensor_dead` at the last report | critical |
| Beam margin low for over a day | `low_margin` at the last report and at the last report the day before, never `ok` in between | warning |

All rules route to the `foosball-placeholder` contact point. It is a webhook to
`alerts.example.invalid`, because the channel isn't decided yet. Once it is,
replace the receiver in `grafana/provisioning/alerting/foosball.yaml`. Grafana
supports Slack, e-mail, Teams, webhooks and others.

Limits:

- "No telemetry" can only fire for a device that reported at least once in the
  last 14 days. A device that never reports, or has been dead for longer than
  that, needs the backend's device list (last seen) to catch it.
- A device in a fast crash loop never reaches its report, so it shows up as
  "No telemetry", not as "Repeated resets".
- "No telemetry" looks at metrics only. A device on USB never sleeps, so it
  sends no heartbeat and reports metrics only when a session ends: a bench unit
  left plugged in and idle for 36 h raises the alert although it is running.
- "Beam blocked" clears on the device's next `health <state>` or `idle,
  reporting before sleep` record. A session that ends without the idle record
  (a crash, cells pulled) leaves the alert up until the device's next session
  logs one of them, or until the `health blocked` record is 36 h old, when "No
  telemetry" has taken over for a device that stayed off. A `boot` record
  can't end it: it is logged before the clock syncs and gets its upload time,
  after that wake's own `health blocked`. If play resumes while the device is
  still reporting (`back to work`), or on USB where it never sleeps, a beam
  that stayed blocked is not raised again until its state changes.
- The beam alerts match the firmware's log text (`health <state>`, `summary`,
  `idle, reporting before sleep`). If firmware rewords them, update the rules.

## Production options (for later)

| | Azure Managed Grafana | Grafana Cloud | Self-hosted |
| --- | --- | --- | --- |
| What it is | Managed Grafana UI. Metrics in Azure Monitor managed Prometheus, logs in Log Analytics | Managed Grafana, Prometheus (Mimir) and Loki with an OTLP endpoint | This same `otel-lgtm` image (or the separate components) on a Container App or VM |
| Devices send to | An OTel Collector you run, which exports to Azure Monitor | Grafana Cloud's OTLP gateway directly (HTTPS and a basic-auth header) | Your collector, behind HTTPS and an auth check |
| Fits us | Same Azure subscription and AAD sign-in as the app | Least work. Free tier likely covers a few tables (check current limits) | Full control, no vendor. But you patch, back up and secure it |
| Effort | Medium: collector plus two data sources, and dashboards ported from Loki to KQL for logs | Low: change `OTLP_ENDPOINT` and the header, then import the dashboards and alerts | Medium: storage, auth, TLS and upgrades |
| Dashboards here | Metrics panels reuse PromQL. Log panels need rewriting | Reused as-is | Reused as-is |

Whichever we pick, devices need HTTPS and a credential. The firmware already
supports that: `OTLP_HEADER_NAME` / `OTLP_HEADER_VALUE` set the credential
header, and `OTLP_ROOT_CA` sets the CA for HTTPS.
