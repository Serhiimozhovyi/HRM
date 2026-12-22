import { ChangeDetectionStrategy, Component, inject, output, signal } from '@angular/core';
import { Router } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { DevelopmentService, OrgService } from 'api';
import { map } from 'rxjs';
import { UiButton, UiDrawer, UiFormField } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { PERMISSIONS } from '../../../core/permissions';
import { DEV_STYLES, DevErrors, DevLookups, problemOf, quiet } from '../team/dev-common';

/** Нова ключова посада: підрозділ і посада з його штатного розкладу. */
@Component({
  selector: 'app-key-position-create',
  imports: [TranslocoPipe, UiDrawer, UiButton, UiFormField],
  template: `
    <ui-drawer [title]="'devTeam.key.create' | transloco" [width]="520" (closed)="closed.emit()">
      <form id="key-create" class="form" (submit)="$event.preventDefault(); save()">
        <ui-form-field #d [label]="'devTeam.department' | transloco" [required]="true" [error]="submitted() && !department() ? ('app.required' | transloco) : ''">
          <select [id]="d.controlId" (change)="pickDepartment($any($event.target).value)" data-test="key-department">
            <option value="">{{ 'devTeam.key.chooseDepartment' | transloco }}</option>
            @for (x of lookups.departments(); track x.id) { <option [value]="x.id">{{ x.name }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #p [label]="'devTeam.key.position' | transloco" [required]="true" [hint]="positions()?.length === 0 ? ('devTeam.key.noPositions' | transloco) : ''"
          [error]="submitted() && department() && !position() ? ('app.required' | transloco) : ''">
          <select [id]="p.controlId" [disabled]="!positions()?.length" (change)="position.set($any($event.target).value)" data-test="key-position">
            <option value="">{{ 'devTeam.key.choosePosition' | transloco }}</option>
            @for (x of positions() ?? []; track x.id) { <option [value]="x.id">{{ x.name }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #n [label]="'devTeam.key.note' | transloco" [hint]="'devTeam.key.noteHint' | transloco">
          <textarea [id]="n.controlId" rows="3" maxlength="500" [value]="note()" (input)="note.set($any($event.target).value)" data-test="key-note"></textarea>
        </ui-form-field>
        @if (error()) {
          <div role="alert" data-test="key-error"><p class="error">{{ error() }}</p>
            @if (existing()) { <button uiButton type="button" (click)="openKey(existing())" data-test="key-existing">{{ 'devTeam.key.openExisting' | transloco }}</button> }</div>
        }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="key-create" [disabled]="busy()" data-test="key-save">{{ 'devTeam.key.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: DEV_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class KeyPositionCreate {
  readonly closed = output<void>();
  private readonly api = inject(DevelopmentService);
  private readonly org = inject(OrgService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly errors = inject(DevErrors);
  protected readonly lookups = inject(DevLookups);
  protected readonly department = signal('');
  protected readonly position = signal('');
  protected readonly positions = signal<{ id: string; name: string }[] | null>(null);
  protected readonly note = signal('');
  protected readonly submitted = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly existing = signal('');

  constructor() { this.lookups.loadDepartments(); }

  protected openKey(id: string): void { this.closed.emit(); void this.router.navigate(['/development/reserve/key-positions', id]); }

  protected pickDepartment(id: string): void {
    this.department.set(id);
    this.position.set('');
    this.positions.set(null);
    this.error.set('');
    if (!id) return;
    // HRBP має штатний розклад Org; адміністратор навчання — лише довідник посад навчання (разом із вкладеними підрозділами).
    const positions = this.auth.hasPermission(PERMISSIONS.orgStaffingRead)
      ? this.org.listStaffingUnits({ departmentId: id }, quiet()).pipe(map((l) => l.flatMap((u) => (u.positionId ? [{ id: u.positionId, name: u.positionName }] : []))))
      : this.api.listLearningPositions({ departmentId: [id] }, quiet()).pipe(map((l) => l.map((x) => ({ id: x.id, name: x.name }))));
    positions.subscribe({
      next: (l) => { if (id === this.department()) this.positions.set([...new Map(l.map((x) => [x.id, x])).values()]); },
      error: (e: unknown) => { if (id === this.department()) this.error.set(this.errors.text(e)); },
    });
  }

  protected save(): void {
    this.submitted.set(true);
    if (!this.department() || !this.position() || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.existing.set('');
    this.api.createReserveKeyPosition({ body: { departmentId: this.department(), positionId: this.position(), note: this.note().trim() || null } }, quiet()).subscribe({
      next: (k) => this.openKey(k.id),
      error: (e: unknown) => {
        this.busy.set(false);
        this.error.set(this.errors.text(e));
        const p = problemOf(e);
        if (p.code === 'key_position_exists' && typeof p['keyPositionId'] === 'string') this.existing.set(p['keyPositionId']);
      },
    });
  }
}
