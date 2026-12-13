import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { HrRequestHrEventDto } from 'api';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { InboxRoutes } from '../home/inbox-routes';

/**
 * Рядок «Передано в кадрову подію HE-…» (J-6, F-603) на картці й у панелі запиту: номер, стан і поточний крок події з `hrEvent` запиту.
 * Строку кроку й реквізитів наказу тут немає ні для кого (F-704: у DTO запиту їх немає, ініціатору їх не показуємо).
 * Посилання на подію — лише з правом читання подій і відкритим розділом `/hr-events`; без права — звичайний текст.
 */
@Component({
  selector: 'app-request-event-line',
  imports: [RouterLink, TranslocoPipe],
  template: `
    @let ev = event();
    <p class="notice" data-test="request-event">
      <span data-test="request-event-text">{{ 'hrRequests.panel.hrEvent' | transloco: { number: ev.number } }}</span>
      · <span data-test="request-event-status">{{ 'hrRequests.panel.hrEventStatus' | transloco: { status: statusText() } }}</span>
      @if (stepText(); as step) { · <span data-test="request-event-step">{{ 'hrRequests.panel.hrEventStep' | transloco: { step: step } }}</span> }
      @if (url(); as u) { <a [routerLink]="u" data-test="request-event-link">{{ 'hrRequests.panel.hrEventOpen' | transloco }}</a> }
    </p>
  `,
  styles: `
    .notice { border: 1px solid var(--ui-line); background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 12px; font-size: 13px; margin: 0; }
    a { margin-left: 8px; color: var(--ui-acc); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequestEventLine {
  readonly event = input.required<HrRequestHrEventDto>();

  private readonly auth = inject(AuthService);
  private readonly routes = inject(InboxRoutes);
  private readonly i18n = inject(TranslocoService);

  protected readonly url = computed<string | null>(() => {
    if (!this.auth.hasPermission(PERMISSIONS.hrEventRead)) return null;
    const t = this.routes.resolve(`/hr-events/${this.event().id}`);
    return t.state === 'open' ? t.url : null;
  });
  protected readonly statusText = computed(() => this.label('hrEvents.status', this.event().status));
  /** Крок — лише для живої події: у виконаної чи скасованої «поточного кроку» вже немає. Назва — з сервера, довідник лише запасний. */
  protected readonly stepText = computed(() => {
    const ev = this.event();
    if (!ev.currentStep || ev.status === 'done' || ev.status === 'cancelled') return null;
    return ev.currentStepName || this.label('hrEvents.step', ev.currentStep);
  });

  private label(prefix: string, code: string): string {
    const key = `${prefix}.${code}`;
    const t = this.i18n.translate(key);
    return t === key ? code : t;
  }
}
