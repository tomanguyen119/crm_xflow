// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { ImportBatch, ImportPreview } from './FileImportDialog';
import type { SourceTestResponse } from './SourceConnectorPanel';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: vi.fn() },
}));
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 7, fullName: 'Quản lý A' }, can: () => true }),
  useCan: () => () => true,
}));
const { SourcesPage } = await import('./DiscoveryPages');
const { FileImportDialog } = await import('./FileImportDialog');
const { ResultDetail } = await import('./ResultDetail');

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
const buttonIn = (scope: Element, text: string) => [...scope.querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: HTMLInputElement | null, value: string) => {
  if (!el) throw new Error('missing input');
  await act(async () => { Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const choose = async (el: HTMLSelectElement | null, value: string) => {
  if (!el) throw new Error('missing select');
  await act(async () => { el.value = value; el.dispatchEvent(new Event('change', { bubbles: true })); });
};

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset();
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

const searchSource = {
  code: 'SEARCH_ENGINE', name: 'Web search', sourceType: 'SEARCH_API', role: 'SEARCH', isActive: false, config: { provider: 'GOOGLE_CSE', searchEngineId: '' },
  secrets: {}, hasConnector: true, isConfigured: false, configurationIssue: "Google Custom Search API key (secret 'apiKey') is not configured.", termsNote: null,
  rateLimitPerMinute: null, dailyQuota: 100, usedToday: 37, canTest: true, searchIssue: null, capabilities: ['TEST'],
};
const fileSource = {
  code: 'FILE_IMPORT', name: 'File', sourceType: 'FILE', role: 'IMPORT', isActive: true, config: { maxRows: '2000', maxRowsWithWebsiteCheck: '150' }, secrets: {},
  hasConnector: true, isConfigured: true, configurationIssue: null, rateLimitPerMinute: null, dailyQuota: null, usedToday: 0, canTest: false, capabilities: ['IMPORT'],
};

describe('Sources screen (connectors)', () => {
  it('shows quota usage, saves limits and tests the connection with unsaved keys', async () => {
    get.mockImplementation((path: string) => Promise.resolve(path === 'discovery/sources' ? [searchSource, fileSource] : { items: [], total: 0 }));
    put.mockResolvedValue(searchSource);
    const testResult: SourceTestResponse = {
      sourceCode: 'SEARCH_ENGINE', success: false, message: 'Google Custom Search API error 400: API key not valid. Please pass a valid API key.', httpStatus: 400,
      durationMs: 210, billableRequests: 1, sample: [],
    };
    post.mockResolvedValue(testResult);
    await render(<SourcesPage />);
    await waitFor(() => !!body().querySelector('[data-testid="source-test-SEARCH_ENGINE"]'));

    expect(body().textContent).toContain('Tìm website qua API tìm kiếm');
    expect(body().textContent).toContain('Hôm nay đã dùng 37 / 100 yêu cầu');
    expect(body().querySelector('[data-testid="source-test-FILE_IMPORT"]')).toBeNull(); // nothing external to test

    expect(body().querySelectorAll('input[type="password"]')).toHaveLength(1); // apiKey of SEARCH_ENGINE
    await setValue(body().querySelector('input[type="password"]'), 'AIza-new-key');
    await setValue(body().querySelector('[data-testid="source-test-SEARCH_ENGINE"] input') as HTMLInputElement, 'công ty xây dựng Đà Nẵng');
    await click(buttonIn(body().querySelector('[data-testid="source-test-SEARCH_ENGINE"]')!, 'Kiểm tra kết nối'));
    await waitFor(() => !!body().querySelector('[data-testid="source-test-result"]'));
    expect(post).toHaveBeenCalledWith('discovery/sources/SEARCH_ENGINE/test', {
      input: 'công ty xây dựng Đà Nẵng', config: { provider: 'GOOGLE_CSE', searchEngineId: '' }, secrets: { apiKey: 'AIza-new-key' },
    });
    const result = body().querySelector('[data-testid="source-test-result"]')!.textContent!;
    expect(result).toContain('Kết nối thất bại');
    expect(result).toContain('HTTP 400');
    expect(result).toContain('API key not valid');

    const rate = body().querySelectorAll('[data-testid="source-rate-limit"]')[0] as HTMLInputElement;
    await setValue(rate, '60');
    await click(buttonIn(body(), 'Lưu'));
    await waitFor(() => put.mock.calls.length > 0);
    expect(put.mock.calls[0][0]).toBe('discovery/sources/SEARCH_ENGINE');
    expect(put.mock.calls[0][1]).toMatchObject({ rateLimitPerMinute: 60, dailyQuota: 100, secrets: { apiKey: 'AIza-new-key' } });
  });

  it('opens the usage statistics and request log', async () => {
    get.mockImplementation((path: string) => {
      if (path === 'discovery/sources') return Promise.resolve([searchSource]);
      if (path === 'discovery/sources/SEARCH_ENGINE/stats') return Promise.resolve({
        sourceCode: 'SEARCH_ENGINE', dailyQuota: 100, rateLimitPerMinute: null, usedToday: 37, remainingToday: 63, days: 30, calls: 40, requests: 41, results: 220, errors: 2,
        lastSuccessAt: '2026-12-18T02:00:00Z', lastErrorAt: '2026-12-17T02:00:00Z', lastError: 'API key not valid', byDay: [{ date: '2026-12-18T00:00:00', calls: 40, requests: 41, results: 220, errors: 2 }],
      });
      if (path === 'discovery/sources/SEARCH_ENGINE/logs') return Promise.resolve({ items: [{
        id: 1, sourceCode: 'SEARCH_ENGINE', operation: 'SEARCH', campaignId: 5, campaignCode: 'DC00005', runId: 3, requestText: 'công ty xây dựng Hà Nội', success: false,
        httpStatus: 429, requestCount: 1, resultCount: 0, durationMs: 120, errorMessage: 'Quota exceeded', createdAt: '2026-12-18T02:00:00Z', createdByName: null,
      }], total: 1, page: 1, pageSize: 20 });
      return Promise.resolve({ items: [], total: 0 });
    });
    await render(<SourcesPage />);
    await waitFor(() => !!buttonIn(body(), 'Thống kê & nhật ký'));
    await click(buttonIn(body(), 'Thống kê & nhật ký'));
    await waitFor(() => (body().querySelector('[data-testid="source-usage-dialog"]')?.textContent ?? '').includes('Quota exceeded'));
    const dialog = body().querySelector('[data-testid="source-usage-dialog"]')!.textContent!;
    expect(dialog).toContain('220');
    expect(dialog).toContain('Tìm kiếm');
    expect(dialog).toContain('DC00005');
    expect(dialog).toContain('429');
    expect(get).toHaveBeenCalledWith('discovery/sources/SEARCH_ENGINE/stats', { days: 30 }, expect.anything());
  });
});

describe('FileImportDialog', () => {
  const preview = (mapping: Record<string, number>, errors: string[] = []): ImportPreview => ({
    fileName: 'ds.csv', headers: ['Tên công ty', 'MST', 'Ghi chú'], fields: ['companyName', 'taxCode', 'address', 'province', 'phone', 'email', 'website', 'industry', 'employeeCount', 'sourceUrl'],
    mapping, suggestedMapping: { companyName: 0, taxCode: 1 }, mappingErrors: errors, totalRows: 3, validRows: 2, invalidRows: 1, duplicatesInFile: 0, maxRows: 2000,
    rows: [
      { row: 2, values: { companyName: 'Công ty A', taxCode: '0101234567' }, errors: [], valid: true, duplicateInFile: false, duplicate: null },
      { row: 3, values: { companyName: 'Công ty B', taxCode: '0101234568' }, errors: [], valid: true, duplicateInFile: false, duplicate: { entityType: 'CUSTOMER', entityId: 4, reason: 'Trùng mã số thuế với khách hàng KH0004' } },
      { row: 4, values: { companyName: null, taxCode: '12' }, errors: [{ field: 'companyName', code: 'required' }, { field: 'taxCode', code: 'invalid_tax_code' }], valid: false, duplicateInFile: false, duplicate: null },
    ],
  });

  it('previews, remaps columns and imports the valid rows', async () => {
    get.mockImplementation((path: string) => Promise.resolve(path === 'discovery/sources' ? [fileSource] : { items: [], total: 0, page: 1, pageSize: 10 }));
    const batch: ImportBatch = {
      id: 1, campaignId: 5, campaignCode: 'DC00005', runId: 9, fileName: 'ds.csv', totalRows: 3, validRows: 2, invalidRows: 1, newCount: 1, duplicateCount: 1, skippedCount: 0,
      importedCount: 0, enrichWebsite: true, runStatus: 'COMPLETED', runMessage: null, createdAt: '2026-12-18T02:00:00Z', createdByName: 'Quản lý A',
      errors: [{ row: 4, field: 'companyName', code: 'required' }],
    };
    post.mockImplementation((path: string, fd: FormData) => Promise.resolve(path === 'discovery/imports/preview'
      ? preview(fd.get('mapping') ? JSON.parse(fd.get('mapping') as string) : { companyName: 0, taxCode: 1 })
      : batch));
    await render(<FileImportDialog campaign={{ id: 5, name: 'Nhà thầu HN' }} onClose={() => undefined} />);
    await waitFor(() => get.mock.calls.some((c) => c[0] === 'discovery/sources'));

    const input = body().querySelector('[data-testid="import-file"]') as HTMLInputElement;
    const file = new File(['Tên công ty;MST;Ghi chú\nCông ty A;0101234567;'], 'ds.csv', { type: 'text/csv' });
    Object.defineProperty(input, 'files', { value: [file], configurable: true });
    await act(async () => { input.dispatchEvent(new Event('change', { bubbles: true })); });
    await waitFor(() => !!body().querySelector('[data-testid="import-totals"]'));
    expect(post.mock.calls[0][0]).toBe('discovery/imports/preview');
    expect((post.mock.calls[0][1] as FormData).get('mapping')).toBeNull();
    const text = body().querySelector('[data-testid="discovery-file-import"]')!.textContent!;
    expect(text).toContain('3 dòng · 2 hợp lệ · 1 lỗi');
    expect(text).toContain('Trùng: Trùng mã số thuế với khách hàng KH0004');
    expect(text).toContain('Tên doanh nghiệp: Bắt buộc nhập');
    expect(text).toContain('Mã số thuế: MST không hợp lệ');
    expect((body().querySelector('[data-testid="map-companyName"]') as HTMLSelectElement).value).toBe('0');
    expect(text).toContain('tối đa 150 dòng');

    await choose(body().querySelector('[data-testid="map-industry"]'), '2');
    await waitFor(() => post.mock.calls.length === 2);
    expect(JSON.parse((post.mock.calls[1][1] as FormData).get('mapping') as string)).toEqual({ companyName: 0, taxCode: 1, industry: 2 });

    await click([...body().querySelectorAll('label')].find((l) => l.textContent?.includes('Phân tích website'))?.querySelector('input'));
    await click(buttonIn(body(), 'Nhập 2 doanh nghiệp hợp lệ'));
    await waitFor(() => !!body().querySelector('[data-testid="import-result"]'));
    const [path, fd] = post.mock.calls[2] as [string, FormData];
    expect(path).toBe('discovery/imports');
    expect(fd.get('campaignId')).toBe('5');
    expect(fd.get('enrichWebsite')).toBe('true');
    expect(JSON.parse(fd.get('mapping') as string)).toEqual({ companyName: 0, taxCode: 1, industry: 2 });
    expect(body().querySelector('[data-testid="import-result"]')!.textContent).toContain('1 mới · 1 trùng · 0 bỏ qua · 1 dòng lỗi');
  });

  it('blocks the import while the mapping is invalid', async () => {
    get.mockImplementation((path: string) => Promise.resolve(path === 'discovery/sources' ? [fileSource] : { items: [], total: 0 }));
    post.mockResolvedValue(preview({ taxCode: 1 }, ['The company name column must be mapped.']));
    await render(<FileImportDialog campaign={{ id: 5, name: 'X' }} onClose={() => undefined} />);
    const input = body().querySelector('[data-testid="import-file"]') as HTMLInputElement;
    Object.defineProperty(input, 'files', { value: [new File(['a'], 'a.csv')], configurable: true });
    await act(async () => { input.dispatchEvent(new Event('change', { bubbles: true })); });
    await waitFor(() => !!body().querySelector('[data-testid="mapping-errors"]'));
    expect(buttonIn(body(), 'Nhập 2 doanh nghiệp hợp lệ')!.disabled).toBe(true);
  });
});

describe('ResultDetail registry check', () => {
  it('shows the business register verification', async () => {
    await render(<ResultDetail r={{
      id: 1, campaignId: 5, status: 'NEW', companyName: 'Kim Thành', sourceCode: 'SEARCH_ENGINE', taxCode: '0312345101', registryVerified: true,
      registryName: 'CÔNG TY TNHH KIM THÀNH', registryNote: 'MST 0312345101 khớp doanh nghiệp đăng ký', industryGuess: 'Xây dựng', industrySource: 'SOURCE_DATA',
    }} />);
    const el = body().querySelector('[data-testid="registry-check"]')!;
    expect(el.textContent).toContain('MST khớp đăng ký doanh nghiệp');
    expect(el.textContent).toContain('CÔNG TY TNHH KIM THÀNH');
    expect(body().textContent).toContain('Tìm website qua API tìm kiếm');
    expect(body().textContent).toContain('theo dữ liệu nguồn');
  });
});
