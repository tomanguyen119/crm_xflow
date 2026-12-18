// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { AiBudget, ConversationDetail, TurnResult } from '@/types/ai';

const get = vi.fn();
const post = vi.fn();
const stream = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), stream: (...a: unknown[]) => stream(...a) },
}));
const { AiChatPage } = await import('./AiChatPage');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;
Element.prototype.scrollIntoView = () => undefined;

const budget: AiBudget = { usedToday: 0, dailyBudget: 1000, remaining: 1000, maxToolIterations: 8, orgUsed: 0, orgLimit: 0, orgRemaining: null };
const conversation = { id: 7, agentType: 'SALES', title: 'Q', status: 'ACTIVE', totalInputTokens: 0, totalOutputTokens: 0, totalCost: 0, createdAt: '2026-12-18T00:00:00Z' };
const answerMsg = (o: Record<string, unknown> = {}) => ({
  id: 2, turnId: 't1', role: 'assistant', kind: 'ANSWER', text: 'Có 3 lead', citations: [], unverifiedNumbers: [], inputTokens: 1, outputTokens: 1, createdAt: '2026-12-18T00:00:02Z', ...o,
});
const promptMsg = { id: 1, turnId: 't1', role: 'user', kind: 'PROMPT', text: 'Bao nhiêu lead?', citations: [], unverifiedNumbers: [], inputTokens: 0, outputTokens: 0, createdAt: '2026-12-18T00:00:01Z' };
let detail: ConversationDetail;
let usage: AiBudget;

/** A controllable text/event-stream response. */
function controlledStream() {
  const enc = new TextEncoder();
  let ctl!: ReadableStreamDefaultController<Uint8Array>;
  const body = new ReadableStream<Uint8Array>({ start(c) { ctl = c; } });
  return {
    response: new Response(body, { status: 200, headers: { 'Content-Type': 'text/event-stream' } }),
    send: (event: string, data: unknown) => ctl.enqueue(enc.encode(`event: ${event}\ndata: ${JSON.stringify(data)}\n\n`)),
    close: () => ctl.close(),
    fail: (e: unknown) => ctl.error(e),
  };
}

let root: Root;
let host: HTMLDivElement;
let path = '';
function Where() { path = useLocation().pathname; return null; }
const render = async (url: string) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter initialEntries={[url]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Where />
          <Routes><Route path="/ai" element={<AiChatPage />} /><Route path="/ai/c/:id" element={<AiChatPage />} /></Routes>
        </MemoryRouter>
      </ToastProvider></QueryClientProvider>,
    );
  });
};
const q = (id: string) => host.querySelector(`[data-testid="${id}"]`);
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${host.innerHTML.slice(0, 500)}`); await tick(); }
};
const type = async (value: string) => {
  const ta = host.querySelector('textarea') as HTMLTextAreaElement;
  const setter = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value')!.set!;
  await act(async () => { setter.call(ta, value); ta.dispatchEvent(new Event('input', { bubbles: true })); });
};
const submit = async () => { await act(async () => { (host.querySelector('form') as HTMLFormElement).requestSubmit(); }); };

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  detail = { conversation, messages: [], toolCalls: [], actions: [] };
  usage = budget;
  get.mockReset(); post.mockReset(); stream.mockReset();
  get.mockImplementation(async (p: string) => {
    if (p === 'ai/agents') return [{ agentType: 'SALES', permission: 'ai.agents.sales', tools: ['search_leads'] }];
    if (p === 'ai/usage') return usage;
    if (p === 'ai/conversations') return { items: [], total: 0, page: 1, pageSize: 50 };
    if (p === 'ai/conversations/7') return detail;
    throw new Error(`unexpected GET ${p}`);
  });
});
afterEach(() => { act(() => root.unmount()); host.remove(); });

describe('AiChatPage Ask AI entry point', () => {
  it('selects the agent and fills the prompt of the link without sending it', async () => {
    get.mockImplementation(async (p: string) => {
      if (p === 'ai/agents') return [{ agentType: 'SALES', permission: 'ai.agents.sales', tools: [] }, { agentType: 'SUPPORT', permission: 'ai.agents.support', tools: [] }];
      if (p === 'ai/usage') return usage;
      if (p === 'ai/conversations') return { items: [], total: 0, page: 1, pageSize: 50 };
      throw new Error(`unexpected GET ${p}`);
    });
    post.mockResolvedValue({ conversation: { ...conversation, agentType: 'SUPPORT' }, turn: null });
    stream.mockReturnValue(new Promise(() => undefined));
    await render(`/ai?agent=SUPPORT&prompt=${encodeURIComponent('Phân tích [TICKET#5]')}`);
    await waitFor(() => (host.querySelector('textarea') as HTMLTextAreaElement | null)?.value === 'Phân tích [TICKET#5]');
    expect(post).not.toHaveBeenCalled();
    expect(stream).not.toHaveBeenCalled();
    await submit();
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0][1]).toMatchObject({ agentType: 'SUPPORT' });
  });
});

describe('AiChatPage streaming', () => {
  it('creates the conversation, streams progress across the route change and shows the answer', async () => {
    post.mockResolvedValue({ conversation, turn: null });
    const s = controlledStream();
    stream.mockResolvedValue(s.response);
    await render('/ai');
    await waitFor(() => !!host.querySelector('textarea'));
    await type('Bao nhiêu lead?');
    await submit();
    await waitFor(() => path === '/ai/c/7' && stream.mock.calls.length === 1);
    expect(post).toHaveBeenCalledWith('ai/conversations', { agentType: 'SALES', title: 'Bao nhiêu lead?' }, expect.anything());
    expect(stream.mock.calls[0][0]).toBe('ai/conversations/7/messages/stream');
    expect(stream.mock.calls[0][1]).toEqual({ message: 'Bao nhiêu lead?' });

    await act(async () => { s.send('status', { phase: 'thinking' }); });
    await waitFor(() => q('ai-phase')?.textContent === 'Đang suy nghĩ…');
    expect(q('ai-pending')?.textContent).toContain('Bao nhiêu lead?');
    expect(q('ai-stop')).not.toBeNull();
    await act(async () => { s.send('status', { phase: 'tool', tool: 'search_leads' }); s.send('tool_result', { tool: 'search_leads', isError: false, recordCount: 3 }); });
    await waitFor(() => (q('ai-steps')?.textContent ?? '').includes('3 bản ghi'));
    await act(async () => { s.send('status', { phase: 'verifying' }); });
    await waitFor(() => q('ai-phase')?.textContent === 'Đang kiểm chứng số liệu…');

    detail = { conversation, messages: [promptMsg, answerMsg()] as ConversationDetail['messages'], toolCalls: [], actions: [] };
    const result: TurnResult = {
      conversationId: 7, turnId: 't1', answer: { messageId: 2, text: 'Có 3 lead', outcome: 'COMPLETED', citations: [], unverifiedCitations: [], unverifiedNumbers: [], withheld: false },
      toolCalls: [], sources: [], proposedActions: [], usage: { inputTokens: 1, outputTokens: 1, cacheReadTokens: 0, cacheWriteTokens: 0, modelCalls: 1 },
      budget: { ...budget, usedToday: 2, remaining: 998 },
    };
    await act(async () => { s.send('answer', result); s.close(); });
    await waitFor(() => !q('ai-pending') && (q('ai-answer')?.textContent ?? '') === 'Có 3 lead');
    expect(q('ai-error')).toBeNull();
  });

  it('shows the organisation budget error of an error event and puts the question back', async () => {
    const s = controlledStream();
    stream.mockResolvedValue(s.response);
    await render('/ai/c/7');
    await waitFor(() => !!host.querySelector('textarea'));
    await type('Câu hỏi');
    await submit();
    await waitFor(() => stream.mock.calls.length === 1);
    await act(async () => { s.send('error', { code: 'ai_org_token_budget_exceeded', title: 'x', status: 422 }); s.close(); });
    await waitFor(() => !!q('ai-error'));
    expect(q('ai-error')?.textContent).toBe(i18n.t('ai.errors.ai_org_token_budget_exceeded'));
    expect((host.querySelector('textarea') as HTMLTextAreaElement).value).toBe('Câu hỏi');
  });

  it('Stop aborts the stream', async () => {
    stream.mockImplementation((_p: string, _b: unknown, signal: AbortSignal) => new Promise((_r, reject) => {
      signal.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError')));
    }));
    await render('/ai/c/7');
    await waitFor(() => !!host.querySelector('textarea'));
    await type('Dừng tôi');
    await submit();
    await waitFor(() => !!q('ai-stop'));
    await act(async () => { (q('ai-stop') as HTMLButtonElement).click(); });
    await waitFor(() => !!q('ai-stopped'));
    expect(q('ai-pending')).toBeNull();
    expect(q('ai-error')).toBeNull();
    expect((host.querySelector('textarea') as HTMLTextAreaElement).value).toBe('Dừng tôi');
  });

  it('renders withheld answers in the warning style and disables sending when the organisation budget is used up', async () => {
    usage = { ...budget, orgUsed: 50_000, orgLimit: 50_000, orgRemaining: 0 };
    detail = {
      conversation, toolCalls: [], actions: [],
      messages: [promptMsg, answerMsg({ text: 'Câu trả lời bị giữ lại.', withheld: true, withheldText: null, unverifiedNumbers: ['9 tỷ'] })] as ConversationDetail['messages'],
    };
    await render('/ai/c/7');
    await waitFor(() => !!q('ai-withheld'));
    expect(q('ai-withheld')?.textContent).toContain('Câu trả lời bị giữ lại.');
    expect(q('ai-withheld-list')?.textContent).toContain('9 tỷ');
    expect(host.textContent).not.toContain(i18n.t('ai.originalAnswer'));
    await waitFor(() => !!q('ai-budget-blocked'));
    expect(q('ai-budget-blocked')?.textContent).toBe(i18n.t('ai.errors.ai_org_token_budget_exceeded'));
    await type('x');
    const sendBtn = host.querySelector('button[type="submit"]') as HTMLButtonElement;
    expect(sendBtn.disabled).toBe(true);
  });
});
