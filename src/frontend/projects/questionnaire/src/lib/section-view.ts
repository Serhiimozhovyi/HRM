import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { DEFAULT_LABELS, QField, QSection, QuestionnaireLabels } from './model';

interface Row { label: string; text: string; empty: boolean; corrected: boolean; rows?: Row[][]; item?: string; }

/**
 * Розділ анкети для читання (кадровик, СБ): підписи й значення за шаблоном, списки записами, позначка
 * «виправлено кадровиком» біля змінених полів. `corrections` — шляхи виду `personal.tax_id`, `education.education[0].city`.
 */
@Component({
  selector: 'ui-questionnaire-view',
  template: `
    <dl [attr.data-test]="'view-' + section().id">
      @for (r of rows(); track r.label) {
        @if (r.rows) {
          <dt class="list-title">{{ r.label }}</dt>
          <dd class="list">
            @for (item of r.rows; track $index) {
              <div class="item" [attr.data-test]="'view-' + section().id + '-' + $index">
                <strong>{{ labels().record }} {{ $index + 1 }}</strong>
                <dl>
                  @for (c of item; track c.label) {
                    <dt>{{ c.label }}</dt>
                    <dd [class.mute]="c.empty">{{ c.text }}@if (c.corrected) { <span class="fix">{{ labels().corrected }}</span> }</dd>
                  }
                </dl>
              </div>
            } @empty { <span class="mute">{{ labels().empty }}</span> }
          </dd>
        } @else {
          <dt>{{ r.label }}</dt>
          <dd [class.mute]="r.empty">{{ r.text }}@if (r.corrected) { <span class="fix">{{ labels().corrected }}</span> }</dd>
        }
      }
    </dl>
  `,
  styles: `
    dl { display: grid; grid-template-columns: minmax(160px, 260px) 1fr; gap: 6px 16px; margin: 0; font-size: 13px; }
    dt { color: var(--ui-mute); }
    dd { margin: 0; white-space: pre-wrap; overflow-wrap: anywhere; }
    .mute { color: var(--ui-mute-2); }
    .list-title { grid-column: 1 / -1; font-weight: 600; color: var(--ui-ink-2); margin-top: 6px; }
    .list { grid-column: 1 / -1; display: flex; flex-direction: column; gap: 8px; }
    .item { background: var(--ui-bg-2); border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px 12px; display: flex; flex-direction: column; gap: 6px; }
    .fix { margin-left: 8px; font-size: 11px; background: var(--ui-warn-2); color: var(--ui-warn); border-radius: 999px; padding: 1px 8px; white-space: nowrap; }
    @media (max-width: 640px) { dl { grid-template-columns: 1fr; gap: 0; } dt { margin-top: 8px; } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class UiQuestionnaireView {
  readonly section = input.required<QSection>();
  readonly data = input<unknown>({});
  readonly corrections = input<readonly string[]>([]);
  readonly labels = input<QuestionnaireLabels>(DEFAULT_LABELS);

  protected readonly rows = computed(() => this.build(this.section().fields, this.data(), this.section().id));

  private build(fields: readonly QField[], data: unknown, base: string): Row[] {
    const obj = (typeof data === 'object' && data !== null ? data : {}) as Record<string, unknown>;
    const fixed = new Set(this.corrections());
    const out: Row[] = [];
    for (const f of fields) {
      const path = `${base}.${f.key}`;
      const value = obj[f.key];
      if (f.type === 'list') {
        const items = Array.isArray(value) ? value : [];
        out.push({ label: f.label, text: '', empty: items.length === 0, corrected: false, rows: items.map((it, i) => this.build(f.items ?? [], it, `${path}[${i}]`)) });
        continue;
      }
      const text = this.format(f, value);
      out.push({ label: f.label, text: text === '' ? this.labels().empty : text, empty: text === '', corrected: fixed.has(path) });
    }
    return out;
  }

  private format(f: QField, value: unknown): string {
    if (value == null || value === '') return f.type === 'checkbox' ? this.labels().no : '';
    if (f.type === 'checkbox') return value === true ? this.labels().yes : this.labels().no;
    const text = String(value);
    if (f.type === 'select') return f.options?.find((o) => o.value === text)?.label ?? text;
    if (f.type === 'date' && /^\d{4}-\d{2}-\d{2}$/.test(text)) return `${text.slice(8)}.${text.slice(5, 7)}.${text.slice(0, 4)}`;
    return text;
  }
}
