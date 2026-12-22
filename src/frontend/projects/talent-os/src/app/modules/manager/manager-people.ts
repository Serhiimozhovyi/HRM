import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, effect, inject, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { ManagerCabinetService, ManagerEarlyLeaveDto, ManagerPeopleDto } from 'api';
import { UiButton, UiEmptyState } from 'ui';
import { MANAGER_STYLES, ManagerScope, int, num, pct, quiet } from './manager-common';

/**
 * «Розвиток» (`/manager/people`, БВ-8): адаптація новачків, готовність наступників і навчання підрозділу. Лише кількості, імена — на екранах джерел за
 * їхніми правами. Блоку без дозволу немає; малу групу приховано.
 */
@Component({
  selector: 'app-manager-people',
  imports: [TranslocoPipe, RouterLink, UiButton, UiEmptyState],
  template: `
    @if (off()) {
      <ui-empty-state icon="info" [title]="'manager.people.off' | transloco" data-test="people-off" />
    } @else if (failed()) {
      <ui-empty-state icon="alert" [title]="'manager.failed.title' | transloco" data-test="people-failed">
        <button uiButton type="button" (click)="reload()">{{ 'manager.failed.retry' | transloco }}</button>
      </ui-empty-state>
    } @else if (data(); as d) {
      <div class="stack">
        @if (d.adaptation; as a) {
          <section class="card" data-test="people-adaptation">
            <h2>{{ 'manager.people.adaptation.title' | transloco }}<span class="sp"></span>
              @if (a.active !== null) { <a routerLink="/manager/newcomers">{{ 'manager.people.adaptation.open' | transloco }}</a> }
            </h2>
            @if (a.active !== null) {
              <p>{{ 'manager.people.adaptation.active' | transloco: { n: int(a.active) } }}
                @if (num(a.active)) { {{ 'manager.people.adaptation.details' | transloco: { overdue: int(a.overdue), mentor: int(a.withoutMentor), decision: int(a.decisionDue) } }} }</p>
            }
            @if (a.early; as early) {
              <ul>
                @for (e of early; track $index) { <li [attr.data-state]="e.state">{{ 'manager.people.adaptation.early.' + e.state | transloco: earlyParams(e, d) }}</li> }
              </ul>
              <p class="mute small">{{ 'manager.people.adaptation.earlyNote' | transloco }}</p>
            } @else { <p class="mute" data-test="early-off">{{ 'manager.people.adaptation.earlyOff' | transloco }}</p> }
          </section>
        }

        @if (d.succession; as s) {
          <section class="card" data-test="people-succession">
            <h2>{{ 'manager.people.succession.title' | transloco }}<span class="sp"></span><a routerLink="/development/reserve">{{ 'manager.people.succession.open' | transloco }}</a></h2>
            @if (s.items.length) {
              <p>{{ 'manager.people.succession.summary' | transloco: { covered: int(s.covered), total: int(s.keyPositions), ready: int(s.readyNow) } }}</p>
              <table class="t">
                <thead><tr>
                  <th>{{ 'manager.people.succession.position' | transloco }}</th>
                  <th class="num">{{ 'manager.people.succession.ready' | transloco }}</th>
                  <th class="num">{{ 'manager.people.succession.year' | transloco }}</th>
                  <th class="num">{{ 'manager.people.succession.later' | transloco }}</th>
                </tr></thead>
                <tbody>
                  @for (k of s.items; track k.keyPositionId) {
                    <tr data-test="key-position">
                      <td><a [routerLink]="['/development/reserve/key-positions', k.keyPositionId]">{{ k.positionName }}</a> <span class="mute small">{{ k.departmentName }}</span>
                        @if (!num(k.successors)) { <span class="chip warn">{{ 'manager.people.succession.none' | transloco }}</span> }</td>
                      <td class="num">{{ int(k.readyNow) }}</td><td class="num">{{ int(k.inOneYear) }}</td><td class="num">{{ int(k.later) }}</td>
                    </tr>
                  }
                </tbody>
              </table>
            } @else { <p class="mute" data-test="succession-empty">{{ 'manager.people.succession.empty' | transloco }}</p> }
            <p class="mute small">{{ 'manager.people.succession.note' | transloco }}</p>
          </section>
        }

        @if (d.learning; as l) {
          <section class="card" data-test="people-learning">
            <h2>{{ 'manager.people.learning.title' | transloco }}<span class="sp"></span><a routerLink="/manager/training">{{ 'manager.people.learning.open' | transloco }}</a></h2>
            <p>{{ 'manager.people.learning.text' | transloco: { people: int(l.employees), progress: int(l.inProgress), done: int(l.completed), overdue: int(l.overdue) } }}</p>
            <p>{{ 'manager.people.learning.mandatory' | transloco: { pct: int(l.mandatoryCompletionPercent) } }}</p>
          </section>
        }

        @if (!d.adaptation && !d.succession && !d.learning) {
          <ui-empty-state icon="info" [title]="'manager.people.empty' | transloco" [description]="'manager.people.emptyText' | transloco" data-test="people-empty" />
        }
      </div>
    } @else { <p class="mute" data-test="people-loading">{{ 'app.loading' | transloco }}</p> }
  `,
  styles: `${MANAGER_STYLES}
    p { margin: 0; }
    ul { margin: 0; padding-left: 18px; display: flex; flex-direction: column; gap: 4px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerPeople {
  private readonly api = inject(ManagerCabinetService);
  private readonly scope = inject(ManagerScope);
  protected readonly data = signal<ManagerPeopleDto | null>(null);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly int = int;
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

  protected earlyParams(e: ManagerEarlyLeaveDto, d: ManagerPeopleDto): Record<string, string> {
    return { days: int(e.days), pct: pct(e.percent), left: int(e.left), hired: int(e.hired), min: int(d.minGroup) };
  }

  private load(departmentId: string | null): void {
    const id = ++this.seq;
    this.data.set(null);
    this.failed.set(false);
    this.api.getManagerPeople(departmentId ? { departmentId } : {}, quiet()).subscribe({
      next: (d) => { if (id === this.seq) { this.data.set(d); this.off.set(false); } },
      error: (e: unknown) => {
        if (id !== this.seq) return;
        const off = e instanceof HttpErrorResponse && e.status === 404 && e.error?.code !== 'department_not_found';
        this.off.set(off);
        this.failed.set(!off);
      },
    });
  }
}
