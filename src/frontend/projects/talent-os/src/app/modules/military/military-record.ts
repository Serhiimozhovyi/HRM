import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { MilitaryRecordCardDto, MilitaryService } from 'api';
import { UiButton, UiEmptyState, UiIcon, UiStatusBadge } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { CONTROL_STYLES, TASK_TONE, daysTone, num, quiet, stepState, thresholdsOf } from '../hr-control/control-common';
import { RESERVATION_THRESHOLDS, changeValue, stepAudience } from './military-common';
import { ListMemory } from '../../core/list-state';

/**
 * «Запис військового обліку» (`/military/records/:id`): поля (ТЦК, підстава броні розшифровує сервер), ланцюжок повідомлень, задачі з етапом
 * подання й журнал змін «було / стало». Кожен перегляд сервер пише в журнал доступу.
 */
@Component({
  selector: 'app-military-record',
  imports: [RouterLink, TranslocoPipe, UiButton, UiEmptyState, UiIcon, UiStatusBadge, KyivDatePipe],
  template: `
    @if (notFound()) {
      <ui-empty-state icon="info" [title]="'military.record.notFound' | transloco" [description]="'military.record.notFoundText' | transloco" data-test="record-not-found">
        <a uiButton routerLink="/military" [queryParams]="back.params('military')">{{ 'military.record.back' | transloco }}</a>
      </ui-empty-state>
    } @else if (card(); as c) {
      <header class="head">
        <div class="grow">
          <div class="crumbs"><a routerLink="/military" [queryParams]="back.params('military')">{{ 'military.record.back' | transloco }}</a></div>
          <h1 data-test="record-title">{{ c.record.personName ?? '—' }}</h1>
          <p class="sub">{{ c.record.positionName ?? '—' }} · {{ c.record.departmentName ?? '—' }}</p>
        </div>
        <span class="chip" data-test="record-sensitive"><ui-icon name="shield" [size]="12" /> {{ 'military.record.sensitive' | transloco }}</span>
      </header>

      <div class="grid2">
        <section class="card">
          <h2>{{ 'military.record.details' | transloco }}</h2>
          <dl data-test="record-details">
            <dt>{{ 'military.record.registration' | transloco }}</dt><dd>{{ 'military.registration.' + c.record.registrationStatus | transloco }}@if (c.record.removed) { <span class="chip"> {{ 'military.records.removedFromSource' | transloco }}</span> }</dd>
            <dt>{{ 'military.record.service' | transloco }}</dt><dd>{{ 'military.service.' + c.record.serviceStatus | transloco }}</dd>
            <dt>{{ 'military.record.reserved' | transloco }}</dt><dd>{{ (c.record.reserved ? 'military.reservedLabel.yes' : 'military.reservedLabel.no') | transloco }}</dd>
            <dt>{{ 'military.record.reservedFrom' | transloco }}</dt><dd class="ui-mono">{{ c.reservedFrom ? (c.reservedFrom | kyivDate) : '—' }}</dd>
            <dt>{{ 'military.record.reservedUntil' | transloco }}</dt><dd class="ui-mono" data-test="record-until">{{ c.record.reservedUntil ? (c.record.reservedUntil | kyivDate) : '—' }}</dd>
            <dt>{{ 'military.record.left' | transloco }}</dt>
            <dd>@if (c.record.daysLeft !== null) { <ui-status-badge [tone]="tone()">{{ 'hrControl.days' | transloco: { n: num(c.record.daysLeft) } }}</ui-status-badge> } @else { — }</dd>
            <dt>{{ 'military.record.deferred' | transloco }}</dt><dd data-test="record-deferred">{{ (c.record.deferred ? 'military.deferredLabel.yes' : 'military.deferredLabel.no') | transloco }}</dd>
            <dt>{{ 'military.record.deferredUntil' | transloco }}</dt><dd class="ui-mono" data-test="record-deferred-until">{{ c.record.deferredUntil ? (c.record.deferredUntil | kyivDate) : '—' }}</dd>
            <dt>{{ 'military.record.mobilizedOn' | transloco }}</dt><dd class="ui-mono">{{ c.mobilizedOn ? (c.mobilizedOn | kyivDate) : '—' }}</dd>
            <dt>{{ 'military.record.demobilizedOn' | transloco }}</dt><dd class="ui-mono">{{ c.demobilizedOn ? (c.demobilizedOn | kyivDate) : '—' }}</dd>
            <dt>{{ 'military.record.tcc' | transloco }}</dt><dd data-test="record-tcc">{{ c.tcc || '—' }}</dd>
            <dt>{{ 'military.record.reservationRef' | transloco }}</dt><dd data-test="record-ref">{{ c.reservationRef || '—' }}</dd>
            <dt>{{ 'military.record.source' | transloco }}</dt><dd class="ui-mono">{{ c.source }}</dd>
          </dl>
        </section>

        <section class="card">
          <h2>{{ 'military.record.chain' | transloco }}</h2>
          <span class="chips" data-test="record-chain">
            @for (th of thresholds(); track th) {
              <span class="chip" [class.ok]="state(th) === 'sent'" [class.pending]="state(th) === 'pending'">{{ th }} · {{ chainLabel(th) }}</span>
            }
          </span>
          <h2>{{ 'military.record.tasks' | transloco }}</h2>
          @if (c.tasks.length === 0) { <p class="mute">{{ 'military.record.noTasks' | transloco }}</p> } @else {
            <ul class="timeline" data-test="record-tasks">
              @for (t of c.tasks; track t.id) {
                <li>
                  <ui-status-badge [tone]="taskTone(t.status)">{{ 'hrControl.taskStatus.' + t.status | transloco }}</ui-status-badge>
                  <span class="grow">{{ t.kindName }}@if (t.stage) { <span class="chip"> {{ 'hrControl.stages.' + t.stage | transloco }}</span> }</span>
                  <a [routerLink]="['/military/tasks', t.id]" data-test="record-task-link">{{ 'military.record.openTask' | transloco }}</a>
                </li>
              }
            </ul>
          }
        </section>
      </div>

      <section class="card">
        <h2>{{ 'military.record.journal' | transloco }}</h2>
        @if (c.changes.length === 0) { <p class="mute">{{ 'military.record.noJournal' | transloco }}</p> } @else {
          <ul class="timeline" data-test="record-journal">
            @for (ch of c.changes; track ch.id) {
              <li>
                <time class="ui-mono">{{ ch.at | kyivDate: true }}</time>
                <span>
                  <span class="chip">{{ 'military.changeKind.' + ch.kind | transloco }}</span>
                  @for (f of ch.fields; track f) {
                    <span class="small"> · <span class="mute">{{ 'military.field.' + f | transloco }}</span>@if (ch.values[f]; as v) {{{ ': ' + show(f, v.was) }} → <strong>{{ show(f, v.became) }}</strong> }</span>
                  }
                </span>
              </li>
            }
          </ul>
        }
      </section>
    }
  `,
  styles: CONTROL_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class MilitaryRecord implements OnInit {
  /** Хлібні крихти повертають у список із тим самим станом (фільтри, довжина) і фокусом на рядку. */
  protected readonly back = inject(ListMemory);
  readonly id = input.required<string>();
  private readonly api = inject(MilitaryService);
  private readonly i18n = inject(TranslocoService);
  protected readonly card = signal<MilitaryRecordCardDto | null>(null);
  protected readonly notFound = signal(false);
  protected readonly num = num;

  ngOnInit(): void {
    this.api.getMilitaryRecord({ id: this.id() }, quiet()).subscribe({
      next: (c) => this.card.set(c),
      error: (e) => { if (e instanceof HttpErrorResponse && (e.status === 404 || e.status === 403)) this.notFound.set(true); },
    });
  }

  protected tone = () => {
    const d = this.card()?.record.daysLeft;
    return d == null ? 'neutral' : daysTone(num(d));
  };
  protected thresholds = () => thresholdsOf(this.card()?.record.steps ?? [], RESERVATION_THRESHOLDS);
  protected state = (th: number) => stepState(this.card()?.record.steps ?? [], th);
  protected chainLabel(th: number): string {
    const step = this.card()?.record.steps.find((s) => num(s.threshold) === th);
    return this.i18n.translate(step ? `military.chain.${stepAudience(step)}` : 'military.chain.pending');
  }
  protected taskTone = (s: string) => TASK_TONE[s] ?? 'neutral';
  protected show = (field: string, v: string | null) => changeValue(field, v, (k) => this.i18n.translate(k));
}
