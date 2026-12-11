/** Тон балу AI: ≥70 сильний, 50–69 частковий, нижче — слабкий (лише підказка, рішення за рекрутером). */
export function scoreTone(score: number | null | undefined): 'ok' | 'warn' | 'bad' | 'neutral' {
  if (score === null || score === undefined || Number.isNaN(score)) return 'neutral';
  return score >= 70 ? 'ok' : score >= 50 ? 'warn' : 'bad';
}

/** Пороги фільтра «бал AI від…» на дошці й у дашборді. */
export const SCORE_THRESHOLDS = [50, 70, 85] as const;
