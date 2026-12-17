import { useQuery } from '@tanstack/react-query';
import { Link, createFileRoute } from '@tanstack/react-router';
import { HttpErrorView } from '@/components/http-error-view';
import { PageTitle } from '@/components/page-title';
import { Button } from '@/components/ui/button';
import { OccupancyBadge } from '@/features/foosball/occupancy';
import { unclaimedQuery } from '@/features/foosball/unclaimed';
import { cn } from '@/lib/utils';

export const Route = createFileRoute('/_authed/$orgSlug/$leagueSlug/tables/')({
  // Fetched into the page's query: `initialData` alone loses to an older
  // answer still in the cache from the last visit.
  loader: ({ context: { league, queryClient } }) =>
    queryClient.fetchQuery({
      ...unclaimedQuery(league.orgId, league.leagueId),
      staleTime: 0,
    }),
  errorComponent: HttpErrorView,
  component: TablesPage,
});

function TablesPage() {
  const { league } = Route.useRouteContext();
  const { orgSlug, leagueSlug } = Route.useParams();
  // Kept fresh so players can check a table is free before walking over.
  const {
    data: tables,
    isError,
    isPaused,
  } = useQuery({
    ...unclaimedQuery(league.orgId, league.leagueId),
    initialData: Route.useLoaderData(),
    refetchInterval: 15_000,
  });
  // A list that can't refresh must not look current: "Free" may be long gone.
  const stale = isError || isPaused;
  return (
    <div className="flex flex-col gap-4">
      <div className="flex items-center justify-between gap-2">
        <PageTitle>Tables</PageTitle>
        {/* The table-aware submit page, while it is rolled out. */}
        <Button variant="outline" asChild>
          <Link
            to="/$orgSlug/$leagueSlug/submit-table"
            params={{ orgSlug, leagueSlug }}
            search={{ table: undefined, match: undefined }}
          >
            Submit match
          </Link>
        </Button>
      </div>
      {stale && (
        <p className="-mt-2 text-center text-sm" role="status">
          Reconnecting…
        </p>
      )}
      {tables.map(({ table, unclaimed }) => (
        <Link
          key={table.id}
          to="/$orgSlug/$leagueSlug/tables/$tableId"
          params={{ orgSlug, leagueSlug, tableId: table.id }}
          className="flex items-center justify-between gap-2 rounded-lg border bg-card p-4 hover:bg-accent/40"
        >
          <span className="flex flex-wrap items-center gap-2">
            <span className="font-medium">{table.name}</span>
            <span className={cn(stale && 'opacity-40')}>
              <OccupancyBadge table={table} />
            </span>
          </span>
          {unclaimed.length > 0 && (
            <span className="text-sm text-muted-foreground">
              {unclaimed.length} to claim
            </span>
          )}
        </Link>
      ))}
      {tables.length === 0 && (
        <p className="text-center text-sm text-muted-foreground">
          No tables set up yet.
        </p>
      )}
    </div>
  );
}
