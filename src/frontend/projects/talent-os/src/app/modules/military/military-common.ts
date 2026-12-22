import { MilitaryStepDto } from 'api';

export const REGISTRATION_STATUSES = ['conscript', 'liable', 'reservist', 'not_registered', 'removed'] as const;
export const SERVICE_STATUSES = ['none', 'mobilized', 'demobilized'] as const;
export const CHANGE_KINDS = ['created', 'updated', 'status_changed', 'reservation_changed', 'deferral_changed', 'mobilized', 'demobilized', 'removed', 'restored'] as const;
/** Ланцюжок бронювання за замовчуванням: 60 (задача), 30 (нагадування), 14 (керівник), 7 (відповідальний). */
export const RESERVATION_THRESHOLDS = [60, 30, 14, 7] as const;

const dayFmt = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Europe/Kyiv' });

/** Сьогодні за Києвом, `YYYY-MM-DD`; `back` — днів назад. */
export function kyivDay(back = 0, now: Date = new Date()): string {
  return dayFmt.format(new Date(now.getTime() - back * 86_400_000));
}

/** Тип кроку ланцюжка для підказки: код адресата кроку («task», «repeat», «manager», «lead», «expired»). */
export const stepAudience = (s: MilitaryStepDto): string => s.audiences[0] ?? '';

/** Значення зміни для екрана: коди статусів і «так/ні» перекладаємо, дати показуємо як `DD.MM.YYYY`. Решта (ТЦК, підстава) показується як є. */
export function changeValue(field: string, value: string | null, t: (key: string) => string): string {
  if (value === null || value === '') return '—';
  if (field === 'registration_status') return t(`military.registration.${value}`);
  if (field === 'service_status') return t(`military.service.${value}`);
  if (field === 'reserved') return t(value === 'true' || value === 'yes' || value === 'так' ? 'military.reservedLabel.yes' : 'military.reservedLabel.no');
  if (field === 'deferred') return t(value === 'true' || value === 'yes' || value === 'так' ? 'military.deferredLabel.yes' : 'military.deferredLabel.no');
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(value);
  return m ? `${m[3]}.${m[2]}.${m[1]}` : value;
}
