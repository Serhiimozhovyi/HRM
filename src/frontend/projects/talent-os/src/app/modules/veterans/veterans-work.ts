import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiButton, UiPageHeader } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { HomeQueue } from '../home/home-queue';
import { FULL_LIMIT } from '../home/home-queue';
import { HomeSources } from '../home/home-sources';

/** Будь-яке з прав робочих черг ветеранського напряму. */
export const VETERANS_WORK_PERMISSIONS = [
  PERMISSIONS.veteransCaseWrite, PERMISSIONS.veteransCaseAssign, PERMISSIONS.veteransSuggestionHandle, PERMISSIONS.veteransPostReview,
];

/**
 * «Супровід ветеранів» (F-109): окремі черги супроводу (пропозиції, наступні дії, передача справ) і матеріалів (чернетки дописів).
 * Погодження допису й прийняття пропозиції — різні дії; черги показуються лише за правом, дані перевіряє бекенд.
 */
@Component({
  selector: 'app-veterans-work',
  imports: [TranslocoPipe, RouterLink, UiButton, UiPageHeader, HomeQueue],
  template: `
    @if (focused(); as f) {
      <ui-page-header [title]="('home.queue.' + f.role + '.title') | transloco" [subtitle]="'veterans.work.subtitle' | transloco" data-test="vet-focused-header">
        <a routerLink="/veterans" data-test="vet-all-queues">{{ 'veterans.work.allQueues' | transloco }}</a>
      </ui-page-header>
      @if (has(f.perm)) { <app-home-queue [config]="f.config" [persistTile]="true" /> }
    } @else {
      <ui-page-header [title]="'veterans.work.title' | transloco" [subtitle]="'veterans.work.subtitle' | transloco">
        @if (has(perms.veteransCaseRead)) { <a uiButton routerLink="/veterans/cases" data-test="vet-to-cases">{{ 'veteransDesk.toCases' | transloco }}</a> }
        @if (has(perms.veteransPostReview)) { <a uiButton routerLink="/veterans/posts" data-test="vet-to-posts">{{ 'veteransDesk.toPosts' | transloco }}</a> }
        @if (has(perms.veteransMonitoringManage) || has(perms.veteransPostReview)) { <a uiButton routerLink="/veterans/monitoring" data-test="vet-to-monitoring">{{ 'veteransDesk.toMonitoring' | transloco }}</a> }
      </ui-page-header>
      @if (has(perms.veteransSuggestionHandle)) { <app-home-queue [config]="suggestions" /> }
      @if (has(perms.veteransCaseWrite)) { <app-home-queue [config]="actions" /> }
      @if (has(perms.veteransCaseAssign)) { <app-home-queue [config]="handover" /> }
      @if (has(perms.veteransPostReview)) { <app-home-queue [config]="posts" /> }
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteransWork {
  private readonly auth = inject(AuthService);
  private readonly sources = inject(HomeSources);
  protected readonly perms = PERMISSIONS;
  protected readonly suggestions = this.sources.veteranSuggestions();
  protected readonly actions = this.sources.veteranActions();
  protected readonly handover = this.sources.veteranHandover();
  protected readonly posts = this.sources.veteranPosts();
  private readonly query = toSignal(inject(ActivatedRoute).queryParamMap);
  /** Повний список однієї черги (`?queue=suggestions|actions|handover|posts`): та сама черга з більшим лімітом, без посилання на себе. */
  private readonly full = {
    suggestions: { role: 'veteranSuggestions', perm: PERMISSIONS.veteransSuggestionHandle, config: { ...this.suggestions, all: undefined, limit: FULL_LIMIT } },
    actions: { role: 'veteranActions', perm: PERMISSIONS.veteransCaseWrite, config: { ...this.actions, all: undefined, limit: FULL_LIMIT } },
    handover: { role: 'veteranHandover', perm: PERMISSIONS.veteransCaseAssign, config: { ...this.handover, all: undefined, limit: FULL_LIMIT } },
    posts: { role: 'veteranPosts', perm: PERMISSIONS.veteransPostReview, config: { ...this.posts, all: undefined, limit: FULL_LIMIT } },
  } as const;
  protected readonly focused = computed(() => {
    const q = this.query()?.get('queue');
    return q && Object.hasOwn(this.full, q) ? this.full[q as keyof typeof this.full] : null;
  });
  protected has(p: string): boolean { return this.auth.hasPermission(p); }
}
