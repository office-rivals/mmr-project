import { StepHeading } from './step-heading';
import { TeamMemberField } from './team-member-field';
import type { SlotName } from './submit-match-page';
import type { SlotValue } from './team-member-field';
import type {
  LeaguePlayerResponse,
  OrganizationMemberResponse,
} from '@/api-v3';

function slotExclusion(value: SlotValue): string | null {
  if (value === null) return null;
  if (value.kind === 'league') return `league:${value.player.id}`;
  if (value.kind === 'member') return `member:${value.member.id}`;
  return null;
}

/**
 * Step 1, "Teams": you and your teammate vs. the opponents, each slot shown
 * once the one before it is filled. Shared by the submit page and the table
 * claim, so the two pickers can't drift apart.
 */
export function TeamStep({
  teamSize,
  slots,
  onChange,
  players,
  members,
  latestPlayerIds,
  onCreateUser,
}: {
  teamSize: number;
  slots: Record<SlotName, SlotValue>;
  onChange: (slot: SlotName, value: SlotValue) => void;
  players: LeaguePlayerResponse[];
  members: OrganizationMemberResponse[];
  latestPlayerIds: string[];
  onCreateUser: (slot: SlotName, suggested: string) => void;
}) {
  const team1Slots: SlotName[] =
    teamSize >= 2 ? ['team1_player1', 'team1_player2'] : ['team1_player1'];
  const team2Slots: SlotName[] =
    teamSize >= 2 ? ['team2_player1', 'team2_player2'] : ['team2_player1'];
  const team1Filled = team1Slots.every((s) => slots[s] !== null);
  const exclusions = [...team1Slots, ...team2Slots]
    .map((s) => slotExclusion(slots[s]))
    .filter((v): v is string => !!v);
  const opponentLabel = teamSize >= 2 ? 'Opponent 1' : 'Opponent';

  const field = (slot: SlotName, label: string, autofocus = false) => (
    <TeamMemberField
      label={label}
      autofocus={autofocus}
      value={slots[slot]}
      onChange={(v) => onChange(slot, v)}
      leaguePlayers={players}
      orgMembers={members}
      latestPlayerIds={latestPlayerIds}
      excludeIds={exclusions}
      onCreateUser={(suggested) => onCreateUser(slot, suggested)}
    />
  );

  return (
    <div className="flex flex-col gap-4">
      <StepHeading step={1}>Teams</StepHeading>
      <div className="flex gap-3">
        <div id="team1-step" className="flex min-w-0 flex-1 flex-col gap-3">
          <h3 className="text-[11px] font-semibold tracking-[0.14em] text-primary uppercase">
            Team 1
          </h3>
          {field('team1_player1', 'You', true)}
          {teamSize >= 2 &&
          (slots.team1_player1 !== null || slots.team1_player2 !== null)
            ? field('team1_player2', 'Your teammate')
            : null}
        </div>
        <span
          aria-hidden="true"
          className="self-center pt-6 text-xs text-muted-foreground"
        >
          vs
        </span>
        <div id="team2-step" className="flex min-w-0 flex-1 flex-col gap-3">
          <h3 className="text-[11px] font-semibold tracking-[0.14em] text-muted-foreground uppercase">
            Team 2
          </h3>
          {team1Filled || slots.team2_player1 !== null
            ? field('team2_player1', opponentLabel)
            : null}
          {teamSize >= 2 &&
          (slots.team2_player1 !== null || slots.team2_player2 !== null)
            ? field('team2_player2', 'Opponent 2')
            : null}
        </div>
      </div>
    </div>
  );
}
