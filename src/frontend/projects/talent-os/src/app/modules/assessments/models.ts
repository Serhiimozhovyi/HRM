import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CompetencyModelDto, CompetencyModelSummaryDto, DevelopmentService } from 'api';
import { UiButton, UiDrawer, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { ASSESSMENT_STYLES, statusOf } from './assessments-common';

interface Item { category: string; title: string; description: string; indicators: string }
interface Draft { id: string | null; version: number | string | null; title: string; description: string; scale: string; items: Item[] }

const lines = (s: string): string[] => s.split('\n').map((x) => x.trim()).filter(Boolean);
const blank = (): Item => ({ category: '', title: '', description: '', indicators: '' });

/**
 * «Моделі компетенцій» (Q-181): HR складає свою модель без змін коду. Чернетку можна змінювати; чинну — лише скопіювати в нову чернетку, щоб результати
 * минулих сесій лишилися порівнюваними. Тестову модель-приклад позначено.
 */
@Component({
  selector: 'app-competency-models',
  imports: [TranslocoPipe, RouterLink, UiPageHeader, UiButton, UiDrawer, UiEmptyState, UiFormField, UiStatusBadge],
  template: `
    <ui-page-header [title]="'development.assessment.models.title' | transloco" [subtitle]="'development.assessment.models.subtitle' | transloco">
      <a routerLink="/development/assessments">{{ 'development.assessment.back' | transloco }}</a>
      @if (canManage()) { <button uiButton variant="primary" type="button" (click)="create()" data-test="cm-create">{{ 'development.assessment.models.create' | transloco }}</button> }
    </ui-page-header>
    @if (off()) { <ui-empty-state icon="info" [title]="'development.assessment.off' | transloco" data-test="cm-off" /> }
    @if (failed()) { <ui-empty-state icon="alert" [title]="'development.assessment.failed' | transloco" data-test="cm-failed"><button uiButton type="button" (click)="load()">{{ 'development.assessment.retry' | transloco }}</button></ui-empty-state> }
    @if (loaded() && items().length === 0) { <ui-empty-state icon="clipboard-list" [title]="'development.assessment.models.empty' | transloco" [description]="'development.assessment.models.emptyText' | transloco" data-test="cm-empty" /> }
    @if (items().length) {
      <table class="t" data-test="cm-list">
        <caption class="ui-sr-only">{{ 'development.assessment.models.title' | transloco }}</caption>
        <thead><tr><th scope="col">{{ 'development.assessment.f.title' | transloco }}</th><th scope="col">{{ 'development.assessment.status' | transloco }}</th>
          <th scope="col">{{ 'development.assessment.models.count' | transloco }}</th><th scope="col">{{ 'development.assessment.models.levels' | transloco }}</th></tr></thead>
        <tbody>
          @for (m of items(); track m.id) {
            <tr>
              <td><button type="button" class="linkbtn" (click)="view(m.id)" data-test="cm-open">{{ m.title }}</button>
                @if (m.isSample) { <small data-test="cm-sample">{{ 'development.assessment.models.sample' | transloco }}</small> }</td>
              <td><ui-status-badge [tone]="m.status === 'active' ? 'ok' : 'neutral'">{{ 'development.assessment.models.st.' + m.status | transloco }}</ui-status-badge></td>
              <td>{{ m.competencies }}</td><td>{{ m.levels }}</td>
            </tr>
          }
        </tbody>
      </table>
    }

    @if (opened(); as m) {
      <ui-drawer [title]="m.title" [subtitle]="'development.assessment.models.st.' + m.status | transloco" [width]="680" (closed)="opened.set(null)">
        @if (m.isSample) { <p class="notice warn">{{ 'development.assessment.models.sampleHint' | transloco }}</p> }
        @if (m.description) { <p class="mute">{{ m.description }}</p> }
        <h3>{{ 'development.assessment.models.scale' | transloco }}</h3>
        <ol class="scale">@for (s of m.scale; track $index) { <li>{{ s }}</li> }</ol>
        <h3>{{ 'development.assessment.models.competencies' | transloco }}</h3>
        @for (c of m.competencies; track c.id) {
          <div class="c"><strong>{{ c.title }}</strong>@if (c.category) { <span class="mute"> · {{ c.category }}</span> }
            @if (c.description) { <p>{{ c.description }}</p> }
            @if (c.indicators.length) { <ul>@for (i of c.indicators; track $index) { <li>{{ i }}</li> }</ul> }</div>
        }
        <div uiDrawerActions class="actions">
          @if (m.canManage) {
            @if (m.status === 'draft') {
              <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="step(m, 'activate')" data-test="cm-activate">{{ 'development.assessment.models.activate' | transloco }}</button>
              <button uiButton type="button" (click)="edit(m)" data-test="cm-edit">{{ 'development.assessment.edit' | transloco }}</button>
            }
            <button uiButton type="button" [disabled]="busy()" (click)="step(m, 'copy')" data-test="cm-copy">{{ 'development.assessment.models.copy' | transloco }}</button>
            @if (m.status !== 'archived') { <button uiButton type="button" [disabled]="busy()" (click)="step(m, 'archive')" data-test="cm-archive">{{ 'development.assessment.models.archive' | transloco }}</button> }
          }
        </div>
      </ui-drawer>
    }

    @if (draft(); as d) {
      <ui-drawer [title]="(d.id ? 'development.assessment.models.editTitle' : 'development.assessment.models.create') | transloco" [width]="760" (closed)="draft.set(null)">
        <form class="form" (submit)="$event.preventDefault(); save()">
          <ui-form-field [label]="'development.assessment.f.title' | transloco" [required]="true" #ft><input [id]="ft.controlId" maxlength="200" [value]="d.title" (input)="patch({ title: $any($event.target).value })" data-test="cm-f-title" /></ui-form-field>
          <ui-form-field [label]="'development.assessment.models.description' | transloco" #fd><textarea [id]="fd.controlId" rows="2" maxlength="2000" [value]="d.description" (input)="patch({ description: $any($event.target).value })"></textarea></ui-form-field>
          <ui-form-field [label]="'development.assessment.models.scale' | transloco" [required]="true" [hint]="'development.assessment.models.scaleHint' | transloco" [error]="scaleOk() ? '' : ('development.assessment.models.scaleError' | transloco)" #fs>
            <textarea [id]="fs.controlId" rows="5" [value]="d.scale" (input)="patch({ scale: $any($event.target).value })" data-test="cm-f-scale"></textarea></ui-form-field>
          <h3>{{ 'development.assessment.models.competencies' | transloco }}</h3>
          @for (c of d.items; track $index; let i = $index) {
            <fieldset class="item">
              <legend>{{ i + 1 }}</legend>
              <div class="two">
                <ui-form-field [label]="'development.assessment.f.title' | transloco" [required]="true" #a><input [id]="a.controlId" maxlength="200" [value]="c.title" (input)="item(i, { title: $any($event.target).value })" data-test="cm-c-title" /></ui-form-field>
                <ui-form-field [label]="'development.assessment.models.category' | transloco" #b><input [id]="b.controlId" maxlength="200" [value]="c.category" (input)="item(i, { category: $any($event.target).value })" /></ui-form-field>
              </div>
              <ui-form-field [label]="'development.assessment.models.description' | transloco" #e><input [id]="e.controlId" maxlength="2000" [value]="c.description" (input)="item(i, { description: $any($event.target).value })" /></ui-form-field>
              <ui-form-field [label]="'development.assessment.models.indicators' | transloco" [hint]="'development.assessment.models.indicatorsHint' | transloco" #g><textarea [id]="g.controlId" rows="3" [value]="c.indicators" (input)="item(i, { indicators: $any($event.target).value })" data-test="cm-c-ind"></textarea></ui-form-field>
              <div class="actions">
                <button uiButton variant="ghost" size="sm" type="button" [disabled]="i === 0" (click)="up(i)">{{ 'development.assessment.models.up' | transloco }}</button>
                <button uiButton variant="ghost" size="sm" type="button" [disabled]="d.items.length === 1" (click)="removeItem(i)" data-test="cm-c-remove">{{ 'development.assessment.remove' | transloco }}</button>
              </div>
            </fieldset>
          }
          <div class="actions">
            <button uiButton type="button" [disabled]="d.items.length >= 30" (click)="addItem()" data-test="cm-c-add">{{ 'development.assessment.models.addItem' | transloco }}</button>
            <button uiButton variant="primary" type="submit" [disabled]="busy() || !valid()" data-test="cm-save">{{ 'development.assessment.models.saveDraft' | transloco }}</button>
          </div>
        </form>
      </ui-drawer>
    }
  `,
  styles: `${ASSESSMENT_STYLES}
    .scale { margin: 0; padding-left: 20px; font-size: 13px; }
    .c { font-size: 13px; } .c p { margin: 4px 0 0; } .c ul { margin: 4px 0 0; padding-left: 18px; color: var(--ui-ink-2); }
    .item { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 10px 12px; display: flex; flex-direction: column; gap: 10px; margin: 0; }
    .item legend { font-size: 12px; color: var(--ui-mute); padding: 0 4px; }
    .two { display: grid; grid-template-columns: 2fr 1fr; gap: 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CompetencyModels {
  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly t = inject(TranslocoService);
  protected readonly items = signal<CompetencyModelSummaryDto[]>([]);
  protected readonly canManage = signal(false);
  protected readonly loaded = signal(false);
  protected readonly off = signal(false);
  protected readonly failed = signal(false);
  protected readonly busy = signal(false);
  protected readonly opened = signal<CompetencyModelDto | null>(null);
  protected readonly draft = signal<Draft | null>(null);
  protected readonly scaleOk = computed(() => { const n = lines(this.draft()?.scale ?? '').length; return n >= 2 && n <= 10; });
  protected readonly valid = computed(() => { const d = this.draft(); return !!d && !!d.title.trim() && this.scaleOk() && d.items.every((i) => !!i.title.trim()); });

  constructor() { this.load(); }

  protected load(): void {
    this.api.listCompetencyModels().subscribe({
      next: (l) => { this.items.set(l.items); this.canManage.set(l.canManage); this.failed.set(false); this.loaded.set(true); },
      error: (e: unknown) => { if (statusOf(e) === 404) this.off.set(true); else this.failed.set(true); },
    });
  }

  protected view(id: string): void { this.api.getCompetencyModel({ id }).subscribe({ next: (m) => this.opened.set(m) }); }

  protected step(m: CompetencyModelDto, step: 'activate' | 'copy' | 'archive'): void {
    this.busy.set(true);
    const p = { id: m.id, body: { version: m.version } };
    const call = step === 'activate' ? this.api.activateCompetencyModel(p) : step === 'archive' ? this.api.archiveCompetencyModel(p) : this.api.copyCompetencyModel({ id: m.id });
    call.subscribe({
      next: (r) => {
        this.busy.set(false);
        this.toast.success(this.t.translate(`development.assessment.models.done.${step}`));
        if (step === 'copy') this.edit(r); else this.opened.set(r);
        this.load();
      },
      error: () => { this.busy.set(false); this.view(m.id); },
    });
  }

  protected create(): void { this.draft.set({ id: null, version: null, title: '', description: '', scale: '', items: [blank()] }); }

  protected edit(m: CompetencyModelDto): void {
    this.opened.set(null);
    this.draft.set({ id: m.id, version: m.version, title: m.title, description: m.description ?? '', scale: m.scale.join('\n'),
      items: m.competencies.map((c) => ({ category: c.category ?? '', title: c.title, description: c.description ?? '', indicators: c.indicators.join('\n') })) });
  }

  protected patch(p: Partial<Draft>): void { this.draft.update((d) => d && { ...d, ...p }); }
  protected item(i: number, p: Partial<Item>): void { this.draft.update((d) => d && { ...d, items: d.items.map((x, n) => (n === i ? { ...x, ...p } : x)) }); }
  protected addItem(): void { this.draft.update((d) => d && { ...d, items: [...d.items, blank()] }); }
  protected removeItem(i: number): void { this.draft.update((d) => d && { ...d, items: d.items.filter((_, n) => n !== i) }); }
  protected up(i: number): void { this.draft.update((d) => { if (!d) return d; const items = [...d.items]; [items[i - 1], items[i]] = [items[i], items[i - 1]]; return { ...d, items }; }); }

  protected save(): void {
    const d = this.draft();
    if (!d || !this.valid() || this.busy()) return;
    this.busy.set(true);
    const body = {
      title: d.title.trim(), description: d.description.trim() || null, scale: lines(d.scale), version: d.version,
      competencies: d.items.map((i) => ({ category: i.category.trim() || null, title: i.title.trim(), description: i.description.trim() || null, indicators: lines(i.indicators) })),
    };
    (d.id ? this.api.updateCompetencyModel({ id: d.id, body }) : this.api.createCompetencyModel({ body })).subscribe({
      next: (m) => { this.busy.set(false); this.draft.set(null); this.opened.set(m); this.load(); },
      error: () => this.busy.set(false),
    });
  }
}
