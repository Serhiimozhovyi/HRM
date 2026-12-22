import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { PsychologyService, StatCell, StatsDto } from 'api';
import { UiEmptyState, UiFormField, UiPageHeader } from 'ui';
import { HttpErrorResponse } from '@angular/common/http';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { FORMATS, PSYCH_STYLES, isUnavailable, num } from '../psych-common';
import { PsychUnavailable } from '../psych-unavailable';
import { GROUP_KINDS } from '../psych-groups';

/**
 * «Психологічна служба — статистика» (HR, `psych.stats.read`): агрегати за підприємствами області без імен.
 * Клітинки, де клієнтів менше за поріг (Settings `psych.stats.min-group`), показуються як «< порогу»; сервер взагалі не віддає таких чисел.
 */
@Component({
  selector: 'app-psych-stats',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiFormField, UiEmptyState, KyivDatePipe, PsychUnavailable],
  template: `
    <ui-page-header [title]="'psych.stats.title' | transloco" [subtitle]="'psych.stats.subtitle' | transloco" />
    <p class="small"><a routerLink="/reports/psych-reports" data-test="to-reports">{{ 'psych.reports.link' | transloco }}</a></p>
    @if (unavailable()) {
      <app-psych-unavailable />
    } @else if (off()) {
      <ui-empty-state icon="info" [title]="'psych.stats.off' | transloco" data-test="stats-off" />
    } @else {
      <div class="filters">
        <ui-form-field #p [label]="'psych.stats.period' | transloco">
          <select [id]="p.controlId" (change)="setPeriod($any($event.target).value)" data-test="stats-period">
            @for (x of periods; track x) { <option [value]="x" [selected]="period() === x">{{ 'psych.stats.periods.' + x | transloco }}</option> }
          </select>
        </ui-form-field>
        @if (s(); as s) { <span class="ui-mute small" data-test="stats-range">{{ s.from | kyivDate }} – {{ s.to | kyivDate }}</span> }
      </div>
      @if (s(); as s) {
        <div class="notice" style="margin-bottom: 12px" data-test="stats-note">{{ 'psych.stats.note' | transloco: { min: num(s.minGroup) } }}</div>
        @if (s.enterprises.length === 0) { <ui-empty-state [title]="'psych.stats.empty' | transloco" /> }
        <div class="stack">
          @for (e of s.enterprises; track e.enterpriseId) {
            <section class="card" data-test="enterprise">
              <h2>{{ e.enterprise }}</h2>
              @if (e.suppressed) {
                <p class="ui-mute" data-test="suppressed">{{ '< ' + num(s.minGroup) }} — {{ 'psych.stats.suppressed' | transloco }}</p>
              } @else {
                <div class="grid4">
                  <div><h3>{{ 'psych.stats.consultations' | transloco }}</h3><div class="kpi" data-test="stat-consultations">{{ num(e.consultations) }}</div></div>
                  <div><h3>{{ 'psych.stats.clients' | transloco }}</h3><div class="kpi" data-test="stat-clients">{{ num(e.uniqueClients) }}</div></div>
                  <div><h3>{{ 'psych.stats.repeat' | transloco }}</h3><div class="kpi" data-test="stat-repeat">{{ e.repeat ? cell(e.repeat, s.minGroup) : '—' }}</div></div>
                  <div><h3>{{ 'psych.stats.formats' | transloco }}</h3>
                    @for (f of formats; track f) { <div class="small">{{ 'psych.format.' + f | transloco }}: <strong>{{ cell(e.byFormat?.[f], s.minGroup) }}</strong></div> }
                  </div>
                </div>
                <div class="row">
                  @for (c of ['employee', 'veteran']; track c) {
                    <span class="chip">{{ 'psych.category.' + c | transloco }}: {{ cell(e.byCategory?.[c], s.minGroup) }}</span>
                  }
                </div>
                @if (e.topics?.length) {
                  <h3>{{ 'psych.stats.topics' | transloco }}</h3>
                  <p class="ui-mute small" data-test="topics-note">{{ 'psych.stats.topicsNote' | transloco }}</p>
                  <ul class="list">
                    @for (t of e.topics; track t.code) { <li><span class="grow">{{ t.title }}</span><strong>{{ pct(t.share) }}</strong></li> }
                  </ul>
                }
              }
            </section>
          }
        </div>
        @if (s.groups?.length) {
          <h2 style="margin-top: 16px">{{ 'psych.stats.groups.title' | transloco }}</h2>
          <div class="stack" data-test="groups-stats">
            @for (e of s.groups; track e.enterpriseId) {
              <section class="card" data-test="group-enterprise">
                <h3>{{ e.enterprise }}</h3>
                @if (e.suppressed) {
                  <p class="ui-mute" data-test="group-suppressed">{{ '< ' + num(s.minGroup) }} — {{ 'psych.stats.suppressed' | transloco }}</p>
                } @else {
                  <div class="row small">
                    <span>{{ 'psych.stats.groups.events' | transloco }}: <strong data-test="group-events">{{ num(e.events) }}</strong></span>
                    <span>{{ 'psych.stats.groups.participants' | transloco }}: <strong data-test="group-participants">{{ num(e.participants) }}</strong></span>
                  </div>
                  <ul class="list">
                    @for (k of kinds; track k) {
                      @if (e.byKind?.[k]; as c) {
                        <li><span class="grow">{{ 'psych.groups.kind.' + k | transloco }}</span>
                          <strong>{{ c.suppressed ? '< ' + num(s.minGroup) : num(c.events) + ' / ' + num(c.participants) }}</strong></li>
                      }
                    }
                  </ul>
                }
              </section>
            }
          </div>
        }
      }
    }
  `,
  styles: PSYCH_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PsychStats implements OnInit {
  private readonly api = inject(PsychologyService);
  protected readonly periods = ['month', 'quarter', 'year'] as const;
  protected readonly formats = FORMATS;
  protected readonly kinds = GROUP_KINDS;
  protected readonly period = signal<string>('quarter');
  protected readonly s = signal<StatsDto | null>(null);
  protected readonly off = signal(false);
  protected readonly unavailable = signal(false);
  protected readonly num = num;

  ngOnInit(): void { this.load(); }

  protected setPeriod(p: string): void { this.period.set(p); this.load(); }

  private load(): void {
    this.api.getPsychStats({ period: this.period() }).subscribe({
      next: (r) => this.s.set(r),
      error: (e) => { this.unavailable.set(isUnavailable(e)); this.off.set(e instanceof HttpErrorResponse && e.status === 404); },
    });
  }

  protected cell(c: StatCell | undefined, min: number | string): string {
    return !c || c.suppressed || c.value == null ? `< ${num(min)}` : String(num(c.value));
  }

  protected pct(share: number | string): string { return `${Math.round(num(share) * 100)}%`; }
}

