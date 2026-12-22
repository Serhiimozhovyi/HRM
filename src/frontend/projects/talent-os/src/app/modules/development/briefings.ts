import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningBriefingDto, LearningBriefingOptionsDto, LearningBriefingPeopleDto, LearningEventPersonHitDto } from 'api';
import { UiButton, UiDateInput, UiDialog, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiToastService } from 'ui';
import { kyivDay } from './kyiv-time';
import { DevelopmentNav } from './development-nav';

/**
 * «Інструктажі» (ТЗ 8, БВ-18): керівник чи начальник зміни (`development.briefing.record`) записує місцевий інструктаж у своєму підрозділі — людей поіменно,
 * а кількістю лише тих, кого немає в системі (Q-294). Запис можна вилучити до кінця наступного місяця.
 */
@Component({
  selector: 'app-briefings',
  imports: [DevelopmentNav, TranslocoPipe, UiPageHeader, UiEmptyState, UiDrawer, UiButton, UiFormField, UiDateInput, UiDialog],
  template: `
    <ui-page-header [title]="'development.briefings.title' | transloco" [subtitle]="'development.briefings.subtitle' | transloco">
      @if (!off()) { <button uiButton variant="primary" type="button" (click)="create()" data-test="br-create">{{ 'development.briefings.create' | transloco }}</button> }
    </ui-page-header>
    <app-development-nav />
    @if (off()) {
      <ui-empty-state icon="graduation" [title]="'development.briefings.title' | transloco" [description]="'development.events.off' | transloco" data-test="br-off" />
    } @else if (failed()) {
      <ui-empty-state icon="graduation" [title]="'development.fact.failedTitle' | transloco" [description]="'development.fact.failedText' | transloco" data-test="br-failed" />
    } @else if (loaded() && items().length === 0) {
      <ui-empty-state icon="graduation" [title]="'development.briefings.emptyTitle' | transloco" [description]="'development.briefings.emptyText' | transloco" data-test="br-empty" />
    } @else if (items().length) {
      <table class="grid" data-test="br-list">
        <thead><tr>
          <th scope="col">{{ 'development.briefings.heldOn' | transloco }}</th><th scope="col">{{ 'development.briefings.topic' | transloco }}</th>
          <th scope="col">{{ 'development.briefings.department' | transloco }}</th><th scope="col">{{ 'development.fact.hours' | transloco }}</th>
          <th scope="col">{{ 'development.briefings.count' | transloco }}</th><th></th>
        </tr></thead>
        <tbody>
          @for (b of items(); track b.id) {
            <tr>
              <td>{{ iso(b.heldOn) }}</td><td>{{ b.topic }}@if (b.courseTitle && b.courseTitle !== b.topic) { <span class="muted"> · {{ b.courseTitle }}</span> }</td>
              <td>{{ b.departmentName }}</td><td>{{ b.durationHours }}</td>
              <td>{{ b.participantsCount }}@if (+b.outsideCount > 0) { <span class="muted"> · {{ 'development.briefings.outside' | transloco: { n: b.outsideCount } }}</span> }</td>
              <td>
                <button uiButton variant="ghost" size="sm" type="button" (click)="open(b)" data-test="br-open">{{ 'development.briefings.people' | transloco }}</button>
                @if (b.deletable) { <button uiButton variant="ghost" size="sm" type="button" (click)="removing.set(b)" data-test="br-remove">{{ 'development.briefings.remove' | transloco }}</button> }
              </td>
            </tr>
          }
        </tbody>
      </table>
      @if (cursor()) { <button uiButton variant="ghost" type="button" (click)="load(true)" data-test="br-more">{{ 'development.briefings.more' | transloco }}</button> }
    }

    @if (people(); as p) {
      <ui-drawer [title]="p.topic" [width]="560" (closed)="people.set(null)">
        <ul class="names" data-test="br-people">@for (x of p.list.items; track x.personId) { <li>{{ x.fullName }} · {{ x.departmentName ?? '—' }}</li> }</ul>
        @if (+p.list.hiddenCount > 0) { <p class="muted">{{ 'development.briefings.hidden' | transloco: { n: p.list.hiddenCount } }}</p> }
        @if (+p.list.outsideCount > 0) { <p class="muted">{{ 'development.briefings.outside' | transloco: { n: p.list.outsideCount } }}</p> }
      </ui-drawer>
    }

    @if (removing(); as b) {
      <ui-dialog [title]="'development.briefings.removeTitle' | transloco" (closed)="removing.set(null)">
        <p>{{ 'development.briefings.removeText' | transloco: { topic: b.topic, date: iso(b.heldOn) } }}</p>
        <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="remove(b)" data-test="br-remove-confirm">{{ 'development.briefings.remove' | transloco }}</button>
      </ui-dialog>
    }

    @if (form(); as f) {
      <ui-drawer [title]="'development.briefings.create' | transloco" [width]="640" (closed)="form.set(null)">
        <form (submit)="$event.preventDefault(); save()">
          <ui-form-field [label]="'development.briefings.department' | transloco" [required]="true" #fd>
            <select [id]="fd.controlId" (change)="pickDepartment($any($event.target).value)" data-test="br-f-department">
              <option value="">—</option>
              @for (d of options()?.departments ?? []; track d.id) { <option [value]="d.id" [selected]="d.id === f.departmentId">{{ indent(+d.depth) }}{{ d.name }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field [label]="'development.briefings.course' | transloco" [hint]="'development.briefings.courseHint' | transloco" #fc>
            <select [id]="fc.controlId" (change)="patch({ courseId: $any($event.target).value })" data-test="br-f-course">
              <option value="">{{ 'development.briefings.noCourse' | transloco }}</option>
              @for (c of options()?.courses ?? []; track c.id) { <option [value]="c.id" [selected]="c.id === f.courseId">{{ c.title }}</option> }
            </select>
          </ui-form-field>
          <ui-form-field [label]="'development.briefings.topic' | transloco" [required]="!f.courseId" #ft>
            <input [id]="ft.controlId" maxlength="300" [value]="f.topic" (input)="patch({ topic: $any($event.target).value })" data-test="br-f-topic" />
          </ui-form-field>
          <div class="row">
            <ui-form-field [label]="'development.briefings.heldOn' | transloco" [required]="true" #fh>
              <ui-date-input [inputId]="fh.controlId" [value]="f.heldOn" [max]="today" (valueChange)="patch({ heldOn: $event })" data-test="br-f-date" />
            </ui-form-field>
            <ui-form-field [label]="'development.fact.hours' | transloco" [required]="true" #fu>
              <input [id]="fu.controlId" type="number" min="0.25" max="24" step="0.25" [value]="f.hours" (input)="patch({ hours: +$any($event.target).value })" data-test="br-f-hours" />
            </ui-form-field>
          </div>
          <fieldset data-test="br-f-people">
            <legend>{{ 'development.briefings.pick' | transloco: { n: picked().size } }}</legend>
            @for (p of candidates(); track p.personId) {
              <label><input type="checkbox" [checked]="picked().has(p.personId)" (change)="toggle(p)" data-test="br-f-person" /> {{ p.fullName }} · {{ p.positionName ?? '—' }}</label>
            } @empty { <span class="muted">{{ (f.departmentId ? 'development.briefings.noPeople' : 'development.briefings.chooseDepartment') | transloco }}</span> }
            @if (candidates().length >= 200) { <span class="muted">{{ 'development.briefings.tooMany' | transloco }}</span> }
          </fieldset>
          <ui-form-field [label]="'development.briefings.addOther' | transloco" [hint]="'development.events.searchHint' | transloco" #fs>
            <input [id]="fs.controlId" type="search" [value]="query()" (input)="search($any($event.target).value)" data-test="br-f-search" />
          </ui-form-field>
          @if (hits().length) { <ul class="hits">@for (h of hits(); track h.personId) { <li><button type="button" (click)="add(h)">{{ h.fullName }} · {{ h.departmentName }}</button></li> }</ul> }
          <ui-form-field [label]="'development.briefings.outsideCount' | transloco" [hint]="'development.briefings.outsideHint' | transloco" #fo>
            <input [id]="fo.controlId" type="number" min="0" max="500" [value]="f.outside" (input)="patch({ outside: +$any($event.target).value })" data-test="br-f-outside" />
          </ui-form-field>
          <button uiButton variant="primary" type="submit" [disabled]="busy() || !valid()" data-test="br-save">{{ 'development.briefings.save' | transloco }}</button>
        </form>
      </ui-drawer>
    }
  `,
  styles: `
    .grid { width: 100%; border-collapse: collapse; }
    .grid td, .grid th { text-align: left; padding: 6px; border-bottom: 1px solid var(--ui-line); }
    form { display: flex; flex-direction: column; gap: 12px; }
    .row { display: flex; gap: 12px; }
    fieldset { border: 1px solid var(--ui-line); border-radius: 8px; padding: 8px 12px; max-height: 280px; overflow: auto; display: flex; flex-direction: column; gap: 4px; }
    .hits, .names { list-style: none; margin: 0; padding: 0; }
    .names li { padding: 4px 0; }
    .hits button { background: none; border: 0; padding: 6px; cursor: pointer; color: inherit; font: inherit; }
    .muted { color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class BriefingsPage {
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly t = inject(TranslocoService);

  protected readonly items = signal<LearningBriefingDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly loaded = signal(false);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly people = signal<{ topic: string; list: LearningBriefingPeopleDto } | null>(null);
  protected readonly options = signal<LearningBriefingOptionsDto | null>(null);
  protected readonly form = signal<{ departmentId: string; courseId: string; topic: string; heldOn: string; hours: number; outside: number } | null>(null);
  protected readonly candidates = signal<LearningEventPersonHitDto[]>([]);
  protected readonly picked = signal<ReadonlySet<string>>(new Set());
  protected readonly query = signal('');
  protected readonly hits = signal<LearningEventPersonHitDto[]>([]);
  protected readonly removing = signal<LearningBriefingDto | null>(null);
  protected readonly busy = signal(false);
  protected readonly today = kyivDay(new Date().toISOString());
  protected readonly valid = computed(() => {
    const f = this.form();
    return !!f && !!f.departmentId && !!f.heldOn && (!!f.topic.trim() || !!f.courseId) && f.hours > 0 && f.hours <= 24 && f.outside >= 0 && this.picked().size + f.outside > 0;
  });
  private searchId = 0;

  constructor() { this.load(); }

  protected iso(day: string): string { return `${day.slice(8)}.${day.slice(5, 7)}.${day.slice(0, 4)}`; }
  protected indent(depth: number): string { return '\u00a0\u00a0'.repeat(depth); }

  protected load(more = false): void {
    this.api.listBriefings({ cursor: more ? (this.cursor() ?? undefined) : undefined }).subscribe({
      next: (p) => { this.items.set(more ? [...this.items(), ...p.items] : p.items); this.cursor.set(p.nextCursor); this.loaded.set(true); this.failed.set(false); },
      error: (e: unknown) => { this.loaded.set(true); if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true); else if (!more) this.failed.set(true); },
    });
  }

  protected open(b: LearningBriefingDto): void { this.api.listBriefingPeople({ id: b.id }).subscribe({ next: (list) => this.people.set({ topic: b.topic, list }) }); }

  protected create(): void {
    if (!this.options()) this.api.getBriefingOptions().subscribe({ next: (o) => {
      this.options.set(o);
      // Один підрозділ в області — вибирати нічого.
      if (o.departments.length === 1 && this.form() && !this.form()!.departmentId) this.pickDepartment(o.departments[0].id);
    } });
    this.form.set({ departmentId: '', courseId: '', topic: '', heldOn: this.today, hours: 0.5, outside: 0 });
    this.candidates.set([]);
    this.picked.set(new Set());
    this.query.set('');
    this.hits.set([]);
    const only = this.options()?.departments;
    if (only?.length === 1) this.pickDepartment(only[0].id);
  }

  protected patch(p: Partial<NonNullable<ReturnType<typeof this.form>>>): void { const f = this.form(); if (f) this.form.set({ ...f, ...p }); }

  protected pickDepartment(id: string): void {
    this.patch({ departmentId: id });
    this.candidates.set([]);
    this.picked.set(new Set());
    if (id) this.api.listBriefingCandidates({ departmentId: id }).subscribe({ next: (list) => { if (this.form()?.departmentId === id) this.candidates.set(list); } });
  }

  protected toggle(p: LearningEventPersonHitDto): void {
    const next = new Set(this.picked());
    if (!next.delete(p.personId)) next.add(p.personId);
    this.picked.set(next);
  }

  protected search(q: string): void {
    this.query.set(q);
    const run = ++this.searchId;
    if (q.trim().length < 3) { this.hits.set([]); return; }
    this.api.listBriefingCandidates({ q }).subscribe({ next: (h) => { if (run === this.searchId) this.hits.set(h); } });
  }

  protected add(h: LearningEventPersonHitDto): void {
    if (!this.candidates().some((p) => p.personId === h.personId)) this.candidates.set([...this.candidates(), h]);
    this.picked.set(new Set([...this.picked(), h.personId]));
    this.query.set('');
    this.hits.set([]);
  }

  protected save(): void {
    const f = this.form();
    if (!f || this.busy() || !this.valid()) return;
    this.busy.set(true);
    this.api.recordBriefing({ body: { departmentId: f.departmentId, courseId: f.courseId || null, topic: f.topic.trim() || null, heldOn: f.heldOn, durationHours: f.hours,
      personIds: [...this.picked()], outsideCount: f.outside } }).subscribe({
      next: () => { this.busy.set(false); this.form.set(null); this.toast.success(this.t.translate('development.briefings.saved')); this.load(); },
      error: () => this.busy.set(false),
    });
  }

  protected remove(b: LearningBriefingDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.deleteBriefing({ id: b.id }).subscribe({
      next: () => { this.busy.set(false); this.removing.set(null); this.toast.success(this.t.translate('development.briefings.removed')); this.load(); },
      error: () => this.busy.set(false),
    });
  }
}
