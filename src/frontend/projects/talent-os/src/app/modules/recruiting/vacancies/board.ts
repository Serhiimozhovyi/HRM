import { CdkDrag, CdkDragDrop, CdkDropList, CdkDropListGroup } from '@angular/cdk/drag-drop';
import { CdkScrollable } from '@angular/cdk/scrolling';
import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { BoardCardDto, BoardColumnDto, ShortlistRankDto, StageDto } from 'api';
import { UiAiBadge, UiButton, UiIcon } from 'ui';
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
  opts: { onlyShortlist?: boolean; minScore?: number | null; sortByScore?: boolean; text?: string }): BoardCardDto[] {
  let out = cards.filter((c) => !opts.onlyShortlist || c.shortlisted);
  if (opts.minScore !== null && opts.minScore !== undefined) out = out.filter((c) => (cardScore(c, ranks) ?? -1) >= opts.minScore!);
  const words = (opts.text ?? '').toLowerCase().split(/\s+/).filter(Boolean);
  if (words.length) out = out.filter((c) => words.every((w) => c.candidateName.toLowerCase().includes(w)));
  if (opts.sortByScore) out = [...out].sort((a, b) => (cardScore(b, ranks) ?? -1) - (cardScore(a, ranks) ?? -1));
  return out;
}

/** Наступний етап воронки після поточного (без відмови); для останнього активного — `hired`. */
export function nextStage(stages: readonly StageDto[], current: string): StageDto | null {
  const sorted = [...stages].sort((a, b) => Number(a.sortOrder) - Number(b.sortOrder));
  const i = sorted.findIndex((s) => s.code === current);
  return sorted.slice(i + 1).find((s) => s.code !== 'rejected') ?? null;
}

/** Дошка етапів: колонка на етап, картки кандидатів із позначкою SLA. Перехід — перетягуванням або кнопками картки (з клавіатури). */
@Component({
  selector: 'app-board',
  imports: [TranslocoPipe, UiButton, UiAiBadge, UiIcon, SlaBadge, KyivDatePipe, CdkDrag, CdkDropList, CdkDropListGroup, CdkScrollable],
  template: `
    <div class="kanban" cdkDropListGroup cdkScrollable>
      @for (col of columns(); track col.stage.code) {
        <section class="col" [attr.data-stage]="col.stage.code" [attr.aria-label]="col.stage.name">
          <header>
            <span class="ttl">{{ col.stage.name }}</span><span class="cnt">{{ visible(col.cards).length }}</span>
            @if (col.stage.slaDays) { <span class="sla">SLA {{ col.stage.slaDays }} {{ 'board.daysShort' | transloco }}</span> }
          </header>
          <div class="list" cdkDropList [cdkDropListData]="col.stage.code" [cdkDropListSortingDisabled]="true" [cdkDropListDisabled]="!canMove()" (cdkDropListDropped)="dropped($event)">
          @for (card of visible(col.cards); track card.applicationId) {
            <article class="kc" cdkDrag [cdkDragData]="card" [cdkDragDisabled]="!canMove() || card.status !== 'active'"
                     [class.active]="card.applicationId === activeId()" [class.late]="state(card) === 'overdue'" [class.soon]="state(card) === 'soon'" data-test="card">
              <div class="top">
                <a class="nm" draggable="false" [attr.href]="'/recruiting/applications/' + card.applicationId" (click)="onOpen($event, card)"
                   [attr.data-app]="card.applicationId" [attr.aria-haspopup]="'dialog'" data-test="card-open">{{ card.candidateName }}</a>
                @if (canShortlist() && card.status === 'active') {
                  <button type="button" class="star" [class.on]="card.shortlisted" [attr.aria-pressed]="!!card.shortlisted" (click)="shortlist.emit({ card, shortlisted: !card.shortlisted })"
                          [attr.aria-label]="(card.shortlisted ? 'board.shortlistRemove' : 'board.shortlistAdd') | transloco" [attr.title]="(card.shortlisted ? 'board.shortlistRemove' : 'board.shortlistAdd') | transloco" data-test="shortlist-toggle">
                    <ui-icon name="star" [size]="15" />
                  </button>
                }
              </div>
              <div class="meta">
                <app-sla-badge [slaDueAt]="card.slaDueAt" [isOverdue]="card.isOverdue" [status]="card.status" [now]="now()" />
                @switch (view(card).kind) {
                  @case ('score') {
                    <span [class]="'sc ui-mono t-' + tone(score(card)!)" [attr.title]="'board.aiScoreTitle' | transloco: { score: score(card) }" data-test="card-score">AI {{ score(card) }}</span>
                  }
                  @case ('error') { <span class="ui-mute" data-test="card-score-error">{{ 'peek.aiUnavailable' | transloco }}</span> }
                  @default {
                    @if (ranks().size) { <span class="ui-mute" data-test="card-score-none">{{ 'peek.notScored' | transloco }}</span> }
                  }
                }
                @if (card.shortlisted) {
                  <span class="short" data-test="shortlisted">{{ 'board.shortlist' | transloco }}@if (card.shortlistSource === 'ai') { <ui-ai-badge [label]="'board.byAi' | transloco" /> }</span>
                }
              </div>
              <div class="acts">
                <span class="ui-mute since" [attr.title]="'board.since' | transloco">{{ card.stageEnteredAt | kyivDate }}</span>
                @if (canMove() && card.status === 'active') {
                  <button uiButton size="sm" variant="ghost" type="button" (click)="move.emit({ card, stage: null })" data-test="to-stage">{{ 'board.toStage' | transloco }}</button>
                  @if (next(col.stage.code); as n) {
                    <button uiButton size="sm" type="button" [attr.title]="n.name" (click)="move.emit({ card, stage: n.code })" data-test="next">{{ 'board.next' | transloco }}</button>
                  }
                }
              </div>
            </article>
          }
          </div>
        </section>
      }
    </div>
  `,
  styles: `
    .kanban { display: grid; grid-auto-flow: column; grid-auto-columns: minmax(248px, 1fr); gap: 10px; overflow-x: auto; padding-bottom: 8px; max-height: calc(100vh - 150px); min-height: 320px; }
    .col { min-width: 0; min-height: 0; background: var(--ui-bg-2); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); display: flex; flex-direction: column; }
    header { flex: none; display: flex; align-items: center; gap: 6px; padding: 10px 12px 8px; font-size: 13px; font-weight: 600; }
    .ttl { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .cnt { font-size: 12px; font-weight: 500; color: var(--ui-mute); }
    .sla { margin-left: auto; flex: none; font-size: 11px; color: var(--ui-mute); font-weight: 400; }
    .list { flex: 1; min-height: 80px; overflow-y: auto; display: flex; flex-direction: column; gap: 8px; padding: 2px 8px 10px; border-radius: var(--ui-r-2); }
    .list.cdk-drop-list-dragging { background: var(--ui-acc-2); }
    .kc { position: relative; flex: none; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 9px 10px 8px 12px; display: flex; flex-direction: column; gap: 6px; box-shadow: var(--ui-shadow-1); cursor: pointer; }
    .kc:hover { border-color: var(--ui-line-2); }
    .kc.late::before, .kc.soon::before { content: ''; position: absolute; inset: 8px auto 8px 0; width: 3px; border-radius: 0 3px 3px 0; background: var(--ui-bad); }
    .kc.soon::before { background: var(--ui-warn); }
    .kc.cdk-drag-placeholder { opacity: 0.35; }
    .kc.cdk-drag-preview { box-shadow: var(--ui-shadow-pop); cursor: grabbing; }
    .top { display: flex; align-items: flex-start; gap: 6px; justify-content: space-between; }
    .nm { font-size: 13px; font-weight: 600; line-height: 1.35; color: var(--ui-ink); text-decoration: none; min-width: 0; overflow-wrap: break-word; }
    /* посилання розтягнуто на всю картку: клік будь-де відкриває, кнопки лежать вище */
    .nm::after { content: ''; position: absolute; inset: 0; }
    .kc button { position: relative; z-index: 1; }
    .star { flex: none; width: 24px; height: 24px; margin: -3px -4px 0 0; border: 0; border-radius: 6px; background: none; color: var(--ui-mute-2); display: grid; place-items: center; cursor: pointer; }
    .star:hover { background: var(--ui-hover); color: var(--ui-ink); }
    .star.on { color: var(--ui-acc); }
    .sc { font-size: 11px; font-weight: 600; padding: 1px 6px; border-radius: 999px; background: var(--ui-bg-2); border: 1px solid var(--ui-line); }
    .t-ok { color: var(--ui-ok); border-color: var(--ui-ok); background: var(--ui-ok-2); }
    .t-warn { color: var(--ui-warn); border-color: var(--ui-warn); background: var(--ui-warn-2); }
    .t-bad { color: var(--ui-bad); border-color: var(--ui-bad); background: var(--ui-bad-2); }
    .short { display: inline-flex; gap: 4px; align-items: center; color: var(--ui-acc); font-weight: 500; }
    .kc.active { outline: 2px solid var(--ui-acc); outline-offset: 1px; }
    .nm:hover { text-decoration: underline; }
    .meta { display: flex; gap: 6px; align-items: center; flex-wrap: wrap; font-size: 11px; }
    .acts { display: flex; gap: 4px; align-items: center; min-height: 28px; }
    .since { margin-right: auto; font-size: 12px; }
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
  /** Пошук за ім'ям кандидата на дошці. */
  readonly text = input('');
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
    return visibleCards(cards, this.ranks(), { onlyShortlist: this.onlyShortlist(), minScore: this.minScore(), sortByScore: this.sortByScore(), text: this.text() });
  }
  protected score(c: BoardCardDto) { return cardScore(c, this.ranks()); }
  protected view(c: BoardCardDto) { return scoreView(this.score(c), this.rankError()); }
  protected tone(s: number) { return scoreTone(s); }
  protected onOpen(e: MouseEvent, card: BoardCardDto): void {
    if (e.ctrlKey || e.metaKey || e.shiftKey || e.button !== 0) return;
    e.preventDefault();
    this.open.emit(card);
  }
  /** Перетягнули на інший етап: перехід підтверджує діалог (коментар, лист, причина відмови), до того картка лишається на місці. */
  protected dropped(e: CdkDragDrop<string, string, BoardCardDto>): void {
    if (e.previousContainer !== e.container) this.move.emit({ card: e.item.data, stage: e.container.data });
  }

  protected state(c: BoardCardDto) { return slaState(c.slaDueAt, c.isOverdue, c.status, this.now()); }
  protected next(code: string) { return nextStage(this.stageList(), code); }
}
