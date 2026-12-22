import { FormDto } from 'api';
import { UiBadgeTone } from 'ui';

/** API віддає числа як `number | string` (int64); для відображення й порівнянь. */
export const num = (v: number | string | null | undefined): number => (v == null ? 0 : Number(v));

export const CASE_STATUS_TONE: Record<string, UiBadgeTone> = {
  preboarding: 'accent', probation: 'accent', extended: 'warn', completed: 'ok', terminated: 'bad', cancelled: 'neutral',
};
export const TASK_STATUS_TONE: Record<string, UiBadgeTone> = {
  pending_approval: 'warn', open: 'accent', done: 'ok', not_needed: 'neutral', rejected: 'bad', cancelled: 'neutral',
};
export const CHECKPOINT_TONE: Record<string, UiBadgeTone> = { scheduled: 'neutral', due: 'accent', done: 'ok', missed: 'bad' };

/** Справа відкрита (можна змінювати): до виходу, випробувальний термін, продовжений. */
export const ACTIVE_CASE = ['preboarding', 'probation', 'extended'];

/** Анкета вже має своє питання «Коментар» — друге таке саме поле не показуємо. */
export const asksComment = (f: FormDto): boolean => f.questions.some((q) => q.key === 'comment');

export function initials(name: string): string {
  return name.split(/\s+/).filter(Boolean).slice(0, 2).map((p) => p[0]?.toUpperCase()).join('');
}

/** Київська «сьогодні» як `YYYY-MM-DD` (для порівняння з DateOnly з API). */
export function kyivToday(now: Date = new Date()): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(now);
}

/** `HH:mm:ss` → `HH:mm`. */
export const shortTime = (t: string | null | undefined): string => (t ? t.slice(0, 5) : '');

export const trimOrNull = (v: string | null | undefined): string | null => {
  const t = (v ?? '').trim();
  return t === '' ? null : t;
};

/** Спільні стилі карток і сіток екранів адаптації. */
export const ONBOARDING_STYLES = `
  .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
  .card h2 { font-size: 14px; font-weight: 600; margin: 0; }
  .card h3 { font-size: 12px; font-weight: 600; color: var(--ui-mute); margin: 0; }
  .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
  .grow { flex: 1; }
  .stack { display: flex; flex-direction: column; gap: 10px; }
  .chip { font-size: 11px; background: var(--ui-bg-3); border-radius: 999px; padding: 1px 8px; white-space: nowrap; }
  dl { display: grid; grid-template-columns: 160px 1fr; gap: 8px 12px; margin: 0; }
  dt { color: var(--ui-mute); } dd { margin: 0; }
  .grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; align-items: start; }
  .tabs { display: flex; gap: 4px; border-bottom: 1px solid var(--ui-line); margin: 16px 0 12px; }
  .tab { border: 0; background: none; padding: 8px 12px; font: 500 13px var(--ui-sans); color: var(--ui-ink-2); cursor: pointer; border-bottom: 2px solid transparent; margin-bottom: -1px; }
  .tab[aria-selected='true'] { color: var(--ui-ink); border-bottom-color: var(--ui-acc); }
  .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
  .notice { border: 1px solid var(--ui-line); background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 12px; font-size: 13px; display: flex; gap: 8px; align-items: center; }
  .notice.warn { border-color: var(--ui-warn); }
  .filters { display: flex; gap: 12px; align-items: flex-end; flex-wrap: wrap; margin-bottom: 12px; }
  .filters ui-form-field { min-width: 170px; }
`;
