import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ManagerCabinetService, ManagerTeamMemberDto, TeamDepartmentDto, VacantSlotDto } from 'api';
import { UiCell, UiColumn, UiDataTable, UiEmptyState, UiFormField } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { listState } from '../../core/list-state';
import { PERMISSIONS } from '../../core/permissions';
import { ABSENCE_STYLES, MANAGER_STYLES, ManagerScope, absenceKind, quiet, rate, years } from './manager-common';

interface TreeRow { d: TeamDepartmentDto; depth: number }

/**
 * «Команда»: ліворуч дерево підрозділів, праворуч люди (ПІБ, посада, підрозділ, дата прийому, стаж, «на адаптації»)
 * з пошуком за ПІБ і keyset-пагінацією («Показати ще»), нижче вакантні ставки. Рядок відкриває картку працівника; повернення
 * з неї відновлює підрозділ, пошук і довжину списку. Той самий екран — довідник `/people` (`directory`): уся область без перемикача кабінету.
 */
@Component({
  selector: 'app-manager-team',
  imports: [TranslocoPipe, UiDataTable, UiCell, UiFormField, UiEmptyState, KyivDatePipe, RouterLink],
  template: `
    <div class="layout">
      <aside class="card tree" data-test="team-tree" [attr.aria-label]="'manager.team.tree' | transloco">
        <h2>{{ 'manager.team.tree' | transloco }}</h2>
        <button type="button" class="node" [class.on]="nodeId() === null" (click)="selectNode(null)" data-test="tree-all">{{ 'manager.team.wholeArea' | transloco }}</button>
        @for (r of tree(); track r.d.id) {
          <button type="button" class="node" [class.on]="nodeId() === r.d.id" [style.padding-left.px]="8 + (r.depth + 1) * 14" (click)="selectNode(r.d.id)" data-test="tree-node">
            {{ r.d.name }}
            @if (r.d.headName) { <span class="mute small">{{ r.d.headName }}</span> }
          </button>
        }
      </aside>

      <div class="stack">
        <div class="filters">
          <ui-form-field #q [label]="'manager.team.search' | transloco">
            <input [id]="q.controlId" type="search" [value]="query()" [placeholder]="'manager.team.searchPlaceholder' | transloco"
                   (input)="onSearch($any($event.target).value)" data-test="team-search" />
          </ui-form-field>
        </div>

        <ui-data-table
          [caption]="'manager.team.people' | transloco" [columns]="columns" [rows]="people()" [hasMore]="nextCursor() !== null"
          [loading]="loading()" [emptyTitle]="'manager.team.empty' | transloco" [emptyDescription]="'manager.team.emptyText' | transloco"
          [loadMoreLabel]="'manager.team.more' | transloco" [loadingLabel]="'app.loading' | transloco"
          [clickable]="true" rowKey="personId" (rowActivate)="open($any($event).personId)" (loadMore)="load(false)">
          <ng-template uiCell="fullName" let-row>
            <a class="name" [routerLink]="['/people', $any(row).personId]" (click)="$event.stopPropagation(); ls.opened($any(row).personId)" data-test="person-name">{{ $any(row).fullName }}</a>
            @if ($any(row).absence; as a) { <span class="chip abs" [class]="'chip abs k-' + absenceKind(a.kind)" data-test="absent-until">{{ 'manager.team.absentUntil' | transloco: { kind: ('manager.absenceKind.' + absenceKind(a.kind) | transloco), date: (a.until | kyivDate) } }}</span> }
            @if ($any(row).onAdaptation) { <span class="chip warn" data-test="on-adaptation">{{ 'manager.team.onAdaptation' | transloco }}</span> }
          </ng-template>
          <ng-template uiCell="startDate" let-row>{{ $any(row).startDate | kyivDate }}</ng-template>
          <ng-template uiCell="tenureYears" let-row>{{ years($any(row).tenureYears) }}</ng-template>
          <ng-template uiCell="actions" let-row>
            <a routerLink="/hr-requests/new" [queryParams]="{ personId: $any(row).personId, search: $any(row).fullName }" (click)="$event.stopPropagation()" data-test="hr-request-for">{{ 'manager.team.hrRequest' | transloco }}</a>
          </ng-template>
        </ui-data-table>

        @if (vacant().length > 0) {
          <section class="card" data-test="vacant-slots">
            <h2>{{ 'manager.team.vacant' | transloco }}</h2>
            <table class="t">
              <thead>
                <tr>
                  <th scope="col">{{ 'manager.team.columns.position' | transloco }}</th>
                  <th scope="col">{{ 'manager.team.columns.department' | transloco }}</th>
                  <th scope="col" class="num">{{ 'manager.team.columns.vacantRate' | transloco }}</th>
                </tr>
              </thead>
              <tbody>
                @for (v of vacant(); track v.departmentId + v.positionId) {
                  <tr data-test="vacant-row"><td>{{ v.positionName }}</td><td>{{ v.departmentName }}</td><td class="num">{{ rate(v.vacantRate) }}</td></tr>
                }
              </tbody>
            </table>
          </section>
        }
        @if (failed()) { <ui-empty-state icon="alert" [title]="'manager.failed.title' | transloco" data-test="team-failed" /> }
      </div>
    </div>
  `,
  styles: `${MANAGER_STYLES}${ABSENCE_STYLES}
    .chip.abs { background: color-mix(in srgb, var(--abs) 14%, var(--ui-bg)); color: var(--abs); margin-left: 6px; }
    .name { color: var(--ui-ink); font-weight: 600; text-decoration: none; } .name:hover { color: var(--ui-acc); text-decoration: underline; }
    .layout { display: grid; grid-template-columns: 280px minmax(0, 1fr); gap: 16px; align-items: start; }
    .tree { gap: 2px; }
    .tree h2 { margin-bottom: 6px; }
    .node { display: flex; flex-direction: column; align-items: flex-start; gap: 0; width: 100%; text-align: left; border: 0; background: none; padding: 5px 8px; border-radius: 6px; font: 500 13px var(--ui-sans); color: var(--ui-ink-2); cursor: pointer; }
    .node:hover { background: var(--ui-bg-3); }
    .node.on { background: var(--ui-acc-2); color: var(--ui-ink); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ManagerTeam {
  /** Довідник: область користувача цілком, підрозділ кабінету не застосовується. */
  readonly directory = input(false);
  private readonly api = inject(ManagerCabinetService);
  private readonly router = inject(Router);
  private readonly auth = inject(AuthService);
  private readonly i18n = inject(TranslocoService);
  private readonly scope = inject(ManagerScope);
  protected readonly absenceKind = absenceKind;
  protected readonly years = years;
  protected readonly rate = rate;

  protected readonly people = signal<ManagerTeamMemberDto[]>([]);
  protected readonly vacant = signal<VacantSlotDto[]>([]);
  protected readonly departments = signal<TeamDepartmentDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected readonly failed = signal(false);
  /** Підрозділ дерева й довжина списку — в адресі; пошук за ПІБ — лише в пам'яті вкладки. */
  protected readonly ls = listState('people');
  protected readonly query = signal(this.ls.text('q'));
  protected readonly nodeId = computed(() => this.ls.v('node') || null);
  private searchTimer: ReturnType<typeof setTimeout> | null = null;
  private seq = 0;

  protected readonly columns: UiColumn[] = (() => {
    const t = (k: string) => this.i18n.translate(`manager.team.columns.${k}`);
    return [
      { key: 'fullName', header: t('name') },
      { key: 'positionName', header: t('position') },
      { key: 'departmentName', header: t('department') },
      { key: 'startDate', header: t('start'), mono: true },
      { key: 'tenureYears', header: t('tenure'), mono: true },
      ...(this.auth.hasPermission(PERMISSIONS.hrRequestCreate) ? [{ key: 'actions', header: t('actions') }] : []),
    ];
  })();

  protected readonly tree = computed<TreeRow[]>(() => {
    const all = this.departments();
    const ids = new Set(all.map((d) => d.id));
    const byParent = new Map<string | null, TeamDepartmentDto[]>();
    for (const d of all) {
      const key = d.parentId && ids.has(d.parentId) ? d.parentId : null;
      byParent.set(key, [...(byParent.get(key) ?? []), d]);
    }
    const out: TreeRow[] = [];
    const walk = (parent: string | null, depth: number) => {
      for (const d of [...(byParent.get(parent) ?? [])].sort((a, b) => a.name.localeCompare(b.name, 'uk'))) {
        out.push({ d, depth });
        walk(d.id, depth + 1);
      }
    };
    walk(null, 0);
    return out;
  });

  constructor() {
    let first = true;
    effect(() => {
      if (!this.directory()) this.scope.departmentId();
      untracked(() => {
        // Перше завантаження бере вузол з адреси; інший підрозділ кабінету скидає вибраний вузол.
        if (!first) void this.ls.set({ node: '' });
        first = false;
        this.load(true);
      });
    });
  }

  protected selectNode(id: string | null): void {
    void this.ls.set({ node: id });
    this.load(true);
  }

  protected open(personId: string): void {
    this.ls.opened(personId);
    void this.router.navigate(['/people', personId]);
  }

  protected onSearch(v: string): void {
    this.query.set(v);
    this.ls.setText('q', v);
    if (this.searchTimer) clearTimeout(this.searchTimer);
    this.searchTimer = setTimeout(() => { void this.ls.set({}); this.load(true); }, 300);
  }

  /** Keyset: `reset` — з першої сторінки (змінено підрозділ чи пошук); інакше — наступна за курсором. */
  protected load(reset: boolean): void {
    if (!reset && (this.loading() || this.nextCursor() === null)) return;
    const seq = ++this.seq;
    this.loading.set(true);
    this.failed.set(false);
    const node = this.nodeId();
    const q = this.query().trim();
    this.api.getManagerTeam({
      departmentId: node ?? this.areaId() ?? undefined,
      q: q || undefined,
      cursor: reset ? undefined : (this.nextCursor() ?? undefined),
    }).subscribe({
      next: (t) => {
        if (seq !== this.seq) return; // застаріла відповідь (швидка зміна пошуку)
        this.people.update((p) => (reset ? t.people : [...p, ...t.people]));
        this.nextCursor.set(t.nextCursor ?? null);
        if (reset) this.vacant.set(t.vacantSlots);
        if (reset && node === null) this.departments.set(t.departments); // дерево лишається повним, поки обрано вузол
        else if (this.departments().length === 0) this.loadTree();
        this.loading.set(false);
        if (this.ls.pageLoaded(reset, !!t.nextCursor)) this.load(false);
      },
      error: () => { if (seq === this.seq) { this.loading.set(false); this.failed.set(true); } },
    });
  }

  private areaId(): string | null { return this.directory() ? null : this.scope.departmentId(); }

  /** Вузол узято з адреси, тож відповідь містить лише його: дерево всієї області читаємо окремо. */
  private loadTree(): void {
    this.api.getManagerTeam({ departmentId: this.areaId() ?? undefined }, quiet()).subscribe({ next: (t) => this.departments.set(t.departments), error: () => undefined });
  }
}
