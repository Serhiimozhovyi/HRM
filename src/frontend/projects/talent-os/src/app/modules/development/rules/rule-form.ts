import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningRuleBody, LearningRuleDto } from 'api';
import { UiButton, UiDrawer, UiFormField, UiSwitch, UiToastService } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { PERMISSIONS } from '../../../core/permissions';
import { ADMIN_STYLES, AdminDepartment, AdminDirectory, PickOption, daysOk, errorTitle, isStale, numOrNull, quiet } from '../admin/admin-common';
import { AdminChecks, AdminPick } from '../admin/admin-parts';
import { TRIGGERS, proposesOnly, ruleText } from './rule-text';

/** Правило автопризначення: подія, кого стосується, що призначити. Унизу те саме словами; після першого запуску подія й ціль незмінні. */
@Component({
  selector: 'app-rule-form',
  imports: [TranslocoPipe, UiDrawer, UiButton, UiFormField, UiSwitch, AdminPick, AdminChecks],
  template: `
    <ui-drawer [title]="(rule() ? 'devAdmin.rule.edit' : 'devAdmin.rule.create') | transloco" [width]="640" (closed)="closed.emit()">
      <form class="form" id="rule-form" (submit)="$event.preventDefault(); save()" data-test="rule-form">
        <ui-form-field #t [label]="'devAdmin.rule.name' | transloco" [required]="true" [error]="submitted() && !title().trim() ? ('app.required' | transloco) : ''">
          <input [id]="t.controlId" maxlength="200" [value]="title()" (input)="title.set($any($event.target).value)" data-test="rule-title" />
        </ui-form-field>
        @if (locked()) { <p class="note" data-test="rule-locked">{{ 'devAdmin.rule.lockedNote' | transloco }}</p> }
        <ui-form-field #tr [label]="'devAdmin.rule.when' | transloco" [hint]="proposes() ? ('devAdmin.rule.proposeHint' | transloco) : ''">
          <select [id]="tr.controlId" [disabled]="locked()" (change)="trigger.set($any($event.target).value)" data-test="rule-trigger">
            @for (x of triggers; track x) { <option [value]="x" [selected]="x === trigger()">{{ 'devAdmin.rule.trigger.' + x | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #tg [label]="'devAdmin.rule.what' | transloco">
          <select [id]="tg.controlId" [disabled]="locked()" (change)="setTarget($any($event.target).value)" data-test="rule-target">
            @for (x of ['course', 'program']; track x) { <option [value]="x" [selected]="x === target()">{{ 'devAdmin.rule.target.' + x | transloco }}</option> }
          </select>
        </ui-form-field>
        @if (target() === 'course') {
          <app-admin-pick [label]="'devAdmin.course.one' | transloco" [required]="true" [locked]="locked()" [search]="dir.courses" [value]="goal()" [error]="goalError()" (picked)="goal.set($event)" data-test="rule-goal" />
          <div class="two">
            <ui-form-field #k [label]="'devAdmin.kind.label' | transloco">
              <select [id]="k.controlId" (change)="kind.set($any($event.target).value)" data-test="rule-kind">
                @for (x of ['mandatory', 'recommended']; track x) { <option [value]="x" [selected]="x === kind()">{{ 'devAdmin.kind.' + x | transloco }}</option> }
              </select>
            </ui-form-field>
            <ui-form-field #d [label]="'devAdmin.rule.days' | transloco" [hint]="'devAdmin.rule.daysHint' | transloco" [error]="daysBad() ? ('devAdmin.daysBad' | transloco) : ''">
              <input [id]="d.controlId" type="number" min="1" max="730" [value]="days()" (input)="days.set($any($event.target).value)" data-test="rule-days" />
            </ui-form-field>
          </div>
        } @else {
          <app-admin-pick [label]="'devAdmin.program.one' | transloco" [required]="true" [locked]="locked()" [search]="dir.programs" [value]="goal()" [error]="goalError()" [hint]="'devAdmin.rule.programHint' | transloco"
                          (picked)="goal.set($event)" data-test="rule-goal" />
        }
        <app-admin-checks [label]="'devAdmin.departments' | transloco" [hint]="'devAdmin.rule.departmentsHint' | transloco" [items]="departments()" [selected]="departmentIds()" (selectedChange)="setDepartments($event)" data-test="rule-departments" />
        @if (positionItems().length) {
          <app-admin-checks [label]="'devAdmin.positions' | transloco" [hint]="'devAdmin.rule.positionsHint' | transloco" [items]="positionItems()" [selected]="positionIds()" (selectedChange)="positionIds.set($event)" data-test="rule-positions" />
        }
        <ui-switch [label]="'devAdmin.rule.skip' | transloco" [checked]="skip()" (checkedChange)="skip.set($event)" data-test="rule-skip" />
        <section class="say" aria-live="polite" data-test="rule-say"><h3>{{ 'devAdmin.rule.inWords' | transloco }}</h3><p>{{ say() }}</p></section>
        @if (error()) { <p class="err" role="alert" data-test="rule-error">{{ error() }}</p> }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="rule-form" [disabled]="saving()" data-test="rule-save">{{ 'app.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
      </div>
    </ui-drawer>
  `,
  styles: [ADMIN_STYLES, `.say { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 10px 12px; font-size: 13px; display: flex; flex-direction: column; gap: 4px; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RuleForm implements OnInit {
  readonly rule = input<LearningRuleDto | null>(null);
  readonly departments = input<readonly AdminDepartment[]>([]);
  readonly closed = output<void>();
  readonly saved = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly dir = inject(AdminDirectory);
  protected readonly triggers = TRIGGERS;
  protected readonly title = signal('');
  protected readonly trigger = signal('hire');
  protected readonly target = signal('course');
  protected readonly goal = signal<PickOption | null>(null);
  protected readonly kind = signal('mandatory');
  protected readonly days = signal('');
  protected readonly departmentIds = signal<string[]>([]);
  protected readonly positionIds = signal<string[]>([]);
  protected readonly skip = signal(true);
  protected readonly saving = signal(false);
  protected readonly submitted = signal(false);
  protected readonly error = signal('');
  private readonly positions = signal<AdminDepartment[]>([]);
  protected readonly locked = computed(() => !!this.rule()?.firstActivatedAt);
  protected readonly daysBad = computed(() => this.target() === 'course' && !daysOk(numOrNull(this.days())));
  /** Обрана раніше посада, якої зараз немає в штаті вибраних підрозділів, лишається в переліку: інакше фільтр діяв би непомітно. */
  protected readonly positionItems = computed<AdminDepartment[]>(() => {
    const known = this.positions();
    const lost = this.positionIds().filter((id) => !known.some((p) => p.id === id)).map((id) => ({ id, name: this.i18n.translate('devAdmin.rule.positionLost'), depth: 0 }));
    return [...lost, ...known];
  });
  protected readonly proposes = computed(() => proposesOnly(this.trigger()));
  protected readonly say = computed(() => ruleText(this.i18n, {
    trigger: this.trigger(), target: this.target(), targetTitle: this.goal()?.label ?? '', kind: this.kind(), dueDays: numOrNull(this.days()),
    departmentIds: this.departmentIds(), positionIds: this.positionIds(), skipIfCompleted: this.skip(),
  }, this.departments()));

  ngOnInit(): void {
    const r = this.rule();
    if (r) {
      this.title.set(r.title); this.trigger.set(r.trigger); this.target.set(r.target); this.kind.set(r.kind); this.skip.set(r.skipIfCompleted);
      this.days.set(r.dueDays === null ? '' : String(r.dueDays));
      this.goal.set({ id: (r.courseId ?? r.programId)!, label: r.targetTitle });
      this.departmentIds.set([...r.departmentIds]); this.positionIds.set([...r.positionIds]);
    }
    this.loadPositions();
  }

  protected goalError(): string { return this.submitted() && !this.goal() ? this.i18n.translate('app.required') : ''; }
  protected setTarget(v: string): void { this.target.set(v); this.goal.set(null); }
  protected setDepartments(ids: string[]): void { this.departmentIds.set(ids); this.loadPositions(); }

  /** Посади вибраних підрозділів; без вибору — усієї структури (корені з піддеревом). */
  private loadPositions(): void {
    if (!this.auth.hasPermission(PERMISSIONS.learningAssignmentManage)) return;
    const ids = this.departmentIds();
    const top = Math.min(...this.departments().map((d) => d.depth));
    const ask = ids.length ? ids : this.departments().filter((d) => d.depth === top).map((d) => d.id);
    if (!ask.length) return;
    this.api.listLearningPositions({ departmentId: ask }, quiet()).subscribe({
      next: (l) => { if (this.departmentIds() === ids) this.positions.set(l.map((p) => ({ id: p.id, name: `${p.name} (${p.people})`, depth: 0 }))); },
      error: () => { if (this.departmentIds() === ids) this.positions.set([]); },
    });
  }

  protected save(): void {
    this.submitted.set(true);
    const goal = this.goal(), r = this.rule(), course = this.target() === 'course';
    if (this.saving() || !this.title().trim() || !goal || this.daysBad()) return;
    const body: LearningRuleBody = {
      title: this.title().trim(), trigger: this.trigger(), target: this.target(), courseId: course ? goal.id : null, programId: course ? null : goal.id,
      kind: course ? this.kind() : 'mandatory', dueDays: course ? numOrNull(this.days()) : null, departmentIds: this.departmentIds(), positionIds: this.positionIds(),
      skipIfCompleted: this.skip(), version: r?.version ?? null,
    };
    this.saving.set(true);
    this.error.set('');
    (r ? this.api.updateLearningRule({ id: r.id, body }, quiet()) : this.api.createLearningRule({ body }, quiet())).subscribe({
      next: () => { this.saving.set(false); this.toast.success(this.i18n.translate(r ? 'devAdmin.rule.saved' : 'devAdmin.rule.created')); this.saved.emit(); },
      error: (e: unknown) => {
        this.saving.set(false);
        if (isStale(e)) { this.toast.error(this.i18n.translate('devAdmin.stale')); this.saved.emit(); return; }
        this.error.set(errorTitle(e) ?? this.i18n.translate('devAdmin.failed'));
      },
    });
  }
}
