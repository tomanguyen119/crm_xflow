import { describe, expect, it } from 'vitest';
import { canMarkReplied, countOf, defaultConfig, hasElsePort, outcomeShare, outcomeTone, validateCampaignNode } from './campaignNodes';
import { KNOWN_NODE_TYPES, validateWorkflow, type WfNode } from './workflow';

const node = (type: string, config: Record<string, unknown>): WfNode => ({ id: 'n1', type, config, next: 'end' });
const keys = (type: string, config: Record<string, unknown>, trigger = 'lead.created') => validateCampaignNode(node(type, config), trigger).map((i) => i.key);

describe('campaign nodes validation', () => {
  it('accepts the palette defaults once the required values are set', () => {
    expect(keys('wait_for_reply', defaultConfig('wait_for_reply'))).toEqual([]);
    expect(keys('update_opportunity', defaultConfig('update_opportunity'))).toEqual([]);
    expect(keys('convert_lead', defaultConfig('convert_lead'), 'campaign.link_clicked')).toEqual([]);
    expect(keys('branch_field', { ...defaultConfig('branch_field'), value: '60' })).toEqual([]);
    expect(keys('branch_field', { field: 'tag', op: 'has', value: 'vip' }, 'customer.created')).toEqual([]);
  });

  it('mirrors the server rules', () => {
    expect(keys('wait_for_reply', { days: 0, hours: '' })).toEqual(['campaignX.node.waitRequired']);
    expect(keys('wait_for_reply', { days: 91 })).toContain('campaignX.node.waitDays');
    expect(keys('wait_for_reply', { days: 2, hours: 30, channel: 'FAX' })).toEqual(['campaignX.node.waitHours', 'campaignX.node.channel']);
    expect(keys('wait_for_reply', { days: 2 }, 'schedule.fired')).toEqual(['campaignX.node.needsRecipient']);
    expect(keys('branch_field', { field: 'lead.budget', op: 'gte', value: '1' })).toEqual(['campaignX.node.branchField']);
    expect(keys('branch_field', { field: 'lead.score', op: 'has', value: '150' })).toEqual(['campaignX.node.branchOp', 'campaignX.node.score']);
    expect(keys('branch_field', { field: 'lead.status', op: 'in', value: 'new, bogus' })).toEqual(['campaignX.node.branchValue']);
    expect(keys('branch_field', { field: 'lead.grade', op: 'eq', value: '' })).toEqual(['automation.missingField']);
    expect(keys('update_opportunity', { stage: 'WON', estimatedValue: -5 })).toEqual(['campaignX.node.openStage', 'campaignX.node.estimatedValue']);
    expect(keys('update_opportunity', {})).toEqual(['automation.missingField']);
    expect(keys('convert_lead', {}, 'customer.created')).toEqual(['campaignX.node.needsLead']);
  });

  it('is part of the workflow validator and the builder knows the node types', () => {
    expect(KNOWN_NODE_TYPES).toEqual(expect.arrayContaining(['wait_for_reply', 'branch_field', 'update_opportunity', 'convert_lead']));
    const issues = validateWorkflow({ start: 'w1', nodes: [{ id: 'w1', type: 'wait_for_reply', config: { days: 0 }, next: 'end', else: 'end' }, { id: 'end', type: 'end', config: {} }] }, 'lead.created');
    expect(issues.map((i) => i.key)).toEqual(['campaignX.node.waitRequired']);
    expect(hasElsePort('wait_for_reply')).toBe(true);
    expect(hasElsePort('branch_field')).toBe(true);
    expect(hasElsePort('convert_lead')).toBe(false);
  });
});

describe('node statistics helpers', () => {
  const stat = { outcomes: [{ code: 'WAITING', count: 4 }, { code: 'REPLIED', count: 3 }, { code: 'TIMED_OUT', count: 1 }] };
  it('counts, shares and tones', () => {
    expect(countOf(stat.outcomes, 'REPLIED')).toBe(3);
    expect(countOf(stat.outcomes, 'TRUE')).toBe(0);
    expect(outcomeShare(stat, 'REPLIED')).toBe(75);
    expect(outcomeShare({ outcomes: [] }, 'REPLIED')).toBe(0);
    expect(outcomeTone('REPLIED')).toBe('success');
    expect(outcomeTone('TIMED_OUT')).toBe('warning');
    expect(outcomeTone('WAITING')).toBe('info');
    expect(outcomeTone('TEST_RUN')).toBe('neutral');
  });
  it('only waiting recipients can be marked as replied', () => {
    expect(canMarkReplied({ waitId: 5, waitStatus: 'WAITING', executionStatus: 'WAITING' })).toBe(true);
    expect(canMarkReplied({ waitId: 5, waitStatus: 'REPLIED', executionStatus: 'COMPLETED' })).toBe(false);
    expect(canMarkReplied({ waitId: null, waitStatus: null, executionStatus: 'WAITING' })).toBe(false);
  });
});
