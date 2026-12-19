// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ApiError } from '@/lib/api';
import { ToastProvider } from '@/lib/toast';
import contract from './campaign-request.contract.json';
import type { CampaignDto } from './campaignForm';
import type { CampaignDetail } from './CampaignDetailPage';
import type { DiscoveryResult } from './ResultDetail';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: vi.fn() },
}));
let perms = new Set<string>(['discovery.view', 'discovery.manage', 'leads.view']);
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'Quản lý A' }, can: (p: unknown) => typeof p === 'string' && perms.has(p) }),
  useCan: () => (p: unknown) => typeof p === 'string' && perms.has(p),
}));
const { CampaignDialog } = await import('./CampaignDialog');
const { CampaignDetailPage } = await import('./CampaignDetailPage');
const { ResultDetail } = await import('./ResultDetail');
const { CampaignsPage } = await import('./DiscoveryPages');
const { default: LeadsPage } = await import('@/pages/leads/LeadsPage');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

const sources = [
  { code: 'GOOGLE_PLACES', name: 'Google Places API (New)', role: 'SEARCH', isActive: true, isConfigured: true },
  { code: 'WEBSITE_ANALYZER', name: 'Website', role: 'ENRICHMENT', isActive: true, isConfigured: true },
];
const campaign = (o: Partial<CampaignDto> = {}): CampaignDto => ({
  ...(contract.body as unknown as CampaignDto), id: 5, code: 'DC-000005', nextRunAt: '2026-12-19T01:00:00Z', status: 'RUNNING', statusReason: null,
  totalFound: 120, totalDuplicates: 14, totalImported: 33, totalRequests: 8, costSpent: 260, lastRunAt: '2026-12-18T01:00:00Z', createdAt: '2026-12-01T01:00:00Z',
  rowVersion: 'AAAAAAAAB9E=', ...o,
});
const detail = (): CampaignDetail => ({
  campaign: campaign(),
  stats: {
    found: 120, valid: 100, duplicates: 14, verified: 61, pendingReview: 40, approved: 45, rejected: 21, imported: 33, potential: 52, averageFitScore: 47.5,
    requests: 8, cost: 260, costPerValidCompany: 2.6, leadsCreated: 33, opportunitiesCreated: 6, opportunitiesWon: 2, wonValue: 150_000_000, leadToOpportunityRate: 18.18,
    bySource: [{ key: 'GOOGLE_PLACES', found: 120, valid: 100, potential: 52, imported: 33 }],
    byIndustry: [{ key: 'Xây dựng', found: 90, valid: 80, potential: 50, imported: 30 }, { key: null, found: 30, valid: 20, potential: 2, imported: 3 }],
    byProvince: [{ key: 'Hà Nội', found: 70, valid: 60, potential: 30, imported: 20 }],
  },
  recentRuns: [{ id: 3, campaignId: 5, triggerType: 'SCHEDULE', status: 'COMPLETED', stopReason: 'DAILY_LIMIT', requestCount: 4, cost: 130, foundCount: 60, newCount: 50, duplicateCount: 7, skippedCount: 3, importedCount: 12, message: null, startedAt: '2026-12-18T01:00:00Z', finishedAt: '2026-12-18T01:02:00Z' }],
});

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element, url = '/', path = '/') => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(
      <QueryClientProvider client={qc}><ToastProvider>
        <MemoryRouter initialEntries={[url]} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
          <Routes><Route path={path} element={el} /><Route path="*" element={<div data-testid="navigated" />} /></Routes>
        </MemoryRouter>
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
const field = <T extends Element = HTMLInputElement>(name: string) => body().querySelector(`[name="${name}"]`) as T;
const type = async (name: string, value: string) => {
  const el = field<HTMLInputElement | HTMLTextAreaElement>(name);
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  await act(async () => { Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const choose = async (name: string, value: string) => {
  const el = field<HTMLSelectElement>(name);
  await act(async () => { el.value = value; el.dispatchEvent(new Event('change', { bubbles: true })); });
};
const routeGet = (routes: Record<string, unknown>) => get.mockImplementation((path: string) => Promise.resolve(path in routes ? routes[path] : { items: [], total: 0, page: 1, pageSize: 20 }));

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['discovery.view', 'discovery.manage', 'leads.view']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

const fillContractForm = async () => {
  await type('name', '  Nhà thầu xây dựng Hà Nội ');
  await choose('productLine', 'CONBASE');
  await type('keywords', 'công ty xây dựng, nhà thầu,');
  await type('industries', 'Xây dựng\nCơ khí, xây dựng');
  await type('provinces', 'Hà Nội; Bắc Ninh');
  await type('companySizeMin', '20');
  await type('companySizeMax', '500');
  await type('targetCount', '300');
  await type('dailyLimit', '60');
  await type('budget', '2000000');
  await type('costPerRequest', '32.5');
  await choose('scheduleType', 'INTERVAL');
  await waitFor(() => !!field('scheduleIntervalMinutes'));
  await type('scheduleIntervalMinutes', '720');
  await click(field('requireReview'));
  await type('autoImportMinScore', '60');
  // lead engine criteria (CampaignCriteriaFields)
  const labelBox = (text: string) => [...body().querySelectorAll('label')].find((l) => l.textContent?.startsWith(text))?.querySelector('input');
  await click(labelBox('Miền Bắc'));
  await click(labelBox('Công ty TNHH'));
  await click(labelBox('Công ty cổ phần'));
  await type('softwareNeeds', 'quản lý công trình; chấm công');
  await type('targetWebsites', 'https://www.kimthanh-xaydung.vn/gioi-thieu');
  await click(field('aiResearch'));
};

describe('CampaignDialog', () => {
  it('offers only search sources, pre-selects the configured ones and posts exactly the contract body', async () => {
    routeGet({ 'discovery/sources': sources });
    post.mockResolvedValue(campaign({ id: 9 }));
    await render(<CampaignDialog open onClose={() => undefined} campaign={null} />);
    await waitFor(() => body().querySelector('[data-testid="campaign-sources"]')!.textContent!.includes('Google Places'));
    const group = body().querySelector('[data-testid="campaign-sources"]')!;
    expect(group.querySelectorAll('input[type="checkbox"]')).toHaveLength(1); // the enrichment source is not a search source
    expect((group.querySelector('input[type="checkbox"]') as HTMLInputElement).checked).toBe(true);

    await fillContractForm();
    await click(button('Lưu'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0][0]).toBe('discovery/campaigns');
    expect(post.mock.calls[0][1]).toEqual(contract.body);
    await waitFor(() => !!body().querySelector('[data-testid="navigated"]')); // opens the new campaign's dashboard
  });

  it('blocks invalid input client-side with the server rules', async () => {
    routeGet({ 'discovery/sources': sources });
    await render(<CampaignDialog open onClose={() => undefined} campaign={null} />);
    await waitFor(() => !!body().querySelector('[data-testid="campaign-sources"] input[type="checkbox"]:checked'));
    await click(body().querySelector('[data-testid="campaign-sources"] input[type="checkbox"]'));
    await type('targetCount', '0');
    await choose('scheduleType', 'INTERVAL');
    await waitFor(() => !!field('scheduleIntervalMinutes'));
    await type('scheduleIntervalMinutes', '5');
    await click(button('Lưu'));
    const text = () => body().textContent ?? '';
    await waitFor(() => text().includes('Chọn ít nhất một nguồn tìm kiếm'));
    expect(text()).toContain('Cần ít nhất một từ khóa hoặc ngành nghề');
    expect(text()).toContain('Nhập số nguyên từ 1 đến 100000');
    expect(text()).toContain('Chu kỳ tối thiểu 15 phút');
    expect(post).not.toHaveBeenCalled();
  });

  it('maps server validation errors onto the matching fields', async () => {
    routeGet({ 'discovery/sources': sources });
    post.mockRejectedValueOnce(new ApiError(400, {
      title: 'The campaign is invalid.', status: 400, code: 'validation_failed',
      errors: { sourceCodes: ['Unknown search source(s): GOOGLE_PLACES.'], scheduleIntervalMinutes: ['scheduleIntervalMinutes must be at least 15.'], defaultOwnerUserId: ['Owner must be an active staff user.'] },
    } as never));
    await render(<CampaignDialog open onClose={() => undefined} campaign={null} />);
    await waitFor(() => body().querySelector('[data-testid="campaign-sources"]')!.textContent!.includes('Google Places'));
    await fillContractForm();
    await click(button('Lưu'));
    await waitFor(() => (body().textContent ?? '').includes('Unknown search source(s): GOOGLE_PLACES.'));
    expect(body().textContent).toContain('scheduleIntervalMinutes must be at least 15.');
    expect(body().textContent).toContain('Owner must be an active staff user.');
    expect(field('scheduleIntervalMinutes').getAttribute('aria-invalid')).toBe('true');
  });

  it('edits with the stored values and the row version', async () => {
    routeGet({ 'discovery/sources': sources });
    put.mockResolvedValue(campaign());
    await render(<CampaignDialog open onClose={() => undefined} campaign={campaign()} />);
    await waitFor(() => field('name').value === 'Nhà thầu xây dựng Hà Nội');
    expect(field('scheduleIntervalMinutes').value).toBe('720');
    expect((field('requireReview') as HTMLInputElement).checked).toBe(false);
    await click(button('Lưu'));
    await waitFor(() => put.mock.calls.length === 1);
    expect(put.mock.calls[0][0]).toBe('discovery/campaigns/5');
    expect(put.mock.calls[0][1]).toEqual({ ...contract.body, rowVersion: 'AAAAAAAAB9E=' });
  });
});

describe('CampaignsPage', () => {
  it('lists CampaignDto columns and links to the dashboard', async () => {
    routeGet({ 'discovery/campaigns': { items: [campaign()], total: 1, page: 1, pageSize: 20 } });
    await render(<CampaignsPage />);
    await waitFor(() => (body().textContent ?? '').includes('Nhà thầu xây dựng Hà Nội'));
    const link = body().querySelector('a[href="/discovery/campaigns/5"]');
    expect(link).not.toBeNull();
    expect(body().textContent).toContain('120 / 300');
    expect(body().textContent).toContain('14 / 33');
    expect(body().textContent).toContain('Lặp theo chu kỳ');
  });
});

describe('CampaignDetailPage', () => {
  it('shows the campaign dashboard from GET discovery/campaigns/{id}', async () => {
    routeGet({ 'discovery/campaigns/5': detail() });
    await render(<CampaignDetailPage />, '/discovery/campaigns/5', '/discovery/campaigns/:id');
    await waitFor(() => !!body().querySelector('[data-testid="discovery-campaign-detail"]'));
    const kpi = (id: string) => body().querySelector(`[data-testid="${id}"]`)!.textContent;
    expect(kpi('kpi-found')).toContain('120');
    expect(kpi('kpi-found')).toContain('mục tiêu 300');
    expect(kpi('kpi-valid')).toContain('100');
    expect(kpi('kpi-duplicates')).toContain('14');
    expect(kpi('kpi-verified')).toContain('61');
    expect(kpi('kpi-potential')).toContain('52');
    expect(kpi('kpi-leads')).toContain('33');
    const text = body().textContent ?? '';
    expect(text).toContain('Tỷ lệ lead → cơ hội 18,18%');
    expect(text).toContain('Chưa xác định'); // null industry group
    expect(text).toContain('Đạt giới hạn ngày');
    expect(text).toContain('Theo lịch');
    expect(text).toContain('Mỗi 720 phút');
    expect(body().querySelector('a[href="/discovery/results?campaignId=5"]')).not.toBeNull();
  });

  it('pauses a running campaign', async () => {
    routeGet({ 'discovery/campaigns/5': detail() });
    post.mockResolvedValue(campaign({ status: 'PAUSED' }));
    await render(<CampaignDetailPage />, '/discovery/campaigns/5', '/discovery/campaigns/:id');
    await waitFor(() => !!button('Tạm dừng'));
    await click(button('Tạm dừng'));
    await waitFor(() => post.mock.calls.length === 1);
    expect(post.mock.calls[0][0]).toBe('discovery/campaigns/5/pause');
  });

  it('hides management actions without discovery.manage', async () => {
    perms = new Set(['discovery.view']);
    routeGet({ 'discovery/campaigns/5': detail() });
    await render(<CampaignDetailPage />, '/discovery/campaigns/5', '/discovery/campaigns/:id');
    await waitFor(() => !!body().querySelector('[data-testid="discovery-campaign-detail"]'));
    expect(button('Tạm dừng')).toBeUndefined();
    expect(button('Sửa')).toBeUndefined();
  });
});

describe('ResultDetail', () => {
  it('explains why to approach the company with the suggested pitch, confidence, industry and website signals', async () => {
    const r: DiscoveryResult = {
      id: 1, campaignId: 5, campaignCode: 'DC-000005', sourceCode: 'GOOGLE_PLACES', companyName: 'Công ty Xây dựng Alpha', status: 'NEW',
      industryGuess: 'Xây dựng', industrySource: 'PLACE_TYPE', confidence: 0.8, fitScore: 58, fitGrade: 'WARM', website: 'https://alpha.vn',
      websiteVerified: true, websiteTitle: 'Alpha – Nhà thầu', websiteSignals: ['quản lý dự án', 'dự toán'], suggestedPitch: 'Kính chào Công ty Xây dựng Alpha tại Hà Nội.',
      fitReasons: [
        { criterion: 'industry_fit', points: 15, maxPoints: 15, explanation: "Ngành 'Xây dựng' phù hợp trực tiếp với ConBase" },
        { criterion: 'campaign_province', points: 0, maxPoints: 0, explanation: "Địa bàn 'Hà Nội' thuộc khu vực mục tiêu" },
      ],
    };
    await render(<ResultDetail r={r} campaignName="Nhà thầu HN" />);
    expect(body().querySelector('[data-testid="suggested-pitch"]')!.textContent).toBe('Kính chào Công ty Xây dựng Alpha tại Hà Nội.');
    const reasons = body().querySelector('[data-testid="fit-reasons"]')!.textContent!;
    expect(reasons).toContain('Phù hợp ngành nghề');
    expect(reasons).toContain('15/15');
    expect(reasons).toContain('Khu vực mục tiêu của chiến dịch');
    const site = body().querySelector('[data-testid="website-signals"]')!.textContent!;
    expect(site).toContain('Đã xác minh');
    expect(site).toContain('quản lý dự án');
    const text = body().textContent ?? '';
    expect(text).toContain('Độ tin cậy dữ liệu: 80%');
    expect(text).toContain('Xây dựng (theo loại địa điểm)');
    expect(body().querySelector('a[href="/discovery/campaigns/5"]')!.textContent).toBe('Nhà thầu HN');
  });
});

describe('Lead qualification', () => {
  it('shows the stored qualification and filters the lead list by it', async () => {
    routeGet({ leads: { items: [{ id: 1, code: 'LD-1', fullName: 'An', status: 'NEW', score: 60, grade: 'WARM', qualification: 'QUALIFIED', createdAt: '2026-12-01T00:00:00Z' }], total: 1, page: 1, pageSize: 20 } });
    await render(<LeadsPage />);
    await waitFor(() => (body().textContent ?? '').includes('Đủ điều kiện'));
    const select = body().querySelector('select[aria-label="Đánh giá đủ điều kiện"]') as HTMLSelectElement;
    await act(async () => { select.value = 'UNQUALIFIED'; select.dispatchEvent(new Event('change', { bubbles: true })); });
    await waitFor(() => get.mock.calls.some(([p, q]) => p === 'leads' && (q as Record<string, unknown>)?.qualification === 'UNQUALIFIED'));
  });
});
