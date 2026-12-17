import { describe, expect, it } from 'vitest';
import {
  TYPED_RESULT_WINDOW_MS,
  claimRefusalText,
  claimRequest,
  claimTeams,
  gameAfterRefusal,
  gamesToOffer,
  tableGamesMatching,
} from './unclaimed';
import type { TableMatchResponse, TableResponse } from './api';
import type { TableWithUnclaimed } from './unclaimed';

const NOW = Date.parse('2026-11-04T12:00:00Z');
const ago = (ms: number) => new Date(NOW - ms).toISOString();

const table = (id: string) => ({ id, name: id }) as TableResponse;
const game = (id: string, scoreA: number, scoreB: number, endedMsAgo: number) =>
  ({
    id,
    scoreA,
    scoreB,
    startedAt: ago(endedMsAgo + 600_000),
    endedAt: ago(endedMsAgo),
  }) as TableMatchResponse;

const tables = (
  ...entries: [string, TableMatchResponse[]][]
): TableWithUnclaimed[] =>
  entries.map(([id, unclaimed]) => ({ table: table(id), unclaimed }));

const ids = (list: TableWithUnclaimed[], s1: number, s2: number) =>
  tableGamesMatching(list, s1, s2, NOW).map((g) => [g.match.id, g.team1End]);

describe('tableGamesMatching', () => {
  it('matches the score either way round, which places team 1', () => {
    const list = tables(['t1', [game('m1', 10, 7, 60_000)]]);
    expect(ids(list, 10, 7)).toEqual([['m1', 'A']]);
    expect(ids(list, 7, 10)).toEqual([['m1', 'B']]);
  });

  it('ignores another score', () => {
    expect(ids(tables(['t1', [game('m1', 10, 7, 60_000)]]), 10, 6)).toEqual([]);
  });

  it('only matches games that ended within the window', () => {
    const list = tables([
      't1',
      [
        game('in', 10, 7, TYPED_RESULT_WINDOW_MS),
        game('out', 10, 7, TYPED_RESULT_WINDOW_MS + 1),
      ],
    ]);
    expect(ids(list, 10, 7)).toEqual([['in', 'A']]);
  });

  it('offers every candidate across tables, newest first', () => {
    const list = tables(
      ['t1', [game('older', 10, 7, 30 * 60_000)]],
      ['t2', [game('newer', 7, 10, 2 * 60_000)]]
    );
    expect(ids(list, 10, 7)).toEqual([
      ['newer', 'B'],
      ['older', 'A'],
    ]);
  });

  it('never matches a tie: it cannot say who played where', () => {
    expect(ids(tables(['t1', [game('m1', 5, 5, 60_000)]]), 5, 5)).toEqual([]);
  });
});

describe('claimTeams', () => {
  const typed = [
    ['alice', 'bob'],
    ['carol', 'dave'],
  ];

  it('seats each typed team at the end it played at', () => {
    expect(claimTeams(typed, 'A')).toEqual([
      { end: 'A', players: ['alice', 'bob'] },
      { end: 'B', players: ['carol', 'dave'] },
    ]);
    expect(claimTeams(typed, 'B')).toEqual([
      { end: 'A', players: ['carol', 'dave'] },
      { end: 'B', players: ['alice', 'bob'] },
    ]);
  });
});

describe('claimRequest', () => {
  it('sends the score the claimer was shown', () => {
    const teams = claimTeams([[], []], 'A');
    expect(claimRequest(game('m1', 10, 7, 60_000), teams)).toEqual({
      teams,
      expectedScoreA: 10,
      expectedScoreB: 7,
    });
  });

  it("says in the page's words that the score changed", () => {
    // The API's text (TableMatchService.ClaimMatchAsync).
    expect(claimRefusalText('The score changed: check it and try again')).toBe(
      'The score at the table changed. Check it and try again.'
    );
    // Typed in on Submit meanwhile: a 409 too, but not a changed score.
    const recorded =
      'This game is already recorded: someone submitted the same players and score after it was played.';
    expect(claimRefusalText(recorded)).toBe(recorded);
    expect(claimRefusalText('This match is too old to claim')).toBe(
      'This match is too old to claim'
    );
  });
});

describe('gameAfterRefusal', () => {
  // The typed 10–7 was offered as m1; the claim was refused.
  const [offered] = tableGamesMatching(
    tables(['t1', [game('m1', 7, 10, 60_000)]]),
    10,
    7,
    NOW
  );

  it('offers the game again at the score the table has now', () => {
    // A late goal: 7–10 became 8–10. No game has the typed score any more.
    const now = tables(
      ['t2', [game('m2', 3, 10, 60_000)]],
      ['t1', [game('m1', 8, 10, 60_000)]]
    );
    expect(tableGamesMatching(now, 10, 7, NOW)).toEqual([]);
    expect(gameAfterRefusal(offered, now)).toMatchObject({
      table: { id: 't1' },
      match: { id: 'm1', scoreA: 8, scoreB: 10 },
      // The same game: the typed team 1 still played at end B.
      team1End: 'B',
    });
  });

  it('does not when the score is the same, or the game no longer waits', () => {
    expect(
      gameAfterRefusal(offered, tables(['t1', [game('m1', 7, 10, 60_000)]]))
    ).toBeNull();
    expect(
      gameAfterRefusal(offered, tables(['t1', [game('m2', 8, 10, 60_000)]]))
    ).toBeNull();
    expect(gameAfterRefusal(offered, [])).toBeNull();
  });
});

describe('gamesToOffer', () => {
  // 10–7 was typed and offered as m1 (7–10). A late goal made it 8–10: the
  // claim was refused and the game offered again at that score.
  const typed = {
    team1Score: 10,
    team2Score: 7,
    slots: { team1_player1: 'a' },
  };
  const [offered] = tableGamesMatching(
    tables(['t1', [game('m1', 7, 10, 60_000)]]),
    10,
    7,
    NOW
  );
  const waits = tables(['t1', [game('m1', 8, 10, 60_000)]]);
  const refused = {
    input: typed,
    game: gameAfterRefusal(offered, waits)!,
    error: 'The score at the table changed. Check it and try again.',
  };

  it('offers the refused game again when its offer was closed and Submit pressed', () => {
    // The form gives a new object each time; no game has the typed score.
    const again = structuredClone(typed);
    expect(gamesToOffer(waits, again, null, NOW)).toEqual({ games: [] });
    const { games, refusal } = gamesToOffer(waits, again, refused, NOW);
    expect(games).toMatchObject([
      { match: { id: 'm1', scoreA: 8, scoreB: 10 }, team1End: 'B' },
    ]);
    expect(refusal).toBe(refused.error);

    // At the score it has by then.
    const later = tables(['t1', [game('m1', 9, 10, 60_000)]]);
    expect(gamesToOffer(later, again, refused, NOW).games[0].match.scoreA).toBe(
      9
    );
  });

  it('offers a game at the typed score as usual', () => {
    const both = tables(
      ['t1', [game('m1', 8, 10, 60_000)]],
      ['t2', [game('m2', 10, 7, 60_000)]]
    );
    const { games, refusal } = gamesToOffer(both, typed, refused, NOW);
    expect(games.map((g) => g.match.id)).toEqual(['m2']);
    expect(refusal).toBeUndefined();
  });

  it('does not once the game no longer waits, or for another typed result', () => {
    expect(gamesToOffer([], typed, refused, NOW)).toEqual({ games: [] });
    // Other players or scores: its team 1 may have played at the other end.
    const other = { ...typed, slots: { team1_player1: 'b' } };
    expect(gamesToOffer(waits, other, refused, NOW)).toEqual({ games: [] });
  });
});
