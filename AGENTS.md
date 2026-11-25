# AGENTS.md

## Public repo

This repository is public. Do not check in references to specific deployments or
production data — org/league slugs, tenant/subscription IDs, resource group,
server or database names, admin usernames, real user emails, or anything that
names a live environment. Use placeholders in docs and require
deployment-specific values via env vars or CLI args in scripts.

## Project Overview

Three-service matchmaking and rating system:

- **Frontend**: React 19 + TanStack Start + TypeScript + TailwindCSS (`frontend/`)
- **API**: ASP.NET Core — business logic and data persistence
- **MMR API**: Go — MMR calculations and team balancing

## Development Commands

### Recommended: the Aspire AppHost

One command starts and wires the whole stack — PostgreSQL, the MMR API (Go), the
API (ASP.NET Core) and the frontend:

```bash
dotnet run --project local-dev/MMRProject.AppHost
```

This launches the .NET Aspire dashboard (logs, traces, metrics and endpoint
links) and injects every service's config, so no per-service `.env` wiring is
required. One-time setup (prerequisites and Clerk keys for sign-in) is
documented in [`local-dev/README.md`](local-dev/README.md).

### Running a single service

Useful for fast iteration on one service. Outside the AppHost you must supply
that service's configuration yourself (see [Configuration](#configuration)).

Each service uses its standard toolchain — `npm run <script>` per
`frontend/package.json`, `dotnet run`, `go run main.go`. Default ports: frontend
5173, API 8081 (Swagger UI at `/swagger`), MMR API 8080.

EF Core migrations are the one non-obvious invocation — the output directory and
the context must both be passed explicitly:

```bash
cd api/MMRProject.Api
dotnet ef migrations add <MigrationName> -o Data/Migrations -c ApiDbContext
```

The frontend's v3 API client (`frontend/src/api-v3`) is hand-maintained — update
it by hand when the v3 API changes (it is not generated).

### Docs site

`docs/` is the public landing page and documentation (Astro + Starlight),
deployed to GitHub Pages from `main` by `.github/workflows/docs.yml`. It
documents the frontend (`frontend/`) — update it when a change alters setup,
configuration or user-visible behaviour. Writing conventions
are in [`docs/README.md`](docs/README.md).

### Database

The AppHost provisions PostgreSQL (persisted in a Docker volume) and the API
applies EF Core migrations on startup when `Migration:Enabled` is true, so the
local database needs no manual setup — inspect or open a shell on it from the
Postgres resource in the Aspire dashboard.

```bash
# Import production data into a target database
./scripts/import-prod-data.sh <resource-group> <server-name> <db-name> <tenant-id> <subscription-id> <username>
```

## Architecture

### General API, screen-specific endpoints

The API (`api/`) is a general API: other people should be able to build their
own apps on it with a personal access token. Keep it as general as possible;
the frontend is one such app.

- **An API endpoint is a resource, not a screen.** It returns one thing, asked
  for by its own ids and inputs: a leaderboard, a match, a player's rating
  history. Don't add a field to a response because a screen shows it there,
  and don't shape or key an endpoint on what one page holds.
- **Screen-specific endpoints live in the TanStack Start backend**
  (`frontend/`), as server functions or server routes. They call the API, then
  join and shape the answers for one screen. They are not a contract for
  anyone else and can change with the screen.
- **Rules about data hold in the API**, where every app meets them: access
  checks, validation, and what is withheld from whom. Never rely on a Start
  endpoint to hide something.
- **A batch in the API is general** ("these N items"), never "what this page
  needs".
- **The MMR API stays internal**: rating maths only, called by the API alone.

Example: the standings page needs the seasons, the leaderboard and recent
matches. The API has one endpoint for each, and `getStandingsFn`
(`frontend/src/lib/league-data.ts`) calls the three and returns what the page
renders. The API has no standings-page endpoint.

### Authentication

- Clerk for auth; the API validates JWT bearer tokens (`Program.cs`, `builder.AddAuth()`).
- Frontend: `src/start.ts` runs the Clerk middleware; protected routes live under `routes/_authed/`.
- API: the authenticated user is resolved from JWT claims via `IUserContextResolver`.
- **RBAC** — three roles (User, Moderator, Owner): `routes/admin/` is gated to Moderator/Owner; the role-management page is Owner-only.

### Frontend

- `frontend/` is React 19 on TanStack Start, served by `server.mjs` in production; see its [README](frontend/README.md) and [AGENTS.md](frontend/AGENTS.md).
- Interactive controls come from `src/components/ui` (shadcn on Base UI).
- Typed v3 API client lives in `src/api-v3` (hand-maintained — see its header note).

### API

- Service-layer pattern: controllers delegate to services (e.g. `IMatchMakingService`, `ISeasonService`).
- EF Core `ApiDbContext` over PostgreSQL; global soft-delete query filters on `DeletedAt`.
- `MatchMakingBackgroundService` runs matchmaking asynchronously.
- Calls the MMR API via `IMMRCalculationApiClient` (API-key auth).

### MMR API

- Gin HTTP framework; MMR via the `go-openskill` library plus custom logic in `mmrCustom/`.
- Config loaded from `.env` (`config.LoadEnv()`); API-key auth via `ADMIN_SECRET`.

### Data Model

Entities live in `api/MMRProject.Api/Data/Entities/`. The non-obvious parts:
**Player** carries the OpenSkill `mu`/`sigma` pair alongside the derived `mmr`
and links to Clerk via `IdentityUserId`; **PlayerHistory** and
**MmrCalculation** are per-match snapshots and deltas, not live state.

### Placement

A player's first 10 matches of a season are placement matches
(`PlacementService.MatchCount` in the API, `RANKED_MATCH_THRESHOLD` in the
frontend).
**The API never returns a placing player's rating, nor anything it follows from
by simple arithmetic**: `mmr`, a rating-history entry, a match's `ratingDelta`,
a rank, a win chance or a team average. Every rating number belongs to one
player and one season, and leaves the API only once that player has 10 matches
in that season. The answer is the same for every caller. The OpenSkill `mu` and
`sigma` are internal to the rating calculation: no v3 response returns them,
for any player.
`PlacementService` (`api/MMRProject.Api/Services/V3/PlacementService.cs`) is
the only code that decides this. Build every response that carries a rating
through it, and hide in the API, not only in the UI.
`PlacementEndpointGuardTests` and `PlacementResponseTypeGuardTests` fail when an
endpoint or field goes around it.
Known limit: a rating can be recomputed by replaying the public match results
through the open-source calculator. The rule covers what the API returns.

## Configuration

The AppHost injects everything below except Clerk keys (set those via AppHost
user-secrets — see [`local-dev/README.md`](local-dev/README.md)). These values
only matter when running a service standalone.

**Frontend (`.env`)** — see `frontend/.env.example`.

**API (`appsettings.Development.json`)**

```json
{
  "ConnectionStrings": {
    "ApiDbContext": "Host=localhost;Database=mmr_project;Username=postgres;Password=<password>"
  },
  "Admin": { "Secret": "<admin_secret>" },
  "Migration": { "Enabled": true },
  "MMRCalculationAPI": { "BaseUrl": "http://localhost:8080", "ApiKey": "<mmr_api_key>" }
}
```

**API user-secret (required)** — the Clerk issuer URL (Clerk Dashboard → API
Keys, e.g. `https://your-app.clerk.accounts.dev`):

```bash
cd api/MMRProject.Api
dotnet user-secrets set "Authorization:Issuer" "<clerk_issuer_url>"
```

**MMR API (`.env`)** — see `mmr-api/.env.example`.

## Testing

- **API**: Bruno collection in `api-collection/`.
- **MMR API**: Go tests in `mmr-api/test/` (packages: api, custom, mmr, openskill).
- **Frontend**: Vitest.
- **End-to-end**: Playwright, driving Chromium against the full stack:
  `frontend/e2e/` ([README](frontend/e2e/README.md)), plus regression and
  production suites.

### Run e2e before shipping a frontend change

`e2e.yml` is `workflow_dispatch` only — it does **not** run on pull requests.
`test-ui.yml` covers type checks, Vitest and a container build, so an entirely
green PR still says nothing about whether the app works. Verify any change under
`frontend/src/` locally with the e2e suite:

```bash
cd frontend && npm run e2e          # boots Postgres, both APIs and Vite on its own ports
```

- **Compare against the merge base.** Run the suite on `main` too, so a failure
  you inherited isn't read as one you caused, or the reverse.
- **Cover the behaviour you changed**, especially interaction state (focus,
  keyboard, open/closed). Some components have no coverage at all, so "the suite
  is green" can mean "nothing exercises this".
- **Confirm a failure before believing it.** One seeded database, serial
  execution — a flake and a real regression look identical on a single run.
  Re-run with `--grep`, and check spec ordering before blaming another spec.
- **`fill()` is not typing.** It sets the value and dispatches `input` — no
  `keydown`, and no `focus` when the element already has it (the first submit
  slot is `autofocus`). Use `pressSequentially()` when a component keys off
  those events.

From a worktree: copy the gitignored `frontend/.env`, `frontend/.env.e2e` and
`mmr-api/.env` from your main checkout,
and use a real `npm ci` — a symlinked `node_modules` resolves outside the
worktree root, Vite's `server.fs.allow` blocks the client entry, and the app
never hydrates. To run beside another e2e run, override `E2E_DB_NAME`,
`E2E_MMR_API_PORT`, `E2E_API_PORT` and `E2E_PORT`.

## Deployment

Releases use changeset files in `.changeset/`. A feature PR includes a changeset
specifying per-component bump types; merging to main opens an automated release
PR, and merging that PR creates per-component GitHub Releases. Deployment to
Azure Container Apps is manual via the `Deploy Release` workflow: pick a
component, and either keep the version at `latest` (its newest GitHub Release)
or name an existing release version. It deploys the image the release pushed to
GHCR rather than rebuilding it.

**Do not manually bump component versions.** The release PR workflow
(`scripts/release/apply-changesets.mjs`) owns the `version` field in each
component's `package.json`, the `<Version>` in `MMRProject.Api.csproj`, and the
per-component `CHANGELOG.md` files — manual edits are overwritten on the next
release PR. Add a `.changeset/*.md` describing the change and let the release PR
compute the bump. (Editing `dependencies` / `devDependencies` is unrelated and
remains manual.)

**Keep changeset descriptions to one or two sentences.** They ship verbatim as
`CHANGELOG.md` bullets and GitHub Release notes, so say what changed for the
user and name any new endpoint or flag — don't recount the implementation. See
[`.changeset/README.md`](.changeset/README.md) for examples.

**Infra/test-only PRs** (seed fixtures, e2e specs, CI, internal scripts, docs
that don't affect a deployed component) skip the changeset and apply the
`no-release` label instead — the release PR only fires when a changeset file
exists.
