import { useEffect, useState } from 'react';
import { LoadingOverlay } from '@/components/loading-overlay';
import { NewPlayerDialog } from '@/components/play/new-player-dialog';
import { ResultPreview } from '@/components/play/result-preview';
import { StepHeading } from '@/components/play/step-heading';
import {
  EMPTY_SLOTS,
  RematchCard,
  previewName,
} from '@/components/play/submit-match-page';
import { TeamStep } from '@/components/play/team-step';
import { WinnerStep } from '@/components/play/winner-step';
import { Button } from '@/components/ui/button';
import { ToggleGroup, ToggleGroupItem } from '@/components/ui/toggle-group';
import { readStorage, writeStorage } from '@/lib/storage';
import { columns, endLabel, otherEnd, scoreOf } from './live';
import { claimTeams } from './unclaimed';
import type { NewPlayerDraft } from '@/components/play/new-player-dialog';
import type { Rematch, SlotName } from '@/components/play/submit-match-page';
import type { SlotValue } from '@/components/play/team-member-field';
import type {
  LeaguePlayerResponse,
  OrganizationMemberResponse,
  SubmitMatchPlayerRequest,
} from '@/api-v3';
import type {
  ClaimTableMatchRequest,
  TableEnd,
  TableMatchResponse,
  TablePlayerResponse,
  TableResponse,
} from './api';

type LineUp = {
  playersA: TablePlayerResponse[];
  playersB: TablePlayerResponse[];
};

// Shared with the submit page, so "You" and recents follow the player.
const primaryPlayerKey = (leagueId: string) =>
  `primaryLeaguePlayerId:${leagueId}`;
const latestPlayersKey = (leagueId: string) =>
  `latestLeaguePlayerIds:${leagueId}`;

export function toPlayerRequest(
  value: NonNullable<SlotValue>
): SubmitMatchPlayerRequest {
  if (value.kind === 'league') return { leaguePlayerId: value.player.id };
  if (value.kind === 'member')
    return { organizationMembershipId: value.member.id };
  return {
    newPlayer: {
      displayName: value.displayName,
      username: value.username || undefined,
      email: value.email || undefined,
    },
  };
}

/**
 * The previous game at this table as the submit page's rematch (you first),
 * or null: you didn't play it, a different team size, or a player who isn't
 * in this league.
 */
export function rematchFromTable(
  previous: LineUp | null,
  me: string | null,
  players: LeaguePlayerResponse[],
  teamSize: number
): Rematch | null {
  if (!previous || !me) return null;
  const sides = [previous.playersA, previous.playersB];
  const mine = sides.find((side) => side.some((p) => p.leaguePlayerId === me));
  const theirs = sides.find((side) => side !== mine);
  if (!mine || !theirs) return null;
  const lineup = (ids: (string | null)[]) => {
    const found = ids.map((id) => players.find((p) => p.id === id));
    return found.length === teamSize && found.every((p) => p != null)
      ? (found as LeaguePlayerResponse[])
      : null;
  };
  const team1 = lineup([
    me,
    ...mine.map((p) => p.leaguePlayerId).filter((id) => id !== me),
  ]);
  const team2 = lineup(theirs.map((p) => p.leaguePlayerId));
  return team1 && team2 ? { team1, team2 } : null;
}

/** "We won" / "They won", or for a tied score the end your team played. */
export type ClaimChoice = 'we' | 'they' | TableEnd;

/**
 * The end the form's team 1 ("You") played, from the choice and the table's
 * score; null until a choice fits the score (a tie is asked by end).
 */
export function team1EndFor(
  match: Pick<TableMatchResponse, 'scoreA' | 'scoreB'>,
  choice: ClaimChoice | null
): TableEnd | null {
  if (match.scoreA === match.scoreB)
    return choice === 'A' || choice === 'B' ? choice : null;
  if (choice !== 'we' && choice !== 'they') return null;
  const winner: TableEnd = match.scoreA > match.scoreB ? 'A' : 'B';
  return choice === 'we' ? winner : otherEnd(winner);
}

/**
 * Who played a match the table already scored: the submit page's team step,
 * then which team you were ("We won" / "They won"), then its preview. The
 * score comes from the goal counters and is only shown.
 *
 * Mount with `key={leagueId}`: league player ids are league-scoped.
 */
export function ClaimForm({
  table,
  match,
  previousMatch,
  leagueId,
  teamSize,
  myLeaguePlayerId,
  players,
  members,
  submitting,
  onSubmit,
}: {
  table: TableResponse;
  match: TableMatchResponse;
  /** Last claimed game at this table, for the rematch card. */
  previousMatch: LineUp | null;
  leagueId: string;
  teamSize: number;
  myLeaguePlayerId: string | null;
  players: LeaguePlayerResponse[];
  members: OrganizationMemberResponse[];
  submitting: boolean;
  onSubmit: (request: ClaimTableMatchRequest) => void;
}) {
  const [slots, setSlots] = useState<Record<SlotName, SlotValue>>(EMPTY_SLOTS);
  const [latestPlayerIds, setLatestPlayerIds] = useState<string[]>([]);
  // Kept across a refusal: it maps onto the changed score again.
  const [choice, setChoice] = useState<ClaimChoice | null>(null);
  const [dialogSlot, setDialogSlot] = useState<SlotName | null>(null);
  const [draft, setDraft] = useState<NewPlayerDraft>({
    displayName: '',
    username: '',
    email: '',
    error: '',
  });

  // "You" prefilled as on the submit page; the signed-in player first.
  useEffect(() => {
    const id =
      myLeaguePlayerId ?? readStorage('local', primaryPlayerKey(leagueId));
    const me = players.find((p) => p.id === id);
    if (me)
      setSlots((s) => ({
        ...s,
        team1_player1: { kind: 'league', player: me },
      }));
    const stored = readStorage('local', latestPlayersKey(leagueId));
    if (stored) setLatestPlayerIds(stored.split(',').filter(Boolean));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const setSlot = (slot: SlotName, value: SlotValue) =>
    setSlots((s) => ({ ...s, [slot]: value }));

  const team1Slots: SlotName[] =
    teamSize >= 2 ? ['team1_player1', 'team1_player2'] : ['team1_player1'];
  const team2Slots: SlotName[] =
    teamSize >= 2 ? ['team2_player1', 'team2_player2'] : ['team2_player1'];
  const allFilled = [...team1Slots, ...team2Slots].every(
    (s) => slots[s] !== null
  );
  const rematch = rematchFromTable(
    previousMatch,
    myLeaguePlayerId,
    players,
    teamSize
  );
  const tie = match.scoreA === match.scoreB;
  const end1 = team1EndFor(match, choice);
  const label = (end: TableEnd) => endLabel(table, end);

  const submit = (event: React.FormEvent) => {
    event.preventDefault();
    if (!allFilled || !end1 || submitting) return;
    const ids = [...team1Slots, ...team2Slots].flatMap((s) => {
      const v = slots[s];
      return v?.kind === 'league' ? [v.player.id] : [];
    });
    if (ids[0]) writeStorage('local', primaryPlayerKey(leagueId), ids[0]);
    writeStorage(
      'local',
      latestPlayersKey(leagueId),
      [...ids, ...latestPlayerIds.filter((id) => !ids.includes(id))]
        .slice(0, 10)
        .join(',')
    );
    const team = (names: SlotName[]) =>
      names.map((s) => toPlayerRequest(slots[s]!));
    onSubmit({ teams: claimTeams([team(team1Slots), team(team2Slots)], end1) });
  };

  return (
    <>
      <div className="flex flex-col gap-6">
        <div
          className="flex items-center justify-center gap-4 rounded-lg border bg-card p-4"
          aria-label="Score at the table"
        >
          {columns(table).map((end, i) => (
            <div key={end} className="flex items-center gap-4">
              {i > 0 && <span className="text-muted-foreground">–</span>}
              <div className="text-center">
                <div className="text-4xl font-bold tabular-nums">
                  {scoreOf(match, end)}
                </div>
                <div className="text-sm text-muted-foreground">
                  {label(end)}
                </div>
              </div>
            </div>
          ))}
        </div>

        {rematch ? (
          <RematchCard
            rematch={rematch}
            disabled={submitting}
            onUse={() => {
              const slot = (p?: LeaguePlayerResponse): SlotValue =>
                p ? { kind: 'league', player: p } : null;
              setSlots({
                team1_player1: slot(rematch.team1[0]),
                team1_player2: slot(rematch.team1[1]),
                team2_player1: slot(rematch.team2[0]),
                team2_player2: slot(rematch.team2[1]),
              });
            }}
          />
        ) : null}

        <form
          onSubmit={submit}
          className="flex flex-col gap-8 lg:rounded-xl lg:border lg:bg-card lg:p-8"
        >
          <TeamStep
            teamSize={teamSize}
            slots={slots}
            onChange={setSlot}
            players={players}
            members={members}
            latestPlayerIds={latestPlayerIds}
            onCreateUser={(slot, suggested) => {
              setDraft({
                displayName: suggested,
                username: '',
                email: '',
                error: '',
              });
              setDialogSlot(slot);
            }}
          />

          {allFilled && !tie ? (
            <WinnerStep
              step={2}
              weDisabled={choice === 'we'}
              theyDisabled={choice === 'they'}
              onWeWon={() => setChoice('we')}
              onTheyWon={() => setChoice('they')}
            />
          ) : null}

          {allFilled && tie ? (
            <div id="winner-step" className="flex flex-col gap-4">
              <StepHeading step={2}>Which team were you?</StepHeading>
              <ToggleGroup
                aria-label="Which team were you?"
                value={choice === 'A' || choice === 'B' ? [choice] : []}
                onValueChange={([next]) => {
                  if (next === 'A' || next === 'B') setChoice(next);
                }}
              >
                {columns(table).map((end) => (
                  <ToggleGroupItem
                    key={end}
                    value={end}
                    className="flex-1 text-lg"
                  >
                    We were {label(end)}
                  </ToggleGroupItem>
                ))}
              </ToggleGroup>
            </div>
          ) : null}

          {allFilled && end1 ? (
            <div id="submit-step" className="flex flex-col gap-4">
              <StepHeading step={3}>Looks right?</StepHeading>
              <ResultPreview
                team1={{
                  score: scoreOf(match, end1),
                  names: team1Slots.map((s) => previewName(slots[s])),
                }}
                team2={{
                  score: scoreOf(match, otherEnd(end1)),
                  names: team2Slots.map((s) => previewName(slots[s])),
                }}
              />
              <Button
                type="submit"
                disabled={submitting}
                className="h-12 text-base font-bold"
              >
                Submit result
              </Button>
              <p className="text-center text-xs text-muted-foreground">
                Everyone in the match can flag it if something&apos;s off.
              </p>
            </div>
          ) : null}
        </form>
      </div>

      <NewPlayerDialog
        open={dialogSlot !== null}
        draft={draft}
        onDraftChange={(patch) => setDraft((d) => ({ ...d, ...patch }))}
        onOpenChange={(open) => !open && setDialogSlot(null)}
        onSave={() => {
          if (!dialogSlot) return;
          if (draft.displayName.trim() === '') {
            setDraft((d) => ({ ...d, error: 'Display name is required' }));
            return;
          }
          setSlot(dialogSlot, {
            kind: 'new',
            displayName: draft.displayName.trim(),
            username: draft.username.trim(),
            email: draft.email.trim(),
          });
          setDialogSlot(null);
        }}
      />

      <LoadingOverlay isLoading={submitting} message="Uploading match result" />
    </>
  );
}

/**
 * The match a deep link points at. Only ids come from the URL — the score is
 * always the server's. Without a match id: the newest claimable match, else
 * the unlinked game still running (claiming finishes it).
 */
export function pickClaimMatch(
  claimable: TableMatchResponse[],
  live: TableMatchResponse | null,
  matchId: string | undefined
): TableMatchResponse | null {
  const runningUnlinked =
    live?.status === 'Live' &&
    !live.activeMatchId &&
    live.scoreA + live.scoreB > 0
      ? live
      : null;
  if (matchId) {
    return (
      claimable.find((m) => m.id === matchId) ??
      (runningUnlinked?.id === matchId ? runningUnlinked : null)
    );
  }
  return claimable[0] ?? runningUnlinked;
}
