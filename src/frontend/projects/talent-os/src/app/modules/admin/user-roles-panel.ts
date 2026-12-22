import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, input, linkedSignal, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AccessService, AccessUserDto, AssignableRoleDto, DepartmentDto, OrgService, ScopeKind, UserRoleDto } from 'api';
import { UiButton, UiDrawer, UiFormField, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { quiet } from '../hr-control/control-common';

type Scope = 'own' | 'subtree' | 'enterprise' | 'all';

/** Ролі однієї людини: що призначено, зняти, додати. Сервер перевіряє межі ще раз. */
@Component({
  selector: 'app-user-roles-panel',
  imports: [TranslocoPipe, UiButton, UiDrawer, UiFormField],
  template: `
    <ui-drawer [title]="user().name" [subtitle]="user().email ?? ''" (closed)="closed.emit()">
      @if (!user().isActive) { <p class="mute">{{ 'users.panel.inactive' | transloco }}</p> }
      @if (user().isMe) { <p class="mute" data-test="user-me">{{ 'users.panel.me' | transloco }}</p> }
      <h3>{{ 'users.panel.roles' | transloco }}</h3>
      <ul>
        @for (r of roles(); track r.assignmentId) {
          <li data-test="user-role">
            <div><b>{{ r.roleName }}</b><br /><span class="mute">{{ scopeText(r) }}</span></div>
            @if (r.canRevoke) {
              @if (revoking() === r.assignmentId) {
                <span class="row">
                  <button uiButton size="sm" variant="danger" type="button" [disabled]="busy()" (click)="revoke(r)" data-test="user-revoke-yes">{{ 'users.panel.revokeYes' | transloco }}</button>
                  <button uiButton size="sm" variant="ghost" type="button" [disabled]="busy()" (click)="revoking.set(null)">{{ 'app.cancel' | transloco }}</button>
                </span>
              } @else {
                <button uiButton size="sm" type="button" [disabled]="busy()" (click)="revoking.set(r.assignmentId)" data-test="user-revoke">{{ 'users.panel.revoke' | transloco }}</button>
              }
            }
          </li>
        } @empty { <li class="mute">{{ 'users.panel.none' | transloco }}</li> }
      </ul>
      @if (!user().isMe && user().isActive && assignable().length) {
        <h3>{{ 'users.panel.add' | transloco }}</h3>
        <div class="form">
          <ui-form-field #f [label]="'users.role' | transloco">
            <select [id]="f.controlId" (change)="role.set($any($event.target).value)" data-test="user-new-role">
              <option value="" [selected]="!role()">{{ 'users.panel.pick' | transloco }}</option>
              @for (o of assignable(); track o.code) { <option [value]="o.code" [selected]="o.code === role()">{{ o.name }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #s [label]="'users.panel.scope' | transloco">
            <select [id]="s.controlId" (change)="setScope($any($event.target).value)" data-test="user-new-scope">
              @for (o of scopes(); track o) { <option [value]="o" [selected]="o === scope()">{{ 'users.scope.' + o | transloco }}</option> }
            </select>
          </ui-form-field>
          @if (needsRoot()) {
            <ui-form-field #d [label]="(scope() === 'enterprise' ? 'users.panel.enterprise' : 'users.panel.department') | transloco">
              <select [id]="d.controlId" (change)="root.set($any($event.target).value)" data-test="user-new-root">
                <option value="" [selected]="!root()">{{ 'users.panel.pick' | transloco }}</option>
                @for (o of roots(); track o.id) { <option [value]="o.id" [selected]="o.id === root()">{{ o.label }}</option> }
              </select>
            </ui-form-field>
          }
          <button uiButton variant="primary" type="button" [disabled]="busy() || !ready()" (click)="assign()" data-test="user-assign">{{ 'users.panel.assign' | transloco }}</button>
        </div>
      }
    </ui-drawer>
  `,
  styles: `
    h3 { font-size: 14px; margin: 16px 0 8px; }
    ul { list-style: none; margin: 0; padding: 0; }
    li { display: flex; justify-content: space-between; align-items: center; gap: 12px; padding: 8px 0; border-bottom: 1px solid var(--ui-line); }
    .row { display: flex; gap: 6px; }
    .form { display: grid; gap: 12px; justify-items: start; }
    .mute { color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UserRolesPanel {
  readonly user = input.required<AccessUserDto>();
  readonly assignable = input.required<AssignableRoleDto[]>();
  readonly changed = output();
  readonly closed = output();

  private readonly api = inject(AccessService);
  private readonly i18n = inject(TranslocoService);
  private readonly toast = inject(UiToastService);
  protected readonly roles = linkedSignal<UserRoleDto[]>(() => this.user().roles);
  protected readonly departments = signal<DepartmentDto[]>([]);
  protected readonly role = signal('');
  protected readonly scope = signal<Scope>('own');
  protected readonly root = signal('');
  protected readonly revoking = signal<string | null>(null);
  protected readonly busy = signal(false);

  /** «Усі підрозділи» — лише коли сам адміністратор має таку область для цієї ролі. */
  protected readonly scopes = computed<Scope[]>(() => {
    const all = this.assignable().find((r) => r.code === this.role())?.canAll ?? false;
    return ['own', ...(this.departments().length ? (['subtree', 'enterprise'] as const) : []), ...(all ? (['all'] as const) : [])];
  });
  protected readonly needsRoot = computed(() => this.scope() === 'subtree' || this.scope() === 'enterprise');
  protected readonly roots = computed(() => {
    const ids = new Set(this.departments().map((d) => d.id));
    return this.departments().filter((d) => this.scope() !== 'enterprise' || !d.parentId || !ids.has(d.parentId)).map((d) => ({ id: d.id, label: d.name }));
  });
  protected readonly ready = computed(() => !!this.role() && this.scopes().includes(this.scope()) && (!this.needsRoot() || !!this.root()));

  constructor() {
    if (inject(AuthService).hasPermission(PERMISSIONS.orgRead))
      inject(OrgService).listDepartments({}, quiet()).subscribe({ next: (d) => this.departments.set(d), error: () => undefined });
  }

  protected setScope(s: Scope): void { this.scope.set(s); this.root.set(''); }

  protected scopeText(r: UserRoleDto): string {
    return this.i18n.translate(`users.scope.${r.scope}`) + (r.rootDepartmentId ? `: ${r.rootDepartmentName ?? this.i18n.translate('users.panel.unknownDepartment')}` : '');
  }

  protected assign(): void {
    if (this.busy() || !this.ready()) return;
    this.busy.set(true);
    this.api.assignRole({
      body: { userId: this.user().id, roleCode: this.role(), scope: this.scope() as ScopeKind, rootDepartmentId: this.needsRoot() ? this.root() : null },
    }, quiet()).subscribe({
      next: () => { this.role.set(''); this.setScope('own'); this.done('users.assigned'); },
      error: (e: unknown) => this.fail(e),
    });
  }

  protected revoke(r: UserRoleDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.revokeRole({ id: r.assignmentId }, quiet()).subscribe({
      next: () => { this.roles.update((l) => l.filter((x) => x.assignmentId !== r.assignmentId)); this.done('users.revoked'); },
      error: (e: unknown) => {
        this.fail(e);
        if (e instanceof HttpErrorResponse && e.status === 404) this.changed.emit();
      },
    });
  }

  private done(key: string): void {
    this.busy.set(false);
    this.revoking.set(null);
    this.toast.success(this.i18n.translate(key));
    this.changed.emit();
  }

  private fail(e: unknown): void {
    this.busy.set(false);
    const s = e instanceof HttpErrorResponse ? e.status : -1;
    this.toast.error((s > 0 && (e as HttpErrorResponse).error?.title) || this.i18n.translate(s === 0 ? 'errors.network' : 'errors.generic'));
  }
}
