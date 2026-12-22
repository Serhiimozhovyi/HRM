import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { EngagementDepartmentDto, EngagementPositionDto, EngagementService, KpiGoalDto, KpiPositionDto } from 'api';
import { of, switchMap } from 'rxjs';
import { UiButton, UiDialog, UiDrawer, UiFormField, UiToastService } from 'ui';
import { FORM_STYLES, problemText, quiet } from './engagement-common';

/** Що відкрито: новий показник (посаду може бути вже обрано) або наявний. */
export interface KpiFormTarget { goal: KpiGoalDto | null; position?: KpiPositionDto }

/** Число з поля: кома чи крапка; `null` — порожньо, `NaN` — не число. */
export const parseNumber = (v: string): number | null => (v.trim() === '' ? null : Number(v.replace(/\s/g, '').replace(',', '.')));

/** Показник посади: ціль і вага, а для наявного ще факт із приміткою. */
@Component({
  selector: 'app-kpi-form',
  imports: [TranslocoPipe, UiDrawer, UiDialog, UiButton, UiFormField],
  template: `
    <ui-drawer [title]="(goal() ? 'engagement.kpi.edit' : 'engagement.kpi.add') | transloco" [width]="520" (closed)="closed.emit()">
      <form id="kpi-form" class="form" (submit)="$event.preventDefault(); save()">
        @if (target().position; as p) { <p class="hint" data-test="kpi-for">{{ p.positionName }}, {{ p.departmentName }}, {{ year() }}</p> }
        @else {
          <ui-form-field #d [label]="'engagement.department' | transloco" [required]="true" [error]="submitted() && !department() ? ('app.required' | transloco) : ''">
            <select [id]="d.controlId" (change)="pick($any($event.target).value)" data-test="kpi-department">
              <option value="">{{ 'engagement.choose' | transloco }}</option>
              @for (x of departments(); track x.id) { <option [value]="x.id" [selected]="x.id === department()">{{ x.name }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field #p [label]="'engagement.kpi.position' | transloco" [required]="true" [hint]="positions()?.length === 0 ? ('engagement.kpi.noPositions' | transloco) : ''"
            [error]="submitted() && department() && !position() ? ('app.required' | transloco) : ''">
            <select [id]="p.controlId" [disabled]="!positions()?.length" (change)="position.set($any($event.target).value)" data-test="kpi-position-select">
              <option value="">{{ 'engagement.choose' | transloco }}</option>
              @for (x of positions() ?? []; track x.id) { <option [value]="x.id">{{ x.name }}</option> }
            </select>
          </ui-form-field>
        }
        @if (goal()) {
          <div class="two">
            <ui-form-field #a [label]="'engagement.kpi.actualNow' | transloco: { unit: unit() }" [error]="actualBad() ? ('engagement.kpi.numberBad' | transloco) : ''">
              <input [id]="a.controlId" inputmode="decimal" [value]="actual()" (input)="actual.set($any($event.target).value)" data-test="kpi-actual" />
            </ui-form-field>
            <ui-form-field #n [label]="'engagement.kpi.note' | transloco"><input [id]="n.controlId" maxlength="1000" [value]="note()" (input)="note.set($any($event.target).value)" /></ui-form-field>
          </div>
        }
        <ui-form-field #t [label]="'engagement.kpi.goal' | transloco" [required]="true" [error]="submitted() && !title().trim() ? ('app.required' | transloco) : ''">
          <input [id]="t.controlId" maxlength="300" [value]="title()" (input)="title.set($any($event.target).value)" data-test="kpi-title" />
        </ui-form-field>
        <div class="two">
          <ui-form-field #g [label]="'engagement.kpi.target' | transloco" [required]="true" [error]="submitted() && targetBad() ? ('engagement.kpi.targetBad' | transloco) : ''">
            <input [id]="g.controlId" inputmode="decimal" [value]="goalValue()" (input)="goalValue.set($any($event.target).value)" data-test="kpi-target" />
          </ui-form-field>
          <ui-form-field #u [label]="'engagement.kpi.unit' | transloco" [required]="true" [error]="submitted() && !unit().trim() ? ('app.required' | transloco) : ''">
            <input [id]="u.controlId" maxlength="30" [value]="unit()" (input)="unit.set($any($event.target).value)" data-test="kpi-unit" />
          </ui-form-field>
          <ui-form-field #w [label]="'engagement.kpi.weightPercent' | transloco" [required]="true" [error]="submitted() && weightBad() ? ('engagement.kpi.weightBad' | transloco) : ''">
            <input [id]="w.controlId" type="number" min="1" max="100" [value]="weight()" (input)="weight.set($any($event.target).value)" data-test="kpi-weight" />
          </ui-form-field>
          <ui-form-field #r [label]="'engagement.kpi.better' | transloco">
            <select [id]="r.controlId" (change)="direction.set($any($event.target).value)" data-test="kpi-direction">
              @for (x of ['up', 'down']; track x) { <option [value]="x" [selected]="x === direction()">{{ 'engagement.kpi.dir.' + x | transloco }}</option> }
            </select>
          </ui-form-field>
        </div>
        @if (error()) { <p class="error" role="alert" data-test="kpi-error">{{ error() }}</p> }
      </form>
      <div uiDrawerActions class="row">
        <button uiButton variant="primary" type="submit" form="kpi-form" [disabled]="busy()" data-test="kpi-save">{{ 'app.save' | transloco }}</button>
        <button uiButton variant="ghost" type="button" (click)="closed.emit()">{{ 'app.cancel' | transloco }}</button>
        @if (goal()) { <button uiButton variant="ghost" type="button" (click)="removing.set(true)" data-test="kpi-delete">{{ 'engagement.delete' | transloco }}</button> }
      </div>
    </ui-drawer>
    @if (removing()) {
      <ui-dialog [title]="'engagement.kpi.deleteTitle' | transloco" (closed)="removing.set(false)">
        <p>{{ 'engagement.kpi.deleteText' | transloco }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="removing.set(false)">{{ 'app.back' | transloco }}</button>
        <button uiDialogActions uiButton variant="danger" type="button" [disabled]="busy()" (click)="remove()">{{ 'engagement.delete' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: FORM_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class KpiForm implements OnInit {
  readonly target = input.required<KpiFormTarget>();
  readonly year = input.required<number>();
  readonly departments = input.required<readonly EngagementDepartmentDto[]>();
  readonly preset = input<string | null>(null);
  readonly closed = output<void>();
  readonly saved = output<void>();

  private readonly api = inject(EngagementService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly goal = computed(() => this.target().goal);
  protected readonly department = signal('');
  protected readonly position = signal('');
  protected readonly positions = signal<EngagementPositionDto[] | null>(null);
  protected readonly title = signal('');
  protected readonly unit = signal('%');
  protected readonly goalValue = signal('');
  protected readonly weight = signal('');
  protected readonly direction = signal('up');
  protected readonly actual = signal('');
  protected readonly note = signal('');
  protected readonly submitted = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly removing = signal(false);
  protected readonly targetBad = computed(() => !((parseNumber(this.goalValue()) ?? 0) > 0));
  protected readonly weightBad = computed(() => { const w = Number(this.weight()); return !Number.isInteger(w) || w < 1 || w > 100; });
  protected readonly actualBad = computed(() => { const a = parseNumber(this.actual()); return a !== null && !(a >= 0); });

  ngOnInit(): void {
    const { goal: g, position: p } = this.target();
    if (p) { this.department.set(p.departmentId); this.position.set(p.positionId); }
    else if (this.departments().some((d) => d.id === this.preset())) this.pick(this.preset()!);
    if (!g) return;
    const text = (v: number | string | null) => (v === null ? '' : String(v).replace('.', ','));
    this.title.set(g.title); this.unit.set(g.unit); this.goalValue.set(text(g.target)); this.weight.set(String(g.weight)); this.direction.set(g.direction);
    this.actual.set(text(g.actual)); this.note.set(g.note ?? '');
  }

  protected pick(id: string): void {
    this.department.set(id);
    this.position.set('');
    this.positions.set(null);
    if (!id) return;
    this.api.listKpiPositions({ departmentId: id }, quiet()).subscribe({
      next: (l) => { if (id === this.department()) this.positions.set(l); },
      error: (e: unknown) => { if (id === this.department()) this.error.set(problemText(this.i18n, e)); },
    });
  }

  protected save(): void {
    this.submitted.set(true);
    if (this.busy() || !this.title().trim() || !this.unit().trim() || this.targetBad() || this.weightBad() || this.actualBad() || !this.department() || !this.position()) return;
    const g = this.goal();
    const body = { title: this.title().trim(), unit: this.unit().trim(), direction: this.direction(), weight: Number(this.weight()), target: parseNumber(this.goalValue())! };
    this.busy.set(true);
    this.error.set('');
    const actual = parseNumber(this.actual()), note = this.note().trim() || null;
    // Факт — окремий запит: дата факту змінюється, лише коли змінили сам факт чи примітку.
    const factChanged = !!g && (actual !== (g.actual === null ? null : Number(g.actual)) || note !== g.note);
    const call = g
      ? this.api.updateKpi({ id: g.id, body }, quiet()).pipe(switchMap((r) => (factChanged ? this.api.setKpiActual({ id: g.id, body: { actual, note } }, quiet()) : of(r))))
      : this.api.createKpi({ body: { ...body, year: this.year(), departmentId: this.department(), positionId: this.position() } }, quiet());
    call.subscribe({
      next: () => { this.toast.success(this.i18n.translate('engagement.saved')); this.saved.emit(); },
      error: (e: unknown) => { this.busy.set(false); this.error.set(problemText(this.i18n, e)); },
    });
  }

  protected remove(): void {
    const g = this.goal();
    if (!g || this.busy()) return;
    this.busy.set(true);
    this.api.deleteKpi({ id: g.id }, quiet()).subscribe({
      next: () => { this.toast.success(this.i18n.translate('engagement.deleted')); this.saved.emit(); },
      error: (e: unknown) => { this.busy.set(false); this.removing.set(false); this.error.set(problemText(this.i18n, e)); },
    });
  }
}
