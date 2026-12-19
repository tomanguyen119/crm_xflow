/**
 * HTTP client for the xFlow CRM API.
 * - Access token kept in memory only. The refresh token lives in an HttpOnly, Secure, SameSite=Strict cookie scoped to
 *   /api/v1/auth (never readable by scripts); refresh / logout send the double-submit CSRF token (cookie xflow_csrf → X-CSRF-Token).
 *   A refresh token left in localStorage by the previous release is used once, then removed.
 * - Optimistic concurrency of settings screens: an ETag returned by a GET is sent back as If-Match on the next write to the same URL.
 * - On 401 the client refreshes once (single-flight: concurrent 401s share one refresh call) and retries.
 * - If the refresh fails the auth-failure handler is invoked (logout) and the original error is thrown.
 * - Errors are RFC 7807 problem+json and are surfaced as ApiError (with field errors).
 */

export interface ProblemDetails {
  status?: number;
  title?: string;
  code?: string;
  detail?: string;
  errors?: Record<string, string[]>;
  traceId?: string;
}

export class ApiError extends Error {
  readonly status: number;
  readonly code?: string;
  readonly errors?: Record<string, string[]>;
  readonly problem?: ProblemDetails;
  constructor(status: number, problem?: ProblemDetails) {
    super(problem?.title || problem?.detail || `HTTP ${status}`);
    this.name = 'ApiError';
    this.status = status;
    this.code = problem?.code;
    this.errors = problem?.errors;
    this.problem = problem;
  }
}

export interface TokenPair {
  accessToken: string;
  /** Deprecated: still returned by the API for one release; never stored by this client. */
  refreshToken?: string | null;
  /** Double-submit CSRF token (also set as the readable xflow_csrf cookie). */
  csrfToken?: string | null;
  expiresAt?: string;
}

export type QueryValue = string | number | boolean | null | undefined;
export type QueryParams = Record<string, QueryValue>;

export interface RequestOptions {
  query?: QueryParams;
  body?: unknown;
  /** Do not attach the bearer token and do not try to refresh on 401. */
  anonymous?: boolean;
  signal?: AbortSignal;
  /** Return the raw Response (used for downloads). */
  raw?: boolean;
  /** Accept header (default application/json). */
  accept?: string;
  /** Explicit If-Match (concurrency token); otherwise the ETag last seen for the same URL is sent on writes. */
  ifMatch?: string | null;
}

export interface KeyValueStorage {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
  removeItem(key: string): void;
}

export interface ApiClientOptions {
  baseUrl: string;
  fetchImpl?: typeof fetch;
  /** Only used to migrate (once) a refresh token persisted by the previous release. */
  storage?: KeyValueStorage;
  getLanguage?: () => string;
  /** document.cookie reader (tests inject one). */
  getCookies?: () => string;
}

/** localStorage key of the previous release's refresh token (read once for migration, then removed). */
export const REFRESH_TOKEN_KEY = 'xflow.refreshToken';
export const CSRF_COOKIE = 'xflow_csrf';
export const CSRF_HEADER = 'X-CSRF-Token';

export function readCookie(cookies: string, name: string): string | null {
  for (const part of cookies.split(';')) {
    const [k, ...v] = part.trim().split('=');
    if (k === name) return decodeURIComponent(v.join('='));
  }
  return null;
}

export function buildQuery(query?: QueryParams): string {
  if (!query) return '';
  const sp = new URLSearchParams();
  for (const [k, v] of Object.entries(query)) {
    if (v === undefined || v === null || v === '') continue;
    sp.append(k, String(v));
  }
  const s = sp.toString();
  return s ? `?${s}` : '';
}

export function createApiClient(options: ApiClientOptions) {
  const fetchImpl = options.fetchImpl ?? ((input: RequestInfo | URL, init?: RequestInit) => fetch(input, init));
  const storage: KeyValueStorage | undefined = options.storage ?? (typeof localStorage !== 'undefined' ? localStorage : undefined);
  const base = options.baseUrl.replace(/\/+$/, '');

  const getCookies = options.getCookies ?? (() => (typeof document !== 'undefined' ? document.cookie : ''));
  let accessToken: string | null = null;
  let csrfToken: string | null = null;
  let refreshInFlight: Promise<boolean> | null = null;
  const etags = new Map<string, string>();
  const authFailureListeners = new Set<() => void>();

  const url = (path: string, query?: QueryParams) =>
    (/^https?:\/\//.test(path) ? path : `${base}/${path.replace(/^\/+/, '')}`) + buildQuery(query);

  function setTokens(t: TokenPair) {
    accessToken = t.accessToken;
    if (t.csrfToken) csrfToken = t.csrfToken;
    storage?.removeItem(REFRESH_TOKEN_KEY); // the refresh token is an HttpOnly cookie now
  }
  function clearTokens() {
    accessToken = null;
    csrfToken = null;
    etags.clear();
    storage?.removeItem(REFRESH_TOKEN_KEY);
  }
  const legacyRefreshToken = () => storage?.getItem(REFRESH_TOKEN_KEY) ?? null;
  const currentCsrf = () => readCookie(getCookies(), CSRF_COOKIE) ?? csrfToken;
  /** True when a refresh cookie probably exists (its CSRF companion cookie is readable) or a legacy token must be migrated. */
  const canRefresh = () => !!currentCsrf() || !!legacyRefreshToken();

  /** POST to a cookie-authenticated auth endpoint (refresh / logout) with the CSRF header. */
  function authCall(path: string) {
    const legacy = legacyRefreshToken();
    const headers: Record<string, string> = { 'Content-Type': 'application/json', Accept: 'application/json' };
    const csrf = currentCsrf();
    if (csrf) headers[CSRF_HEADER] = csrf;
    return fetchImpl(url(path), {
      method: 'POST',
      headers,
      credentials: 'include',
      body: JSON.stringify(legacy ? { refreshToken: legacy } : {}),
    });
  }

  async function doRefresh(): Promise<boolean> {
    if (!canRefresh()) return false;
    try {
      const res = await authCall('auth/refresh');
      if (!res.ok) return false;
      const data = (await res.json()) as TokenPair;
      if (!data?.accessToken) return false;
      setTokens(data);
      return true;
    } catch {
      return false;
    }
  }

  /** Revokes the session server-side (refresh cookie + CSRF) and forgets the tokens. Network errors are ignored. */
  async function logout() {
    try {
      if (canRefresh()) await authCall('auth/logout');
    } catch {
      /* ignore network errors on logout */
    }
    clearTokens();
  }

  /** Single-flight refresh: all callers waiting for a refresh share the same promise. */
  function refresh(): Promise<boolean> {
    if (!refreshInFlight) {
      refreshInFlight = doRefresh().finally(() => {
        refreshInFlight = null;
      });
    }
    return refreshInFlight;
  }

  function notifyAuthFailure() {
    clearTokens();
    authFailureListeners.forEach((l) => l());
  }

  async function parseError(res: Response): Promise<ApiError> {
    let problem: ProblemDetails | undefined;
    try {
      const text = await res.text();
      problem = text ? (JSON.parse(text) as ProblemDetails) : undefined;
    } catch {
      problem = undefined;
    }
    return new ApiError(res.status, problem);
  }

  async function send(method: string, path: string, opts: RequestOptions, isRetry: boolean): Promise<Response> {
    const headers: Record<string, string> = { Accept: opts.accept ?? 'application/json' };
    const lang = options.getLanguage?.();
    if (lang) headers['Accept-Language'] = lang;
    let body: BodyInit | undefined;
    if (opts.body instanceof FormData) body = opts.body;
    else if (opts.body !== undefined) {
      headers['Content-Type'] = 'application/json';
      body = JSON.stringify(opts.body);
    }
    if (!opts.anonymous && accessToken) headers.Authorization = `Bearer ${accessToken}`;
    const etagKey = url(path);
    const ifMatch = opts.ifMatch ?? (method !== 'GET' ? etags.get(etagKey) : undefined);
    if (ifMatch) headers['If-Match'] = ifMatch.startsWith('"') ? ifMatch : `"${ifMatch}"`;
    const credentials: RequestCredentials | undefined = path.replace(/^\/+/, '').startsWith('auth/') ? 'include' : undefined;
    const res = await fetchImpl(url(path, opts.query), { method, headers, body, signal: opts.signal, ...(credentials ? { credentials } : {}) });
    if (res.ok) {
      const etag = res.headers?.get?.('ETag');
      if (etag) etags.set(etagKey, etag);
      else etags.delete(etagKey);
    }
    if (res.status === 401 && !opts.anonymous && !isRetry) {
      const ok = await refresh();
      if (ok) return send(method, path, opts, true);
      notifyAuthFailure();
    }
    return res;
  }

  async function request<T>(method: string, path: string, opts: RequestOptions = {}): Promise<T> {
    const res = await send(method, path, opts, false);
    if (!res.ok) throw await parseError(res);
    if (opts.raw) return res as unknown as T;
    if (res.status === 204) return undefined as T;
    const text = await res.text();
    if (!text) return undefined as T;
    const ct = res.headers.get('content-type') ?? '';
    return (ct.includes('json') ? JSON.parse(text) : text) as T;
  }

  /**
   * POSTs and returns the open response of a streaming endpoint (text/event-stream), with the same auth header, 401 refresh+retry
   * and problem+json errors as every other request. Errors raised before the stream starts are thrown as ApiError.
   */
  async function stream(path: string, body: unknown, signal?: AbortSignal): Promise<Response> {
    const res = await send('POST', path, { body, signal, accept: 'text/event-stream' }, false);
    if (!res.ok) throw await parseError(res);
    return res;
  }

  async function download(path: string, fallbackName: string, query?: QueryParams) {
    const res = await request<Response>('GET', path, { raw: true, query });
    const blob = await res.blob();
    const cd = res.headers.get('content-disposition') ?? '';
    const m = /filename\*=UTF-8''([^;]+)|filename="?([^";]+)"?/i.exec(cd);
    const name = m ? decodeURIComponent(m[1] ?? m[2]) : fallbackName;
    const href = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = href;
    a.download = name;
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(href), 1000);
  }

  return {
    get: <T>(path: string, query?: QueryParams, signal?: AbortSignal) => request<T>('GET', path, { query, signal }),
    post: <T>(path: string, body?: unknown, opts?: RequestOptions) => request<T>('POST', path, { ...opts, body }),
    put: <T>(path: string, body?: unknown, opts?: RequestOptions) => request<T>('PUT', path, { ...opts, body }),
    del: <T>(path: string, opts?: RequestOptions) => request<T>('DELETE', path, opts),
    request,
    stream,
    download,
    refresh,
    logout,
    setTokens,
    clearTokens,
    canRefresh,
    hasAccessToken: () => accessToken !== null,
    onAuthFailure(listener: () => void) {
      authFailureListeners.add(listener);
      return () => {
        authFailureListeners.delete(listener);
      };
    },
  };
}

export type ApiClient = ReturnType<typeof createApiClient>;

export const API_BASE_URL: string = import.meta.env.VITE_API_BASE_URL || '/api/v1';

export const api = createApiClient({
  baseUrl: API_BASE_URL,
  getLanguage: () => (typeof localStorage !== 'undefined' ? localStorage.getItem('xflow.lang') ?? 'vi' : 'vi'),
});

export interface Paged<T> {
  items: T[];
  total: number;
  page: number;
  pageSize: number;
}
