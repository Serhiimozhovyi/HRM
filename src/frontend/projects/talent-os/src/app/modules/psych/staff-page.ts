import { ChangeDetectionStrategy, Component, OnDestroy, OnInit, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PendingRetentionDto, PsychologyService, StaffCandidateDto, StaffDto, UpdateStaffRequest } from 'api';
import { Subject, Subscription, catchError, debounceTime, distinctUntilChanged, of, switchMap } from 'rxjs';
import { UiButton, UiCell, UiColumn, UiDataTable, UiDialog, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PSYCH_STYLES, isUnavailable } from './psych-common';
import { ProfileForm } from './profile-form';
import { PsychUnavailable } from './psych-unavailable';

/**
 * Склад служби (головний психолог): додати (пошук користувача HRM за іменем — лише id та ім'я), змінити профіль, деактивувати;
 * список «до видалення за 30 днів» (дати й id, без імен).
 */
@Component({
  selector: 'app-staff-page',
  imports: [TranslocoPipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiStatusBadge, UiDialog, UiFormField, KyivDatePipe, ProfileForm, PsychUnavailable],
  template: `
    <ui-page-header [title]="'psych.staff.title' | transloco" [subtitle]="'psych.staff.subtitle' | transloco">
      <button uiButton variant="primary" type="button" (click)="adding.set(true)" data-test="staff-add">{{ 'psych.staff.add' | transloco }}</button>
    </ui-page-header>
    @if (unavailable()) {
      <app-psych-unavailable />
    } @else {
      <ui-data-table [columns]="columns" [rows]="rows()" [caption]="'psych.staff.title' | transloco" [emptyTitle]="'psych.staff.empty' | transloco">
        <ng-template uiCell="kind" let-r>{{ 'psych.staffKind.' + r.kind | transloco }}</ng-template>
        <ng-template uiCell="formats" let-r>{{ formatList(r) }}</ng-template>
        <ng-template uiCell="active" let-r><ui-status-badge [tone]="r.active ? 'ok' : 'neutral'">{{ (r.active ? 'psych.staff.active' : 'psych.staff.inactive') | transloco }}</ui-status-badge></ng-template>
        <ng-template uiCell="actions" let-r>
          @if (r.active) {
            <button uiButton size="sm" type="button" (click)="editing.set(r)" data-test="staff-edit">{{ 'psych.staff.edit' | transloco }}</button>
            <button uiButton size="sm" variant="danger" type="button" (click)="deactivating.set(r)" data-test="staff-deactivate">{{ 'psych.staff.deactivate' | transloco }}</button>
          }
        </ng-template>
      </ui-data-table>

      <section class="card" style="margin-top: 24px" data-test="retention">
        <h2>{{ 'psych.retention.title' | transloco }}</h2>
        <p class="ui-mute small">{{ 'psych.retention.hint' | transloco }}</p>
        <ui-data-table [columns]="retentionColumns" [rows]="pending()" [caption]="'psych.retention.title' | transloco" [emptyTitle]="'psych.retention.empty' | transloco">
          <ng-template uiCell="heldOn" let-r>{{ r.heldOn | kyivDate }}</ng-template>
          <ng-template uiCell="purgeOn" let-r>{{ r.purgeOn | kyivDate }}</ng-template>
          <ng-template uiCell="status" let-r>{{ (r.kind === 'group_event' ? 'psych.groups.status.' : 'psych.consultationStatus.') + r.status | transloco }}</ng-template>
        </ui-data-table>
      </section>
    }

    @if (adding()) {
      <ui-dialog [title]="'psych.staff.add' | transloco" [closeLabel]="'app.close' | transloco" (closed)="adding.set(false)">
        <ui-form-field #u [label]="'psych.staff.user' | transloco" [hint]="'psych.staff.userHint' | transloco" [required]="true">
          <input [id]="u.controlId" type="search" autocomplete="off" (input)="query.next($any($event.target).value)" data-test="staff-user-search" />
        </ui-form-field>
        @if (candidates().length) {
          <ul class="list">
            @for (c of candidates(); track c.userId) {
              <li><button type="button" class="hit" [class.on]="picked()?.userId === c.userId" (click)="picked.set(c)" data-test="staff-user-hit">
                <strong>{{ c.name }}</strong></button></li>
            }
          </ul>
        } @else if (asked()) {
          <p class="ui-mute small" data-test="staff-user-none">{{ 'psych.staff.userNone' | transloco }}</p>
        }
        <ui-form-field #n [label]="'psych.staff.displayName' | transloco" [hint]="'psych.staff.displayNameHint' | transloco">
          <input [id]="n.controlId" maxlength="200" (input)="displayName.set($any($event.target).value)" data-test="staff-display-name" />
        </ui-form-field>
        <ui-form-field #k [label]="'psych.staff.kind' | transloco">
          <select [id]="k.controlId" (change)="kind.set($any($event.target).value)" data-test="staff-kind">
            <option value="psychologist">{{ 'psych.staffKind.psychologist' | transloco }}</option>
            <option value="lead">{{ 'psych.staffKind.lead' | transloco }}</option>
          </select>
        </ui-form-field>
        <ng-container uiDialogActions>
          <button uiButton type="button" (click)="adding.set(false)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="primary" type="button" [disabled]="!picked()" (click)="add()" data-test="staff-add-confirm">{{ 'psych.staff.add' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
    @if (editing(); as s) {
      <ui-dialog [title]="'psych.staff.edit' | transloco" [closeLabel]="'app.close' | transloco" (closed)="editing.set(null)">
        <app-profile-form [staff]="s" [cancellable]="true" (saved)="update(s, $event)" (cancelled)="editing.set(null)" />
      </ui-dialog>
    }
    @if (deactivating(); as s) {
      <ui-dialog [title]="'psych.staff.deactivate' | transloco" [closeLabel]="'app.close' | transloco" (closed)="deactivating.set(null)">
        <p>{{ 'psych.staff.deactivateText' | transloco: { name: s.displayName } }}</p>
        <ng-container uiDialogActions>
          <button uiButton type="button" (click)="deactivating.set(null)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="danger" type="button" (click)="deactivate(s)" data-test="staff-deactivate-confirm">{{ 'psych.staff.deactivate' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
  `,
  styles: PSYCH_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class StaffPage implements OnInit, OnDestroy {
  private readonly api = inject(PsychologyService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly rows = signal<StaffDto[]>([]);
  protected readonly pending = signal<PendingRetentionDto[]>([]);
  protected readonly unavailable = signal(false);
  protected readonly adding = signal(false);
  protected readonly editing = signal<StaffDto | null>(null);
  protected readonly deactivating = signal<StaffDto | null>(null);
  protected readonly candidates = signal<StaffCandidateDto[]>([]);
  protected readonly picked = signal<StaffCandidateDto | null>(null);
  protected readonly asked = signal(false);
  protected readonly query = new Subject<string>();
  private readonly sub: Subscription = this.query.pipe(
    debounceTime(300), distinctUntilChanged(),
    switchMap((q) => {
      const t = q.trim();
      if (t.length < 2) { this.asked.set(false); return of([] as StaffCandidateDto[]); }
      this.asked.set(true);
      return this.api.searchPsychStaffCandidates({ q: t }).pipe(catchError(() => of([] as StaffCandidateDto[])));
    }),
  ).subscribe((c) => { this.candidates.set(c); this.picked.set(null); });
  protected readonly displayName = signal('');
  protected readonly kind = signal('psychologist');
  protected readonly columns: UiColumn[] = ['displayName', 'kind', 'formats', 'active', 'actions']
    .map((key) => ({ key, header: key === 'actions' ? '' : this.i18n.translate(`psych.staff.col.${key}`) }));
  protected readonly retentionColumns: UiColumn[] = ['heldOn', 'purgeOn', 'status']
    .map((key) => ({ key, header: this.i18n.translate(`psych.retention.col.${key}`) }));

  ngOnInit(): void {
    this.load();
    this.api.listPsychRetentionPending().subscribe({ next: (p) => this.pending.set(p), error: () => undefined });
  }

  ngOnDestroy(): void { this.sub.unsubscribe(); }

  protected formatList(s: StaffDto): string { return s.formats.map((f) => this.i18n.translate(`psych.formatShort.${f}`)).join(', '); }

  private load(): void {
    this.api.listPsychStaff().subscribe({ next: (r) => this.rows.set(r), error: (e) => this.unavailable.set(isUnavailable(e)) });
  }

  protected add(): void {
    const user = this.picked();
    if (!user) return;
    this.api.addPsychStaff({ body: { userId: user.userId, kind: this.kind(), displayName: this.displayName().trim() || null } }).subscribe({
      next: () => {
        this.adding.set(false); this.picked.set(null); this.candidates.set([]); this.asked.set(false); this.displayName.set('');
        this.toast.success(this.i18n.translate('psych.staff.added')); this.load();
      },
    });
  }

  protected update(s: StaffDto, body: UpdateStaffRequest): void {
    this.api.updatePsychStaff({ id: s.id, body }).subscribe({ next: () => { this.editing.set(null); this.toast.success(this.i18n.translate('psych.profile.saved')); this.load(); } });
  }

  protected deactivate(s: StaffDto): void {
    this.deactivating.set(null);
    this.api.deactivatePsychStaff({ id: s.id }).subscribe({ next: () => { this.toast.success(this.i18n.translate('psych.staff.deactivated')); this.load(); }, error: () => this.load() });
  }
}
