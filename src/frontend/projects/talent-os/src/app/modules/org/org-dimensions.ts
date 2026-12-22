import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { OrgDimensionEnterpriseDto, OrgDimensionPositionDto, OrgDimensionsDto, OrgService } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiPageHeader, UiToastService } from 'ui';

/**
 * «Кластери й категорії» (Q-291, дозвіл `org.import` з областю «все»): поки 1С не передає кластер підприємства й категорію посади, їх веде HR.
 * Значення, що прийшли з 1С, лише показуємо.
 */
@Component({
  selector: 'app-org-dimensions',
  imports: [RouterLink, RouterLinkActive, TranslocoPipe, UiPageHeader, UiButton, UiFormField, UiEmptyState],
  template: `
    <ui-page-header [title]="'orgImport.dimensions.title' | transloco" [subtitle]="'orgImport.dimensions.subtitle' | transloco" />
    <nav class="tabs" [attr.aria-label]="'orgImport.tabs.label' | transloco">
      <a routerLink="/org/import" routerLinkActive="on" [routerLinkActiveOptions]="{ exact: true }">{{ 'orgImport.tabs.structure' | transloco }}</a>
      <a routerLink="/org/import/absences" routerLinkActive="on">{{ 'orgImport.tabs.absences' | transloco }}</a>
      <a routerLink="/org/import/overtime" routerLinkActive="on">{{ 'orgImport.tabs.overtime' | transloco }}</a>
      <a routerLink="/org/import/dimensions" routerLinkActive="on">{{ 'orgImport.tabs.dimensions' | transloco }}</a>
    </nav>
    @if (failed(); as key) {
      <ui-empty-state icon="file-up" [title]="'orgImport.dimensions.title' | transloco" [description]="key | transloco" data-test="dim-failed" />
    } @else if (data(); as d) {
      <datalist id="dim-clusters">@for (c of d.clusters; track c) { <option [value]="c"></option> }</datalist>
      <datalist id="dim-categories">@for (c of d.categories; track c) { <option [value]="c"></option> }</datalist>

      <section class="report">
        <h2>{{ 'orgImport.dimensions.clusters' | transloco }}</h2>
        @if (d.enterprises.length) {
          <table data-test="dim-enterprises">
            <thead><tr><th scope="col">{{ 'orgImport.dimensions.enterprise' | transloco }}</th><th scope="col">{{ 'orgImport.dimensions.cluster' | transloco }}</th><th></th></tr></thead>
            <tbody>
              @for (e of d.enterprises; track e.id) {
                <tr>
                  <td>{{ e.name }}</td>
                  @if (e.editable) {
                    <td><input #c class="cell" list="dim-clusters" maxlength="100" [value]="e.cluster ?? ''" [placeholder]="'orgImport.dimensions.none' | transloco"
                               [attr.aria-label]="'orgImport.dimensions.clusterOf' | transloco: { name: e.name }" data-test="dim-cluster" /></td>
                    <td><button uiButton variant="ghost" size="sm" type="button" [disabled]="busy()" (click)="saveCluster(e, c.value)" data-test="dim-cluster-save">{{ 'orgImport.dimensions.save' | transloco }}</button></td>
                  } @else {
                    <td>{{ e.cluster }}</td><td class="ui-mute">{{ 'orgImport.dimensions.from1c' | transloco }}</td>
                  }
                </tr>
              }
            </tbody>
          </table>
        } @else { <p class="ui-mute" data-test="dim-empty">{{ 'orgImport.dimensions.empty' | transloco }}</p> }
      </section>

      <section class="report">
        <h2>{{ 'orgImport.dimensions.categories' | transloco }}</h2>
        <p class="ui-mute" data-test="dim-missing-count">{{ 'orgImport.dimensions.withoutCategory' | transloco: { n: d.withoutCategory } }}</p>
        <div class="filters">
          <ui-form-field [label]="'orgImport.dimensions.search' | transloco" #fq>
            <input [id]="fq.controlId" type="search" [value]="query()" (change)="search($any($event.target).value)" data-test="dim-search" />
          </ui-form-field>
          <label class="check"><input type="checkbox" [checked]="missing()" (change)="toggleMissing()" data-test="dim-missing" /> {{ 'orgImport.dimensions.onlyMissing' | transloco }}</label>
        </div>
        @if (d.positions.length) {
          <form class="filters" (submit)="$event.preventDefault(); saveCategory()">
            <ui-form-field [label]="'orgImport.dimensions.newCategory' | transloco: { n: picked().size }" [hint]="'orgImport.dimensions.categoryHint' | transloco" #fc>
              <input [id]="fc.controlId" list="dim-categories" maxlength="100" [value]="category()" (input)="category.set($any($event.target).value)" data-test="dim-category" />
            </ui-form-field>
            <button uiButton variant="primary" type="submit" [disabled]="busy() || picked().size === 0" data-test="dim-category-save">
              {{ (category().trim() ? 'orgImport.dimensions.apply' : 'orgImport.dimensions.clear') | transloco }}
            </button>
          </form>
          <table data-test="dim-positions">
            <thead><tr>
              <th><input type="checkbox" [checked]="allPicked()" [disabled]="editable().length === 0" (change)="toggleAll()" [attr.aria-label]="'orgImport.dimensions.pickAll' | transloco" data-test="dim-pick-all" /></th>
              <th scope="col">{{ 'orgImport.dimensions.position' | transloco }}</th><th scope="col">{{ 'orgImport.dimensions.function' | transloco }}</th>
              <th scope="col">{{ 'orgImport.dimensions.category' | transloco }}</th><th scope="col">{{ 'orgImport.dimensions.grade' | transloco }}</th>
            </tr></thead>
            <tbody>
              @for (p of d.positions; track p.id) {
                <tr>
                  <td>@if (p.editable) { <input type="checkbox" [checked]="picked().has(p.id)" (change)="toggle(p)" [attr.aria-label]="p.name" data-test="dim-pick" /> }</td>
                  <td>{{ p.name }}</td><td>{{ p.function ?? '—' }}</td>
                  <td>{{ p.category ?? ('orgImport.dimensions.none' | transloco) }}@if (!p.editable) { <span class="ui-mute"> · {{ 'orgImport.dimensions.from1c' | transloco }}</span> }</td>
                  <td data-test="dim-grade">{{ p.grade ?? '—' }}</td>
                </tr>
              }
            </tbody>
          </table>
          @if (d.truncated) { <p class="ui-mute" data-test="dim-truncated">{{ 'orgImport.dimensions.truncated' | transloco }}</p> }
        } @else { <p class="ui-mute">{{ 'orgImport.dimensions.noPositions' | transloco }}</p> }
      </section>
    }
  `,
  styleUrl: './org-import.scss',
  styles: `
    .cell { width: 100%; max-width: 280px; min-height: 34px; padding: 0 10px; font: 400 13px var(--ui-sans); color: var(--ui-ink); background: var(--ui-bg); border: 1px solid var(--ui-line-2); border-radius: 7px; }
    .filters { display: flex; gap: 16px; align-items: flex-end; margin: 12px 0; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class OrgDimensions {
  private readonly api = inject(OrgService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly data = signal<OrgDimensionsDto | null>(null);
  /** Ключ тексту, якщо довідник недоступний. */
  protected readonly failed = signal('');
  protected readonly busy = signal(false);
  protected readonly query = signal('');
  protected readonly missing = signal(false);
  protected readonly category = signal('');
  protected readonly picked = signal<ReadonlySet<string>>(new Set());
  protected readonly editable = computed(() => (this.data()?.positions ?? []).filter((p) => p.editable));
  protected readonly allPicked = computed(() => this.editable().length > 0 && this.editable().every((p) => this.picked().has(p.id)));
  /** Номер останнього запиту: відповідь на старий пошук не перезаписує нову. */
  private request = 0;

  constructor() { this.load(); }

  protected search(q: string): void { this.query.set(q); this.load(); }
  protected toggleMissing(): void { this.missing.update((v) => !v); this.load(); }

  protected toggle(p: OrgDimensionPositionDto): void {
    const next = new Set(this.picked());
    if (!next.delete(p.id)) next.add(p.id);
    this.picked.set(next);
  }

  protected toggleAll(): void { this.picked.set(this.allPicked() ? new Set() : new Set(this.editable().map((p) => p.id))); }

  protected saveCluster(e: OrgDimensionEnterpriseDto, value: string): void {
    this.save(this.api.setEnterpriseCluster({ body: { ids: [e.id], value: value.trim() || null } }));
  }

  protected saveCategory(): void {
    if (this.picked().size === 0) return;
    this.save(this.api.setPositionCategory({ body: { ids: [...this.picked()], value: this.category().trim() || null } }));
  }

  private save(call: ReturnType<OrgService['setPositionCategory']>): void {
    this.busy.set(true);
    call.subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate('orgImport.dimensions.saved')); this.load(); },
      // Текст помилки показує перехоплювач; перечитуємо, бо значення могла щойно дати 1С.
      error: () => { this.busy.set(false); this.load(); },
    });
  }

  private load(): void {
    const id = ++this.request;
    const q = this.query().trim();
    this.api.getOrgDimensions({ ...(q ? { q } : {}), ...(this.missing() ? { missing: true } : {}) }).subscribe({
      next: (d) => { if (id === this.request) { this.data.set(d); this.picked.set(new Set()); this.failed.set(''); } },
      error: (e: unknown) => {
        if (id === this.request) this.failed.set(e instanceof HttpErrorResponse && e.status === 403 ? 'orgImport.dimensions.forbidden' : 'orgImport.dimensions.failed');
      },
    });
  }
}
