import { ChangeDetectionStrategy, Component, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { CandidateDto } from 'api';
import { UiButton, UiStatusBadge } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { ReserveDialog } from './reserve-dialog';

/** «Кадровий резерв» у картці кандидата (Q-120): стан, скільки днів, дії та історія внесень і виходів. */
@Component({
  selector: 'app-reserve-card',
  imports: [TranslocoPipe, UiButton, UiStatusBadge, HasPermissionDirective, KyivDatePipe, ReserveDialog],
  template: `
    @let c = candidate();
    <section class="card" data-test="reserve-card">
      <div class="head"><h2>{{ 'candidates.reserve.title' | transloco }}</h2>
        @if (!c.mergedIntoId) {
          <button *hasPermission="perms.candidateWrite" uiButton size="sm" type="button" (click)="asking.set(true)" [attr.data-test]="c.reserveSince ? 'reserve-leave' : 'reserve-enter'">
            {{ (c.reserveSince ? 'candidates.reserve.leave' : 'candidates.reserve.enter') | transloco }}
          </button>
        }
      </div>
      @if (c.reserveSince) {
        <p class="state" data-test="reserve-state"><ui-status-badge tone="accent">{{ 'candidates.reserve.in' | transloco }}</ui-status-badge>
          {{ 'candidates.reserve.since' | transloco: { date: (c.reserveSince | kyivDate), n: +(c.reserveDays ?? 0) } }}</p>
      } @else { <p class="ui-mute" data-test="reserve-state">{{ 'candidates.reserve.out' | transloco }}</p> }
      @if (c.reserveHistory?.length) {
        <ul data-test="reserve-history">
          @for (h of c.reserveHistory; track $index) {
            <li><span class="ui-mono">{{ h.at | kyivDate: true }}</span> {{ 'candidates.reserve.event.' + (h.action === 'removed' ? 'removed' : 'added') | transloco }}@if (h.byName) {, {{ h.byName }}}@if (h.reason) { <q>{{ h.reason }}</q> }</li>
          }
        </ul>
      }
    </section>
    @if (asking()) {
      <app-reserve-dialog [action]="c.reserveSince ? 'leave' : 'enter'" [ids]="[c.id]" (done)="changed.emit()" (closed)="asking.set(false)" />
    }
  `,
  styles: `
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
    .head { display: flex; justify-content: space-between; align-items: center; gap: 8px; min-height: 28px; }
    h2 { font-size: 14px; font-weight: 600; } p { margin: 0; }
    .state { display: flex; gap: 8px; align-items: center; }
    ul { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 6px; max-height: 180px; overflow: auto; }
    q { overflow-wrap: anywhere; color: var(--ui-ink-2); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ReserveCard {
  readonly candidate = input.required<CandidateDto>();
  readonly changed = output<void>();
  protected readonly perms = PERMISSIONS;
  protected readonly asking = signal(false);
}
