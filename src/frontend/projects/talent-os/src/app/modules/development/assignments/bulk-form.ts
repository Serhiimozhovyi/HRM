import { ChangeDetectionStrategy, Component, OnInit, computed, inject, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningBulkBody, LearningBulkPreviewDto } from 'api';
import { UiButton, UiDateInput, UiDrawer, UiFormField, UiToastService } from 'ui';
import { ADMIN_STYLES, AdminDepartment, AdminDirectory, PickOption, errorTitle, kyivToday, quiet } from '../admin/admin-common';
import { AdminChecks, AdminPick } from '../admin/admin-parts';

/**
 * Масове призначення: курс, підрозділи (разом із підпорядкованими), за потреби посади. Спершу перевірка, хто отримає курс; кнопка призначення
 * є лише для перевіреного складу, а будь-яка зміна форми вимагає нової перевірки.
 */
@Component({
  selector: 'app-bulk-form',
  imports: [TranslocoPipe, UiDrawer, UiButton, UiFormField, UiDateInput, AdminPick, AdminChecks],
  template: `
    <ui-drawer [title]="'devAdmin.bulk.title' | transloco" [subtitle]="'devAdmin.bulk.subtitle' | transloco" [width]="640" (closed)="closed.emit()">
      <form class="form" id="bulk-form" (submit)="$event.preventDefault(); check()" data-test="bulk-form">
        <app-admin-pick [label]="'devAdmin.course.one' | transloco" [required]="true" [search]="dir.courses" [value]="course()"
                        [error]="submitted() && !course() ? ('app.required' | transloco) : ''" (picked)="course.set($event); changed()" />
        <app-admin-checks [label]="'devAdmin.departments' | transloco" [hint]="'devAdmin.bulk.departmentsHint' | transloco" [items]="departments()" [selected]="picked()"
                          (selectedChange)="setDepartments($event)" data-test="bulk-departments" />
        @if (submitted() && !picked().length) { <p class="err" role="alert">{{ 'devAdmin.bulk.needDepartment' | transloco }}</p> }
        @if (positions().length) {
          <app-admin-checks [label]="'devAdmin.positions' | transloco" [hint]="'devAdmin.bulk.positionsHint' | transloco" [items]="positions()" [selected]="positionIds()"
                            (selectedChange)="positionIds.set($event); changed()" data-test="bulk-positions" />
        }
        <div class="two">
          <ui-form-field #k [label]="'devAdmin.kind.label' | transloco">
            <select [id]="k.controlId" (change)="kind.set($any($event.target).value); changed()">
              @for (x of ['mandatory', 'recommended']; track x) { <option [value]="x" [selected]="x === kind()">{{ 'devAdmin.kind.' + x | transloco }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #d [label]="'devAdmin.due.label' | transloco" [hint]="'devAdmin.due.hint' | transloco" [error]="duePast() ? ('devAdmin.due.past' | transloco) : ''">
            <ui-date-input [inputId]="d.controlId" [value]="dueOn()" [min]="today" (valueChange)="dueOn.set($event); changed()" data-test="bulk-due" />
          </ui-form-field>
        </div>
        @if (preview(); as p) {
          <section class="result" aria-live="polite" data-test="bulk-preview">
            <h3>{{ 'devAdmin.bulk.willReceive' | transloco: { n: p.willReceive } }}</h3>
            @if (+p.alreadyHave > 0) { <p class="note">{{ 'devAdmin.bulk.alreadyHave' | transloco: { n: p.alreadyHave } }}</p> }
            @if (p.names.length) { <p>{{ p.names.join(', ') }}@if (+p.willReceive > p.names.length) { {{ 'devAdmin.bulk.more' | transloco: { n: +p.willReceive - p.names.length } }} }</p> }
            @else { <p class="note">{{ 'devAdmin.bulk.nobody' | transloco }}</p> }
          </section>
        }
        @if (error()) { <p class="err" role="alert" data-test="bulk-error">{{ error() }}</p> }
      </form>
      <div uiDrawerActions class="row">
        @if (preview(); as p) {
          @if (+p.willReceive > 0) { <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="assign()" data-test="bulk-assign">{{ 'devAdmin.bulk.assign' | transloco: { n: p.willReceive } }}</button> }
        } @else { <button uiButton variant="primary" type="submit" form="bulk-form" [disabled]="busy()" data-test="bulk-check">{{ 'devAdmin.bulk.check' | transloco }}</button> }
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: [ADMIN_STYLES, `.result { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 10px 12px; font-size: 13px; display: flex; flex-direction: column; gap: 6px; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class BulkForm implements OnInit {
  readonly closed = output<void>();
  readonly saved = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly dir = inject(AdminDirectory);
  protected readonly today = kyivToday();
  protected readonly course = signal<PickOption | null>(null);
  protected readonly departments = signal<AdminDepartment[]>([]);
  protected readonly picked = signal<string[]>([]);
  protected readonly positions = signal<AdminDepartment[]>([]);
  protected readonly positionIds = signal<string[]>([]);
  protected readonly kind = signal('mandatory');
  protected readonly dueOn = signal('');
  protected readonly preview = signal<LearningBulkPreviewDto | null>(null);
  protected readonly busy = signal(false);
  protected readonly submitted = signal(false);
  protected readonly error = signal('');
  protected readonly duePast = computed(() => !!this.dueOn() && this.dueOn() < this.today);
  /** Кожна зміна форми робить відповіді попередніх перевірок неактуальними. */
  private edition = 0;

  ngOnInit(): void { this.dir.departments().subscribe((d) => this.departments.set(d)); }

  protected changed(): void { this.edition++; this.preview.set(null); this.error.set(''); }

  protected setDepartments(ids: string[]): void {
    this.picked.set(ids);
    this.changed();
    const at = this.edition;
    if (!ids.length) { this.positions.set([]); this.positionIds.set([]); return; }
    this.api.listLearningPositions({ departmentId: ids }, quiet()).subscribe({
      next: (l) => {
        if (this.picked() !== ids) return;
        this.positions.set(l.map((p) => ({ id: p.id, name: `${p.name} (${p.people})`, depth: 0 })));
        const kept = this.positionIds().filter((id) => l.some((p) => p.id === id));
        if (kept.length !== this.positionIds().length) { this.positionIds.set(kept); this.changed(); }
      },
      error: () => { if (at === this.edition) this.positions.set([]); },
    });
  }

  private body(): LearningBulkBody | null {
    const c = this.course();
    if (!c || !this.picked().length || this.duePast()) return null;
    return { courseId: c.id, departmentIds: this.picked(), positionIds: this.positionIds().length ? this.positionIds() : null, kind: this.kind(), dueOn: this.dueOn() || null, dueDays: null };
  }

  protected check(): void {
    this.submitted.set(true);
    const body = this.body();
    if (this.busy() || !body || this.preview()) return;
    const at = this.edition;
    this.busy.set(true);
    this.api.previewLearningBulk({ body }, quiet()).subscribe({
      next: (p) => { this.busy.set(false); if (at === this.edition) this.preview.set(p); },
      error: (e: unknown) => this.fail(e),
    });
  }

  protected assign(): void {
    const body = this.body();
    if (this.busy() || !body || !this.preview()) return;
    this.busy.set(true);
    this.error.set('');
    this.api.createLearningBulk({ body }, quiet()).subscribe({
      next: (r) => {
        this.busy.set(false);
        this.toast.success(this.i18n.translate('devAdmin.bulk.done', { n: r.created }), Number(r.skippedExisting) > 0 ? this.i18n.translate('devAdmin.bulk.alreadyHave', { n: r.skippedExisting }) : undefined);
        this.saved.emit();
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  private fail(e: unknown): void { this.busy.set(false); this.error.set(errorTitle(e) ?? this.i18n.translate('devAdmin.failed')); }
}
