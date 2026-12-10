import { HttpContext } from '@angular/common/http';
import { UiBadgeTone } from 'ui';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';
import { PERMISSIONS } from '../../core/permissions';

/** API віддає числа як `number | string` (int64); для відображення й порівнянь. */
export const num = (v: number | string | null | undefined): number => (v == null ? 0 : Number(v));

/** Запит без toast: помилку (404 — функцію вимкнено, 409 — звіт) показує сам екран. */
export const quiet = (): HttpContext => new HttpContext().set(SILENT_ERRORS, true);

/** Дозволи, з якими користувач бачить екран «Строки і контроль даних». */
export const CONTROL_PERMISSIONS = [PERMISSIONS.deadlineHandle, PERMISSIONS.dataCheckHandle, PERMISSIONS.dataCheckPay] as const;

export const DEADLINE_KINDS = [
  'contract_end', 'probation_end', 'temporary_allowance_end', 'combination_end', 'acting_end', 'temporary_transfer_end', 'maternity_leave_end',
] as const;
export const TASK_STATUSES = ['open', 'done', 'dismissed', 'auto_closed'] as const;
export const STAGES = ['task', 'documents', 'submitted'] as const;

export const TASK_TONE: Record<string, UiBadgeTone> = { open: 'warn', done: 'ok', dismissed: 'neutral', auto_closed: 'neutral' };
export const DEADLINE_TONE: Record<string, UiBadgeTone> = { active: 'accent', expired: 'bad', closed: 'neutral', superseded: 'neutral' };

/** Кроки строків трудових відносин, які показуємо завжди (прототип: «30 · 14 · 7»). */
export const DEFAULT_THRESHOLDS = [30, 14, 7] as const;

export interface StepLike { threshold: number | string; status: string; audiences: readonly string[] }

/** Стан порога для чипа: `sent` / `skipped` / `pending`. */
export function stepState(steps: readonly StepLike[], threshold: number): 'sent' | 'skipped' | 'pending' {
  const s = steps.find((x) => num(x.threshold) === threshold);
  return s ? (s.status === 'sent' ? 'sent' : 'skipped') : 'pending';
}

/** Пороги для відображення: типові плюс усі, що вже спрацювали, за спаданням. */
export function thresholdsOf(steps: readonly StepLike[], base: readonly number[] = DEFAULT_THRESHOLDS): number[] {
  return [...new Set([...base, ...steps.map((s) => num(s.threshold))])].sort((a, b) => b - a);
}

/** Тон чипа «за N днів»: прострочено — bad, ≤ 7 — warn. */
export function daysTone(days: number): UiBadgeTone {
  return days < 0 ? 'bad' : days <= 7 ? 'warn' : 'neutral';
}

/** Спільні стилі екранів контролю й військового обліку. */
export const CONTROL_STYLES = `
  .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; min-width: 0; }
  .card h2 { font-size: 14px; font-weight: 600; margin: 0; }
  .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
  .grow { flex: 1; }
  .chip { font-size: 11px; background: var(--ui-bg-3); border-radius: 999px; padding: 1px 8px; white-space: nowrap; display: inline-block; }
  .chip.ok { background: var(--ui-ok-2, var(--ui-bg-3)); color: var(--ui-ok, var(--ui-ink)); }
  .chip.warn { background: var(--ui-warn-2); color: var(--ui-warn); }
  .chip.bad { background: var(--ui-bad-2, var(--ui-warn-2)); color: var(--ui-bad, var(--ui-warn)); }
  .chip.pending { background: transparent; border: 1px dashed var(--ui-line); color: var(--ui-mute); }
  .chips { display: flex; gap: 4px; flex-wrap: wrap; }
  dl { display: grid; grid-template-columns: 200px 1fr; gap: 8px 12px; margin: 0; }
  dt { color: var(--ui-mute); } dd { margin: 0; overflow-wrap: anywhere; }
  .tabs { display: flex; gap: 4px; border-bottom: 1px solid var(--ui-line); margin: 0 0 14px; }
  .tab { border: 0; background: none; padding: 8px 12px; font: 500 13px var(--ui-sans); color: var(--ui-ink-2); cursor: pointer; border-bottom: 2px solid transparent; margin-bottom: -1px; }
  .tab[aria-selected='true'] { color: var(--ui-ink); border-bottom-color: var(--ui-acc); }
  .notice { border: 1px solid var(--ui-line); background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 12px; font-size: 13px; display: flex; gap: 8px; align-items: center; }
  .notice.warn { border-color: var(--ui-warn); background: var(--ui-warn-2); }
  .filters { display: flex; gap: 12px; align-items: flex-end; flex-wrap: wrap; margin-bottom: 12px; }
  .filters ui-form-field { min-width: 170px; }
  .tiles { display: grid; grid-template-columns: repeat(auto-fit, minmax(190px, 1fr)); gap: 12px; margin-bottom: 16px; }
  .tile { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 12px 14px; display: flex; flex-direction: column; gap: 2px; }
  .tile .n { font-size: 24px; font-weight: 600; font-variant-numeric: tabular-nums; }
  .tile .l { font-size: 12px; color: var(--ui-mute); }
  .tile .s { font-size: 12px; color: var(--ui-ink-2); }
  .mute { color: var(--ui-mute); }
  .small { font-size: 12px; }
  .stack { display: flex; flex-direction: column; gap: 12px; }
  .head { display: flex; align-items: center; gap: 12px; margin-bottom: 12px; }
  .crumbs { font-size: 12px; color: var(--ui-mute); }
  h1 { font-size: 20px; margin: 2px 0; }
  .sub { margin: 0; color: var(--ui-ink-2); font-size: 13px; }
  .grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; align-items: start; margin-bottom: 16px; }
  .timeline { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; }
  .timeline li { display: flex; gap: 10px; align-items: baseline; }
  .timeline time { color: var(--ui-mute); font-size: 12px; min-width: 120px; }
`;
