import { Fragment, useEffect, useRef, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Link,
  createFileRoute,
  getRouteApi,
  redirect,
  useRouter,
} from '@tanstack/react-router';
import { createServerFn } from '@tanstack/react-start';
import { Check } from 'lucide-react';
import { HttpErrorView } from '@/components/http-error-view';
import { PageTitle } from '@/components/page-title';
import { Alert } from '@/components/ui/alert';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { LastSeen } from '@/features/foosball/last-seen';
import {
  LIVE_ENDED_TEXT,
  LiveEnded,
  columns,
  deviceTroubleLines,
  endLabel,
  lastGoalText,
  linkFailure,
  linkableMatches,
  liveChange,
  liveEndFor,
  liveInterval,
  nameOf,
  newGameVersion,
  pollLive,
  scoreOf,
  statusLine,
  undoneText,
  winner,
} from '@/features/foosball/live';
import { OccupancyBadge } from '@/features/foosball/occupancy';
import { useLocaleFormatters } from '@/hooks/use-locale-formatters';
import { failServerAction } from '@/lib/server/action-result';
import { getApiErrorDetails } from '@/lib/server/apiError';
import { requireApiClientV3 } from '@/lib/server/apiClientV3';
import { HttpError } from '@/lib/http-error';
import { cn, isModeratorOrAbove } from '@/lib/utils';
import type { ActiveMatchResponse } from '@/api-v3';
import type {
  LiveTableResponse,
  TableEnd,
  TablePlayerResponse,
} from '@/features/foosball/api';
import type { LiveEnd } from '@/features/foosball/live';

const leagueRoute = getRouteApi('/_authed/$orgSlug/$leagueSlug');

type Ids = { orgId: string; leagueId: string; tableId: string };

// A short hold, so a dead connection shows as "Reconnecting…" within 10 s.
const LONG_POLL_WAIT_S = 5;
const STALE_AFTER_MS = 10_000;
const UNDONE_SHOWN_MS = 4_000;
const SCORE_CHANGED = 'The score changed, check it and try again.';

const loadTableFn = createServerFn({ method: 'GET' })
  .validator((ids: Ids) => ids)
  .handler(async ({ data: { orgId, leagueId, tableId } }) => {
    const { foosballApi, activeMatchesApi } = await requireApiClientV3();
    const [live, claimable, activeMatches] = await Promise.all([
      foosballApi.getLive(orgId, tableId),
      foosballApi.listClaimable(orgId, tableId),
      activeMatchesApi.listActiveMatches(orgId, leagueId),
    ]);
    return { live, claimable, activeMatches };
  });

/**
 * Long-poll: answers when the version moves past `since`, or after the wait.
 * A table that is gone or a session that is over is an answer too, not an
 * error: the page stops polling on it.
 */
const liveFn = createServerFn({ method: 'GET' })
  .validator((input: Ids & { since?: number }) => input)
  .handler(async ({ data }): Promise<LiveTableResponse | LiveEnd> => {
    const { foosballApi } = await requireApiClientV3();
    try {
      return await foosballApi.getLive(
        data.orgId,
        data.tableId,
        data.since,
        LONG_POLL_WAIT_S
      );
    } catch (err) {
      const end = liveEndFor((await getApiErrorDetails(err, '')).status);
      if (end) return end;
      throw err;
    }
  });

const claimableFn = createServerFn({ method: 'GET' })
  .validator((ids: Ids) => ids)
  .handler(async ({ data }) =>
    (await requireApiClientV3()).foosballApi.listClaimable(
      data.orgId,
      data.tableId
    )
  );

const newGameFn = createServerFn({ method: 'POST' })
  .validator((input: Ids & { save: boolean; expectedVersion: number }) => input)
  .handler(
    async ({ data }): Promise<{ live?: LiveTableResponse; error?: string }> => {
      const { foosballApi } = await requireApiClientV3();
      try {
        return {
          live: await foosballApi.newGame(
            data.orgId,
            data.tableId,
            data.save,
            data.expectedVersion
          ),
        };
      } catch (err) {
        // Our copy only: the API's text never reaches the page.
        const { status } = await getApiErrorDetails(err, '');
        return failServerAction(status, {
          error:
            status === 409
              ? SCORE_CHANGED
              : 'That didn’t work. Please try again.',
        });
      }
    }
  );

const linkFn = createServerFn({ method: 'POST' })
  .validator(
    (input: Ids & { activeMatchId: string; teamIndexAtEndA: number }) => input
  )
  .handler(async ({ data }): Promise<{ error?: string; refused?: boolean }> => {
    const { foosballApi } = await requireApiClientV3();
    try {
      await foosballApi.linkActiveMatch(
        data.orgId,
        data.leagueId,
        data.activeMatchId,
        { tableId: data.tableId, teamIndexAtEndA: data.teamIndexAtEndA }
      );
      return {};
    } catch (err) {
      const { status, message } = await getApiErrorDetails(
        err,
        'Failed to link the match'
      );
      return failServerAction(status, linkFailure(status, message));
    }
  });

const liveKey = (tableId: string) => ['foosball-live', tableId];

export const Route = createFileRoute(
  '/_authed/$orgSlug/$leagueSlug/tables/$tableId'
)({
  loader: async ({ context, params }) => {
    const { league } = context;
    const data = await loadTableFn({
      data: {
        orgId: league.orgId,
        leagueId: league.leagueId,
        tableId: params.tableId,
      },
    });
    // A table belongs to one league: show it (and its claim and link) there.
    const tableLeague = data.live.table.leagueId;
    if (tableLeague !== league.leagueId) {
      const slug = context.authedShell.organizations
        .find((o) => o.id === league.orgId)
        ?.leagues?.find((l) => l.id === tableLeague)?.slug;
      if (!slug)
        throw new HttpError(
          404,
          'This table belongs to a league you’re not in'
        );
      throw redirect({
        to: '/$orgSlug/$leagueSlug/tables/$tableId',
        params: { ...params, leagueSlug: slug },
      });
    }
    // The page reads the live query, where `initialData` alone loses to the
    // answer cached on the last visit: the old score, shown as "Reconnecting…".
    context.queryClient.setQueryData<LiveTableResponse>(
      liveKey(params.tableId),
      (cached) =>
        cached && cached.version > data.live.version ? cached : data.live
    );
    return data;
  },
  errorComponent: HttpErrorView,
  component: TablePage,
});

const names = (players: TablePlayerResponse[]) =>
  players.map(nameOf).join(' & ');

/** A name with the player's scan-in colour, as the scoreboard's LEDs show it. */
function PlayerName({ player }: { player: TablePlayerResponse }) {
  return (
    <span className="inline-flex items-center gap-1.5">
      {player.colorHex && (
        <span
          aria-hidden="true"
          className="size-2.5 rounded-full"
          style={{ backgroundColor: player.colorHex }}
        />
      )}
      {nameOf(player)}
    </span>
  );
}

/** One pulse on a goal; a colour flash when motion is reduced. */
function pulse(el: HTMLElement | null | undefined) {
  if (!el?.animate) return;
  const reduce = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  el.animate(
    reduce
      ? [{ color: 'var(--color-primary)' }, {}]
      : [
          { transform: 'scale(1)' },
          { transform: 'scale(1.15)' },
          { transform: 'scale(1)' },
        ],
    { duration: 400, easing: 'ease-out' }
  );
}

/** A short fade on both digits after an undo, no pulse. */
function fade(els: (HTMLElement | null | undefined)[]) {
  for (const el of els)
    el?.animate?.([{ opacity: 0.3 }, { opacity: 1 }], { duration: 300 });
}

function useNow() {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const id = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(id);
  }, []);
  return now;
}

/** Keeps the screen on while `on`; browsers without it just don't. */
function useWakeLock(on: boolean) {
  useEffect(() => {
    if (!on || !('wakeLock' in navigator)) return;
    let lock: WakeLockSentinel | null = null;
    let done = false;
    // The browser drops the lock when the tab is hidden; take it back.
    const acquire = () => {
      if (document.visibilityState !== 'visible' || lock?.released === false)
        return;
      navigator.wakeLock
        .request('screen')
        .then((l) => {
          if (done) void l.release();
          else lock = l;
        })
        .catch(() => {});
    };
    acquire();
    document.addEventListener('visibilitychange', acquire);
    return () => {
      done = true;
      document.removeEventListener('visibilitychange', acquire);
      lock?.release().catch(() => {});
    };
  }, [on]);
}

function TablePage() {
  const league = leagueRoute.useLoaderData();
  const data = Route.useLoaderData();
  const { tableId } = Route.useParams();
  const router = useRouter();
  const queryClient = useQueryClient();
  const { formatTime } = useLocaleFormatters();
  const ids = { orgId: league.orgId, leagueId: league.leagueId, tableId };
  const [error, setError] = useState<string | null>(null);
  // The answer New game was pressed on. The dialog shows that game, and
  // Save / Throw it away only go ahead while it is still the game and score
  // at the table (newGameVersion), so a later poll can't change what they
  // act on.
  const [confirming, setConfirming] = useState<LiveTableResponse | null>(null);
  // The matchmade game being linked, while the page asks who plays at end A.
  const [linking, setLinking] = useState<ActiveMatchResponse | null>(null);
  const [undone, setUndone] = useState<{ text: string; until: number }>();
  const now = useNow();

  // The interval only starts the next long-poll: a held one isn't repeated.
  const liveQuery = useQuery({
    queryKey: liveKey(tableId),
    queryFn: () =>
      pollLive(
        () =>
          liveFn({
            data: {
              ...ids,
              since: queryClient.getQueryData<LiveTableResponse>(
                liveKey(tableId)
              )?.version,
            },
          }),
        // A fetch keeps the error of the one before it.
        { last: queryClient.getQueryState(liveKey(tableId))?.error }
      ),
    initialData: data.live,
    refetchInterval: (query) => liveInterval(query.state.error),
    retry: false,
  });
  const live = liveQuery.data;
  const { table, match, roster } = live;
  const ended =
    liveQuery.error instanceof LiveEnded ? liveQuery.error.reason : null;
  const stale = !!ended || now - liveQuery.dataUpdatedAt > STALE_AFTER_MS;

  const claimable = useQuery({
    queryKey: ['foosball-claimable', tableId, live.version],
    queryFn: () => claimableFn({ data: ids }),
    initialData:
      live.version === data.live.version ? data.claimable : undefined,
    placeholderData: (previous) => previous,
    staleTime: Infinity,
  }).data;

  const ends = columns(table);
  const label = (end: TableEnd) => endLabel(table, end);
  const teamPlayers = (end: TableEnd) =>
    (end === 'A' ? match?.playersA : match?.playersB) ?? [];
  const hasBoard = table.hasScoreboard;
  const won = winner(match);
  const winningScore =
    !match?.leagueId || match.leagueId === league.leagueId
      ? league.leagueWinningScore
      : null;
  // Not for a feed that has gone quiet: the cached game stays "Live" forever.
  useWakeLock(match?.status === 'Live' && !stale);

  // Pulse the scoring column; say so when a goal was undone. Only a new
  // answer (version) can change the score.
  const digits = useRef<Partial<Record<TableEnd, HTMLElement | null>>>({});
  const previous = useRef(match);
  useEffect(() => {
    const change = liveChange(previous.current, match);
    previous.current = match;
    if (change?.type === 'goal') pulse(digits.current[change.end]);
    if (change?.type === 'undo' && match) {
      fade([digits.current.A, digits.current.B]);
      setUndone({
        text: undoneText(table, change.end, match),
        until: Date.now() + UNDONE_SHOWN_MS,
      });
    }
  }, [live.version]);

  const newGame = useMutation({
    mutationFn: ({ save, version }: { save: boolean; version: number }) =>
      newGameFn({ data: { ...ids, save, expectedVersion: version } }),
    onSuccess: (result) => {
      setConfirming(null);
      setError(result.error ?? null);
      if (result.live) queryClient.setQueryData(liveKey(tableId), result.live);
    },
    onError: () => setError('That didn’t work. Please try again.'),
  });

  const endGame = (save: boolean) => {
    const version = confirming && newGameVersion(confirming, live);
    if (version != null) return newGame.mutate({ save, version });
    setConfirming(null);
    setError(SCORE_CHANGED);
  };

  const link = useMutation({
    mutationFn: (choice: { activeMatchId: string; teamIndexAtEndA: number }) =>
      linkFn({ data: { ...ids, ...choice } }),
    onSuccess: async (result) => {
      setLinking(null);
      setError(result.error ?? null);
      // Linked, or refused: either way the games offered here have changed.
      if (!result.error || result.refused) await router.invalidate();
    },
    onError: () => {
      setLinking(null);
      setError('Failed to link the match');
    },
  });

  const linkable = linkableMatches(
    data.activeMatches,
    league.leaguePlayerId,
    isModeratorOrAbove(league.orgRole)
  );
  const goalLine = lastGoalText(table, match, now, formatTime);
  const trouble = deviceTroubleLines(table, live.devices, now);

  return (
    <div className="flex flex-col gap-8">
      <PageTitle>{table.name}</PageTitle>
      <div className="-mt-6 flex items-center justify-center gap-3">
        <OccupancyBadge table={table} />
        <Link
          to="/$orgSlug/$leagueSlug/tables/$tableId/stats"
          params={{
            orgSlug: league.orgSlug,
            leagueSlug: league.leagueSlug,
            tableId,
          }}
          className="text-sm underline underline-offset-4"
        >
          Stats
        </Link>
      </div>
      {error && <Alert variant="destructive">{error}</Alert>}

      <section aria-label="Live score" className="flex flex-col gap-3">
        <div
          className={cn(
            'grid grid-cols-[1fr_auto_1fr] items-start text-center transition-opacity',
            // A stale score must never look live.
            stale && 'opacity-40'
          )}
        >
          {ends.map((end, i) => (
            <Fragment key={end}>
              {i === 1 && (
                <div className="pt-10 text-4xl text-muted-foreground">:</div>
              )}
              <div className="flex min-w-0 flex-col items-center gap-1">
                {/* The team's name, or its players once they're known. */}
                <div className="flex max-w-full items-center gap-1 text-lg font-medium">
                  <span className="truncate">
                    {teamPlayers(end).length > 0
                      ? names(teamPlayers(end))
                      : label(end)}
                  </span>
                  {won === end && (
                    <Check
                      className="size-5 shrink-0 text-primary"
                      aria-label="Won"
                    />
                  )}
                </div>
                <div
                  ref={(el) => {
                    digits.current[end] = el;
                  }}
                  className={cn(
                    'text-8xl leading-none font-bold tabular-nums',
                    !match && 'text-muted-foreground'
                  )}
                >
                  {match ? scoreOf(match, end) : '–'}
                </div>
              </div>
            </Fragment>
          ))}
        </div>
        <p
          className="text-center text-sm"
          aria-live="polite"
          suppressHydrationWarning
        >
          {ended
            ? LIVE_ENDED_TEXT[ended]
            : stale
              ? 'Reconnecting…'
              : undone && now < undone.until
                ? undone.text
                : statusLine(table, match, winningScore, now)}
        </p>
        {goalLine && (
          <p
            className="text-center text-sm text-muted-foreground"
            suppressHydrationWarning
          >
            {goalLine}
          </p>
        )}
      </section>

      {ended === 'signed-out' && (
        // A page load: the guard sends it to sign in and back here.
        <Button variant="outline" onClick={() => window.location.reload()}>
          Sign in again
        </Button>
      )}
      {ended === 'not-found' && (
        <Button variant="outline" asChild>
          <Link
            to="/$orgSlug/$leagueSlug/tables"
            params={{ orgSlug: league.orgSlug, leagueSlug: league.leagueSlug }}
          >
            All tables
          </Link>
        </Button>
      )}

      {match?.status === 'Live' && match.scoreA + match.scoreB > 0 && (
        <Button
          variant="ghost"
          disabled={newGame.isPending || stale}
          onClick={() => setConfirming(live)}
        >
          New game
        </Button>
      )}

      <Dialog
        open={!!confirming}
        onOpenChange={(open) => !open && setConfirming(null)}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>New game</DialogTitle>
            <DialogDescription>
              Keep this game so it can be rated, or throw it away.
            </DialogDescription>
          </DialogHeader>
          {confirming?.match && (
            <DialogFooter className="gap-2">
              <Button
                disabled={newGame.isPending}
                onClick={() => endGame(true)}
              >
                Save{' '}
                {ends.map((end) => scoreOf(confirming.match!, end)).join(' : ')}
              </Button>
              <Button
                variant="destructive"
                disabled={newGame.isPending}
                onClick={() => endGame(false)}
              >
                Throw it away
              </Button>
              <Button variant="ghost" onClick={() => setConfirming(null)}>
                Cancel
              </Button>
            </DialogFooter>
          )}
        </DialogContent>
      </Dialog>

      {roster && roster.players.length > 0 && (
        <section className="flex flex-col gap-2">
          <h2 className="text-2xl">
            At the table{' '}
            <span className="text-base text-muted-foreground">
              {roster.players.length}/{roster.teamSize * 2}
            </span>
          </h2>
          <ul className="flex flex-col gap-1">
            {roster.players.map((p) => (
              <li key={p.leaguePlayerId}>
                <PlayerName player={p} />
              </li>
            ))}
          </ul>
          {hasBoard && (
            <p className="text-sm text-muted-foreground">
              {roster.canGenerate
                ? 'Everyone is in. Make teams on the scoreboard.'
                : 'Tap your badge on the scoreboard to join.'}
            </p>
          )}
        </section>
      )}

      {claimable && claimable.length > 0 && (
        <section className="flex flex-col gap-2">
          <h2 className="text-2xl">Who played?</h2>
          {claimable.map((m) => (
            <Button key={m.id} variant="outline" asChild>
              <Link
                to="/$orgSlug/$leagueSlug/submit-table"
                params={{
                  orgSlug: league.orgSlug,
                  leagueSlug: league.leagueSlug,
                }}
                search={{ table: tableId, match: m.id }}
              >
                {ends
                  .map((end) => `${label(end)} ${scoreOf(m, end)}`)
                  .join(' – ')}
                <span className="ml-2 opacity-70">
                  <LastSeen at={m.endedAt ?? m.startedAt} />
                </span>
              </Link>
            </Button>
          ))}
        </section>
      )}

      {!match?.activeMatchId && linkable.length > 0 && (
        <section className="flex flex-col gap-2">
          <h2 className="text-2xl">Playing a matchmade game here?</h2>
          {linkable.map((m) => (
            <Button
              key={m.id}
              variant="outline"
              // Long names wrap instead of running off the button.
              className="h-auto py-2 whitespace-normal"
              disabled={link.isPending}
              onClick={() => setLinking(m)}
            >
              {m.teams.map((t) => names(t.players)).join(' vs ')}
            </Button>
          ))}
        </section>
      )}

      {/* Never assumed: the wrong end gives every goal to the other team, and
          a table without a scoreboard can't swap them afterwards. */}
      <Dialog
        open={!!linking}
        onOpenChange={(open) => !open && setLinking(null)}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Who plays as {label('A')}?</DialogTitle>
            <DialogDescription>
              The other team plays as {label('B')}. This decides who gets each
              goal.
            </DialogDescription>
          </DialogHeader>
          <div className="flex flex-col gap-2">
            {linking?.teams.map((t) => (
              <Button
                key={t.index}
                variant="outline"
                className="h-auto min-h-11 py-2 whitespace-normal"
                disabled={link.isPending}
                onClick={() =>
                  link.mutate({
                    activeMatchId: linking.id,
                    teamIndexAtEndA: t.index,
                  })
                }
              >
                {names(t.players)}
              </Button>
            ))}
            <Button variant="ghost" onClick={() => setLinking(null)}>
              Cancel
            </Button>
          </div>
        </DialogContent>
      </Dialog>

      {trouble.length > 0 && (
        <ul className="text-center text-sm text-muted-foreground">
          {trouble.map((line) => (
            <li key={line}>{line}</li>
          ))}
        </ul>
      )}
    </div>
  );
}
