import { isRedirect } from '@tanstack/react-router';
import { SILENT_AFTER_MS } from './format';
import type { ActiveMatchResponse } from '@/api-v3';
import type {
  LiveDevice,
  LiveTableResponse,
  TableEnd,
  TableMatchResponse,
  TablePlayerResponse,
  TableResponse,
} from './api';

type Scores = Pick<TableMatchResponse, 'scoreA' | 'scoreB'>;

export const nameOf = (p: TablePlayerResponse) =>
  p.displayName ?? p.username ?? '?';

/** The scoreboard's order; without a board A (Red by default) left. */
export const columns = (table: TableResponse): TableEnd[] =>
  table.scoreboardLeftEnd === 'B' ? ['B', 'A'] : ['A', 'B'];

/**
 * The team's name: the admin's per-table names (default Red / White). Team A
 * defends goal A, so the counter in goal A counts team B's goals.
 */
export const endLabel = (table: TableResponse, end: TableEnd) =>
  end === 'A' ? table.endLabelA : table.endLabelB;

export const otherEnd = (end: TableEnd): TableEnd => (end === 'A' ? 'B' : 'A');

export const scoreOf = (m: Scores, end: TableEnd) =>
  end === 'A' ? m.scoreA : m.scoreB;

/** "3 : 2", left : right in column order. */
const scoreText = (table: TableResponse, m: Scores) =>
  columns(table)
    .map((end) => scoreOf(m, end))
    .join(' : ');

/** The finished game's winner, for the check mark. */
export function winner(match: TableMatchResponse | null): TableEnd | null {
  if (!match || (match.status !== 'Finished' && match.status !== 'Submitted'))
    return null;
  if (match.scoreA === match.scoreB) return null;
  return match.scoreA > match.scoreB ? 'A' : 'B';
}

/** The one line under the score (ux Part A2.3). */
export function statusLine(
  table: TableResponse,
  match: TableMatchResponse | null,
  winningScore: number | null,
  now: number
) {
  if (!match || match.status === 'Discarded')
    return 'No game running. The next goal starts one.';
  if (match.status === 'Live') {
    // Whole minutes only: the game runs on goals, not on a clock.
    const min = Math.max(
      0,
      Math.floor((now - Date.parse(match.startedAt)) / 60_000)
    );
    return winningScore == null
      ? `${min} min`
      : `First to ${winningScore} · ${min} min`;
  }
  if (match.status === 'Submitted') return 'Saved to MMR';
  if (match.autoSubmitAt) {
    const s = Math.ceil((Date.parse(match.autoSubmitAt) - now) / 1000);
    return s > 0 ? `Game over · saving in ${s} s` : 'Game over · saving…';
  }
  const won = winner(match);
  return won ? `Game over · ${endLabel(table, won)} won` : 'Game over';
}

/** "Goal for White · 20 s ago · Anna"; after 5 min "Last goal 14:07". */
export function lastGoalText(
  table: TableResponse,
  match: TableMatchResponse | null,
  now: number,
  formatTime: (iso: string) => string
) {
  const goal = match?.lastGoal;
  if (!goal) return null;
  const age = now - Date.parse(goal.occurredAt);
  if (age >= 5 * 60_000) return `Last goal ${formatTime(goal.occurredAt)}`;
  // The age moves in 10 s steps, so the line doesn't tick.
  const ago =
    age < 10_000
      ? 'just now'
      : age < 60_000
        ? `${Math.floor(age / 10_000) * 10} s ago`
        : `${Math.floor(age / 60_000)} min ago`;
  const scorer = [...match.playersA, ...match.playersB].find(
    (p) => p.leaguePlayerId === goal.scorerLeaguePlayerId
  );
  return [
    `Goal for ${endLabel(table, goal.end)}`,
    ago,
    scorer && nameOf(scorer),
  ]
    .filter(Boolean)
    .join(' · ');
}

/** "Goal for White undone · now 2 : 3", the new score in column order. */
export const undoneText = (
  table: TableResponse,
  end: TableEnd,
  match: Scores
) => `Goal for ${endLabel(table, end)} undone · now ${scoreText(table, match)}`;

/**
 * The version New game sends, or null when the game its dialog showed is no
 * longer the one at the table (another game, score or status). Compared by
 * what the dialog showed, not by version: that also moves on a badge scan or
 * a claim of the previous game, which must not refuse the action.
 */
export function newGameVersion(
  shown: LiveTableResponse,
  live: LiveTableResponse
): number | null {
  const was = shown.match;
  const is = live.match;
  return was &&
    is &&
    is.id === was.id &&
    is.status === was.status &&
    is.scoreA === was.scoreA &&
    is.scoreB === was.scoreB
    ? live.version
    : null;
}

// The page calls it a matchmade game; the API, an active match.
const LINK_REFUSALS: [RegExp, string][] = [
  [
    /already being played on another table/i,
    'That game is already being played at another table.',
  ],
  [
    /finished and about to be submitted/i,
    'That game is over: its result is about to be saved.',
  ],
  [
    /just linked to another table/i,
    'That game was just started at another table.',
  ],
  [
    /table is already playing another/i,
    'This table is already playing another matchmade game.',
  ],
  [/active match not found/i, 'That game is no longer waiting to be played.'],
  [
    /not allowed to modify this active match/i,
    'Only its players or a moderator can start that game here.',
  ],
];

/**
 * The matchmade games the viewer may link to a table: their own, or all for a
 * moderator. The API refuses (403) the rest.
 */
export const linkableMatches = (
  matches: ActiveMatchResponse[],
  me: string | null,
  moderator: boolean
) =>
  matches.filter(
    (m) =>
      moderator ||
      m.teams.some((t) => t.players.some((p) => p.leaguePlayerId === me))
  );

/** Why the API refused to link a matchmade game here, in the page's words. */
export const linkRefusalText = (apiMessage: string) =>
  LINK_REFUSALS.find(([pattern]) => pattern.test(apiMessage))?.[1] ??
  apiMessage;

/**
 * A failed link for the page. `refused`: the API answered no, so the games
 * the page offers are out of date and it reloads them. Not when the request
 * itself failed: the reload would fail too, and replace the page.
 */
export const linkFailure = (status: number, apiMessage: string) => ({
  error: linkRefusalText(apiMessage),
  refused: status >= 400 && status < 500,
});

/**
 * The live feed is over. For good when the table is gone or access to it was
 * lost; signed out is asked again now and then (liveInterval).
 */
export type LiveEnd = { ended: 'not-found' | 'no-access' | 'signed-out' };

/** The API status that ends the feed, or null for a failure that may pass. */
export const liveEndFor = (status: number): LiveEnd | null =>
  status === 401
    ? { ended: 'signed-out' }
    : status === 403
      ? { ended: 'no-access' }
      : status === 404
        ? { ended: 'not-found' }
        : null;

export class LiveEnded extends Error {
  readonly reason: LiveEnd['ended'];

  constructor(reason: LiveEnd['ended']) {
    super(`The live feed ended: ${reason}`);
    this.name = 'LiveEnded';
    this.reason = reason;
  }
}

const isSignedOut = (error: unknown) =>
  error instanceof LiveEnded && error.reason === 'signed-out';

export const LIVE_ENDED_TEXT: Record<LiveEnd['ended'], string> = {
  'not-found': 'This table is no longer here.',
  // A 403: no longer a member. The table is still there, its list isn't theirs.
  'no-access': 'You no longer have access to this table.',
  'signed-out': 'You’re signed out.',
};

/**
 * One poll of the live feed. Its end (the table was deleted, the session is
 * over) is thrown as LiveEnded, so the page can say so; any other failure is
 * thrown as it came and retried ("Reconnecting…").
 *
 * One signed-out answer is not the end. The session cookie is short-lived
 * and refreshed by the page: a poll sent as a phone wakes can carry the old
 * one and be read as signed out while the user is not. So it is asked once
 * more, a little later, before the page says so. Not when the page already
 * says so (`last`, what the poll before this one ended on): then one answer
 * is enough to stay there.
 */
export async function pollLive(
  poll: () => Promise<LiveTableResponse | LiveEnd>,
  {
    last,
    confirmSignedOutAfterMs = 3000,
  }: { last?: unknown; confirmSignedOutAfterMs?: number } = {}
): Promise<LiveTableResponse> {
  const ask = () =>
    poll().catch((error): LiveEnd => {
      // Signed out, the auth guard answers a server function with its
      // redirect to the login page.
      if (isRedirect(error)) return { ended: 'signed-out' };
      throw error;
    });
  let answer = await ask();
  if (
    'ended' in answer &&
    answer.ended === 'signed-out' &&
    !isSignedOut(last)
  ) {
    await new Promise((done) => setTimeout(done, confirmSignedOutAfterMs));
    answer = await ask();
  }
  if ('ended' in answer) throw new LiveEnded(answer.ended);
  return answer;
}

/**
 * When to ask the live feed next, after `error` (null: an answer). Never
 * again once the table is gone or out of reach. Signed out is still asked,
 * slowly: the next answer clears it, so a session that was only being
 * refreshed, or is back, resumes the feed without a reload.
 */
export const liveInterval = (error: unknown): number | false =>
  !(error instanceof LiveEnded) ? 1000 : isSignedOut(error) ? 10_000 : false;

export type LiveChange = { type: 'goal' | 'undo'; end: TableEnd };

/** What changed between two answers: a goal (which end) or an undo. */
export function liveChange(
  prev: TableMatchResponse | null,
  next: TableMatchResponse | null
): LiveChange | null {
  if (!next) return null;
  const same = prev?.id === next.id;
  // A new match starts with its first goal.
  if (!same && next.status !== 'Live') return null;
  const base = same ? prev : { scoreA: 0, scoreB: 0 };
  const dA = next.scoreA - base.scoreA;
  const dB = next.scoreB - base.scoreB;
  if (same && dA < 0 && dB === 0) return { type: 'undo', end: 'A' };
  if (same && dB < 0 && dA === 0) return { type: 'undo', end: 'B' };
  if (dA > 0 && dB === 0) return { type: 'goal', end: 'A' };
  if (dB > 0 && dA === 0) return { type: 'goal', end: 'B' };
  return null;
}

/**
 * Why goals may have stopped counting, for the players (offline, low
 * battery, a stuck ball). A counter is named by the goalkeeper in front of
 * it: "Goal counter behind the Red goalkeeper: battery low".
 */
export function deviceTroubleLines(
  table: TableResponse,
  devices: LiveDevice[],
  now: number
) {
  return devices.flatMap((d) => {
    const seen = d.lastSeenAt ? Date.parse(d.lastSeenAt) : NaN;
    const offline = !(now - seen < SILENT_AFTER_MS);
    if (d.role === 'Scoreboard')
      return [
        offline && 'The scoreboard is offline',
        d.lowBatt && 'Scoreboard: battery low',
      ].filter((line): line is string => !!line);
    // The counter in goal X sits behind team X's goalkeeper.
    // No possessives: any name works.
    const keeper = d.end
      ? `the ${endLabel(table, d.end)} goalkeeper`
      : 'a goalkeeper';
    return [
      offline && `Goal counter behind ${keeper} is offline`,
      d.beamHealth === 'blocked' && `Ball stuck behind ${keeper}?`,
      d.lowBatt && `Goal counter behind ${keeper}: battery low`,
    ].filter((line): line is string => !!line);
  });
}
