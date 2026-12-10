import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { ProcessRunDto, ProcessesService } from 'api';
import { UiButton, UiEmptyState, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { HR_STYLES, num, quiet } from './hr-requests-common';
import { RequestDialog } from './request-dialog';

/**
 * «Процеси» (`/admin/processes`): запуски, яким потрібна увага (BPMS не прийняв запуск чи скасування після кількох спроб), і запасний шлях ADR-0011 —
 * «Перевести на ручне погодження» (лише для запуску, який BPMS ще не прийняв). Тема й посилання запуску без ПІБ; текст помилки не показуємо, лише код.
 */
@Component({
  selector: 'app-process-runs',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiEmptyState, UiStatusBadge, KyivDatePipe, RequestDialog],
  template: `
    <ui-page-header [title]="'processes.title' | transloco" [subtitle]="'processes.subtitle' | transloco" />
    <div class="filters">
      <label class="check"><input type="checkbox" [checked]="attentionOnly()" (change)="setAttention($any($event.target).checked)" data-test="filter-attention" />
        {{ 'processes.attentionOnly' | transloco }}</label>
    </div>
    @if (off()) {
      <ui-empty-state icon="info" [title]="'processes.off' | transloco" data-test="processes-off" />
    } @else if (loaded() && runs().length === 0) {
      <ui-empty-state icon="circle-check" [title]="'processes.empty' | transloco" [description]="'processes.emptyText' | transloco" data-test="processes-empty" />
    } @else if (runs().length) {
      <table class="t" data-test="runs">
        <thead><tr>
          <th scope="col">{{ 'processes.columns.title' | transloco }}</th><th scope="col">{{ 'processes.columns.key' | transloco }}</th>
          <th scope="col">{{ 'processes.columns.engine' | transloco }}</th><th scope="col">{{ 'processes.columns.status' | transloco }}</th>
          <th scope="col">{{ 'processes.columns.attempts' | transloco }}</th><th scope="col">{{ 'processes.columns.created' | transloco }}</th><th></th>
        </tr></thead>
        <tbody>
          @for (r of runs(); track r.id) {
            <tr data-test="run-row" [attr.data-status]="r.status">
              <td><strong>{{ r.title }}</strong><div class="mute small">{{ r.subject }}</div>
                @if (link(r.link); as l) { <a [routerLink]="l" data-test="run-link">{{ 'processes.open' | transloco }}</a> }</td>
              <td class="ui-mono">{{ r.processKey }}</td>
              <td>{{ 'processes.engine.' + r.engine | transloco }}</td>
              <td><ui-status-badge [tone]="r.attention ? 'bad' : 'neutral'">{{ 'processes.status.' + r.status | transloco }}</ui-status-badge>
                @if (r.attention) { <span class="chip bad" data-test="run-attention">{{ 'processes.attention' | transloco }}</span> }
                @if (r.cancelRequested) { <span class="chip warn" data-test="run-cancel-requested">{{ 'processes.cancelRequested' | transloco }}</span> }
                @if (r.lastError) { <div class="mute small ui-mono" data-test="run-error">{{ r.lastError }}</div> }</td>
              <td class="ui-mono">{{ num(r.attempts) }}</td>
              <td class="ui-mono">{{ r.createdAt | kyivDate: true }}</td>
              <td>@if (r.engine === 'bpms' && r.status === 'starting') {
                <button uiButton size="sm" type="button" (click)="target.set(r)" data-test="run-fallback">{{ 'processes.fallback' | transloco }}</button> }</td>
            </tr>
          }
        </tbody>
      </table>
    }
    @if (target(); as r) {
      <app-request-dialog [title]="'processes.fallbackTitle' | transloco" [message]="'processes.fallbackText' | transloco: { title: r.title }" [withText]="false"
        [confirmLabel]="'processes.fallback' | transloco" (confirmed)="fallback(r)" (closed)="target.set(null)" />
    }
  `,
  styles: `${HR_STYLES}
    .t { width: 100%; border-collapse: collapse; font-size: 13px; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); }
    .t th { text-align: left; font-weight: 500; color: var(--ui-mute); padding: 8px 12px; border-bottom: 1px solid var(--ui-line); }
    .t td { padding: 8px 12px; border-bottom: 1px solid var(--ui-line-2); vertical-align: top; }
    .check { display: flex; gap: 8px; align-items: center; font-size: 13px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ProcessRuns implements OnInit {
  private readonly api = inject(ProcessesService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly num = num;
  protected readonly runs = signal<ProcessRunDto[]>([]);
  protected readonly loaded = signal(false);
  protected readonly off = signal(false);
  protected readonly attentionOnly = signal(true);
  protected readonly target = signal<ProcessRunDto | null>(null);

  ngOnInit(): void { this.load(); }

  protected link = (l: string): string | null => (l.startsWith('/') && !l.startsWith('//') ? l : null);

  protected setAttention(v: boolean): void {
    this.attentionOnly.set(v);
    this.load();
  }

  private load(): void {
    this.api.listProcessRuns({ attention: this.attentionOnly() || undefined }, quiet()).subscribe({
      next: (r) => { this.runs.set(r); this.loaded.set(true); },
      error: (e) => { this.loaded.set(true); if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true); },
    });
  }

  protected fallback(r: ProcessRunDto): void {
    this.target.set(null);
    this.api.fallbackProcessRunToManual({ id: r.id }).subscribe(() => {
      this.toast.success(this.i18n.translate('processes.fallbackDone'));
      this.load();
    });
  }
}
