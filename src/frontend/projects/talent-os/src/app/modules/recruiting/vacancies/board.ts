import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { BoardCardDto, BoardColumnDto, StageDto } from 'api';
import { UiAiBadge, UiButton, UiIcon, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { SlaBadge, slaState } from '../sla';

export interface MoveRequest { card: BoardCardDto; stage: string | null; }
export interface ShortlistRequest { card: BoardCardDto; shortlisted: boolean; }

/** Наступний етап воронки після поточного (без відмови); для останнього активного — `hired`. */
export function nextStage(stages: readonly StageDto[], current: string): StageDto | null {
  const sorted = [...stages].sort((a, b) => Number(a.sortOrder) - Number(b.sortOrder));
  const i = sorted.findIndex((s) => s.code === current);
  return sorted.slice(i + 1).find((s) => s.code !== 'rejected') ?? null;
}

/** Дошка етапів: колонка на етап, картки кандидатів із позначкою SLA. */
@Component({
  selector: 'app-board',
  imports: [RouterLink, TranslocoPipe, UiButton, UiAiBadge, UiIcon, UiStatusBadge, SlaBadge, KyivDatePipe],
  template: `
    <div class="kanban">
      @for (col of columns(); track col.stage.code) {
        <section class="col" [attr.data-stage]="col.stage.code" [attr.aria-label]="col.stage.name">
          <header>
            {{ col.stage.name }}<span class="cnt">{{ visible(col.cards).length }}</span>
            @if (col.stage.slaDays) { <span class="sla">SLA {{ col.stage.slaDays }} {{ 'board.daysShort' | transloco }}</span> }
          </header>
          @for (card of visible(col.cards); track card.applicationId) {
            <article class="kc" [class.late]="state(card) === 'overdue'" [class.soon]="state(card) === 'soon'" data-test="card">
              <a class="nm" [routerLink]="['/recruiting/applications', card.applicationId]">{{ card.candidateName }}</a>
              <div class="meta">
                <app-sla-badge [slaDueAt]="card.slaDueAt" [isOverdue]="card.isOverdue" [status]="card.status" [now]="now()" />
                <span class="ui-mute ui-mono">{{ card.stageEnteredAt | kyivDate }}</span>
              </div>
              @if (card.shortlisted) {
                <div class="meta" data-test="shortlisted">
                  <ui-status-badge tone="accent"><ui-icon name="star" [size]="12" /> {{ 'board.shortlist' | transloco }}</ui-status-badge>
                  @if (card.shortlistSource === 'ai') {
                    <ui-ai-badge [label]="'AI ' + card.aiScore" [tooltip]="'board.aiScoreTitle' | transloco: { score: card.aiScore }" />
                  }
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
    .nm { font-size: 13px; font-weight: 500; color: var(--ui-ink); text-decoration: none; }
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
  readonly move = output<MoveRequest>();
  readonly shortlist = output<ShortlistRequest>();

  private readonly stageList = computed(() => this.stages());

  protected visible(cards: BoardCardDto[]): BoardCardDto[] { return this.onlyShortlist() ? cards.filter((c) => c.shortlisted) : cards; }
  protected state(c: BoardCardDto) { return slaState(c.slaDueAt, c.isOverdue, c.status, this.now()); }
  protected next(code: string) { return nextStage(this.stageList(), code); }
}
