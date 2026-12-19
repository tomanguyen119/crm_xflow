// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { OAuthInfo, OAuthToken } from './OAuthPanel';

const get = vi.fn();
const post = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: vi.fn(), del: vi.fn() },
}));
const { OAuthPanel, tokenStatus } = await import('./OAuthPanel');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const future = new Date(Date.now() + 10 * 60_000).toISOString();
const token = (o: Partial<OAuthToken> = {}): OAuthToken => ({
  tokenId: 'b9d1c7e4-0000-4000-8000-000000000001', keyPrefix: 'xfk_live1', scopesCsv: 'lead.write,trial.write', issuedAt: '2026-12-18T01:00:00Z', expiresAt: future,
  clientIp: '203.0.113.7', lastUsedAt: null, revokedAt: null, revokedReason: null, ...o,
});
const info = (o: Partial<OAuthInfo> = {}): OAuthInfo => ({
  tokenPath: '/api/integration/v1/oauth/token', grantType: 'client_credentials', tokenMinutes: 15, signatureRequired: true, scopes: ['lead.write', 'trial.write'],
  clients: [{ keyId: 1, clientId: 'xfk_live1', status: 'ACTIVE' }, { keyId: 2, clientId: 'xfk_old', status: 'REVOKED' }],
  activeTokens: 1, recentTokens: [token(), token({ tokenId: 'b9d1c7e4-0000-4000-8000-000000000002', revokedAt: '2026-12-18T02:00:00Z', revokedReason: 'KEY_REVOKED' })], ...o,
});

let root: Root;
let host: HTMLDivElement;
const body = () => document.body;
const render = async (el: JSX.Element) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => { root.render(<QueryClientProvider client={qc}><ToastProvider>{el}</ToastProvider></QueryClientProvider>); });
};
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 1500)}`); await tick(); }
};
const button = (text: string) => [...body().querySelectorAll('button')].filter((b) => b.textContent?.trim() === text).pop() as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('tokenStatus', () => {
  it('derives active / expired / revoked', () => {
    const now = Date.parse('2026-12-18T01:05:00Z');
    expect(tokenStatus(token({ expiresAt: '2026-12-18T01:15:00Z' }), now)).toBe('ACTIVE');
    expect(tokenStatus(token({ expiresAt: '2026-12-18T01:00:00Z' }), now)).toBe('EXPIRED');
    expect(tokenStatus(token({ revokedAt: '2026-12-18T01:01:00Z' }), now)).toBe('REVOKED');
  });
});

describe('OAuthPanel', () => {
  it('shows the token endpoint, clients and issued tokens, and revokes all tokens', async () => {
    get.mockResolvedValue(info());
    post.mockResolvedValue({ revoked: 1 });
    await render(<OAuthPanel applicationId={5} />);
    await waitFor(() => body().textContent!.includes('/api/integration/v1/oauth/token'));
    expect(get.mock.calls[0][0]).toBe('integration/applications/5/oauth');
    const text = body().textContent!;
    expect(text).toContain('client_credentials');
    expect(text).toContain('15 phút');
    expect(text).toContain('xfk_live1');
    expect(text).toContain('xfk_old');
    expect(text).toContain('Hiệu lực');
    expect(text).toContain('Đã thu hồi');
    expect(text).toContain('203.0.113.7');
    expect(text).toContain('Bắt buộc');
    await click(button('Thu hồi mọi token'));
    await click(button('Xác nhận'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0]).toEqual(['integration/applications/5/oauth/revoke-tokens', { reason: null }]);
    await waitFor(() => body().textContent!.includes('Đã thu hồi 1 token'));
  });

  it('disables revoke when no token is active and shows the empty state in English', async () => {
    await i18n.changeLanguage('en');
    get.mockResolvedValue(info({ activeTokens: 0, recentTokens: [], signatureRequired: false }));
    await render(<OAuthPanel applicationId={6} />);
    await waitFor(() => body().textContent!.includes('No tokens issued yet.'));
    expect(button('Revoke all tokens')?.disabled).toBe(true);
    expect(body().textContent).toContain('Not required');
  });
});
