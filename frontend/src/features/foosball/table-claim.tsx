import { useRef, useState } from 'react';
import { useMutation, useQuery } from '@tanstack/react-query';
import { createServerFn } from '@tanstack/react-start';
import { PageTitle } from '@/components/page-title';
import { Alert } from '@/components/ui/alert';
import { failServerAction } from '@/lib/server/action-result';
import { getApiErrorDetails } from '@/lib/server/apiError';
import { requireApiClientV3 } from '@/lib/server/apiClientV3';
import { ClaimForm, pickClaimMatch } from './claim-form';
import { claimRefusalText, claimRequest } from './unclaimed';
import type { ReactNode } from 'react';
import type {
  LeaguePlayerResponse,
  OrganizationMemberResponse,
} from '@/api-v3';
import type {
  ClaimTableMatchRequest,
  LiveTableResponse,
  TableMatchResponse,
} from './api';

interface TableClaimData {
  live: LiveTableResponse;
  match: TableMatchResponse | null;
}

/**
 * Why there is no claim form, or null when there is one. Only a load that
 * left no data is an error: a failed refetch keeps what was loaded, and the
 * half-filled form with it.
 */
export function claimFallback(
  data: TableClaimData | undefined,
  leagueId: string
): string | null {
  if (!data) return 'Could not load that table.';
  const { table } = data.live;
  // A table's games are rated in the table's own league only.
  if (table.leagueId !== leagueId)
    return `${table.name} belongs to another league: its games are saved there.`;
  if (!data.match)
    return `No game at ${table.name} is waiting to be saved. It may already be saved, or too old to claim.`;
  return null;
}

const loadTableClaimFn = createServerFn({ method: 'GET' })
  .validator(
    (input: { orgId: string; tableId: string; matchId?: string }) => input
  )
  .handler(async ({ data }): Promise<TableClaimData> => {
    const { foosballApi } = await requireApiClientV3();
    const [live, claimable] = await Promise.all([
      foosballApi.getLive(data.orgId, data.tableId),
      foosballApi.listClaimable(data.orgId, data.tableId),
    ]);
    return { live, match: pickClaimMatch(claimable, live.match, data.matchId) };
  });

export const claimFn = createServerFn({ method: 'POST' })
  .validator(
    (input: {
      orgId: string;
      leagueId: string;
      /** The game as the claimer was shown it. */
      match: Pick<TableMatchResponse, 'id' | 'scoreA' | 'scoreB'>;
      teams: ClaimTableMatchRequest['teams'];
    }) => input
  )
  .handler(async ({ data }): Promise<{ error?: string }> => {
    const { foosballApi } = await requireApiClientV3();
    try {
      await foosballApi.claimMatch(
        data.orgId,
        data.leagueId,
        data.match.id,
        claimRequest(data.match, data.teams)
      );
      return {};
    } catch (err) {
      const { status, message } = await getApiErrorDetails(
        err,
        'Failed to save the match'
      );
      return failServerAction(status, { error: claimRefusalText(message) });
    }
  });

/**
 * Submit page opened from a table (`?table=<id>[&match=<id>]`, the QR/NFC
 * link): the table's score, read-only, and "who played?". Falls back to the
 * normal submit page when there's nothing to claim.
 */
export function TableClaim({
  league,
  tableId,
  matchId,
  players,
  members,
  fallback,
  onSaved,
}: {
  league: {
    orgId: string;
    leagueId: string;
    leagueTeamSize: number;
    leaguePlayerId: string | null;
  };
  tableId: string;
  matchId: string | undefined;
  players: LeaguePlayerResponse[];
  members: OrganizationMemberResponse[];
  fallback: ReactNode;
  /** The submit page's after-save: refresh the league's data and go there. */
  onSaved: () => Promise<void>;
}) {
  const [error, setError] = useState<string | null>(null);

  // Loaded once per visit: a refetch on focus could swap the game under a
  // half-filled form (the table's next game, when the link names no match).
  // The game on the form: a reload is of that one, also when the link named
  // none and the table has finished another since.
  const shown = useRef<string>(undefined);
  const { data, isPending, refetch } = useQuery({
    queryKey: ['foosball-claim', tableId, matchId],
    queryFn: async () => {
      const loaded = await loadTableClaimFn({
        data: {
          orgId: league.orgId,
          tableId,
          matchId: matchId ?? shown.current,
        },
      });
      shown.current = loaded.match?.id;
      return loaded;
    },
    retry: false,
    staleTime: Infinity,
    gcTime: 0,
  });

  const claim = useMutation({
    mutationFn: (request: ClaimTableMatchRequest) =>
      claimFn({
        data: {
          orgId: league.orgId,
          leagueId: league.leagueId,
          match: data!.match!,
          teams: request.teams,
        },
      }),
    onSuccess: async (result) => {
      if (!result.error) return onSaved();
      setError(result.error);
      // Refused: show the game as it is now, e.g. the score that changed.
      await refetch();
    },
    onError: () => setError('Failed to save the match'),
  });

  if (isPending) {
    return (
      <p className="py-12 text-center text-muted-foreground">
        Loading the table…
      </p>
    );
  }

  const why = claimFallback(data, league.leagueId);
  if (why || !data?.match) {
    return (
      <div className="flex flex-col gap-6">
        <Alert>{why} You can still enter a match below.</Alert>
        {fallback}
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-6">
      <PageTitle>Who played?</PageTitle>
      <p className="-mt-4 text-muted-foreground">{data.live.table.name}</p>
      {error && <Alert variant="destructive">{error}</Alert>}
      <ClaimForm
        key={league.leagueId}
        table={data.live.table}
        match={data.match}
        previousMatch={data.live.previousMatch}
        leagueId={league.leagueId}
        teamSize={league.leagueTeamSize}
        myLeaguePlayerId={league.leaguePlayerId}
        players={players}
        members={members}
        submitting={claim.isPending}
        onSubmit={(request) => claim.mutate(request)}
      />
    </div>
  );
}
