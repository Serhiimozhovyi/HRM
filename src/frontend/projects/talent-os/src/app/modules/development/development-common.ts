import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { UiBadgeTone } from 'ui';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { CONTROL_STYLES } from '../hr-control/control-common';

/** API віддає числа як `number | string` (int64); для відображення й порівнянь. */
export const num = (v: number | string | null | undefined): number => (v == null ? 0 : Number(v));

/** Запит без toast: помилку (404 — функцію вимкнено, 409 — звіт чи конфлікт) показує сам екран. */
export const quiet = (): HttpContext => new HttpContext().set(SILENT_ERRORS, true);

/** Напрями й формати курсів (БВ-7); значення збігаються з бекендом. */
export const DIRECTIONS = ['hard', 'soft', 'safety', 'ecology', 'quality', 'other'] as const;
export const FORMATS = ['online', 'classroom', 'webinar', 'external'] as const;
export const ASSIGNMENT_STATUSES = ['assigned', 'in_progress', 'completed', 'cancelled'] as const;
export const ASSIGNMENT_SOURCES = ['manual', 'bulk', 'team', 'hr_request'] as const;

/** Статус призначення на екрані: `overdue` рахує сервер (`displayStatus`). */
export const STATUS_TONE: Record<string, UiBadgeTone> = {
  assigned: 'accent', in_progress: 'warn', completed: 'ok', overdue: 'bad', cancelled: 'neutral',
};

/** Поле `YYYY-MM-DD` з `<input type="date">` → значення для API (порожнє — `null`). */
export const dateOrNull = (v: string): string | null => (v ? v : null);

/** Число з поля вводу (кома чи крапка); порожнє — `null`, нечислове — `NaN`. */
export function numberOrNull(v: string): number | null {
  const t = v.trim().replace(',', '.');
  return t === '' ? null : Number(t);
}

/** Години: «4 год» (ціле) або «1,5 год». */
export function hoursLabel(v: number | string | null | undefined): string {
  if (v == null) return '—';
  const n = Number(v);
  return `${Number.isInteger(n) ? n : n.toLocaleString('uk-UA', { maximumFractionDigits: 2 })} год`;
}

/** Код і повідомлення помилки з тіла відповіді (`{ code, message }` або ProblemDetails). */
export function errorCode(e: unknown): string | null {
  return e instanceof HttpErrorResponse ? ((e.error as { code?: string } | null)?.code ?? null) : null;
}

export function errorTitle(e: unknown): string | null {
  if (!(e instanceof HttpErrorResponse)) return null;
  const b = e.error as { title?: string; message?: string } | null;
  return b?.title ?? b?.message ?? null;
}

/** Спільні стилі екранів розвитку: контроль + кілька власних. */
export const DEV_STYLES = `${CONTROL_STYLES}
  table.t { width: 100%; border-collapse: collapse; font-size: 13px; }
  table.t th { text-align: left; font-weight: 500; color: var(--ui-mute); font-size: 12px; padding: 8px 10px; border-bottom: 1px solid var(--ui-line); }
  table.t td { padding: 8px 10px; border-bottom: 1px solid var(--ui-line); vertical-align: top; }
  table.t td.num, table.t th.num { text-align: right; font-variant-numeric: tabular-nums; }
  .group { margin-bottom: 20px; }
  .group h2 { font-size: 14px; font-weight: 600; margin: 0 0 8px; display: flex; gap: 8px; align-items: center; }
  .cards { display: flex; flex-direction: column; gap: 8px; }
  .course { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 12px 14px; display: flex; gap: 12px; align-items: center; }
  .course .body { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 2px; }
  .course .title { font-weight: 600; font-size: 14px; }
  .error { color: var(--ui-bad, var(--ui-warn)); font-size: 12px; margin: 0; }
  .form-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
  .form-grid .wide { grid-column: 1 / -1; }
  input[type='text'], input[type='search'], input[type='date'], input[type='number'], input[type='url'], select, textarea { width: 100%; }
`;
