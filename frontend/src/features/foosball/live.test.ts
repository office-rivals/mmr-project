import { QueryClient, QueryObserver } from '@tanstack/react-query';
import { redirect } from '@tanstack/react-router';
import { expect, it } from 'vitest';
import {
  LiveEnded,
  columns,
  deviceTroubleLines,
  lastGoalText,
  linkFailure,
  linkRefusalText,
  linkableMatches,
  liveChange,
  liveEndFor,
  liveInterval,
  newGameVersion,
  pollLive,
  statusLine,
  undoneText,
  winner,
} from './live';
import type { ActiveMatchResponse } from '@/api-v3';
import type {
  LiveTableResponse,
  TableMatchResponse,
  TableResponse,
} from './api';

const now = Date.parse('2026-10-17T10:00:00Z');
const ago = (ms: number) => new Date(now - ms).toISOString();
const table = {
  endLabelA: 'Red',
  endLabelB: 'White',
  scoreboardLeftEnd: null,
} as TableResponse;
const match = (
  extra: Partial<TableMatchResponse> = {}
): TableMatchResponse => ({
  id: 'm1',
  tableId: 't1',
  status: 'Live',
  startedAt: ago(7.5 * 60_000),
  scoreA: 3,
  scoreB: 2,
  playersA: [{ leaguePlayerId: 'p1', displayName: 'Anna' }],
  playersB: [],
  lastGoal: { id: 'g5', end: 'A', occurredAt: ago(25_000) },
  ...extra,
});
const time = (iso: string) => iso.slice(11, 16);

it('orders the columns A | B without a board, else as the board', () => {
  expect(columns(table)).toEqual(['A', 'B']);
  expect(columns({ ...table, scoreboardLeftEnd: 'B' })).toEqual(['B', 'A']);
});

it('says where the game is', () => {
  expect(statusLine(table, match(), 10, now)).toBe('First to 10 · 7 min');
  expect(statusLine(table, match(), null, now)).toBe('7 min');
  expect(
    statusLine(
      table,
      match({ status: 'Finished', autoSubmitAt: ago(-5_500) }),
      10,
      now
    )
  ).toBe('Game over · saving in 6 s');
  expect(
    statusLine(table, match({ status: 'Finished', scoreA: 2 }), 10, now)
  ).toBe('Game over');
  expect(statusLine(table, match({ status: 'Submitted' }), 10, now)).toBe(
    'Saved to MMR'
  );
  expect(statusLine(table, null, 10, now)).toBe(
    'No game running. The next goal starts one.'
  );
});

it('names the last goal, its age in 10 s steps, and the scorer', () => {
  expect(lastGoalText(table, match(), now, time)).toBe(
    'Goal for Red · 20 s ago'
  );
  const scored = match({
    lastGoal: {
      id: 'g',
      end: 'A',
      scorerLeaguePlayerId: 'p1',
      occurredAt: ago(3_000),
    },
  });
  expect(lastGoalText(table, scored, now, time)).toBe(
    'Goal for Red · just now · Anna'
  );
  const old = match({
    lastGoal: { id: 'g', end: 'B', occurredAt: '2026-10-17T09:50:00Z' },
  });
  expect(lastGoalText(table, old, now, time)).toBe('Last goal 09:50');
});

it('says a goal was undone, in column order', () => {
  expect(undoneText(table, 'B', match())).toBe(
    'Goal for White undone · now 3 : 2'
  );
  expect(undoneText({ ...table, scoreboardLeftEnd: 'B' }, 'A', match())).toBe(
    'Goal for Red undone · now 2 : 3'
  );
});

it('tells a goal from an undo', () => {
  expect(liveChange(match(), match({ scoreB: 3 }))).toEqual({
    type: 'goal',
    end: 'B',
  });
  expect(liveChange(match(), match({ scoreA: 2 }))).toEqual({
    type: 'undo',
    end: 'A',
  });
  expect(liveChange(null, match({ id: 'm2', scoreA: 1, scoreB: 0 }))).toEqual({
    type: 'goal',
    end: 'A',
  });
  expect(liveChange(match(), match())).toBeNull();
  expect(liveChange(match(), null)).toBeNull();
  // A jump to another game that is already over is no goal just scored.
  expect(
    liveChange(
      match(),
      match({ id: 'm2', status: 'Finished', scoreA: 1, scoreB: 0 })
    )
  ).toBeNull();
});

it('marks the winner only once the game is over', () => {
  expect(winner(match())).toBeNull();
  expect(winner(match({ status: 'Finished', scoreA: 10 }))).toBe('A');
  expect(
    statusLine(table, match({ status: 'Finished', scoreB: 10 }), 10, now)
  ).toBe('Game over · White won');
});

it('tells the players why goals may not count', () => {
  expect(
    deviceTroubleLines(
      table,
      [
        { end: 'B', role: 'Goal', lowBatt: true, lastSeenAt: ago(60_000) },
        {
          end: 'A',
          role: 'Goal',
          lowBatt: false,
          beamHealth: 'blocked',
          lastSeenAt: ago(60_000),
        },
        { end: 'A', role: 'Goal', lowBatt: false, lastSeenAt: ago(60_000) },
        { role: 'Scoreboard', lowBatt: false, lastSeenAt: ago(40 * 3.6e6) },
        // Claimed but never heard from.
        { end: 'B', role: 'Goal', lowBatt: false },
      ],
      now
    )
  ).toEqual([
    'Goal counter behind the White goalkeeper: battery low',
    'Ball stuck behind the Red goalkeeper?',
    'The scoreboard is offline',
    'Goal counter behind the White goalkeeper is offline',
  ]);
  expect(deviceTroubleLines(table, [], now)).toEqual([]);
});

it('lets New game through only for the game and score its dialog showed', () => {
  const answer = (version: number, m: TableMatchResponse | null) =>
    ({ version, match: m }) as LiveTableResponse;
  const shown = answer(7, match());

  // Something else moved the version (a badge scan, a claim of the last
  // game): the same game goes ahead, on the version the table has now.
  expect(newGameVersion(shown, answer(9, match()))).toBe(9);

  expect(newGameVersion(shown, answer(8, match({ scoreB: 3 })))).toBeNull();
  expect(newGameVersion(shown, answer(8, match({ id: 'm2' })))).toBeNull();
  expect(
    newGameVersion(shown, answer(8, match({ status: 'Finished' })))
  ).toBeNull();
  expect(newGameVersion(shown, answer(8, null))).toBeNull();
});

it("says in the page's words why a matchmade game can't be linked", () => {
  // The API's texts (TableMatchService.LinkActiveMatchAsync).
  expect(
    linkRefusalText(
      "This active match's game is finished and about to be submitted"
    )
  ).toBe('That game is over: its result is about to be saved.');
  expect(
    linkRefusalText('This active match was just linked to another table')
  ).toBe('That game was just started at another table.');
  expect(
    linkRefusalText(
      'This active match is already being played on another table'
    )
  ).toBe('That game is already being played at another table.');
  expect(
    linkRefusalText('The table is already playing another active match')
  ).toBe('This table is already playing another matchmade game.');
  expect(linkRefusalText('Active match not found')).toBe(
    'That game is no longer waiting to be played.'
  );
  expect(
    linkRefusalText('You are not allowed to modify this active match')
  ).toBe('Only its players or a moderator can start that game here.');
  // Anything else keeps the API's own message.
  expect(linkRefusalText('Failed to link the match')).toBe(
    'Failed to link the match'
  );
});

it('offers a matchmade game to its players and moderators only', () => {
  const game = (id: string, ...teams: string[][]) =>
    ({
      id,
      teams: teams.map((players, index) => ({
        index,
        players: players.map((leaguePlayerId) => ({ leaguePlayerId })),
      })),
    }) as ActiveMatchResponse;
  const games = [
    game('mine', ['a', 'b'], ['c', 'me']),
    game('theirs', ['a', 'b'], ['c', 'd']),
  ];
  const ids = (me: string | null, moderator: boolean) =>
    linkableMatches(games, me, moderator).map((m) => m.id);
  expect(ids('me', false)).toEqual(['mine']);
  expect(ids(null, false)).toEqual([]);
  expect(ids(null, true)).toEqual(['mine', 'theirs']);
});

it('reloads the matchmade games after a refusal, not after a failed request', () => {
  expect(
    linkFailure(409, 'This active match was just linked to another table')
  ).toEqual({
    error: 'That game was just started at another table.',
    refused: true,
  });
  expect(linkFailure(404, 'Active match not found').refused).toBe(true);
  // No answer from the API (getApiErrorDetails' fallback).
  expect(linkFailure(500, 'Failed to link the match')).toEqual({
    error: 'Failed to link the match',
    refused: false,
  });
});

it('ends the live feed on a definite answer, and only then', async () => {
  expect(liveEndFor(404)).toEqual({ ended: 'not-found' });
  // No longer a member: the table is still there, so it isn't "gone".
  expect(liveEndFor(403)).toEqual({ ended: 'no-access' });
  expect(liveEndFor(401)).toEqual({ ended: 'signed-out' });
  // The API is down or slow: worth asking again.
  expect(liveEndFor(500)).toBeNull();
  expect(liveEndFor(503)).toBeNull();

  const answer = { version: 7, match: match() } as LiveTableResponse;
  expect(await pollLive(async () => answer)).toBe(answer);

  // The table was deleted.
  await expect(
    pollLive(async () => ({ ended: 'not-found' }))
  ).rejects.toMatchObject({ name: 'LiveEnded', reason: 'not-found' });
  // Signed out: the auth guard answers the server function with a redirect.
  await expect(
    pollLive(() => Promise.reject(redirect({ href: '/login' })), {
      confirmSignedOutAfterMs: 0,
    })
  ).rejects.toBeInstanceOf(LiveEnded);
  // Anything else stays the failure it was, to be retried.
  const offline = new Error('Failed to fetch');
  await expect(pollLive(() => Promise.reject(offline))).rejects.toBe(offline);
});

it('resumes the live feed when a signed-out answer does not hold', async () => {
  const signedOut = () => Promise.reject(redirect({ href: '/login' }));
  const answer = (version: number) =>
    ({ version, match: match() }) as LiveTableResponse;
  // As the page asks: `last` is what the poll before ended on.
  const key = ['foosball-live', 't1'];
  const client = new QueryClient();
  let asked = 0;
  const answers = (polls: (() => Promise<LiveTableResponse>)[]) => () =>
    pollLive(() => (asked++, polls.shift()!()), {
      last: client.getQueryState(key)?.error,
      confirmSignedOutAfterMs: 0,
    });

  // Once, e.g. the session cookie was being refreshed as the phone woke:
  // asked again, and the feed never ended.
  expect((await answers([signedOut, async () => answer(2)])()).version).toBe(2);
  asked = 0;

  // Twice: the page says so, keeps asking slowly, and is back on an answer.
  const observer = new QueryObserver(client, {
    queryKey: key,
    queryFn: answers([signedOut, signedOut, signedOut, async () => answer(3)]),
    initialData: answer(1),
    // Only the refetches below ask.
    staleTime: Infinity,
    retry: false,
  });
  const unsubscribe = observer.subscribe(() => {});
  await observer.refetch();
  const ended = observer.getCurrentResult().error;
  expect(ended).toMatchObject({ name: 'LiveEnded', reason: 'signed-out' });
  expect(liveInterval(ended)).toBe(10_000);
  expect(asked).toBe(2);

  // Each slow poll is one request: what the page already says isn't
  // confirmed again.
  await observer.refetch();
  expect(asked).toBe(3);
  expect(liveInterval(observer.getCurrentResult().error)).toBe(10_000);

  await observer.refetch();
  const resumed = observer.getCurrentResult();
  unsubscribe();
  expect(resumed.data?.version).toBe(3);
  expect(resumed.error).toBeNull();
  expect(liveInterval(resumed.error)).toBe(1000);

  // The table is gone or out of reach: no answer will be another.
  expect(liveInterval(new LiveEnded('not-found'))).toBe(false);
  expect(liveInterval(new LiveEnded('no-access'))).toBe(false);
  // A failure that may pass is asked again as before.
  expect(liveInterval(new Error('Failed to fetch'))).toBe(1000);
});
