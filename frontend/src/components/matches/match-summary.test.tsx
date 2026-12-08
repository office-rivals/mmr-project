import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { WeekSummaryCompact } from './match-summary';
import type { MatchResponse } from '@/api-v3';

const now = Date.parse('2026-03-10T12:00:00Z');

function win(delta: number | null): MatchResponse {
  const playedAt = '2026-03-09T12:00:00Z';
  const team = (id: string, index: number, isWinner: boolean) => ({
    id: `t-${index}`,
    index,
    score: isWinner ? 10 : 5,
    isWinner,
    players: [
      {
        id: `${id}-p`,
        leaguePlayerId: id,
        index: 0,
        ratingDelta: delta == null ? null : isWinner ? delta : -delta,
      },
    ],
  });
  return {
    id: 'm',
    leagueId: 'l',
    seasonId: 's',
    source: 'Manual' as MatchResponse['source'],
    playedAt,
    recordedAt: playedAt,
    createdAt: playedAt,
    teams: [team('me', 0, true), team('them', 1, false)],
  };
}

function mmrCell(matches: MatchResponse[]) {
  const markup = renderToStaticMarkup(
    <WeekSummaryCompact matches={matches} me="me" now={now} showMmr />
  );
  const cell = /<dt[^>]*>MMR<\/dt><dd class="([^"]*)">([^<]*)<\/dd>/.exec(
    markup
  );
  expect(cell).not.toBeNull();
  return { className: cell![1], text: cell![2] };
}

describe('WeekSummaryCompact', () => {
  it('shows a dash for a week of placement matches', () => {
    const cell = mmrCell([win(null), win(null)]);
    expect(cell.text).toBe('—');
    expect(cell.className).not.toMatch(/text-(green|red)-400/);
  });

  it('sums the week when matches carry a change', () => {
    const cell = mmrCell([win(12), win(12)]);
    expect(cell.text).toBe('+24');
    expect(cell.className).toContain('text-green-400');
  });

  it('shows 0 for a week without matches', () => {
    expect(mmrCell([]).text).toBe('0');
  });
});
