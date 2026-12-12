import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CandidateFilter, CandidateRowDto, RecruitingService, StageDto } from 'api';
import { UiButton, UiDrawer } from 'ui';
import { ApplicationPeek } from '../recruiting/applications/application-peek';

export interface ReviewSummary { advanced: number; rejected: number; skipped: number; }
const PAGE = 25;

/**
 * Сесія розбору (F-008): записи вихідного відбору по одному в тій самій панелі найму.
 * «Далі» / «Відмова» записуються діалогом етапу, «Пропустити» нічого не змінює. Наступний відкривається сам,
 * включно з наступною сторінкою за курсором; оброблений найм у сесії більше не з'являється. Після останнього — підсумок.
 */
@Component({
  selector: 'app-review-session',
  imports: [TranslocoPipe, UiButton, UiDrawer, ApplicationPeek],
  template: `
    @if (state() === 'active' && current(); as c) {
      <app-application-peek [applicationId]="c.primaryApplication!.id" [stages]="stages()" [fallbackName]="c.fullName"
                            [position]="progress()" [review]="true"
                            (reviewed)="onReviewed($event)" (skipped)="onSkipped()" (closed)="exit()" />
    } @else {
      <ui-drawer [title]="'review.title' | transloco" [closeLabel]="'peek.close' | transloco" (closed)="exit()">
        @switch (state()) {
          @case ('loading') { <div class="skel" aria-hidden="true" data-test="review-loading"><span></span><span></span></div> }
          @case ('error') {
            <div class="state" role="alert" data-test="review-error">
              <p>{{ 'review.error' | transloco }}</p>
              <button uiButton size="sm" type="button" (click)="retry()" data-test="review-retry">{{ 'peek.retry' | transloco }}</button>
            </div>
          }
          @default {
            <div class="sum" data-test="review-summary" aria-live="polite">
              <p class="lead">{{ (total() ? 'review.done' : 'review.nothing') | transloco }}</p>
              <dl>
                <dt>{{ 'review.advanced' | transloco }}</dt><dd class="ui-mono" data-test="sum-advanced">{{ counts().advanced }}</dd>
                <dt>{{ 'review.rejected' | transloco }}</dt><dd class="ui-mono" data-test="sum-rejected">{{ counts().rejected }}</dd>
                <dt>{{ 'review.skipped' | transloco }}</dt><dd class="ui-mono" data-test="sum-skipped">{{ counts().skipped }}</dd>
              </dl>
            </div>
          }
        }
        <ng-container uiDrawerActions>
          <button uiButton [variant]="state() === 'done' ? 'primary' : 'secondary'" type="button" (click)="exit()" data-test="review-exit">{{ 'review.exit' | transloco }}</button>
        </ng-container>
      </ui-drawer>
    }
  `,
  styles: `
    .skel { display: flex; flex-direction: column; gap: 10px; } .skel span { height: 64px; background: var(--ui-bg-2); border-radius: var(--ui-r); }
    .state { display: flex; flex-direction: column; gap: 8px; align-items: flex-start; } .state p { margin: 0; }
    .lead { font-size: 14px; font-weight: 600; margin: 0 0 12px; }
    dl { display: grid; grid-template-columns: 160px auto; gap: 6px 12px; margin: 0; font-size: 13px; } dt { color: var(--ui-mute); } dd { margin: 0; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ReviewSession implements OnInit {
  /** Той самий відбір, з якого розпочато розбір («Нові відгуки» в області «мої» / «усі»). */
  readonly filter = input.required<CandidateFilter>();
  readonly stages = input<StageDto[]>([]);
  /** Вихід: підсумок сесії; батько повертає вихідний відбір і фокус. */
  readonly exited = output<ReviewSummary>();

  private readonly api = inject(RecruitingService);
  private readonly i18n = inject(TranslocoService);

  protected readonly state = signal<'loading' | 'active' | 'error' | 'done'>('loading');
  protected readonly pending = signal<CandidateRowDto[]>([]);
  protected readonly counts = signal<ReviewSummary>({ advanced: 0, rejected: 0, skipped: 0 });
  protected readonly current = computed(() => this.pending()[0] ?? null);
  protected readonly total = computed(() => { const c = this.counts(); return c.advanced + c.rejected + c.skipped; });
  protected readonly progress = computed(() => this.i18n.translate('review.progress', { n: this.total() + 1 }));

  private cursor: string | null = null;
  /** Найми, які вже пройшли сесію (будь-яким рішенням): у наступних сторінках їх не показуємо. */
  private readonly seen = new Set<string>();
  private seq = 0;

  ngOnInit(): void { this.fetch(null); }

  protected retry(): void { this.fetch(this.cursor); }

  private fetch(cursor: string | null): void {
    const mine = ++this.seq;
    this.state.set('loading');
    this.api.searchCandidates({ body: {
      q: null, cursor, viewId: null, include: null, limit: PAGE,
      sort: { field: 'nextDueAt', dir: 'asc' }, filter: this.filter(),
    } }).subscribe({
      next: (r) => {
        if (mine !== this.seq) return;
        this.cursor = r.nextCursor ?? null;
        const fresh = r.items.filter((x) => !!x.primaryApplication && !this.seen.has(x.primaryApplication.id));
        this.pending.set(fresh);
        if (fresh.length) this.state.set('active');
        else if (this.cursor) this.fetch(this.cursor);
        else this.state.set('done');
      },
      error: () => { if (mine === this.seq) this.state.set('error'); },
    });
  }

  private advance(): void {
    const c = this.current();
    if (c?.primaryApplication) this.seen.add(c.primaryApplication.id);
    this.pending.update((l) => l.slice(1));
    if (this.pending().length) return;
    if (this.cursor) this.fetch(this.cursor);
    else this.state.set('done');
  }

  /** Лічильник змінюється лише після успішного запису етапу (подія приходить з панелі після відповіді сервера). */
  protected onReviewed(e: { applicationId: string; result: 'advanced' | 'rejected' }): void {
    if (e.applicationId !== this.current()?.primaryApplication?.id) return;
    this.counts.update((c) => ({ ...c, [e.result]: c[e.result] + 1 }));
    this.advance();
  }

  protected onSkipped(): void {
    this.counts.update((c) => ({ ...c, skipped: c.skipped + 1 }));
    this.advance();
  }

  protected exit(): void { this.exited.emit(this.counts()); }
}
