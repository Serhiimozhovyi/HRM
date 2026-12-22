import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { SettingDto, SettingsService } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiTimeInput, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { listState } from '../../core/list-state';
import { PERMISSIONS } from '../../core/permissions';
import { num, quiet } from '../hr-control/control-common';
import { MilitaryQuotas } from '../reports/military-quotas';
import { Attempt } from '../veterans/veterans-desk';

interface Row extends SettingDto { label: string }
interface Conflict { key: string }
interface ItemError { key: string; code: string; message: string }

/** «HR-метрики: квота…» → група й назва; без префікса — група «Інші». */
function split(title: string): [string, string] {
  const at = title.indexOf(': ');
  if (at < 0) return ['', title];
  const rest = title.slice(at + 2);
  return [title.slice(0, at), rest.charAt(0).toUpperCase() + rest.slice(1)];
}

/**
 * Значення налаштувань: усі разом, з пошуком і одним збереженням. Чернетка (`draft`) тримає лише змінене. Сервер приймає пакет цілком або ніяк;
 * якщо щось уже змінив хтось інший, перечитуємо значення, а введене лишаємо й показуємо поруч нове.
 */
@Component({
  selector: 'app-settings-values',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiEmptyState, UiFormField, UiStatusBadge, UiTimeInput, MilitaryQuotas],
  template: `
    <ui-page-header [title]="'settingsValues.title' | transloco" [subtitle]="'settingsValues.subtitle' | transloco">
      <a uiButton variant="ghost" routerLink="/admin/toggles">{{ 'settingsValues.toToggles' | transloco }}</a>
    </ui-page-header>
    @if (failure(); as f) {
      <ui-empty-state icon="alert" [title]="f" data-test="settings-error"><button uiButton type="button" (click)="load()">{{ 'settingsValues.retry' | transloco }}</button></ui-empty-state>
    } @else if (loading() && !items().length) { <p class="mute" aria-live="polite">{{ 'app.loading' | transloco }}</p> } @else {
      <div class="bar">
        <ui-form-field #q [label]="'settingsValues.search' | transloco">
          <input [id]="q.controlId" type="search" maxlength="100" [value]="ls.v('q')" (input)="ls.set({ q: $any($event.target).value })" data-test="settings-search" />
        </ui-form-field>
        <label class="check"><input type="checkbox" [checked]="onlyChanged()" (change)="onlyChanged.set(!onlyChanged())" data-test="settings-only-changed" />{{ 'settingsValues.onlyChanged' | transloco }}</label>
      </div>
      @for (g of groups(); track g.title) {
        <section class="group" data-test="settings-group">
          <h2>{{ g.title || ('settingsValues.other' | transloco) }}</h2>
          @for (s of g.rows; track s.key) {
            <div class="item" [class.changed]="s.key in draft()" [attr.data-test]="'setting-' + s.key">
              <div>
                @if (s.editable) { <label [for]="'set-' + s.key">{{ s.label }}</label> } @else { <span>{{ s.label }}</span> }
                <p class="mute">{{ hint(s) }}</p>
              </div>
              <div class="value">
                @if (!s.editable) {
                  <strong data-test="setting-readonly">{{ shown(s, s.value) }}</strong><p class="mute">{{ readonlyReason | transloco }}</p>
                } @else {
                  @switch (s.type) {
                    @case ('bool') {
                      <select [id]="'set-' + s.key" [disabled]="saving()" (change)="edit(s, $any($event.target).value)">
                        @for (b of ['true', 'false']; track b) { <option [value]="b" [selected]="b === value(s)">{{ shown(s, b) }}</option> }
                      </select>
                    }
                    @case ('time') { <ui-time-input [inputId]="'set-' + s.key" [value]="value(s)" [disabled]="saving()" [invalid]="!!errors()[s.key]" (valueChange)="edit(s, $event ?? '')" /> }
                    @default {
                      <input [id]="'set-' + s.key" type="text" [class.wide]="s.type === 'text'" [attr.inputmode]="s.type === 'int' ? 'numeric' : s.type === 'decimal' ? 'decimal' : null" [value]="value(s)" [disabled]="saving()"
                             [attr.aria-invalid]="!!errors()[s.key]" [attr.aria-describedby]="errors()[s.key] ? 'set-err-' + s.key : null" (input)="edit(s, $any($event.target).value)" />
                    }
                  }
                  @if (errors()[s.key]; as e) { <p class="err" [id]="'set-err-' + s.key" data-test="setting-error">{{ e }}</p> }
                  @if (conflicts().has(s.key)) { <p class="warn" role="alert" data-test="setting-conflict">{{ 'settingsValues.conflictItem' | transloco: { value: shown(s, s.value) } }}</p> }
                  <div class="row">
                    @if (s.key === 'reports.military-quota-pct') { <button type="button" class="link" (click)="quotas.set(true)" data-test="open-quotas">{{ 'settingsValues.quotas.open' | transloco }}</button> }
                    @if (s.key in draft()) { <button type="button" class="link" [disabled]="saving()" (click)="drop(s.key)" data-test="setting-undo">{{ 'settingsValues.undo' | transloco }}</button> }
                    @if (value(s) !== s.default) { <button type="button" class="link" [disabled]="saving()" (click)="edit(s, s.default)" data-test="setting-default">{{ 'settingsValues.toDefault' | transloco }}</button> }
                    @else { <ui-status-badge tone="neutral">{{ 'settingsValues.isDefault' | transloco }}</ui-status-badge> }
                  </div>
                }
              </div>
            </div>
          }
        </section>
      } @empty { <ui-empty-state icon="info" [title]="'app.nothingFound' | transloco" data-test="settings-empty" /> }
      @if (count() || error()) {
        <div class="save" role="region" [attr.aria-label]="'settingsValues.changedCount' | transloco: { n: count() }">
          <span>{{ 'settingsValues.changedCount' | transloco: { n: count() } }}</span>
          @if (error()) { <p class="err" role="alert" data-test="settings-save-error">{{ error() }}</p> }
          <button uiButton variant="ghost" type="button" [disabled]="saving() || !count()" (click)="reset()" data-test="settings-reset">{{ 'settingsValues.reset' | transloco }}</button>
          <button uiButton variant="primary" type="button" [disabled]="saving() || !count()" (click)="save()" data-test="settings-save">{{ (saving() ? 'settingsValues.saving' : 'settingsValues.save') | transloco }}</button>
        </div>
      }
    }
    @if (quotas()) { <app-military-quotas (closed)="quotas.set(false)" /> }
  `,
  styles: `
    p { margin: 0; } .mute { color: var(--ui-mute); font-size: 12px; } .err { color: var(--ui-bad); font-size: 12px; } .warn { color: var(--ui-warn); font-size: 12px; }
    .bar, .row, .check { display: flex; gap: 12px; align-items: center; flex-wrap: wrap; } .bar { align-items: flex-end; margin-bottom: 14px; } .check { gap: 6px; font-size: 13px; }
    .group { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; margin-bottom: 14px; font-size: 13px; } h2 { font-size: 14px; margin: 0 0 6px; }
    .item { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 340px); gap: 6px 20px; padding: 10px 0; border-top: 1px solid var(--ui-line); } .item.changed { box-shadow: -3px 0 0 var(--ui-acc); }
    .value { display: flex; flex-direction: column; gap: 4px; overflow-wrap: anywhere; } .value input, .value select { width: 140px; } .value input.wide { width: 100%; }
    .link { border: 0; background: none; padding: 0; font: inherit; font-size: 12px; color: var(--ui-acc); cursor: pointer; text-decoration: underline; }
    .save { position: sticky; bottom: 0; display: flex; gap: 12px; align-items: center; justify-content: flex-end; flex-wrap: wrap; padding: 10px 16px; font-size: 13px; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); }
    @media (max-width: 720px) { .item { grid-template-columns: 1fr; } }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SettingsValues implements OnInit {
  private readonly api = inject(SettingsService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly auth = inject(AuthService);
  private readonly attempt = new Attempt();
  protected readonly ls = listState('settings-values');
  protected readonly items = signal<Row[]>([]);
  protected readonly draft = signal<Record<string, string>>({});
  protected readonly errors = signal<Record<string, string>>({});
  protected readonly conflicts = signal<ReadonlySet<string>>(new Set());
  protected readonly loading = signal(true);
  protected readonly saving = signal(false);
  protected readonly quotas = signal(false);
  protected readonly failure = signal('');
  protected readonly error = signal('');
  protected readonly onlyChanged = signal(false);
  protected readonly count = computed(() => Object.keys(this.draft()).length);
  /** Технічні значення змінює системний адміністратор, правила кадрової роботи — адміністратор HR. */
  protected readonly readonlyReason = this.auth.hasPermission(PERMISSIONS.togglesWrite) ? 'settingsValues.readonly.hr'
    : this.auth.hasPermission(PERMISSIONS.settingsWrite) ? 'settingsValues.readonly.it' : 'settingsValues.readonly.none';

  protected readonly groups = computed(() => {
    const q = this.ls.v('q').trim().toLowerCase();
    const map = new Map<string, Row[]>();
    for (const s of this.items()) {
      if (this.onlyChanged() && this.count() && !(s.key in this.draft())) continue;
      if (q && !s.title.toLowerCase().includes(q) && !s.key.toLowerCase().includes(q)) continue;
      const g = split(s.title)[0];
      map.set(g, [...(map.get(g) ?? []), s]);
    }
    return [...map].map(([title, rows]) => ({ title, rows })).sort((a, b) => Number(!a.title) - Number(!b.title) || a.title.localeCompare(b.title, 'uk'));
  });

  ngOnInit(): void { this.load(); }

  protected value(s: SettingDto): string { return this.draft()[s.key] ?? s.value; }

  protected shown(s: SettingDto, value: string): string {
    if (s.type === 'bool') return this.i18n.translate(value === 'true' ? 'app.yes' : 'app.no');
    return value || this.i18n.translate('settingsValues.blank');
  }

  protected hint(s: SettingDto): string {
    const t = (k: string, p?: object) => this.i18n.translate(`settingsValues.hint.${k}`, p as Record<string, unknown>);
    const range = s.min != null && s.max != null ? t(s.type === 'int-list' ? 'listRange' : 'range', { min: s.min, max: s.max }) : s.min != null ? t('min', { min: s.min }) : s.max != null ? t('max', { max: s.max }) : '';
    return [range, t('default', { value: this.shown(s, s.default) })].filter(Boolean).join(' ');
  }

  protected edit(s: SettingDto, value: string): void {
    this.draft.update((d) => {
      const next = { ...d };
      if (value === s.value) delete next[s.key]; else next[s.key] = value;
      return next;
    });
    this.clear(s.key);
  }

  protected drop(key: string): void {
    this.draft.update((d) => { const next = { ...d }; delete next[key]; return next; });
    this.clear(key);
  }

  protected reset(): void { this.draft.set({}); this.errors.set({}); this.conflicts.set(new Set()); this.error.set(''); this.onlyChanged.set(false); }

  private clear(key: string): void {
    this.errors.update((e) => { const next = { ...e }; delete next[key]; return next; });
    this.conflicts.update((c) => new Set([...c].filter((k) => k !== key)));
    this.error.set('');
  }

  protected load(after?: () => void): void {
    this.loading.set(true);
    this.failure.set('');
    this.api.listSettings({}, quiet()).subscribe({
      next: (r) => { this.loading.set(false); this.apply(r.settings); after?.(); },
      error: (e: unknown) => { this.loading.set(false); this.failure.set(this.text(e)); },
    });
  }

  /** Нові значення з сервера; чернетка, що збіглася з ними, вже не зміна. */
  private apply(settings: readonly SettingDto[]): void {
    this.items.set(settings.map((s) => ({ ...s, label: split(s.title)[1] })));
    this.draft.update((d) => Object.fromEntries(Object.entries(d).filter(([k, v]) => settings.some((s) => s.key === k && s.value !== v))));
  }

  protected save(): void {
    if (this.saving() || !this.count()) return;
    const changed = this.items().filter((s) => s.key in this.draft());
    const settings = changed.map((s) => {
      const value = this.draft()[s.key].trim();
      return { key: s.key, value: s.type === 'decimal' ? value.replace(',', '.') : value, version: s.version };
    });
    const body = { settings, toggles: null };
    this.saving.set(true);
    this.error.set('');
    this.errors.set({});
    this.api.applySettingsBatch({ 'Idempotency-Key': this.attempt.keyFor(body), body }, quiet()).subscribe({
      next: () => {
        this.attempt.done();
        this.saving.set(false);
        this.reset();
        this.toast.success(this.i18n.translate('settingsValues.saved'));
        this.load();
      },
      error: (e: unknown) => this.fail(e),
    });
  }

  private fail(e: unknown): void {
    this.saving.set(false);
    const p = (e instanceof HttpErrorResponse ? e.error : null) as { code?: string; errors?: ItemError[]; conflicts?: Conflict[] } | null;
    if (p?.code === 'settings_batch_invalid' && Array.isArray(p.errors)) {
      this.errors.set(Object.fromEntries(p.errors.map((x) => [x.key, x.code === 'setting_not_editable' || x.code === 'setting_not_found' ? this.i18n.translate(`settingsValues.problems.${x.code}`) : x.message])));
      this.error.set(this.i18n.translate('settingsValues.problems.invalid'));
      // Поле з помилкою могло бути сховане пошуком.
      this.onlyChanged.set(true);
      void this.ls.set({ q: '' });
      return;
    }
    if (p?.code === 'settings_version_conflict') {
      const was = new Map(this.items().map((s) => [s.key, num(s.version)]));
      this.load(() => {
        this.conflicts.set(new Set(this.items().filter((s) => s.key in this.draft() && num(s.version) !== was.get(s.key)).map((s) => s.key)));
        this.error.set(this.i18n.translate(this.count() ? 'settingsValues.problems.conflict' : 'settingsValues.problems.conflictSame'));
        this.onlyChanged.set(this.count() > 0);
        void this.ls.set({ q: '' });
      });
      return;
    }
    this.error.set(p?.code === 'feature_disabled' ? this.i18n.translate('settingsValues.problems.off') : this.text(e));
  }

  private text(e: unknown): string {
    const s = e instanceof HttpErrorResponse ? e.status : -1;
    return (s > 0 && (e as HttpErrorResponse).error?.title) || this.i18n.translate(s === 0 ? 'errors.network' : s === 403 ? 'errors.forbidden' : 'errors.generic');
  }
}
