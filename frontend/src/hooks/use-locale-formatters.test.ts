import { afterEach, expect, it, vi } from 'vitest';
import { createFormatters } from './use-locale-formatters';

afterEach(() => vi.unstubAllEnvs());

it('shows a calendar date as that day for a viewer west of UTC', () => {
  vi.stubEnv('TZ', 'America/New_York');
  const { formatDate, formatCalendarDate } = createFormatters({
    locale: 'en-US',
  });
  const options = { day: 'numeric', month: 'short' } as const;
  // As an instant, UTC midnight is the evening before in New York.
  expect(formatDate('2026-10-12', '—', options)).toBe('Oct 11');
  expect(formatCalendarDate('2026-10-12', '—', options)).toBe('Oct 12');
});
