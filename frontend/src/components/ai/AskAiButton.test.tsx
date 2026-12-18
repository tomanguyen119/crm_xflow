// @vitest-environment jsdom
import { act } from 'react';
import { createRoot, type Root } from 'react-dom/client';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { hasPermission, type PermissionRequirement } from '@/lib/permissions';

let perms: string[] = [];
vi.mock('@/lib/auth', () => ({ useCan: () => (r: PermissionRequirement) => hasPermission(perms, r) }));
const { AskAiButton, askAiUrl } = await import('./AskAiButton');

(globalThis as { IS_REACT_ACT_ENVIRONMENT?: boolean }).IS_REACT_ACT_ENVIRONMENT = true;

let root: Root;
let host: HTMLDivElement;
let location = '';
function Where() { const l = useLocation(); location = l.pathname + l.search; return null; }
const render = async (el: React.ReactNode) => {
  await act(async () => {
    root.render(
      <MemoryRouter initialEntries={['/tickets/5']} future={{ v7_startTransition: true, v7_relativeSplatPath: true }}>
        <Where /><Routes><Route path="*" element={el} /></Routes>
      </MemoryRouter>,
    );
  });
};
const btn = () => host.querySelector('[data-testid="ask-ai"]') as HTMLButtonElement | null;

beforeEach(async () => {
  await i18n.changeLanguage('vi');
  host = document.createElement('div');
  document.body.appendChild(host);
  root = createRoot(host);
});
afterEach(() => { act(() => root.unmount()); host.remove(); });

describe('askAiUrl', () => {
  it('opens the agent of the record type with the prompt', () => {
    const url = new URL(askAiUrl('CAMPAIGN', 'Phân tích [CAMPAIGN#6]'), 'http://x');
    expect(url.pathname).toBe('/ai');
    expect(url.searchParams.get('agent')).toBe('MARKETING');
    expect(url.searchParams.get('prompt')).toBe('Phân tích [CAMPAIGN#6]');
  });
});

describe('AskAiButton', () => {
  it('is hidden without the agent permission', async () => {
    perms = ['ai.use', 'ai.agents.sales'];
    await render(<AskAiButton entityType="TICKET" id={5} label="TK-5" />);
    expect(btn()).toBeNull();
  });

  it('opens the chat of the matching agent preloaded with a prompt that cites the record', async () => {
    perms = ['ai.use', 'ai.agents.support'];
    await render(<AskAiButton entityType="TICKET" id={5} label="TK-5" />);
    expect(btn()?.textContent).toBe(i18n.t('aiX.askAi'));
    await act(async () => { btn()!.click(); });
    const url = new URL(location, 'http://x');
    expect(url.pathname).toBe('/ai');
    expect(url.searchParams.get('agent')).toBe('SUPPORT');
    const prompt = url.searchParams.get('prompt') ?? '';
    expect(prompt).toContain('[TICKET#5]');
    expect(prompt).toContain('TK-5');
  });
});
