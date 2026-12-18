import { describe, expect, it, vi } from 'vitest';
import { ApiError, createApiClient, REFRESH_TOKEN_KEY, type KeyValueStorage } from './api';

function memoryStorage(init: Record<string, string> = {}): KeyValueStorage & { data: Record<string, string> } {
  const data = { ...init };
  return { data, getItem: (k) => data[k] ?? null, setItem: (k, v) => { data[k] = v; }, removeItem: (k) => { delete data[k]; } };
}
const json = (status: number, body: unknown, type = 'application/json') => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': type } });

/** Fake backend: /auth/refresh issues "new-token"; other endpoints need it, otherwise 401. */
function fakeBackend(opts: { refreshOk?: boolean; refreshDelay?: number } = {}) {
  const calls: { url: string; auth?: string }[] = [];
  const fetchImpl = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const auth = (init?.headers as Record<string, string> | undefined)?.Authorization;
    calls.push({ url, auth });
    if (url.endsWith('/auth/refresh')) {
      if (opts.refreshDelay) await new Promise((r) => setTimeout(r, opts.refreshDelay));
      return opts.refreshOk === false
        ? json(401, { status: 401, title: 'Invalid refresh token', code: 'invalid_token' }, 'application/problem+json')
        : json(200, { accessToken: 'new-token', refreshToken: 'new-refresh' });
    }
    if (auth !== 'Bearer new-token') return json(401, { status: 401, title: 'Unauthorized' }, 'application/problem+json');
    return json(200, { ok: true, url });
  });
  return { fetchImpl: fetchImpl as unknown as typeof fetch, calls };
}

describe('api client refresh', () => {
  it('refreshes on 401 and retries the request once with the new token', async () => {
    const be = fakeBackend();
    const storage = memoryStorage({ [REFRESH_TOKEN_KEY]: 'old-refresh' });
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: be.fetchImpl, storage });
    api.setTokens({ accessToken: 'expired', refreshToken: 'old-refresh' });
    await expect(api.get<{ ok: boolean }>('leads')).resolves.toMatchObject({ ok: true });
    expect(be.calls.map((c) => c.url)).toEqual(['/api/v1/leads', '/api/v1/auth/refresh', '/api/v1/leads']);
    expect(storage.data[REFRESH_TOKEN_KEY]).toBe('new-refresh');
  });

  it('uses a single refresh for concurrent 401s', async () => {
    const be = fakeBackend({ refreshDelay: 20 });
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: be.fetchImpl, storage: memoryStorage({ [REFRESH_TOKEN_KEY]: 'r' }) });
    api.setTokens({ accessToken: 'expired', refreshToken: 'r' });
    const results = await Promise.all([api.get('a'), api.get('b'), api.get('c')]);
    expect(results).toHaveLength(3);
    expect(be.calls.filter((c) => c.url.endsWith('/auth/refresh'))).toHaveLength(1);
  });

  it('logs out (clears tokens, notifies) when the refresh fails', async () => {
    const be = fakeBackend({ refreshOk: false });
    const storage = memoryStorage({ [REFRESH_TOKEN_KEY]: 'r' });
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: be.fetchImpl, storage });
    api.setTokens({ accessToken: 'expired', refreshToken: 'r' });
    const onFail = vi.fn();
    api.onAuthFailure(onFail);
    const err = await api.get('leads').catch((e: unknown) => e);
    expect(err).toBeInstanceOf(ApiError);
    expect((err as ApiError).status).toBe(401);
    expect(onFail).toHaveBeenCalledTimes(1);
    expect(storage.data[REFRESH_TOKEN_KEY]).toBeUndefined();
    expect(api.getRefreshToken()).toBeNull();
  });

  it('does not refresh for anonymous requests and surfaces problem+json field errors', async () => {
    const fetchImpl = vi.fn(async () => json(400, { status: 400, title: 'Validation failed', code: 'validation', errors: { email: ['Required'] } }, 'application/problem+json'));
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: fetchImpl as unknown as typeof fetch, storage: memoryStorage() });
    const err = (await api.post('auth/login', {}, { anonymous: true }).catch((e: unknown) => e)) as ApiError;
    expect(err.status).toBe(400);
    expect(err.code).toBe('validation');
    expect(err.errors).toEqual({ email: ['Required'] });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });
});
