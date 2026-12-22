import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { TranslocoService } from '@jsverse/transloco';
import { UiBadgeTone, UiToastService } from 'ui';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { PERMISSIONS } from '../../core/permissions';

/** API віддає числа як `number | string` (int64); для відображення й порівнянь. */
export const num = (v: number | string | null | undefined): number => (v == null ? 0 : Number(v));

/** Запит без toast: помилку (404 — модуль вимкнено) показує сам екран. */
export const quiet = (): HttpContext => new HttpContext().set(SILENT_ERRORS, true);

/**
 * Помилка тихого запиту (з `quiet()`) — той самий toast, що й у перехоплювачі: `title` і `detail` ProblemDetails,
 * інакше текст за кодом (0 — немає зв'язку, 403, 404). 409 і 401 обробляє викликач / перехоплювач.
 */
export function showProblem(toast: UiToastService, i18n: TranslocoService, e: unknown): void {
  if (!(e instanceof HttpErrorResponse)) return;
  const body = e.error as { title?: string; detail?: string } | null;
  const key = e.status === 0 ? 'errors.network' : e.status === 403 ? 'errors.forbidden' : e.status === 404 ? 'errors.notFound' : 'errors.generic';
  toast.error(body?.title || i18n.translate(key), body?.detail);
}

/** Відмова через перевірку окладу C&B (409 `pay_review_…`): стан запиту не застарів, тож показуємо пояснення сервера, а не «запит змінився». */
export const isPayReviewProblem = (e: unknown): boolean =>
  e instanceof HttpErrorResponse && String((e.error as { code?: string } | null)?.code ?? '').startsWith('pay_review_');

export const REQUEST_STATUSES = ['draft', 'submitted', 'in_approval', 'approved', 'rejected', 'done', 'cancelled'] as const;
export const REQUEST_STATUS_TONE: Record<string, UiBadgeTone> = {
  draft: 'neutral', submitted: 'accent', in_approval: 'warn', approved: 'ok', rejected: 'bad', done: 'ok', cancelled: 'neutral',
};
/** Запит ще не закрито (можна коментувати й скасовувати). */
export const REQUEST_OPEN = ['submitted', 'in_approval', 'approved'];

/** Дозволи, з якими користувач бачить вкладку «Черга» (вирішує чи виконує запити). */
export const HANDLER_PERMISSIONS = [
  PERMISSIONS.hrRequestHandle, PERMISSIONS.hrRequestDecide, PERMISSIONS.hrRequestDecidePay, PERMISSIONS.hrRequestDecideDevelopment,
] as const;

export type FieldKind = 'text' | 'textarea' | 'money' | 'percent' | 'date' | 'select' | 'department' | 'person';

export interface FieldDef {
  key: string;
  kind: FieldKind;
  required?: boolean;
  options?: readonly string[];
  /** Конфіденційне поле (сума, причина): на екрані позначається, у логах і подіях його немає. */
  sensitive?: boolean;
  max?: number;
}

export const ALLOWANCE_KINDS = ['combination', 'extended_duties', 'acting', 'one_time_bonus', 'other'] as const;
export const TRAINING_FORMATS = ['external', 'internal', 'online'] as const;
export const READINESS = ['ready_now', 'one_year', 'over_one_year'] as const;
export const INITIATIVES = ['employee', 'employer', 'mutual'] as const;
export const TOPICS = ['documents', 'schedule', 'org_structure', 'consultation', 'other'] as const;

/** Поля форми кожного виду (дзеркало `RequestForms` на бекенді; повну валідацію робить сервер). */
export const REQUEST_FIELDS: Record<string, readonly FieldDef[]> = {
  transfer: [
    { key: 'targetDepartmentId', kind: 'department', required: true },
    { key: 'targetPositionText', kind: 'text', required: true, max: 2000 },
    { key: 'effectiveDate', kind: 'date', required: true },
    { key: 'newSalary', kind: 'money', sensitive: true },
    { key: 'temporaryUntil', kind: 'date' },
    { key: 'justification', kind: 'textarea', required: true, sensitive: true },
  ],
  salary_change: [
    { key: 'newSalary', kind: 'money', required: true, sensitive: true },
    { key: 'effectiveDate', kind: 'date', required: true },
    { key: 'justification', kind: 'textarea', required: true, sensitive: true },
  ],
  allowance: [
    { key: 'kind', kind: 'select', required: true, options: ALLOWANCE_KINDS },
    { key: 'amount', kind: 'money', sensitive: true },
    { key: 'percent', kind: 'percent', sensitive: true },
    { key: 'periodFrom', kind: 'date', required: true },
    { key: 'periodTo', kind: 'date' },
    { key: 'justification', kind: 'textarea', required: true, sensitive: true },
  ],
  training: [
    { key: 'program', kind: 'text', required: true, max: 300 },
    { key: 'provider', kind: 'text', max: 200 },
    { key: 'format', kind: 'select', required: true, options: TRAINING_FORMATS },
    { key: 'dateFrom', kind: 'date', required: true },
    { key: 'dateTo', kind: 'date' },
    { key: 'estimatedCost', kind: 'money' },
    { key: 'goal', kind: 'textarea', required: true },
  ],
  reserve: [
    { key: 'targetPositionText', kind: 'text', required: true, max: 2000 },
    { key: 'readiness', kind: 'select', required: true, options: READINESS },
    { key: 'justification', kind: 'textarea', required: true },
  ],
  mentor: [
    { key: 'mentorPersonId', kind: 'person', required: true },
    { key: 'periodFrom', kind: 'date', required: true },
    { key: 'periodTo', kind: 'date' },
    { key: 'goal', kind: 'textarea', required: true },
  ],
  dismissal: [
    { key: 'lastDay', kind: 'date', required: true },
    { key: 'initiative', kind: 'select', required: true, options: INITIATIVES },
    { key: 'comment', kind: 'textarea', sensitive: true },
  ],
  hr_question: [
    { key: 'topic', kind: 'select', required: true, options: TOPICS },
    { key: 'text', kind: 'textarea', required: true },
  ],
};

/** Види, що працюють із трудовими відносинами працівника (потрібен `subjectEmploymentId`). */
export const EMPLOYMENT_TYPES = ['transfer', 'salary_change', 'allowance', 'dismissal'];

/** Ключ `uk.json` для переліку значень поля-списку. */
export const OPTION_KEYS: Record<string, string> = {
  kind: 'allowanceKinds', format: 'trainingFormats', readiness: 'readiness', initiative: 'initiatives', topic: 'topics',
};

const moneyFmt = new Intl.NumberFormat('uk-UA', { style: 'currency', currency: 'UAH', minimumFractionDigits: 2, maximumFractionDigits: 2 });

/** `12 345,00 грн`. */
export function formatMoney(v: number | string | null | undefined): string {
  return v == null || v === '' ? '' : moneyFmt.format(Number(v)).replace('UAH', 'грн').replace('₴', 'грн');
}

/** Значення поля з порожніх рядків — `null` (JSON форми не несе порожніх рядків). */
export function cleanForm(def: readonly FieldDef[], values: Record<string, unknown>): Record<string, unknown> {
  const out: Record<string, unknown> = {};
  for (const f of def) {
    const v = values[f.key];
    if (v === undefined || v === null || (typeof v === 'string' && v.trim() === '')) continue;
    out[f.key] = typeof v === 'string' ? v.trim() : v;
  }
  return out;
}

/** Клієнтська перевірка обов'язкових полів і правила «сума або відсоток»; решту перевіряє сервер (422). */
export function missingFields(type: string, values: Record<string, unknown>): string[] {
  const def = REQUEST_FIELDS[type] ?? [];
  const clean = cleanForm(def, values);
  const missing = def.filter((f) => f.required && clean[f.key] === undefined).map((f) => f.key);
  if (type === 'allowance') {
    const both = clean['amount'] !== undefined && clean['percent'] !== undefined;
    const none = clean['amount'] === undefined && clean['percent'] === undefined;
    if (both || none) missing.push('amount');
  }
  return missing;
}

/** Спільні стилі екранів запитів. */
export const HR_STYLES = `
  .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; min-width: 0; }
  .card h2 { font-size: 14px; font-weight: 600; margin: 0; }
  .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
  .grow { flex: 1; }
  .stack { display: flex; flex-direction: column; gap: 10px; }
  .chip { font-size: 11px; background: var(--ui-bg-3); border-radius: 999px; padding: 1px 8px; white-space: nowrap; }
  .chip.warn { background: var(--ui-warn-2); color: var(--ui-warn); }
  .chip.bad { background: var(--ui-bad-2, var(--ui-warn-2)); color: var(--ui-bad, var(--ui-warn)); }
  dl { display: grid; grid-template-columns: 190px 1fr; gap: 8px 12px; margin: 0; }
  dt { color: var(--ui-mute); } dd { margin: 0; overflow-wrap: anywhere; white-space: pre-wrap; }
  .tabs { display: flex; gap: 4px; border-bottom: 1px solid var(--ui-line); margin: 0 0 14px; }
  .tab { border: 0; background: none; padding: 8px 12px; font: 500 13px var(--ui-sans); color: var(--ui-ink-2); cursor: pointer; border-bottom: 2px solid transparent; margin-bottom: -1px; }
  .tab[aria-selected='true'] { color: var(--ui-ink); border-bottom-color: var(--ui-acc); }
  .notice { border: 1px solid var(--ui-line); background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 12px; font-size: 13px; display: flex; gap: 8px; align-items: center; }
  .notice.warn { border-color: var(--ui-warn); }
  .filters { display: flex; gap: 12px; align-items: flex-end; flex-wrap: wrap; margin-bottom: 12px; }
  .filters ui-form-field { min-width: 170px; }
  .mute { color: var(--ui-mute); }
  .small { font-size: 12px; }
`;
