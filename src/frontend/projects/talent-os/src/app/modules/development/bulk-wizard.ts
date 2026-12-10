import { ChangeDetectionStrategy, Component, computed, inject, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DepartmentDto, DevelopmentService, LearningBulkBody, LearningBulkPreviewDto, LearningCourseDto, OrgService } from 'api';
import { UiButton, UiDialog, UiFormField, UiToastService } from 'ui';
import { CoursePicker } from './course-picker';
import { DepartmentSelect } from './department-select';
import { dateOrNull, num, numberOrNull, quiet } from './development-common';
import { kyivToday } from '../manager/manager-common';

type Step = 'course' | 'who' | 'deadline' | 'preview';
const STEPS: readonly Step[] = ['course', 'who', 'deadline', 'preview'];

/**
 * Майстер масового призначення: курс і вид → кому (підрозділи з піддеревами) → дедлайн (дата або «N днів») → перегляд кількостей («отримають / уже мають / неактивні»,
 * перші ПІБ) → підтвердження. Перегляд нічого не створює; призначення з'являються лише після підтвердження.
 */
@Component({
  selector: 'app-bulk-wizard',
  imports: [TranslocoPipe, UiDialog, UiButton, UiFormField, CoursePicker, DepartmentSelect],
  template: `
    <ui-dialog [title]="'development.bulk.title' | transloco" [closeLabel]="'app.close' | transloco" (closed)="closed.emit()">
      <ol class="steps" data-test="bulk-steps">
        @for (s of steps; track s; let i = $index) {
          <li [class.cur]="s === step()" [class.done]="i < index()" [attr.aria-current]="s === step() ? 'step' : null">{{ i + 1 }}. {{ 'development.bulk.steps.' + s | transloco }}</li>
        }
      </ol>
      @switch (step()) {
        @case ('course') {
          <app-course-picker [label]="'development.assign.course' | transloco" [(courseId)]="courseId" [error]="errors()['course'] ?? ''" (picked)="course.set($event)" />
          <ui-form-field #k [label]="'development.assign.kind' | transloco">
            <select [id]="k.controlId" (change)="kind.set($any($event.target).value)" data-test="bulk-kind">
              <option value="mandatory" [selected]="kind() === 'mandatory'">{{ 'development.kind.mandatory' | transloco }}</option>
              <option value="recommended" [selected]="kind() === 'recommended'">{{ 'development.kind.recommended' | transloco }}</option>
            </select>
          </ui-form-field>
        }
        @case ('who') {
          <p class="mute">{{ 'development.bulk.whoHint' | transloco }}</p>
          <app-department-select [label]="'development.bulk.addDepartment' | transloco" testId="bulk-department" [withAny]="false" [resetAfterPick]="true" [value]="''" (valueChange)="addDepartment($event)" />
          @if (errors()['who']) { <p class="error" role="alert">{{ errors()['who'] }}</p> }
          <ul class="chips-list" data-test="bulk-departments">
            @for (d of picked(); track d.id) {
              <li class="chip">{{ d.name }} <button type="button" (click)="removeDepartment(d.id)" [attr.aria-label]="'development.bulk.remove' | transloco" data-test="bulk-remove">×</button></li>
            }
          </ul>
        }
        @case ('deadline') {
          <div class="grid">
            <ui-form-field #d [label]="'development.assign.dueOn' | transloco" [error]="errors()['due'] ?? ''">
              <input [id]="d.controlId" type="date" [value]="dueOn()" [min]="today" (input)="dueOn.set($any($event.target).value)" data-test="bulk-due-on" />
            </ui-form-field>
            <ui-form-field #n [label]="'development.assign.dueDays' | transloco" [hint]="'development.assign.dueHint' | transloco">
              <input [id]="n.controlId" type="text" inputmode="numeric" [value]="dueDays()" (input)="dueDays.set($any($event.target).value)" data-test="bulk-due-days" />
            </ui-form-field>
          </div>
        }
        @case ('preview') {
          @if (preview(); as p) {
            <div class="counts" data-test="bulk-preview">
              <span class="chip ok">{{ 'development.bulk.willReceive' | transloco }}: <b data-test="bulk-will">{{ num(p.willReceive) }}</b></span>
              <span class="chip">{{ 'development.bulk.alreadyHave' | transloco }}: <b data-test="bulk-already">{{ num(p.alreadyHave) }}</b></span>
              <span class="chip">{{ 'development.bulk.inactive' | transloco }}: <b data-test="bulk-inactive">{{ num(p.inactive) }}</b></span>
            </div>
            @if (p.names.length) {
              <p class="mute small">{{ 'development.bulk.firstNames' | transloco: { n: p.names.length } }}</p>
              <ul class="names" data-test="bulk-names">@for (n of p.names; track $index) { <li>{{ n }}</li> }</ul>
            }
          } @else { <p class="mute" data-test="bulk-loading">{{ 'app.loading' | transloco }}</p> }
        }
      }
      <ng-container uiDialogActions>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()" data-test="bulk-cancel">{{ 'app.cancel' | transloco }}</button>
        @if (index() > 0) { <button uiButton variant="secondary" type="button" (click)="back()" data-test="bulk-back">{{ 'development.bulk.back' | transloco }}</button> }
        @if (step() === 'preview') {
          <button uiButton variant="primary" type="button" [disabled]="busy() || !preview() || num(preview()!.willReceive) === 0" (click)="confirm()" data-test="bulk-confirm">
            {{ 'development.bulk.confirm' | transloco: { n: num(preview()?.willReceive) } }}
          </button>
        } @else {
          <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="next()" data-test="bulk-next">{{ 'development.bulk.next' | transloco }}</button>
        }
      </ng-container>
    </ui-dialog>
  `,
  styles: `
    .steps { display: flex; gap: 12px; list-style: none; margin: 0; padding: 0; font-size: 12px; color: var(--ui-mute); flex-wrap: wrap; }
    .steps .cur { color: var(--ui-ink); font-weight: 600; } .steps .done { color: var(--ui-ink-2); }
    .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; } input, select { width: 100%; }
    .chips-list { list-style: none; margin: 0; padding: 0; display: flex; gap: 6px; flex-wrap: wrap; }
    .chip { font-size: 12px; background: var(--ui-bg-3); border-radius: 999px; padding: 2px 10px; display: inline-flex; gap: 6px; align-items: center; }
    .chip.ok { background: var(--ui-ok-2, var(--ui-bg-3)); } .chip button { border: 0; background: none; cursor: pointer; padding: 0; font-size: 14px; }
    .counts { display: flex; gap: 8px; flex-wrap: wrap; } .names { margin: 0; padding-left: 18px; font-size: 13px; max-height: 200px; overflow: auto; }
    .mute { color: var(--ui-mute); margin: 0; } .small { font-size: 12px; } .error { color: var(--ui-bad, var(--ui-warn)); font-size: 12px; margin: 0; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class BulkWizard {
  private readonly api = inject(DevelopmentService);
  private readonly org = inject(OrgService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  readonly done = output<void>();
  readonly closed = output<void>();

  protected readonly steps = STEPS;
  protected readonly num = num;
  protected readonly today = kyivToday();
  protected readonly step = signal<Step>('course');
  protected readonly index = computed(() => STEPS.indexOf(this.step()));
  protected readonly courseId = signal('');
  protected readonly course = signal<LearningCourseDto | null>(null);
  protected readonly kind = signal('mandatory');
  protected readonly picked = signal<{ id: string; name: string }[]>([]);
  protected readonly dueOn = signal('');
  protected readonly dueDays = signal('');
  protected readonly preview = signal<LearningBulkPreviewDto | null>(null);
  protected readonly errors = signal<Record<string, string>>({});
  protected readonly busy = signal(false);
  private names = new Map<string, string>();

  constructor() {
    this.org.listDepartments({}, quiet()).subscribe({ next: (l: DepartmentDto[]) => { this.names = new Map(l.map((d) => [d.id, d.name])); }, error: () => undefined });
  }

  protected addDepartment(id: string): void {
    if (!id || this.picked().some((d) => d.id === id)) return;
    this.picked.update((l) => [...l, { id, name: this.names.get(id) ?? id }]);
    this.errors.set({});
  }
  protected removeDepartment(id: string): void { this.picked.update((l) => l.filter((d) => d.id !== id)); }

  private body(): LearningBulkBody {
    const days = numberOrNull(this.dueDays());
    return {
      courseId: this.courseId(), kind: this.kind(), departmentIds: this.picked().map((d) => d.id), positionIds: null,
      dueOn: dateOrNull(this.dueOn()), dueDays: this.dueOn() ? null : days,
    };
  }

  protected back(): void { this.step.set(STEPS[Math.max(0, this.index() - 1)]); this.preview.set(null); }

  protected next(): void {
    const req = this.i18n.translate('development.form.required');
    const e: Record<string, string> = {};
    if (this.step() === 'course' && !this.courseId()) e['course'] = req;
    if (this.step() === 'who' && this.picked().length === 0) e['who'] = this.i18n.translate('development.bulk.departmentsRequired');
    if (this.step() === 'deadline') {
      const days = numberOrNull(this.dueDays());
      if (days !== null && (!Number.isInteger(days) || days < 1 || days > 730)) e['due'] = this.i18n.translate('development.assign.dueDaysInvalid');
      if (this.dueOn() && this.dueOn() < this.today) e['due'] = this.i18n.translate('development.action.dueInPast');
    }
    this.errors.set(e);
    if (Object.keys(e).length) return;
    const to = STEPS[this.index() + 1];
    this.step.set(to);
    if (to === 'preview') this.loadPreview();
  }

  private loadPreview(): void {
    this.preview.set(null);
    this.busy.set(true);
    this.api.previewLearningBulk({ body: this.body() }).subscribe({
      next: (p) => { this.preview.set(p); this.busy.set(false); },
      error: () => { this.busy.set(false); this.step.set('who'); },
    });
  }

  protected confirm(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.createLearningBulk({ body: this.body() }).subscribe({
      next: (r) => {
        this.busy.set(false);
        this.toast.success(this.i18n.translate('development.bulk.done', { created: num(r.created), skipped: num(r.skippedExisting) + num(r.skippedInactive) }));
        this.done.emit();
      },
      error: () => this.busy.set(false),
    });
  }
}
