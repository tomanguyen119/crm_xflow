import { describe, expect, it } from 'vitest';
import {
  actionPreview, answerGrounding, budgetBlock, budgetUsed, citationLabel, fieldErrors, groupTurns, orgBudgetUsed, parseAnswer, recordRoute, unverifiedCitations,
  validatePolicy,
} from './ai';
import type { AgentAction, AgentPolicy, AiBudget, ConversationMessage, ToolCall } from '@/types/ai';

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

describe('actionPreview of draft actions', () => {
  it('lists the quotation lines with the price-list price and the subtotal', () => {
    const rows = actionPreview({ actionType: 'QUOTATION_DRAFT', payload: {
      title: 'BG', customerId: 3, customerName: 'ACME', quotationType: 'NEW', currency: 'VND', previewSubTotal: 600000000, validUntil: null, notes: null,
      items: [{ itemType: 'LICENSE', productName: 'HR', moduleName: null, quantity: 2, unit: 'gói', previewUnitPrice: 300000000, vatPercent: 10 }],
    } });
    expect(rows.find((r) => r.label === 'customer')?.to).toBe('ACME');
    const items = String(rows.find((r) => r.label === 'items')?.to);
    expect(items).toContain('HR');
    expect(items).toContain('LICENSE');
    expect(items).toContain('VAT 10%');
    expect(rows.find((r) => r.label === 'items')?.multiline).toBe(true);
  });
  it('shows ticket reply visibility and the assignee change', () => {
    expect(actionPreview({ actionType: 'TICKET_REPLY', payload: { ticketId: 1, body: 'Xin chào', isInternal: true } })[0]).toEqual({ label: 'visibility', to: 'INTERNAL' });
    expect(actionPreview({ actionType: 'TICKET_ASSIGN', payload: { ticketId: 1, assigneeUserId: 4, assigneeName: 'An', fromAssigneeName: null } }))
      .toEqual([{ label: 'assignee', from: null, to: 'An' }]);
  });
  it('shows the template body of a template draft', () => {
    const rows = actionPreview({ actionType: 'TEMPLATE_DRAFT', payload: { code: 'WELCOME', channel: 'EMAIL', purpose: 'MARKETING', language: 'vi', name: 'Chào', subject: 'S', body: 'B' } });
    expect(rows.find((r) => r.label === 'body')).toMatchObject({ to: 'B', multiline: true });
    expect(rows.find((r) => r.label === 'code')?.to).toBe('WELCOME');
  });
});

describe('budgetUsed', () => {
  it('clamps to 0..1', () => {
    expect(budgetUsed({ usedToday: 50, dailyBudget: 200 })).toBe(0.25);
    expect(budgetUsed({ usedToday: 500, dailyBudget: 200 })).toBe(1);
    expect(budgetUsed({ usedToday: 5, dailyBudget: 0 })).toBe(0);
  });
});

describe('organisation budget', () => {
  const b = (o: Partial<AiBudget>): AiBudget => ({ usedToday: 0, dailyBudget: 1000, remaining: 1000, maxToolIterations: 8, orgUsed: 0, orgLimit: 0, orgRemaining: null, ...o });
  it('computes the used fraction only when there is an organisation cap', () => {
    expect(orgBudgetUsed(b({ orgUsed: 250, orgLimit: 1000, orgRemaining: 750 }))).toBe(0.25);
    expect(orgBudgetUsed(b({ orgUsed: 5000, orgLimit: 1000, orgRemaining: 0 }))).toBe(1);
    expect(orgBudgetUsed(b({ orgUsed: 5000, orgLimit: 0 }))).toBe(0);
    expect(orgBudgetUsed(null)).toBe(0);
  });
  it('blocks on the user budget first, then on the organisation budget', () => {
    expect(budgetBlock(undefined)).toBeNull();
    expect(budgetBlock(b({}))).toBeNull();
    expect(budgetBlock(b({ remaining: 0, orgLimit: 100, orgRemaining: 0 }))).toBe('user');
    expect(budgetBlock(b({ orgUsed: 100, orgLimit: 100, orgRemaining: 0 }))).toBe('org');
    expect(budgetBlock(b({ orgUsed: 99, orgLimit: 100, orgRemaining: 1 }))).toBeNull();
    // unlimited organisation: orgRemaining is null and never blocks
    expect(budgetBlock(b({ orgUsed: 10_000_000, orgLimit: 0, orgRemaining: null }))).toBeNull();
  });
});

describe('answerGrounding', () => {
  const m = (o: Partial<ConversationMessage>) => ({ text: '', citations: [], unverifiedNumbers: [], ...o }) as ConversationMessage;
  it('prefers the live turn result', () => {
    expect(answerGrounding(m({ unverifiedNumbers: ['1'] }), { messageId: 1, text: '', outcome: 'COMPLETED', citations: [], unverifiedCitations: ['LEAD#9'], unverifiedNumbers: ['42'], withheld: true }))
      .toEqual({ numbers: ['42'], citations: ['LEAD#9'] });
  });
  it('uses stored citations, else recomputes them from the answer (or the withheld original)', () => {
    expect(answerGrounding(m({ text: 'x [LEAD#9] [LEAD#12]', citations: [lead], unverifiedNumbers: ['7'] }))).toEqual({ numbers: ['7'], citations: ['LEAD#9'] });
    expect(answerGrounding(m({ text: 'notice', withheld: true, withheldText: 'orig [TICKET#3]', citations: [] }))).toEqual({ numbers: [], citations: ['TICKET#3'] });
    expect(answerGrounding(m({ text: 'notice', withheld: true, withheldText: null, unverifiedCitations: ['CUSTOMER#4'] }))).toEqual({ numbers: [], citations: ['CUSTOMER#4'] });
    expect(answerGrounding(m({ text: 'notice [LEAD#5]', withheld: true, withheldText: null }))).toEqual({ numbers: [], citations: [] });
  });
});

describe('validatePolicy', () => {
  const ok: AgentPolicy = { dailyTokenBudgetPerUser: 200_000, maxToolIterations: 8, maxTokensPerResponse: 4096, digestEnabled: true, dailyTokenBudgetOrg: 0, groundingMode: 'BLOCK' };
  it('accepts valid values, including 0 = no organisation cap', () => {
    expect(validatePolicy(ok)).toEqual({});
    expect(validatePolicy({ ...ok, dailyTokenBudgetOrg: 10_000, groundingMode: 'WARN' })).toEqual({});
    expect(validatePolicy({ ...ok, dailyTokenBudgetOrg: 1_000_000_000 })).toEqual({});
  });
  it('rejects out-of-range or non-integer values and an unknown grounding mode', () => {
    expect(validatePolicy({ ...ok, dailyTokenBudgetOrg: 9_999 }).dailyTokenBudgetOrg).toEqual({ key: 'ai.orgBudgetRange', params: { min: 10_000, max: 1_000_000_000 } });
    expect(validatePolicy({ ...ok, dailyTokenBudgetOrg: 1_000_000_001 }).dailyTokenBudgetOrg).toBeDefined();
    expect(validatePolicy({ ...ok, dailyTokenBudgetOrg: -1 }).dailyTokenBudgetOrg).toBeDefined();
    expect(validatePolicy({ ...ok, dailyTokenBudgetOrg: NaN }).dailyTokenBudgetOrg).toBeDefined();
    expect(validatePolicy({ ...ok, maxToolIterations: 26 }).maxToolIterations).toEqual({ key: 'validation.range', params: { min: 1, max: 25 } });
    expect(validatePolicy({ ...ok, dailyTokenBudgetPerUser: 1500.5 }).dailyTokenBudgetPerUser).toBeDefined();
    expect(validatePolicy({ ...ok, groundingMode: 'OFF' as AgentPolicy['groundingMode'] }).groundingMode).toBeDefined();
  });
});

describe('fieldErrors', () => {
  it('maps problem+json field keys to camelCase form fields', () => {
    expect(fieldErrors({ DailyTokenBudgetOrg: ['Too small'], '$.groundingMode': ['Invalid', 'Use BLOCK or WARN'], 'Policy.MaxToolIterations': ['x'] }))
      .toEqual({ dailyTokenBudgetOrg: 'Too small', groundingMode: 'Invalid Use BLOCK or WARN', maxToolIterations: 'x' });
    expect(fieldErrors(undefined)).toEqual({});
  });
});
