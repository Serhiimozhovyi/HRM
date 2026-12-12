import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiPageHeader } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { HomeQueue } from '../home/home-queue';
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
  imports: [TranslocoPipe, UiPageHeader, HomeQueue],
  template: `
    <ui-page-header [title]="'veterans.work.title' | transloco" [subtitle]="'veterans.work.subtitle' | transloco" />
    @if (has(perms.veteransSuggestionHandle)) { <app-home-queue [config]="suggestions" /> }
    @if (has(perms.veteransCaseWrite)) { <app-home-queue [config]="actions" /> }
    @if (has(perms.veteransCaseAssign)) { <app-home-queue [config]="handover" /> }
    @if (has(perms.veteransPostReview)) { <app-home-queue [config]="posts" /> }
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
  protected has(p: string): boolean { return this.auth.hasPermission(p); }
}
