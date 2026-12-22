import { HttpErrorResponse } from '@angular/common/http';
import { TranslocoService } from '@jsverse/transloco';
import { UiBadgeTone } from 'ui';
import { newKey } from '../hr-events/hr-events-common';

/** Коди довідників бекенду (`Vocabulary.cs`, `MonitoringVocabulary.cs`); назви — у `uk.json`. */
export const CASE_VIEWS = ['mine', 'attention', 'all', 'closed'] as const;
export const OPEN_STAGES = ['intake', 'active', 'adaptation'] as const;
export const CONTACTS = ['in_person', 'phone', 'email', 'telegram', 'inapp'] as const;
export const CLOSE_REASONS = ['goals_met', 'declined', 'left_company', 'other'] as const;
export const TOPICS = ['workplace', 'schedule', 'legal', 'benefits', 'rehabilitation', 'psych_referral', 'education', 'employment', 'documents', 'other'] as const;
export const OUTCOMES = ['resolved', 'not_resolved', 'withdrawn'] as const;
export const DISMISS_REASONS = ['not_needed', 'declined', 'duplicate', 'other'] as const;
export const AUDIENCES = ['serving', 'veterans', 'both'] as const;
export const POST_CATEGORIES = [
  'legislation', 'state_services', 'benefits', 'legal_aid', 'rehabilitation', 'psych_support', 'education', 'employment', 'grants', 'events',
] as const;
export const POST_STATUSES = ['draft', 'approved', 'published', 'rejected'] as const;

/** Куди можна перевести звернення (`VeteranRules.CanMove`); з кінцевих станів — нікуди. */
export const REQUEST_MOVES: Record<string, readonly string[]> = {
  new: ['in_progress', 'waiting', 'done', 'cancelled'], in_progress: ['waiting', 'done', 'cancelled'], waiting: ['in_progress', 'done', 'cancelled'],
};
export const isOpenRequest = (status: string): boolean => status in REQUEST_MOVES;

export const REQUEST_TONE: Record<string, UiBadgeTone> = { new: 'accent', in_progress: 'accent', waiting: 'warn', done: 'ok', cancelled: 'neutral' };
export const POST_TONE: Record<string, UiBadgeTone> = { draft: 'warn', approved: 'accent', published: 'ok', rejected: 'neutral' };
export const PUBLICATION_TONE: Record<string, UiBadgeTone> = { pending: 'warn', queued: 'accent', done: 'ok', failed: 'bad' };
export const RUN_TONE: Record<string, UiBadgeTone> = { queued: 'accent', running: 'accent', completed: 'ok', failed: 'bad' };
export const SOURCE_TONE: Record<string, UiBadgeTone> = { ok: 'ok', no_new: 'neutral', blocked: 'warn', error: 'bad' };

interface Problem { code?: string; title?: string; detail?: string }
const problem = (e: unknown): Problem | null => (e instanceof HttpErrorResponse && typeof e.error === 'object' ? (e.error as Problem | null) : null);
export const httpStatus = (e: unknown): number => (e instanceof HttpErrorResponse ? e.status : 0);
export const deskCode = (e: unknown): string => problem(e)?.code ?? '';
/** Запис змінив хтось інший: дані треба перечитати. */
export const isStale = (e: unknown): boolean => deskCode(e).endsWith('_version_conflict');

/** Текст помилки: власний за кодом, інакше заголовок сервера, інакше загальний. */
export function deskError(i18n: TranslocoService, e: unknown): string {
  if (isStale(e)) return i18n.translate('veteransDesk.problems.stale');
  const key = `veteransDesk.problems.${deskCode(e)}`;
  const own = deskCode(e) ? i18n.translate(key) : key;
  if (own !== key) return own;
  const s = httpStatus(e);
  return problem(e)?.title || i18n.translate(s === 0 ? 'errors.network' : s === 403 ? 'errors.forbidden' : s === 404 ? 'errors.notFound' : 'errors.generic');
}

/** Стан екрана за помилкою читання: функцію вимкнено, немає доступу чи запису, збій. */
export function loadFailure(e: unknown): 'off' | 'missing' | 'error' {
  return deskCode(e) === 'feature_disabled' ? 'off' : httpStatus(e) === 403 || httpStatus(e) === 404 ? 'missing' : 'error';
}

/** `Idempotency-Key` спроби: той самий запит повторюється з тим самим ключем, змінений — з новим. */
export class Attempt {
  private body = '';
  private key = '';
  keyFor(body: unknown): string {
    const next = JSON.stringify(body);
    if (!this.key || next !== this.body) { this.key = newKey(); this.body = next; }
    return this.key;
  }
  done(): void { this.key = ''; }
}

/** Спільні стилі форм і карток розділу. */
export const DESK_STYLES = `
  .form { display: flex; flex-direction: column; gap: 14px; font-size: 13px; }
  .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
  .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
  .err { color: var(--ui-bad); font-size: 13px; margin: 0; }
  .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; margin-bottom: 12px; }
  h2 { font-size: 14px; font-weight: 600; margin: 0; }
  dl { display: grid; grid-template-columns: 170px 1fr; gap: 6px 12px; margin: 0; font-size: 13px; }
  dt { color: var(--ui-mute); } dd { margin: 0; overflow-wrap: anywhere; }
`;
