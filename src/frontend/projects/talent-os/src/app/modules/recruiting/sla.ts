import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiIcon, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';

export type SlaState = 'overdue' | 'soon' | 'ok' | 'none';

const DAY_MS = 24 * 60 * 60 * 1000;

/**
 * Стан SLA етапу заявки: «прострочено» (червоний) — термін минув або бекенд позначив `isOverdue`;
 * «скоро» (бурштиновий) — до терміну менше доби; інакше «ok». Для неактивних заявок і без терміну — `none`.
 */
export function slaState(
  slaDueAt: string | null | undefined, isOverdue: boolean, status: string, now: number = Date.now(),
): SlaState {
  if (status !== 'active' || !slaDueAt) return 'none';
  const due = new Date(slaDueAt).getTime();
  if (Number.isNaN(due)) return 'none';
  if (isOverdue || due <= now) return 'overdue';
  return due - now <= DAY_MS ? 'soon' : 'ok';
}

/** Повних діб прострочення, щонайменше 1. */
export function overdueDays(slaDueAt: string, now: number = Date.now()): number {
  return Math.max(1, Math.ceil((now - new Date(slaDueAt).getTime()) / DAY_MS));
}

@Component({
  selector: 'app-sla-badge',
  imports: [UiStatusBadge, UiIcon, TranslocoPipe, KyivDatePipe],
  template: `
    @switch (state()) {
      @case ('overdue') {
        <ui-status-badge tone="bad"><ui-icon name="clock" [size]="12" />
          {{ 'sla.overdue' | transloco: { days: days() } }}</ui-status-badge>
      }
      @case ('soon') {
        <ui-status-badge tone="warn"><ui-icon name="clock" [size]="12" />
          {{ 'sla.soon' | transloco: { date: (slaDueAt() | kyivDate: true) } }}</ui-status-badge>
      }
      @case ('ok') {
        @if (showOk()) {
          <ui-status-badge tone="neutral">{{ 'sla.until' | transloco: { date: (slaDueAt() | kyivDate) } }}</ui-status-badge>
        }
      }
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SlaBadge {
  readonly slaDueAt = input<string | null | undefined>(null);
  readonly isOverdue = input(false);
  readonly status = input('active');
  readonly showOk = input(false);
  /** Для тестів: фіксований «зараз». */
  readonly now = input<number | undefined>(undefined);

  protected readonly state = computed(() => slaState(this.slaDueAt(), this.isOverdue(), this.status(), this.now()));
  protected readonly days = computed(() => {
    const due = this.slaDueAt();
    return due ? overdueDays(due, this.now()) : 1;
  });
}
