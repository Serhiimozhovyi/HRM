import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiAiBadge, UiBadgeTone, UiButton, UiIcon, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../format/format.pipes';
import { isActiveStatus } from './ai-task-watcher';

const TONES: Record<string, UiBadgeTone> = {
  queued: 'neutral', claimed: 'ai', completed: 'ok', failed: 'bad', expired: 'warn', cancelled: 'neutral',
};

/**
 * Стан AI-задачі: у черзі / в обробці / готово / не вдалося / строк вичерпано / скасовано.
 * Для невдалих станів — підказка «заповніть вручну» (ручний шлях працює завжди, ADR-0011) і «Повторити».
 */
@Component({
  selector: 'app-ai-task-status',
  imports: [TranslocoPipe, UiStatusBadge, UiAiBadge, UiButton, UiIcon, KyivDatePipe],
  template: `
    @if (status(); as s) {
      <div class="row" data-test="ai-status" [attr.data-status]="s" role="status" aria-live="polite">
        <ui-status-badge [tone]="tone()">{{ 'ai.status.' + s | transloco }}</ui-status-badge>
        @switch (s) {
          @case ('queued') { <span class="ui-mute">{{ 'ai.hint.queued' | transloco }}</span> }
          @case ('claimed') { <span class="ui-mute">{{ 'ai.hint.claimed' | transloco }}</span> }
          @case ('completed') {
            <ui-ai-badge [tooltip]="('ai.badgeTitle' | transloco: { model: model() || '—', time: (finishedAt() | kyivDate: true) })" />
          }
          @default { <span class="ui-mute" data-test="ai-hint">{{ 'ai.hint.' + s | transloco }}</span> }
        }
        @if (errorCode()) { <code class="ui-mono ui-mute" data-test="ai-error">{{ errorText() }}</code> }
        @if (active() && canCancel()) {
          <button uiButton size="sm" variant="ghost" type="button" (click)="cancelTask.emit()" data-test="ai-cancel">
            <ui-icon name="ban" [size]="14" /> {{ 'ai.cancel' | transloco }}
          </button>
        }
        @if (!active() && s !== 'completed' && canRetry()) {
          <button uiButton size="sm" type="button" (click)="retryTask.emit()" data-test="ai-retry">
            <ui-icon name="refresh" [size]="14" /> {{ 'ai.retry' | transloco }}
          </button>
        }
      </div>
    }
  `,
  styles: `.row { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; font-size: 13px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AiTaskStatus {
  readonly status = input<string | null | undefined>(null);
  readonly errorCode = input<string | null | undefined>(null);
  readonly model = input<string | null | undefined>(null);
  readonly finishedAt = input<string | null | undefined>(null);
  readonly canCancel = input(false);
  readonly canRetry = input(false);
  readonly cancelTask = output<void>();
  readonly retryTask = output<void>();

  protected readonly active = computed(() => isActiveStatus(this.status()));
  protected readonly tone = computed(() => TONES[this.status() ?? ''] ?? 'neutral');
  /** Лише код помилки, не текст агента (може містити фрагменти резюме). */
  protected readonly errorText = computed(() => this.errorCode() ?? '');
}
