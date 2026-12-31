import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningCompletionReportDto } from 'api';
import { UiButton, UiDateInput, UiEmptyState, UiFormField, UiToastService } from 'ui';
import { listState } from '../../../core/list-state';
import { ADMIN_STYLES, AdminDepartment, AdminDirectory, ListProblem, errorCode, errorTitle, kyivToday, quiet, saveFile } from './admin-common';
import { AdminProblem } from './admin-parts';

/** «Пройдене навчання» (БВ-7): скільки людей, курсів і годин за період за підприємством і напрямом; поіменно — у файлі Excel. */
@Component({
  selector: 'app-completed-report',
  imports: [TranslocoPipe, UiButton, UiDateInput, UiEmptyState, UiFormField, AdminProblem],
  template: `
    <div class="row bar">
      <ui-form-field #ff [label]="'devAdmin.completed.from' | transloco"><ui-date-input [inputId]="ff.controlId" [value]="from()" (valueChange)="set({ from: $event })" data-test="cr-from" /></ui-form-field>
      <ui-form-field #ft [label]="'devAdmin.completed.to' | transloco"><ui-date-input [inputId]="ft.controlId" [value]="to()" (valueChange)="set({ to: $event })" data-test="cr-to" /></ui-form-field>
      <ui-form-field #fd [label]="'devAdmin.department' | transloco">
        <select [id]="fd.controlId" (change)="set({ department: $any($event.target).value })" data-test="cr-department">
          <option value="">{{ 'devAdmin.anyDepartment' | transloco }}</option>
          @for (d of departments(); track d.id) { <option [value]="d.id" [selected]="d.id === ls.v('department')">{{ pad(d.depth) }}{{ d.name }}</option> }
        </select>
      </ui-form-field>
      <button uiButton type="button" class="push" [disabled]="exporting() || !data()?.rows?.length" (click)="export()" data-test="cr-export">{{ 'devAdmin.completed.export' | transloco }}</button>
    </div>
    @if (problem(); as p) { <app-admin-problem [kind]="p" [list]="this" /> }
    @else if (message(); as m) { <p class="warn" role="alert" data-test="cr-message">{{ m }}</p> }
    @else if (data(); as d) {
      @if (d.rows.length === 0) {
        <ui-empty-state icon="graduation" [title]="'devAdmin.completed.empty' | transloco" [description]="'devAdmin.completed.emptyText' | transloco" data-test="cr-empty" />
      } @else {
        <p class="total" data-test="cr-total">{{ 'devAdmin.completed.total' | transloco: { people: d.people, n: d.completions, hours: d.hours } }}</p>
        <table class="grid" data-test="cr-table" [attr.aria-busy]="loading()">
          <caption class="ui-sr-only">{{ 'devAdmin.tab.completed' | transloco }}</caption>
          <thead><tr>
            <th scope="col">{{ 'devAdmin.completed.enterprise' | transloco }}</th><th scope="col">{{ 'devAdmin.completed.direction' | transloco }}</th>
            <th scope="col" class="n">{{ 'devAdmin.completed.people' | transloco }}</th><th scope="col" class="n">{{ 'devAdmin.completed.count' | transloco }}</th><th scope="col" class="n">{{ 'devAdmin.completed.hours' | transloco }}</th>
          </tr></thead>
          <tbody>
            @for (r of d.rows; track r.enterpriseId + r.direction) {
              <tr><td>{{ r.enterpriseName }}</td><td>{{ 'development.types.direction.' + r.direction | transloco }}</td><td class="n">{{ r.people }}</td><td class="n">{{ r.completions }}</td><td class="n">{{ r.hours }}</td></tr>
            }
          </tbody>
        </table>
        <p class="note">{{ 'devAdmin.completed.note' | transloco }}</p>
      }
    } @else { <p class="note" role="status">{{ 'app.loading' | transloco }}</p> }
  `,
  styles: [ADMIN_STYLES, `
    .bar { align-items: flex-end; margin-bottom: 14px; }
    .total { font-weight: 600; margin: 0 0 10px; }
    .grid { width: 100%; border-collapse: collapse; font-size: 13px; margin-bottom: 10px; }
    .grid th, .grid td { padding: 8px 10px; border-bottom: 1px solid var(--ui-line); text-align: left; }
    .grid .n { text-align: right; font-variant-numeric: tabular-nums; }
  `],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CompletedReport implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly dir = inject(AdminDirectory);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly ls = listState('dev-completed');
  protected readonly data = signal<LearningCompletionReportDto | null>(null);
  protected readonly departments = signal<AdminDepartment[]>([]);
  protected readonly loading = signal(false);
  protected readonly exporting = signal(false);
  protected readonly problem = signal<ListProblem | null>(null);
  /** Відмова з поясненням сервера: задовгий період, забагато рядків. */
  protected readonly message = signal<string | null>(null);
  private request = 0;

  ngOnInit(): void {
    this.load();
    this.dir.departments().subscribe((d) => this.departments.set(d));
  }

  protected from(): string { return this.ls.v('from') || `${kyivToday().slice(0, 4)}-01-01`; }
  protected to(): string { return this.ls.v('to') || kyivToday(); }
  protected pad(depth: number): string { return '\u00a0'.repeat(depth * 3); }
  protected set(patch: Record<string, string>): void { void this.ls.set(patch); this.load(); }

  load(): void {
    const id = ++this.request;
    this.loading.set(true);
    this.api.getLearningCompletionReport(this.query(), quiet()).subscribe({
      next: (d) => { if (id !== this.request) return; this.loading.set(false); this.problem.set(null); this.message.set(null); this.data.set(d); },
      error: (e: unknown) => {
        if (id !== this.request) return;
        this.loading.set(false);
        const status = e instanceof HttpErrorResponse ? e.status : 0;
        this.message.set(status === 409 || status === 422 ? errorTitle(e) : null);
        this.problem.set(this.message() ? null : status === 404 && errorCode(e) === 'feature_disabled' ? 'off' : status === 403 ? 'forbidden' : 'error');
      },
    });
  }

  protected export(): void {
    this.exporting.set(true);
    this.api.exportLearningCompletions$Response(this.query(), quiet()).subscribe({
      next: (r) => { this.exporting.set(false); saveFile(r, `completed-training-${this.from()}-${this.to()}.xlsx`); },
      error: () => { this.exporting.set(false); this.toast.error(this.i18n.translate('devAdmin.exportFailed')); },
    });
  }

  private query() { return { from: this.from(), to: this.to(), departmentId: this.ls.v('department') || undefined }; }
}
