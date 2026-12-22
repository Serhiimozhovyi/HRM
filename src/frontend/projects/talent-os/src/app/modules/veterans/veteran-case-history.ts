import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { VeteranCaseEventDto, VeteranChangeDto, VeteranRequestDto, VeteransService } from 'api';
import { UiButton } from 'ui';
import { KyivDatePipe, kyivDate } from '../../core/format/format.pipes';
import { num, quiet } from '../hr-control/control-common';
import { deskError } from './veterans-desk';

/** Де в текстах лежить назва значення поля; поля з id людей і підрозділів лише позначаються зміненими. */
const VALUE_NAMES: Record<string, string> = {
  category: 'veterans.work.categories', stage: 'veterans.work.stages', preferredContact: 'veteransDesk.contacts', closeReason: 'veteransDesk.closeReasons',
  topic: 'veteransDesk.topics', status: 'veteransDesk.requestStatuses', outcome: 'veteransDesk.outcomes',
};

/** Історія справи (кожен перегляд пишеться в журнал доступу, тож читається лише коли вкладку відкрито). */
@Component({
  selector: 'app-veteran-case-history',
  imports: [TranslocoPipe, KyivDatePipe, UiButton],
  template: `
    <ol data-test="case-history">
      @for (e of items(); track e.id) {
        <li>
          <time class="ui-mono">{{ e.at | kyivDate: true }}</time>
          <div><strong>{{ 'veteransDesk.events.' + e.kind | transloco }}</strong>
            <span class="ui-mute">{{ about(e) }}</span>
            @for (c of e.changes; track c.field) { <p>{{ line(c) }}</p> }
            @if (e.note) { <p class="note">{{ e.note }}</p> }</div>
        </li>
      }
    </ol>
    @if (loading()) { <p class="ui-mute">{{ 'app.loading' | transloco }}</p> }
    @else if (error()) { <p class="err" role="alert">{{ error() }}</p><button uiButton size="sm" type="button" (click)="load(false)">{{ 'veteransDesk.retry' | transloco }}</button> }
    @else if (cursor()) { <button uiButton size="sm" type="button" (click)="load(false)" data-test="history-more">{{ 'veteransDesk.more' | transloco }}</button> }
    @else if (!items().length) { <p class="ui-mute">{{ 'veteransDesk.card.noHistory' | transloco }}</p> }
  `,
  styles: `:host { font-size: 13px; } ol { list-style: none; margin: 0 0 8px; padding: 0; } li { display: grid; grid-template-columns: 140px 1fr; gap: 12px; padding: 10px 0; border-bottom: 1px solid var(--ui-line); }
    time { color: var(--ui-mute); font-size: 12px; } p { margin: 2px 0 0; } .note { white-space: pre-wrap; background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 10px; } .err { color: var(--ui-bad); }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranCaseHistory {
  readonly caseId = input.required<string>();
  readonly requests = input<readonly VeteranRequestDto[]>([]);
  private readonly api = inject(VeteransService);
  private readonly i18n = inject(TranslocoService);
  protected readonly items = signal<VeteranCaseEventDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly error = signal('');
  private readonly numbers = computed(() => new Map(this.requests().map((r) => [r.id, num(r.number)])));

  constructor() { effect(() => { this.caseId(); untracked(() => this.load(true)); }); }

  protected load(reset: boolean): void {
    if (this.loading()) return;
    if (reset) { this.items.set([]); this.cursor.set(null); }
    const cursor = this.cursor();
    this.loading.set(true);
    this.error.set('');
    this.api.listVeteranCaseHistory({ id: this.caseId(), ...(cursor ? { cursor } : {}) }, quiet()).subscribe({
      next: (p) => { this.loading.set(false); this.items.update((l) => [...l, ...p.items]); this.cursor.set(p.nextCursor); },
      error: (e: unknown) => { this.loading.set(false); this.error.set(deskError(this.i18n, e)); },
    });
  }

  protected about(e: VeteranCaseEventDto): string {
    const n = e.requestId ? this.numbers().get(e.requestId) : undefined;
    return [e.actor?.name ?? this.i18n.translate('veteransDesk.system'), n ? this.i18n.translate('veteransDesk.card.requestNo', { n }) : ''].filter(Boolean).join(' · ');
  }

  protected line(c: VeteranChangeDto): string {
    const key = `veteransDesk.changes.${c.field}`;
    const name = this.i18n.translate(key);
    const label = name === key ? this.i18n.translate('veteransDesk.changes.other') : name;
    const was = this.value(c.field, c.was), became = this.value(c.field, c.became);
    if (was && became) return `${label}: ${was} → ${became}`;
    if (became) return `${label}: ${became}`;
    return was ? this.i18n.translate('veteransDesk.changes.removed', { label, was }) : this.i18n.translate('veteransDesk.changes.touched', { label });
  }

  private value(field: string, v: string | null): string {
    if (!v) return '';
    if (VALUE_NAMES[field]) return this.i18n.translate(`${VALUE_NAMES[field]}.${v}`);
    if (v === 'true' || v === 'false') return this.i18n.translate(v === 'true' ? 'app.yes' : 'app.no');
    if (/^\d{4}-\d{2}-\d{2}$/.test(v)) return kyivDate(v);
    return /^\d+$/.test(v) ? v : '';
  }
}
