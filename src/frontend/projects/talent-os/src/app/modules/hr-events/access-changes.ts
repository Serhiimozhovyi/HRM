import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { AccessChangeItemDto, HrEventsService } from 'api';
import { UiButton, UiDialog, UiEmptyState, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { ManagerInbox } from '../manager/manager-common';
import { errorText, num, quiet } from './hr-events-common';

type Status = 'open' | 'done';

/** Задачі ІТ після наказу про переведення (БВ-2): кому, звідки й куди змінити доступи. Окладу й номера наказу тут немає. */
@Component({
  selector: 'app-access-changes',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiDialog, UiEmptyState, UiStatusBadge],
  template: `
    <ui-page-header [title]="'accessChanges.title' | transloco" [subtitle]="'accessChanges.subtitle' | transloco" />
    @if (state() !== 'off') {
      <div class="row" role="group" [attr.aria-label]="'accessChanges.filter' | transloco">
        @for (s of statuses; track s) {
          <button uiButton size="sm" [variant]="status() === s ? 'primary' : 'ghost'" type="button" [attr.aria-pressed]="status() === s" (click)="show(s)" [attr.data-test]="'show-' + s">{{ 'accessChanges.' + s | transloco }}</button>
        }
      </div>
    }
    @switch (state()) {
      @case ('loading') { <p class="ui-mute" role="status">{{ 'app.loading' | transloco }}</p> }
      @case ('off') { <ui-empty-state [title]="'accessChanges.offTitle' | transloco" [description]="'accessChanges.offText' | transloco" data-test="off" /> }
      @case ('failed') {
        <ui-empty-state [title]="'accessChanges.failedTitle' | transloco" [description]="'accessChanges.failedText' | transloco">
          <button uiButton type="button" (click)="load()" data-test="retry">{{ 'accessChanges.retry' | transloco }}</button>
        </ui-empty-state>
      }
      @default {
        @if (items().length === 0) {
          <ui-empty-state [title]="'accessChanges.empty.' + status() | transloco" data-test="empty" />
        } @else {
          <div class="wrap"><table>
            <caption class="ui-sr-only">{{ 'accessChanges.title' | transloco }}</caption>
            <thead><tr>
              @for (c of columns; track c) { <th scope="col">{{ 'accessChanges.col.' + c | transloco }}</th> }
              <th scope="col">{{ (status() === 'open' ? 'accessChanges.col.due' : 'accessChanges.col.done') | transloco }}</th>
              @if (status() === 'open') { <th scope="col"><span class="ui-sr-only">{{ 'accessChanges.col.action' | transloco }}</span></th> }
            </tr></thead>
            <tbody>
              @for (i of items(); track i.id) {
                <tr data-test="row">
                  <th scope="row">{{ i.personName ?? ('accessChanges.noName' | transloco) }}<span class="ui-mute ui-mono">{{ i.number }}</span></th>
                  <td>{{ i.departmentName }}</td>
                  <td>{{ i.targetDepartmentName }}@if (i.targetPositionName) { <span class="ui-mute">{{ i.targetPositionName }}</span> }</td>
                  <td>{{ i.effectiveDate | kyivDate }}@if (i.temporaryUntil) { <span class="ui-mute">{{ 'accessChanges.until' | transloco: { date: (i.temporaryUntil | kyivDate) } }}</span> }</td>
                  @if (i.status === 'open') {
                    <td>{{ i.dueOn | kyivDate }} @if (i.overdue) { <ui-status-badge tone="bad">{{ 'accessChanges.overdue' | transloco }}</ui-status-badge> }</td>
                    <td><button uiButton size="sm" type="button" (click)="confirming.set(i)" data-test="done">{{ 'accessChanges.markDone' | transloco }}</button></td>
                  } @else {
                    <td>{{ i.doneAt | kyivDate }}<span class="ui-mute">{{ i.doneByName }}</span></td>
                  }
                </tr>
              }
            </tbody>
          </table></div>
          @if (cursor()) { <button uiButton type="button" [disabled]="busy()" (click)="load(true)" data-test="more">{{ 'accessChanges.more' | transloco }}</button> }
        }
      }
    }
    @if (confirming(); as i) {
      <ui-dialog [title]="'accessChanges.confirmTitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="confirming.set(null)">
        <p>{{ 'accessChanges.confirmText' | transloco: { name: i.personName ?? i.number } }}</p>
        <ng-container uiDialogActions>
          <button uiButton variant="ghost" type="button" (click)="confirming.set(null)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="done(i)" data-test="confirm">{{ 'accessChanges.markDone' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
  `,
  styles: `
    .row { display: flex; gap: 8px; margin-bottom: 12px; }
    .wrap { overflow-x: auto; margin-bottom: 12px; }
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { text-align: left; padding: 8px; border-bottom: 1px solid var(--ui-line); vertical-align: top; }
    thead th { color: var(--ui-mute); font-weight: 500; }
    td > .ui-mute, th > .ui-mute { display: block; font-size: 12px; font-weight: 400; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AccessChanges implements OnInit {
  private readonly api = inject(HrEventsService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly inbox = inject(ManagerInbox);

  protected readonly statuses: Status[] = ['open', 'done'];
  protected readonly columns = ['person', 'from', 'to', 'date'];
  protected readonly status = signal<Status>('open');
  protected readonly state = signal<'loading' | 'ready' | 'off' | 'failed'>('loading');
  protected readonly items = signal<AccessChangeItemDto[]>([]);
  protected readonly cursor = signal<string | null>(null);
  protected readonly confirming = signal<AccessChangeItemDto | null>(null);
  protected readonly busy = signal(false);
  private seq = 0;

  ngOnInit(): void { this.load(); }

  protected show(s: Status): void {
    if (s === this.status()) return;
    this.status.set(s);
    this.load();
  }

  protected load(more = false): void {
    const seq = ++this.seq;
    if (more) this.busy.set(true); else this.state.set('loading');
    this.api.listAccessChanges({ status: this.status(), cursor: more ? this.cursor() ?? undefined : undefined }, quiet()).subscribe({
      next: (p) => {
        if (more) this.busy.set(false);
        if (seq !== this.seq) return;
        this.items.set(more ? [...this.items(), ...p.items] : p.items);
        this.cursor.set(p.nextCursor);
        this.state.set('ready');
      },
      error: (e) => {
        if (more) { this.busy.set(false); this.toast.error(errorText(e, this.i18n)); return; }
        if (seq === this.seq) this.state.set(e instanceof HttpErrorResponse && e.status === 404 ? 'off' : 'failed');
      },
    });
  }

  protected done(i: AccessChangeItemDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.completeAccessChange({ id: i.id, body: { version: num(i.version) } }, quiet()).subscribe({
      next: () => {
        this.busy.set(false);
        this.confirming.set(null);
        this.items.update((all) => all.filter((x) => x.id !== i.id));
        this.toast.success(this.i18n.translate('accessChanges.marked'));
        void this.inbox.refresh();
      },
      error: (e) => {
        this.busy.set(false);
        this.confirming.set(null);
        this.toast.error(errorText(e, this.i18n));
        if (e instanceof HttpErrorResponse && (e.status === 409 || e.status === 404)) this.load();
      },
    });
  }
}
