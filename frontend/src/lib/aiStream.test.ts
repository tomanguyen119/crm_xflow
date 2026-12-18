import { describe, expect, it, vi } from 'vitest';
import { ApiError, createApiClient, REFRESH_TOKEN_KEY, type KeyValueStorage } from './api';
import { AI_STREAM_INTERRUPTED, initialProgress, reduceProgress, streamTurn, type TurnProgress } from './aiStream';
import type { TurnResult } from '@/types/ai';

const memoryStorage = (init: Record<string, string> = {}): KeyValueStorage => {
  const data = { ...init };
  return { getItem: (k) => data[k] ?? null, setItem: (k, v) => { data[k] = v; }, removeItem: (k) => { delete data[k]; } };
};

const turn: TurnResult = {
  conversationId: 5, turnId: 't1',
  answer: { messageId: 9, text: 'Có 3 lead [LEAD#1]', outcome: 'COMPLETED', citations: [{ entityType: 'LEAD', id: 1 }], unverifiedCitations: [], unverifiedNumbers: [], withheld: false },
  toolCalls: [], sources: [], proposedActions: [], usage: { inputTokens: 10, outputTokens: 5, cacheReadTokens: 0, cacheWriteTokens: 0, cost: null, modelCalls: 1 },
  budget: { usedToday: 15, dailyBudget: 1000, remaining: 985, maxToolIterations: 8, orgUsed: 100, orgLimit: 0, orgRemaining: null },
};

const sse = (name: string, data: unknown) => `event: ${name}\ndata: ${JSON.stringify(data)}\n\n`;

function streamResponse(chunks: string[]) {
  const enc = new TextEncoder();
  const body = new ReadableStream<Uint8Array>({ start(c) { chunks.forEach((x) => c.enqueue(enc.encode(x))); c.close(); } });
  return new Response(body, { status: 200, headers: { 'Content-Type': 'text/event-stream' } });
}

function client(handler: (url: string, init: RequestInit) => Response | Promise<Response>) {
  const calls: { url: string; init: RequestInit }[] = [];
  const fetchImpl = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    calls.push({ url: String(input), init: init ?? {} });
    return handler(String(input), init ?? {});
  });
  const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: fetchImpl as unknown as typeof fetch, storage: memoryStorage({ [REFRESH_TOKEN_KEY]: 'r' }) });
  api.setTokens({ accessToken: 'tok', refreshToken: 'r' });
  return { api, calls };
}

describe('reduceProgress', () => {
  const ev = (event: string, data: unknown) => ({ event, data: JSON.stringify(data) });
  it('tracks phases and tool steps with record counts', () => {
    let p: TurnProgress = initialProgress;
    p = reduceProgress(p, ev('status', { phase: 'tool', tool: 'search_leads' }));
    expect(p).toEqual({ phase: 'tool', tool: 'search_leads', steps: [{ tool: 'search_leads', state: 'running', recordCount: null }] });
    p = reduceProgress(p, ev('status', { phase: 'tool', tool: 'get_lead' }));
    p = reduceProgress(p, ev('tool_result', { tool: 'search_leads', isError: false, recordCount: 12 }));
    p = reduceProgress(p, ev('tool_result', { tool: 'get_lead', isError: true, recordCount: 0 }));
    p = reduceProgress(p, ev('status', { phase: 'verifying' }));
    expect(p.phase).toBe('verifying');
    expect(p.tool).toBeNull();
    expect(p.steps).toEqual([
      { tool: 'search_leads', state: 'done', recordCount: 12 },
      { tool: 'get_lead', state: 'error', recordCount: 0 },
    ]);
    p = reduceProgress(p, ev('status', { phase: 'retrying' }));
    expect(p.phase).toBe('retrying');
  });

  it('closes the oldest running call of the same tool, appends unmatched results and ignores junk', () => {
    let p = initialProgress;
    p = reduceProgress(p, ev('status', { phase: 'tool', tool: 'list_tasks' }));
    p = reduceProgress(p, ev('status', { phase: 'tool', tool: 'list_tasks' }));
    p = reduceProgress(p, ev('tool_result', { tool: 'list_tasks', isError: false, recordCount: 1 }));
    expect(p.steps.map((s) => s.state)).toEqual(['done', 'running']);
    p = reduceProgress(p, ev('tool_result', { tool: 'run_report', isError: false, recordCount: 4 }));
    expect(p.steps[2]).toEqual({ tool: 'run_report', state: 'done', recordCount: 4 });
    expect(reduceProgress(p, { event: 'status', data: 'not json' })).toBe(p);
    expect(reduceProgress(p, ev('status', { phase: 'unknown' }))).toBe(p);
    expect(reduceProgress(p, ev('ping', {}))).toBe(p);
  });
});

describe('streamTurn', () => {
  it('posts to the stream endpoint with auth + Accept and resolves with the answer, reporting progress', async () => {
    const { api, calls } = client(() => streamResponse([
      sse('status', { phase: 'thinking' }),
      sse('status', { phase: 'tool', tool: 'search_leads' }).slice(0, 20), sse('status', { phase: 'tool', tool: 'search_leads' }).slice(20),
      sse('tool_result', { tool: 'search_leads', isError: false, recordCount: 3 }) + sse('status', { phase: 'verifying' }),
      sse('answer', turn),
    ]));
    const progress: TurnProgress[] = [];
    const r = await streamTurn(api, 5, 'Có bao nhiêu lead?', { onProgress: (p) => progress.push(p) });
    expect(r).toEqual(turn);
    expect(calls[0].url).toBe('/api/v1/ai/conversations/5/messages/stream');
    expect(calls[0].init.method).toBe('POST');
    expect(JSON.parse(String(calls[0].init.body))).toEqual({ message: 'Có bao nhiêu lead?' });
    const headers = calls[0].init.headers as Record<string, string>;
    expect(headers.Authorization).toBe('Bearer tok');
    expect(headers.Accept).toBe('text/event-stream');
    expect(progress.map((p) => p.phase)).toEqual(['thinking', 'tool', 'tool', 'verifying']);
    expect(progress[progress.length - 1].steps).toEqual([{ tool: 'search_leads', state: 'done', recordCount: 3 }]);
  });

  it('throws an ApiError with the code of an error event', async () => {
    const { api } = client(() => streamResponse([sse('status', { phase: 'thinking' }), sse('error', { code: 'ai_org_token_budget_exceeded', title: 'Org budget used up', status: 422 })]));
    const err = await streamTurn(api, 5, 'x').catch((e: unknown) => e);
    expect(err).toBeInstanceOf(ApiError);
    expect(err).toMatchObject({ status: 422, code: 'ai_org_token_budget_exceeded', message: 'Org budget used up' });
  });

  it('throws problem+json errors returned before the stream starts', async () => {
    const { api } = client(() => new Response(JSON.stringify({ status: 422, title: 'Not configured', code: 'ai_not_configured' }), { status: 422, headers: { 'Content-Type': 'application/problem+json' } }));
    await expect(streamTurn(api, 5, 'x')).rejects.toMatchObject({ status: 422, code: 'ai_not_configured' });
  });

  it('refreshes the token on 401 and retries the stream once', async () => {
    let n = 0;
    const { api, calls } = client((url) => {
      if (url.endsWith('/auth/refresh')) return new Response(JSON.stringify({ accessToken: 'new', refreshToken: 'r2' }), { status: 200, headers: { 'Content-Type': 'application/json' } });
      return n++ === 0 ? new Response('', { status: 401 }) : streamResponse([sse('answer', turn)]);
    });
    await expect(streamTurn(api, 5, 'x')).resolves.toEqual(turn);
    expect(calls.map((c) => c.url.replace('/api/v1/', ''))).toEqual(['ai/conversations/5/messages/stream', 'auth/refresh', 'ai/conversations/5/messages/stream']);
    expect((calls[2].init.headers as Record<string, string>).Authorization).toBe('Bearer new');
  });

  it('reports a stream that ends without an answer as interrupted', async () => {
    const { api } = client(() => streamResponse([sse('status', { phase: 'thinking' })]));
    await expect(streamTurn(api, 5, 'x')).rejects.toMatchObject({ code: AI_STREAM_INTERRUPTED });
  });

  it('passes the abort signal to fetch so Stop cancels the request', async () => {
    const ctrl = new AbortController();
    const { api, calls } = client((_url, init) => new Promise<Response>((_resolve, reject) => {
      init.signal?.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError')));
    }));
    const p = streamTurn(api, 5, 'x', { signal: ctrl.signal });
    ctrl.abort();
    await expect(p).rejects.toMatchObject({ name: 'AbortError' });
    expect(calls[0].init.signal).toBe(ctrl.signal);
  });
});
