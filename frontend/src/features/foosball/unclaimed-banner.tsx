import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Button } from '@/components/ui/button';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog';
import { useLocaleFormatters } from '@/hooks/use-locale-formatters';
import { relativeParts } from './format';
import { unclaimedQuery } from './unclaimed';
import type { TableMatchResponse, TableResponse } from './api';
import type { TypedResultGame } from './unclaimed';

/** "Table 1: Red 10–7 White", in the table's end order A–B. */
function TableGameLine({
  table,
  match,
}: {
  table: TableResponse;
  match: TableMatchResponse;
}) {
  return (
    <>
      <span className="font-medium">{table.name}:</span> {table.endLabelA}{' '}
      <strong className="tabular-nums">
        {match.scoreA}–{match.scoreB}
      </strong>{' '}
      {table.endLabelB}
    </>
  );
}

/**
 * "Table 1: Red 10–7 White — who played?" on the submit page, where players
 * already go to log a game. Renders nothing while loading or on any error, so
 * the hardware API can never break match submission.
 */
export function UnclaimedMatchesBanner({
  orgId,
  leagueId,
  orgSlug,
  leagueSlug,
}: {
  orgId: string;
  leagueId: string;
  orgSlug: string;
  leagueSlug: string;
}) {
  const { data } = useQuery(unclaimedQuery(orgId, leagueId));

  const waiting = (data ?? []).flatMap(({ table, unclaimed }) =>
    unclaimed.map((match) => ({ table, match }))
  );
  if (waiting.length === 0) return null;

  return (
    <div
      className="mb-6 flex flex-col gap-2"
      data-testid="unclaimed-matches-banner"
    >
      {waiting.map(({ table, match }) => (
        <Link
          key={match.id}
          to="/$orgSlug/$leagueSlug/submit-table"
          params={{ orgSlug, leagueSlug }}
          search={{ table: table.id, match: match.id }}
          className="rounded-lg border border-primary bg-primary/10 p-3 text-center hover:bg-primary/20"
        >
          <TableGameLine table={table} match={match} />, who played?
        </Link>
      ))}
    </div>
  );
}

/**
 * Asked on Submit when the typed result is a table game's score. Linking
 * claims that game with the typed players, so it keeps its goals and stats;
 * declining submits the result as typed. Closing it submits nothing.
 */
export function LinkTableGameDialog({
  games,
  scoreChanged = false,
  onLink,
  onDecline,
  onClose,
}: {
  games: TypedResultGame[];
  /** The one game, offered again: its score changed under the first offer. */
  scoreChanged?: boolean;
  onLink: (game: TypedResultGame) => void;
  onDecline: () => void;
  onClose: () => void;
}) {
  const { formatRelativeTime } = useLocaleFormatters();
  const ago = ({ match }: TypedResultGame) =>
    formatRelativeTime(
      ...relativeParts(
        Date.now() - Date.parse(match.endedAt ?? match.startedAt)
      ),
      { numeric: 'auto' }
    );
  const [only] = games;

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>
            {games.length === 1
              ? `Was this the game on ${only.table.name}?`
              : 'Was this one of these table games?'}
          </DialogTitle>
          <DialogDescription>
            {scoreChanged ? (
              <>
                The score at the table changed: the goal counters now have{' '}
                {only.table.endLabelA} {only.match.scoreA}–{only.match.scoreB}{' '}
                {only.table.endLabelB}. Linking saves that score, not the one
                you typed.
              </>
            ) : games.length === 1 ? (
              <>
                The goal counters recorded {only.table.endLabelA}{' '}
                {only.match.scoreA}–{only.match.scoreB} {only.table.endLabelB}{' '}
                {ago(only)}. Link your result to it to keep the game’s goals and
                stats.
              </>
            ) : (
              'The goal counters recorded this score more than once. Link your result to your game to keep its goals and stats.'
            )}
          </DialogDescription>
        </DialogHeader>

        <div className="mt-4 flex flex-col gap-2">
          {games.length === 1 ? (
            <Button onClick={() => onLink(only)}>Yes, link it</Button>
          ) : (
            games.map((game) => (
              <Button
                key={game.match.id}
                className="h-auto py-2 whitespace-normal"
                onClick={() => onLink(game)}
              >
                <span>
                  <TableGameLine table={game.table} match={game.match} />,{' '}
                  {ago(game)}
                </span>
              </Button>
            ))
          )}
          <Button variant="outline" onClick={onDecline}>
            No, submit as typed
          </Button>
        </div>
      </DialogContent>
    </Dialog>
  );
}
