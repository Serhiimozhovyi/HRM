import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { AgendaItemDto, EngagementService, InboxItemDto } from 'api';
import { UiButton, UiEmptyState } from 'ui';
import { kyivIso } from '../development/kyiv-time';
import { ManagerInbox, addDays, kyivToday } from '../manager/manager-common';
import { dayLabel, kyivDay, kyivTime, weekStart } from '../recruiting/interviews/interview-time';
import { AgendaForm } from './agenda-form';
import { MANAGER_STYLES, isOff, quiet } from './engagement-common';

/** Вкладка «Календар»: тиждень керівника — власні зустрічі й задачі та строки вхідних дій. Чужих записів тут немає. */
@Component({
  selector: 'app-agenda-page',
  imports: [TranslocoPipe, RouterLink, UiButton, UiEmptyState, AgendaForm],
  template: `
    @if (off()) { <ui-empty-state icon="info" [title]="'engagement.off' | transloco" data-test="agenda-off" /> }
    @else {
      <div class="ui-filters bar">
        <button uiButton variant="ghost" type="button" (click)="go(-7)" data-test="prev">{{ 'interviews.earlier' | transloco }}</button>
        <span class="ui-mono">{{ label(from()) }} – {{ label(to()) }}</span>
        <button uiButton variant="ghost" type="button" (click)="go(7)" data-test="next">{{ 'interviews.later' | transloco }}</button>
        @if (from() !== thisWeek) { <button uiButton variant="ghost" type="button" (click)="show(today)">{{ 'interviews.thisWeek' | transloco }}</button> }
        <button class="push" uiButton variant="primary" type="button" (click)="create(from() === thisWeek ? today : from())" data-test="agenda-add">{{ 'engagement.agenda.create' | transloco }}</button>
      </div>
      @if (failed()) { <ui-empty-state icon="alert" [title]="'engagement.failed' | transloco"><button uiButton type="button" (click)="load()">{{ 'engagement.retry' | transloco }}</button></ui-empty-state> }
      @else {
        @if (late().length) {
          <section class="late" data-test="agenda-late"><h2>{{ 'engagement.agenda.late' | transloco }}</h2>
            <ul>@for (x of late(); track x.key) { <li><a [routerLink]="path(x.link)" [queryParams]="query(x.link)">{{ x.title }}: {{ x.subject }}</a></li> }</ul></section>
        }
        <div class="week" [attr.aria-busy]="loading()">
          @for (d of days(); track d.day) {
            <section [class.today]="d.day === today" [attr.data-test]="'day-' + d.day">
              <h2>{{ label(d.day) }}<button class="linkbtn" type="button" (click)="create(d.day)" [attr.aria-label]="('engagement.agenda.addOn' | transloco) + ' ' + label(d.day)">+</button></h2>
              @for (i of d.items; track i.id) {
                <button class="ev" [class.task]="i.kind === 'task'" [class.done]="i.done" type="button" (click)="form.set({ item: i, date: d.day })" data-test="agenda-item">
                  <span class="time">{{ time(i.startsAt) }}@if (i.endsAt) {–{{ time(i.endsAt) }}}@if (i.kind === 'task') { · {{ 'engagement.agenda.task' | transloco }} }</span>{{ i.title }}
                  @if (i.done) { <span class="time">{{ 'engagement.agenda.isDone' | transloco }}</span> }
                </button>
              }
              @for (x of d.due; track x.key) { <a class="ev due" [routerLink]="path(x.link)" [queryParams]="query(x.link)" data-test="agenda-due"><span class="time">{{ 'engagement.agenda.deadline' | transloco }}</span>{{ x.title }}</a> }
            </section>
          }
        </div>
        <p class="mute small">{{ 'engagement.agenda.private' | transloco }}</p>
      }
    }
    @if (form(); as f) { <app-agenda-form [item]="f.item" [date]="f.date" (closed)="form.set(null)" (saved)="form.set(null); load()" /> }
  `,
  styles: `${MANAGER_STYLES}
    .bar { align-items: center; } .push { margin-left: auto; }
    .week { display: grid; grid-template-columns: repeat(7, minmax(0, 1fr)); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); overflow: hidden; margin-bottom: 8px; }
    .week section { min-height: 320px; padding: 8px; border-left: 1px solid var(--ui-line); display: flex; flex-direction: column; gap: 6px; min-width: 0; }
    .week section:first-child { border-left: 0; } .today { background: var(--ui-bg-2); }
    h2 { font-size: 12px; font-weight: 600; margin: 0; display: flex; justify-content: space-between; align-items: center; } h2 .linkbtn { font-size: 16px; min-width: 24px; min-height: 24px; }
    .today h2 { color: var(--ui-acc); }
    .ev { display: block; width: 100%; text-align: left; border: 1px solid var(--ui-line); border-left: 3px solid var(--ui-acc); border-radius: var(--ui-r); background: var(--ui-bg); color: var(--ui-ink); padding: 6px 8px; font: 13px var(--ui-sans); cursor: pointer; overflow-wrap: anywhere; text-decoration: none; }
    .ev:hover { background: var(--ui-hover); } .ev.task { border-left-color: var(--ui-ink-2); } .ev.due { border-left-color: var(--ui-warn); } .ev.done { color: var(--ui-mute); }
    .time { display: block; font: 11px var(--ui-mono); color: var(--ui-mute); }
    .late { border: 1px solid var(--ui-warn); border-radius: var(--ui-r-2); padding: 10px 14px; margin-bottom: 12px; } .late h2 { font-size: 13px; } .late ul { margin: 6px 0 0; padding-left: 18px; font-size: 13px; } .late a { color: var(--ui-ink); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AgendaPage {
  private readonly api = inject(EngagementService);
  private readonly inbox = inject(ManagerInbox);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  protected readonly today = kyivToday();
  protected readonly thisWeek = weekStart(this.today);
  protected readonly from = signal(this.thisWeek);
  protected readonly to = computed(() => addDays(this.from(), 6));
  protected readonly items = signal<AgendaItemDto[]>([]);
  protected readonly actions = signal<InboxItemDto[]>([]);
  protected readonly loading = signal(true);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly form = signal<{ item: AgendaItemDto | null; date: string } | null>(null);
  protected readonly label = dayLabel;
  protected readonly time = kyivTime;
  protected readonly path = (link: string): string => link.split('?')[0];
  protected readonly query = (link: string): Record<string, string> => Object.fromEntries(new URLSearchParams(link.split('?')[1] ?? ''));
  /** Прострочені дії, яких на видимому тижні немає: лише на поточному тижні. */
  protected readonly late = computed(() => (this.from() === this.thisWeek ? this.actions().filter((a) => a.dueOn && a.dueOn < this.from()).slice(0, 5) : []));
  protected readonly days = computed(() => Array.from({ length: 7 }, (_, n) => {
    const day = addDays(this.from(), n);
    return { day, items: this.items().filter((i) => kyivDay(i.startsAt) === day), due: this.actions().filter((a) => a.dueOn === day) };
  }));
  private seq = 0;

  constructor() {
    this.route.queryParamMap.pipe(takeUntilDestroyed()).subscribe((q) => {
      const date = q.get('date') ?? '';
      this.from.set(weekStart(/^\d{4}-\d{2}-\d{2}$/.test(date) ? date : this.today));
      this.load();
    });
    this.inbox.read().subscribe({ next: (r) => this.actions.set(r.items), error: () => undefined });
  }

  protected go(days: number): void { this.show(addDays(this.from(), days)); }
  protected show(date: string): void { void this.router.navigate([], { relativeTo: this.route, queryParams: { date: weekStart(date) === this.thisWeek ? null : date }, replaceUrl: true }); }
  protected create(date: string): void { this.form.set({ item: null, date }); }

  protected load(): void {
    const id = ++this.seq;
    this.loading.set(true);
    this.failed.set(false);
    this.api.listAgenda({ from: kyivIso(this.from(), '00:00'), to: kyivIso(addDays(this.from(), 7), '00:00') }, quiet()).subscribe({
      next: (l) => { if (id === this.seq) { this.items.set(l); this.loading.set(false); } },
      error: (e: unknown) => { if (id === this.seq) { this.loading.set(false); this.off.set(isOff(e)); this.failed.set(!isOff(e)); } },
    });
  }
}
