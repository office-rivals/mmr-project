import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import {
  ClaimForm,
  pickClaimMatch,
  rematchFromTable,
  team1EndFor,
  toPlayerRequest,
} from './claim-form';
import type { LeaguePlayerResponse } from '@/api-v3';
import type { TableMatchResponse, TableResponse } from './api';

const table: TableResponse = {
  id: 't1',
  name: 'Table 1',
  leagueId: 'l1',
  endLabelA: 'Window',
  endLabelB: 'Door',
  scoreboardLeftEnd: 'B',
  hasScoreboard: true,
  soundVolume: 2,
  shortCode: 'ABCDEFGHJK',
  createdAt: '2026-10-14T00:00:00Z',
  occupancy: {
    status: 'Free',
    since: null,
    reason: null,
    scoreA: null,
    scoreB: null,
    rosterCount: null,
    rosterSize: null,
  },
};
const match = { id: 'm1', scoreA: 10, scoreB: 7 } as TableMatchResponse;
const player = (id: string) =>
  ({ id, displayName: `Player ${id}` }) as LeaguePlayerResponse;
const players = ['p1', 'p2', 'p3', 'p4'].map(player);

const render = (teamSize: number, previousMatch: TableMatchResponse | null) =>
  renderToStaticMarkup(
    <ClaimForm
      table={table}
      match={match}
      previousMatch={previousMatch}
      leagueId="l1"
      teamSize={teamSize}
      myLeaguePlayerId="p1"
      players={players}
      members={[]}
      submitting={false}
      onSubmit={() => {}}
    />
  );

describe('ClaimForm', () => {
  it("shows the table's score in scoreboard order, then the submit page's team step", () => {
    const markup = render(2, null);
    expect(markup.indexOf('Door')).toBeLessThan(markup.indexOf('Window'));
    expect(markup).toContain('Teams');
    expect(markup).toContain('You');
    // No pickers of its own: no chips, end labels or swap.
    expect(markup).not.toContain('player 1');
    expect(markup).not.toContain('Swap teams');
  });

  it('offers the rematch only when you played the last line-up and it fits', () => {
    const previous = {
      playersA: [{ leaguePlayerId: 'p3' }, { leaguePlayerId: 'p4' }],
      playersB: [{ leaguePlayerId: 'p2' }, { leaguePlayerId: 'p1' }],
    } as TableMatchResponse;
    expect(render(2, previous)).toContain('Rematch');
    expect(render(1, previous)).not.toContain('Rematch');
  });
});

describe('rematchFromTable', () => {
  it('puts you first in team 1, whichever end you played', () => {
    const previous = {
      playersA: [{ leaguePlayerId: 'p3' }, { leaguePlayerId: 'p4' }],
      playersB: [{ leaguePlayerId: 'p2' }, { leaguePlayerId: 'p1' }],
    } as TableMatchResponse;
    const rematch = rematchFromTable(previous, 'p1', players, 2);
    expect(rematch?.team1.map((p) => p.id)).toEqual(['p1', 'p2']);
    expect(rematch?.team2.map((p) => p.id)).toEqual(['p3', 'p4']);
  });

  it("is null when you didn't play or a player is outside the league", () => {
    const previous = {
      playersA: [{ leaguePlayerId: 'p1' }],
      playersB: [{ leaguePlayerId: 'other-league' }],
    } as TableMatchResponse;
    expect(rematchFromTable(previous, 'p1', players, 1)).toBeNull();
    expect(rematchFromTable(previous, 'p2', players, 1)).toBeNull();
  });
});

describe('team1EndFor', () => {
  const won = (scoreA: number, scoreB: number) => ({ scoreA, scoreB });

  it('maps "We won" to the winning end and "They won" to the other', () => {
    expect(team1EndFor(won(10, 7), 'we')).toBe('A');
    expect(team1EndFor(won(10, 7), 'they')).toBe('B');
    expect(team1EndFor(won(4, 10), 'we')).toBe('B');
    expect(team1EndFor(won(4, 10), 'they')).toBe('A');
  });

  it('asks a tie by end, and drops a choice the score no longer fits', () => {
    expect(team1EndFor(won(5, 5), 'B')).toBe('B');
    expect(team1EndFor(won(5, 5), 'we')).toBeNull();
    expect(team1EndFor(won(10, 7), 'A')).toBeNull();
    expect(team1EndFor(won(10, 7), null)).toBeNull();
  });
});

it('maps picker slots to submit-match player refs', () => {
  expect(toPlayerRequest({ kind: 'league', player: player('p1') })).toEqual({
    leaguePlayerId: 'p1',
  });
  expect(
    toPlayerRequest({ kind: 'member', member: { id: 'm1' } as never })
  ).toEqual({ organizationMembershipId: 'm1' });
  expect(
    toPlayerRequest({ kind: 'new', displayName: 'Ny', username: '', email: '' })
  ).toEqual({
    newPlayer: { displayName: 'Ny', username: undefined, email: undefined },
  });
});

describe('pickClaimMatch', () => {
  const m = (id: string, extra: Partial<TableMatchResponse> = {}) =>
    ({
      id,
      status: 'Finished',
      scoreA: 10,
      scoreB: 7,
      ...extra,
    }) as TableMatchResponse;
  const running = m('live', { status: 'Live', scoreA: 3, scoreB: 2 });

  it('takes the requested match only if it is still claimable', () => {
    expect(pickClaimMatch([m('a'), m('b')], null, 'b')?.id).toBe('b');
    expect(pickClaimMatch([m('a')], null, 'gone')).toBeNull();
  });

  it('defaults to the newest claimable, then the unlinked running game', () => {
    expect(pickClaimMatch([m('a'), m('b')], running, undefined)?.id).toBe('a');
    expect(pickClaimMatch([], running, undefined)?.id).toBe('live');
    expect(pickClaimMatch([], running, 'live')?.id).toBe('live');
  });

  it('never offers a linked or scoreless running game', () => {
    expect(
      pickClaimMatch([], { ...running, activeMatchId: 'am1' }, undefined)
    ).toBeNull();
    expect(
      pickClaimMatch([], { ...running, scoreA: 0, scoreB: 0 }, undefined)
    ).toBeNull();
  });
});
