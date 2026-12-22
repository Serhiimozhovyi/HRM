import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { InterviewDto, RecruitingService } from 'api';
import { UiButton, UiEmptyState, UiPageHeader } from 'ui';
import { listState } from '../../../core/list-state';
import { InterviewRows } from './interview-rows';
import { addDays, byDay, dayLabel, kyivDay, weekStart } from './interview-time';

/** «Співбесіди»: тиждень за днями, свої або всі видимі; без підсумку — окремо вгорі. */
@Component({
  selector: 'app-interviews-page',
  imports: [TranslocoPipe, UiPageHeader, UiButton, UiEmptyState, InterviewRows],
  template: `
    <ui-page-header [title]="'interviews.title' | transloco" [subtitle]="'interviews.subtitle' | transloco" />
    <div class="ui-filters bar">
      <div class="ui-seg" role="group" [attr.aria-label]="'interviews.whose' | transloco">
        <button type="button" [attr.aria-pressed]="mine()" (click)="setMine(true)" data-test="mine">{{ 'interviews.mine' | transloco }}</button>
        <button type="button" [attr.aria-pressed]="!mine()" (click)="setMine(false)" data-test="all">{{ 'interviews.all' | transloco }}</button>
      </div>
      <button uiButton variant="ghost" type="button" (click)="go(-7)" data-test="prev">{{ 'interviews.earlier' | transloco }}</button>
      <span class="ui-mono">{{ label(from()) }} – {{ label(to()) }}</span>
      <button uiButton variant="ghost" type="button" (click)="go(7)" data-test="next">{{ 'interviews.later' | transloco }}</button>
      @if (from() !== thisWeek) { <button uiButton variant="ghost" type="button" (click)="go(0)">{{ 'interviews.thisWeek' | transloco }}</button> }
      <label class="check"><input type="checkbox" [checked]="withCancelled()" (change)="withCancelled.set(!withCancelled())" />{{ 'interviews.withCancelled' | transloco }}</label>
    </div>
    @if (waiting().length > 0) {
      <section class="day warn" data-test="waiting">
        <h2>{{ 'interviews.waitingTitle' | transloco }}</h2>
        <app-interview-rows [items]="waiting()" [showDay]="true" (changed)="load()" />
      </section>
    }
    @for (d of days(); track d.day) {
      <section class="day" [class.today]="d.day === today">
        <h2>{{ label(d.day) }}@if (d.day === today) { <span class="ui-mute">{{ 'interviews.today' | transloco }}</span> }</h2>
        <app-interview-rows [items]="d.items" (changed)="load()" />
      </section>
    } @empty {
      @if (loaded()) { <ui-empty-state [title]="'interviews.empty' | transloco" [description]="'interviews.emptyText' | transloco" /> }
    }
  `,
  styles: `
    .bar { align-items: center; }
    .check { display: flex; gap: 8px; align-items: center; font-size: 13px; margin-left: auto; }
    .day { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 10px 16px; margin-bottom: 12px; max-width: 1080px; }
    .today { border-color: var(--ui-acc); }
    .warn { border-color: var(--ui-warn); }
    h2 { font-size: 14px; font-weight: 600; margin: 0 0 4px; display: flex; gap: 8px; }
    h2 span { font-weight: 400; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class InterviewsPage implements OnInit {
  private readonly api = inject(RecruitingService);
  private readonly ls = listState('interviews');

  protected readonly today = kyivDay(new Date());
  protected readonly thisWeek = weekStart(this.today);
  protected readonly label = dayLabel;
  protected readonly mine = computed(() => this.ls.v('scope') !== 'all');
  protected readonly from = computed(() => (/^\d{4}-\d{2}-\d{2}$/.test(this.ls.v('week')) ? weekStart(this.ls.v('week')) : this.thisWeek));
  protected readonly to = computed(() => addDays(this.from(), 6));
  protected readonly withCancelled = signal(false);
  protected readonly loaded = signal(false);
  private readonly items = signal<InterviewDto[]>([]);
  private readonly past = signal<InterviewDto[]>([]);
  /** Минулі без підсумку за 30 днів, якими користувач керує: щоб «відбулася / не з'явився» не губилося. */
  protected readonly waiting = computed(() => this.past().filter((i) => i.canManage && Date.parse(i.startsAt) <= Date.now()));
  protected readonly days = computed(() => byDay(this.items().filter((i) => this.withCancelled() || i.status !== 'cancelled')));
  private request = 0;

  ngOnInit(): void { this.load(); }

  protected setMine(mine: boolean): void {
    void this.ls.set({ scope: mine ? '' : 'all' });
    this.load();
  }

  protected go(days: number): void {
    const week = days === 0 ? this.thisWeek : addDays(this.from(), days);
    void this.ls.set({ week: week === this.thisWeek ? '' : week });
    this.load();
  }

  protected load(): void {
    const request = ++this.request;
    const mine = this.mine();
    this.api.listInterviews({ from: this.from(), to: this.to(), mine }).subscribe((r) => {
      if (request !== this.request) return;
      this.items.set(r);
      this.loaded.set(true);
    });
    this.api.listInterviews({ from: addDays(this.today, -30), to: this.today, mine, status: 'planned' }).subscribe((r) => {
      if (request === this.request) this.past.set(r);
    });
  }
}
