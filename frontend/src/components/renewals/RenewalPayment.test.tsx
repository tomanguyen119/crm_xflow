// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { RenewalCase } from '@/lib/renewals';

const get = vi.fn();
const put = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: vi.fn(), put: (...a: unknown[]) => put(...a), del: vi.fn() },
}));
let perms = new Set<string>();
vi.mock('@/lib/auth', () => ({ useAuth: () => ({ user: { id: 1 }, can: (p: string) => perms.has(p) }), useCan: () => (p: string) => perms.has(p) }));
const { RenewalExtensionSetting, RenewalPaymentCard } = await import('./RenewalPayment');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const kase = (o: Partial<RenewalCase> = {}): RenewalCase => ({
  id: 5, code: 'GH000005', serviceTermId: 11, termEndDate: '2027-01-15', currency: 'VND', contractId: 3, customerId: 2, caseType: 'OTHER', daysRemaining: 20,
  status: 'AWAITING_PAYMENT', createdAt: '2026-12-01T00:00:00Z', extendOn: 'PAYMENT', ...o,
});

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => { root.render(<QueryClientProvider client={qc}><ToastProvider>{el}</ToastProvider></QueryClientProvider>); });
};
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${document.body.innerHTML.slice(0, 1500)}`); await tick(); }
};
const t = (k: string) => i18n.t(k as never) as string;

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['settings.manage']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); put.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('RenewalPaymentCard', () => {
  it('shows the payment progress of the renewal contract', async () => {
    await render(<RenewalPaymentCard c={kase({ renewalContractId: 9, renewalContractTotal: 20_000_000, paidAmount: 10_000_000, installmentCount: 2, paidInstallmentCount: 1, paymentStatus: 'PARTIAL' })} />);
    const text = document.body.textContent!;
    expect(text).toContain(t('supportX.renewalPayment.status.PARTIAL'));
    expect(text).toContain('1/2');
    expect(text).toContain(t('supportX.renewalPayment.paymentHint'));
  });

  it('waits for the contract when accepted without one, and renders nothing for legacy cases', async () => {
    await render(<RenewalPaymentCard c={kase()} />);
    expect(document.body.textContent).toContain(t('supportX.renewalPayment.noContract'));
    await render(<RenewalPaymentCard c={kase({ extendOn: null, status: 'OPEN' })} />);
    expect(document.body.querySelector('[data-testid="renewal-payment"]')).toBeNull();
  });
});

describe('RenewalExtensionSetting', () => {
  it('saves only the extendOn mode', async () => {
    get.mockResolvedValue({ daysBefore: [30], daysAfter: [], windowDays: 30, lookbackDays: 0, extendOn: 'PAYMENT' });
    put.mockResolvedValue({ daysBefore: [30], daysAfter: [], windowDays: 30, lookbackDays: 0, extendOn: 'ACCEPTANCE' });
    await render(<RenewalExtensionSetting />);
    await waitFor(() => !!document.body.querySelector('input[value="ACCEPTANCE"]'));
    await act(async () => { (document.body.querySelector('input[value="ACCEPTANCE"]') as HTMLInputElement).click(); });
    const save = [...document.body.querySelectorAll('button')].find((b) => b.textContent?.trim() === t('supportX.renewalPayment.save'))!;
    await act(async () => { save.click(); });
    await waitFor(() => put.mock.calls.length > 0);
    expect(put).toHaveBeenCalledWith('renewals/settings', { extendOn: 'ACCEPTANCE' });
  });

  it('is read-only without settings.manage', async () => {
    perms = new Set();
    get.mockResolvedValue({ daysBefore: [30], daysAfter: [], windowDays: 30, lookbackDays: 0, extendOn: 'PAYMENT' });
    await render(<RenewalExtensionSetting />);
    await waitFor(() => !!document.body.querySelector('input[value="PAYMENT"]'));
    expect((document.body.querySelector('input[value="PAYMENT"]') as HTMLInputElement).disabled).toBe(true);
    expect(document.body.textContent).toContain(t('renewals.settings.readonly'));
  });
});
