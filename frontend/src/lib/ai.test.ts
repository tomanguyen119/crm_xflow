import { describe, expect, it } from 'vitest';
import { actionPreview, budgetUsed, citationLabel, groupTurns, parseAnswer, recordRoute, unverifiedCitations } from './ai';
import type { AgentAction, ConversationMessage, ToolCall } from '@/types/ai';

const lead = { entityType: 'LEAD', id: 12, code: 'LD0000012', label: 'Công ty ABC' };

describe('citation parsing', () => {
  it('splits text and citations, linking only verified ones', () => {
    const segs = parseAnswer('Lead [LEAD#12] is hot; see [CUSTOMER#7].', [lead]);
    expect(segs.map((s) => s.kind)).toEqual(['text', 'cite', 'text', 'cite', 'text']);
    const [, a, , b] = segs;
    expect(a).toMatchObject({ kind: 'cite', entityType: 'LEAD', id: 12, verified: true, to: '/leads/12' });
    expect(b).toMatchObject({ kind: 'cite', entityType: 'CUSTOMER', id: 7, verified: false, to: null });
    if (a.kind === 'cite') expect(citationLabel(a)).toBe('LD0000012');
    if (b.kind === 'cite') expect(citationLabel(b)).toBe('CUSTOMER#7');
  });

  it('handles citations at the edges, adjacent citations and empty text', () => {
    expect(parseAnswer('', [])).toEqual([]);
    expect(parseAnswer(null)).toEqual([]);
    const segs = parseAnswer('[LEAD#12][LEAD#12]', [lead]);
    expect(segs).toHaveLength(2);
    expect(segs.every((s) => s.kind === 'cite')).toBe(true);
  });

  it('ignores markers that do not match the backend pattern', () => {
    const segs = parseAnswer('[lead#1] [LEAD#] [LEAD#abc] [LEAD 1] #5', []);
    expect(segs).toEqual([{ kind: 'text', text: '[lead#1] [LEAD#] [LEAD#abc] [LEAD 1] #5' }]);
  });

  it('lists distinct unverified citations', () => {
    expect(unverifiedCitations('[LEAD#12] [LEAD#13] [LEAD#13] [TICKET#2]', [lead])).toEqual(['LEAD#13', 'TICKET#2']);
  });

  it('maps record types to routes', () => {
    expect(recordRoute('OPPORTUNITY', 3)).toBe('/opportunities/3');
    expect(recordRoute('QUOTATION', 3)).toBe('/quotations/3');
    expect(recordRoute('CONTRACT', 3)).toBe('/contracts/3');
    expect(recordRoute('PROJECT', 3)).toBe('/projects/3');
    expect(recordRoute('TICKET', 3)).toBe('/tickets/3');
    expect(recordRoute('customer', 3)).toBe('/customers/3');
    expect(recordRoute('USER', 3)).toBeNull();
    expect(recordRoute('PROJECT_TASK', 3)).toBeNull();
  });

  it('does not link a verified citation of a type without a screen', () => {
    const [seg] = parseAnswer('[USER#4]', [{ entityType: 'USER', id: 4, label: 'An' }]);
    expect(seg).toMatchObject({ verified: true, to: null });
  });
});

const msg = (id: number, turnId: string, kind: string, createdAt: string, text = ''): ConversationMessage => ({
  id, turnId, role: kind === 'PROMPT' ? 'user' : 'assistant', kind, text, citations: [], unverifiedNumbers: [], inputTokens: 0, outputTokens: 0, createdAt,
});

describe('groupTurns', () => {
  it('groups prompts, answers, tool calls and actions by turn', () => {
    const messages = [
      msg(1, 't1', 'PROMPT', '2026-01-01T00:00:00Z', 'q1'), msg(2, 't1', 'TOOL_USE', '2026-01-01T00:00:01Z'), msg(3, 't1', 'ANSWER', '2026-01-01T00:00:05Z', 'a1'),
      msg(4, 't2', 'PROMPT', '2026-01-01T00:01:00Z', 'q2'), msg(5, 't2', 'ANSWER', '2026-01-01T00:01:05Z', 'a2'),
    ];
    const calls = [{ id: 1, turnId: 't1', toolName: 'search_leads' } as ToolCall];
    const actions = [{ id: 9, createdAt: '2026-01-01T00:01:03Z' } as AgentAction, { id: 8, createdAt: '2026-01-01T00:00:03Z' } as AgentAction];
    const turns = groupTurns(messages, calls, actions);
    expect(turns.map((t) => [t.prompt?.text, t.answer?.text, t.toolCalls.length, t.actions.map((a) => a.id)])).toEqual([
      ['q1', 'a1', 1, [8]], ['q2', 'a2', 0, [9]],
    ]);
  });
});

describe('actionPreview', () => {
  it('shows the status change with the current value', () => {
    expect(actionPreview({ actionType: 'UPDATE_LEAD_STATUS', payload: { leadId: 1, fromStatus: 'NEW', status: 'CONTACTED', reason: 'called' } }))
      .toEqual([{ label: 'status', from: 'NEW', to: 'CONTACTED' }, { label: 'reason', to: 'called' }]);
  });
  it('shows the message preview', () => {
    const rows = actionPreview({ actionType: 'SEND_MESSAGE', payload: { channel: 'EMAIL', recipient: 'a@b.vn', templateCode: 'FOLLOW', language: 'vi', previewSubject: 'Hi', previewBody: 'Body' } });
    expect(rows.find((r) => r.label === 'body')).toMatchObject({ to: 'Body', multiline: true });
    expect(rows.find((r) => r.label === 'template')?.to).toBe('FOLLOW · vi');
  });
});

describe('budgetUsed', () => {
  it('clamps to 0..1', () => {
    expect(budgetUsed({ usedToday: 50, dailyBudget: 200 })).toBe(0.25);
    expect(budgetUsed({ usedToday: 500, dailyBudget: 200 })).toBe(1);
    expect(budgetUsed({ usedToday: 5, dailyBudget: 0 })).toBe(0);
  });
});
