import { OpportunityStages } from './codes';

/** Opportunity stage rules mirrored from backend OpportunityService.ChangeStageAsync / UpdateAsync. */

export const CLOSED_STAGES = ['WON', 'LOST'] as const;

export function isClosedStage(stage: string | null | undefined): boolean {
  return stage === 'WON' || stage === 'LOST';
}

/** Stages a new opportunity may start in (a deal is closed through the stage endpoint, with a reason). */
export function openStages(): string[] {
  return OpportunityStages.filter((s) => !isClosedStage(s));
}

export type StageChangeCheck =
  | { allowed: false; reason: 'unchanged' | 'reopen_forbidden' }
  | { allowed: true; reopen: boolean; needsWinLossReason: boolean };

/**
 * Whether `from` → `to` may be requested. Reopening a WON/LOST deal (to any other stage, WON↔LOST included) needs
 * `opportunities.reopen` and a note (the reason); closing needs a win/loss reason. A WON deal with a live contract is still
 * refused by the server (422 opportunity_has_contract).
 */
export function checkStageChange(from: string, to: string, canReopen: boolean): StageChangeCheck {
  if (from === to) return { allowed: false, reason: 'unchanged' };
  const reopen = isClosedStage(from);
  if (reopen && !canReopen) return { allowed: false, reason: 'reopen_forbidden' };
  return { allowed: true, reopen, needsWinLossReason: isClosedStage(to) };
}

/** Stages offered in the stage dialog for a deal currently in `current`. */
export function stageTargets(current: string, canReopen: boolean): string[] {
  if (isClosedStage(current) && !canReopen) return [current];
  return [...OpportunityStages];
}
