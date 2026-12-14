import { TranslocoService } from '@jsverse/transloco';

const amountFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 2 });
const amount = (v: number) => amountFmt.format(v).replace(/[\u00A0\u202F]/g, ' ');

/**
 * Вилка окладу для оголошення (Q-282) текстом: «28 000–35 000 грн», «від 28 000 грн», «до 35 000 грн» (+ примітка в дужках).
 * Порожній рядок, якщо вилку не задано. Точний оклад сюди не потрапляє.
 */
export function advertSalaryText(
  i18n: TranslocoService,
  v: { advertSalaryMin?: number | string | null; advertSalaryMax?: number | string | null; advertSalaryNote?: string | null } | null | undefined,
): string {
  if (!v) return '';
  const min = v.advertSalaryMin == null ? null : Number(v.advertSalaryMin);
  const max = v.advertSalaryMax == null ? null : Number(v.advertSalaryMax);
  const range =
    min !== null && max !== null
      ? min === max ? i18n.translate('requisitions.advert.exact', { value: amount(min) }) : i18n.translate('requisitions.advert.range', { min: amount(min), max: amount(max) })
      : min !== null ? i18n.translate('requisitions.advert.from', { value: amount(min) })
      : max !== null ? i18n.translate('requisitions.advert.to', { value: amount(max) })
      : '';
  const note = v.advertSalaryNote?.trim() ?? '';
  if (range && note) return `${range} (${note})`;
  return range || note;
}
