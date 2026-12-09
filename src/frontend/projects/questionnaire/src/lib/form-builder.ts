import { AbstractControl, FormArray, FormControl, FormGroup } from '@angular/forms';
import { QDocumentKind, QField, QRequiredWhen, QSection } from './model';

export type SectionGroup = FormGroup<Record<string, AbstractControl>>;

/** Значення з бекенду (розшифровані, без порожніх) → контроли форми. Невідомі ключі ігноруються. */
export function buildGroup(fields: readonly QField[], data: unknown): SectionGroup {
  const obj = isObject(data) ? data : {};
  const controls: Record<string, AbstractControl> = {};
  for (const f of fields) controls[f.key] = buildControl(f, obj[f.key]);
  return new FormGroup(controls);
}

function buildControl(field: QField, value: unknown): AbstractControl {
  if (field.type === 'checkbox') return new FormControl(value === true, { nonNullable: true });
  if (field.type === 'list') {
    const rows = Array.isArray(value) ? value : [];
    return new FormArray(rows.map((r) => buildGroup(field.items ?? [], r)));
  }
  return new FormControl(value == null ? '' : String(value), { nonNullable: true });
}

/** Порожній запис списку (для кнопки «Додати»). */
export function emptyItem(field: QField): SectionGroup {
  return buildGroup(field.items ?? [], {});
}

/**
 * Поле з `requiredWhen` без `required` показується лише коли умова справджується (сусіднє поле того ж розділу
 * має потрібне значення). Умова на інший розділ не ховає поле.
 */
export function isFieldVisible(field: QField, group: AbstractControl | null | undefined): boolean {
  const when = field.requiredWhen;
  if (!when || field.required || when.section) return true;
  return group?.get(when.field)?.value === when.value;
}

export function isFieldRequired(field: QField, group: AbstractControl | null | undefined): boolean {
  if (field.required) return true;
  const when = field.requiredWhen;
  return !!when && !when.section && group?.get(when.field)?.value === when.value;
}

/** Обов'язковість виду документа: `required` або умова на поле будь-якого розділу (за потреби — з поточного). */
export function isDocumentRequired(kind: QDocumentKind, forms: Record<string, AbstractControl>, currentSection: string): boolean {
  if (kind.required) return true;
  const when: QRequiredWhen | null | undefined = kind.requiredWhen;
  if (!when) return false;
  return forms[when.section ?? currentSection]?.get(when.field)?.value === when.value;
}

/** Значення форми → тіло `PUT sections/{id}`: лише видимі й непорожні поля; `false` у прапорці не надсилається. */
export function toPayload(fields: readonly QField[], group: AbstractControl): Record<string, unknown> {
  const result: Record<string, unknown> = {};
  for (const f of fields) {
    if (!isFieldVisible(f, group)) continue;
    const control = group.get(f.key);
    if (!control) continue;
    if (f.type === 'checkbox') {
      if (control.value === true) result[f.key] = true;
    } else if (f.type === 'list') {
      const rows = ((control as FormArray).controls as AbstractControl[])
        .map((row) => toPayload(f.items ?? [], row))
        .filter((row) => Object.keys(row).length > 0);
      if (rows.length > 0) result[f.key] = rows;
    } else {
      const text = String(control.value ?? '').trim();
      if (text !== '') result[f.key] = text;
    }
  }
  return result;
}

/** Розділи з полями, які кандидат заповнює формою (без «Документи»). */
export function formSections(sections: readonly QSection[]): QSection[] {
  return sections.filter((s) => s.fields.length > 0);
}

/** Скільки обов'язкових видимих полів розділу не заповнено (для позначок кроків). Списки: потрібен хоча б `minItems`. */
export function missingRequired(fields: readonly QField[], group: AbstractControl): number {
  let missing = 0;
  for (const f of fields) {
    if (!isFieldVisible(f, group) || !isFieldRequired(f, group)) continue;
    const control = group.get(f.key);
    if (!control) continue;
    if (f.type === 'checkbox') missing += control.value === true ? 0 : 1;
    else if (f.type === 'list') missing += (control as FormArray).length >= Math.max(1, Number(f.minItems ?? 0)) ? 0 : 1;
    else missing += String(control.value ?? '').trim() === '' ? 1 : 0;
  }
  return missing;
}

function isObject(v: unknown): v is Record<string, unknown> {
  return typeof v === 'object' && v !== null && !Array.isArray(v);
}
