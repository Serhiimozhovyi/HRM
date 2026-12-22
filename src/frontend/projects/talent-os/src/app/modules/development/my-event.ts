import { ChangeDetectionStrategy, Component, effect, inject, input, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { DevelopmentService, LearningMyEventDto, LearningMyEventPersonDto } from 'api';
import { UiEmptyState, UiPageHeader, UiStatusBadge } from 'ui';
import { kyivDate, kyivDay, kyivTime } from './kyiv-time';

/**
 * Захід, за який відповідає користувач (`/development/my-events/:id`): дата, місце, учасники. Людей без облікового запису HRM не сповіщає —
 * їх попереджає відповідальний (Q-296), тож вони показані першими; хто підключив Telegram, отримає нагадування за день і за годину (ADR-0042). Перегляд списку сервер пише в журнал доступу.
 */
@Component({
  selector: 'app-my-training-event',
  imports: [TranslocoPipe, RouterLink, UiPageHeader, UiEmptyState, UiStatusBadge],
  template: `
    @if (missing()) {
      <ui-empty-state icon="graduation" [title]="'development.myEvent.missingTitle' | transloco" [description]="'development.myEvent.missingText' | transloco" data-test="my-missing" />
    }
    @if (data(); as d) {
      <ui-page-header [title]="d.event.title || d.event.courseTitle" [subtitle]="'development.myEvent.subtitle' | transloco">
        @if (d.event.canRecordFact && day(d.event.startsAt) <= today) { <a [routerLink]="['/development/events', d.event.id, 'fact']" data-test="my-fact">{{ ('development.fact.' + (d.event.status === 'done' ? 'view' : 'title')) | transloco }}</a> }
      </ui-page-header>
      <dl class="facts">
        <dt>{{ 'development.events.f.course' | transloco }}</dt><dd>{{ d.event.courseTitle }}</dd>
        <dt>{{ 'development.myEvent.when' | transloco }}</dt><dd data-test="my-when">{{ date(d.event.startsAt) }}, {{ time(d.event.startsAt) }}–{{ time(d.event.endsAt) }}</dd>
        <dt>{{ 'development.events.f.location' | transloco }}</dt><dd>{{ d.event.location ?? '—' }}</dd>
        @if (d.event.onlineLinkText) { <dt>{{ 'development.events.f.link' | transloco }}</dt><dd>{{ d.event.onlineLinkText }}</dd> }
        <dt>{{ 'development.events.status' | transloco }}</dt><dd><ui-status-badge>{{ ('development.events.st.' + d.event.status) | transloco }}</ui-status-badge></dd>
      </dl>
      @if (+d.withoutAccount > 0 && (d.event.status === 'planned' || d.event.status === 'cancelled')) {
        <section class="warn" data-test="my-warn">
          <h3>{{ 'development.myEvent.warnTitle' | transloco: { n: d.withoutAccount } }}</h3>
          <p>{{ (d.event.status === 'cancelled' ? 'development.myEvent.warnCancelled' : 'development.myEvent.warnText') | transloco }}</p>
        </section>
      }
      <h3>{{ 'development.events.people.title' | transloco }} ({{ d.participants.length }})</h3>
      @if (d.participants.length === 0) { <p class="muted" data-test="my-empty">{{ 'development.myEvent.noPeople' | transloco }}</p> }
      @else {
        <table class="grid" data-test="my-people">
          <thead><tr>
            <th scope="col">{{ 'development.need.drill.person' | transloco }}</th><th scope="col">{{ 'development.need.drill.department' | transloco }}</th>
            <th scope="col">{{ 'development.need.drill.position' | transloco }}</th><th scope="col">{{ 'development.myEvent.notified' | transloco }}</th>
          </tr></thead>
          <tbody>
            @for (p of people(); track p.personId) {
              <tr data-test="my-person">
                <td>{{ p.fullName }}</td><td>{{ p.departmentName ?? '—' }}</td><td>{{ p.positionName ?? '—' }}</td>
                <td>{{ ('development.myEvent.' + (!p.working ? 'dismissed' : p.hasAccount ? 'byHrm' : p.hasTelegram ? (d.event.status === 'cancelled' ? 'byYou' : 'byTelegram') : 'byYou')) | transloco }}</td>
              </tr>
            }
          </tbody>
        </table>
      }
    }
  `,
  styles: `
    .facts { display: grid; grid-template-columns: 180px 1fr; gap: 4px 12px; }
    .facts dt { color: var(--ui-mute); }
    .facts dd { margin: 0; }
    .warn { border: 1px solid var(--ui-line); border-left: 4px solid var(--ui-warn); border-radius: 8px; padding: 12px; margin: 12px 0; }
    .warn h3, .warn p { margin: 0 0 4px; }
    .grid { width: 100%; border-collapse: collapse; }
    .grid td, .grid th { text-align: left; padding: 6px; border-bottom: 1px solid var(--ui-line); }
    .muted { color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MyTrainingEvent {
  private readonly api = inject(DevelopmentService);
  readonly id = input.required<string>();
  protected readonly data = signal<LearningMyEventDto | null>(null);
  protected readonly missing = signal(false);
  protected readonly date = kyivDate;
  protected readonly time = kyivTime;
  protected readonly day = kyivDay;
  protected readonly today = kyivDay(new Date().toISOString());

  constructor() {
    // Перехід між заходами (наприклад, зі сповіщення) не створює сторінку заново: дані читаються за адресою.
    effect((cleanup) => {
      const id = this.id();
      this.data.set(null);
      this.missing.set(false);
      const sub = this.api.getMyTrainingEvent({ id }).subscribe({
        next: (d) => this.data.set(d),
        error: (e: unknown) => this.missing.set(e instanceof HttpErrorResponse && e.status === 404),
      });
      cleanup(() => sub.unsubscribe());
    });
  }

  /** Спершу ті, кого треба попередити особисто; далі — за ПІБ, як віддав сервер. */
  protected people() {
    const list = this.data()?.participants ?? [];
    const mine = (p: LearningMyEventPersonDto) => p.working && !p.hasAccount && (!p.hasTelegram || this.data()?.event.status === 'cancelled');
    return [...list.filter(mine), ...list.filter((p) => !mine(p))];
  }
}
