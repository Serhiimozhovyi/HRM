import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningEventFactDto, LearningEventPersonHitDto } from 'api';
import { UiButton, UiDateInput, UiDialog, UiEmptyState, UiFormField, UiPageHeader, UiToastService } from 'ui';
import { kyivDate, kyivDay, kyivTime } from './kyiv-time';

/**
 * Факт проведення заходу (ТЗ 8, PR 5; `/development/events/:id/fact`): дата, тривалість, присутні й незаплановані. Відкриває відповідальний або керівник чи
 * адміністратор, в області якого всі учасники — вирішує сервер. Збереження повністю замінює попередній факт; після строку форма лише для читання.
 */
@Component({
  selector: 'app-event-fact',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiEmptyState, UiButton, UiFormField, UiDateInput, UiDialog],
  template: `
    @if (problem(); as p) {
      <ui-empty-state icon="graduation" [title]="('development.fact.' + p + 'Title') | transloco" [description]="('development.fact.' + p + 'Text') | transloco" data-test="fact-problem" />
    }
    @if (data(); as d) {
      <ui-page-header [title]="'development.fact.title' | transloco"
                      [subtitle]="(d.event.title || d.event.courseTitle) + ' · ' + date(d.event.startsAt) + ', ' + time(d.event.startsAt) + '–' + time(d.event.endsAt)">
        <a uiButton variant="ghost" size="sm" routerLink="/development/events" data-test="fact-back">{{ 'development.fact.back' | transloco }}</a>
      </ui-page-header>
      @if (d.event.status === 'cancelled') { <p class="note" data-test="fact-cancelled">{{ 'development.fact.cancelled' | transloco }}</p> }
      @else if (!d.editable) { <p class="note" data-test="fact-locked">{{ 'development.fact.locked' | transloco: { date: iso(d.editableUntil!) } }}</p> }
      @else if (d.editableUntil) { <p class="note" data-test="fact-until">{{ 'development.fact.until' | transloco: { date: iso(d.editableUntil) } }}</p> }
      <form (submit)="$event.preventDefault(); save()">
        <div class="row">
          <ui-form-field [label]="'development.fact.date' | transloco" [required]="true" #fd>
            <ui-date-input [inputId]="fd.controlId" [value]="on()" [max]="today" [disabled]="!d.editable" (valueChange)="on.set($event)" data-test="fact-date" />
          </ui-form-field>
          <ui-form-field [label]="'development.fact.hours' | transloco" [required]="true" #fh>
            <input [id]="fh.controlId" type="number" min="0.5" step="0.5" [value]="hours()" [disabled]="!d.editable" (input)="hours.set(+$any($event.target).value)" data-test="fact-hours" />
          </ui-form-field>
        </div>
        <h3>{{ 'development.fact.people' | transloco: { n: present().size, all: d.participants.length } }}</h3>
        @if (d.editable && d.participants.length) {
          <div class="row">
            <button uiButton variant="ghost" size="sm" type="button" (click)="all(true)" data-test="fact-all">{{ 'development.fact.all' | transloco }}</button>
            <button uiButton variant="ghost" size="sm" type="button" (click)="all(false)">{{ 'development.fact.none' | transloco }}</button>
          </div>
        }
        <table class="grid" data-test="fact-people">
          <thead><tr>
            <th scope="col">{{ 'development.fact.was' | transloco }}</th><th scope="col">{{ 'development.need.drill.person' | transloco }}</th>
            <th scope="col">{{ 'development.need.drill.department' | transloco }}</th><th scope="col">{{ 'development.need.drill.position' | transloco }}</th>
          </tr></thead>
          <tbody>
            @for (p of d.participants; track p.personId) {
              <tr>
                <td><input type="checkbox" [checked]="present().has(p.personId)" [disabled]="!d.editable" (change)="toggle(p.personId)" [attr.aria-label]="p.fullName" data-test="fact-person" /></td>
                <td>{{ p.fullName }}@if (!p.planned) { <span class="muted"> · {{ 'development.fact.unplanned' | transloco }}</span> }</td>
                <td>{{ p.departmentName ?? '—' }}</td><td>{{ p.positionName ?? '—' }}</td>
              </tr>
            }
            @for (p of extra(); track p.personId) {
              <tr data-test="fact-extra">
                <td><button uiButton variant="ghost" size="sm" type="button" (click)="drop(p)">{{ 'development.events.people.remove' | transloco }}</button></td>
                <td>{{ p.fullName }}<span class="muted"> · {{ 'development.fact.unplanned' | transloco }}</span></td>
                <td>{{ p.departmentName ?? '—' }}</td><td>{{ p.positionName ?? '—' }}</td>
              </tr>
            }
          </tbody>
        </table>
        @if (d.editable) {
          <ui-form-field [label]="'development.fact.add' | transloco" [hint]="'development.events.searchHint' | transloco" #fa>
            <input [id]="fa.controlId" type="search" [value]="query()" (input)="search($any($event.target).value)" data-test="fact-search" />
          </ui-form-field>
          @if (hits().length) {
            <ul class="hits">@for (h of hits(); track h.personId) { <li><button type="button" (click)="pick(h)" data-test="fact-hit">{{ h.fullName }} · {{ h.departmentName }}</button></li> }</ul>
          }
          <p class="muted">{{ 'development.fact.effect' | transloco }}</p>
          <div class="row">
          <button uiButton variant="primary" type="submit" [disabled]="busy() || !valid()" data-test="fact-save">
            {{ (d.event.status === 'done' ? 'development.fact.correct' : 'development.fact.save') | transloco }}
          </button>
          @if (d.event.status === 'done') { <button uiButton variant="ghost" type="button" (click)="withdrawing.set(true)" data-test="fact-withdraw">{{ 'development.fact.withdraw' | transloco }}</button> }
          </div>
        }
      </form>
      @if (withdrawing()) {
        <ui-dialog [title]="'development.fact.withdrawTitle' | transloco" (closed)="withdrawing.set(false)">
          <p>{{ 'development.fact.withdrawText' | transloco }}</p>
          <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="withdraw()" data-test="fact-withdraw-confirm">{{ 'development.fact.withdraw' | transloco }}</button>
        </ui-dialog>
      }
    }
  `,
  styles: `
    form { display: flex; flex-direction: column; gap: 12px; align-items: flex-start; }
    .row { display: flex; gap: 12px; }
    .note { border-left: 4px solid var(--ui-warn); padding: 8px 12px; margin: 8px 0; }
    .grid { width: 100%; border-collapse: collapse; }
    .grid td, .grid th { text-align: left; padding: 6px; border-bottom: 1px solid var(--ui-line); }
    .hits { list-style: none; margin: 0; padding: 0; }
    .hits button { background: none; border: 0; padding: 6px; cursor: pointer; color: inherit; font: inherit; }
    .muted { color: var(--ui-mute); margin: 0; }
    h3 { margin: 8px 0 0; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EventFact {
  readonly id = input.required<string>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly t = inject(TranslocoService);

  protected readonly data = signal<LearningEventFactDto | null>(null);
  protected readonly problem = signal<'missing' | 'forbidden' | 'failed' | null>(null);
  protected readonly on = signal('');
  protected readonly hours = signal(0);
  protected readonly present = signal<ReadonlySet<string>>(new Set());
  protected readonly extra = signal<LearningEventPersonHitDto[]>([]);
  protected readonly query = signal('');
  protected readonly hits = signal<LearningEventPersonHitDto[]>([]);
  protected readonly withdrawing = signal(false);
  protected readonly busy = signal(false);
  protected readonly valid = computed(() => !!this.on() && this.hours() > 0 && this.present().size + this.extra().length > 0);
  protected readonly today = kyivDay(new Date().toISOString());
  protected readonly date = kyivDate;
  protected readonly time = kyivTime;
  private searchId = 0;

  constructor() {
    effect((cleanup) => {
      const id = this.id();
      this.data.set(null);
      this.problem.set(null);
      this.withdrawing.set(false);
      const sub = this.api.getTrainingEventFact({ id }).subscribe({
        next: (d) => this.show(d),
        error: (e: unknown) => this.problem.set(e instanceof HttpErrorResponse && e.status === 404 ? 'missing' : e instanceof HttpErrorResponse && e.status === 403 ? 'forbidden' : 'failed'),
      });
      cleanup(() => sub.unsubscribe());
    });
  }

  protected iso(day: string): string { return `${day.slice(8)}.${day.slice(5, 7)}.${day.slice(0, 4)}`; }

  /** До першого факту — дата й тривалість за планом, присутні всі заплановані: зазвичай лишається зняти відсутніх. Захід ще не почався — не позначено нікого. */
  private show(d: LearningEventFactDto): void {
    const planned = kyivDay(d.event.startsAt);
    this.data.set(d);
    this.on.set(d.event.actualDate ?? (planned > this.today ? this.today : planned));
    this.hours.set(Number(d.event.actualDurationHours ?? d.event.durationHours));
    this.present.set(new Set(d.participants.filter((p) => p.attended ?? (d.event.status !== 'done' && new Date(d.event.startsAt) <= new Date())).map((p) => p.personId)));
    this.extra.set([]);
  }

  protected toggle(id: string): void {
    const next = new Set(this.present());
    if (!next.delete(id)) next.add(id);
    this.present.set(next);
  }

  protected all(on: boolean): void { this.present.set(new Set(on ? (this.data()?.participants ?? []).map((p) => p.personId) : [])); }

  protected search(q: string): void {
    this.query.set(q);
    const run = ++this.searchId;
    if (q.trim().length < 3) { this.hits.set([]); return; }
    this.api.searchTrainingFactPeople({ id: this.id(), q }).subscribe({ next: (h) => { if (run === this.searchId) this.hits.set(h); } });
  }

  /** Знайдений уже є в заході — просто позначаємо присутнім. */
  protected pick(h: LearningEventPersonHitDto): void {
    if (this.data()?.participants.some((p) => p.personId === h.personId)) this.present.set(new Set([...this.present(), h.personId]));
    else if (!this.extra().some((p) => p.personId === h.personId)) this.extra.set([...this.extra(), h]);
    this.query.set('');
    this.hits.set([]);
  }

  protected drop(p: LearningEventPersonHitDto): void { this.extra.set(this.extra().filter((x) => x.personId !== p.personId)); }

  protected save(): void {
    const d = this.data();
    if (!d || !d.editable || this.busy() || !this.valid()) return;
    this.busy.set(true);
    this.api.recordTrainingEventFact({ id: d.event.id, body: {
      actualDate: this.on(), actualDurationHours: this.hours(), attended: [...this.present()], extra: this.extra().map((p) => p.personId), version: d.event.version } }).subscribe({
      next: (saved) => {
        this.busy.set(false);
        this.show(saved);
        this.toast.success(this.t.translate('development.fact.saved'));
      },
      error: (e: unknown) => this.failed(e),
    });
  }

  protected withdraw(): void {
    const d = this.data();
    if (!d || this.busy()) return;
    this.busy.set(true);
    this.api.withdrawTrainingEventFact({ id: d.event.id, version: Number(d.event.version) }).subscribe({
      next: (saved) => {
        this.busy.set(false);
        this.withdrawing.set(false);
        this.show(saved);
        this.toast.success(this.t.translate('development.fact.withdrawn'));
      },
      error: (e: unknown) => { this.withdrawing.set(false); this.failed(e); },
    });
  }

  /** 409 — факт тим часом змінив хтось інший: показуємо чинний стан, інакше кожна наступна спроба теж була б застарілою. */
  private failed(e: unknown): void {
    this.busy.set(false);
    if (e instanceof HttpErrorResponse && e.status === 409) this.api.getTrainingEventFact({ id: this.id() }).subscribe({ next: (d) => this.show(d) });
  }
}
