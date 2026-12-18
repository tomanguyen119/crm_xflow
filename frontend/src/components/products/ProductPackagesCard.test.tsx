// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { ToastProvider } from '@/lib/toast';
import type { ProductPackage } from '@/lib/productPackages';
import type { ProductModule } from '@/types/models';

const get = vi.fn();
const post = vi.fn();
const put = vi.fn();
vi.mock('@/lib/api', async (orig) => ({
  ...(await orig<typeof import('@/lib/api')>()),
  api: { get: (...a: unknown[]) => get(...a), post: (...a: unknown[]) => post(...a), put: (...a: unknown[]) => put(...a), del: vi.fn() },
}));
let perms = new Set<string>();
vi.mock('@/lib/auth', () => ({
  useAuth: () => ({ user: { id: 1, fullName: 'Quản trị' }, can: (p: string) => perms.has(p) }),
  useCan: () => (p: string) => perms.has(p),
}));
const { ProductPackagesCard } = await import('./ProductPackagesCard');
const { PackageLineTag } = await import('./PackageLine');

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
  while (!check()) { if (Date.now() > end) throw new Error(`timed out; html: ${body().innerHTML.slice(0, 1500)}`); await tick(); }
};
const button = (text: string) => [...body().querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement | undefined;
const click = async (el: Element | undefined | null) => { if (!el) throw new Error('missing element'); await act(async () => { (el as HTMLElement).click(); }); };
const setValue = async (el: HTMLInputElement, value: string) => {
  await act(async () => { Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(el, value); el.dispatchEvent(new Event('input', { bubbles: true })); });
};
const dialog = () => body().querySelector('[role="dialog"]') as HTMLElement | null;
const input = (name: string) => dialog()!.querySelector(`input[name="${name}"]`) as HTMLInputElement;

const modules: ProductModule[] = [
  { id: 1, productId: 3, code: 'HR', name: 'Hồ sơ nhân sự', isActive: true },
  { id: 2, productId: 3, code: 'PAY', name: 'Tính lương', isActive: true },
  { id: 3, productId: 3, code: 'OLD', name: 'Module cũ', isActive: false },
];
const pkg: ProductPackage = {
  id: 7, code: 'HRO-STD', productId: 3, name: 'HrOnline Standard', edition: 'Standard', isActive: true, currentVersionNo: 2, currentVersionId: 12,
  minUsers: 1, maxUsers: 50, listPrice: 120_000_000, currency: 'VND', maintenancePercent: 18, moduleCount: 2, inUse: true, createdAt: '2026-12-01T00:00:00',
};

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  perms = new Set(['products.view', 'products.manage']);
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
  get.mockReset(); post.mockReset(); put.mockReset();
  get.mockResolvedValue({ items: [pkg], total: 1, page: 1, pageSize: 100 });
});
afterEach(() => { act(() => root.unmount()); host.remove(); document.body.innerHTML = ''; });

describe('ProductPackagesCard', () => {
  it('lists the packages of the product and creates one after client validation', async () => {
    post.mockResolvedValue({ ...pkg, id: 8 });
    await render(<ProductPackagesCard productId={3} modules={modules} />);
    await waitFor(() => body().textContent!.includes('HRO-STD'));
    expect(get).toHaveBeenCalledWith('product-packages', { productId: 3, pageSize: 100 }, expect.anything());
    expect(body().textContent).toContain('1–50 người dùng');
    expect(body().textContent).toContain('Đang dùng');
    expect(body().querySelector('[aria-label="Xóa"]')).toBeNull(); // in use: cannot be deleted

    await click(button('Thêm gói'));
    await waitFor(() => !!dialog());
    // inactive modules are not offered
    expect(dialog()!.textContent).not.toContain('Module cũ');
    await click(button('Lưu'));
    expect(dialog()!.textContent).toContain('Chọn ít nhất một module');
    expect(post).not.toHaveBeenCalled();

    await setValue(input('code'), 'HRO-ENT');
    await setValue(input('name'), 'HrOnline Enterprise');
    await setValue(input('edition'), 'Enterprise');
    await setValue(input('minUsers'), '201');
    await setValue(input('listPrice'), '450000000');
    const boxes = [...dialog()!.querySelectorAll('[data-testid="package-modules"] input[type="checkbox"]')] as HTMLInputElement[];
    await click(boxes[0]); await click(boxes[1]);
    await click(button('Lưu'));
    await waitFor(() => post.mock.calls.length > 0);
    expect(post).toHaveBeenCalledWith('product-packages', expect.objectContaining({
      code: 'HRO-ENT', productId: 3, edition: 'Enterprise', minUsers: 201, maxUsers: null, listPrice: 450_000_000, currency: 'VND', maintenancePercent: null, moduleIds: [1, 2],
    }));
  });

  it('is read-only without products.manage', async () => {
    perms = new Set(['products.view']);
    await render(<ProductPackagesCard productId={3} modules={modules} />);
    await waitFor(() => body().textContent!.includes('HRO-STD'));
    expect(button('Thêm gói')).toBeUndefined();
    expect(body().querySelector('[aria-label="Sửa"]')).toBeNull();
  });

  it('tags package lines and the module lines expanded from them', async () => {
    await render(<div><PackageLineTag item={{ packageId: 7, packageCode: 'HRO-STD', packageVersionNo: 2 }} /><PackageLineTag item={{ packageId: 7, packageName: 'HrOnline Standard', parentItemId: 4 }} /><PackageLineTag item={{}} /></div>);
    expect(body().textContent).toContain('Gói HRO-STD v2');
    expect(body().querySelector('[data-testid="package-child"]')!.textContent).toContain('thuộc gói HrOnline Standard');
  });
});
