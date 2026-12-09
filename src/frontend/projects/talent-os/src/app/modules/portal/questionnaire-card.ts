import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PortalService, QuestionnaireStatusInfo, SecurityConclusionDto } from 'api';
import { UiButton, UiStatusBadge, UiToastService } from 'ui';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { statusTone } from './questionnaire-common';

/**
 * Блок «Анкета кандидата» на картці найму: статус (без змісту — його бачить кадровик), надсилання посилання,
 * висновок СБ. Показується за `portal.questionnaire.status`.
 */
@Component({
  selector: 'app-questionnaire-card',
  imports: [RouterLink, TranslocoPipe, UiButton, UiStatusBadge, HasPermissionDirective, KyivDatePipe],
  template: `
    <section class="card" data-test="questionnaire-card">
      <h2>{{ 'questionnaire.card.title' | transloco }}</h2>
      @if (info(); as q) {
        <p>
          <ui-status-badge [tone]="tone()" data-test="questionnaire-status">{{ 'questionnaire.status.' + q.status | transloco }}</ui-status-badge>
        </p>
        <dl>
          <dt>{{ 'questionnaire.sentAt' | transloco }}</dt><dd class="ui-mono">{{ q.sentAt | kyivDate: true }}</dd>
          @if (q.openedAt) { <dt>{{ 'questionnaire.openedAt' | transloco }}</dt><dd class="ui-mono">{{ q.openedAt | kyivDate: true }}</dd> }
          @if (q.submittedAt) { <dt>{{ 'questionnaire.submittedAt' | transloco }}</dt><dd class="ui-mono">{{ q.submittedAt | kyivDate: true }}</dd> }
          @if (q.verifiedAt) { <dt>{{ 'questionnaire.verifiedAt' | transloco }}</dt><dd class="ui-mono">{{ q.verifiedAt | kyivDate: true }}</dd> }
        </dl>
      } @else {
        <p class="ui-mute" data-test="questionnaire-none">{{ 'questionnaire.card.none' | transloco }}</p>
      }

      @if (security(); as s) {
        <p data-test="security-conclusion">
          {{ 'questionnaire.security.conclusion' | transloco }}:
          <ui-status-badge [tone]="s.conclusion === 'recommended' ? 'ok' : s.conclusion === 'conditional' ? 'warn' : 'bad'">
            {{ 'questionnaire.security.conclusions.' + s.conclusion | transloco }}
          </ui-status-badge>
          <span class="ui-mono ui-mute">{{ s.at | kyivDate }}</span>
        </p>
      }

      <div class="row">
        @if (canSend()) {
          <button *hasPermission="perms.questionnaireSend" uiButton variant="primary" type="button" [disabled]="busy()" (click)="send()" data-test="send-questionnaire">
            {{ (info() ? 'questionnaire.card.resend' : 'questionnaire.card.send') | transloco }}
          </button>
        }
        @if (info(); as q) {
          <a *hasPermission="perms.questionnaireRead" uiButton [routerLink]="['/portal/questionnaires', q.id]" data-test="open-questionnaire">
            {{ 'questionnaire.card.open' | transloco }}
          </a>
        }
      </div>
    </section>
  `,
  styles: `
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
    h2 { font-size: 14px; font-weight: 600; }
    dl { display: grid; grid-template-columns: 140px 1fr; gap: 6px 12px; margin: 0; }
    dt { color: var(--ui-mute); } dd { margin: 0; }
    .row { display: flex; gap: 8px; flex-wrap: wrap; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class QuestionnaireCard {
  readonly applicationId = input.required<string>();
  readonly info = input<QuestionnaireStatusInfo | null>(null);
  readonly security = input<SecurityConclusionDto | null>(null);
  /** Статус заявки: надіслати можна для активної й найнятої. */
  readonly applicationStatus = input('active');
  readonly changed = output<void>();

  private readonly api = inject(PortalService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly perms = PERMISSIONS;
  protected readonly busy = signal(false);
  protected readonly tone = computed(() => statusTone(this.info()?.status ?? ''));
  /** Заповнену анкету повторно надіслати не можна (бекенд відповів би 409). */
  protected readonly canSend = computed(() => {
    const st = this.info()?.status;
    return ['active', 'hired'].includes(this.applicationStatus()) && (!st || st === 'sent' || st === 'opened');
  });

  protected send(): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.sendQuestionnaire({ applicationId: this.applicationId() }).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate('questionnaire.card.sent')); this.changed.emit(); },
      error: () => this.busy.set(false),
    });
  }
}
