import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HistoryItemDto, OffboardingService } from 'api';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { ONBOARDING_STYLES } from '../common';

/** Вкладка «Історія»: події справи звільнення. Лише id, коди й дати: без причин, коментарів і відповідей анкет. */
@Component({
  selector: 'app-exit-history',
  imports: [TranslocoPipe, KyivDatePipe],
  template: `
    <section class="card">
      <h2>{{ 'onboarding.history.title' | transloco }}</h2>
      <ol class="timeline" data-test="history">
        @for (e of items(); track e.id) {
          <li>
            <span class="ui-mono when">{{ e.at | kyivDate: true }}</span>
            <span><strong>{{ label(e.kind) }}</strong>@if (e.actorName) { <span class="ui-mute"> · {{ e.actorName }}</span> }</span>
          </li>
        } @empty { <li class="ui-mute">{{ 'onboarding.history.empty' | transloco }}</li> }
      </ol>
    </section>
  `,
  styles: `${ONBOARDING_STYLES} .timeline { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; } .timeline li { display: grid; grid-template-columns: 150px 1fr; gap: 10px; } .when { white-space: nowrap; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ExitHistory implements OnInit {
  readonly caseId = input.required<string>();
  private readonly api = inject(OffboardingService);
  private readonly i18n = inject(TranslocoService);
  protected readonly items = signal<HistoryItemDto[]>([]);

  ngOnInit(): void { this.api.getExitHistory({ id: this.caseId() }).subscribe((h) => this.items.set(h)); }

  protected label(kind: string): string {
    const key = `offboarding.history.kinds.${kind}`;
    const text = this.i18n.translate(key);
    return text === key ? kind : text;
  }
}
