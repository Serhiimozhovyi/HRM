import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { UiBadgeTone } from 'ui';
import { TranslocoService } from '@jsverse/transloco';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';

/** API віддає числа як `number | string` (int64); для відображення й порівнянь. */
export const num = (v: number | string | null | undefined): number => (v == null ? 0 : Number(v));

/** Запит без toast: помилку показує сам екран (поруч із полем чи діями, через aria-describedby). */
export const quiet = (): HttpContext => new HttpContext().set(SILENT_ERRORS, true);

export const KINDS = ['hire', 'transfer', 'salary_change', 'dismissal'] as const;
export const STEP_CODES = ['prepare', 'onec', 'docnet', 'confirm'] as const;
/** Фільтр статусу журналу: `live` — незавершені (за замовчуванням сервера), `all` — усі. */
export const STATUS_FILTERS = ['live', 'open', 'in_progress', 'awaiting_confirmation', 'done', 'cancelled', 'all'] as const;

export const STATUS_TONE: Record<string, UiBadgeTone> = {
  open: 'accent', in_progress: 'accent', awaiting_confirmation: 'warn', done: 'ok', cancelled: 'neutral',
};
export const STEP_TONE: Record<string, UiBadgeTone> = {
  done: 'ok', active: 'accent', pending: 'neutral', skipped: 'neutral', waiting_adapter: 'warn', failed: 'bad',
};
export const EXCHANGE_TONE: Record<string, UiBadgeTone> = { ok: 'ok', failed: 'bad' };

/** Подія вже не змінюється (кроки не діють). */
export const isClosed = (status: string): boolean => status === 'done' || status === 'cancelled';
/** Крок, що веде до обміну з 1С чи DocNet. */
export const isExchangeStep = (code: string | null | undefined): code is 'onec' | 'docnet' => code === 'onec' || code === 'docnet';

/** Код помилки ProblemDetails (`code`), якщо є. */
export function problemCode(e: unknown): string | null {
  return e instanceof HttpErrorResponse ? ((e.error as { code?: string } | null)?.code ?? null) : null;
}

/** Поле форми, до якого належить помилка сервера (для `aria-invalid` і фокуса). */
export function errorField(code: string | null): 'reference' | 'referenceDate' | 'note' | 'reason' | null {
  switch (code) {
    case 'reference_required': return 'reference';
    case 'note_required': return 'note';
    case 'reason_required': return 'reason';
    default: return null;
  }
}

/** Людський текст помилки: за кодом із довідника, інакше `title` сервера, інакше загальний. */
export function errorText(e: unknown, i18n: TranslocoService): string {
  const code = problemCode(e);
  if (code) {
    const key = `hrEvents.errors.${code}`;
    const t = i18n.translate(key);
    if (t !== key) return t;
  }
  const title = e instanceof HttpErrorResponse ? (e.error as { title?: string } | null)?.title : undefined;
  if (title) return title;
  if (e instanceof HttpErrorResponse && e.status === 0) return i18n.translate('errors.network');
  return i18n.translate('hrEvents.errors.generic');
}

/** Помилка запиту файла приходить як Blob (ProblemDetails у тілі): розбираємо її, щоб дістати `code`. */
export async function readProblem(e: unknown): Promise<unknown> {
  if (e instanceof HttpErrorResponse && e.error instanceof Blob) {
    try {
      return new HttpErrorResponse({ status: e.status, statusText: e.statusText, error: JSON.parse(await e.error.text()) });
    } catch { return new HttpErrorResponse({ status: e.status, statusText: e.statusText, error: null }); }
  }
  return e;
}

/** Ім'я файла із заголовка `Content-Disposition` (`filename*=UTF-8''…` або `filename="…"`). */
export function fileNameFrom(header: string | null, fallback: string): string {
  if (!header) return fallback;
  const star = /filename\*=(?:UTF-8'')?([^;]+)/i.exec(header);
  if (star) { try { return decodeURIComponent(star[1].trim().replace(/^"|"$/g, '')); } catch { /* далі */ } }
  const plain = /filename="?([^";]+)"?/i.exec(header);
  return plain ? plain[1].trim() : fallback;
}

/** `Idempotency-Key` для створення (ADR-0019): новий на кожну спробу форми, той самий — на повтор після збою мережі. */
export function newKey(): string {
  return globalThis.crypto?.randomUUID?.() ?? `${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

/** Сьогодні за Києвом, `YYYY-MM-DD`. */
export function kyivToday(now: Date = new Date()): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(now);
}

/** Спільні стилі екранів кадрових подій. */
export const EVENT_STYLES = `
  .src-link { margin-left: 8px; color: var(--ui-acc); }
  .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
  .grow { flex: 1; }
  .stack { display: flex; flex-direction: column; gap: 10px; }
  .mute { color: var(--ui-mute); }
  .small { font-size: 12px; }
  .mono { font-family: var(--ui-mono); }
  .chip { font-size: 11px; background: var(--ui-bg-3); border-radius: 999px; padding: 1px 8px; white-space: nowrap; display: inline-block; }
  .chip.warn { background: var(--ui-warn-2); color: var(--ui-warn); }
  .chip.bad { background: var(--ui-bad-2, var(--ui-warn-2)); color: var(--ui-bad, var(--ui-warn)); }
  .notice { border: 1px solid var(--ui-line); background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 12px; font-size: 13px; display: flex; flex-direction: column; gap: 6px; align-items: flex-start; }
  .notice.warn { border-color: var(--ui-warn); background: var(--ui-warn-2); }
  .notice.bad { border-color: var(--ui-bad); }
  .notice.ok { border-color: var(--ui-ok); }
  .notice:focus-visible, h2:focus-visible, h1:focus-visible { outline: 2px solid var(--ui-acc); outline-offset: 2px; }
  .err { color: var(--ui-bad); font-size: 12px; margin: 0; }
  dl { display: grid; grid-template-columns: 170px 1fr; gap: 6px 12px; margin: 0; font-size: 13px; }
  dt { color: var(--ui-mute); } dd { margin: 0; overflow-wrap: anywhere; }
  .tabs { display: flex; gap: 4px; border-bottom: 1px solid var(--ui-line); margin: 0 0 4px; }
  .tabs a { padding: 8px 12px; font: 500 13px var(--ui-sans); color: var(--ui-ink-2); border-bottom: 2px solid transparent; margin-bottom: -1px; text-decoration: none; }
  .tabs a[aria-current='page'] { color: var(--ui-ink); border-bottom-color: var(--ui-acc); }
  .steps { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 10px; }
  .steps li { display: flex; gap: 10px; align-items: flex-start; }
  .dot { width: 22px; height: 22px; border-radius: 50%; display: grid; place-items: center; font-size: 12px; background: var(--ui-bg-3); flex: none; }
  .dot.done { background: var(--ui-ok-2, var(--ui-bg-3)); color: var(--ui-ok); }
  .dot.active, .dot.waiting_adapter { background: var(--ui-acc-2); color: var(--ui-acc); }
  .dot.failed { background: var(--ui-bad-2, var(--ui-warn-2)); color: var(--ui-bad); }
  h3 { font-size: 13px; font-weight: 600; margin: 4px 0 0; }
  fieldset { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 10px 12px; margin: 0; display: flex; flex-direction: column; gap: 10px; min-width: 0; }
  legend { font-size: 13px; font-weight: 600; padding: 0 4px; }
  input[aria-invalid='true'], textarea[aria-invalid='true'], select[aria-invalid='true'] { border-color: var(--ui-bad); }
  .tw { overflow-x: auto; }
  table.t { width: 100%; border-collapse: collapse; font-size: 13px; }
  table.t th { text-align: left; font-weight: 500; font-size: 12px; color: var(--ui-mute); padding: 6px 8px; border-bottom: 1px solid var(--ui-line); white-space: nowrap; }
  table.t td { padding: 6px 8px; border-bottom: 1px solid var(--ui-line); vertical-align: top; }
  .hist { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 4px; font-size: 12px; }
`;
