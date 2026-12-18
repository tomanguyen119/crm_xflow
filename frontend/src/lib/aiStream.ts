import { ApiError, type ApiClient } from './api';
import { readSseStream, type SseEvent } from './sse';
import type { StreamError, StreamStatus, StreamToolResult, TurnResult } from '@/types/ai';

/** Error code used when the event stream ends without an `answer` or `error` event (connection dropped). */
export const AI_STREAM_INTERRUPTED = 'ai_stream_interrupted';

export type TurnPhase = 'thinking' | 'tool' | 'verifying' | 'retrying';
export interface ToolStep { tool: string; state: 'running' | 'done' | 'error'; recordCount: number | null }
export interface TurnProgress { phase: TurnPhase; tool: string | null; steps: ToolStep[] }

export const initialProgress: TurnProgress = { phase: 'thinking', tool: null, steps: [] };

function parseJson<T>(data: string): T | null {
  try { return JSON.parse(data) as T; } catch { return null; }
}

/**
 * Applies a `status` / `tool_result` event to the live progress of a turn (pure). A `tool` status opens a running step;
 * the next `tool_result` of the same tool closes the oldest still running step of that tool with its record count.
 */
export function reduceProgress(p: TurnProgress, e: SseEvent): TurnProgress {
  if (e.event === 'status') {
    const s = parseJson<StreamStatus>(e.data);
    if (!s || !s.phase) return p;
    switch (s.phase) {
      case 'tool': {
        const tool = s.tool || '?';
        return { phase: 'tool', tool, steps: [...p.steps, { tool, state: 'running', recordCount: null }] };
      }
      case 'thinking':
      case 'verifying':
      case 'retrying':
        return { ...p, phase: s.phase, tool: null };
      default:
        return p;
    }
  }
  if (e.event === 'tool_result') {
    const r = parseJson<StreamToolResult>(e.data);
    if (!r || !r.tool) return p;
    const steps = [...p.steps];
    const done: ToolStep = { tool: r.tool, state: r.isError ? 'error' : 'done', recordCount: Number.isFinite(r.recordCount) ? r.recordCount : null };
    const i = steps.findIndex((s) => s.tool === r.tool && s.state === 'running');
    if (i >= 0) steps[i] = done;
    else steps.push(done);
    return { ...p, steps };
  }
  return p;
}

/** ApiError for an `error` event of the stream, so it is handled like the same error returned before the stream started. */
export function streamErrorToApiError(e: StreamError | null): ApiError {
  const status = e?.status && e.status > 0 ? e.status : 500;
  return new ApiError(status, { status, code: e?.code ?? undefined, title: e?.title ?? undefined });
}

/**
 * Runs one turn through `POST ai/conversations/{id}/messages/stream` and resolves with the TurnResult of the `answer` event.
 * Progress events are reported through `onProgress`. Problem+json responses before the stream and `error` events are thrown as
 * ApiError; an aborted signal rejects with the fetch AbortError; a stream that ends without answer throws `ai_stream_interrupted`.
 */
export async function streamTurn(
  client: Pick<ApiClient, 'stream'>, conversationId: number, message: string,
  opts: { signal?: AbortSignal; onProgress?: (p: TurnProgress) => void } = {},
): Promise<TurnResult> {
  const res = await client.stream(`ai/conversations/${conversationId}/messages/stream`, { message }, opts.signal);
  if (!res.body) throw new ApiError(502, { status: 502, code: AI_STREAM_INTERRUPTED });
  let progress = initialProgress;
  const out: { answer: TurnResult | null; failure: ApiError | null } = { answer: null, failure: null };
  await readSseStream(res.body, (e) => {
    switch (e.event) {
      case 'answer':
        out.answer = parseJson<TurnResult>(e.data);
        if (!out.answer) out.failure = new ApiError(502, { status: 502, code: AI_STREAM_INTERRUPTED });
        return false;
      case 'error':
        out.failure = streamErrorToApiError(parseJson<StreamError>(e.data));
        return false;
      case 'status':
      case 'tool_result':
        progress = reduceProgress(progress, e);
        opts.onProgress?.(progress);
        return true;
      default:
        return true;
    }
  });
  if (out.failure) throw out.failure;
  if (!out.answer) {
    if (opts.signal?.aborted) throw new DOMException('Aborted', 'AbortError');
    throw new ApiError(502, { status: 502, code: AI_STREAM_INTERRUPTED });
  }
  return out.answer;
}
