// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { Contract, Quotation } from '@/types/models';

const get = vi.fn();
const post = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: vi.fn(), del: vi.fn(), download: vi.fn() },
}));
let perms = new Set<string>();
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'Kế toán A' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { QuotationTrackingCard } = await import('./QuotationShare');
const { ContractESignPanel, signersValid } = await import('./ContractESignPanel');
const { appendixFormValid } = await import('./ContractAppendicesPanel');
const { PortalPaymentProofDialog } = await import('./PortalPaymentProof');
const { default: BankTransactionsPage, mappingValid } = await import('@/pages/payments/BankTransactionsPage');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}><Routes><Route path="/" element={el} /></Routes></MemoryRouter>
      </ToastProvider></QueryClientProvider>,
    );
  });
};
const body = () => document.body;
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 2000)}`); await tick(); }
};
const button = (text: string) => [...body().querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set();
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('validation helpers', () => {
  it('requires a customer and a company signer with valid emails', () => {
    expect(signersValid([{ fullName: 'A', email: 'a@b.vn', role: 'CUSTOMER' }, { fullName: 'B', email: 'b@c.vn', role: 'COMPANY' }])).toBe(true);
    expect(signersValid([{ fullName: 'A', email: 'a@b.vn', role: 'CUSTOMER' }])).toBe(false);
    expect(signersValid([{ fullName: 'A', email: 'not-an-email', role: 'CUSTOMER' }, { fullName: 'B', email: 'b@c.vn', role: 'COMPANY' }])).toBe(false);
  });
  it('checks appendix fields and items', () => {
    const base = { appendixNumber: 'PL-01', title: 'Bổ sung', effectiveDate: '2026-12-20', reason: 'Khách yêu cầu', items: [{ itemDescription: 'Kho', oldValue: '', newValue: 'Có', amountDelta: '1000' }] };
    expect(appendixFormValid(base)).toBe(true);
    expect(appendixFormValid({ ...base, reason: ' ' })).toBe(false);
    expect(appendixFormValid({ ...base, items: [{ ...base.items[0], amountDelta: 'abc' }] })).toBe(false);
    expect(appendixFormValid({ ...base, items: [] })).toBe(false);
  });
  it('needs a date and an amount or credit column', () => {
    expect(mappingValid({ transactionAt: 0, credit: 1 })).toBe(true);
    expect(mappingValid({ transactionAt: 0, amount: 2 })).toBe(true);
    expect(mappingValid({ amount: 2 })).toBe(false);
    expect(mappingValid({ transactionAt: 0, debit: 1 })).toBe(false);
  });
});

describe('QuotationTrackingCard', () => {
  it('shows views, last view and links', async () => {
    get.mockResolvedValue({
      viewCount: 3, pdfDownloadCount: 1, firstViewedAt: '2026-12-15T02:00:00Z', lastViewedAt: '2026-12-16T03:00:00Z',
      links: [{ id: 5, recipientEmail: 'an@kh.vn', language: 'vi', expiresAt: '2027-01-15T00:00:00Z', createdAt: '2026-12-15T00:00:00Z', viewCount: 3, isActive: true }],
      emails: [{ id: 1, recipient: 'an@kh.vn', templateCode: 'QUOTATION_SEND', language: 'vi', status: 'SENT', attachedPdf: true, sentAt: '2026-12-15T00:00:00Z' }],
      recentViews: [],
    });
    perms = new Set(['quotations.send']);
    await render(<QuotationTrackingCard quotation={{ id: 9, status: 'SENT', customerId: 1 } as Quotation} />);
    await waitFor(() => body().textContent!.includes('Đã xem 3 lần'));
    expect(get).toHaveBeenCalledWith('quotations/9/tracking', undefined, expect.anything());
    expect(body().textContent).toContain('an@kh.vn');
    expect(button('Thu hồi')).toBeTruthy();
    expect(button('Tạo liên kết xem')).toBeTruthy();
  });
});

describe('ContractESignPanel', () => {
  it('explains the missing provider configuration and offers no send action', async () => {
    perms = new Set(['contracts.view', 'contracts.sign']);
    get.mockImplementation(async (p: string) => (p === 'contracts/esign/status'
      ? { configured: false, provider: null, callbackConfigured: false, callbackPath: '/api/integration/v1/esign/callback', requiredSettings: ['ESign:Provider', 'ESign:ApiBaseUrl'] }
      : []));
    await render(<ContractESignPanel contract={{ id: 3, status: 'PENDING_SIGNATURE' } as Contract} />);
    await waitFor(() => !!body().querySelector('[data-testid="esign-not-configured"]'));
    expect(body().textContent).toContain('ESign:ApiBaseUrl');
    expect(button('Gửi ký điện tử')).toBeUndefined();
  });

  it('lists requests and refreshes an open one', async () => {
    perms = new Set(['contracts.view', 'contracts.sign']);
    get.mockImplementation(async (p: string) => (p === 'contracts/esign/status'
      ? { configured: true, provider: 'VNPT', callbackConfigured: true, callbackPath: '/x', requiredSettings: [] }
      : [{ id: 11, contractId: 3, provider: 'VNPT', documentId: 'DOC-1', fileName: 'hd.pdf', signers: [{ fullName: 'An', email: 'an@kh.vn', role: 'CUSTOMER' }], status: 'SENT', requestedAt: '2026-12-15T00:00:00Z' }]));
    post.mockResolvedValue({});
    await render(<ContractESignPanel contract={{ id: 3, status: 'PENDING_SIGNATURE' } as Contract} />);
    await waitFor(() => !!button('Cập nhật trạng thái'));
    expect(button('Gửi ký điện tử')).toBeUndefined(); // a request is already open
    await click(button('Cập nhật trạng thái'));
    expect(post).toHaveBeenCalledWith('contracts/3/esign/11/refresh');
  });
});

describe('PortalPaymentProofDialog', () => {
  it('requires a file and posts multipart data', async () => {
    post.mockResolvedValue({ id: 1 });
    const onClose = vi.fn();
    await render(<PortalPaymentProofDialog receivable={{ paymentScheduleId: 44, contractCode: 'HD-1', installmentName: 'Đợt 1', remainingAmount: 5_000_000 }} onClose={onClose} />);
    await click(button('Gửi chứng từ'));
    expect(post).not.toHaveBeenCalled();
    expect(body().textContent).toContain('Chọn từ 1 đến 5 tệp');
    const input = body().querySelector('[data-testid="proof-files"]') as HTMLInputElement;
    const file = new File(['%PDF'], 'unc.pdf', { type: 'application/pdf' });
    await act(async () => { Object.defineProperty(input, 'files', { value: [file], configurable: true }); input.dispatchEvent(new Event('change', { bubbles: true })); });
    await click(button('Gửi chứng từ'));
    await waitFor(() => post.mock.calls.length > 0);
    const [path, fd] = post.mock.calls[0] as [string, FormData];
    expect(path).toBe('portal/payment-proofs');
    expect(fd.get('paymentScheduleId')).toBe('44');
    expect(fd.get('amount')).toBe('5000000');
    expect((fd.getAll('files')[0] as File).name).toBe('unc.pdf');
    await waitFor(() => onClose.mock.calls.length > 0);
  });
});

describe('BankTransactionsPage', () => {
  it('matches an unmatched transfer to a suggested installment', async () => {
    perms = new Set(['payments.view', 'payments.record']);
    get.mockImplementation(async (p: string) => {
      if (p === 'payments/bank-transactions') return { items: [{ id: 21, externalTransactionId: 'IMP-1', amount: 30_000_000, currency: 'VND', transactionAt: '2026-12-15T03:00:00Z', description: 'TT HD000001', status: 'UNMATCHED', receivedAt: '2026-12-15T03:00:00Z', source: 'IMPORT' }], total: 1, page: 1, pageSize: 20 };
      if (p === 'payments/bank-transactions/21/suggestions') return [{ contractId: 3, contractCode: 'HD000001', customerId: 1, customerName: 'Thép Việt Đức', paymentScheduleId: 77, installmentNo: 1, installmentName: 'Đợt 1', amount: 30_000_000, remaining: 30_000_000, score: 90, reasons: ['CONTRACT_CODE_IN_TEXT', 'AMOUNT_EQUALS_REMAINING'] }];
      if (p === 'contracts/3') return { id: 3, code: 'HD000001', title: 'HĐ', currency: 'VND', paymentSchedules: [{ id: 77, installmentNo: 1, name: 'Đợt 1', amount: 30_000_000, paidAmount: 0, status: 'PENDING', isDeploymentTrigger: true }] };
      return { items: [], total: 0, page: 1, pageSize: 20 };
    });
    post.mockResolvedValue({ id: 99, status: 'PENDING_CONFIRMATION' });
    await render(<BankTransactionsPage />);
    await waitFor(() => !!button('Khớp'));
    expect(body().textContent).toContain('Sao kê');
    await click(button('Khớp'));
    await waitFor(() => !!body().querySelector('[data-testid="suggestions"]'));
    expect(body().textContent).toContain('Có mã hợp đồng');
    await click(body().querySelector('input[type="radio"]'));
    const confirm = [...body().querySelectorAll('[role="dialog"] button')].filter((b) => b.textContent?.trim() === 'Khớp').pop();
    await click(confirm);
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('payments/bank-transactions/21/match', { contractId: 3, paymentScheduleId: 77, note: null });
  });
});
