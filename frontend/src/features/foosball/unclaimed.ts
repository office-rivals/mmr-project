import { createServerFn } from '@tanstack/react-start';
import { requireApiClientV3 } from '@/lib/server/apiClientV3';
import type {
  ClaimTableMatchRequest,
  TableEnd,
  TableMatchResponse,
  TableResponse,
} from './api';

export interface TableWithUnclaimed {
  table: TableResponse;
  unclaimed: TableMatchResponse[];
}

/** The league's tables with the matches still waiting for players. */
export const listTablesWithUnclaimedFn = createServerFn({ method: 'GET' })
  .validator((input: { orgId: string; leagueId: string }) => input)
  .handler(
    async ({ data: { orgId, leagueId } }): Promise<TableWithUnclaimed[]> => {
      const { foosballApi } = await requireApiClientV3();
      const [tables, claimable] = await Promise.all([
        foosballApi.listTables(orgId),
        foosballApi.listClaimable(orgId),
      ]);
      return tables
        .filter((table) => table.leagueId === leagueId)
        .map((table) => ({
          table,
          unclaimed: claimable.filter((m) => m.tableId === table.id),
        }));
    }
  );

/** Shared by the banner and the typed-result check, so they read one cache. */
export const unclaimedQuery = (orgId: string, leagueId: string) => ({
  queryKey: ['foosball-unclaimed', leagueId],
  queryFn: () => listTablesWithUnclaimedFn({ data: { orgId, leagueId } }),
  retry: false,
});

/** How long after a table game ends a typed result can still be its result. */
export const TYPED_RESULT_WINDOW_MS = 2 * 3_600_000;

export interface TypedResultGame {
  table: TableResponse;
  match: TableMatchResponse;
  /** The end the submit form's team 1 played at. */
  team1End: TableEnd;
}

/**
 * Unclaimed table games a result typed on Submit could be: the same score,
 * either way round (that also says which end each team played), ended within
 * the window. Newest first. A tie can't say who played where, so it never
 * matches.
 */
export function tableGamesMatching(
  tables: TableWithUnclaimed[],
  team1Score: number,
  team2Score: number,
  now = Date.now()
): TypedResultGame[] {
  if (team1Score === team2Score) return [];
  return tables
    .flatMap(({ table, unclaimed }) =>
      unclaimed.flatMap((match): TypedResultGame[] => {
        const ended = Date.parse(match.endedAt ?? match.startedAt);
        if (now - ended > TYPED_RESULT_WINDOW_MS) return [];
        if (match.scoreA === team1Score && match.scoreB === team2Score)
          return [{ table, match, team1End: 'A' }];
        if (match.scoreA === team2Score && match.scoreB === team1Score)
          return [{ table, match, team1End: 'B' }];
        return [];
      })
    )
    .sort(
      (a, b) =>
        Date.parse(b.match.endedAt ?? b.match.startedAt) -
        Date.parse(a.match.endedAt ?? a.match.startedAt)
    );
}

/**
 * The game of a refused typed-result claim as the table has it now, when its
 * score is no longer the one that was offered. Submit then offers it again,
 * with that score: left alone, the next Submit would find no game with the
 * typed score and rate it as a plain match, with the table's game still
 * waiting to be claimed (the same game, rated twice).
 *
 * Null when the game is no longer waiting, or was refused at the same score.
 * The ends are the same game's, so team 1's stays.
 */
export function gameAfterRefusal(
  offered: TypedResultGame,
  tables: TableWithUnclaimed[]
): TypedResultGame | null {
  const now = stillWaiting(offered, tables);
  return now &&
    (now.match.scoreA !== offered.match.scoreA ||
      now.match.scoreB !== offered.match.scoreB)
    ? now
    : null;
}

/** The game as the table has it now, while it still waits to be claimed. */
function stillWaiting(
  game: TypedResultGame,
  tables: TableWithUnclaimed[]
): TypedResultGame | null {
  for (const { table, unclaimed } of tables) {
    const match = unclaimed.find((m) => m.id === game.match.id);
    if (match) return { ...game, table, match };
  }
  return null;
}

/** A typed result's claim, refused because the table's score had changed. */
export interface RefusedClaim<Input> {
  input: Input;
  /** The game it was offered again as (gameAfterRefusal). */
  game: TypedResultGame;
  /** Why, in the page's words. */
  error: string;
}

/**
 * What Submit offers for a typed result: the table games at its score. When
 * there is none, the game an earlier claim of this result was refused for,
 * for as long as it waits (`refusal` says why it is offered). Closing that
 * offer and pressing Submit again must not rate the result beside the game.
 *
 * Only for the result as it was typed then: which end its team 1 played at
 * was read from it.
 */
export function gamesToOffer<
  Input extends { team1Score: number; team2Score: number },
>(
  tables: TableWithUnclaimed[],
  input: Input,
  refused: RefusedClaim<Input> | null,
  now = Date.now()
): { games: TypedResultGame[]; refusal?: string } {
  const games = tableGamesMatching(
    tables,
    input.team1Score,
    input.team2Score,
    now
  );
  if (games.length > 0 || !refused) return { games };
  const waiting =
    JSON.stringify(refused.input) === JSON.stringify(input) &&
    stillWaiting(refused.game, tables);
  return waiting ? { games: [waiting], refusal: refused.error } : { games };
}

/**
 * A typed result as a claim: each typed team at the end it played at. The
 * table's score per end decides who won, so swapping them rates the losers.
 */
export const claimTeams = <P>(
  [team1, team2]: P[][],
  team1End: TableEnd
): { end: TableEnd; players: P[] }[] => [
  { end: 'A', players: team1End === 'A' ? team1 : team2 },
  { end: 'B', players: team1End === 'A' ? team2 : team1 },
];

/**
 * The claim of a game as its claimer saw it. The score goes along, so the API
 * refuses (409) to rate a result that changed after they looked: a late goal
 * or an undo.
 */
export const claimRequest = (
  shown: Pick<TableMatchResponse, 'scoreA' | 'scoreB'>,
  teams: ClaimTableMatchRequest['teams']
): ClaimTableMatchRequest => ({
  teams,
  expectedScoreA: shown.scoreA,
  expectedScoreB: shown.scoreB,
});

/** Why the API refused a claim, in the page's words. */
export const claimRefusalText = (apiMessage: string) =>
  /score changed/i.test(apiMessage)
    ? 'The score at the table changed. Check it and try again.'
    : apiMessage;
