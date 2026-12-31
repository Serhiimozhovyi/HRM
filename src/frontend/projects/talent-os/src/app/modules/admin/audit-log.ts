import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AccessService, AuditEntryDto, AuditService } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiDrawer, UiEmptyState, UiPageHeader } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { listState } from '../../core/list-state';

/** Коди модулів у журналі (схеми БД); підписи — `audit.module.<код>`. */
export const AUDIT_MODULES = ['access', 'org', 'recruit', 'portal', 'onboard', 'hradmin', 'develop', 'veterans', 'comp', 'engage', 'reports', 'proc', 'ai', 'notify', 'settings'] as const;
/** Стільки рядків сервер віддає за раз; повна сторінка — є що показати далі. */
const PAGE = 200;

export interface AuditChange { field: string; masked: boolean; before: string; after: string }

/** Значення поля журналу словами: складені значення — як є, порожні — «—». */
function show(v: unknown): string {
  if (v === null || v === undefined || v === '') return '—';
  return typeof v === 'object' ? JSON.stringify(v) : String(v);
}

/** Рядки «було → стало». Для чутливих полів сервер віддає лише позначку, що поле змінилося. */
export function auditChanges(changes: unknown): AuditChange[] {
  if (!changes || typeof changes !== 'object') return [];
  return Object.entries(changes as Record<string, unknown>).map(([field, raw]) => {
    const c = (raw && typeof raw === 'object' ? raw : { new: raw }) as { old?: unknown; new?: unknown; masked?: boolean };
    return { field, masked: c.masked === true, before: show(c.old), after: show(c.new) };
  });
}

/**
 * «Журнал змін» (`/admin/audit`, дозвіл `audit.read.all`): хто, коли й що змінив у системі. Персональні й фінансові поля сервер маскує:
 * видно, що поле змінилося, але не його значення.
 */
@Component({
  selector: 'app-audit-log',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiDataTable, UiCell, UiDrawer, UiButton, UiEmptyState],
  template: `
    <ui-page-header [title]="'audit.title' | transloco" [subtitle]="'audit.subtitle' | transloco" />
    <div class="ui-filters">
      <select [attr.aria-label]="'audit.col.module' | transloco" (change)="set({ module: $any($event.target).value })" data-test="audit-module">
        <option value="">{{ 'audit.anyModule' | transloco }}</option>
        @for (m of modules; track m) { <option [value]="m" [selected]="m === ls.v('module')">{{ moduleName(m) }}</option> }
      </select>
      @if (!ls.v('user') && !ls.v('record')) {
        <select [attr.aria-label]="'audit.col.userId' | transloco" (change)="set({ who: $any($event.target).value })" data-test="audit-who">
          <option value="">{{ 'audit.people' | transloco }}</option>
          <option value="all" [selected]="ls.v('who') === 'all'">{{ 'audit.everyone' | transloco }}</option>
        </select>
      }
      @if (ls.v('user')) { <span class="chip" data-test="audit-user">{{ 'audit.byUser' | transloco: { name: userName(ls.v('user')) } }}</span> }
      @if (ls.v('record')) { <span class="chip" data-test="audit-record">{{ 'audit.byRecord' | transloco: { name: entityName(ls.v('entity')) } }}</span> }
      @if (filtered()) { <button uiButton size="sm" variant="ghost" type="button" (click)="set({ module: '', user: '', entity: '', record: '' })" data-test="audit-reset">{{ 'app.resetFilters' | transloco }}</button> }
    </div>
    @if (failed()) {
      <ui-empty-state icon="alert" [title]="'audit.failed' | transloco" data-test="audit-failed"><button uiButton type="button" (click)="load(false)">{{ 'devTeam.retry' | transloco }}</button></ui-empty-state>
    } @else {
      <ui-data-table [columns]="columns" [rows]="rows()" [caption]="'audit.title' | transloco" [loading]="loading()" [hasMore]="more()" [clickable]="true" rowKey="id" [activeKey]="open()?.id ?? null"
                     [emptyTitle]="(filtered() ? 'app.nothingFound' : 'audit.empty') | transloco" [emptyDescription]="(filtered() ? 'app.nothingFoundText' : 'audit.emptyText') | transloco"
                     (loadMore)="load(true)" (rowActivate)="open.set($event)">
        <ng-template uiCell="occurredAt" let-r>{{ r.occurredAt | kyivDate: true }}</ng-template>
        <ng-template uiCell="userId" let-r>{{ userName(r.userId) }}</ng-template>
        <ng-template uiCell="module" let-r>{{ moduleName(r.module) }}</ng-template>
        <ng-template uiCell="entityType" let-r>{{ entityName(r.entityType) }}</ng-template>
        <ng-template uiCell="action" let-r>{{ actionName(r.action) }}</ng-template>
        <ng-template uiCell="fields" let-r><span class="ui-mute">{{ fieldsOf(r) }}</span></ng-template>
      </ui-data-table>
    }
    @if (open(); as r) {
      <ui-drawer [title]="entityName(r.entityType) + ': ' + actionName(r.action)" [subtitle]="userName(r.userId) + ', ' + (r.occurredAt | kyivDate: true)" [width]="640" (closed)="open.set(null)">
        <table class="grid" data-test="audit-changes">
          <thead><tr><th scope="col">{{ 'audit.col.field' | transloco }}</th><th scope="col">{{ 'audit.col.before' | transloco }}</th><th scope="col">{{ 'audit.col.after' | transloco }}</th></tr></thead>
          <tbody>
            @for (c of changes(r); track c.field) {
              <tr><th scope="row" class="ui-mono">{{ c.field }}</th>
                @if (c.masked) { <td colspan="2" class="ui-mute">{{ 'audit.masked' | transloco }}</td> } @else { <td>{{ c.before }}</td><td>{{ c.after }}</td> }</tr>
            } @empty { <tr><td colspan="3" class="ui-mute">{{ 'audit.noFields' | transloco }}</td></tr> }
          </tbody>
        </table>
        <p class="ui-mute small">{{ 'audit.recordId' | transloco }} <span class="ui-mono">{{ r.entityId }}</span></p>
        <div uiDrawerActions class="row">
          <button uiButton type="button" (click)="set({ module: '', user: '', entity: r.entityType, record: r.entityId })" data-test="audit-of-record">{{ 'audit.ofRecord' | transloco }}</button>
          <button uiButton variant="ghost" type="button" (click)="set({ module: '', user: r.userId, entity: '', record: '' })" data-test="audit-of-user">{{ 'audit.ofUser' | transloco }}</button>
        </div>
      </ui-drawer>
    }
  `,
  styles: `
    .chip { font-size: 12px; background: var(--ui-bg-3); border-radius: 999px; padding: 4px 10px; }
    .grid { width: 100%; border-collapse: collapse; font-size: 13px; table-layout: fixed; }
    .grid th, .grid td { padding: 8px 10px; border-bottom: 1px solid var(--ui-line); text-align: left; overflow-wrap: anywhere; vertical-align: top; font-weight: 400; }
    .row { display: flex; gap: 8px; }
    .small { font-size: 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AuditLog implements OnInit {
  private readonly api = inject(AuditService);
  private readonly access = inject(AccessService);
  private readonly i18n = inject(TranslocoService);
  protected readonly ls = listState('audit-log');
  protected readonly modules = AUDIT_MODULES;
  protected readonly rows = signal<AuditEntryDto[]>([]);
  protected readonly loading = signal(false);
  protected readonly failed = signal(false);
  protected readonly more = signal(false);
  protected readonly open = signal<AuditEntryDto | null>(null);
  private readonly names = signal<Record<string, string>>({});
  protected readonly filtered = computed(() => ['module', 'user', 'record'].some((k) => !!this.ls.v(k)));
  protected readonly columns: UiColumn[] = (['occurredAt', 'userId', 'module', 'entityType', 'action', 'fields'] as const)
    .map((key) => ({ key, header: this.i18n.translate(`audit.col.${key}`), mono: key === 'occurredAt', width: { occurredAt: '150px', userId: '190px', module: '150px', entityType: '190px', action: '110px', fields: undefined }[key] }));
  private request = 0;

  ngOnInit(): void { this.load(false); }

  protected readonly changes = (r: AuditEntryDto) => auditChanges(r.changes);
  protected fieldsOf(r: AuditEntryDto): string { return Object.keys((r.changes as object | null) ?? {}).join(', '); }
  protected moduleName(m: string): string { return this.word('module', m); }
  protected entityName(e: string): string { return this.word('entity', e); }
  protected actionName(a: string): string { return this.word('action', a); }
  protected userName(id: string): string {
    if (id === 'system') return this.i18n.translate('audit.system');
    if (id.startsWith('agent:')) return this.i18n.translate('audit.agent');
    return this.names()[id] ?? this.i18n.translate('audit.unknownUser');
  }

  protected set(patch: Record<string, string>): void {
    this.open.set(null);
    void this.ls.set(patch);
    this.load(false);
  }

  protected load(more: boolean): void {
    const request = ++this.request;
    const v = (k: string) => this.ls.v(k) || undefined;
    const last = more ? this.rows().at(-1) : undefined;
    this.loading.set(true);
    this.failed.set(false);
    this.api.listAudit({ module: v('module'), userId: v('user'), entity: v('entity'), id: v('record'), before: last?.occurredAt, beforeId: last?.id,
      peopleOnly: !v('user') && !v('record') && v('who') !== 'all' }).subscribe({
      next: (page) => {
        if (request !== this.request) return;
        this.rows.set(more ? [...this.rows(), ...page] : page);
        this.more.set(page.length === PAGE);
        this.loading.set(false);
        this.loadNames(page);
      },
      error: () => { if (request === this.request) { this.loading.set(false); this.failed.set(!more); } },
    });
  }

  private loadNames(page: readonly AuditEntryDto[]): void {
    const ids = [...new Set([...page.map((r) => r.userId), this.ls.v('user')])].filter((id) => /^[0-9a-f-]{36}$/i.test(id) && !(id in this.names()));
    if (ids.length) this.access.getAccessUserNames({ body: { ids } }).subscribe((l) => this.names.update((n) => ({ ...n, ...Object.fromEntries(l.map((u) => [u.id, u.name])) })));
  }

  /** Підпис зі словника; незнайомий код показуємо як є. */
  private word(group: string, code: string): string {
    const key = `audit.${group}.${code}`;
    const text = this.i18n.translate(key);
    return text === key ? code : text;
  }
}
