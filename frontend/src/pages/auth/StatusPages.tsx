import { Link } from 'react-router-dom';
import { ShieldOff, Compass } from 'lucide-react';
import { useTranslation } from 'react-i18next';

function StatusPage({ icon, title, text }: { icon: React.ReactNode; title: string; text: string }) {
  const { t } = useTranslation();
  return (
    <div className="flex flex-col items-center justify-center py-20 text-center" data-testid="status-page">
      <div className="mb-4 rounded-full bg-brand-50 p-4 text-brand-700">{icon}</div>
      <h1 className="text-lg font-semibold text-slate-800">{title}</h1>
      <p className="mt-1 max-w-md text-sm text-slate-500">{text}</p>
      <Link to="/" className="mt-5 rounded-md bg-brand-700 px-4 py-2 text-sm font-medium text-white hover:bg-brand-800">{t('auth.goHome')}</Link>
    </div>
  );
}

export function PermissionDeniedPage() {
  const { t } = useTranslation();
  return <StatusPage icon={<ShieldOff className="h-8 w-8" />} title={t('auth.deniedTitle')} text={t('auth.deniedText')} />;
}

export function NotFoundPage() {
  const { t } = useTranslation();
  return <StatusPage icon={<Compass className="h-8 w-8" />} title={t('auth.notFoundTitle')} text={t('auth.notFoundText')} />;
}
