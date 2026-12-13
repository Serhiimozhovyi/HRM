import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { TranslocoPipe } from '@jsverse/transloco';
import { InboxDto, InboxItemDto, ManagerCabinetService } from 'api';
import { HttpErrorResponse } from '@angular/common/http';
import { UiDrawer, UiEmptyState, UiFormField, UiPageHeader } from 'ui';
import { HrRequestAction } from '../home/hr-request-action';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { PERMISSIONS } from '../../core/permissions';
import { InboxItems, InboxReview } from './manager-tables';
import { MANAGER_STYLES, ManagerInbox, addDays, kyivToday, num, quiet } from './manager-common';

export type InboxGroupKey = 'overdue' | 'week' | 'later';

/** Групи вхідних: прострочено / цього тижня (до неділі) / пізніше й без строку. Порядок усередині групи — як від сервера. */
export function groupInbox(items: readonly InboxItemDto[], today: string): { key: InboxGroupKey; items: InboxItemDto[] }[] {
  const dow = new Date(`${today}T12:00:00Z`).getUTCDay() || 7; // пн = 1 … нд = 7
  const weekEnd = addDays(today, 7 - dow);
  const groups: Record<InboxGroupKey, InboxItemDto[]> = { overdue: [], week: [], later: [] };
  for (const it of items) {
    if (it.overdue || (it.dueOn && it.dueOn < today)) groups.overdue.push(it);
    else if (it.dueOn && it.dueOn <= weekEnd) groups.week.push(it);
    else groups.later.push(it);
  }
  return (['overdue', 'week', 'later'] as const).filter((k) => groups[k].length > 0).map((key) => ({ key, items: groups[key] }));
}

/**
 * «Вхідні»: дії поточного користувача з усіх модулів (рішення по кандидату, погодження, задачі, анкета точки, рішення по ВТ).
 * Кожна дія веде на наявний екран, де її виконують; після виконання зникає з переліку (сервер рахує на льоту).
 */
@Component({
  selector: 'app-manager-inbox-page',
  imports: [UiPageHeader, UiFormField, UiEmptyState, UiDrawer, HrRequestAction, InboxItems, RouterLink, TranslocoPipe, HasPermissionDirective],
  template: `
    <ui-page-header [title]="'manager.inbox.title' | transloco" [subtitle]="'manager.inbox.subtitle' | transloco">
      <a *hasPermission="perms.managerCabinetRead" routerLink="/manager" data-test="to-cabinet">{{ 'manager.title' | transloco }}</a>
    </ui-page-header>

    @if (off()) {
      <ui-empty-state icon="info" [title]="'manager.off.title' | transloco" [description]="'manager.off.text' | transloco" data-test="inbox-off" />
    } @else if (failed()) {
      <ui-empty-state icon="alert" [title]="'manager.failed.title' | transloco" data-test="inbox-failed" />
    } @else if (data(); as d) {
      @if (d.modules.length > 1 || module()) {
        <div class="filters">
          <ui-form-field #m [label]="'manager.inbox.module' | transloco">
            <select [id]="m.controlId" (change)="setModule($any($event.target).value)" data-test="inbox-module">
              <option value="">{{ 'manager.inbox.allModules' | transloco }}</option>
              @for (x of modules(); track x.module) { <option [value]="x.module" [selected]="module() === x.module">{{ 'manager.module.' + x.module.toLowerCase() | transloco }} ({{ num(x.count) }})</option> }
            </select>
          </ui-form-field>
        </div>
      }
      @if (overdueOnly()) {
        <p class="notice" data-test="inbox-overdue-filter">{{ 'manager.inbox.overdueOnly' | transloco }}
          · <button type="button" class="linkbtn" (click)="setOverdue(false)" data-test="inbox-show-all">{{ 'manager.inbox.showAll' | transloco }}</button></p>
      }
      @if (overdueOnly() && d.truncated && overdueShown() < num(d.overdueTotal)) {
        <p class="notice" data-test="inbox-overdue-truncated">{{ 'manager.inbox.overdueTruncated' | transloco: { shown: overdueShown(), total: num(d.overdueTotal) } }}</p>
      } @else if (d.truncated) {
        <p class="notice" data-test="inbox-truncated">{{ 'manager.inbox.truncated' | transloco: { shown: d.items.length, total: num(d.total) } }}</p>
      }
      @if (groups().length === 0) {
        <ui-empty-state icon="bell" [title]="(overdueOnly() ? 'manager.inbox.overdueEmpty' : 'manager.inbox.empty') | transloco" [description]="'manager.inbox.emptyText' | transloco" data-test="inbox-empty" />
      } @else {
        <div class="stack">
          @for (g of groups(); track g.key) {
            <section class="card" [attr.data-test]="'group-' + g.key">
              <h2>{{ 'manager.inbox.groups.' + g.key | transloco }} <span class="chip" [class.bad]="g.key === 'overdue'">{{ g.items.length }}</span></h2>
              <app-inbox-items [items]="g.items" (review)="review.set($event)" />
            </section>
          }
        </div>
      }
    }
    @if (review(); as r) {
      <ui-drawer [title]="r.title" [subtitle]="r.subject" [closeLabel]="'peek.close' | transloco" (closed)="closeReview()">
        <app-hr-request-action [requestId]="r.id" (changed)="load()" />
      </ui-drawer>
    }
  `,
  styles: MANAGER_STYLES + `.linkbtn { border: 0; background: none; color: var(--ui-acc); cursor: pointer; font: 13px var(--ui-sans); padding: 0; text-decoration: underline; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerInboxPage implements OnInit {
  private readonly api = inject(ManagerCabinetService);
  private readonly counter = inject(ManagerInbox);
  protected readonly perms = PERMISSIONS;
  protected readonly num = num;

  protected readonly data = signal<InboxDto | null>(null);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly module = signal('');
  protected readonly review = signal<InboxReview | null>(null);
  /** Перелік модулів для фільтра береться з відповіді без фільтра (з фільтром лишився б один модуль). */
  protected readonly modules = signal<InboxDto['modules']>([]);
  /** «Прострочено · M» з головної: той самий перелік, лише група прострочених (`?overdue=1`). */
  protected readonly overdueOnly = signal(false);
  /** У режимі «Прострочено» — рівно пункти з `overdue` (як рахує плитка головної), без «строк минув» за датою. */
  private readonly overdueItems = computed(() => (this.data()?.items ?? []).filter((it) => it.overdue));
  protected readonly overdueShown = computed(() => this.overdueItems().length);
  protected readonly groups = computed(() => (this.overdueOnly()
    ? groupInbox(this.overdueItems(), kyivToday())
    : groupInbox(this.data()?.items ?? [], kyivToday())));

  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly destroyRef = inject(DestroyRef);

  /** «Показати всі у Вхідних» з головної передає підтриманий фільтр модуля (`?module=`). */
  ngOnInit(): void {
    const m = this.route.snapshot.queryParamMap.get('module');
    if (m) this.module.set(m);
    this.route.queryParamMap.pipe(takeUntilDestroyed(this.destroyRef)).subscribe((q) => this.overdueOnly.set(q.get('overdue') === '1'));
    this.load();
  }

  /** Закриття панелі: фокус на кнопці пункту, а якщо його вже немає в переліку (запит вирішено) — на таблиці. */
  protected closeReview(): void {
    const key = this.review()?.key;
    this.review.set(null);
    setTimeout(() => (document.querySelector<HTMLElement>(`[data-test="inbox-review"][data-key="${key}"]`) ?? document.querySelector<HTMLElement>('[data-test="inbox-table"]'))?.focus());
  }

  protected setOverdue(v: boolean): void {
    void this.router.navigate([], { relativeTo: this.route, queryParams: { overdue: v ? '1' : null }, queryParamsHandling: 'merge', replaceUrl: true });
  }

  protected setModule(m: string): void {
    this.module.set(m);
    this.load();
  }

  protected load(): void {
    const module = this.module() || undefined;
    this.api.getManagerInbox({ module }, quiet()).subscribe({
      next: (r) => {
        this.data.set(r);
        if (!module) { this.modules.set(r.modules); this.counter.total.set(num(r.total)); this.counter.overdue.set(num(r.overdueTotal)); }
      },
      error: (e) => {
        const notFound = e instanceof HttpErrorResponse && e.status === 404;
        this.off.set(notFound);
        this.failed.set(!notFound);
      },
    });
  }
}
