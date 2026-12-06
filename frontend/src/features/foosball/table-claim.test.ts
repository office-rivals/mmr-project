import { QueryClient, QueryObserver } from '@tanstack/react-query';
import { expect, it } from 'vitest';
import { claimFallback } from './table-claim';

type Data = Parameters<typeof claimFallback>[0];
const loaded = (match: { id: string } | null, leagueId = 'l1') =>
  ({ live: { table: { name: 'Table 1', leagueId } }, match }) as Data;

it('keeps the claim form when a refetch fails after the table loaded', async () => {
  // The app's query defaults (src/router.tsx).
  const client = new QueryClient({
    defaultOptions: { queries: { staleTime: 60_000, retry: false } },
  });
  let calls = 0;
  const observer = new QueryObserver(client, {
    queryKey: ['foosball-claim', 't1', undefined],
    queryFn: async () => {
      if (++calls > 1) throw new Error('offline');
      return loaded({ id: 'm1' });
    },
  });
  const unsubscribe = observer.subscribe(() => {});
  await observer.refetch();
  await observer.refetch();
  const result = observer.getCurrentResult();
  unsubscribe();

  expect(result.isError).toBe(true);
  expect(claimFallback(result.data, 'l1')).toBeNull();
});

it('says why there is no claim form', () => {
  expect(claimFallback(undefined, 'l1')).toBe('Could not load that table.');
  expect(claimFallback(loaded({ id: 'm1' }, 'l2'), 'l1')).toContain(
    'belongs to another league'
  );
  expect(claimFallback(loaded(null), 'l1')).toContain(
    'No game at Table 1 is waiting'
  );
});
