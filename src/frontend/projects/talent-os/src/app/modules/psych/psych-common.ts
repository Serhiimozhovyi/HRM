import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { UiBadgeTone } from 'ui';
import { SILENT_ERRORS } from '../../core/http/error.interceptor';

/** API віддає числа як `number | string`; для відображення й порівнянь. */
export const num = (v: number | string | null | undefined): number => (v == null ? 0 : Number(v));

export const FORMATS = ['in_person', 'online', 'phone'] as const;
export const VETERAN_STAGES = ['demobilization', 'new_employment', 'adaptation', 'consultation'] as const;

export const BOOKING_TONE: Record<string, UiBadgeTone> = {
  booked: 'accent', held: 'ok', no_show: 'warn', cancelled_by_client: 'neutral', cancelled_by_staff: 'neutral',
};
export const CONSULTATION_TONE: Record<string, UiBadgeTone> = { draft: 'warn', final: 'ok' };

/** Запит без toast: помилку (404/503) показує сам екран. */
export const quiet = (): HttpContext => new HttpContext().set(SILENT_ERRORS, true);

/** Код ProblemDetails (`code`) із відповіді; для 503 `psych_unavailable` / `psych_isolation_broken`. */
export function problemCode(e: unknown): string | null {
  return e instanceof HttpErrorResponse ? ((e.error as { code?: string } | null)?.code ?? null) : null;
}

export const isUnavailable = (e: unknown): boolean => e instanceof HttpErrorResponse && e.status === 503;

const TZ = 'Europe/Kyiv';
const ymdFmt = new Intl.DateTimeFormat('en-CA', { timeZone: TZ, year: 'numeric', month: '2-digit', day: '2-digit' });
const hmFmt = new Intl.DateTimeFormat('en-GB', { timeZone: TZ, hour: '2-digit', minute: '2-digit', hour12: false });
const dmFmt = new Intl.DateTimeFormat('uk-UA', { timeZone: TZ, weekday: 'short', day: '2-digit', month: '2-digit' });
const longFmt = new Intl.DateTimeFormat('uk-UA', { timeZone: TZ, weekday: 'long', day: '2-digit', month: 'long' });

/** Київська дата `YYYY-MM-DD` моменту. */
export const kyivYmd = (v: string | Date): string => ymdFmt.format(typeof v === 'string' ? new Date(v) : v);
/** Київський час `HH:mm`. */
export const kyivHm = (v: string | Date): string => hmFmt.format(typeof v === 'string' ? new Date(v) : v);
export const kyivDayShort = (v: string | Date): string => dmFmt.format(typeof v === 'string' ? new Date(v) : v);
export const kyivDayLong = (v: string | Date): string => longFmt.format(typeof v === 'string' ? new Date(v) : v);

/** Момент часу для київської дати й `HH:mm` (враховує літній час). */
export function kyivInstant(ymd: string, hm = '00:00'): Date {
  for (const off of ['+02:00', '+03:00']) {
    const d = new Date(`${ymd}T${hm}:00${off}`);
    if (kyivYmd(d) === ymd && kyivHm(d) === hm) return d;
  }
  return new Date(`${ymd}T${hm}:00+02:00`);
}

export function addDays(ymd: string, days: number): string {
  const d = new Date(`${ymd}T12:00:00Z`);
  d.setUTCDate(d.getUTCDate() + days);
  return d.toISOString().slice(0, 10);
}

/** Понеділок тижня, що містить дату. */
export function weekStart(ymd: string): string {
  const dow = new Date(`${ymd}T12:00:00Z`).getUTCDay(); // 0 = нд
  return addDays(ymd, -((dow + 6) % 7));
}

export const kyivToday = (): string => kyivYmd(new Date());

export const trimOrNull = (v: string | null | undefined): string | null => {
  const t = (v ?? '').trim();
  return t === '' ? null : t;
};

/** Спільні стилі екранів психології. */
export const PSYCH_STYLES = `
  .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
  .card h2 { font-size: 14px; font-weight: 600; margin: 0; }
  .card h3 { font-size: 12px; font-weight: 600; color: var(--ui-mute); margin: 0; }
  .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
  .grow { flex: 1; }
  .stack { display: flex; flex-direction: column; gap: 12px; }
  .chip { font-size: 11px; background: var(--ui-bg-3); border-radius: 999px; padding: 1px 8px; white-space: nowrap; }
  dl { display: grid; grid-template-columns: 170px 1fr; gap: 8px 12px; margin: 0; }
  dt { color: var(--ui-mute); } dd { margin: 0; }
  .grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; align-items: start; }
  .grid4 { display: grid; grid-template-columns: repeat(4, 1fr); gap: 12px; }
  .kpi { font-size: 26px; font-weight: 600; line-height: 1.1; }
  .notice { border: 1px solid var(--ui-line); background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 12px; font-size: 13px; display: flex; gap: 8px; align-items: center; }
  .notice.warn { border-color: var(--ui-warn); }
  .filters { display: flex; gap: 12px; align-items: flex-end; flex-wrap: wrap; margin-bottom: 12px; }
  .filters ui-form-field { min-width: 170px; }
  .form { max-width: 620px; gap: 14px; }
  textarea { min-height: 120px; resize: vertical; font: 13px var(--ui-sans); width: 100%; }
  .list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; }
  .list li { display: flex; gap: 10px; align-items: center; border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px 12px; background: var(--ui-bg); }
  .small { font-size: 12px; }
`;

/** Зберегти отриманий файл (тимчасове посилання). */
export function saveFile(body: unknown, name: string): void {
  const url = URL.createObjectURL(body as Blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  a.click();
  URL.revokeObjectURL(url);
}

/** Файл календаря власного запису: назва файлу й події нейтральні, бо календарі часто спільні. */
export const saveCalendar = (body: unknown): void => saveFile(body, 'zustrich.ics');

/** Помилка запиту файлу приходить як Blob із ProblemDetails: дістає `title`, якщо він там є. */
export async function fileProblem(e: HttpErrorResponse): Promise<string | undefined> {
  if (!(e.error instanceof Blob)) return (e.error as { title?: string } | null)?.title;
  try { return (JSON.parse(await e.error.text()) as { title?: string }).title; } catch { return undefined; }
}
