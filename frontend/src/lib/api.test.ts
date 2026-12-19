import { describe, expect, it, vi } from 'vitest';
import { ApiError, createApiClient, CSRF_HEADER, readCookie, REFRESH_TOKEN_KEY, type KeyValueStorage } from './api';

function memoryStorage(init: Record<string, string> = {}): KeyValueStorage & { data: Record<string, string> } {
  const data = { ...init };
  return { data, getItem: (k) => data[k] ?? null, setItem: (k, v) => { data[k] = v; }, removeItem: (k) => { delete data[k]; } };
}
const json = (status: number, body: unknown, type = 'application/json', extra: Record<string, string> = {}) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': type, ...extra } });

interface Call { url: string; method?: string; headers: Record<string, string>; body?: string; credentials?: RequestCredentials }

/** Fake backend: /auth/refresh issues "new-token" when the CSRF header matches; other endpoints need it, otherwise 401. */
function fakeBackend(opts: { refreshOk?: boolean; refreshDelay?: number; csrf?: string } = {}) {
  const calls: Call[] = [];
  const fetchImpl = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const headers = (init?.headers as Record<string, string> | undefined) ?? {};
    calls.push({ url, method: init?.method, headers, body: init?.body as string | undefined, credentials: init?.credentials });
    if (url.endsWith('/auth/refresh') || url.endsWith('/auth/logout')) {
      if (opts.refreshDelay) await new Promise((r) => setTimeout(r, opts.refreshDelay));
      if (url.endsWith('/auth/logout')) return new Response(null, { status: 204 });
      return opts.refreshOk === false
        ? json(401, { status: 401, title: 'Invalid refresh token', code: 'invalid_token' }, 'application/problem+json')
        : json(200, { accessToken: 'new-token', csrfToken: 'csrf-2' });
    }
    if (headers.Authorization !== 'Bearer new-token') return json(401, { status: 401, title: 'Unauthorized' }, 'application/problem+json');
    return json(200, { ok: true, url });
  });
  return { fetchImpl: fetchImpl as unknown as typeof fetch, calls };
}

describe('api client refresh (HttpOnly cookie + CSRF)', () => {
  it('refreshes on 401 with the CSRF header and cookies, then retries once with the new token', async () => {
    const be = fakeBackend();
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: be.fetchImpl, storage: memoryStorage(), getCookies: () => 'a=1; xflow_csrf=csrf-1' });
    api.setTokens({ accessToken: 'expired' });
    await expect(api.get<{ ok: boolean }>('leads')).resolves.toMatchObject({ ok: true });
    expect(be.calls.map((c) => c.url)).toEqual(['/api/v1/leads', '/api/v1/auth/refresh', '/api/v1/leads']);
    const refresh = be.calls[1];
    expect(refresh.headers[CSRF_HEADER]).toBe('csrf-1');
    expect(refresh.credentials).toBe('include');
    expect(JSON.parse(refresh.body ?? '')).toEqual({});
  });

  it('migrates a refresh token persisted by the previous release once, then forgets it', async () => {
    const be = fakeBackend();
    const storage = memoryStorage({ [REFRESH_TOKEN_KEY]: 'old-refresh' });
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: be.fetchImpl, storage, getCookies: () => '' });
    expect(api.canRefresh()).toBe(true);
    await expect(api.refresh()).resolves.toBe(true);
    expect(JSON.parse(be.calls[0].body ?? '')).toEqual({ refreshToken: 'old-refresh' });
    expect(storage.data[REFRESH_TOKEN_KEY]).toBeUndefined();
    // The CSRF token returned by the refresh is kept in memory for the next call.
    await api.refresh();
    expect(be.calls[1].headers[CSRF_HEADER]).toBe('csrf-2');
  });

  it('never stores a refresh token returned in the body', () => {
    const storage = memoryStorage();
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: fakeBackend().fetchImpl, storage, getCookies: () => '' });
    api.setTokens({ accessToken: 'a', refreshToken: 'body-refresh', csrfToken: 'c' });
    expect(storage.data).toEqual({});
    expect(api.canRefresh()).toBe(true);
  });

  it('uses a single refresh for concurrent 401s', async () => {
    const be = fakeBackend({ refreshDelay: 20 });
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: be.fetchImpl, storage: memoryStorage(), getCookies: () => 'xflow_csrf=c' });
    api.setTokens({ accessToken: 'expired' });
    const results = await Promise.all([api.get('a'), api.get('b'), api.get('c')]);
    expect(results).toHaveLength(3);
    expect(be.calls.filter((c) => c.url.endsWith('/auth/refresh'))).toHaveLength(1);
  });

  it('does not call refresh without a session cookie and notifies the auth failure', async () => {
    const be = fakeBackend();
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: be.fetchImpl, storage: memoryStorage(), getCookies: () => '' });
    api.setTokens({ accessToken: 'expired' });
    const onFail = vi.fn();
    api.onAuthFailure(onFail);
    const err = await api.get('leads').catch((e: unknown) => e);
    expect((err as ApiError).status).toBe(401);
    expect(be.calls.some((c) => c.url.endsWith('/auth/refresh'))).toBe(false);
    expect(onFail).toHaveBeenCalledTimes(1);
  });

  it('logs out (clears tokens, notifies) when the refresh fails', async () => {
    const be = fakeBackend({ refreshOk: false });
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: be.fetchImpl, storage: memoryStorage(), getCookies: () => 'xflow_csrf=c' });
    api.setTokens({ accessToken: 'expired' });
    const onFail = vi.fn();
    api.onAuthFailure(onFail);
    const err = await api.get('leads').catch((e: unknown) => e);
    expect(err).toBeInstanceOf(ApiError);
    expect((err as ApiError).status).toBe(401);
    expect(onFail).toHaveBeenCalledTimes(1);
    expect(api.hasAccessToken()).toBe(false);
  });

  it('logout posts to auth/logout with the CSRF header and forgets the access token', async () => {
    const be = fakeBackend();
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: be.fetchImpl, storage: memoryStorage(), getCookies: () => 'xflow_csrf=c' });
    api.setTokens({ accessToken: 'x' });
    await api.logout();
    expect(be.calls[0].url).toBe('/api/v1/auth/logout');
    expect(be.calls[0].headers[CSRF_HEADER]).toBe('c');
    expect(api.hasAccessToken()).toBe(false);
  });

  it('does not refresh for anonymous requests and surfaces problem+json field errors', async () => {
    const fetchImpl = vi.fn(async () => json(400, { status: 400, title: 'Validation failed', code: 'validation', errors: { email: ['Required'] } }, 'application/problem+json'));
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: fetchImpl as unknown as typeof fetch, storage: memoryStorage(), getCookies: () => '' });
    const err = (await api.post('auth/login', {}, { anonymous: true }).catch((e: unknown) => e)) as ApiError;
    expect(err.status).toBe(400);
    expect(err.code).toBe('validation');
    expect(err.errors).toEqual({ email: ['Required'] });
    expect(fetchImpl).toHaveBeenCalledTimes(1);
  });
});

describe('api client concurrency tokens', () => {
  it('sends the ETag of the last read of the same URL as If-Match on the write', async () => {
    const calls: Call[] = [];
    const fetchImpl = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      calls.push({ url: String(input), method: init?.method, headers: (init?.headers as Record<string, string>) ?? {} });
      return json(200, { ok: true }, 'application/json', { ETag: init?.method === 'GET' ? '"v1"' : '"v2"' });
    });
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: fetchImpl as unknown as typeof fetch, storage: memoryStorage(), getCookies: () => '' });
    await api.get('settings/workspace');
    await api.put('settings/workspace', { a: 1 });
    await api.put('settings/workspace', { a: 2 });
    await api.put('other', {}, { ifMatch: 'AAAA' });
    expect(calls[0].headers['If-Match']).toBeUndefined();
    expect(calls[1].headers['If-Match']).toBe('"v1"');
    expect(calls[2].headers['If-Match']).toBe('"v2"');
    expect(calls[3].headers['If-Match']).toBe('"AAAA"');
  });

  it('surfaces a 409 conflict as an ApiError', async () => {
    const fetchImpl = vi.fn(async () => json(409, { status: 409, title: 'Conflict', code: 'conflict' }, 'application/problem+json'));
    const api = createApiClient({ baseUrl: '/api/v1', fetchImpl: fetchImpl as unknown as typeof fetch, storage: memoryStorage(), getCookies: () => '' });
    const err = (await api.put('price-lists/1', { rowVersion: 'AAAA' }).catch((e: unknown) => e)) as ApiError;
    expect(err.status).toBe(409);
    expect(err.code).toBe('conflict');
  });

  it('reads a cookie value by name', () => {
    expect(readCookie('a=1; xflow_csrf=x%3Dy; b=2', 'xflow_csrf')).toBe('x=y');
    expect(readCookie('a=1', 'xflow_csrf')).toBeNull();
  });
});
