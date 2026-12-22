import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { VeteranCaseRowDto, VeteransService } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiPageHeader, UiStatusBadge } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { listState } from '../../core/list-state';
import { PERMISSIONS } from '../../core/permissions';
import { num, quiet } from '../hr-control/control-common';
import { VETERAN_CATEGORIES, veteranCode } from './veteran-actions';
import { VeteranCaseCreate } from './veteran-case-create';
import { CASE_VIEWS, OPEN_STAGES, loadFailure } from './veterans-desk';

/** Реєстр справ супроводу за кодами: імен у списку немає, пошук лише за номером справи. */
@Component({
  selector: 'app-veteran-cases',
  imports: [RouterLink, TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiStatusBadge, UiEmptyState, VeteranCaseCreate],
  template: `
    <ui-page-header [title]="'veteransDesk.cases.title' | transloco" [subtitle]="'veteransDesk.cases.subtitle' | transloco">
      <a uiButton variant="ghost" routerLink="/veterans">{{ 'veteransDesk.toQueues' | transloco }}</a>
      @if (canCreate) { <button uiButton variant="primary" type="button" (click)="creating.set(true)" data-test="case-new">{{ 'veteransDesk.cases.create' | transloco }}</button> }
    </ui-page-header>
    @if (failure(); as f) {
      <ui-empty-state [icon]="f === 'error' ? 'alert' : 'info'" [title]="'veteransDesk.failure.' + f | transloco" [attr.data-test]="'cases-' + f">
        @if (f === 'error') { <button uiButton type="button" (click)="load(true)">{{ 'veteransDesk.retry' | transloco }}</button> }
      </ui-empty-state>
    } @else {
      <div class="ui-filters">
        <div class="ui-seg" role="group" [attr.aria-label]="'veteransDesk.cases.view' | transloco">
          @for (v of views; track v) {
            <button type="button" [attr.aria-pressed]="ls.v('view') === v" (click)="filter({ view: v, stage: '' })" [attr.data-test]="'view-' + v">{{ 'veteransDesk.cases.views.' + v | transloco }}</button>
          }
        </div>
        <input type="search" [value]="ls.text('q')" (change)="search($any($event.target).value)" [attr.aria-label]="'veteransDesk.cases.search' | transloco"
               [placeholder]="'veteransDesk.cases.search' | transloco" data-test="case-search" />
        @if (ls.v('view') !== 'closed') {
          <select (change)="filter({ stage: $any($event.target).value })" [attr.aria-label]="'veterans.work.stage' | transloco" data-test="case-stage">
            <option value="">{{ 'veteransDesk.cases.anyStage' | transloco }}</option>
            @for (s of stages; track s) { <option [value]="s" [selected]="s === ls.v('stage')">{{ 'veterans.work.stages.' + s | transloco }}</option> }
          </select>
        }
        <select (change)="filter({ category: $any($event.target).value })" [attr.aria-label]="'veterans.work.category' | transloco" data-test="case-category">
          <option value="">{{ 'veteransDesk.cases.anyCategory' | transloco }}</option>
          @for (c of categories; track c) { <option [value]="c" [selected]="c === ls.v('category')">{{ 'veterans.work.categories.' + c | transloco }}</option> }
        </select>
        <span class="ui-mute" aria-live="polite">{{ 'veteransDesk.total' | transloco: { n: total() } }}</span>
      </div>
      <ui-data-table [caption]="'veteransDesk.cases.title' | transloco" [columns]="columns" [rows]="rows()" [loading]="loading()" [hasMore]="!!cursor()" [clickable]="true" rowKey="id"
                     [emptyTitle]="'veteransDesk.cases.empty' | transloco" [emptyDescription]="'veteransDesk.cases.emptyText' | transloco"
                     (loadMore)="load(false)" (rowActivate)="open($event)">
        <ng-template uiCell="code" let-r>{{ code($any(r).code) }}</ng-template>
        <ng-template uiCell="category" let-r>{{ 'veterans.work.categories.' + $any(r).category | transloco }}</ng-template>
        <ng-template uiCell="stage" let-r>{{ 'veterans.work.stages.' + $any(r).stage | transloco }}
          @if ($any(r).employmentEnded) { <ui-status-badge tone="warn">{{ 'veteransDesk.cases.employmentEnded' | transloco }}</ui-status-badge> }</ng-template>
        <ng-template uiCell="coordinator" let-r>{{ $any(r).coordinator.name }}</ng-template>
        <ng-template uiCell="next" let-r>
          @if ($any(r).nextAction; as a) { {{ a.text }} · {{ a.dueOn | kyivDate }} @if (a.isOverdue) { <ui-status-badge tone="bad">{{ 'home.queue.common.overdue' | transloco }}</ui-status-badge> } }
          @else { <span class="ui-mute">{{ 'veteransDesk.none' | transloco }}</span> }
        </ng-template>
        <ng-template uiCell="nextMeetingOn" let-r>{{ $any(r).nextMeetingOn | kyivDate }}</ng-template>
      </ui-data-table>
    }
    @if (creating()) { <app-veteran-case-create (closed)="creating.set(false)" (openCase)="openId($event)" /> }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranCases implements OnInit {
  private readonly api = inject(VeteransService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);
  private readonly auth = inject(AuthService);
  protected readonly ls = listState('veteran-cases', { view: 'mine' });

  protected readonly views = CASE_VIEWS;
  protected readonly stages = OPEN_STAGES;
  protected readonly categories = VETERAN_CATEGORIES;
  protected readonly code = veteranCode;
  /** Пошук особи показує імена, тому потребує й права їх відкривати. */
  protected readonly canCreate = this.auth.hasPermission(PERMISSIONS.veteransCaseWrite) && this.auth.hasPermission(PERMISSIONS.veteransCaseReveal);
  protected readonly columns: UiColumn[] = ['code', 'category', 'stage', 'departmentName', 'coordinator', 'next', 'nextMeetingOn', 'openRequests']
    .map((key) => ({ key, header: this.i18n.translate(`veteransDesk.cases.columns.${key}`), mono: key === 'code' }));
  protected readonly rows = signal<VeteranCaseRowDto[]>([]);
  protected readonly total = signal(0);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loading = signal(true);
  protected readonly failure = signal<'off' | 'missing' | 'error' | null>(null);
  protected readonly creating = signal(false);
  private readonly params = computed(() => {
    const view = (CASE_VIEWS as readonly string[]).includes(this.ls.v('view')) ? this.ls.v('view') : 'mine';
    const stage = view !== 'closed' && (OPEN_STAGES as readonly string[]).includes(this.ls.v('stage')) ? this.ls.v('stage') : '';
    const category = (VETERAN_CATEGORIES as readonly string[]).includes(this.ls.v('category')) ? this.ls.v('category') : '';
    return { view, ...(stage ? { stage } : {}), ...(category ? { category } : {}) };
  });
  private seq = 0;

  ngOnInit(): void { this.load(true); }

  protected filter(patch: Record<string, string>): void { void this.ls.set(patch); this.load(true); }

  protected search(q: string): void { this.ls.setText('q', q.trim()); this.load(true); }

  protected load(reset: boolean): void {
    const at = ++this.seq;
    const q = this.ls.text('q');
    const cursor = reset ? null : this.cursor();
    if (reset) this.rows.set([]);
    this.loading.set(true);
    this.failure.set(null);
    this.api.listVeteranCases({ ...this.params(), ...(q ? { q } : {}), ...(cursor ? { cursor } : {}) }, quiet()).subscribe({
      next: (p) => {
        if (at !== this.seq) return;
        this.rows.update((l) => [...l, ...p.items]);
        this.cursor.set(p.nextCursor);
        this.total.set(num(p.total));
        this.loading.set(false);
        if (this.ls.pageLoaded(reset, !!p.nextCursor)) this.load(false);
      },
      error: (e: unknown) => { if (at === this.seq) { this.loading.set(false); this.failure.set(loadFailure(e)); } },
    });
  }

  protected open(row: object): void {
    const { id } = row as VeteranCaseRowDto;
    this.ls.opened(id);
    this.openId(id);
  }

  protected openId(id: string): void { void this.router.navigate(['/veterans/cases', id, 'card']); }
}
