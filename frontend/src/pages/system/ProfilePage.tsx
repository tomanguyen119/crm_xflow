import { useEffect, useState } from 'react';
import QRCode from 'qrcode';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth';
import { useApiMutation } from '@/lib/hooks';
import { enumLabel } from '@/lib/i18n-helpers';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { Field, Input } from '@/components/ui/form';
import { Badge, BoolBadge } from '@/components/ui/Badge';
import { LanguageSwitch } from '@/components/layout/LanguageSwitch';

const strong = (p: string) => p.length >= 8 && /[A-Z]/.test(p) && /[a-z]/.test(p) && /\d/.test(p);

export default function ProfilePage() {
  const { t } = useTranslation();
  const { user, reloadUser } = useAuth();
  const [pw, setPw] = useState({ currentPassword: '', newPassword: '', confirm: '' });
  const [touched, setTouched] = useState(false);
  const [setup, setSetup] = useState<{ secret: string; otpauthUri: string } | null>(null);
  const [qr, setQr] = useState('');
  const [code, setCode] = useState('');
  const change = useApiMutation({ fn: () => api.post('auth/change-password', { currentPassword: pw.currentPassword, newPassword: pw.newPassword }), success: t('profile.passwordChanged'), onSuccess: () => { setPw({ currentPassword: '', newPassword: '', confirm: '' }); setTouched(false); } });
  const begin = useApiMutation({ fn: () => api.post<{ secret: string; otpauthUri: string }>('auth/2fa/setup'), success: false, onSuccess: setSetup });
  const enable = useApiMutation({ fn: () => api.post('auth/2fa/enable', { code }), success: t('profile.enabled2fa'), onSuccess: () => { setSetup(null); setCode(''); void reloadUser(); } });
  const disable = useApiMutation({ fn: () => api.post('auth/2fa/disable', { code }), success: t('profile.disabled2fa'), onSuccess: () => { setCode(''); void reloadUser(); } });
  useEffect(() => {
    if (setup?.otpauthUri) void QRCode.toDataURL(setup.otpauthUri, { width: 200, margin: 1, color: { dark: '#1e1b4b', light: '#ffffff' } }).then(setQr);
    else setQr('');
  }, [setup]);
  if (!user) return null;
  const pwErr = {
    current: touched && !pw.currentPassword ? t('validation.required') : undefined,
    next: touched && !strong(pw.newPassword) ? t('validation.minLength', { min: 8 }) : undefined,
    confirm: touched && pw.confirm !== pw.newPassword ? t('validation.passwordMismatch') : undefined,
  };
  const codeOk = /^\d{6}$/.test(code);
  return (
    <div>
      <PageHeader title={t('profile.title')} />
      <div className="grid grid-cols-1 gap-4 xl:grid-cols-3">
        <Card title={user.fullName}>
          <InfoGrid cols={1} items={[
            { label: t('common.email'), value: user.email },
            { label: t('profile.roles'), value: <div className="flex flex-wrap gap-1">{user.roles.map((r) => <Badge key={r} tone="brand">{r}</Badge>)}</div> },
            { label: t('profile.dataScope'), value: enumLabel('dataScope', user.dataScope) },
            { label: t('common.language'), value: <LanguageSwitch /> },
            { label: t('profile.permissions'), value: <span className="text-xs text-slate-500">{user.permissions.length}</span> },
          ]} />
        </Card>
        <Card title={t('profile.changePassword')}>
          <form className="space-y-3" onSubmit={(e) => { e.preventDefault(); setTouched(true); if (!pwErr.current && strong(pw.newPassword) && pw.confirm === pw.newPassword && pw.currentPassword) change.mutate(); }}>
            <Field label={t('profile.currentPassword')} required error={pwErr.current}><Input type="password" autoComplete="current-password" value={pw.currentPassword} onChange={(e) => setPw({ ...pw, currentPassword: e.target.value })} /></Field>
            <Field label={t('profile.newPassword')} required error={pwErr.next}><Input type="password" autoComplete="new-password" value={pw.newPassword} onChange={(e) => setPw({ ...pw, newPassword: e.target.value })} /></Field>
            <Field label={t('profile.confirmPassword')} required error={pwErr.confirm}><Input type="password" autoComplete="new-password" value={pw.confirm} onChange={(e) => setPw({ ...pw, confirm: e.target.value })} /></Field>
            <Button type="submit" loading={change.isPending}>{t('common.save')}</Button>
          </form>
        </Card>
        <Card title={<span className="flex items-center gap-2">{t('profile.twoFactor')}<BoolBadge value={user.twoFactorEnabled} yes={t('profile.twoFactorOn')} no={t('profile.twoFactorOff')} /></span>}>
          {user.twoFactorEnabled ? (
            <div className="space-y-3">
              <Field label={t('profile.code')}><Input inputMode="numeric" maxLength={6} value={code} onChange={(e) => setCode(e.target.value.replace(/\D/g, ''))} /></Field>
              <Button variant="danger" disabled={!codeOk} loading={disable.isPending} onClick={() => disable.mutate()}>{t('profile.disable2fa')}</Button>
            </div>
          ) : !setup ? (
            <Button loading={begin.isPending} onClick={() => begin.mutate()}>{t('profile.setup2fa')}</Button>
          ) : (
            <div className="space-y-3">
              <p className="text-sm text-slate-600">{t('profile.scanQr')}</p>
              {qr && <img src={qr} alt="QR" className="h-48 w-48 rounded border border-slate-200" data-testid="totp-qr" />}
              <div className="text-xs text-slate-500">{t('profile.secret')}: <code className="break-all font-mono text-slate-800">{setup.secret}</code></div>
              <Field label={t('profile.code')}><Input inputMode="numeric" maxLength={6} value={code} onChange={(e) => setCode(e.target.value.replace(/\D/g, ''))} /></Field>
              <div className="flex gap-2"><Button variant="secondary" onClick={() => setSetup(null)}>{t('common.cancel')}</Button><Button disabled={!codeOk} loading={enable.isPending} onClick={() => enable.mutate()}>{t('profile.enable2fa')}</Button></div>
            </div>
          )}
        </Card>
      </div>
    </div>
  );
}
