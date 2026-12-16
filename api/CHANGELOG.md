# Changelog

## 2.2.0

- Return no rating for a player in placement: `mmr` on league players and leaderboard entries is now nullable and stays null until the player has 10 matches in the season, as does a match's `ratingDelta`, and the player's rating-history entries are left out until then (calls without `seasonId` count placement per season). `mu` and `sigma` are removed from league player, leaderboard entry and rating-history entry responses.
- List matchmade teams, and the players in each, in random order, so the order no longer shows how the players rank against each other.

## 2.1.0

- Show admins the matches played just before and after a flagged match in the same season, with likely duplicates marked, and let them delete the match from the report. Deleting a match now asks for its score to be typed, and puts every player who hasn't played since back to their rating from before the match, so a recalculation afterwards leaves every rating right. Adds `GET …/matches/{matchId}/neighbours`.

## 2.0.0

- Move to 2.0.0 alongside the new official frontend. No API changes.

## 1.7.1

- Fix overlapping edits of the same match returning a 500 for an edit that had actually saved; edits of one match now apply one at a time.

## 1.7.0

- Let members claim an existing player and keep its match history once a moderator approves, via the new `/api/v3/organizations/{orgId}/claim-requests` endpoints (create, list, `mine`, cancel, `approve`, `reject`) and `GET /api/v3/organizations/{orgId}/members/claimable`.
- Keep the organization page working when player-claim data can't be loaded, and return no candidates from `GET /api/v3/organizations/{orgId}/members/claimable` to members who can't claim.
- Preserve guest names when email invitations are claimed, and match invitation emails case-insensitively while rejecting ambiguous matches.
- Prevent moderators from redirecting pending owner invitations, and return a retryable conflict when concurrent membership edits collide.

## 1.6.1

- Update the OpenAPI dependency to a patched release that prevents process termination when parsing circular schema references.

## 1.6.0

- Reject a manually submitted match as a duplicate (409) when an identical match — same league, same two teams and same scores, regardless of team or player order — was recorded within the last 10 minutes.
- Order rating history and rating charts by when each match was played rather than when it was submitted, and return `playedAt` on rating-history entries.
- Allow unscoped personal access tokens to use tenant endpoints wherever their owner has access, and enforce organization and league boundaries for scoped tokens and moderator routes.

## 1.5.0

- Show admins a red badge wherever match flags are waiting to be resolved — the
  account menu, the admin nav, and each affected organization and league — backed
  by a new `GET /api/v3/me/badges`. The flagged-matches filter now defaults to
  Open.

## 1.4.1

- Fix match deletion failing for any match that has been flagged. `DeleteMatchAsync` now removes the match's `match_flags` rows inside the same transaction before deleting the match, so the restricted `fk_match_flags_match` foreign key no longer blocks the delete.

## 1.4.0

- Hide not-yet-started seasons from members. `GET .../seasons` now returns only seasons that have already started, and a new moderator/owner-only `GET .../admin/seasons` returns the full list (including upcoming) for admin management. The frontend selects the current season defensively and the admin seasons page uses the new endpoint so upcoming seasons stay visible to admins.
- Add liveness and readiness endpoints to the API via ASP.NET Core health checks:
  `GET /health` returns `200` whenever the process is up (no dependency checks) and
  `GET /ready` returns `200` only when the database is also reachable. Both are
  anonymous and excluded from request tracing. The MMR API continues to expose
  `GET /health`, now also excluded from tracing so frequent health polls don't
  flood the trace backend.

## 1.3.1

- Rate limit invite-code lookups and joins per user (10/minute), so codes can't
  be brute-force enumerated even though the lookup endpoint reveals validity.
  Rejected requests return 429 with a Retry-After header.
- Organization invite codes are now 12 characters with unbiased random
  sampling (previously 6 characters), making code enumeration impractical.
  Existing 6-character codes keep working.

## 1.3.0

- Make the per-match winning score configurable per league. Leagues now expose a nullable `winningScore` field; when set (e.g. 10 for foosball, default), the winning team must score exactly that and the loser scores 0..(winning_score-1), matching the previous behaviour. When null, scoring is free-form: both teams enter raw scores and the higher score wins — useful for table tennis, badminton, etc. The submit form switches between the existing button picker and dual numeric inputs based on the league's config. Existing leagues are backfilled to 10 by the migration; the API derives `is_winner` server-side from the scores. No MMR recalc needed — score magnitudes don't affect openskill output.

## 1.2.0

- Add support for 1v1 leagues, and replace `League.QueueSize` with `League.TeamSize` (the per-team player count) — `QueueSize` was the inverted way to think about the same concept. The queue requires `2 * teamSize` players. Migrating: existing `queue_size` values are halved into the new `team_size` column.
  
  - **api**: rename `League.QueueSize` → `TeamSize` (column `queue_size` → `team_size`, values halved); validate `TeamSize >= 1`; enforce exactly two teams of equal size on match submission; expose `teamSize` on `MeLeagueResponse`. Wire format renames: `CreateLeagueRequest.queueSize` → `teamSize`, `LeagueResponse.queueSize` → `teamSize`, `MeLeagueResponse.queueSize` → `teamSize`.
  - **mmr-api**: drop the hard-coded "exactly 4 unique players" rule and build team-player slices dynamically; both teams must still have ≥1 player and equal sizes.
  - **frontend**: regenerated client (`teamSize` field); the create-league form has a 1v1 / 2v2 selector; the matchmaking page derives the required queue length from `teamSize * 2`; admin/league overviews display the format label ("1v1"/"2v2") instead of "Queue size N".

## 1.1.1

- Restore batch MMR endpoint usage in v3 season recalculations. v3 had regressed to one HTTP call per match; this rebuilds the chunk into a single batch request and aborts the recalc if the response count doesn't match, preventing half-applied recalculations.

## 1.1.0

- Instrument both backend services with OpenTelemetry, exporting logs, metrics, and traces to Grafana Cloud via OTLP. Includes structured per-request logs (HttpLogging on .NET, slog middleware on Go) and a structured `mmr calculation` log line capturing every MMR calc's inputs and outputs for diagnosis.

## 1.0.2

- Restore season-transition handling on the v3 match calc. The first match a
  player plays in a new season is now flagged `IsPreviousSeasonRating` on the
  calculator request, and its recorded delta is forced to 0 so the leaderboard
  doesn't show a phantom swing on transition. Whole-season recalc now resets
  each affected player to their most recent prior-season rating snapshot
  (rather than absolute defaults) before replaying, so the previous-season
  input reaches the calculator unchanged.

## 1.0.1

- Bump frontend, api, and mmr-api dependencies to the latest minor/patch
  within their current major. Includes Clerk JS SDK updates that pull in
  patches for GHSA-vqx2-fgx2-5wq9 (middleware route protection bypass)
  and GHSA-w24r-5266-9c3c (authorization bypass).

## 1.0.0

- **Major:** v3 multi-tenancy migration. Breaking changes in both the
  frontend route tree and the public API surface.
  
  ### Multi-tenancy (organizations + leagues)
  
  Every match, player, season, leaderboard, queue, and rating now lives
  under an organization → league hierarchy. Frontend routes move from
  flat-namespace `/random`, `/matchmaking`, etc. to scoped paths under
  `/[orgSlug]/[leagueSlug]/...`. Users can belong to multiple
  organizations with separate ratings per league, gated by the new
  `OrganizationRole` (Owner / Moderator / Member) on `OrganizationMembership`.
  
  ### Legacy v1/v2 API removed
  
  All `/api/v1/*` and `/api/v2/*` endpoints, plus their controllers,
  services, adapters, DTOs, and background services, are deleted.
  Legacy routes return `410 Gone` via `DeprecatedApiController`. Swagger
  is simplified to a v3-only document at `/swagger/v3/swagger.json`. The
  old global `PlayerRole` (User/Moderator/Owner) is replaced by per-org
  `OrganizationRole`.
  
  ### v3 API surface
  
  - 14 new REST controllers under `api/v3/organizations/{orgId}/leagues/{leagueId}/...`
  - Organization-role authorization (`RequireOrgOwner`, `RequireOrgModerator`,
    `RequireOrgMember`, `RequireLeagueAccess`).
  - Organization invite-link flow (Discord-style codes).
  - Per-organization Personal Access Tokens with scope validation.
  - Match flagging migrated to v3 with full CRUD + admin endpoints.
  - League-scoped matchmaking with a transactional pending-match coordinator
    (row-level FOR UPDATE locks; partial unique index on
    `pending_matches(league_id) WHERE status = 0`).
  - Admin match edit + MMR recalc endpoints restored to feature parity with
    the legacy /admin/matches page (`PATCH /matches/{id}`,
    `POST /matches/recalculate?fromMatchId=...`).
  - `LeaderboardEntryResponse` adds `wins`, `losses`, `winningStreak`, `losingStreak`;
    `mmr` is nullable (null until 10 ranked matches).
  - New `GET /rating-history` (league-wide), `GET /matches?leaguePlayerId=`,
    `GET /statistics/time-distribution`.
  
  ### Data migration
  
  - Hand-written EF Core migration renames v3 tables (drops `v3_` prefix)
    and prefixes legacy tables with `legacy_`. No data loss.
  - Idempotent backfill SQL (`scripts/backfill-legacy-data.sql`)
    migrates users, default org + league, memberships, league players
    (with MMR), seasons, matches (normalized teams), rating history
    (exploded from `MmrCalculation`), and PATs.
  - Verification script and migration guide for operators.
  
  ### Frontend rewrite
  
  Every page under `(authed)/` was rewritten against the v3 API client:
  
  - Leaderboard with wins/losses, streak emojis, MMR sparkline, Unranked
    divider, current-user highlight, click-row stats modal, MMR toggle,
    default-current-season behavior.
  - Player profile with extended KPIs (Last match, Streak), opponents and
    teammates tables, match filter, profile player pinned top-left of
    every match card, Settings/Logout, season picker.
  - Statistics: line chart restored + heatmap of match frequency by
    day-of-week and hour-of-day.
  - Submit match: step-by-step UX (player picker → who won → loser score
    → preview), inline new-player dialog with optional email,
    primary-player + last-10-players persistence in localStorage.
  - Active match submit: same step-by-step UX, current user's team rendered
    first.
  - Matchmaking: pending-match accept/decline dialog with per-player
    acceptance status, 30s countdown, sound on match found.
  - Layout: bottom navbar lifted to the (authed) layout so it persists
    across `/random` and `/settings`; queue-size badge on the matchmaking
    icon.
  
  ### Admin tree rebuilt
  
  Legacy `/admin/{users,matches,match-flags}` deleted (was wired to v1/v2
  endpoints that no longer exist). Replaced with a v3-native admin shell
  scoped to organizations and leagues:
  
  ```
  /admin/                                       super-admin landing (placeholder)
  /admin/[orgSlug]/                             org overview
  /admin/[orgSlug]/members/                     members + invite links
  /admin/[orgSlug]/leagues/                     leagues list + create
  /admin/[orgSlug]/leagues/[leagueSlug]/        league overview
  /admin/[orgSlug]/leagues/[leagueSlug]/match-flags/
  /admin/[orgSlug]/leagues/[leagueSlug]/matches/    edit / delete / recalc
  /admin/[orgSlug]/leagues/[leagueSlug]/seasons/    list + create
  ```
  
  Org admin pages enforce `orgRole >= Moderator`; the `/admin` landing
  filters out orgs where the user is only a Member. Match-edit dialog
  allows lineup + score changes and surfaces a "Recalculate season"
  button to replay MMR from the affected match.
  
  ### Tests
  
  - Backend: 109 integration tests across multi-tenancy, authorization,
    matchmaking, match flags, PAT scoping, match edit + recalc
    correctness.
  - Frontend: 35 Playwright e2e tests covering the leaderboard, profile,
    statistics, submit, matchmaking, layout, full admin UI, and RBAC
    (Member-only second org in the seed verifies admin pages return 403).
  - E2E orchestration: `npm run e2e` brings up Postgres
    (docker-compose), the Go MMR API, the .NET API, and the Vite dev
    server in one command via `globalSetup` + Playwright `webServer`.
  - Vendored seed (`scripts/seed-data.sql`) with deterministic players,
    matches, rating histories, two organizations.
  
  See `docs/local-development.md`.

## 0.1.0

- Set up Changesets-based releases and manual deployment from GitHub Releases.
