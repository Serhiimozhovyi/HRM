import { Pipe, PipeTransform } from '@angular/core';

const TZ = 'Europe/Kyiv';
const dateFmt = new Intl.DateTimeFormat('uk-UA', { timeZone: TZ, day: '2-digit', month: '2-digit', year: 'numeric' });
const dateTimeFmt = new Intl.DateTimeFormat('uk-UA', {
  timeZone: TZ, day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit', hour12: false,
});
const moneyFmt = new Intl.NumberFormat('uk-UA', { style: 'currency', currency: 'UAH', maximumFractionDigits: 0 });

/** UTC → Київ, `DD.MM.YYYY` (або `DD.MM.YYYY, HH:mm`). */
export function kyivDate(value: string | Date | null | undefined, withTime = false): string {
  if (!value) return '';
  const d = value instanceof Date ? value : new Date(value);
  if (Number.isNaN(d.getTime())) return '';
  return (withTime ? dateTimeFmt : dateFmt).format(d);
}

@Pipe({ name: 'kyivDate' })
export class KyivDatePipe implements PipeTransform {
  transform(value: string | Date | null | undefined, withTime = false): string {
    return kyivDate(value, withTime);
  }
}

@Pipe({ name: 'uah' })
export class UahPipe implements PipeTransform {
  transform(value: number | string | null | undefined): string {
    return value == null ? '' : moneyFmt.format(Number(value));
  }
}
