import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningTrainingTypeDto, LearningTrainingTypeOptionsDto } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiSwitch, UiToastService } from 'ui';

interface Filters { q: string; mandatory: string; periodicity: string; direction: string }
const NO_FILTERS: Filters = { q: '', mandatory: '', periodicity: '', direction: '' };
const DIRECTIONS = ['hard', 'soft', 'safety', 'ecology', 'quality', 'other'] as const;

/** Редагована копія виду: періодичність окремо від режиму, щоб «одноразово» не губило введене число. */
interface Draft {
  courseId: string; title: string; fromLms: boolean; version: number | string; isMandatory: boolean; periodic: boolean; months: number | null;
  duration: number | null; positionIds: string[]; categories: string[]; functions: string[]; enterpriseIds: string[];
}

/**
 * «Види навчання» (ТЗ 8, БВ-9): курси каталогу з ознакою обов'язковості, періодичністю, тривалістю й правилом охоплення з Org.
 * Перелік затверджує адміністратор навчання (Q-290). Тогл `development.events` вимкнено — сервер відповідає 404, показуємо пояснення.
 */
@Component({
  selector: 'app-training-types',
  imports: [TranslocoPipe, RouterLink, UiPageHeader, UiDataTable, UiCell, UiEmptyState, UiStatusBadge, UiDrawer, UiFormField, UiButton, UiSwitch],
  template: `
    <ui-page-header [title]="'development.types.title' | transloco" [subtitle]="'development.types.subtitle' | transloco">
      <a routerLink="/development">{{ 'development.work.allQueues' | transloco }}</a>
      <a routerLink="/development/courses" data-test="tt-courses">{{ 'devAdmin.tab.courses' | transloco }}</a>
    </ui-page-header>
    @if (off()) {
      <ui-empty-state icon="graduation" [title]="'development.types.title' | transloco" [description]="'development.types.off' | transloco" data-test="tt-off" />
    } @else {
      <div class="filters" data-test="tt-filters">
        <input type="search" [placeholder]="'development.types.search' | transloco" [attr.aria-label]="'development.types.search' | transloco"
               [value]="filters().q" (input)="set('q', $any($event.target).value)" data-test="tt-q" />
        <select [attr.aria-label]="'development.types.filter.mandatory' | transloco" [value]="filters().mandatory" (change)="set('mandatory', $any($event.target).value)" data-test="tt-mandatory">
          <option value="">{{ 'development.types.filter.mandatory' | transloco }}: {{ 'development.types.filter.all' | transloco }}</option>
          <option value="mandatory">{{ 'development.types.filter.mandatoryOnly' | transloco }}</option>
          <option value="optional">{{ 'development.types.filter.optionalOnly' | transloco }}</option>
        </select>
        <select [attr.aria-label]="'development.types.filter.periodicity' | transloco" [value]="filters().periodicity" (change)="set('periodicity', $any($event.target).value)" data-test="tt-periodicity">
          <option value="">{{ 'development.types.filter.periodicity' | transloco }}: {{ 'development.types.filter.all' | transloco }}</option>
          <option value="periodic">{{ 'development.types.filter.periodic' | transloco }}</option>
          <option value="once">{{ 'development.types.filter.once' | transloco }}</option>
        </select>
        <select [attr.aria-label]="'development.types.filter.direction' | transloco" [value]="filters().direction" (change)="set('direction', $any($event.target).value)" data-test="tt-direction">
          <option value="">{{ 'development.types.filter.direction' | transloco }}: {{ 'development.types.filter.all' | transloco }}</option>
          @for (d of directions; track d) { <option [value]="d">{{ ('development.types.direction.' + d) | transloco }}</option> }
        </select>
        @if (filtered()) { <button uiButton variant="ghost" size="sm" type="button" (click)="reset()" data-test="tt-reset">{{ 'development.types.filter.reset' | transloco }}</button> }
      </div>
      @if (loaded() && mandatoryCount() === 0 && rows().length > 0) {
        <p class="hint" role="note" data-test="tt-hint">{{ 'development.types.noMandatoryHint' | transloco }}</p>
      }
      @if (loaded() && rows().length === 0) {
        @if (filtered()) {
          <ui-empty-state icon="search" [title]="'development.types.empty.filteredTitle' | transloco" [description]="'development.types.empty.filteredText' | transloco" data-test="tt-empty-filtered" />
        } @else {
          <ui-empty-state icon="graduation" [title]="'development.types.empty.catalogTitle' | transloco" [description]="'development.types.empty.catalogText' | transloco" data-test="tt-empty-catalog" />
        }
      } @else {
        <ui-data-table [columns]="columns()" [rows]="rows()" [caption]="'development.types.caption' | transloco" [loading]="loading()" [hasMore]="!!cursor()"
                       [clickable]="true" rowKey="courseId" [activeKey]="draft()?.courseId ?? null" (loadMore)="load(true)" (rowActivate)="open($event)">
          <ng-template uiCell="isMandatory" let-row>
            @if (asType(row).isMandatory) { <ui-status-badge tone="accent">{{ 'development.types.mandatory' | transloco }}</ui-status-badge> }
            @else { <ui-status-badge>{{ 'development.types.optional' | transloco }}</ui-status-badge> }
          </ng-template>
          <ng-template uiCell="periodicity" let-row>
            @if (asType(row).isMandatory) {
              @if (asType(row).periodicityMonths; as n) { {{ 'development.types.everyMonths' | transloco: { n } }} } @else { {{ 'development.types.once' | transloco }} }
            } @else { — }
          </ng-template>
          <ng-template uiCell="duration" let-row>
            @if (asType(row).defaultDurationHours; as n) { {{ 'development.types.hours' | transloco: { n } }} } @else { — }
          </ng-template>
          <ng-template uiCell="coverage" let-row>
            @if (asType(row).isMandatory) { {{ coverage(asType(row)) }} } @else { — }
          </ng-template>
        </ui-data-table>
      }
    }
    @if (draft(); as d) {
      <ui-drawer [title]="d.title" [subtitle]="'development.types.edit.title' | transloco" [width]="560" (closed)="close()">
        <form class="edit" (submit)="$event.preventDefault(); save()" data-test="tt-form">
          <p class="hint">{{ 'development.types.edit.replaceHint' | transloco }}</p>
          @if (d.fromLms) { <p class="hint">{{ 'development.types.edit.lms' | transloco }}</p> }
          <ui-switch [label]="'development.types.edit.isMandatory' | transloco" [checked]="d.isMandatory" (checkedChange)="patch({ isMandatory: $event })" data-test="tt-is-mandatory" />
          @if (d.isMandatory) {
            <fieldset>
              <legend>{{ 'development.types.edit.periodicity' | transloco }}</legend>
              <label><input type="radio" name="mode" [checked]="d.periodic" (change)="patch({ periodic: true })" data-test="tt-mode-periodic" /> {{ 'development.types.edit.periodic' | transloco }}</label>
              <label><input type="radio" name="mode" [checked]="!d.periodic" (change)="patch({ periodic: false })" data-test="tt-mode-once" /> {{ 'development.types.edit.once' | transloco }}</label>
            </fieldset>
            @if (d.periodic) {
              <ui-form-field #m [label]="'development.types.edit.months' | transloco" [required]="true" [error]="monthsError() ? ('development.types.edit.monthsInvalid' | transloco) : ''">
                <input [id]="m.controlId" type="number" min="1" max="120" [value]="d.months ?? ''" (input)="patch({ months: num($any($event.target).value) })" data-test="tt-months" />
              </ui-form-field>
            }
            <ui-form-field #h [label]="'development.types.edit.duration' | transloco" [error]="durationError() ? ('development.types.edit.durationInvalid' | transloco) : ''">
              <input [id]="h.controlId" type="number" min="0.5" max="999" step="0.5" [value]="d.duration ?? ''" (input)="patch({ duration: num($any($event.target).value) })" data-test="tt-duration" />
            </ui-form-field>
            <fieldset>
              <legend>{{ 'development.types.edit.coverage' | transloco }}</legend>
              <p class="hint">{{ 'development.types.edit.coverageHint' | transloco }}</p>
              @for (f of coverageFields; track f.key) {
                <ui-form-field #c [label]="('development.types.edit.' + f.key) | transloco">
                  <select [id]="c.controlId" multiple size="4" (change)="pick(f.key, $any($event.target))" [attr.data-test]="'tt-' + f.key">
                    @for (o of optionsFor(f.key); track o.value) { <option [value]="o.value" [selected]="d[f.key].includes(o.value)">{{ o.label }}</option> }
                  </select>
                </ui-form-field>
              }
            </fieldset>
          }
          <div class="actions">
            <button uiButton variant="primary" type="submit" [disabled]="saving() || monthsError() || durationError()" data-test="tt-save">{{ 'development.types.edit.save' | transloco }}</button>
            <button uiButton variant="ghost" type="button" (click)="close()">{{ 'development.types.edit.cancel' | transloco }}</button>
          </div>
        </form>
      </ui-drawer>
    }
  `,
  styles: `
    .filters { display: flex; gap: var(--space-2, 8px); align-items: center; margin-bottom: var(--space-3, 12px); flex-wrap: wrap; }
    .filters input[type='search'] { min-width: 280px; }
    .hint { color: var(--ui-mute); margin: 0 0 var(--space-3, 12px); }
    .edit { display: flex; flex-direction: column; gap: var(--space-3, 12px); }
    fieldset { border: 0; padding: 0; margin: 0; display: flex; flex-direction: column; gap: var(--space-2, 8px); }
    legend { font-weight: 600; margin-bottom: var(--space-1, 4px); }
    select[multiple] { width: 100%; }
    .actions { display: flex; gap: var(--space-2, 8px); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TrainingTypes {
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly t = inject(TranslocoService);
  protected readonly directions = DIRECTIONS;
  protected readonly coverageFields = [{ key: 'positionIds' }, { key: 'categories' }, { key: 'functions' }, { key: 'enterpriseIds' }] as const;

  protected readonly filters = signal<Filters>(NO_FILTERS);
  protected readonly rows = signal<LearningTrainingTypeDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly mandatoryCount = signal(0);
  protected readonly loading = signal(false);
  protected readonly loaded = signal(false);
  protected readonly off = signal(false);
  protected readonly options = signal<LearningTrainingTypeOptionsDto | null>(null);
  protected readonly draft = signal<Draft | null>(null);
  protected readonly saving = signal(false);
  private request = 0;

  protected readonly filtered = computed(() => { const f = this.filters(); return !!(f.q.trim() || f.mandatory || f.periodicity || f.direction); });
  protected readonly columns = computed<UiColumn[]>(() => [
    { key: 'title', header: this.t.translate('development.types.col.title') },
    { key: 'isMandatory', header: this.t.translate('development.types.col.mandatory'), width: '160px' },
    { key: 'periodicity', header: this.t.translate('development.types.col.periodicity'), width: '160px' },
    { key: 'duration', header: this.t.translate('development.types.col.duration'), width: '120px' },
    { key: 'coverage', header: this.t.translate('development.types.col.coverage') },
  ]);
  protected readonly monthsError = computed(() => {
    const d = this.draft();
    return !!d && d.isMandatory && d.periodic && (d.months === null || !Number.isInteger(d.months) || d.months < 1 || d.months > 120);
  });
  protected readonly durationError = computed(() => {
    const d = this.draft();
    return !!d && d.isMandatory && d.duration !== null && (d.duration <= 0 || d.duration > 999);
  });

  constructor() { this.load(false); }

  protected asType(row: unknown): LearningTrainingTypeDto { return row as LearningTrainingTypeDto; }

  protected set(key: keyof Filters, value: string): void {
    this.filters.update((f) => ({ ...f, [key]: value }));
    this.load(false);
  }

  protected reset(): void { this.filters.set(NO_FILTERS); this.load(false); }

  load(more: boolean): void {
    const f = this.filters();
    const id = ++this.request;
    this.loading.set(true);
    this.api.listTrainingTypes({
      q: f.q.trim() || undefined, mandatory: f.mandatory || undefined, periodicity: f.periodicity || undefined, direction: f.direction || undefined,
      cursor: more ? this.cursor() ?? undefined : undefined,
    }).subscribe({
      next: (page) => {
        if (id !== this.request) return;
        this.rows.set(more ? [...this.rows(), ...page.items] : page.items);
        this.cursor.set(page.nextCursor ?? null);
        this.mandatoryCount.set(Number(page.mandatoryCount));
        this.loading.set(false);
        this.loaded.set(true);
      },
      error: (e: unknown) => {
        if (id !== this.request) return;
        this.loading.set(false);
        if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true);
      },
    });
  }

  protected coverage(r: LearningTrainingTypeDto): string {
    const p = r.positionIds.length, c = r.categories.length, f = r.functions.length, e = r.enterpriseIds.length;
    return p + c + f + e === 0 ? this.t.translate('development.types.coverageAll') : this.t.translate('development.types.coverageCount', { p, c, f, e });
  }

  protected open(r: LearningTrainingTypeDto): void {
    if (!this.options()) this.api.getTrainingTypeOptions().subscribe((o) => this.options.set(o));
    this.draft.set({
      courseId: r.courseId, title: r.title, fromLms: r.fromLms, version: r.version, isMandatory: r.isMandatory,
      periodic: r.periodicityMonths !== null || !r.isMandatory, months: r.periodicityMonths === null ? 12 : Number(r.periodicityMonths),
      duration: r.defaultDurationHours === null ? null : Number(r.defaultDurationHours),
      positionIds: [...r.positionIds], categories: [...r.categories], functions: [...r.functions], enterpriseIds: [...r.enterpriseIds],
    });
  }

  protected close(): void { this.draft.set(null); }

  protected patch(p: Partial<Draft>): void { this.draft.update((d) => (d ? { ...d, ...p } : d)); }

  protected num(v: string): number | null { return v === '' ? null : Number(v); }

  protected optionsFor(key: 'positionIds' | 'categories' | 'functions' | 'enterpriseIds') {
    const o = this.options();
    if (!o) return [];
    return { positionIds: o.positions, categories: o.categories, functions: o.functions, enterpriseIds: o.enterprises }[key];
  }

  protected pick(key: 'positionIds' | 'categories' | 'functions' | 'enterpriseIds', select: HTMLSelectElement): void {
    this.patch({ [key]: [...select.selectedOptions].map((o) => o.value) } as Partial<Draft>);
  }

  protected save(): void {
    const d = this.draft();
    // Версія з GET обов'язкова: без неї збереження не перевіряло б паралельну зміну й мовчки перезаписало б чужу правку.
    if (!d || this.monthsError() || this.durationError() || d.version === null || d.version === undefined) return;
    this.saving.set(true);
    this.api.updateTrainingType({
      id: d.courseId,
      body: {
        isMandatory: d.isMandatory, periodicityMonths: d.isMandatory && d.periodic ? d.months : null, defaultDurationHours: d.isMandatory ? d.duration : null,
        positionIds: d.isMandatory ? d.positionIds : [], categories: d.isMandatory ? d.categories : [], functions: d.isMandatory ? d.functions : [],
        enterpriseIds: d.isMandatory ? d.enterpriseIds : [], version: d.version,
      },
    }).subscribe({
      next: (saved) => {
        this.saving.set(false);
        this.rows.update((rows) => rows.map((r) => (r.courseId === saved.courseId ? saved : r)));
        this.draft.set(null);
        this.toast.success(this.t.translate('development.types.edit.saved'));
        this.load(false);
      },
      error: () => this.saving.set(false),
    });
  }
}
