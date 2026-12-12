/** Тон балу AI: ≥70 сильний, 50–69 частковий, нижче — слабкий (лише підказка, рішення за рекрутером). */
export function scoreTone(score: number | null | undefined): 'ok' | 'warn' | 'bad' | 'neutral' {
  if (score === null || score === undefined || Number.isNaN(score)) return 'neutral';
  return score >= 70 ? 'ok' : score >= 50 ? 'warn' : 'bad';
}

/** Пороги фільтра «бал AI від…» на дошці й у дашборді. */
export const SCORE_THRESHOLDS = [50, 70, 85] as const;

/** Що показати замість балу: число (і 0) — «AI N», немає оцінки — «ще не оцінено», збій джерела — «оцінка недоступна». */
export type ScoreView = { kind: 'score'; score: number } | { kind: 'none' } | { kind: 'error' };
export function scoreView(value: number | string | null | undefined, sourceFailed = false): ScoreView {
  if (value !== null && value !== undefined && value !== '' && !Number.isNaN(Number(value))) return { kind: 'score', score: Number(value) };
  return sourceFailed ? { kind: 'error' } : { kind: 'none' };
}
