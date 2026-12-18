import { useState } from 'react';
import { Navigate, useLocation, useNavigate } from 'react-router-dom';
import { useForm } from 'react-hook-form';
import { z } from 'zod';
import { zodResolver } from '@hookform/resolvers/zod';
import { ShieldCheck } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '@/lib/auth';
import { ApiError } from '@/lib/api';
import { errorMessage } from '@/lib/errors';
import { Button } from '@/components/ui/Button';
import { Field, Input } from '@/components/ui/form';
import { LanguageSwitch } from '@/components/layout/LanguageSwitch';

const schema = z.object({ email: z.string().trim().email(), password: z.string().min(1), totpCode: z.string().optional() });
type FormValues = z.infer<typeof schema>;

export default function LoginPage() {
  const { t } = useTranslation();
  const { user, login } = useAuth();
  const nav = useNavigate();
  const loc = useLocation();
  const [step, setStep] = useState<'credentials' | '2fa'>('credentials');
  const [error, setError] = useState<string | null>(null);
  const form = useForm<FormValues>({ resolver: zodResolver(schema), defaultValues: { email: '', password: '', totpCode: '' } });
  const from = (loc.state as { from?: string } | null)?.from ?? '/';
  if (user) return <Navigate to={from} replace />;

  const submit = form.handleSubmit(async (v) => {
    setError(null);
    if (step === '2fa' && !/^\d{6}$/.test(v.totpCode ?? '')) {
      form.setError('totpCode', { message: t('validation.invalid') });
      return;
    }
    try {
      const res = await login(v.email, v.password, step === '2fa' ? v.totpCode : undefined);
      if (res.requiresTwoFactor) setStep('2fa');
      else nav(from, { replace: true });
    } catch (e) {
      setError(e instanceof ApiError && (e.status === 400 || e.status === 401) ? (e.message && !e.message.startsWith('HTTP') ? e.message : t('auth.invalid')) : errorMessage(e));
    }
  });

  const err = form.formState.errors;
  return (
    <div className="flex min-h-screen">
      <div className="hidden w-1/2 flex-col justify-between bg-gradient-to-br from-brand-950 via-brand-900 to-brand-800 p-12 text-white lg:flex">
        <div className="flex items-center gap-2">
          <img src="/favicon.svg" alt="" className="h-9 w-9" />
          <span className="text-lg font-semibold">{t('app.name')}</span>
        </div>
        <div>
          <h2 className="text-3xl font-semibold leading-tight">{t('app.tagline')}</h2>
          <p className="mt-3 max-w-md text-brand-200">{t('auth.subtitle')}</p>
        </div>
        <div className="h-1 w-16 rounded bg-accent-500" />
      </div>
      <div className="flex flex-1 flex-col">
        <div className="flex justify-end p-4"><LanguageSwitch /></div>
        <div className="flex flex-1 items-center justify-center px-4 pb-16">
          <form onSubmit={submit} className="w-full max-w-sm space-y-4" noValidate data-testid="login-form">
            <div className="mb-6">
              <div className="mb-4 flex items-center gap-2 lg:hidden">
                <img src="/favicon.svg" alt="" className="h-8 w-8" />
                <span className="font-semibold text-brand-900">{t('app.name')}</span>
              </div>
              <h1 className="text-2xl font-semibold text-slate-900">{step === '2fa' ? t('auth.twoFactorCode') : t('auth.welcome')}</h1>
              <p className="mt-1 text-sm text-slate-500">{step === '2fa' ? t('auth.twoFactorHint') : t('auth.subtitle')}</p>
            </div>
            {error && <div role="alert" className="rounded-md border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700">{error}</div>}
            {step === 'credentials' ? (
              <>
                <Field label={t('auth.email')} error={err.email?.message} htmlFor="email">
                  <Input id="email" type="email" autoComplete="username" autoFocus {...form.register('email')} invalid={!!err.email} />
                </Field>
                <Field label={t('auth.password')} error={err.password?.message} htmlFor="password">
                  <Input id="password" type="password" autoComplete="current-password" {...form.register('password')} invalid={!!err.password} />
                </Field>
              </>
            ) : (
              <Field label={t('auth.twoFactorCode')} error={err.totpCode?.message} htmlFor="totp">
                <div className="relative">
                  <ShieldCheck className="pointer-events-none absolute left-2.5 top-2 h-4 w-4 text-slate-400" />
                  <Input id="totp" inputMode="numeric" autoComplete="one-time-code" maxLength={6} autoFocus className="pl-8 tracking-[0.3em]" {...form.register('totpCode')} />
                </div>
              </Field>
            )}
            <Button type="submit" className="w-full" loading={form.formState.isSubmitting}>
              {form.formState.isSubmitting ? t('auth.signingIn') : step === '2fa' ? t('auth.verify') : t('auth.login')}
            </Button>
            {step === '2fa' && (
              <button type="button" className="w-full text-center text-sm text-brand-700 hover:underline" onClick={() => { setStep('credentials'); form.setValue('totpCode', ''); }}>
                {t('auth.backToLogin')}
              </button>
            )}
          </form>
        </div>
      </div>
    </div>
  );
}
