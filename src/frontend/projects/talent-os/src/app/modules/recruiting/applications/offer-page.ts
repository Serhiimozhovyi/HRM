import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { UiButton, UiEmptyState, UiPageHeader } from 'ui';
import { AuthService } from '../../../core/auth/auth.service';
import { PERMISSIONS } from '../../../core/permissions';
import { OfferBlock } from './offer-block';

/**
 * Офер для погоджувача: сюди веде пункт «Погодити офер» із «Вхідних» і сповіщення. C&B не має права на картку кандидата,
 * тому сторінка показує лише умови оферу й кроки, без даних кандидата; хто має право, переходить до карти найму.
 */
@Component({
  selector: 'app-offer-page',
  imports: [RouterLink, TranslocoPipe, UiButton, UiEmptyState, UiPageHeader, OfferBlock],
  template: `
    <ui-page-header [title]="'hiring.offer.page.title' | transloco">
      @if (canOpenCard) {
        <a uiButton [routerLink]="['/recruiting/applications', applicationId()]" data-test="offer-to-card">{{ 'hiring.offer.page.card' | transloco }}</a>
      }
    </ui-page-header>
    @if (missing()) {
      <ui-empty-state [title]="'hiring.offer.page.missing' | transloco" [description]="'hiring.offer.page.missingHint' | transloco" data-test="offer-missing" />
    }
    <app-offer-block [applicationId]="applicationId()" (unavailable)="missing.set(true)" />
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class OfferPage {
  readonly applicationId = input.required<string>();
  protected readonly missing = signal(false);
  protected readonly canOpenCard = inject(AuthService).hasPermission(PERMISSIONS.candidateRead);
}
