import { Component, type ErrorInfo, type ReactNode } from 'react';
import { AlertTriangle } from 'lucide-react';
import i18n from '@/i18n';

interface Props {
  children: ReactNode;
  /** When this value changes (e.g. the route), a caught error is cleared so the next page renders normally. */
  resetKey?: string;
  /** Full-page variant (used above the router); otherwise the panel fills the content area. */
  fullPage?: boolean;
}
interface State { error: Error | null; resetKey?: string }

/**
 * Catches render errors below it and shows a friendly panel instead of a white page.
 * Texts come from i18n directly because this may sit above the translation-aware tree.
 */
export class ErrorBoundary extends Component<Props, State> {
  state: State = { error: null, resetKey: this.props.resetKey };

  static getDerivedStateFromError(error: Error): Partial<State> {
    return { error };
  }

  static getDerivedStateFromProps(props: Props, state: State): Partial<State> | null {
    if (props.resetKey !== state.resetKey) return { error: null, resetKey: props.resetKey };
    return null;
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error('Render error', error, info.componentStack);
  }

  render() {
    const { error } = this.state;
    if (!error) return this.props.children;
    const t = i18n.t.bind(i18n);
    return (
      <div className={this.props.fullPage ? 'flex min-h-screen items-center justify-center bg-slate-50 p-6' : 'flex items-center justify-center py-16'}>
        <div role="alert" data-testid="error-boundary" className="w-full max-w-lg rounded-xl border border-red-200 bg-white p-6 text-center shadow-sm">
          <AlertTriangle className="mx-auto h-10 w-10 text-red-400" />
          <h1 className="mt-3 text-lg font-semibold text-slate-900">{t('errors.boundaryTitle')}</h1>
          <p className="mt-1 text-sm text-slate-600">{t('errors.boundaryText')}</p>
          <details className="mt-3 text-left text-xs text-slate-500">
            <summary className="cursor-pointer">{t('errors.boundaryDetails')}</summary>
            <pre className="mt-2 max-h-40 overflow-auto whitespace-pre-wrap rounded bg-slate-50 p-2 font-mono">{error.message}</pre>
          </details>
          <div className="mt-4 flex justify-center gap-2">
            <button type="button" className="rounded-md border border-slate-300 bg-white px-3 py-1.5 text-sm font-medium text-slate-700 hover:bg-slate-50" onClick={() => { window.location.href = '/'; }}>
              {t('auth.goHome')}
            </button>
            <button type="button" className="rounded-md bg-brand-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-brand-700" onClick={() => window.location.reload()}>
              {t('errors.reload')}
            </button>
          </div>
        </div>
      </div>
    );
  }
}
