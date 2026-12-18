import { describe, expect, it } from 'vitest';
import { checkStageChange, isClosedStage, openStages, stageTargets } from './opportunities';

describe('opportunity stage rules', () => {
  it('does not offer WON/LOST when creating', () => {
    expect(openStages()).not.toContain('WON');
    expect(openStages()).not.toContain('LOST');
    expect(openStages()).toHaveLength(10);
  });
  it('needs the reopen permission and a note to move a closed deal', () => {
    expect(checkStageChange('WON', 'NEGOTIATION', false)).toEqual({ allowed: false, reason: 'reopen_forbidden' });
    expect(checkStageChange('LOST', 'WON', false)).toEqual({ allowed: false, reason: 'reopen_forbidden' });
    expect(checkStageChange('LOST', 'WON', true)).toEqual({ allowed: true, reopen: true, needsWinLossReason: true });
    expect(checkStageChange('WON', 'DEMO', true)).toEqual({ allowed: true, reopen: true, needsWinLossReason: false });
  });
  it('asks a win/loss reason when closing and refuses no-op moves', () => {
    expect(checkStageChange('DEMO', 'LOST', false)).toEqual({ allowed: true, reopen: false, needsWinLossReason: true });
    expect(checkStageChange('DEMO', 'DEMO', true)).toEqual({ allowed: false, reason: 'unchanged' });
  });
  it('limits the dialog targets of closed deals without the permission', () => {
    expect(stageTargets('WON', false)).toEqual(['WON']);
    expect(stageTargets('WON', true)).toHaveLength(12);
    expect(isClosedStage('NEW')).toBe(false);
  });
});
