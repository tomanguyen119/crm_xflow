import { describe, expect, it } from 'vitest';
import {
  canRerun, definitionText, diffLines, executionOrigin, normalizeTriggerSettings, parseInstallments, resultLink, validateExtNode, validateTriggerSettings, versionSnapshot,
} from './automationX';
import { KNOWN_NODE_TYPES, FALLBACK_SCHEMAS, validateWorkflow, type WfNode } from './workflow';

const node = (type: string, config: Record<string, unknown>, id = 'a1'): WfNode => ({ id, type, config, next: 'end' });
const keys = (n: WfNode, trigger?: string) => validateExtNode(n, trigger).map((i) => i.key);

describe('diffLines', () => {
  it('pairs changed lines and keeps unchanged ones aligned with their line numbers', () => {
    const rows = diffLines('{\n  "a": 1,\n  "b": 2\n}', '{\n  "a": 1,\n  "b": 3,\n  "c": 4\n}');
    expect(rows.map((r) => r.kind)).toEqual(['same', 'same', 'changed', 'added', 'same']);
    expect(rows[2]).toMatchObject({ left: '  "b": 2', right: '  "b": 3,', leftNo: 3, rightNo: 3 });
    expect(rows[3]).toMatchObject({ left: null, right: '  "c": 4', leftNo: null, rightNo: 4 });
    expect(rows[4]).toMatchObject({ leftNo: 4, rightNo: 5 });
  });

  it('reports removed lines and identical documents', () => {
    expect(diffLines('x\ny\nz', 'x\nz').map((r) => r.kind)).toEqual(['same', 'removed', 'same']);
    expect(diffLines('same', 'same').every((r) => r.kind === 'same')).toBe(true);
    expect(diffLines('', 'a')).toEqual([{ kind: 'added', left: null, right: 'a', leftNo: null, rightNo: 1 }]);
  });

  it('compares versions on name, trigger, settings, limits and definition', () => {
    const base = { id: 1, versionNo: 1, triggerEvent: 'schedule.fired', createdAt: '2026-12-01', definition: { start: 'a', nodes: [] }, triggerConfig: { frequency: 'DAILY', time: '08:00' }, name: 'A', maxRunsPerEntityPerDay: 5 };
    const rows = diffLines(versionSnapshot(base), versionSnapshot({ ...base, versionNo: 2, triggerConfig: { frequency: 'DAILY', time: '09:00' } }));
    expect(rows.filter((r) => r.kind !== 'same')).toEqual([expect.objectContaining({ kind: 'changed', left: '    "time": "08:00"', right: '    "time": "09:00"' })]);
  });
});

describe('trigger settings', () => {
  it('validates the inactive-customer period', () => {
    expect(validateTriggerSettings('customer.inactive', { inactiveDays: 30 })).toEqual([]);
    expect(validateTriggerSettings('customer.inactive', { inactiveDays: 0 }).map((i) => i.key)).toEqual(['automationX.trigger.inactiveDaysRange']);
    expect(validateTriggerSettings('customer.inactive', null)).toHaveLength(1);
    expect(validateTriggerSettings('lead.created', null)).toEqual([]);
  });

  it('validates schedules like the server (time HH:mm, weekday for weekly, day for monthly)', () => {
    expect(validateTriggerSettings('schedule.fired', { frequency: 'DAILY', time: '08:30' })).toEqual([]);
    expect(validateTriggerSettings('schedule.fired', { frequency: 'WEEKLY', time: '8:30' }).map((i) => i.key))
      .toEqual(['automationX.trigger.timeInvalid', 'automationX.trigger.dayOfWeekRequired']);
    expect(validateTriggerSettings('schedule.fired', { frequency: 'MONTHLY', time: '23:59', dayOfMonth: 32 }).map((i) => i.key)).toEqual(['automationX.trigger.dayOfMonthRequired']);
    expect(validateTriggerSettings('schedule.fired', {}).map((i) => i.key)).toContain('automationX.trigger.frequencyRequired');
  });

  it('sends only the keys the trigger uses', () => {
    expect(normalizeTriggerSettings('schedule.fired', { frequency: 'weekly', time: '07:00', dayOfWeek: 1, dayOfMonth: 5, inactiveDays: 3 }))
      .toEqual({ frequency: 'WEEKLY', time: '07:00', dayOfWeek: 1 });
    expect(normalizeTriggerSettings('customer.inactive', { inactiveDays: 60, frequency: 'DAILY' })).toEqual({ inactiveDays: 60 });
    expect(normalizeTriggerSettings('lead.created', { inactiveDays: 60 })).toBeNull();
  });
});

describe('extension nodes', () => {
  it('are known to the builder with fallback forms', () => {
    for (const t of ['create_quotation', 'create_contract', 'create_project_task', 'create_ticket', 'create_reminder', 'run_ai_agent']) {
      expect(KNOWN_NODE_TYPES).toContain(t);
      expect(FALLBACK_SCHEMAS[t].length).toBeGreaterThan(0);
    }
  });

  it('parses installment splits', () => {
    expect(parseInstallments('')).toEqual([100]);
    expect(parseInstallments('30, 40;30')).toEqual([30, 40, 30]);
    expect(parseInstallments('50,40')).toBeNull();
    expect(parseInstallments('33.333,33.333,33.334')).toBeNull();
    expect(parseInstallments('33.33,33.33,33.34')).toEqual([33.33, 33.33, 33.34]);
    expect(parseInstallments(Array(20).fill('5').join(','))).toBeNull();
  });

  it('mirror the server rules', () => {
    expect(keys(node('create_quotation', { title: 'BG' }), 'opportunity.created')).toEqual([]);
    expect(keys(node('create_quotation', { vatPercent: 120 }), 'lead.created')).toEqual(['automation.missingField', 'automationX.node.range', 'automationX.node.needsOpportunity']);
    expect(keys(node('create_contract', { installments: '50,40' }), 'quotation.accepted')).toEqual(['automationX.node.installments']);
    expect(keys(node('create_contract', {}), 'lead.created')).toEqual(['automationX.node.needsQuotation']);
    expect(keys(node('create_ticket', { title: 't', description: 'd' }), 'ticket.created')).toEqual(['automationX.node.ticketLoop']);
    expect(keys(node('create_reminder', { title: 't', user: 'owner.id' }))).toEqual(['automationX.node.reminderWhen']);
    expect(keys(node('create_reminder', { title: 't', userId: 3, relativeTo: 'contract.maintenanceEndDate', offsetDays: -30, atTime: '9h' }))).toEqual(['automationX.node.atTime']);
    expect(keys(node('run_ai_agent', { agentType: 'ROBOT', prompt: 'x', outputKey: '1abc' }))).toEqual(['automation.missingField', 'automationX.node.outputKey']);
    expect(keys(node('run_ai_agent', { agentType: 'SALES', prompt: 'Gợi ý bước tiếp theo', outputKey: 'advice', proposeTask: true }))).toEqual([]);
  });

  it('are validated as part of the workflow with the trigger', () => {
    const def = { start: 'a1', nodes: [node('create_ticket', { title: 't', description: 'd' }), { id: 'end', type: 'end', config: {} }] };
    expect(validateWorkflow(def, 'project.created')).toEqual([]);
    expect(validateWorkflow(def, 'ticket.created').map((i) => i.key)).toEqual(['automationX.node.ticketLoop']);
  });
});

describe('helpers', () => {
  it('reads the definition object of the API and the older JSON string', () => {
    expect(definitionText({ definition: { start: 'a', nodes: [] } })).toBe('{"start":"a","nodes":[]}');
    expect(definitionText({ definitionJson: '{"start":"b"}' })).toBe('{"start":"b"}');
    expect(definitionText(null)).toBeNull();
  });

  it('classifies executions and links created records', () => {
    expect(canRerun({ status: 'FAILED', isTestRun: false })).toBe(true);
    expect(canRerun({ status: 'FAILED', isTestRun: true })).toBe(false);
    expect(canRerun({ status: 'COMPLETED', isTestRun: false })).toBe(false);
    expect(executionOrigin({ isTestRun: false, rerunOfExecutionId: 4 })).toBe('RERUN');
    expect(executionOrigin({ isTestRun: true, rerunOfExecutionId: null })).toBe('TEST');
    expect(resultLink({ resultType: 'QUOTATION', resultId: 5 })).toBe('/quotations/5');
    expect(resultLink({ resultType: 'REMINDER', resultId: 5 })).toBeNull();
  });
});
