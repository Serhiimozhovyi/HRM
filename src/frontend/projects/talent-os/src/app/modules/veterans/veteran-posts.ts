import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { VeteranPostRowDto, VeteransService } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiEmptyState, UiPageHeader, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { listState } from '../../core/list-state';
import { num, quiet } from '../hr-control/control-common';
import { VeteranPostForm } from './veteran-post-form';
import { VeteranPostPanel } from './veteran-post-panel';
import { AUDIENCES, POST_STATUSES, POST_TONE, loadFailure } from './veterans-desk';

/** Матеріали для ветеранів і тих, хто служить: чернетки, погоджені, опубліковані й відхилені. Публікує лише погодження людиною в панелі. */
@Component({
  selector: 'app-veteran-posts',
  imports: [RouterLink, TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiStatusBadge, UiEmptyState, VeteranPostForm, VeteranPostPanel],
  template: `
    <ui-page-header [title]="'veteransDesk.posts.title' | transloco" [subtitle]="'veteransDesk.posts.subtitle' | transloco">
      <a uiButton variant="ghost" routerLink="/veterans">{{ 'veteransDesk.toQueues' | transloco }}</a>
      <a uiButton variant="ghost" routerLink="/veterans/monitoring">{{ 'veteransDesk.toMonitoring' | transloco }}</a>
      <button uiButton variant="primary" type="button" (click)="creating.set(true)" data-test="post-new">{{ 'veteransDesk.posts.create' | transloco }}</button>
    </ui-page-header>
    @if (failure(); as f) {
      <ui-empty-state [icon]="f === 'error' ? 'alert' : 'info'" [title]="'veteransDesk.failure.' + f | transloco" [attr.data-test]="'posts-' + f">
        @if (f === 'error') { <button uiButton type="button" (click)="load(true)">{{ 'veteransDesk.retry' | transloco }}</button> }
      </ui-empty-state>
    } @else {
      <div class="ui-filters">
        <div class="ui-seg" role="group" [attr.aria-label]="'veteransDesk.posts.status' | transloco">
          @for (s of statuses; track s) {
            <button type="button" [attr.aria-pressed]="status() === s" (click)="filter({ status: s })" [attr.data-test]="'status-' + s">{{ 'veteransDesk.postStatusTabs.' + s | transloco }}</button>
          }
        </div>
        <select (change)="filter({ audience: $any($event.target).value })" [attr.aria-label]="'veterans.work.audience' | transloco" data-test="posts-audience">
          <option value="">{{ 'veteransDesk.posts.anyAudience' | transloco }}</option>
          @for (a of audiences; track a) { <option [value]="a" [selected]="a === audience()">{{ 'veterans.work.audiences.' + a | transloco }}</option> }
        </select>
        <span class="ui-mute" aria-live="polite">{{ 'veteransDesk.total' | transloco: { n: total() } }}</span>
      </div>
      <ui-data-table [caption]="'veteransDesk.posts.title' | transloco" [columns]="columns" [rows]="rows()" [loading]="loading()" [hasMore]="!!cursor()" [clickable]="true" rowKey="id" [activeKey]="ls.v('post') || null"
                     [emptyTitle]="'veteransDesk.posts.empty' | transloco" [emptyDescription]="'veteransDesk.posts.emptyText' | transloco"
                     (loadMore)="load(false)" (rowActivate)="open($any($event).id)">
        <ng-template uiCell="audience" let-r>{{ 'veterans.work.audiences.' + $any(r).audience | transloco }}</ng-template>
        <ng-template uiCell="category" let-r>{{ 'veteransDesk.postCategories.' + $any(r).category | transloco }}</ng-template>
        <ng-template uiCell="value" let-r>{{ $any(r).value ? ('veteransDesk.values.' + $any(r).value | transloco) : '—' }}</ng-template>
        <ng-template uiCell="origin" let-r>{{ 'veterans.work.origins.' + $any(r).origin | transloco }}</ng-template>
        <ng-template uiCell="status" let-r><ui-status-badge [tone]="tone($any(r).status)">{{ 'veteransDesk.postStatuses.' + $any(r).status | transloco }}</ui-status-badge></ng-template>
        <ng-template uiCell="createdAt" let-r>{{ $any(r).createdAt | kyivDate }}</ng-template>
      </ui-data-table>
    }
    @if (ls.v('post'); as id) { <app-veteran-post-panel [postId]="id" (closed)="open('')" (changed)="load(true)" /> }
    @if (creating()) { <app-veteran-post-form (closed)="creating.set(false)" (saved)="created($event.id)" /> }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteranPosts implements OnInit {
  private readonly api = inject(VeteransService);
  private readonly i18n = inject(TranslocoService);
  protected readonly ls = listState('veteran-posts', { status: 'draft' });
  protected readonly statuses = [...POST_STATUSES, 'all'];
  protected readonly audiences = AUDIENCES;
  protected readonly columns: UiColumn[] = ['title', 'audience', 'category', 'value', 'origin', 'status', 'createdAt'].map((key) => ({ key, header: this.i18n.translate(`veteransDesk.posts.columns.${key}`) }));
  protected readonly status = computed(() => (this.statuses.includes(this.ls.v('status')) ? this.ls.v('status') : 'draft'));
  protected readonly audience = computed(() => ((AUDIENCES as readonly string[]).includes(this.ls.v('audience')) ? this.ls.v('audience') : ''));
  protected readonly rows = signal<VeteranPostRowDto[]>([]);
  protected readonly total = signal(0);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loading = signal(true);
  protected readonly failure = signal<'off' | 'missing' | 'error' | null>(null);
  protected readonly creating = signal(false);
  private seq = 0;

  ngOnInit(): void { this.load(true); }

  protected tone(s: string) { return POST_TONE[s] ?? 'neutral'; }
  protected filter(patch: Record<string, string>): void { void this.ls.set(patch); this.load(true); }
  protected open(id: string): void { void this.ls.set({ post: id }); }
  protected created(id: string): void { this.creating.set(false); void this.ls.set({ status: 'draft', post: id }); this.load(true); }

  protected load(reset: boolean): void {
    const at = ++this.seq;
    const cursor = reset ? null : this.cursor();
    this.loading.set(true);
    this.failure.set(null);
    this.api.listVeteranPosts({
      ...(this.status() === 'all' ? {} : { status: this.status() }), ...(this.audience() ? { audience: this.audience() } : {}), ...(cursor ? { cursor } : {}),
    }, quiet()).subscribe({
      next: (p) => {
        if (at !== this.seq) return;
        this.rows.update((l) => (reset ? p.items : [...l, ...p.items]));
        this.cursor.set(p.nextCursor);
        this.total.set(num(p.total));
        this.loading.set(false);
        if (this.ls.pageLoaded(reset, !!p.nextCursor)) this.load(false);
      },
      error: (e: unknown) => { if (at === this.seq) { this.loading.set(false); this.failure.set(loadFailure(e)); } },
    });
  }
}
