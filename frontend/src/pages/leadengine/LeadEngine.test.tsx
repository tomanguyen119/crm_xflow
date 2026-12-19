// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter } from 'react-router-dom';
import { useForm } from 'react-hook-form';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import { emptyCampaignForm, type CampaignForm } from '@/pages/discovery/campaignForm';
import type { AiResearchData } from './ResultResearchPanel';

const get = vi.fn();
const post = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: vi.fn(), del: vi.fn() },
}));
let perms = new Set<string>();
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'Quản lý A' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { ResultResearchPanel } = await import('./ResultResearchPanel');
const { CampaignCriteriaFields } = await import('./CampaignCriteriaFields');
const { LeadEnrichmentCard } = await import('@/pages/nurture/LeadNurturePanels');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let root: Root;
let host: HTMLDivElement;
const render = async (el: JSX.Element) => {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  await act(async () => {
    root.render(<QueryClientProvider client={qc}><ToastProvider><MemoryRouter future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>{el}</MemoryRouter></ToastProvider></QueryClientProvider>);
  });
};
const body = () => document.body;
const tick = async () => { await act(async () => { await new Promise((r) => setTimeout(r, 10)); }); };
const waitFor = async (check: () => boolean, ms = 2000) => {
  const end = Date.now() + ms;
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 3000)}`); await tick(); }
};
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset();
  perms = new Set(['discovery.view', 'discovery.manage', 'leads.view', 'leads.update']);
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

const research: AiResearchData = {
  products: [{ value: 'Thi công nhà xưởng', sourceUrl: 'https://kt-1.vn/' }], industry: { value: 'Xây dựng', sourceUrl: 'https://kt-1.vn/' }, companySize: null,
  needs: [], fitLevel: 'HIGH', fitExplanation: 'Nhà thầu xây dựng nhà xưởng, phù hợp ConBase.', fitSourceUrl: 'https://kt-1.vn/', pitch: 'Chào anh/chị',
  sourceUrls: ['https://kt-1.vn/'], collectedAt: '2026-12-01T00:00:00Z',
};

describe('ResultResearchPanel', () => {
  it('says when AI is not configured and runs the research for discovery managers', async () => {
    post.mockResolvedValue({ id: 3, websiteVerified: true, aiResearchStatus: 'DONE', aiResearch: research, aiResearchModel: 'claude', aiResearchedAt: '2026-12-01T00:00:00Z' });
    await render(<ResultResearchPanel r={{ id: 3, websiteVerified: true, businessType: 'TNHH', matchedNeeds: ['nhà xưởng'], aiResearchStatus: 'NOT_CONFIGURED',
      aiResearchNote: 'AI chưa được cấu hình (Providers > AI)' }} />);
    expect(body().querySelector('[data-testid="ai-research-note"]')!.textContent).toContain('AI chưa được cấu hình');
    expect(body().textContent).toContain('Công ty TNHH');
    expect(body().textContent).toContain('nhà xưởng');

    await click(body().querySelector('[data-testid="run-research"]'));
    expect(post).toHaveBeenCalledWith('discovery/results/3/research');
    await waitFor(() => body().textContent!.includes('Thi công nhà xưởng'));
    expect(body().textContent).toContain('Mức phù hợp: Cao');
    expect(body().textContent).toContain('Website không nêu');
    const links = [...body().querySelectorAll('[data-testid="ai-research"] a')].map((a) => a.getAttribute('href'));
    expect(links.every((h) => h === 'https://kt-1.vn/')).toBe(true);
  });

  it('hides the research action without discovery.manage', async () => {
    perms = new Set(['discovery.view']);
    await render(<ResultResearchPanel r={{ id: 3, websiteVerified: true }} />);
    expect(body().querySelector('[data-testid="run-research"]')).toBeNull();
    expect(body().textContent).toContain('Chưa nghiên cứu bằng AI');
  });
});

describe('CampaignCriteriaFields', () => {
  it('edits regions, business types, needs, websites and AI research in the campaign form', async () => {
    let values: CampaignForm | null = null;
    function Host() {
      const form = useForm<CampaignForm>({ defaultValues: emptyCampaignForm() });
      values = form.watch();
      return <CampaignCriteriaFields control={form.control} register={form.register} errors={form.formState.errors} />;
    }
    await render(<Host />);
    const box = (label: string) => [...body().querySelectorAll('label')].find((l) => l.textContent?.startsWith(label))?.querySelector('input');
    await click(box('Miền Nam'));
    await click(box('Công ty cổ phần'));
    await click(box('Nghiên cứu website bằng AI'));
    expect(values!.regions).toEqual(['SOUTH']);
    expect(values!.businessTypes).toEqual(['CO_PHAN']);
    expect(values!.aiResearch).toBe(true);
    expect(body().textContent).toContain('8 tỉnh/thành');
  });
});

describe('Lead enrichment card (company check)', () => {
  it('shows company check outcomes and re-runs the check', async () => {
    get.mockResolvedValue([
      { id: 1, step: 'REGISTRY_CHECK', field: 'registryName', oldValue: 'VERIFIED', newValue: 'CÔNG TY TNHH KIM THÀNH 101', detail: 'MST khớp', refEntityType: null, refEntityId: null, refLabel: null, createdAt: '2026-12-01T00:00:00Z', createdBy: null },
      { id: 2, step: 'WEBSITE_ANALYSIS', field: null, oldValue: 'SKIPPED', newValue: null, detail: 'skipped: not configured', refEntityType: null, refEntityId: null, refLabel: null, createdAt: '2026-12-01T00:00:00Z', createdBy: null },
      { id: 3, step: 'ENGAGEMENT_RESCORE', field: 'score', oldValue: '40', newValue: '44 (COLD)', detail: 'activity.logged', refEntityType: null, refEntityId: null, refLabel: null, createdAt: '2026-12-01T00:00:00Z', createdBy: null },
    ]);
    post.mockResolvedValue({ leadId: 9, lines: [], fieldsFilled: [], score: null });
    await render(<LeadEnrichmentCard leadId={9} />);
    await waitFor(() => !!body().querySelector('[data-testid="lead-enrichment"]'));
    const text = body().textContent!;
    expect(text).toContain('Kiểm tra doanh nghiệp (đăng ký kinh doanh)');
    expect(text).toContain('Đã xác minh');
    expect(text).toContain('Tên đăng ký');
    expect(text).toContain('Bỏ qua');
    expect(text).toContain('skipped: not configured');
    expect(text).toContain('Chấm điểm lại theo tương tác');
    await click(body().querySelector('[data-testid="company-check"]'));
    expect(post).toHaveBeenCalledWith('leads/9/company-check');
  });

  it('hides the company check without leads.update', async () => {
    perms = new Set(['leads.view']);
    get.mockResolvedValue([]);
    await render(<LeadEnrichmentCard leadId={9} />);
    await tick();
    expect(body().querySelector('[data-testid="company-check"]')).toBeNull();
  });
});
