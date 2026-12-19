import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { actionPreview, AI_ACTION_TYPES } from '@/lib/ai';
import { IntegrationScopeCodes } from '@/lib/integrationX';
import { manualStatusOptions, RenewalStatuses, TermTypes } from '@/lib/renewals';
import { BugStatuses, bugTone, bugTransitionBody, bugTransitionErrors, bugTransitionNeedsNote, isDefectTicket, isTerminalBug } from './bugs';

const blank = { note: '', fixVersion: '', duplicateOfBugId: null };

describe('bug workflow helpers', () => {
  it('mirrors the backend note rule', () => {
    expect(bugTransitionNeedsNote('NEW', 'REJECTED')).toBe(true);
    expect(bugTransitionNeedsNote('FIXED', 'IN_PROGRESS')).toBe(true);
    expect(bugTransitionNeedsNote('VERIFIED', 'IN_PROGRESS')).toBe(true);
    expect(bugTransitionNeedsNote('CLOSED', 'CONFIRMED')).toBe(true);
    expect(bugTransitionNeedsNote('DUPLICATE', 'NEW')).toBe(true);
    expect(bugTransitionNeedsNote('NEW', 'CONFIRMED')).toBe(false);
    expect(bugTransitionNeedsNote('IN_PROGRESS', 'FIXED')).toBe(false);
  });

  it('requires a fix version for FIXED unless the bug already has one, and the original for DUPLICATE', () => {
    expect(bugTransitionErrors('IN_PROGRESS', 'FIXED', blank)).toEqual({ fixVersion: 'supportX.fixVersionRequired' });
    expect(bugTransitionErrors('IN_PROGRESS', 'FIXED', blank, '2.4.1')).toEqual({});
    expect(bugTransitionErrors('NEW', 'DUPLICATE', blank)).toEqual({ duplicateOfBugId: 'supportX.duplicateRequired' });
    expect(bugTransitionErrors('NEW', 'REJECTED', { ...blank, note: '  ' })).toEqual({ note: 'supportX.noteRequired' });
    expect(bugTransitionErrors('NEW', 'CONFIRMED', blank)).toEqual({});
  });

  it('builds the status body, sending the original bug only for DUPLICATE', () => {
    expect(bugTransitionBody('FIXED', { note: ' ok ', fixVersion: ' 2.5 ', duplicateOfBugId: 9 })).toEqual({ status: 'FIXED', note: 'ok', fixVersion: '2.5', duplicateOfBugId: null });
    expect(bugTransitionBody('DUPLICATE', { note: '', fixVersion: '', duplicateOfBugId: 9 })).toEqual({ status: 'DUPLICATE', note: null, fixVersion: null, duplicateOfBugId: 9 });
  });

  it('classifies tickets and statuses', () => {
    expect(isDefectTicket('BUG')).toBe(true);
    expect(isDefectTicket('BUSINESS_ERROR')).toBe(true);
    expect(isDefectTicket('CHANGE_REQUEST')).toBe(false);
    expect(isDefectTicket('FEATURE_REQUEST')).toBe(false);
    expect(isDefectTicket('UPGRADE')).toBe(false);
    expect(isTerminalBug('DUPLICATE')).toBe(true);
    expect(isTerminalBug('FIXED')).toBe(false);
    expect(bugTone('VERIFIED')).toBe('success');
    expect(bugTone('REJECTED')).toBe('danger');
  });

  it('has vi and en labels for every bug status and new code', () => {
    for (const lng of ['vi', 'en']) {
      for (const s of BugStatuses) expect(i18n.exists(`supportX.bugStatus.${s}`, { lng }), `${lng}:${s}`).toBe(true);
      for (const s of RenewalStatuses) expect(i18n.exists(`renewals.status.${s}`, { lng }), `${lng}:${s}`).toBe(true);
      for (const s of TermTypes) expect(i18n.exists(`renewals.termType.${s}`, { lng }), `${lng}:${s}`).toBe(true);
      for (const s of ['ACCEPTED', 'PAYMENT']) expect(i18n.exists(`renewals.logType.${s}`, { lng })).toBe(true);
      for (const s of AI_ACTION_TYPES) expect(i18n.exists(`enums.aiActionType.${s}`, { lng }), `${lng}:${s}`).toBe(true);
      expect(i18n.exists('nav.bugs', { lng })).toBe(true);
      expect(i18n.exists('customerSuccess.factor.LOW_USAGE', { lng })).toBe(true);
    }
    expect(IntegrationScopeCodes).toContain('usage.write');
  });
});

describe('renewal payment workflow helpers', () => {
  it('only lets an awaiting-payment case be lost by hand', () => {
    expect(manualStatusOptions('AWAITING_PAYMENT')).toEqual(['LOST']);
    expect(manualStatusOptions('OPEN')).toEqual(['CONTACTED', 'LOST']);
    expect(manualStatusOptions('CONTACTED')).toEqual(['LOST']);
    expect(manualStatusOptions('QUOTED')).toEqual(['CONTACTED', 'LOST']);
    expect(manualStatusOptions('LOST')).toEqual(['OPEN']);
  });
});

describe('AI classification / minutes previews', () => {
  it('shows current → proposed values', () => {
    const rows = actionPreview({ actionType: 'TICKET_CLASSIFY', payload: { ticketCode: 'TK1', fromTicketType: 'SUPPORT', ticketType: 'BUG', fromPriority: 'LOW', priority: 'HIGH', fromImpact: 'LOW', impact: 'HIGH' } });
    expect(rows.find((r) => r.label === 'ticketType')).toMatchObject({ from: 'SUPPORT', to: 'BUG' });
    expect(rows.find((r) => r.label === 'ticketPriority')).toMatchObject({ from: 'LOW', to: 'HIGH' });
    const m = actionPreview({ actionType: 'MEETING_MINUTES', payload: { projectCode: 'DA1', meetingTitle: 'Kickoff', currentMinutes: null, minutes: 'Chốt phạm vi' } });
    expect(m.find((r) => r.label === 'minutes')).toMatchObject({ from: null, to: 'Chốt phạm vi', multiline: true });
  });
});
