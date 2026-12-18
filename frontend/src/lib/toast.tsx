import { createContext, useCallback, useContext, useState, type ReactNode } from 'react';
import { CheckCircle2, AlertTriangle, Info, X } from 'lucide-react';
import clsx from 'clsx';
import { Link } from 'react-router-dom';

type Kind = 'success' | 'error' | 'info';
export interface ToastLink { to: string; label: string }
interface Toast { id: number; kind: Kind; message: string; link?: ToastLink | null }
interface ToastApi { success: (m: string) => void; error: (m: string, link?: ToastLink | null) => void; info: (m: string) => void }

const ToastContext = createContext<ToastApi | null>(null);
let seq = 0;

export function ToastProvider({ children }: { children: ReactNode }) {
  const [toasts, setToasts] = useState<Toast[]>([]);
  const remove = useCallback((id: number) => setToasts((t) => t.filter((x) => x.id !== id)), []);
  const push = useCallback(
    (kind: Kind, message: string, link?: ToastLink | null) => {
      const id = ++seq;
      setToasts((t) => [...t.slice(-4), { id, kind, message, link }]);
      setTimeout(() => remove(id), kind === 'error' ? 7000 : 4000);
    },
    [remove],
  );
  const [apiValue] = useState<ToastApi>(() => ({
    success: (m) => push('success', m),
    error: (m, link) => push('error', m, link),
    info: (m) => push('info', m),
  }));
  return (
    <ToastContext.Provider value={apiValue}>
      {children}
      <div className="fixed bottom-4 right-4 z-[100] flex w-80 flex-col gap-2" role="status" aria-live="polite">
        {toasts.map((t) => (
          <div
            key={t.id}
            className={clsx(
              'flex items-start gap-2 rounded-lg border bg-white p-3 text-sm shadow-lg',
              t.kind === 'success' && 'border-accent-500/40',
              t.kind === 'error' && 'border-red-300',
              t.kind === 'info' && 'border-brand-200',
            )}
          >
            {t.kind === 'success' ? <CheckCircle2 className="h-5 w-5 shrink-0 text-accent-600" /> : t.kind === 'error' ? <AlertTriangle className="h-5 w-5 shrink-0 text-red-600" /> : <Info className="h-5 w-5 shrink-0 text-brand-600" />}
            <div className="flex-1 text-slate-700">
              {t.message}
              {t.link && <div className="mt-1"><Link to={t.link.to} onClick={() => remove(t.id)} className="font-medium text-brand-700 hover:underline">{t.link.label}</Link></div>}
            </div>
            <button type="button" onClick={() => remove(t.id)} className="text-slate-400 hover:text-slate-600" aria-label="close">
              <X className="h-4 w-4" />
            </button>
          </div>
        ))}
      </div>
    </ToastContext.Provider>
  );
}

export function useToast(): ToastApi {
  const ctx = useContext(ToastContext);
  if (!ctx) throw new Error('useToast must be used within ToastProvider');
  return ctx;
}
