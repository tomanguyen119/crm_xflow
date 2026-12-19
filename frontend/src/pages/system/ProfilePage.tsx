import { useEffect, useState } from 'react';
import QRCode from 'qrcode';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import type { LoginResponse } from '@/types/auth';
import { useAuth } from '@/lib/auth';
import { useApiMutation } from '@/lib/hooks';
import { enumLabel, tx } from '@/lib/i18n-helpers';
import { serverFieldErrors } from '@/lib/errors';
import { P } from '@/lib/permissions';
import { useRoles } from './UsersPage';
import { Button } from '@/components/ui/Button';
import { Card, InfoGrid, PageHeader } from '@/components/ui/Card';
import { Field, Input } from '@/components/ui/form';
import { Badge, BoolBadge } from '@/components/ui/Badge';
import { LanguageSwitch } from '@/components/layout/LanguageSwitch';
import { MySessionsCard } from '@/components/workspace/SessionsPanel';
import { PortalPhoneCard } from '@/pages/portal/PortalPhoneCard';

/** Role name: from GET roles when the user may read it (users.view), else the translated seeded role, else the code. */
function useRoleNames() {
  const { can } = useAuth();
  const roles = useRoles(can(P.UsersView));
  return (code: string) => roles.data?.find((r) => r.code === code)?.name ?? tx(`enums.roleCode.${code}`, { defaultValue: code });
}

const strong = (p: string) => p.length >= 8 && /[A-Z]/.test(p) && /[a-z]/.test(p) && /\d/.test(p);

export default function ProfilePage() {
  const { t } = useTranslation();
  const { user, reloadUser } = useAuth();
  const [pw, setPw] = useState({ currentPassword: '', newPassword: '', confirm: '' });
  const [touched, setTouched] = useState(false);
  const [setup, setSetup] = useState<{ secret: string; otpauthUri: string } | null>(null);
  const [qr, setQr] = useState('');
  const [code, setCode] = useState('');
  const [serverErr, setServerErr] = useState<Record<string, string>>({});
  const fieldErrors = (e: unknown) => { const fe = serverFieldErrors(e); setServerErr(fe); return Object.keys(fe).length > 0; };
  const change = useApiMutation({
    fn: () => api.post<LoginResponse>('auth/change-password', { currentPassword: pw.currentPassword, newPassword: pw.newPassword }), success: t('profile.passwordChanged'),
    onSuccess: (res) => { if (res?.accessToken) api.setTokens({ accessToken: res.accessToken, csrfToken: res.csrfToken }); setPw({ currentPassword: '', newPassword: '', confirm: '' }); setTouched(false); setServerErr({}); },
    onError: fieldErrors,
  });
  const setPwField = (k: keyof typeof pw, v: string) => { setPw({ ...pw, [k]: v }); setServerErr((e) => ({ ...e, [k]: '' })); };
  const roleNames = useRoleNames();
  const begin = useApiMutation({ fn: () => api.post<{ secret: string; otpauthUri: string }>('auth/2fa/setup'), success: false, onSuccess: setSetup });
  const enable = useApiMutation({ fn: () => api.post('auth/2fa/enable', { code }), success: t('profile.enabled2fa'), onSuccess: () => { setSetup(null); setCode(''); void reloadUser(); }, onError: fieldErrors });
  const disable = useApiMutation({ fn: () => api.post('auth/2fa/disable', { code }), success: t('profile.disabled2fa'), onSuccess: () => { setCode(''); void reloadUser(); }, onError: fieldErrors });
  useEffect(() => {
    if (setup?.otpauthUri) void QRCode.toDataURL(setup.otpauthUri, { width: 200, margin: 1, color: { dark: '#1e1b4b', light: '#ffffff' } }).then(setQr);
    else setQr('');
  }, [setup]);
  if (!user) return null;
  const pwErr = {
    current: serverErr.currentPassword || (touched && !pw.currentPassword ? t('validation.required') : undefined),
    next: serverErr.newPassword || (touched && !strong(pw.newPassword) ? t('users.passwordRule') : undefined),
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
            { label: t('profile.roles'), value: <div className="flex flex-wrap gap-1">{user.roles.map((r) => <Badge key={r} tone="brand">{roleNames(r)}</Badge>)}</div> },
            { label: t('profile.dataScope'), value: enumLabel('dataScope', user.dataScope) },
            { label: t('common.language'), value: <LanguageSwitch /> },
            { label: t('profile.permissions'), value: <span className="text-xs text-slate-500">{user.permissions.length}</span> },
          ]} />
        </Card>
        <Card title={t('profile.changePassword')}>
          <form className="space-y-3" onSubmit={(e) => { e.preventDefault(); setTouched(true); if (!pwErr.current && strong(pw.newPassword) && pw.confirm === pw.newPassword && pw.currentPassword) change.mutate(); }}>
            <Field label={t('profile.currentPassword')} required error={pwErr.current}><Input type="password" autoComplete="current-password" value={pw.currentPassword} invalid={!!pwErr.current} onChange={(e) => setPwField('currentPassword', e.target.value)} /></Field>
            <Field label={t('profile.newPassword')} required error={pwErr.next}><Input type="password" autoComplete="new-password" value={pw.newPassword} invalid={!!pwErr.next} onChange={(e) => setPwField('newPassword', e.target.value)} /></Field>
            <Field label={t('profile.confirmPassword')} required error={pwErr.confirm}><Input type="password" autoComplete="new-password" value={pw.confirm} onChange={(e) => setPwField('confirm', e.target.value)} /></Field>
            <Button type="submit" loading={change.isPending}>{t('common.save')}</Button>
          </form>
        </Card>
        <Card title={<span className="flex items-center gap-2">{t('profile.twoFactor')}<BoolBadge value={user.twoFactorEnabled} yes={t('profile.twoFactorOn')} no={t('profile.twoFactorOff')} /></span>}>
          {user.twoFactorEnabled ? (
            <div className="space-y-3">
              <Field label={t('profile.code')} error={serverErr.code || undefined}><Input inputMode="numeric" maxLength={6} value={code} invalid={!!serverErr.code} onChange={(e) => { setCode(e.target.value.replace(/\D/g, '')); setServerErr((x) => ({ ...x, code: '' })); }} /></Field>
              <Button variant="danger" disabled={!codeOk} loading={disable.isPending} onClick={() => disable.mutate()}>{t('profile.disable2fa')}</Button>
            </div>
          ) : !setup ? (
            <Button loading={begin.isPending} onClick={() => begin.mutate()}>{t('profile.setup2fa')}</Button>
          ) : (
            <div className="space-y-3">
              <p className="text-sm text-slate-600">{t('profile.scanQr')}</p>
              {qr && <img src={qr} alt="QR" className="h-48 w-48 rounded border border-slate-200" data-testid="totp-qr" />}
              <div className="text-xs text-slate-500">{t('profile.secret')}: <code className="break-all font-mono text-slate-800">{setup.secret}</code></div>
              <Field label={t('profile.code')} error={serverErr.code || undefined}><Input inputMode="numeric" maxLength={6} value={code} invalid={!!serverErr.code} onChange={(e) => { setCode(e.target.value.replace(/\D/g, '')); setServerErr((x) => ({ ...x, code: '' })); }} /></Field>
              <div className="flex gap-2"><Button variant="secondary" onClick={() => setSetup(null)}>{t('common.cancel')}</Button><Button disabled={!codeOk} loading={enable.isPending} onClick={() => enable.mutate()}>{t('profile.enable2fa')}</Button></div>
            </div>
          )}
        </Card>
        {user.userType === 'CUSTOMER' && <PortalPhoneCard />}
      </div>
      <MySessionsCard />
    </div>
  );
}
