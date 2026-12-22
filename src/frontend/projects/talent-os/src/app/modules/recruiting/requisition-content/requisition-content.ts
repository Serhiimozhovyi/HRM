import { ChangeDetectionStrategy, ChangeDetectorRef, Component, DestroyRef, OnInit, inject, input } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormArray, FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { UiButton, UiDateInput, UiFormField } from 'ui';

export type VacancyType = 'permanent' | 'temporary' | 'maternity' | 'replacement_of_mobilized';
export const VACANCY_TYPES: VacancyType[] = ['permanent', 'temporary', 'maternity', 'replacement_of_mobilized'];

/** Додаткове поле заявки (БВ-2): набір задає шаблон, автор може додати свої. */
export interface CustomField { label: string; value: string; required: boolean; }

export interface RequisitionContent {
  comment: string; description: string; responsibilities: string; requirements: string; conditions: string;
  jobInstruction: string; competencies: string; corporateCompetencies: string;
  vacancyType: VacancyType; expectedReturnDate: string; reservationNeeded: boolean; custom: CustomField[];
}

const KNOWN = ['comment', 'description', 'responsibilities', 'requirements', 'conditions', 'jobInstruction', 'competencies',
  'corporateCompetencies', 'vacancyType', 'expectedReturnDate', 'reservationNeeded', 'custom'];
const LISTS = ['responsibilities', 'requirements', 'competencies', 'corporateCompetencies'] as const;
const TEXTS = ['description', 'conditions', 'jobInstruction', 'comment'] as const;

const lines = (text: string): string[] => text.split('\n').map((l) => l.trim()).filter(Boolean);

/** Поля БВ-1 для jsonb `fields`. `previous` — збережені поля заявки: ключі, яких форма не знає, лишаються без змін. */
export function buildFields(v: RequisitionContent, previous?: unknown): Record<string, unknown> {
  const kept = previous && typeof previous === 'object'
    ? Object.fromEntries(Object.entries(previous as Record<string, unknown>).filter(([k]) => !KNOWN.includes(k))) : {};
  const fields: Record<string, unknown> = { ...kept, vacancyType: v.vacancyType, reservationNeeded: v.reservationNeeded };
  for (const key of TEXTS) if (v[key].trim()) fields[key] = v[key].trim();
  for (const key of LISTS) if (lines(v[key]).length) fields[key] = lines(v[key]);
  if (v.vacancyType !== 'permanent' && v.expectedReturnDate) fields['expectedReturnDate'] = v.expectedReturnDate;
  const custom = v.custom.filter((c) => c.label.trim()).map((c) => ({ label: c.label.trim(), value: c.value.trim(), required: c.required }));
  if (custom.length) fields['custom'] = custom;
  return fields;
}

/** Зворотне до `buildFields`: збережені поля → значення форми. */
export function readFields(fields: unknown): RequisitionContent {
  const f = (fields && typeof fields === 'object' ? fields : {}) as Record<string, unknown>;
  const text = (key: string): string => {
    const v = f[key];
    if (Array.isArray(v)) return v.filter((x) => typeof x === 'string').join('\n');
    return typeof v === 'string' ? v : '';
  };
  const type = f['vacancyType'] as VacancyType;
  return {
    comment: text('comment'), description: text('description'), responsibilities: text('responsibilities'), requirements: text('requirements'),
    conditions: text('conditions'), jobInstruction: text('jobInstruction'), competencies: text('competencies'),
    corporateCompetencies: text('corporateCompetencies'),
    vacancyType: VACANCY_TYPES.includes(type) ? type : 'permanent', expectedReturnDate: text('expectedReturnDate'),
    reservationNeeded: f['reservationNeeded'] === true, custom: customFields(f),
  };
}

export function customFields(fields: unknown): CustomField[] {
  const list = (fields as Record<string, unknown> | null | undefined)?.['custom'];
  if (!Array.isArray(list)) return [];
  return list.filter((c) => c && typeof c === 'object' && typeof c.label === 'string')
    .map((c) => ({ label: c.label, value: typeof c.value === 'string' ? c.value : '', required: c.required === true }));
}

const customGroup = (c: CustomField) => new FormGroup({
  label: new FormControl(c.label, { nonNullable: true, validators: [Validators.required, Validators.maxLength(200)] }),
  value: new FormControl(c.value, { nonNullable: true, validators: [Validators.maxLength(4000)] }),
  required: new FormControl(c.required, { nonNullable: true }),
});

/** `strict` — заявка: опис і вимоги обов'язкові; шаблон може лишити їх порожніми. */
export function contentForm(strict: boolean) {
  const text = (required = false, max = 4000) =>
    new FormControl('', { nonNullable: true, validators: [Validators.maxLength(max), ...(required ? [Validators.required] : [])] });
  return new FormGroup({
    comment: text(), description: text(strict), responsibilities: text(), requirements: text(strict), conditions: text(),
    jobInstruction: text(false, 20000), competencies: text(), corporateCompetencies: text(),
    vacancyType: new FormControl<VacancyType>('permanent', { nonNullable: true }),
    expectedReturnDate: new FormControl('', { nonNullable: true }),
    reservationNeeded: new FormControl(false, { nonNullable: true }),
    custom: new FormArray<ReturnType<typeof customGroup>>([]),
  });
}
export type ContentForm = ReturnType<typeof contentForm>;

export function fillContent(form: ContentForm, content: RequisitionContent): void {
  const { custom, ...rest } = content;
  form.patchValue(rest);
  form.controls.custom.clear();
  custom.forEach((c) => form.controls.custom.push(customGroup(c)));
}

/** Для тимчасової, декретної вакансії й заміщення мобілізованого очікувана дата повернення обов'язкова (БВ-1). */
export const returnDateMissing = (form: ContentForm): boolean =>
  form.controls.vacancyType.value !== 'permanent' && !form.controls.expectedReturnDate.value;

/** Зміст заявки: спільні поля для нової заявки, правки чернетки й шаблону. */
@Component({
  selector: 'app-requisition-content',
  imports: [ReactiveFormsModule, TranslocoPipe, UiFormField, UiButton, UiDateInput],
  template: `
    <div class="content" [formGroup]="form()">
      <ui-form-field #vt [label]="'requisitions.form.vacancyType' | transloco" [required]="true">
        <select [id]="vt.controlId" formControlName="vacancyType" data-test="vacancy-type">
          @for (t of vacancyTypes; track t) { <option [value]="t">{{ 'requisitions.vacancyType.' + t | transloco }}</option> }
        </select>
      </ui-form-field>
      @if (!template() && form().controls.vacancyType.value !== 'permanent') {
        <ui-form-field #rd [label]="'requisitions.form.expectedReturnDate' | transloco" [required]="true"
          [hint]="'requisitions.form.expectedReturnDateHint' | transloco" [error]="returnDateErr()">
          <ui-date-input [inputId]="rd.controlId" formControlName="expectedReturnDate" data-test="return-date" />
        </ui-form-field>
      }
      <label class="check">
        <input type="checkbox" formControlName="reservationNeeded" data-test="reservation" />
        {{ 'requisitions.form.reservationNeeded' | transloco }}
      </label>
      @for (a of areas; track a.key) {
        <ui-form-field #ff [label]="'requisitions.form.' + a.key | transloco" [required]="!!a.required && !template()"
          [hint]="a.list ? ('requisitions.form.linesHint' | transloco) : ''" [error]="err(a.key)">
          <textarea [id]="ff.controlId" [formControlName]="a.key" [rows]="a.rows" [attr.data-test]="a.key"></textarea>
        </ui-form-field>
      }
      <section class="custom" formArrayName="custom" data-test="custom-fields">
        <h2>{{ 'requisitions.form.custom' | transloco }}</h2>
        <p class="ui-mute">{{ (template() ? 'requisitions.form.customTemplateHint' : 'requisitions.form.customHint') | transloco }}</p>
        @for (c of form().controls.custom.controls; track c; let i = $index) {
          <div class="item" [formGroupName]="i">
            <ui-form-field #cl [label]="'requisitions.form.customLabel' | transloco" [required]="true">
              <input [id]="cl.controlId" type="text" maxlength="200" formControlName="label" data-test="custom-label" />
            </ui-form-field>
            <ui-form-field #cv [label]="'requisitions.form.customValue' | transloco" [required]="c.controls.required.value && !template()">
              <input [id]="cv.controlId" type="text" maxlength="4000" formControlName="value" data-test="custom-value" />
            </ui-form-field>
            @if (template()) {
              <label class="check"><input type="checkbox" formControlName="required" />{{ 'requisitions.form.customRequired' | transloco }}</label>
            }
            @if (template() || !c.controls.required.value) {
              <button uiButton variant="ghost" type="button" (click)="form().controls.custom.removeAt(i)">{{ 'requisitions.form.customRemove' | transloco }}</button>
            }
          </div>
        }
        @if (form().controls.custom.length < 20) {
          <button uiButton variant="secondary" type="button" (click)="addCustom()" data-test="custom-add">{{ 'requisitions.form.customAdd' | transloco }}</button>
        }
      </section>
    </div>
  `,
  styles: `
    .content, .custom { display: flex; flex-direction: column; gap: 16px; }
    .custom { gap: 10px; align-items: flex-start; }
    .custom h2 { font-size: 14px; margin: 0; }
    .custom p { margin: 0; font-size: 12px; }
    .item { display: flex; gap: 8px; align-items: flex-end; width: 100%; }
    .item ui-form-field { flex: 1; }
    .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
    .item .check { padding-bottom: 8px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequisitionContentForm implements OnInit {
  readonly form = input.required<ContentForm>();
  readonly template = input(false);
  private readonly i18n = inject(TranslocoService);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);

  /** Форму змінює й власник (шаблон, збережена заявка, «позначити все торкнутим»): перемальовуємо за подіями самої форми. */
  ngOnInit(): void {
    this.form().events.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => this.cdr.markForCheck());
  }

  protected readonly vacancyTypes = VACANCY_TYPES;
  protected readonly areas = [
    { key: 'description', rows: 3, required: true }, { key: 'responsibilities', rows: 4, list: true },
    { key: 'requirements', rows: 4, list: true, required: true }, { key: 'competencies', rows: 3, list: true },
    { key: 'corporateCompetencies', rows: 3, list: true }, { key: 'conditions', rows: 3 },
    { key: 'jobInstruction', rows: 6 }, { key: 'comment', rows: 3 },
  ] as { key: (typeof LISTS)[number] | (typeof TEXTS)[number]; rows: number; list?: boolean; required?: boolean }[];

  protected addCustom(): void {
    this.form().controls.custom.push(customGroup({ label: '', value: '', required: false }));
  }

  protected err(key: (typeof LISTS)[number] | (typeof TEXTS)[number]): string {
    const c = this.form().controls[key];
    if (!c.touched || c.valid) return '';
    return this.i18n.translate(c.hasError('required') ? 'requisitions.form.required' : 'requisitions.form.tooLong');
  }

  protected returnDateErr(): string {
    return this.form().controls.expectedReturnDate.touched && returnDateMissing(this.form()) ? this.i18n.translate('requisitions.form.required') : '';
  }
}
