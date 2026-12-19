import { Link, useLocation } from 'react-router-dom';
import clsx from 'clsx';
import { ChevronsLeft, ChevronsRight } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { activeMenuKey, menu, visibleMenuGroups } from '@/app/menu';
import { useAuth } from '@/lib/auth';
import { tx } from '@/lib/i18n-helpers';

export function Sidebar({ collapsed, onToggle, mobileOpen, onNavigate }: { collapsed: boolean; onToggle: () => void; mobileOpen: boolean; onNavigate: () => void }) {
  const { t } = useTranslation();
  const { can } = useAuth();
  const { pathname, search } = useLocation();
  const groups = visibleMenuGroups(menu, can);
  // one highlighted entry even when several share a path (e.g. /tickets and /tickets?status=CLOSED)
  const active = activeMenuKey(groups, pathname, search);
  return (
    <aside
      className={clsx(
        'fixed inset-y-0 left-0 z-40 flex flex-col bg-brand-950 text-brand-100 transition-all lg:static lg:translate-x-0',
        collapsed ? 'w-16' : 'w-64',
        mobileOpen ? 'translate-x-0' : '-translate-x-full',
      )}
    >
      <div className="flex h-14 shrink-0 items-center gap-2 border-b border-white/10 px-4">
        <img src="/favicon.svg" alt="" className="h-7 w-7" />
        {!collapsed && <span className="text-base font-semibold tracking-tight text-white">{t('app.name')}</span>}
      </div>
      <nav className="flex-1 overflow-y-auto px-2 py-3" aria-label={t('nav.menu')}>
        {groups.map((g) => (
          <div key={g.key} className="mb-3">
            {!collapsed && <div className="px-2 pb-1 text-[11px] font-semibold uppercase tracking-wider text-brand-300/70">{tx(`nav.groups.${g.label}`)}</div>}
            <ul className="space-y-0.5">
              {g.items.map((item) => {
                const Icon = item.icon;
                const text = tx(`nav.${item.label}`);
                const isActive = active === `${g.key}:${item.key}`;
                return (
                  <li key={item.key}>
                    <Link
                      to={item.to}
                      onClick={onNavigate}
                      title={collapsed ? text : undefined}
                      aria-current={isActive ? 'page' : undefined}
                      className={clsx('flex items-center gap-2.5 rounded-md px-2 py-1.5 text-sm transition-colors', isActive ? 'bg-brand-700 text-white' : 'text-brand-100/80 hover:bg-white/5 hover:text-white')}
                    >
                      <Icon className="h-4 w-4 shrink-0" />
                      {!collapsed && <span className="truncate">{text}</span>}
                    </Link>
                  </li>
                );
              })}
            </ul>
          </div>
        ))}
      </nav>
      <button type="button" onClick={onToggle} className="hidden items-center gap-2 border-t border-white/10 px-4 py-3 text-xs text-brand-200 hover:text-white lg:flex">
        {collapsed ? <ChevronsRight className="h-4 w-4" /> : <><ChevronsLeft className="h-4 w-4" /> {t('nav.collapse')}</>}
      </button>
    </aside>
  );
}
