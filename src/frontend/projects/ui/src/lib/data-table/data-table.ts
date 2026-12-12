import {
  ChangeDetectionStrategy, Component, Directive, TemplateRef, contentChildren, computed, inject, input, output,
} from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { UiEmptyState } from '../empty-state/empty-state';

export interface UiColumn {
  key: string;
  header: string;
  mono?: boolean;
  width?: string;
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
  imports: [NgTemplateOutlet, UiEmptyState],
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

  readonly loadMore = output<void>();
  readonly rowActivate = output<T>();

  private readonly cells = contentChildren(UiCell);
  protected readonly cellMap = computed(() => new Map(this.cells().map((c) => [c.key(), c.template])));

  protected keyOf(row: T): string | null {
    const k = this.rowKey();
    return k ? String((row as Record<string, unknown>)[k] ?? '') : null;
  }

  protected value(row: T, key: string): unknown {
    return (row as Record<string, unknown>)[key];
  }
}
