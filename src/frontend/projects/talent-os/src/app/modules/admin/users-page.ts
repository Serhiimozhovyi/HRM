import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AccessService, AccessUserDto, AssignableRoleDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiFormField, UiPageHeader } from 'ui';
import { ListMemory, listState } from '../../core/list-state';
import { SearchField } from '../../core/search-field';
import { num, quiet } from '../hr-control/control-common';
import { UserRolesPanel } from './user-roles-panel';

const KEY = 'access-users';
const NO_ROLES = 'no-roles';

/** «Користувачі й ролі» (`access.assignment.write`): пошук людей, призначення й зняття ролей. Межі задає сервер. */
@Component({
  selector: 'app-users-page',
  imports: [TranslocoPipe, UiPageHeader, UiButton, UiCell, UiDataTable, UiEmptyState, UiFormField, SearchField, UserRolesPanel],
  template: `
    <ui-page-header [title]="'users.title' | transloco" [subtitle]="'users.subtitle' | transloco" />
    @if (failure(); as f) {
      <ui-empty-state [icon]="f === 'off' ? 'info' : 'alert'" [title]="(f === 'off' ? 'users.off' : 'users.failed') | transloco" [attr.data-test]="'users-' + f">
        @if (f !== 'off') { <button uiButton type="button" (click)="load(true)">{{ 'users.retry' | transloco }}</button> }
      </ui-empty-state>
    } @else {
      <div class="filters">
        <app-search-field [label]="'users.search' | transloco" [value]="query()" (searched)="find($event)" />
        <ui-form-field #r [label]="'users.role' | transloco">
          <select [id]="r.controlId" (change)="filter($any($event.target).value)" data-test="users-role">
            <option value="" [selected]="!ls.v('role')">{{ 'users.allRoles' | transloco }}</option>
            <option [value]="noRoles" [selected]="ls.v('role') === noRoles">{{ 'users.noRoles' | transloco }}</option>
            @for (o of roles(); track o.code) { <option [value]="o.code" [selected]="ls.v('role') === o.code">{{ o.name }}</option> }
          </select>
        </ui-form-field>
      </div>
      <ui-data-table [caption]="'users.title' | transloco" [columns]="columns" [rows]="rows()" rowKey="id" [loading]="loading()" [hasMore]="next() !== null" (loadMore)="load(false)"
                     [emptyTitle]="'users.empty' | transloco" [emptyDescription]="'users.emptyText' | transloco">
        <ng-template uiCell="name" let-u><button type="button" class="link" (click)="shown.set($any(u))" data-test="users-open">{{ $any(u).name }}</button>
          @if (!$any(u).isActive) { <span class="mute"> · {{ 'users.inactive' | transloco }}</span> }</ng-template>
        <ng-template uiCell="email" let-u>{{ $any(u).email || '—' }}</ng-template>
        <ng-template uiCell="roles" let-u>{{ roleNames($any(u)) || ('users.noRoles' | transloco) }}</ng-template>
      </ui-data-table>
    }
    @if (shown(); as u) { <app-user-roles-panel [user]="u" [assignable]="roles()" (changed)="load(true)" (closed)="shown.set(null)" /> }
  `,
  styles: `
    .filters { display: flex; flex-wrap: wrap; gap: 12px; align-items: flex-end; margin: 14px 0 12px; }
    .link { background: none; border: 0; padding: 0; color: var(--ui-accent); cursor: pointer; font: inherit; text-align: left; }
    .mute { color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UsersPage {
  private readonly api = inject(AccessService);
  private readonly i18n = inject(TranslocoService);
  private readonly memory = inject(ListMemory);
  protected readonly ls = listState(KEY);
  protected readonly noRoles = NO_ROLES;
  /** ПІБ чи email у пошуку — лише в пам'яті вкладки, не в адресі. */
  protected readonly query = signal(this.memory.text(KEY, 'q'));
  protected readonly roles = signal<AssignableRoleDto[]>([]);
  protected readonly rows = signal<AccessUserDto[]>([]);
  protected readonly next = signal<number | null>(null);
  protected readonly loading = signal(true);
  protected readonly failure = signal<'' | 'off' | 'error'>('');
  protected readonly shown = signal<AccessUserDto | null>(null);
  protected readonly columns: UiColumn[] = ['name', 'email', 'roles'].map((key) => ({ key, header: this.i18n.translate(`users.columns.${key}`) }));
  private seq = 0;

  constructor() {
    this.api.listAssignableRoles({}, quiet()).subscribe({ next: (r) => this.roles.set(r), error: () => undefined });
    this.load(true);
  }

  protected roleNames(u: AccessUserDto): string { return [...new Set(u.roles.map((r) => r.roleName))].join(', '); }

  protected filter(role: string): void { void this.ls.set({ role }); this.load(true); }

  protected find(q: string): void {
    const text = q.length < 2 ? '' : q;
    this.query.set(text);
    this.memory.setText(KEY, 'q', text);
    this.load(true);
  }

  protected load(reset: boolean): void {
    const at = ++this.seq;
    const role = this.ls.v('role');
    this.loading.set(true);
    this.failure.set('');
    this.api.searchAccessUsers({
      body: { query: this.query() || null, roleCode: role && role !== NO_ROLES ? role : null, filter: role === NO_ROLES ? NO_ROLES : null, offset: reset ? null : this.next() },
    }, quiet()).subscribe({
      next: (p) => {
        if (at !== this.seq) return;
        this.loading.set(false);
        this.rows.update((l) => (reset ? p.items : [...l, ...p.items]));
        this.next.set(p.nextOffset === null ? null : num(p.nextOffset));
        // Після зміни ролей відкрита панель показує свіжий стан; людина могла зникнути з фільтра — тоді лишаємо те, що є.
        const open = this.shown();
        if (open) this.shown.set(p.items.find((u) => u.id === open.id) ?? open);
        if (this.ls.pageLoaded(reset, p.nextOffset !== null)) this.load(false);
      },
      error: (e: unknown) => {
        if (at !== this.seq) return;
        this.loading.set(false);
        this.failure.set(e instanceof HttpErrorResponse && e.status === 404 ? 'off' : 'error');
      },
    });
  }
}
