import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { BoardCardDto, BoardColumnDto, ShortlistRankDto, StageDto } from 'api';
import { UiAiBadge, UiButton, UiIcon, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { SlaBadge, slaState } from '../sla';
import { scoreTone, scoreView } from '../ai-score';

export interface MoveRequest { card: BoardCardDto; stage: string | null; }
export interface ShortlistRequest { card: BoardCardDto; shortlisted: boolean; }

/** Бал AI картки: з останнього рейтингу short list вакансії, інакше збережений у наймі. */
export function cardScore(card: BoardCardDto, ranks: ReadonlyMap<string, ShortlistRankDto>): number | null {
  const r = ranks.get(card.applicationId);
  const v = r ? r.score : card.aiScore;
  return v === null || v === undefined || v === '' ? null : Number(v);
}

/** Картки колонки з фільтром (short list, мінімальний бал) і сортуванням за балом (без балу — у кінці). */
export function visibleCards(cards: readonly BoardCardDto[], ranks: ReadonlyMap<string, ShortlistRankDto>,
  opts: { onlyShortlist?: boolean; minScore?: number | null; sortByScore?: boolean }): BoardCardDto[] {
  let out = cards.filter((c) => !opts.onlyShortlist || c.shortlisted);
  if (opts.minScore !== null && opts.minScore !== undefined) out = out.filter((c) => (cardScore(c, ranks) ?? -1) >= opts.minScore!);
  if (opts.sortByScore) out = [...out].sort((a, b) => (cardScore(b, ranks) ?? -1) - (cardScore(a, ranks) ?? -1));
  return out;
}

/** Наступний етап воронки після поточного (без відмови); для останнього активного — `hired`. */
export function nextStage(stages: readonly StageDto[], current: string): StageDto | null {
  const sorted = [...stages].sort((a, b) => Number(a.sortOrder) - Number(b.sortOrder));
  const i = sorted.findIndex((s) => s.code === current);
  return sorted.slice(i + 1).find((s) => s.code !== 'rejected') ?? null;
}

/** Дошка етапів: колонка на етап, картки кандидатів із позначкою SLA. */
@Component({
  selector: 'app-board',
  imports: [TranslocoPipe, UiButton, UiAiBadge, UiIcon, UiStatusBadge, SlaBadge, KyivDatePipe],
  template: `
    <div class="kanban">
      @for (col of columns(); track col.stage.code) {
        <section class="col" [attr.data-stage]="col.stage.code" [attr.aria-label]="col.stage.name">
          <header>
            {{ col.stage.name }}<span class="cnt">{{ visible(col.cards).length }}</span>
            @if (col.stage.slaDays) { <span class="sla">SLA {{ col.stage.slaDays }} {{ 'board.daysShort' | transloco }}</span> }
          </header>
          @for (card of visible(col.cards); track card.applicationId) {
            <article class="kc" [class.active]="card.applicationId === activeId()" [class.late]="state(card) === 'overdue'" [class.soon]="state(card) === 'soon'" data-test="card">
              <div class="top">
                <a class="nm" [attr.href]="'/recruiting/applications/' + card.applicationId" (click)="onOpen($event, card)"
                   [attr.data-app]="card.applicationId" [attr.aria-haspopup]="'dialog'" data-test="card-open">{{ card.candidateName }}</a>
                @switch (view(card).kind) {
                  @case ('score') {
                    <span class="sc ui-mono" [class]="'sc t-' + tone(score(card)!)" [attr.title]="'board.aiScoreTitle' | transloco: { score: score(card) }" data-test="card-score">AI {{ score(card) }}</span>
                  }
                  @case ('error') { <span class="na ui-mute" data-test="card-score-error">{{ 'peek.aiUnavailable' | transloco }}</span> }
                  @default {
                    @if (ranks().size) { <span class="na ui-mute" data-test="card-score-none">{{ 'peek.notScored' | transloco }}</span> }
                  }
                }
              </div>
              <div class="meta">
                <app-sla-badge [slaDueAt]="card.slaDueAt" [isOverdue]="card.isOverdue" [status]="card.status" [now]="now()" />
                <span class="ui-mute ui-mono">{{ card.stageEnteredAt | kyivDate }}</span>
              </div>
              @if (card.shortlisted) {
                <div class="meta" data-test="shortlisted">
                  <ui-status-badge tone="accent"><ui-icon name="star" [size]="12" /> {{ 'board.shortlist' | transloco }}</ui-status-badge>
                  @if (card.shortlistSource === 'ai') { <ui-ai-badge [label]="'board.byAi' | transloco" /> }
                </div>
              }
              @if (canShortlist() && card.status === 'active') {
                <button uiButton size="sm" variant="ghost" type="button" (click)="shortlist.emit({ card, shortlisted: !card.shortlisted })" data-test="shortlist-toggle">
                  {{ (card.shortlisted ? 'board.shortlistRemove' : 'board.shortlistAdd') | transloco }}
                </button>
              }
              @if (canMove() && card.status === 'active') {
                <div class="acts">
                  @if (next(col.stage.code); as n) {
                    <button uiButton size="sm" type="button" (click)="move.emit({ card, stage: n.code })" data-test="next">
                      {{ 'board.next' | transloco }}
                    </button>
                  }
                  <button uiButton size="sm" variant="ghost" type="button" (click)="move.emit({ card, stage: null })" data-test="to-stage">
                    {{ 'board.toStage' | transloco }}
                  </button>
                </div>
              }
            </article>
          }
        </section>
      }
    </div>
  `,
  styles: `
    .kanban { display: grid; grid-auto-flow: column; grid-auto-columns: minmax(180px, 1fr); gap: 10px; overflow-x: auto; padding-bottom: 8px; }
    .col { min-width: 0; background: var(--ui-bg-2); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 10px; display: flex; flex-direction: column; gap: 8px; }
    header { display: flex; align-items: baseline; flex-wrap: wrap; gap: 2px 6px; font-size: 12px; font-weight: 600; min-height: 34px; align-content: flex-start; }
    .cnt { font: 11px var(--ui-mono); color: var(--ui-mute); }
    .sla { flex-basis: 100%; font: 11px var(--ui-mono); color: var(--ui-mute); font-weight: 400; }
    .kc { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px 10px; display: flex; flex-direction: column; gap: 6px; box-shadow: var(--ui-shadow-1); }
    .kc.late { border-color: var(--ui-bad); background: var(--ui-bad-2); }
    .kc.soon { border-color: var(--ui-warn); background: var(--ui-warn-2); }
    .top { display: flex; align-items: flex-start; gap: 6px; justify-content: space-between; }
    .nm { font-size: 13px; font-weight: 500; color: var(--ui-ink); text-decoration: none; min-width: 0; overflow-wrap: anywhere; }
    .sc { flex: none; font-size: 11px; font-weight: 600; padding: 1px 6px; border-radius: 999px; background: var(--ui-bg-2); border: 1px solid var(--ui-line); }
    .na { flex: none; font-size: 11px; }
    .t-ok { color: var(--ui-ok); border-color: var(--ui-ok); background: var(--ui-ok-2); }
    .t-warn { color: var(--ui-warn); border-color: var(--ui-warn); background: var(--ui-warn-2); }
    .t-bad { color: var(--ui-bad); border-color: var(--ui-bad); background: var(--ui-bad-2); }
    .kc.active { outline: 2px solid var(--ui-acc); outline-offset: 1px; }
    .nm:hover { text-decoration: underline; }
    .meta { display: flex; gap: 6px; align-items: center; flex-wrap: wrap; font-size: 11px; }
    .acts { display: flex; gap: 4px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Board {
  readonly columns = input.required<BoardColumnDto[]>();
  readonly stages = input.required<StageDto[]>();
  readonly canMove = input(false);
  readonly now = input<number | undefined>(undefined);
  readonly canShortlist = input(false);
  /** Фільтр дошки «лише short list». */
  readonly onlyShortlist = input(false);
  /** Рейтинг AI за applicationId (останній short list вакансії). */
  readonly ranks = input<ReadonlyMap<string, ShortlistRankDto>>(new Map());
  readonly minScore = input<number | null>(null);
  readonly sortByScore = input(false);
  /** Рейтинг AI вакансії не завантажився (не 404): картки без балу підписані «оцінка недоступна». */
  readonly rankError = input(false);
  /** Картка, відкрита в бічній панелі. */
  readonly activeId = input<string | null>(null);
  readonly move = output<MoveRequest>();
  /** Звичайний клік по імені — швидка картка; Ctrl/⌘-клік відкриває повну картку в новій вкладці (звичайний href, не routerLink, щоб клік не навігував). */
  readonly open = output<BoardCardDto>();
  readonly shortlist = output<ShortlistRequest>();

  private readonly stageList = computed(() => this.stages());

  protected visible(cards: BoardCardDto[]): BoardCardDto[] {
    return visibleCards(cards, this.ranks(), { onlyShortlist: this.onlyShortlist(), minScore: this.minScore(), sortByScore: this.sortByScore() });
  }
  protected score(c: BoardCardDto) { return cardScore(c, this.ranks()); }
  protected view(c: BoardCardDto) { return scoreView(this.score(c), this.rankError()); }
  protected tone(s: number) { return scoreTone(s); }
  protected onOpen(e: MouseEvent, card: BoardCardDto): void {
    if (e.ctrlKey || e.metaKey || e.shiftKey || e.button !== 0) return;
    e.preventDefault();
    this.open.emit(card);
  }
  protected state(c: BoardCardDto) { return slaState(c.slaDueAt, c.isOverdue, c.status, this.now()); }
  protected next(code: string) { return nextStage(this.stageList(), code); }
}
