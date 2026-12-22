import { HttpErrorResponse } from '@angular/common/http';
import { TranslocoService } from '@jsverse/transloco';
import { PayrollRowDto } from 'api';
import { num } from '../hr-control/control-common';

type Num = number | string | null | undefined;
const money = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 0 });
const decimal = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 2 });
const percentFmt = new Intl.NumberFormat('uk-UA', { maximumFractionDigits: 1 });
const signOf = (n: number) => (n > 0 ? '+' : n < 0 ? '−' : '');

/** Сума, грн. null — прихована мала група чи немає даних: «—». */
export const uah = (v: Num): string => (v == null ? '—' : `${num(v) < 0 ? '−' : ''}${money.format(Math.abs(num(v)))} ₴`);

/** Відхилення зі знаком: напрям видно й без кольору. */
export const signedUah = (v: Num): string => (v == null ? '—' : `${signOf(num(v))}${money.format(Math.abs(num(v)))} ₴`);
export const signedPercent = (v: Num): string => (v == null ? '—' : `${signOf(num(v))}${percentFmt.format(Math.abs(num(v)))} %`);
export const qty = (v: Num): string => (v == null ? '—' : decimal.format(num(v)));

/** Місяць `YYYY-MM` → «11.2026». */
export function monthLabel(month: string): string {
  const [y, m] = month.split('-');
  return `${m}.${y}`;
}

export interface DriverLine {
  code: string;
  amount: number;
  /** Частка від найбільшого чинника, % — довжина смуги. */
  width: number;
  /** Рядки таблиці, що найбільше тягнуть чинник у той самий бік. */
  top: { label: string; amount: number }[];
}

/** Видимі ненульові чинники вузла від найбільшого за модулем, з рядками, які їх пояснюють. */
export function driverLines(total: PayrollRowDto | null, rows: readonly PayrollRowDto[]): DriverLine[] {
  const shown = (total?.drivers ?? []).filter((d) => !d.suppressed && num(d.amount) !== 0);
  const max = Math.max(0, ...shown.map((d) => Math.abs(num(d.amount))));
  return shown
    .map((d) => {
      const amount = num(d.amount);
      // Єдиний рядок повторив би саму суму.
      const top = (rows.length > 1 ? rows : [])
        .map((r) => ({ label: r.label, amount: num(r.drivers.find((x) => x.code === d.code)?.amount) }))
        .filter((r) => r.amount !== 0 && Math.sign(r.amount) === Math.sign(amount))
        .sort((a, b) => Math.abs(b.amount) - Math.abs(a.amount))
        .slice(0, 2);
      return { code: d.code, amount, width: Math.round((Math.abs(amount) / max) * 100), top };
    })
    .sort((a, b) => Math.abs(b.amount) - Math.abs(a.amount));
}

export function problemCode(e: unknown): string {
  return e instanceof HttpErrorResponse ? ((e.error as { code?: string } | null)?.code ?? '') : '';
}

/** Текст помилки за кодом сервера; невідомий код — заголовок відповіді. */
export function problemText(i18n: TranslocoService, e: unknown): string {
  const key = `payroll.problems.${problemCode(e)}`;
  const text = i18n.translate(key);
  if (problemCode(e) && text !== key) return text;
  const title = e instanceof HttpErrorResponse ? (e.error as { title?: string } | null)?.title : undefined;
  return title || i18n.translate('errors.generic');
}
