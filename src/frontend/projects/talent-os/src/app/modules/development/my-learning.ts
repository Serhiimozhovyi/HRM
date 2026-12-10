import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningAssignmentDto, LearningMineDto } from 'api';
import { UiEmptyState, UiPageHeader, UiToastService } from 'ui';
import { HttpErrorResponse } from '@angular/common/http';
import { DEV_STYLES, num, quiet } from './development-common';
import { DevelopmentFeatures } from './development-features';
import { AssignmentCard, CompletionsTable } from './learning-parts';

/**
 * «Моє навчання» (`/me/learning`, дозвіл `development.learning.self`): групи «Призначено (обов'язкове)», «Рекомендовано» («Почати») і «Пройдено».
 * Без зв'язку облікового запису з працівником (Q-33) — пояснення замість даних. Блоку «Наступний захід» немає (заходи — окремий зріз).
 */
@Component({
  selector: 'app-my-learning',
  imports: [TranslocoPipe, UiPageHeader, UiEmptyState, AssignmentCard, CompletionsTable],
  template: `
    <ui-page-header [title]="'development.mine.title' | transloco" [subtitle]="subtitle()" />
    @if (off()) {
      <ui-empty-state icon="info" [title]="'development.off.title' | transloco" [description]="'development.off.text' | transloco" data-test="learning-off" />
    } @else if (failed()) {
      <ui-empty-state icon="alert" [title]="'development.failed' | transloco" data-test="learning-failed" />
    } @else if (data(); as d) {
      @if (!d.linked) {
        <ui-empty-state icon="info" [title]="'development.mine.notLinkedTitle' | transloco" [description]="'development.mine.notLinkedText' | transloco" data-test="not-linked" />
      } @else {
        @if (num(d.overdueCount) > 0) { <p class="notice warn" role="status" data-test="overdue-notice">{{ 'development.mine.overdue' | transloco: { n: num(d.overdueCount) } }}</p> }
        <section class="group" data-test="group-mandatory">
          <h2>{{ 'development.mine.mandatory' | transloco }} <span class="chip">{{ d.mandatory.length }}</span></h2>
          <div class="cards">
            @for (a of d.mandatory; track a.id) { <app-assignment-card [assignment]="a" /> }
            @empty { <p class="mute" data-test="mandatory-empty">{{ 'development.mine.mandatoryEmpty' | transloco }}</p> }
          </div>
        </section>
        <section class="group" data-test="group-recommended">
          <h2>{{ 'development.mine.recommended' | transloco }} <span class="chip">{{ d.recommended.length }}</span></h2>
          <div class="cards">
            @for (a of d.recommended; track a.id) { <app-assignment-card [assignment]="a" [busy]="busy()" (start)="start($event)" /> }
            @empty { <p class="mute" data-test="recommended-empty">{{ 'development.mine.recommendedEmpty' | transloco }}</p> }
          </div>
        </section>
        <section class="group" data-test="group-completed">
          <h2>{{ 'development.mine.completed' | transloco }} <span class="chip">{{ d.completed.length }}</span></h2>
          <app-completions-table [items]="d.completed" />
        </section>
      }
    }
  `,
  styles: `${DEV_STYLES} .notice { margin-bottom: 16px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyLearning implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly features = inject(DevelopmentFeatures);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly num = num;
  protected readonly data = signal<LearningMineDto | null>(null);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly busy = signal(false);

  ngOnInit(): void { this.load(); }

  protected subtitle(): string {
    const d = this.data();
    return d?.linked ? [d.name, d.position].filter(Boolean).join(' · ') : this.i18n.translate('development.mine.subtitle');
  }

  private load(): void {
    this.api.getMyLearning({}, quiet()).subscribe({
      next: (d) => { this.data.set(d); this.off.set(false); this.failed.set(false); },
      error: (e) => {
        const notFound = e instanceof HttpErrorResponse && e.status === 404;
        this.off.set(notFound);
        this.failed.set(!notFound);
        if (notFound) this.features.markOff();
      },
    });
  }

  protected start(a: LearningAssignmentDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.startMyLearning({ id: a.id }).subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate('development.mine.started')); this.load(); },
      error: () => this.busy.set(false),
    });
  }
}
