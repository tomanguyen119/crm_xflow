import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { ChevronDown, LogOut, UserCircle } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/lib/auth';

export function UserMenu({ profilePath = '/profile' }: { profilePath?: string } = {}) {
  const { t } = useTranslation();
  const { user, logout } = useAuth();
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const onDoc = (e: MouseEvent) => box.current && !box.current.contains(e.target as Node) && setOpen(false);
    document.addEventListener('mousedown', onDoc);
    return () => document.removeEventListener('mousedown', onDoc);
  }, []);
  if (!user) return null;
  const initials = user.fullName.split(/\s+/).filter(Boolean).slice(-2).map((p) => p[0]).join('').toUpperCase();
  return (
    <div className="relative" ref={box}>
      <button type="button" className="flex items-center gap-2 rounded-full py-1 pl-1 pr-2 hover:bg-slate-100" onClick={() => setOpen((o) => !o)} aria-haspopup="menu">
        <span className="flex h-8 w-8 items-center justify-center rounded-full bg-brand-700 text-xs font-semibold text-white">{initials}</span>
        <span className="hidden max-w-[160px] truncate text-sm font-medium text-slate-700 md:block">{user.fullName}</span>
        <ChevronDown className="h-4 w-4 text-slate-400" />
      </button>
      {open && (
        <div role="menu" className="absolute right-0 z-50 mt-2 w-56 rounded-lg border border-slate-200 bg-white py-1 shadow-xl">
          <div className="border-b border-slate-100 px-3 py-2">
            <div className="truncate text-sm font-medium text-slate-800">{user.fullName}</div>
            <div className="truncate text-xs text-slate-500">{user.email}</div>
          </div>
          <Link to={profilePath} onClick={() => setOpen(false)} className="flex items-center gap-2 px-3 py-2 text-sm text-slate-700 hover:bg-slate-50" role="menuitem">
            <UserCircle className="h-4 w-4" /> {t('topbar.profile')}
          </Link>
          <button type="button" onClick={() => void logout()} className="flex w-full items-center gap-2 px-3 py-2 text-sm text-slate-700 hover:bg-slate-50" role="menuitem">
            <LogOut className="h-4 w-4" /> {t('auth.logout')}
          </button>
        </div>
      )}
    </div>
  );
}
