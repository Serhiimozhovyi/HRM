import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningPersonDto } from 'api';
import { UiButton, UiEmptyState, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { DEV_STYLES, STATUS_TONE, hoursLabel, quiet } from './development-common';
import { CompletionsTable } from './learning-parts';

/**
 * «Навчання працівника» (`/development/people/:id`): призначення й проходження з датами, годинами, оцінкою й джерелом. Чужий підрозділ — 404 від сервера,
 * екран показує «не знайдено». Керівник може скасувати лише власні рекомендації (джерело «команда»).
 */
@Component({
  selector: 'app-person-learning',
  imports: [RouterLink, TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiEmptyState, UiStatusBadge, CompletionsTable],
  template: `
    <ui-page-header [title]="data()?.fullName ?? ('development.person.title' | transloco)" [subtitle]="subtitle()">
      <a uiButton variant="ghost" [routerLink]="back()" data-test="back">{{ 'development.person.back' | transloco }}</a>
    </ui-page-header>
    @if (notFound()) {
      <ui-empty-state icon="info" [title]="'development.person.notFound' | transloco" data-test="person-not-found" />
    } @else if (data(); as d) {
      <section class="group" data-test="person-assignments">
        <h2>{{ 'development.person.assignments' | transloco }} <span class="chip">{{ d.assignments.length }}</span></h2>
        @if (d.assignments.length === 0) { <p class="mute">{{ 'development.person.noAssignments' | transloco }}</p> } @else {
          <table class="t">
            <caption class="ui-sr-only">{{ 'development.person.assignments' | transloco }}</caption>
            <thead><tr>
              <th scope="col">{{ 'development.columns.course' | transloco }}</th><th scope="col">{{ 'development.columns.kind' | transloco }}</th>
              <th scope="col">{{ 'development.columns.assigned' | transloco }}</th><th scope="col">{{ 'development.columns.due' | transloco }}</th>
              <th scope="col">{{ 'development.columns.status' | transloco }}</th><th scope="col">{{ 'development.columns.source' | transloco }}</th>
              <th scope="col" class="num">{{ 'development.columns.hours' | transloco }}</th><th scope="col"></th>
            </tr></thead>
            <tbody>
              @for (a of d.assignments; track a.id) {
                <tr data-test="person-assignment" [attr.data-status]="a.displayStatus">
                  <td>{{ a.courseTitle }}<div class="mute small">{{ (a.fromLms ? 'development.source.lms' : 'development.source.hrm') | transloco }} · {{ 'development.format.' + a.format | transloco }}</div></td>
                  <td>{{ 'development.kind.' + a.kind | transloco }}</td>
                  <td class="ui-mono">{{ a.assignedOn | kyivDate }}</td>
                  <td class="ui-mono">{{ a.dueOn ? (a.dueOn | kyivDate) : '—' }}</td>
                  <td><ui-status-badge [tone]="tone(a.displayStatus)">{{ 'development.status.' + a.displayStatus | transloco }}</ui-status-badge></td>
                  <td>{{ 'development.assignmentSource.' + a.assignmentSource | transloco }}</td>
                  <td class="num">{{ hours(a.hours) }}</td>
                  <td>
                    @if (canCancel(a)) { <button uiButton size="sm" variant="ghost" type="button" (click)="cancel(a.id)" data-test="cancel-recommendation">{{ 'development.person.cancel' | transloco }}</button> }
                  </td>
                </tr>
              }
            </tbody>
          </table>
        }
      </section>
      <section class="group" data-test="person-completions">
        <h2>{{ 'development.completions.title' | transloco }} <span class="chip">{{ d.completions.length }}</span></h2>
        <app-completions-table [items]="d.completions" [withScore]="true" />
      </section>
    }
  `,
  styles: DEV_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PersonLearning implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  /** `:id` маршруту (через `withComponentInputBinding`) або вхід у тестах. */
  readonly id = input.required<string>();
  protected readonly data = signal<LearningPersonDto | null>(null);
  protected readonly notFound = signal(false);
  protected readonly hours = hoursLabel;
  protected readonly tone = (s: string) => STATUS_TONE[s] ?? 'neutral';
  protected readonly back = computed(() => (this.auth.hasPermission(PERMISSIONS.learningAssignmentManage) ? '/development/assignments' : '/development/team'));

  ngOnInit(): void { this.load(); }

  protected subtitle(): string {
    const d = this.data();
    return d ? [d.positionName, d.departmentName].filter(Boolean).join(' · ') : '';
  }

  private load(): void {
    this.api.getLearningPerson({ personId: this.id() }, quiet()).subscribe({
      next: (p) => { this.data.set(p); this.notFound.set(false); },
      error: (e) => { if (e instanceof HttpErrorResponse && e.status === 404) this.notFound.set(true); },
    });
  }

  protected canCancel(a: { assignmentSource: string; status: string }): boolean {
    return this.auth.hasPermission(PERMISSIONS.learningAssignTeam) && a.assignmentSource === 'team' && (a.status === 'assigned' || a.status === 'in_progress');
  }

  protected cancel(assignmentId: string): void {
    this.api.cancelLearningRecommendation({ assignmentId }).subscribe(() => { this.toast.success(this.i18n.translate('development.person.cancelled')); this.load(); });
  }
}
