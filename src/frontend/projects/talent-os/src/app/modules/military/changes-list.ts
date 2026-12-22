import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { MilitaryChangeDto, MilitaryService, MilitarySummaryDto } from 'api';
import { UiButton, UiEmptyState, UiFormField, UiDateInput } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { CONTROL_STYLES, num, quiet } from '../hr-control/control-common';
import { CHANGE_KINDS, changeValue, kyivDay } from './military-common';

const PAGE_SIZE = 25;

/** Журнал змін військового обліку («Зміни за тиждень»): за замовчуванням останні 7 днів; значення «було / стало» бачать лише військові ролі. */
@Component({
  selector: 'app-military-changes',
  imports: [UiDateInput, RouterLink, TranslocoPipe, KyivDatePipe, UiButton, UiEmptyState, UiFormField],
  template: `
    <h2 class="h">{{ 'military.changes.title' | transloco }}</h2>
    @if (summary(); as s) {
      <div class="chips week" data-test="week-counts">
        @for (k of s.changesLast7Days; track k.kind) { <span class="chip">{{ 'military.changeKind.' + k.kind | transloco }}: {{ num(k.count) }}</span> }
      </div>
    }
    <div class="filters">
      <ui-form-field #f [label]="'military.changes.from' | transloco">
        <ui-date-input [inputId]="f.controlId" [value]="from" (valueChange)="setRange('from', $event)" data-test="changes-from" />
      </ui-form-field>
      <ui-form-field #t [label]="'military.changes.to' | transloco">
        <ui-date-input [inputId]="t.controlId" [value]="to" (valueChange)="setRange('to', $event)" data-test="changes-to" />
      </ui-form-field>
      <ui-form-field #k [label]="'military.changes.kind' | transloco">
        <select [id]="k.controlId" (change)="setKind($any($event.target).value)" data-test="changes-kind">
          <option value="">{{ 'military.changes.any' | transloco }}</option>
          @for (c of kinds; track c) { <option [value]="c">{{ 'military.changeKind.' + c | transloco }}</option> }
        </select>
      </ui-form-field>
    </div>
    @if (!loading() && rows().length === 0) {
      <ui-empty-state icon="info" [title]="'military.changes.empty' | transloco" [description]="'military.changes.emptyText' | transloco" data-test="changes-empty" />
    } @else {
      <table class="t" data-test="changes-table">
        <thead>
          <tr>
            <th scope="col">{{ 'military.changes.columns.at' | transloco }}</th>
            <th scope="col">{{ 'military.changes.columns.person' | transloco }}</th>
            <th scope="col">{{ 'military.changes.columns.kind' | transloco }}</th>
            <th scope="col">{{ 'military.changes.columns.fields' | transloco }}</th>
          </tr>
        </thead>
        <tbody>
          @for (c of rows(); track c.id) {
            <tr data-test="change-row">
              <td class="ui-mono">{{ c.at | kyivDate: true }}</td>
              <td><a [routerLink]="['/military/records', c.recordId]">{{ c.personName ?? '—' }}</a></td>
              <td><span class="chip">{{ 'military.changeKind.' + c.kind | transloco }}</span></td>
              <td>
                @for (f of c.fields; track f) {
                  <div class="small">
                    <span class="mute">{{ 'military.field.' + f | transloco }}</span>
                    @if (c.values[f]; as v) {{{ ': ' + show(f, v.was) }} → <strong>{{ show(f, v.became) }}</strong> }
                  </div>
                }
              </td>
            </tr>
          }
        </tbody>
      </table>
      @if (nextCursor() !== null) {
        <p><button uiButton type="button" [disabled]="loading()" (click)="load(false)" data-test="changes-more">{{ 'military.changes.more' | transloco }}</button></p>
      }
    }
  `,
  styles: `${CONTROL_STYLES}
    .h { font-size: 14px; margin: 0 0 8px; } .week { margin-bottom: 12px; }
    .t { width: 100%; border-collapse: collapse; font-size: 13px; }
    .t th { text-align: left; font-weight: 500; color: var(--ui-mute); font-size: 12px; padding: 8px 10px; border-bottom: 1px solid var(--ui-line); }
    .t td { padding: 8px 10px; border-bottom: 1px solid var(--ui-line); vertical-align: top; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ChangesList implements OnInit {
  private readonly api = inject(MilitaryService);
  private readonly i18n = inject(TranslocoService);

  readonly summary = input<MilitarySummaryDto | null>(null);
  readonly unavailable = output<void>();

  protected readonly num = num;
  protected readonly kinds = CHANGE_KINDS;
  protected readonly rows = signal<MilitaryChangeDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  protected from = kyivDay(7);
  protected to = kyivDay(0);
  private kind = '';
  private seq = 0;

  ngOnInit(): void { this.load(true); }

  protected show = (field: string, v: string | null) => changeValue(field, v, (k) => this.i18n.translate(k));

  protected setRange(key: 'from' | 'to', value: string): void {
    this[key] = value;
    this.load(true);
  }

  protected setKind(value: string): void {
    this.kind = value;
    this.load(true);
  }

  protected load(reset: boolean): void {
    if (this.loading() && !reset) return;
    const seq = ++this.seq;
    this.loading.set(true);
    this.api.listMilitaryChanges({
      from: this.from || undefined, to: this.to || undefined, kind: this.kind || undefined,
      cursor: reset ? undefined : (this.nextCursor() ?? undefined), limit: PAGE_SIZE,
    }, quiet()).subscribe({
      next: (page) => {
        if (seq !== this.seq) return;
        this.rows.update((r) => (reset ? page.items : [...r, ...page.items]));
        this.nextCursor.set(page.nextCursor ?? null);
        this.loading.set(false);
      },
      error: (e) => {
        if (seq !== this.seq) return;
        this.loading.set(false);
        if (e instanceof HttpErrorResponse && e.status === 404) this.unavailable.emit();
      },
    });
  }
}
