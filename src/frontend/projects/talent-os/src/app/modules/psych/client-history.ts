import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ClientHistoryDto, ConsultationHistoryItemDto, PsychologyService, TopicDto } from 'api';
import { UiCell, UiColumn, UiDataTable, UiPageHeader, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { CONSULTATION_TONE, PSYCH_STYLES, isUnavailable } from './psych-common';
import { PsychUnavailable } from './psych-unavailable';

/** Історія клієнта: дати, типи, етапи шляху ветерана, без нотаток. */
@Component({
  selector: 'app-client-history',
  imports: [TranslocoPipe, UiPageHeader, UiDataTable, UiCell, UiStatusBadge, KyivDatePipe, PsychUnavailable],
  template: `
    @if (unavailable()) {
      <app-psych-unavailable />
    } @else if (h(); as h) {
      <ui-page-header [title]="h.client.fullName ?? ('psych.card.nameHidden' | transloco: { code: h.client.code })" [subtitle]="[h.client.enterprise, h.client.position].filter(x => !!x).join(' · ')" [crumbs]="'psych.card.history' | transloco" />
      <ui-data-table [columns]="columns" [rows]="h.consultations" [caption]="'psych.card.history' | transloco" [clickable]="true"
                     [emptyTitle]="'psych.consultations.empty' | transloco" (rowActivate)="open($event)">
        <ng-template uiCell="heldOn" let-r>{{ r.heldOn | kyivDate }}</ng-template>
        <ng-template uiCell="visitType" let-r>{{ 'psych.visitType.' + r.visitType | transloco }}</ng-template>
        <ng-template uiCell="topic" let-r>{{ topicTitles(r.topicCodes) }}</ng-template>
        <ng-template uiCell="stage" let-r>{{ r.veteranStage ? ('psych.stage.' + r.veteranStage | transloco) : '—' }}</ng-template>
        <ng-template uiCell="status" let-r><ui-status-badge [tone]="tone(r.status)">{{ 'psych.consultationStatus.' + r.status | transloco }}</ui-status-badge></ng-template>
      </ui-data-table>
    }
  `,
  styles: PSYCH_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ClientHistory implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);

  protected readonly h = signal<ClientHistoryDto | null>(null);
  protected readonly topics = signal<TopicDto[]>([]);
  protected readonly unavailable = signal(false);
  protected readonly tone = (s: string) => CONSULTATION_TONE[s] ?? 'neutral';
  protected readonly columns: UiColumn[] = ['heldOn', 'visitType', 'topic', 'stage', 'status']
    .map((key) => ({ key, header: this.i18n.translate(`psych.history.col.${key}`) }));

  ngOnInit(): void {
    this.api.listPsychTopics().subscribe({ next: (t) => this.topics.set(t), error: () => undefined });
    this.api.getPsychClientHistory({ id: this.route.snapshot.paramMap.get('id') ?? '' }).subscribe({
      next: (h) => this.h.set(h), error: (e) => this.unavailable.set(isUnavailable(e)),
    });
  }

  protected topicTitles(codes: string[] | null | undefined): string {
    return (codes ?? []).map((code) => this.topics().find((t) => t.code === code)?.title ?? '').filter((x) => !!x).join(', ');
  }
  protected open(row: ConsultationHistoryItemDto): void { void this.router.navigate(['/psych/consultations', row.id]); }
}
