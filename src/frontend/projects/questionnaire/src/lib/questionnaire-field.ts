import { ChangeDetectionStrategy, Component, computed, effect, input, signal } from '@angular/core';
import { AbstractControl, FormArray, FormControl, ReactiveFormsModule } from '@angular/forms';
import { UiButton, UiDateInput, UiFormField, UiIcon } from 'ui';
import { emptyItem, isFieldRequired, isFieldVisible } from './form-builder';
import { DEFAULT_LABELS, QField, QuestionnaireLabels } from './model';

/**
 * Поле анкети за описом шаблону: текст, дата, email, телефон, вибір, прапорець, список записів (рекурсивно).
 * `path` — шлях помилок бекенду (`personal.tax_id`, `education.education[0].institution`); `errors` — мапа
 * «шлях → повідомлення» з відповіді 400.
 */
@Component({
  selector: 'ui-questionnaire-field',
  imports: [ReactiveFormsModule, UiFormField, UiDateInput, UiButton, UiIcon], // рекурсія (список → записи → поля): компонент посилається на власний селектор
  template: `
    @if (visible()) {
      @switch (field().type) {
        @case ('list') {
          <fieldset class="list" [attr.data-test]="path()">
            <legend>{{ field().label }}@if (required()) {<span class="req" aria-hidden="true"> *</span>}</legend>
            @for (row of rows(); track row; let i = $index) {
              <div class="item" [attr.data-test]="path() + '[' + i + ']'">
                <div class="item-head">
                  <strong>{{ labels().record }} {{ i + 1 }}</strong>
                  <button uiButton variant="ghost" size="sm" type="button" (click)="remove(i)" [attr.data-test]="path() + '.remove'">
                    <ui-icon name="x" /> {{ labels().remove }}
                  </button>
                </div>
                <div class="grid">
                  @for (child of field().items ?? []; track child.key) {
                    <ui-questionnaire-field [field]="child" [control]="row.get(child.key)!" [group]="row"
                                            [path]="path() + '[' + i + '].' + child.key" [errors]="errors()" [labels]="labels()"
                                            [class.wide]="child.type === 'textArea'" />
                  }
                </div>
              </div>
            }
            @if (error()) { <span class="error" role="alert">{{ error() }}</span> }
            @if (canAdd()) {
              <button uiButton type="button" size="sm" (click)="add()" [attr.data-test]="path() + '.add'">
                <ui-icon name="plus" /> {{ labels().add }}
              </button>
            }
          </fieldset>
        }
        @case ('checkbox') {
          <div class="check">
            <label>
              <input type="checkbox" [formControl]="asControl()" [attr.data-test]="path()" [attr.aria-invalid]="error() ? 'true' : null" />
              <span>{{ field().label }}@if (required()) {<span class="req" aria-hidden="true"> *</span>}</span>
            </label>
            @if (error()) { <span class="error" role="alert">{{ error() }}</span> }
          </div>
        }
        @default {
          <ui-form-field #f [label]="field().label" [hint]="field().hint ?? ''" [error]="error()" [required]="required()">
            @switch (field().type) {
              @case ('textArea') {
                <textarea [id]="f.controlId" [formControl]="asControl()" rows="3" [attr.maxlength]="maxLength()"
                          [attr.data-test]="path()" [attr.aria-invalid]="error() ? 'true' : null"></textarea>
              }
              @case ('select') {
                <select [id]="f.controlId" [formControl]="asControl()" [attr.data-test]="path()" [attr.aria-invalid]="error() ? 'true' : null">
                  <option value="">{{ labels().choose }}</option>
                  @for (o of field().options ?? []; track o.value) { <option [value]="o.value">{{ o.label }}</option> }
                </select>
              }
              @case ('date') {
                <ui-date-input [inputId]="f.controlId" [formControl]="asControl()" [attr.data-test]="path()" [invalid]="!!error()" />
              }
              @default {
                <input [id]="f.controlId" [type]="inputType()" [formControl]="asControl()" [attr.maxlength]="maxLength()"
                       [attr.autocomplete]="autocomplete()" [attr.inputmode]="inputMode()"
                       [attr.data-test]="path()" [attr.aria-invalid]="error() ? 'true' : null" />
              }
            }
          </ui-form-field>
        }
      }
    }
  `,
  styles: `
    :host { display: block; min-width: 0; }
    .list { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 10px 12px 12px; margin: 0; display: flex; flex-direction: column; gap: 10px; min-width: 0; }
    legend { font-size: 13px; font-weight: 600; padding: 0 6px; }
    .item { background: var(--ui-bg-2); border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 10px 12px; display: flex; flex-direction: column; gap: 10px; }
    .item-head { display: flex; align-items: center; justify-content: space-between; font-size: 13px; }
    .grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 12px; }
    .grid .wide { grid-column: 1 / -1; }
    .check label { display: flex; gap: 10px; align-items: flex-start; font-size: 13px; line-height: 1.4; cursor: pointer; }
    .check input { margin-top: 2px; width: 18px; height: 18px; flex: none; accent-color: var(--ui-acc); }
    .req { color: var(--ui-bad); }
    .error { font-size: 12px; color: var(--ui-bad); display: block; margin-top: 4px; }
    @media (max-width: 640px) { .grid { grid-template-columns: minmax(0, 1fr); } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UiQuestionnaireField {
  readonly field = input.required<QField>();
  readonly control = input.required<AbstractControl>();
  /** Група-«сусіди» для умовних полів (`requiredWhen`). */
  readonly group = input<AbstractControl | null>(null);
  readonly path = input.required<string>();
  readonly errors = input<Record<string, string[]>>({});
  readonly labels = input<QuestionnaireLabels>(DEFAULT_LABELS);

  private readonly rev = signal(0);

  protected readonly visible = computed(() => (this.rev(), isFieldVisible(this.field(), this.group())));
  protected readonly required = computed(() => (this.rev(), isFieldRequired(this.field(), this.group())));
  protected readonly error = computed(() => this.errors()[this.path()]?.[0] ?? '');
  protected readonly rows = computed(() => (this.rev(), this.field().type === 'list' ? (this.control() as FormArray).controls : []));
  protected readonly maxLength = computed(() => (Number(this.field().maxLength ?? 0) || null));
  protected readonly canAdd = computed(() => {
    const max = Number(this.field().maxItems ?? 0) || 20;
    return (this.rev(), this.rows().length < max);
  });
  protected readonly inputType = computed(() => ({ email: 'email', phone: 'tel' } as Record<string, string>)[this.field().type] ?? 'text');
  protected readonly inputMode = computed(() => (this.field().type === 'phone' ? 'tel' : null));
  protected readonly autocomplete = computed(() => (this.field().type === 'email' ? 'email' : this.field().type === 'phone' ? 'tel' : 'off'));

  constructor() {
    // Умовні поля залежать від сусідів: перераховуємо видимість при кожній зміні значень групи.
    effect((onCleanup) => {
      const sub = this.group()?.valueChanges.subscribe(() => this.rev.update((n) => n + 1));
      onCleanup(() => sub?.unsubscribe());
    });
  }

  protected asControl(): FormControl { return this.control() as FormControl; }

  protected add(): void {
    (this.control() as FormArray).push(emptyItem(this.field()));
    this.rev.update((n) => n + 1);
  }

  protected remove(index: number): void {
    (this.control() as FormArray).removeAt(index);
    this.control().markAsDirty();
    this.rev.update((n) => n + 1);
  }
}
