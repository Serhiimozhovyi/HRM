import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HistoryItemDto, OnboardingService } from 'api';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { ONBOARDING_STYLES } from '../common';

/**
 * Вкладка «Історія»: події справи (без персональних даних, оцінок і коментарів). Значення рішення по ВТ бекенд віддає лише
 * тим, хто має право на feedback (перегляд пише журнал доступу); іншим — лише сам факт рішення.
 */
@Component({
  selector: 'app-case-history',
  imports: [TranslocoPipe, KyivDatePipe],
  template: `
    <section class="card">
      <h2>{{ 'onboarding.history.title' | transloco }}</h2>
      <ol class="timeline" data-test="history">
        @for (e of items(); track e.id) {
          <li>
            <span class="ui-mono when">{{ e.at | kyivDate: true }}</span>
            <span><strong>{{ label(e.kind) }}</strong>@if (decisionOf(e); as d) { <span data-test="history-decision"> · {{ 'onboarding.history.decisionValue' | transloco: { value: ('onboarding.decision.' + d | transloco) } }}</span> }@if (reasonOf(e); as r) { <span data-test="history-reason"> · {{ 'onboarding.automation.reasonValue' | transloco: { reason: r } }}</span> }@if (e.actorName) { <span class="ui-mute"> · {{ e.actorName }}</span> }</span>
          </li>
        } @empty { <li class="ui-mute">{{ 'onboarding.history.empty' | transloco }}</li> }
      </ol>
    </section>
  `,
  styles: `${ONBOARDING_STYLES} .timeline { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; } .timeline li { display: grid; grid-template-columns: 150px 1fr; gap: 10px; } .when { white-space: nowrap; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CaseHistory implements OnInit {
  readonly caseId = input.required<string>();
  private readonly api = inject(OnboardingService);
  private readonly i18n = inject(TranslocoService);
  protected readonly items = signal<HistoryItemDto[]>([]);

  ngOnInit(): void { this.api.getOnboardingHistory({ id: this.caseId() }).subscribe((h) => this.items.set(h)); }

  protected decisionOf(e: HistoryItemDto): string | null {
    if (e.kind !== 'decision') return null;
    const v = (e.data as Record<string, unknown> | null)?.['decision'];
    return typeof v === 'string' ? v : null;
  }

  /** Причину виключення з автоматизації бекенд віддає лише кадровику й керівнику справи. */
  protected reasonOf(e: HistoryItemDto): string | null {
    if (e.kind !== 'automation_excluded') return null;
    const v = (e.data as Record<string, unknown> | null)?.['reason'];
    return typeof v === 'string' ? v : null;
  }

  protected label(kind: string): string {
    const key = `onboarding.history.kinds.${kind}`;
    const text = this.i18n.translate(key);
    return text === key ? kind : text;
  }
}
