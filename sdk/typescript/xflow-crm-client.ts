/**
 * xFlow AI CRM – website integration client (server-side only: Node.js 18+ / Next.js route handlers & server actions).
 *
 * NEVER import this file into browser code: the API key and HMAC secret must stay on the server
 * (e.g. process.env.XFLOW_CRM_API_KEY / XFLOW_CRM_HMAC_SECRET). See docs/INTEGRATION_GUIDE.md.
 *
 * Signing (identical to the CRM's RequestSigning):
 *   stringToSign = `${timestamp}\n${METHOD}\n${path}\n${hex(sha256(rawBody))}`
 *   X-Signature  = hex(HMAC-SHA256(secret, stringToSign))   (lower-case)
 *
 * Only erasable TypeScript syntax is used, so the file also runs with `node --experimental-strip-types`.
 */
import { createHash, createHmac, randomUUID, timingSafeEqual } from 'node:crypto';

export type RequestKind =
  | 'leads'
  | 'demo-requests'
  | 'contact-requests'
  | 'pricing-requests'
  | 'trial-requests'
  | 'support-requests';

export type ProductLine = 'XFLOW' | 'HRONLINE' | 'CONBASE' | 'LANDCORE' | 'CUSTOM' | 'SERVICE';
export type CompanySize = '1-10' | '11-50' | '51-200' | '201-500' | '501-1000' | '1000+';

export interface LeadPayload {
  fullName?: string;
  phone?: string;            // phone OR email is required
  email?: string;
  jobTitle?: string;
  companyName?: string;
  taxCode?: string;          // 10 digits or 10-3 digits
  industry?: string;
  companySize?: CompanySize;
  employeeCount?: number;
  address?: string;
  province?: string;
  website?: string;
  productCode?: string;
  productLine?: ProductLine; // defaults to the website's product line
  needs?: string;
  message?: string;
  budget?: number;
  landingPage?: string;
  referrer?: string;
  utm?: { source?: string; medium?: string; campaign?: string; content?: string; term?: string };
  marketingConsent?: boolean; // explicit opt-in only (unchecked checkbox by default)
  consentText?: string;       // required when marketingConsent = true: the exact text shown to the visitor
  registeredAt?: string;      // ISO-8601
  externalRef?: string;       // your own id for this registration / account (used for callbacks)
  tags?: string[];            // ≤ 10 lead tags, e.g. the form type ("web-bao-gia")
}

export interface SubmitResult {
  requestId: number;
  leadCode: string;
  status: 'accepted';
  duplicate: boolean;
  idempotentReplay: boolean;
}

export interface WebsiteEvent {
  eventId: string;            // unique per event on your side (UUID recommended)
  eventType: 'trial.activated' | 'account.created' | 'customer.updated' | string;
  occurredAt?: string;        // ISO-8601
  data?: Record<string, unknown> & { externalRef?: string; email?: string; phone?: string };
}

export interface EventResult {
  requestId: number;
  eventId: string;
  status: 'processed' | 'ignored' | 'received' | 'failed';
  duplicate: boolean;
  idempotentReplay: boolean;
}

export interface XFlowCrmClientOptions {
  baseUrl: string;            // e.g. https://crm.xflow.vn
  apiKey: string;             // xfk_xxxxxxxx_...
  hmacSecret: string;         // xfs_...
  timeoutMs?: number;         // default 10000
  maxRetries?: number;        // default 3 (429 / 5xx / network errors, same Idempotency-Key)
}

export class XFlowCrmError extends Error {
  readonly status: number;
  readonly code?: string;
  readonly errors?: Record<string, string[]>;
  constructor(status: number, problem: { title?: string; code?: string; errors?: Record<string, string[]> } | undefined) {
    super(problem?.title ?? `xFlow CRM request failed with HTTP ${status}`);
    this.status = status;
    this.code = problem?.code;
    this.errors = problem?.errors;
  }
}

export function sha256Hex(data: string | Uint8Array): string {
  return createHash('sha256').update(typeof data === 'string' ? Buffer.from(data, 'utf8') : data).digest('hex');
}

export function stringToSign(timestamp: string, method: string, path: string, body: string | Uint8Array): string {
  return `${timestamp}\n${method.toUpperCase()}\n${path}\n${sha256Hex(body)}`;
}

export function signRequest(secret: string, timestamp: string, method: string, path: string, body: string | Uint8Array): string {
  return createHmac('sha256', Buffer.from(secret, 'utf8')).update(stringToSign(timestamp, method, path, body), 'utf8').digest('hex');
}

/**
 * Verifies a CRM → website callback. Pass the RAW request body (bytes or the exact string received),
 * the path of YOUR callback URL (e.g. "/api/crm-callback") and the X-Timestamp / X-Signature headers.
 */
export function verifyCallback(
  callbackSecret: string,
  path: string,
  rawBody: string | Uint8Array,
  timestamp: string | null,
  signature: string | null,
  nowSeconds: number = Math.floor(Date.now() / 1000),
  allowedSkewSeconds = 300,
): boolean {
  if (!timestamp || !signature || !/^\d+$/.test(timestamp)) return false;
  if (Math.abs(nowSeconds - Number(timestamp)) > allowedSkewSeconds) return false;
  const expected = Buffer.from(signRequest(callbackSecret, timestamp, 'POST', path, rawBody), 'utf8');
  const actual = Buffer.from(signature.trim().toLowerCase(), 'utf8');
  return expected.length === actual.length && timingSafeEqual(expected, actual);
}

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

export class XFlowCrmClient {
  private readonly opts: Required<XFlowCrmClientOptions>;

  constructor(options: XFlowCrmClientOptions) {
    if (typeof (globalThis as { window?: unknown }).window !== 'undefined') throw new Error('XFlowCrmClient must only be used on the server.');
    this.opts = { timeoutMs: 10_000, maxRetries: 3, ...options, baseUrl: options.baseUrl.replace(/\/+$/, '') };
  }

  /** Submits a lead-type request. Reuse the SAME idempotencyKey when you retry the same form submission. */
  submit(kind: RequestKind, payload: LeadPayload, idempotencyKey: string = randomUUID()): Promise<SubmitResult> {
    return this.request<SubmitResult>('POST', `/api/integration/v1/${kind}`, payload, idempotencyKey);
  }

  /** Sends a website event (idempotent on eventId). */
  sendEvent(event: WebsiteEvent, idempotencyKey?: string): Promise<EventResult> {
    return this.request<EventResult>('POST', '/api/integration/v1/webhook/events', event, idempotencyKey ?? event.eventId);
  }

  /** Verifies credentials, signature and clock. */
  ping(): Promise<{ status: string; application: string; serverTime: string }> {
    return this.request('GET', '/api/integration/v1/ping');
  }

  private async request<T>(method: 'GET' | 'POST', path: string, body?: unknown, idempotencyKey?: string): Promise<T> {
    const url = new URL(this.opts.baseUrl + path);
    const raw = body === undefined ? '' : JSON.stringify(body);
    let lastError: unknown;
    for (let attempt = 0; attempt <= this.opts.maxRetries; attempt++) {
      const timestamp = Math.floor(Date.now() / 1000).toString(); // re-sign on every attempt
      const headers: Record<string, string> = {
        'X-Api-Key': this.opts.apiKey,
        'X-Timestamp': timestamp,
        'X-Signature': signRequest(this.opts.hmacSecret, timestamp, method, url.pathname, raw),
        Accept: 'application/json',
      };
      if (body !== undefined) headers['Content-Type'] = 'application/json; charset=utf-8';
      if (idempotencyKey) headers['Idempotency-Key'] = idempotencyKey;
      try {
        const res = await fetch(url, {
          method, headers, body: body === undefined ? undefined : raw, signal: AbortSignal.timeout(this.opts.timeoutMs),
        });
        if (res.ok) return (await res.json()) as T;
        const problem = await res.json().catch(() => undefined);
        const retryable = res.status === 429 || res.status >= 500;
        if (!retryable || attempt === this.opts.maxRetries) throw new XFlowCrmError(res.status, problem);
        const retryAfter = Number(res.headers.get('Retry-After'));
        await sleep(Number.isFinite(retryAfter) && retryAfter > 0 ? retryAfter * 1000 : 1000 * 2 ** attempt);
      } catch (err) {
        if (err instanceof XFlowCrmError) throw err;
        lastError = err; // network error / timeout → retry with the same Idempotency-Key
        if (attempt === this.opts.maxRetries) break;
        await sleep(1000 * 2 ** attempt);
      }
    }
    throw lastError instanceof Error ? lastError : new Error('xFlow CRM request failed');
  }
}
