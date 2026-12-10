import { ChangeDetectionStrategy, Component, effect, inject, signal, untracked } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { ManagerCabinetService, NewcomersDto } from 'api';
import { UiEmptyState } from 'ui';
import { MANAGER_STYLES, ManagerScope } from './manager-common';
import { NewcomerTable } from './manager-tables';

/** «Новачки на адаптації»: план x/y, наставник, наступна точка, кінець ВТ; перехід у наявну картку справи. */
@Component({
  selector: 'app-manager-newcomers',
  imports: [TranslocoPipe, UiEmptyState, NewcomerTable],
  template: `
    @if (failed()) {
      <ui-empty-state icon="alert" [title]="'manager.failed.title' | transloco" data-test="newcomers-failed" />
    } @else if (data(); as d) {
      @if (d.items.length === 0) {
        <ui-empty-state icon="users" [title]="'manager.newcomers.empty' | transloco" [description]="'manager.newcomers.emptyText' | transloco" data-test="newcomers-empty" />
      } @else {
        <section class="card"><app-newcomer-table [rows]="d.items" /></section>
      }
    }
  `,
  styles: MANAGER_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerNewcomers {
  private readonly api = inject(ManagerCabinetService);
  private readonly scope = inject(ManagerScope);
  protected readonly data = signal<NewcomersDto | null>(null);
  protected readonly failed = signal(false);

  constructor() {
    effect(() => {
      const dep = this.scope.departmentId();
      untracked(() => {
        this.failed.set(false);
        this.api.getManagerNewcomers({ departmentId: dep ?? undefined }).subscribe({ next: (n) => this.data.set(n), error: () => this.failed.set(true) });
      });
    });
  }
}
