import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ConsultationListItemDto, PsychologyService, TeamMemberDto, TopicDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiFormField, UiPageHeader, UiStatusBadge, UiDateInput } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { listState } from '../../core/list-state';
import { CONSULTATION_TONE, PSYCH_STYLES, isUnavailable } from './psych-common';
import { NewConsultationDialog } from './new-consultation-dialog';
import { PsychUnavailable } from './psych-unavailable';

/** Консультації: список без нотаток із фільтрами (дата, статус, тематика, психолог); «Нова консультація» без запису. */
@Component({
  selector: 'app-consultation-list',
  imports: [UiDateInput, TranslocoPipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiFormField, UiStatusBadge, KyivDatePipe, NewConsultationDialog, PsychUnavailable],
  template: `
    <ui-page-header [title]="'psych.consultations.title' | transloco" [subtitle]="'psych.consultations.subtitle' | transloco">
      <button uiButton variant="primary" type="button" (click)="creating.set(true)" data-test="new-consultation">{{ 'psych.consultations.new' | transloco }}</button>
    </ui-page-header>
    @if (unavailable()) {
      <app-psych-unavailable />
    } @else {
      <div class="filters">
        <ui-form-field #a [label]="'psych.filter.from' | transloco"><ui-date-input [inputId]="a.controlId" [value]="ls.v('from')" (valueChange)="set('from', $event)" data-test="filter-from" /></ui-form-field>
        <ui-form-field #b [label]="'psych.filter.to' | transloco"><ui-date-input [inputId]="b.controlId" [value]="ls.v('to')" (valueChange)="set('to', $event)" data-test="filter-to" /></ui-form-field>
        <ui-form-field #s [label]="'psych.filter.status' | transloco">
          <select [id]="s.controlId" (change)="set('status', $any($event.target).value)" data-test="filter-status">
            <option value="">{{ 'psych.filter.any' | transloco }}</option>
            <option value="draft" [selected]="ls.v('status') === 'draft'">{{ 'psych.consultationStatus.draft' | transloco }}</option>
            <option value="final" [selected]="ls.v('status') === 'final'">{{ 'psych.consultationStatus.final' | transloco }}</option>
          </select>
        </ui-form-field>
        <ui-form-field #t [label]="'psych.filter.topic' | transloco">
          <select [id]="t.controlId" (change)="set('topic', $any($event.target).value)" data-test="filter-topic">
            <option value="">{{ 'psych.filter.any' | transloco }}</option>
            @for (x of topics(); track x.code) { <option [value]="x.code" [selected]="ls.v('topic') === x.code">{{ x.title }}</option> }
          </select>
        </ui-form-field>
        @if (team().length > 1) {
          <ui-form-field #p [label]="'psych.filter.staff' | transloco">
            <select [id]="p.controlId" (change)="set('staffId', $any($event.target).value)" data-test="filter-staff">
              <option value="">{{ 'psych.filter.any' | transloco }}</option>
              @for (m of team(); track m.id) { <option [value]="m.id" [selected]="ls.v('staffId') === m.id">{{ m.name }}</option> }
            </select>
          </ui-form-field>
        }
      </div>
      <ui-data-table [columns]="columns" [rows]="rows()" [caption]="'psych.consultations.title' | transloco" [clickable]="true" rowKey="id"
                     [emptyTitle]="'psych.consultations.empty' | transloco" (rowActivate)="open($event)">
        <ng-template uiCell="heldOn" let-r>{{ r.heldOn | kyivDate }}</ng-template>
        <ng-template uiCell="clientName" let-r>{{ r.clientName || ('psych.card.nameHidden' | transloco: { code: r.clientCode ?? '—' }) }}</ng-template>
        <ng-template uiCell="visitType" let-r>{{ 'psych.visitType.' + r.visitType | transloco }}</ng-template>
        <ng-template uiCell="topic" let-r>{{ topicTitles(r.topicCodes) }}</ng-template>
        <ng-template uiCell="status" let-r><ui-status-badge [tone]="tone(r.status)">{{ 'psych.consultationStatus.' + r.status | transloco }}</ui-status-badge></ng-template>
      </ui-data-table>
    }
    @if (creating()) { <app-new-consultation-dialog (closed)="creating.set(false)" /> }
  `,
  styles: PSYCH_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ConsultationList implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  protected readonly rows = signal<ConsultationListItemDto[]>([]);
  protected readonly topics = signal<TopicDto[]>([]);
  protected readonly team = signal<TeamMemberDto[]>([]);
  protected readonly creating = signal(false);
  protected readonly unavailable = signal(false);
  /** Фільтри в адресі (`?status=draft&from=…`): повернення з картки консультації їх відновлює й ставить фокус на рядок. */
  protected readonly ls = listState('psych-consultations');
  protected readonly tone = (s: string) => CONSULTATION_TONE[s] ?? 'neutral';
  private readonly i18n = inject(TranslocoService);
  protected readonly columns: UiColumn[] = ['heldOn', 'clientName', 'visitType', 'topic', 'staffName', 'status']
    .map((key) => ({ key, header: this.i18n.translate(`psych.consultations.col.${key}`) }));

  ngOnInit(): void {
    this.creating.set(this.route.snapshot.queryParamMap.has('new'));
    this.api.listPsychTopics().subscribe({ next: (t) => this.topics.set(t), error: () => undefined });
    this.api.listPsychTeam().subscribe({ next: (t) => this.team.set(t), error: () => undefined });
    this.load();
  }

  protected set(key: string, value: string): void { this.ls.set({ [key]: value }); this.load(); }

  private load(): void {
    const f: Record<string, string> = Object.fromEntries(['from', 'to', 'status', 'topic', 'staffId'].map((k) => [k, this.ls.v(k)]));
    this.api.listPsychConsultations({
      ...(f['from'] ? { from: f['from'] } : {}), ...(f['to'] ? { to: f['to'] } : {}), ...(f['status'] ? { status: f['status'] } : {}),
      ...(f['topic'] ? { topic: f['topic'] } : {}), ...(f['staffId'] ? { staffId: f['staffId'] } : {}),
    }).subscribe({ next: (r) => { this.rows.set(r); this.ls.pageLoaded(true, false); }, error: (e) => this.unavailable.set(isUnavailable(e)) });
  }

  protected topicTitles(codes: string[] | null | undefined): string {
    return (codes ?? []).map((code) => this.topics().find((t) => t.code === code)?.title ?? '').filter((x) => !!x).join(', ');
  }
  protected open(row: ConsultationListItemDto): void { this.ls.opened(row.id); void this.router.navigate(['/psych/consultations', row.id]); }
}
