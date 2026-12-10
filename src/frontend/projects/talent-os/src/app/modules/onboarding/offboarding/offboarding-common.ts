import { ExitInterviewStatusDto } from 'api';
import { UiBadgeTone } from 'ui';

export const EXIT_STATUS_TONE: Record<string, UiBadgeTone> = { in_progress: 'accent', separated: 'warn', closed: 'ok', cancelled: 'neutral' };

/** Справа відкрита (можна змінювати): до останнього дня й після нього, поки не закрито. */
export const EXIT_ACTIVE = ['in_progress', 'separated'];
export const EXIT_STATUSES = ['in_progress', 'separated', 'closed', 'cancelled'] as const;

/** Ролі виконавців пунктів обхідного листа (довідник звільнення їх не віддає). */
export const EXIT_ROLES = ['hr_admin', 'it_admin', 'facilities', 'hrbp'] as const;
export const EXIT_FORM_LEAVER = 'exit-leaver';
export const EXIT_FORM_MANAGER = 'exit-manager';

/** Стан анкети для відображення: `pending`, `filled`, `declined`, `conversation`, `paper`. */
export function interviewState(i: ExitInterviewStatusDto | undefined): string {
  if (!i || !i.submitted) return 'pending';
  if (i.declined) return 'declined';
  return i.mode === 'conversation' || i.mode === 'paper' ? i.mode : 'filled';
}

export const INTERVIEW_TONE: Record<string, UiBadgeTone> = { pending: 'neutral', filled: 'ok', declined: 'warn', conversation: 'ok', paper: 'ok' };
