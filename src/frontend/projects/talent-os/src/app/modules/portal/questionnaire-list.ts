import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PortalService, QuestionnaireStatusDto } from 'api';
import { UiCell, UiColumn, UiDataTable, UiFormField, UiPageHeader, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { statusTone } from './questionnaire-common';

export const QUESTIONNAIRE_STATUSES = ['sent', 'opened', 'submitted', 'verified', 'transferred_1c'] as const;

/** Список анкет для кадровика (`portal.questionnaire.read`) і, з `mode = 'security'`, для служби безпеки (лише надіслані). */
@Component({
  selector: 'app-questionnaire-list',
  imports: [ReactiveFormsModule, TranslocoPipe, UiPageHeader, UiDataTable, UiCell, UiFormField, UiStatusBadge, KyivDatePipe],
  template: `
    <ui-page-header [title]="(security() ? 'questionnaire.security.listTitle' : 'questionnaire.list.title') | transloco"
                    [subtitle]="(security() ? 'questionnaire.security.listSubtitle' : 'questionnaire.list.subtitle') | transloco" />

    <div class="filter">
      <ui-form-field #sf [label]="'questionnaire.list.status' | transloco">
        <select [id]="sf.controlId" [formControl]="status" (change)="load()" data-test="status-filter">
          <option value="">{{ 'questionnaire.list.all' | transloco }}</option>
          @for (s of statuses; track s) { <option [value]="s">{{ 'questionnaire.status.' + s | transloco }}</option> }
        </select>
      </ui-form-field>
    </div>

    <ui-data-table
      [caption]="'questionnaire.list.title' | transloco"
      [columns]="columns"
      [rows]="rows()"
      [loading]="loading()"
      [clickable]="true"
      [emptyTitle]="'questionnaire.list.empty' | transloco"
      [emptyDescription]="'questionnaire.list.emptyText' | transloco"
      [loadingLabel]="'app.loading' | transloco"
      (rowActivate)="open($any($event))"
    >
      <ng-template uiCell="candidateName" let-row><strong>{{ $any(row).candidateName ?? '—' }}</strong></ng-template>
      <ng-template uiCell="status" let-row>
        <ui-status-badge [tone]="tone($any(row).status)">{{ 'questionnaire.status.' + $any(row).status | transloco }}</ui-status-badge>
      </ng-template>
      <ng-template uiCell="sentAt" let-row>{{ $any(row).sentAt | kyivDate: true }}</ng-template>
      <ng-template uiCell="submittedAt" let-row>{{ $any(row).submittedAt | kyivDate: true }}</ng-template>
    </ui-data-table>
  `,
  styles: `.filter { max-width: 260px; margin-bottom: 12px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class QuestionnaireList implements OnInit {
  /** Маршрут СБ задає `data: { security: true }` (прив'язка даних маршруту до input). */
  readonly security = input(false);

  private readonly api = inject(PortalService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);

  protected readonly statuses = QUESTIONNAIRE_STATUSES;
  protected readonly status = new FormControl('', { nonNullable: true });
  protected readonly rows = signal<QuestionnaireStatusDto[]>([]);
  protected readonly loading = signal(false);
  protected readonly tone = statusTone;
  protected readonly columns: UiColumn[] = ['candidateName', 'vacancyTitle', 'departmentName', 'status', 'sentAt', 'submittedAt'].map((k) => ({
    key: k, header: this.i18n.translate(`questionnaire.list.columns.${k}`), mono: k.endsWith('At'),
  }));

  ngOnInit(): void { this.load(); }

  protected load(): void {
    this.loading.set(true);
    const params = { status: this.status.value || undefined, limit: 100 };
    (this.security() ? this.api.listSecurityQuestionnaires(params) : this.api.listQuestionnaires(params)).subscribe({
      next: (rows) => { this.rows.set(rows); this.loading.set(false); },
      error: () => this.loading.set(false),
    });
  }

  protected open(row: QuestionnaireStatusDto): void {
    void this.router.navigate([this.security() ? '/security/questionnaires' : '/portal/questionnaires', row.id]);
  }
}
