import { InjectionToken } from '@angular/core';
import { UiBadgeTone } from 'ui';

/**
 * Жива черга психолога (F-607) вмикається лише після F-701: зараз `listPsychAssessmentQueue` віддає ПІБ кандидата й рекрутера.
 * До того — заглушка (Q-240). Навіть увімкнена черга імен не показує: лише умовний номер заявки й коди карток.
 */
export const PSYCH_LIVE_QUEUE = new InjectionToken<boolean>('PSYCH_LIVE_QUEUE', { factory: () => false });

export const ACTIVITY_TYPES = ['diagnostics', 'interview'] as const;
export const CONCLUSIONS = ['recommended', 'conditional', 'not_recommended'] as const;
export const CONSENT_SOURCES = ['psychologist_written', 'psychologist_oral'] as const;
export const REASON_MIN = 10;

/** Висновки, для яких коментар обов'язковий (422 comment_required). */
export const needsComment = (c: string | null | undefined): boolean => c === 'conditional' || c === 'not_recommended';

/** Код оцінки `PD-0042`. */
export const assessmentCode = (code: number | string | null | undefined): string =>
  code == null || code === '' ? '—' : `PD-${String(code).padStart(4, '0')}`;

/** Умовний ідентифікатор заявки до появи картки (без ПІБ): перші 8 символів id. */
export const applicationRef = (id: string): string => `З-${id.replace(/-/g, '').slice(0, 8).toUpperCase()}`;

export const CONCLUSION_TONE: Record<string, UiBadgeTone> = { recommended: 'ok', conditional: 'warn', not_recommended: 'bad' };

/** Фокус на елемент після оновлення DOM (результат дії або заголовок як запасна ціль). */
export function focusLater(find: () => HTMLElement | null | undefined, fallback?: () => HTMLElement | null | undefined): void {
  setTimeout(() => (find() ?? fallback?.())?.focus());
}
