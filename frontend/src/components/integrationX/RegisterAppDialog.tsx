import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useTranslation } from 'react-i18next';
import { api } from '@/lib/api';
import { ProductLines } from '@/lib/codes';
import { useApiMutation } from '@/lib/hooks';
import {
  IntegrationScopeCodes, emptyRegisterForm, registerPayload, validateRegisterForm, type Credentials, type RegisterForm,
} from '@/lib/integrationX';
import { Button } from '@/components/ui/Button';
import { Checkbox, EnumSelect, Field, Input, Textarea } from '@/components/ui/form';
import { Modal } from '@/components/ui/Modal';
import { SecretRevealDialog } from '@/components/shared/SecretReveal';
import { CodeChecklist } from './CodeChecklist';

interface Created { application: { id: number; name: string }; credentials: Credentials }

/** Registers a new integration application (website / partner). The API key and HMAC secret are shown once. */
export function RegisterAppDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const nav = useNavigate();
  const [f, setF] = useState<RegisterForm>(emptyRegisterForm);
  const [touched, setTouched] = useState(false);
  const [created, setCreated] = useState<Created | null>(null);
  useEffect(() => { if (open) { setF(emptyRegisterForm()); setTouched(false); } }, [open]);
  const errors = validateRegisterForm(f);
  const err = (k: keyof RegisterForm) => {
    if (!touched || !errors[k]) return undefined;
    return errors[k] === 'required' ? t('validation.required') : errors[k] === 'range' ? t('integrationX.register.rangeError') : t('validation.invalid');
  };
  const save = useApiMutation({
    fn: () => api.post<Created>('integration/applications', registerPayload(f)),
    invalidate: [['integration/applications']],
    success: t('integrationX.register.done'),
    onSuccess: (r) => { onClose(); setCreated(r); },
  });
  const set = (patch: Partial<RegisterForm>) => setF((x) => ({ ...x, ...patch }));
  return (
    <>
      <Modal open={open} onClose={onClose} size="lg" title={t('integrationX.register.title')}
        footer={<><Button variant="secondary" onClick={onClose}>{t('common.cancel')}</Button>
          <Button loading={save.isPending} onClick={() => { setTouched(true); if (Object.keys(errors).length === 0) save.mutate(); }}>{t('integrationX.register.submit')}</Button></>}>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Field label={t('integrationX.register.code')} required hint={t('integrationX.register.codeHint')} error={err('code')}>
            <Input aria-label={t('integrationX.register.code')} value={f.code} maxLength={50} onChange={(e) => set({ code: e.target.value.toLowerCase() })} />
          </Field>
          <Field label={t('common.name')} required error={err('name')}>
            <Input aria-label={t('common.name')} value={f.name} maxLength={200} onChange={(e) => set({ name: e.target.value })} />
          </Field>
          <Field label={t('integration.website')} error={err('website')}>
            <Input aria-label={t('integration.website')} value={f.website} placeholder="https://" onChange={(e) => set({ website: e.target.value })} />
          </Field>
          <Field label={t('integration.productLine')}>
            <EnumSelect group="productLine" codes={ProductLines} placeholder={t('common.select')} value={f.productLine} onChange={(e) => set({ productLine: e.target.value })} />
          </Field>
          <Field label={t('integrationX.description')} className="sm:col-span-2" error={err('description')}>
            <Textarea value={f.description} maxLength={1000} onChange={(e) => set({ description: e.target.value })} />
          </Field>
          <Field label={t('integrationX.scopesLabel')} required className="sm:col-span-2" error={err('scopes')}>
            <CodeChecklist kind="scopes" codes={IntegrationScopeCodes} value={f.scopes} onChange={(scopes) => set({ scopes })} />
          </Field>
          <Field label={t('integration.ipAllowlist')} className="sm:col-span-2" error={err('ipAllowlist')}>
            <Input aria-label={t('integration.ipAllowlist')} value={f.ipAllowlist} placeholder="203.0.113.10, 198.51.100.0/24" onChange={(e) => set({ ipAllowlist: e.target.value })} />
          </Field>
          <Field label={t('integration.rateLimit')} error={err('rateLimitPerMinute')}>
            <Input aria-label={t('integration.rateLimit')} type="number" min={1} max={6000} value={f.rateLimitPerMinute} onChange={(e) => set({ rateLimitPerMinute: e.target.value })} />
          </Field>
          <div className="flex items-end pb-2">
            <Checkbox label={t('integration.requireSignature')} checked={f.requireSignature} onChange={(e) => set({ requireSignature: e.target.checked })} />
          </div>
        </div>
      </Modal>
      <SecretRevealDialog open={!!created} title={t('integrationX.register.credentials')}
        onClose={() => { const id = created?.application.id; setCreated(null); if (id) nav(`/integration/applications/${id}`); }}
        secrets={created ? [
          { label: t('integration.apiKey'), value: created.credentials.apiKey },
          { label: t('integration.hmacSecret'), value: created.credentials.hmacSecret },
        ] : []} />
    </>
  );
}
