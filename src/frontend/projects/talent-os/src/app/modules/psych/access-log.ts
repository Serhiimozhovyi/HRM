import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AccessLogDto, PsychologyService } from 'api';
import { UiCell, UiColumn, UiDataTable, UiFormField, UiPageHeader, UiDateInput } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { kyivInstant, addDays, PSYCH_STYLES, isUnavailable } from './psych-common';
import { PsychUnavailable } from './psych-unavailable';

/** Журнал доступу: свої картки (головний — увесь журнал). Лише перегляд; без імен, лише вид дії, тип, причина й час. */
@Component({
  selector: 'app-access-log',
  imports: [UiDateInput, TranslocoPipe, UiPageHeader, UiDataTable, UiCell, UiFormField, KyivDatePipe, PsychUnavailable],
  template: `
    <ui-page-header [title]="'psych.log.title' | transloco" [subtitle]="'psych.log.subtitle' | transloco" />
    @if (unavailable()) {
      <app-psych-unavailable />
    } @else {
      <div class="filters">
        <ui-form-field #a [label]="'psych.filter.from' | transloco"><ui-date-input [inputId]="a.controlId" (valueChange)="set('from', $event)" data-test="log-from" /></ui-form-field>
        <ui-form-field #b [label]="'psych.filter.to' | transloco"><ui-date-input [inputId]="b.controlId" (valueChange)="set('to', $event)" data-test="log-to" /></ui-form-field>
        <ui-form-field #t [label]="'psych.log.col.entityType' | transloco">
          <select [id]="t.controlId" (change)="set('entityType', $any($event.target).value)" data-test="log-type">
            <option value="">{{ 'psych.filter.any' | transloco }}</option>
            @for (x of types; track x) { <option [value]="x">{{ entityLabel(x) }}</option> }
          </select>
        </ui-form-field>
      </div>
      <ui-data-table [columns]="columns" [rows]="rows()" [caption]="'psych.log.title' | transloco" [emptyTitle]="'psych.log.empty' | transloco">
        <ng-template uiCell="occurredAt" let-r>{{ r.occurredAt | kyivDate: true }}</ng-template>
        <ng-template uiCell="entityType" let-r>{{ entityLabel(r.entityType) }}</ng-template>
        <ng-template uiCell="action" let-r>{{ 'psych.action.' + r.action | transloco }}</ng-template>
        <ng-template uiCell="staffKind" let-r>{{ 'psych.staffKind.' + r.staffKind | transloco }}</ng-template>
        <ng-template uiCell="count" let-r>{{ r.entityIds.length }}</ng-template>
        <ng-template uiCell="reason" let-r>{{ r.reason || '—' }}</ng-template>
      </ui-data-table>
    }
  `,
  styles: PSYCH_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AccessLog implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly i18n = inject(TranslocoService);
  protected readonly rows = signal<AccessLogDto[]>([]);
  protected readonly unavailable = signal(false);
  protected readonly types = ['consultation', 'client', 'assessment', 'booking', 'group_event', 'material', 'report'];
  private filter: Record<string, string> = {};
  protected readonly columns: UiColumn[] = ['occurredAt', 'action', 'entityType', 'count', 'staffKind', 'reason']
    .map((key) => ({ key, header: this.i18n.translate(`psych.log.col.${key}`) }));

  protected entityLabel(type: string): string {
    const key = `psych.entity.${type}`;
    const t = this.i18n.translate(key);
    return t === key ? type : t;
  }

  ngOnInit(): void { this.load(); }

  protected set(key: string, value: string): void { this.filter = { ...this.filter, [key]: value }; this.load(); }

  private load(): void {
    const { from, to, entityType } = this.filter;
    this.api.listPsychAccessLog({
      ...(from ? { from: kyivInstant(from).toISOString() } : {}), ...(to ? { to: kyivInstant(addDays(to, 1)).toISOString() } : {}), ...(entityType ? { entityType } : {}),
    }).subscribe({ next: (r) => this.rows.set(r), error: (e) => this.unavailable.set(isUnavailable(e)) });
  }
}
