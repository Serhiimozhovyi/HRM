import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { AssessmentSessionSummaryDto, DevelopmentService } from 'api';
import { UiButton, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { ASSESSMENT_STYLES, SESSION_TONE, progress, statusOf } from './assessments-common';
import { SessionForm } from './session-form';

/** «Оцінка 360»: сесії області для HR (`development.assessment.manage`), фільтр за станом, створення. */
@Component({
  selector: 'app-assessment-sessions',
  imports: [TranslocoPipe, RouterLink, KyivDatePipe, UiPageHeader, UiButton, UiFormField, UiEmptyState, UiStatusBadge, UiDrawer, SessionForm],
  template: `
    <ui-page-header [title]="'development.assessment.title' | transloco" [subtitle]="'development.assessment.subtitle' | transloco">
      <a uiButton routerLink="/development/assessments/models" data-test="as-models">{{ 'development.assessment.models.title' | transloco }}</a>
      <button uiButton variant="primary" type="button" (click)="creating.set(true)" data-test="as-create">{{ 'development.assessment.create' | transloco }}</button>
    </ui-page-header>
    @if (off()) {
      <ui-empty-state icon="info" [title]="'development.assessment.off' | transloco" data-test="as-off" />
    } @else if (failed()) {
      <ui-empty-state icon="alert" [title]="'development.assessment.failed' | transloco" data-test="as-failed">
        <button uiButton type="button" (click)="load()">{{ 'development.assessment.retry' | transloco }}</button>
      </ui-empty-state>
    } @else {
      <div class="bar">
        <ui-form-field [label]="'development.assessment.status' | transloco" #fs>
          <select [id]="fs.controlId" (change)="setStatus($any($event.target).value)" data-test="as-status">
            <option value="">{{ 'development.assessment.all' | transloco }}</option>
            @for (s of statuses; track s) { <option [value]="s">{{ 'development.assessment.st.' + s | transloco }}</option> }
          </select>
        </ui-form-field>
      </div>
      @if (loaded() && items().length === 0) {
        <ui-empty-state icon="users" [title]="'development.assessment.empty.title' | transloco" [description]="'development.assessment.empty.text' | transloco" data-test="as-empty" />
      }
      @if (items().length) {
        <table class="t" data-test="as-list">
          <caption class="ui-sr-only">{{ 'development.assessment.title' | transloco }}</caption>
          <thead><tr>
            <th scope="col">{{ 'development.assessment.f.title' | transloco }}</th><th scope="col">{{ 'development.assessment.status' | transloco }}</th>
            <th scope="col">{{ 'development.assessment.f.endsOn' | transloco }}</th><th scope="col">{{ 'development.assessment.people' | transloco }}</th>
            <th scope="col">{{ 'development.assessment.answers' | transloco }}</th><th scope="col">{{ 'development.assessment.owner' | transloco }}</th>
          </tr></thead>
          <tbody>
            @for (s of items(); track s.id) {
              <tr>
                <td><a [routerLink]="['/development/assessments', s.id]" data-test="as-open">{{ s.title }}</a>
                  <small>{{ s.modelTitle }}</small></td>
                <td><ui-status-badge [tone]="tone(s.status)">{{ 'development.assessment.st.' + s.status | transloco }}</ui-status-badge></td>
                <td>{{ s.endsOn | kyivDate }}</td><td>{{ s.subjects }}</td><td>{{ progress(s.progress) }}</td><td>{{ s.ownerName ?? '—' }}</td>
              </tr>
            }
          </tbody>
        </table>
        @if (cursor()) { <div class="actions more"><button uiButton type="button" (click)="more()" data-test="as-more">{{ 'development.assessment.more' | transloco }}</button></div> }
      }
    }
    @if (creating()) {
      <ui-drawer [title]="'development.assessment.create' | transloco" [width]="560" (closed)="creating.set(false)">
        <app-assessment-session-form (saved)="created($event.id)" />
      </ui-drawer>
    }
  `,
  styles: `${ASSESSMENT_STYLES} .more { margin-top: 12px; } a:not([uiButton]) { color: var(--ui-ink); font-weight: 500; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AssessmentSessionsPage {
  private readonly api = inject(DevelopmentService);
  private readonly router = inject(Router);
  protected readonly statuses = ['draft', 'active', 'closed', 'cancelled'];
  protected readonly progress = progress;
  protected readonly items = signal<AssessmentSessionSummaryDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loaded = signal(false);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly creating = signal(false);
  private status = '';

  constructor() { this.load(); }

  protected tone(s: string) { return SESSION_TONE[s as keyof typeof SESSION_TONE] ?? 'neutral'; }

  protected setStatus(s: string): void { this.status = s; this.load(); }

  protected load(): void { this.fetch(null); }
  protected more(): void { this.fetch(this.cursor()); }

  private fetch(cursor: string | null): void {
    const status = this.status;
    this.api.listAssessmentSessions({ status: status || undefined, cursor: cursor ?? undefined }).subscribe({
      next: (p) => {
        if (status !== this.status) return;
        this.items.set(cursor ? [...this.items(), ...p.items] : p.items);
        this.cursor.set(p.nextCursor);
        this.failed.set(false);
        this.loaded.set(true);
      },
      error: (e: unknown) => { if (statusOf(e) === 404) this.off.set(true); else this.failed.set(true); },
    });
  }

  protected created(id: string): void { void this.router.navigate(['/development/assessments', id]); }
}
