import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { LearningImportReportDto } from 'api';

const SHOWN = 100;

/** Підсумок обміну: скільки створено, змінено, архівовано й які рядки не прийнято. */
@Component({
  selector: 'app-lms-report',
  imports: [TranslocoPipe],
  template: `
    @let r = report();
    <section aria-live="polite" data-test="lms-report">
      <h3>{{ (r.confirmationRequired ? 'devAdmin.lms.report.refused' : r.dryRun ? 'devAdmin.lms.report.checked' : 'devAdmin.lms.report.applied') | transloco }}</h3>
      <dl>@for (k of keys; track k) { <dt>{{ 'devAdmin.lms.report.' + k | transloco }}</dt><dd class="ui-mono">{{ r[k] }}</dd> }</dl>
      @if (rows().length) {
        <h3>{{ 'devAdmin.lms.report.errors' | transloco }}</h3>
        <ul data-test="lms-errors">
          @for (e of rows().slice(0, max); track $index) { <li>{{ 'devAdmin.lms.report.row' | transloco: { sheet: ('devAdmin.lms.import.' + e.sheet | transloco), row: e.row } }}: {{ 'devAdmin.lms.rowError.' + e.code | transloco }}</li> }
        </ul>
        @if (rows().length > max) { <p class="ui-mute">{{ 'devAdmin.lms.report.moreErrors' | transloco: { n: rows().length - max } }}</p> }
      }
    </section>
  `,
  styles: `
    section { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 10px 12px; font-size: 13px; display: flex; flex-direction: column; gap: 8px; }
    h3 { font-size: 14px; font-weight: 600; } dl { display: grid; grid-template-columns: 180px auto; gap: 4px 12px; margin: 0; } dt { color: var(--ui-mute); } dd { margin: 0; }
    ul { margin: 0; padding-left: 18px; max-height: 240px; overflow: auto; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LmsReport {
  readonly report = input.required<LearningImportReportDto>();
  protected readonly max = SHOWN;
  protected readonly keys = ['created', 'updated', 'unchanged', 'archived', 'restored', 'rejected'] as const;
  /** Рядок 0 — не рядок файла, а ознака «потрібне підтвердження»: її показує окремий прапорець. */
  protected readonly rows = computed(() => this.report().errors.filter((e) => Number(e.row) > 0));
}
