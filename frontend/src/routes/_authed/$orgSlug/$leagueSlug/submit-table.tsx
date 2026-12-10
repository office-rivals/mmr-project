import { useState } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import {
  createFileRoute,
  getRouteApi,
  useRouter,
} from '@tanstack/react-router';
import { createServerFn } from '@tanstack/react-start';
import { HttpErrorView } from '@/components/http-error-view';
import { LiveMatchBanner } from '@/components/play/live-match-banner';
import { SubmitMatchPage } from '@/components/play/submit-match-page';
import { TableClaim, claimFn } from '@/features/foosball/table-claim';
import {
  LinkTableGameDialog,
  UnclaimedMatchesBanner,
} from '@/features/foosball/unclaimed-banner';
import {
  claimTeams,
  gameAfterRefusal,
  gamesToOffer,
  unclaimedQuery,
} from '@/features/foosball/unclaimed';
import { HttpError } from '@/lib/http-error';
import { prefetchQueueStatus } from '@/lib/queue-actions';
import { failServerAction } from '@/lib/server/action-result';
import { getApiErrorDetails } from '@/lib/server/apiError';
import { requireApiClientV3 } from '@/lib/server/apiClientV3';
import { scrollToStep } from '@/lib/scroll-to-step';
import { describeApiFailure } from '@/lib/api-error-copy';
import type {
  Rematch,
  SlotName,
  SubmitMatchInput,
} from '@/components/play/submit-match-page';
import type { LeagueContext } from './route';
import type {
  LeaguePlayerResponse,
  MatchResponse,
  OrganizationMemberResponse,
  SubmitMatchPlayerRequest,
} from '@/api-v3';
import type {
  RefusedClaim,
  TypedResultGame,
} from '@/features/foosball/unclaimed';

const leagueRoute = getRouteApi('/_authed/$orgSlug/$leagueSlug');

interface SubmitPageData {
  players: LeaguePlayerResponse[];
  members: OrganizationMemberResponse[];
  /** The viewer's most recent match in this league, offered as a rematch. */
  lastMatch: MatchResponse | null;
}

const getSubmitPageDataFn = createServerFn({ method: 'GET' })
  .validator(
    (input: {
      orgId: string;
      leagueId: string;
      leaguePlayerId: string | null;
    }) => input
  )
  .handler(async ({ data }): Promise<SubmitPageData> => {
    const apiClientV3 = await requireApiClientV3();
    const [players, members, lastMatch] = await Promise.all([
      apiClientV3.leaguePlayersApi.listPlayers(data.orgId, data.leagueId),
      apiClientV3.organizationMembersApi.listMembers(data.orgId),
      // Optional: the form works without it.
      data.leaguePlayerId
        ? apiClientV3.matchesApi
            .getMatches(data.orgId, data.leagueId, {
              leaguePlayerId: data.leaguePlayerId,
              limit: 1,
              offset: 0,
            })
            .then((matches) => matches[0] ?? null)
            .catch(() => null)
        : null,
    ]);
    return { players, members, lastMatch };
  });

/**
 * The last match's line-up with the viewer first, or null when it no longer
 * fits this league's format or one of its players has left.
 */
function rematchFrom(
  match: MatchResponse | null,
  me: string | null,
  players: LeaguePlayerResponse[],
  teamSize: number
): Rematch | null {
  if (!match || !me) return null;
  const mine = match.teams.find((t) =>
    t.players.some((p) => p.leaguePlayerId === me)
  );
  const theirs = match.teams.find((t) => t !== mine);
  if (!mine || !theirs) return null;
  const lineup = (ids: string[]) => {
    const found = ids.map((id) => players.find((p) => p.id === id));
    return found.length === teamSize && found.every((p) => p != null)
      ? (found as LeaguePlayerResponse[])
      : null;
  };
  const team1 = lineup([
    me,
    ...mine.players.map((p) => p.leaguePlayerId).filter((id) => id !== me),
  ]);
  const team2 = lineup(theirs.players.map((p) => p.leaguePlayerId));
  return team1 && team2 ? { team1, team2 } : null;
}

type SubmitMatchResult =
  { status: 'error'; message: string } | { status: 'ok' };

type PlayerReference = SubmitMatchPlayerRequest | { error: string } | null;

function resolvePlayerReference(
  input: SubmitMatchInput,
  fieldName: SlotName
): PlayerReference {
  const rawValue = input.slots[fieldName] ?? '';
  if (rawValue === '') return null;

  if (rawValue.startsWith('league:')) {
    return { leaguePlayerId: rawValue.slice('league:'.length) };
  }

  if (rawValue.startsWith('member:')) {
    return { organizationMembershipId: rawValue.slice('member:'.length) };
  }

  if (rawValue === 'new') {
    const newPlayer = input.newPlayers[fieldName];
    const displayName = (newPlayer?.displayName ?? '').trim();
    const username = (newPlayer?.username ?? '').trim();
    const email = (newPlayer?.email ?? '').trim();

    if (displayName === '') {
      return { error: 'New players must have a display name' };
    }

    return {
      newPlayer: {
        displayName,
        username: username || undefined,
        email: email || undefined,
      },
    };
  }

  return { error: 'Player selection is invalid' };
}

function isResolvedPlayerReference(
  player: PlayerReference
): player is SubmitMatchPlayerRequest {
  return player !== null && !('error' in player);
}

/** Team 1's and team 2's players, or the first slot's error. */
function resolveTeams(
  input: SubmitMatchInput
): SubmitMatchPlayerRequest[][] | { error: string } {
  const teams = (
    [
      ['team1_player1', 'team1_player2'],
      ['team2_player1', 'team2_player2'],
    ] as SlotName[][]
  ).map((names) =>
    names
      .filter((name) => (input.slots[name] ?? '') !== '')
      .map((name) => resolvePlayerReference(input, name))
  );
  const playerError = teams
    .flat()
    .find((player) => player && 'error' in player);
  if (playerError && 'error' in playerError) return playerError;
  return teams.map((team) => team.filter(isResolvedPlayerReference));
}

const submitMatchFn = createServerFn({ method: 'POST' })
  .validator((input: SubmitMatchInput) => input)
  .handler(async ({ data }): Promise<SubmitMatchResult> => {
    const team1Player1 = data.slots.team1_player1;
    const team2Player1 = data.slots.team2_player1;
    const team1Score = Number(data.team1Score);
    const team2Score = Number(data.team2Score);

    if (!team1Player1 || !team2Player1) {
      return failServerAction(400, {
        status: 'error',
        message: 'Each team must have at least one player',
      });
    }

    if (isNaN(team1Score) || isNaN(team2Score)) {
      return failServerAction(400, {
        status: 'error',
        message: 'Scores are required',
      });
    }

    if (!data.orgId || !data.leagueId) {
      return failServerAction(400, {
        status: 'error',
        message: 'Organization and league are required',
      });
    }

    const resolved = resolveTeams(data);
    if ('error' in resolved) {
      return failServerAction(400, {
        status: 'error',
        message: resolved.error,
      });
    }

    const teams = [
      { players: resolved[0], score: team1Score },
      { players: resolved[1], score: team2Score },
    ];

    const apiClientV3 = await requireApiClientV3();
    try {
      await apiClientV3.matchesApi.submitMatch(data.orgId, data.leagueId, {
        teams,
      });
    } catch (error) {
      const { status, message } = await getApiErrorDetails(
        error,
        'Failed to submit match'
      );
      return failServerAction(status, {
        status: 'error',
        message: describeApiFailure(status, message),
      });
    }

    return { status: 'ok' };
  });

export const Route = createFileRoute(
  '/_authed/$orgSlug/$leagueSlug/submit-table'
)({
  // Table deep link (QR/NFC): ids only — the score always comes from the API.
  validateSearch: (search: Record<string, unknown>) => ({
    table: typeof search.table === 'string' ? search.table : undefined,
    match: typeof search.match === 'string' ? search.match : undefined,
  }),
  loader: async ({ context }) => {
    const { orgId, leagueId, leaguePlayerId } = context.league;
    const [data] = await Promise.all([
      getSubmitPageDataFn({
        data: { orgId, leagueId, leaguePlayerId },
      }).catch(() => {
        throw new HttpError(500, 'Failed to load players');
      }),
      // The live-match banner sits above the form; without this it would
      // appear after hydration and push the form down.
      prefetchQueueStatus(context.queryClient, orgId, leagueId),
    ]);
    return data;
  },
  errorComponent: HttpErrorView,
  component: SubmitRoute,
});

function SubmitRoute() {
  const league = leagueRoute.useLoaderData();
  const data = Route.useLoaderData();

  return (
    <LeagueSubmitRoute key={league.leagueId} league={league} data={data} />
  );
}

function LeagueSubmitRoute({
  league,
  data: { players, members, lastMatch },
}: {
  league: LeagueContext;
  data: SubmitPageData;
}) {
  const router = useRouter();
  const queryClient = useQueryClient();
  const search = Route.useSearch();
  const [formMessage, setFormMessage] = useState<string | null>(null);
  // The typed result is a table game's score: offer to link it.
  const [offer, setOffer] = useState<{
    input: SubmitMatchInput;
    games: TypedResultGame[];
    /** Offered again after a claim refused for the table's changed score. */
    refusal?: string;
  } | null>(null);
  // Kept when that offer is closed: the next Submit makes it again.
  const [refused, setRefused] = useState<RefusedClaim<SubmitMatchInput> | null>(
    null
  );

  const saved = async () => {
    setFormMessage(null);
    await queryClient.invalidateQueries({
      predicate: (query) =>
        query.queryKey.includes(league.leagueId) ||
        String(query.queryKey[0]).startsWith('foosball-'),
    });
    await router.navigate({
      href: `/${league.orgSlug}/${league.leagueSlug}`,
    });
  };
  const failed = (message: string) => {
    setOffer(null);
    setFormMessage(message);
  };

  const submitMatch = useMutation({
    mutationFn: async ({
      input,
      asTyped = false,
    }: {
      input: SubmitMatchInput;
      asTyped?: boolean;
    }) => {
      if (!asTyped) {
        // Fresh: the counters may have only just finished the game. A
        // hardware API error just submits as typed.
        const tables = await queryClient
          .fetchQuery({
            ...unclaimedQuery(league.orgId, league.leagueId),
            staleTime: 0,
          })
          .catch(() => []);
        const offered = gamesToOffer(tables, input, refused);
        if (offered.games.length > 0)
          return { status: 'offer', input, ...offered } as const;
      }
      return submitMatchFn({ data: input });
    },
    onSuccess: async (result) => {
      if (result.status === 'offer') return setOffer(result);
      if (result.status === 'error') return failed(result.message);
      await saved();
    },
    onError: () => failed('Failed to submit match'),
  });

  // The banner's claim, with the typed players at the ends the score says.
  const linkGame = useMutation({
    mutationFn: async ({
      input,
      game,
    }: {
      input: SubmitMatchInput;
      game: TypedResultGame;
    }) => {
      const teams = resolveTeams(input);
      if ('error' in teams) return teams;
      const result = await claimFn({
        data: {
          orgId: league.orgId,
          leagueId: league.leagueId,
          match: game.match,
          teams: claimTeams(teams, game.team1End),
        },
      });
      if (!result.error) return result;
      // Refused: has the table's score changed? Asked anew, not joined to a
      // request from before the refusal. Also refreshes the banner.
      const unclaimed = unclaimedQuery(league.orgId, league.leagueId);
      await queryClient.cancelQueries({ queryKey: unclaimed.queryKey });
      const tables = await queryClient
        .fetchQuery({ ...unclaimed, staleTime: 0 })
        .catch(() => []);
      return { ...result, changed: gameAfterRefusal(game, tables) };
    },
    onSuccess: async (result, { input }) => {
      if (!result.error) return saved();
      // Offer the game again at its new score, instead of a form whose next
      // Submit would rate the typed result beside the table's game.
      if ('changed' in result && result.changed) {
        setRefused({ input, game: result.changed, error: result.error });
        return setOffer({
          input,
          games: [result.changed],
          refusal: result.error,
        });
      }
      failed(result.error);
    },
    onError: () => failed('Failed to save the match'),
  });

  const submitting = submitMatch.isPending || linkGame.isPending;

  const page = (
    <>
      <UnclaimedMatchesBanner
        orgId={league.orgId}
        leagueId={league.leagueId}
        orgSlug={league.orgSlug}
        leagueSlug={league.leagueSlug}
      />
      <SubmitMatchPage
        orgId={league.orgId}
        leagueId={league.leagueId}
        leagueTeamSize={league.leagueTeamSize}
        leagueWinningScore={league.leagueWinningScore}
        players={players}
        members={members}
        rematch={rematchFrom(
          lastMatch,
          league.leaguePlayerId,
          players,
          league.leagueTeamSize
        )}
        formMessage={formMessage}
        submitting={submitting}
        onSubmit={(input) => submitMatch.mutate({ input })}
        onGoToStep={scrollToStep}
        banner={
          <LiveMatchBanner
            base={`/${league.orgSlug}/${league.leagueSlug}`}
            orgId={league.orgId}
            leagueId={league.leagueId}
            leaguePlayerId={league.leaguePlayerId}
          />
        }
      />
      {/* Shown once the page's "Uploading" overlay has closed, which would
          otherwise take focus back behind it; that overlay covers the answer. */}
      {offer && !submitting && (
        <LinkTableGameDialog
          games={offer.games}
          scoreChanged={!!offer.refusal}
          onLink={(game) => linkGame.mutate({ input: offer.input, game })}
          onDecline={() =>
            submitMatch.mutate({ input: offer.input, asTyped: true })
          }
          // Closed without an answer: the form says why the game was
          // offered again, where the dialog no longer does.
          onClose={() =>
            offer.refusal ? failed(offer.refusal) : setOffer(null)
          }
        />
      )}
    </>
  );

  return search.table ? (
    <TableClaim
      key={`${search.table}:${search.match}`}
      league={league}
      tableId={search.table}
      matchId={search.match}
      players={players}
      members={members}
      fallback={page}
      onSaved={saved}
    />
  ) : (
    page
  );
}
