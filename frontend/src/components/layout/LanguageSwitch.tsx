import { useTranslation } from 'react-i18next';
import { Languages } from 'lucide-react';
import { useAuth } from '@/lib/auth';
import { errorMessage } from '@/lib/errors';
import { useToast } from '@/lib/toast';
import { LANG_KEY, type Lang } from '@/i18n';
import i18n from '@/i18n';

export function LanguageSwitch({ dark }: { dark?: boolean }) {
  const { t, i18n: inst } = useTranslation();
  const auth = useAuth();
  const toast = useToast();
  const change = async (lang: Lang) => {
    try {
      if (auth.user) await auth.setLanguage(lang);
      else {
        localStorage.setItem(LANG_KEY, lang);
        await i18n.changeLanguage(lang);
      }
    } catch (e) {
      toast.error(errorMessage(e));
    }
  };
  return (
    <label className={`flex items-center gap-1 text-sm ${dark ? 'text-slate-200' : 'text-slate-600'}`}>
      <Languages className="h-4 w-4" />
      <span className="sr-only">{t('common.language')}</span>
      <select
        aria-label={t('common.language')}
        className="rounded-md border-0 bg-transparent py-1 pl-1 pr-6 text-sm focus:ring-1 focus:ring-brand-400"
        value={inst.language === 'en' ? 'en' : 'vi'}
        onChange={(e) => void change(e.target.value as Lang)}
      >
        <option value="vi">{t('enums.language.vi')}</option>
        <option value="en">{t('enums.language.en')}</option>
      </select>
    </label>
  );
}
