import { ChangeDetectionStrategy, Component, effect, inject, signal, untracked } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { DevelopmentService, LearningTeamMandatoryDto } from 'api';
import { UiButton, UiEmptyState } from 'ui';
import { HasPermissionDirective } from '../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { PERMISSIONS } from '../../core/permissions';
import { kyivDate, kyivTime } from '../development/kyiv-time';
import { MANAGER_STYLES, ManagerScope, num, quiet } from './manager-common';

/**
 * «Навчання» (`/manager/training`, `development.team.read`; ТЗ 8, БВ-22): обов'язкове навчання вибраного підрозділу чи всієї області за поточний рік —
 * потреба, пройшли, записані, прострочені строки, найближчі заходи. Лише кількості.
 */
@Component({
  selector: 'app-manager-training',
  imports: [TranslocoPipe, RouterLink, UiButton, UiEmptyState, HasPermissionDirective, KyivDatePipe],
  template: `
    @if (off()) {
      <ui-empty-state icon="info" [title]="'manager.training.title' | transloco" [description]="'development.events.off' | transloco" data-test="training-off" />
    } @else if (failed()) {
      <ui-empty-state icon="alert" [title]="'manager.failed.title' | transloco" data-test="training-failed">
        <button uiButton type="button" (click)="reload()">{{ 'manager.failed.retry' | transloco }}</button>
      </ui-empty-state>
    } @else if (data(); as d) {
      @if (d.calculatedAt) {
        <div class="tiles">
          <div class="tile" data-test="tr-need"><small>{{ 'manager.training.done' | transloco: { year: d.year } }}</small><b>{{ d.percent === null ? '—' : d.percent + ' %' }}</b>
            <em>{{ 'manager.training.doneText' | transloco: { done: d.done, need: d.need, people: d.people } }}</em></div>
          <div class="tile" data-test="tr-enrolled"><small>{{ 'manager.training.enrolled' | transloco }}</small><b>{{ d.enrolled }}</b><em>{{ 'manager.training.enrolledText' | transloco }}</em></div>
          <div class="tile" data-test="tr-expired"><small>{{ 'manager.training.expired' | transloco }}</small><b [class.bad]="num(d.expired) > 0">{{ d.expired }}</b><em>{{ 'manager.training.expiredText' | transloco }}</em></div>
          <div class="tile" data-test="tr-never"><small>{{ 'manager.training.never' | transloco }}</small><b>{{ d.never }}</b><em>{{ 'manager.training.neverText' | transloco }}</em></div>
        </div>
      } @else {
        <p class="notice" data-test="tr-no-calc">{{ 'manager.training.noCalc' | transloco: { year: d.year } }}</p>
      }
      <div class="stack">
        @if (d.calculatedAt) {
          <section class="card">
            <h2>{{ 'manager.training.byCourse' | transloco }}</h2>
            <p class="mute small">{{ 'manager.training.calculated' | transloco }} {{ d.calculatedAt | kyivDate }}</p>
            @if (d.rows.length) {
              <table class="t" data-test="tr-rows">
                <thead><tr><th scope="col">{{ 'development.need.col.course' | transloco }}</th>
                  @for (c of columns; track c) { <th scope="col">{{ 'manager.training.col.' + c | transloco }}</th> }</tr></thead>
                <tbody>
                  @for (r of d.rows; track r.courseId) {
                    <tr><td>{{ r.courseTitle }}</td><td>{{ r.need }}</td><td>{{ r.done }}</td><td>{{ r.enrolled }}</td><td [class.bad]="num(r.expired) > 0">{{ r.expired }}</td><td>{{ r.never }}</td></tr>
                  }
                </tbody>
              </table>
            } @else { <p class="mute" data-test="tr-empty">{{ 'manager.training.empty' | transloco }}</p> }
          </section>
        }
        <section class="card">
          <h2>{{ 'manager.training.events' | transloco }}<span class="chip">{{ d.eventsTotal }}</span><span class="sp"></span>
            <a *hasPermission="perms.learningEventsRead" routerLink="/development/events" data-test="tr-calendar">{{ 'manager.training.calendar' | transloco }}</a></h2>
          @if (d.events.length) {
            <table class="t" data-test="tr-events">
              <thead><tr><th scope="col">{{ 'development.myEvent.when' | transloco }}</th><th scope="col">{{ 'development.need.col.course' | transloco }}</th>
                <th scope="col">{{ 'development.events.f.location' | transloco }}</th><th scope="col">{{ 'manager.training.mine' | transloco }}</th></tr></thead>
              <tbody>
                @for (e of d.events; track e.id) {
                  <tr><td class="mono">{{ date(e.startsAt) }}, {{ time(e.startsAt) }}</td><td>{{ e.courseTitle }}</td><td>{{ e.location ?? '—' }}</td><td>{{ e.participants }}</td></tr>
                }
              </tbody>
            </table>
          } @else { <p class="mute" data-test="tr-no-events">{{ 'manager.training.noEvents' | transloco }}</p> }
        </section>
      </div>
    } @else { <p class="mute" data-test="tr-loading">{{ 'app.loading' | transloco }}</p> }
  `,
  styles: MANAGER_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerTraining {
  private readonly api = inject(DevelopmentService);
  private readonly scope = inject(ManagerScope);
  protected readonly perms = PERMISSIONS;
  protected readonly columns = ['need', 'done', 'enrolled', 'expired', 'never'];
  protected readonly data = signal<LearningTeamMandatoryDto | null>(null);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly date = kyivDate;
  protected readonly time = kyivTime;
  protected readonly num = num;
  /** Відповідь для попереднього підрозділу не перезаписує новішу. */
  private seq = 0;

  constructor() {
    effect(() => {
      const dep = this.scope.departmentId();
      untracked(() => this.load(dep));
    });
  }

  protected reload(): void { this.load(this.scope.departmentId()); }

  private load(departmentId: string | null): void {
    const id = ++this.seq;
    // Цифри попереднього підрозділу під новою назвою вводили б в оману.
    this.data.set(null);
    this.failed.set(false);
    this.api.getTeamMandatoryTraining(departmentId ? { departmentId } : {}, quiet()).subscribe({
      next: (d) => { if (id === this.seq) { this.data.set(d); this.off.set(false); this.failed.set(false); } },
      error: (e: unknown) => {
        if (id !== this.seq) return;
        // 404 з кодом підрозділу — не вимкнений розділ, а підрозділ поза областю.
        const off = e instanceof HttpErrorResponse && e.status === 404 && e.error?.code !== 'department_not_found';
        this.off.set(off);
        this.failed.set(!off);
      },
    });
  }
}
