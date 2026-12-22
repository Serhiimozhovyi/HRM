import {
  ChangeDetectionStrategy, Component, Directive, TemplateRef, contentChildren, computed, inject, input, output,
} from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { UiIcon } from '../icon/icon';
import { UiEmptyState } from '../empty-state/empty-state';

export interface UiColumn {
  key: string;
  header: string;
  mono?: boolean;
  width?: string;
  /** Клік по заголовку сортує (дані впорядковує той, хто ними володіє, напр. через {@link sortRows}). */
  sortable?: boolean;
}

export interface UiSort { key: string; desc: boolean }

/** Сортує завантажені рядки: числа — як числа, решта — за українською абеткою; порожні завжди в кінці. */
export function sortRows<T extends object>(rows: readonly T[], sort: UiSort | null): T[] {
  if (!sort) return [...rows];
  const val = (r: T) => (r as Record<string, unknown>)[sort.key];
  const none = (v: unknown) => v === null || v === undefined || v === '';
  const sign = sort.desc ? -1 : 1;
  return [...rows].sort((a, b) => {
    const x = val(a), y = val(b);
    if (none(x) || none(y)) return Number(none(x)) - Number(none(y));
    const nx = Number(x), ny = Number(y);
    return sign * (Number.isNaN(nx) || Number.isNaN(ny) ? String(x).localeCompare(String(y), 'uk') : nx - ny);
  });
}

/** Шаблон комірки: `<ng-template uiCell="status" let-row>…</ng-template>`. */
@Directive({ selector: 'ng-template[uiCell]' })
export class UiCell {
  readonly key = input.required<string>({ alias: 'uiCell' });
  readonly template = inject<TemplateRef<{ $implicit: unknown }>>(TemplateRef);
}

/**
 * Проста таблиця з пагінацією «Показати ще» (keyset): компонент лише повідомляє `loadMore`,
 * курсор тримає той, хто володіє даними.
 */
@Component({
  selector: 'ui-data-table',
  imports: [NgTemplateOutlet, UiEmptyState, UiIcon],
  templateUrl: './data-table.html',
  styleUrl: './data-table.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UiDataTable<T extends object = Record<string, unknown>> {
  readonly columns = input.required<UiColumn[]>();
  readonly rows = input.required<readonly T[]>();
  readonly caption = input.required<string>();
  readonly hasMore = input(false);
  readonly loading = input(false);
  readonly clickable = input(false);
  /** Поле рядка, яке потрапляє в `data-row` (щоб повернути фокус на рядок після панелі чи повної картки). */
  readonly rowKey = input<string | null>(null);
  /** Рядок, відкритий у бічній панелі (підсвічується). */
  readonly activeKey = input<string | null>(null);
  readonly emptyTitle = input('');
  readonly emptyDescription = input('');
  readonly loadMoreLabel = input('Показати ще');
  readonly loadingLabel = input('Завантаження…');

  readonly sort = input<UiSort | null>(null);

  readonly sortChange = output<UiSort | null>();
  readonly loadMore = output<void>();
  readonly rowActivate = output<T>();

  private readonly cells = contentChildren(UiCell);
  protected readonly cellMap = computed(() => new Map(this.cells().map((c) => [c.key(), c.template])));

  /** За зростанням → за спаданням → початковий порядок. */
  protected toggleSort(key: string): void {
    const s = this.sort();
    this.sortChange.emit(s?.key !== key ? { key, desc: false } : s.desc ? null : { key, desc: true });
  }

  protected ariaSort(col: UiColumn): string | null {
    if (!col.sortable) return null;
    const s = this.sort();
    return s?.key !== col.key ? 'none' : s.desc ? 'descending' : 'ascending';
  }

  protected keyOf(row: T): string | null {
    const k = this.rowKey();
    return k ? String((row as Record<string, unknown>)[k] ?? '') : null;
  }

  protected value(row: T, key: string): unknown {
    return (row as Record<string, unknown>)[key];
  }

  /** Окремий метод, а не вираз у шаблоні: вираз зі значенням `false` скасовує клік, і прапорці в клітинках не перемикаються. */
  protected activate(row: T): void { if (this.clickable()) this.rowActivate.emit(row); }
}
