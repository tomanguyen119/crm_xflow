import { Suspense } from 'react';
import { BookOpen, FolderKanban, LayoutDashboard, LifeBuoy } from 'lucide-react';
import clsx from 'clsx';
import { Link, NavLink, Outlet, useLocation } from 'react-router-dom';
import { ErrorBoundary } from '@/components/layout/ErrorBoundary';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/lib/auth';
import { P } from '@/lib/permissions';
import { LanguageSwitch } from '@/components/layout/LanguageSwitch';
import { NotificationsBell } from '@/components/layout/NotificationsBell';
import { UserMenu } from '@/components/layout/UserMenu';
import { Button } from '@/components/ui/Button';
import { LoadingState } from '@/components/ui/states';

/** Customer portal shell: a separate, simpler top-nav layout for CUSTOMER accounts. Staff are told to use the CRM. */
export function PortalLayout() {
  const { t } = useTranslation();
  const { user, can } = useAuth();
  const { pathname } = useLocation();
  if (user && user.userType !== 'CUSTOMER') {
    return (
      <div className="flex min-h-screen flex-col items-center justify-center gap-3 bg-slate-50 p-6 text-center">
        <p className="text-slate-700">{t('portal.notCustomer')}</p>
        <Link to="/"><Button>{t('portal.goToApp')}</Button></Link>
      </div>
    );
  }
  const links = [
    { to: '/portal', label: t('portal.dashboard'), icon: LayoutDashboard, end: true, show: true },
    { to: '/portal/projects', label: t('portal.projects'), icon: FolderKanban, show: can(P.PortalAccess) },
    { to: '/portal/tickets', label: t('portal.tickets'), icon: LifeBuoy, show: can(P.PortalTickets) },
    { to: '/portal/kb', label: t('portal.kb'), icon: BookOpen, show: can(P.PortalAccess) },
  ].filter((l) => l.show);
  return (
    <div className="min-h-screen bg-slate-50">
      <header className="sticky top-0 z-20 border-b border-brand-900 bg-brand-950 text-white">
        <div className="mx-auto flex h-14 max-w-7xl items-center gap-4 px-4">
          <Link to="/portal" className="flex items-center gap-2 font-semibold">
            <img src="/favicon.svg" alt="" className="h-7 w-7" />
            <span className="hidden sm:inline">{t('app.name')}</span>
            <span className="rounded bg-accent-500/20 px-1.5 py-0.5 text-[10px] uppercase tracking-wide text-accent-200">{t('portal.title')}</span>
          </Link>
          <nav className="flex items-center gap-1 overflow-x-auto">
            {links.map((l) => (
              <NavLink key={l.to} to={l.to} end={l.end} className={({ isActive }) => clsx('flex items-center gap-1.5 whitespace-nowrap rounded-md px-2.5 py-1.5 text-sm', isActive ? 'bg-white/10 text-white' : 'text-brand-200 hover:bg-white/5 hover:text-white')}>
                <l.icon className="h-4 w-4" /><span className="hidden md:inline">{l.label}</span>
              </NavLink>
            ))}
          </nav>
          <div className="ml-auto flex items-center gap-2 rounded-md bg-white px-2 py-1 text-slate-800">
            <LanguageSwitch />
            <NotificationsBell />
            <UserMenu profilePath="/portal/profile" />
          </div>
        </div>
      </header>
      <main className="mx-auto max-w-7xl p-4 sm:p-6">
        <ErrorBoundary resetKey={pathname}><Suspense fallback={<LoadingState />}><Outlet /></Suspense></ErrorBoundary>
      </main>
    </div>
  );
}
