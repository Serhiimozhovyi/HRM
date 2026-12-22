import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, LearningPendingEnrolmentDto } from 'api';
import { tap } from 'rxjs';
import { UiButton, UiCell, UiColumn, UiDataTable, UiDialog, UiEmptyState, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { listState } from '../../../core/list-state';
import { ADMIN_STYLES, PagedList, errorTitle, kyivToday, quiet, saveFile } from '../admin/admin-common';
import { AdminProblem } from '../admin/admin-parts';

/** Що позначити внесеним: рядки вивантаженого файла (за обміном) або вибрані в таблиці. */
interface Mark { exchangeId: string | null; ids: string[] | null; n: number }

/**
 * «Чекають у LMS»: кого треба записати на курс чи зняти з нього вручну. Вивантаження запам'ятовується: «Внесено в LMS» позначає рівно тих, хто був
 * у файлі, а не тих, хто з'явився пізніше. Клік по прапорцю не йде до рядка: рядок таблиці без дії скасовує стандартну поведінку кліку.
 */
@Component({
  selector: 'app-lms-pending',
  imports: [TranslocoPipe, KyivDatePipe, UiButton, UiDataTable, UiCell, UiEmptyState, UiDialog, AdminProblem],
  template: `
    <div class="row bar">
      <h3>{{ 'devAdmin.lms.pending.title' | transloco }}</h3>
      <div class="ui-seg" role="group" [attr.aria-label]="'devAdmin.lms.pending.title' | transloco">
        @for (k of ['enrol', 'unenrol']; track k) { <button type="button" [attr.aria-pressed]="kind() === k" (click)="setKind(k)" [attr.data-test]="'pending-' + k">{{ 'devAdmin.lms.pending.' + k | transloco }}</button> }
      </div>
      <button uiButton class="push" type="button" [disabled]="busy() || total() === 0" (click)="export()" data-test="pending-export">{{ 'devAdmin.export' | transloco }}</button>
      <button uiButton variant="primary" type="button" [disabled]="busy() || picked().size === 0" (click)="marking.set({ exchangeId: null, ids: [...picked()], n: picked().size })" data-test="pending-mark">{{ 'devAdmin.lms.pending.mark' | transloco: { n: picked().size } }}</button>
    </div>
    <p class="note gap">{{ (auto() ? 'devAdmin.lms.pending.auto' : 'devAdmin.lms.pending.' + kind() + 'Hint') | transloco }}</p>
    @if (exported(); as x) {
      <div class="warn row gap" role="status" data-test="pending-exported">{{ 'devAdmin.lms.pending.exported' | transloco }}
        <button uiButton size="sm" type="button" [disabled]="busy()" (click)="marking.set({ exchangeId: x.id, ids: null, n: x.n })" data-test="pending-mark-file">{{ 'devAdmin.lms.pending.markFile' | transloco }}</button></div>
    }
    @if (list.problem(); as p) { <app-admin-problem [kind]="p" [list]="list" /> }
    @else if (list.loaded() && !list.rows().length) { <ui-empty-state icon="circle-check" [title]="'devAdmin.lms.pending.empty' | transloco" data-test="pending-empty" /> }
    @else {
      <ui-data-table [columns]="columns" [rows]="list.rows()" [caption]="'devAdmin.lms.pending.title' | transloco" [loading]="list.loading()" [hasMore]="!!list.cursor()" rowKey="assignmentId" (loadMore)="list.load(true)">
        <ng-template uiCell="pick" let-row><input type="checkbox" [checked]="picked().has(row.assignmentId)" (click)="$event.stopPropagation()" (change)="toggle(row.assignmentId)" [attr.aria-label]="row.personName + ': ' + row.courseTitle" data-test="pending-pick" /></ng-template>
        <ng-template uiCell="dueOn" let-row>{{ row.dueOn | kyivDate }}</ng-template>
      </ui-data-table>
      <p class="note">{{ 'devAdmin.lms.pending.shown' | transloco: { n: list.rows().length, total: total() } }}
        <button uiButton variant="ghost" size="sm" type="button" (click)="toggleAll()" data-test="pending-all">{{ (allPicked() ? 'devAdmin.lms.pending.none' : 'devAdmin.lms.pending.all') | transloco }}</button></p>
    }
    @if (marking(); as m) {
      <ui-dialog [title]="'devAdmin.lms.pending.markTitle' | transloco" (closed)="marking.set(null)">
        <p>{{ (m.exchangeId ? 'devAdmin.lms.pending.markFileText' : 'devAdmin.lms.pending.markText') | transloco: { n: m.n } }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="marking.set(null)">{{ 'app.cancel' | transloco }}</button>
        <button uiDialogActions uiButton variant="primary" type="button" [disabled]="busy()" (click)="mark(m)" data-test="pending-mark-yes">{{ 'devAdmin.lms.pending.markFile' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: [ADMIN_STYLES, `.bar { margin-bottom: 8px; } .gap { margin-bottom: 12px; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LmsPending implements OnInit {
  /** LMS записує людей сама: ручні дії потрібні лише для того, що вона не прийняла. */
  readonly auto = input(false);
  /** Стан обміну змінився: сторінка перечитує лічильники й журнал. */
  readonly changed = output<void>();

  private readonly api = inject(DevelopmentService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly ls = listState('dev-lms');
  protected readonly kind = computed(() => (this.ls.v('kind') === 'unenrol' ? 'unenrol' : 'enrol'));
  protected readonly columns: UiColumn[] = [{ key: 'pick', width: '40px' }, { key: 'personName' }, { key: 'departmentName' }, { key: 'courseTitle' }, { key: 'courseExtRef' }, { key: 'dueOn' }]
    .map((c) => ({ ...c, header: this.i18n.translate(`devAdmin.lms.pending.col.${c.key}`) }));
  protected readonly total = signal(0);
  protected readonly picked = signal<ReadonlySet<string>>(new Set());
  protected readonly allPicked = computed(() => this.list.rows().length > 0 && this.list.rows().every((r) => this.picked().has(r.assignmentId)));
  protected readonly exported = signal<{ id: string; n: number } | null>(null);
  protected readonly marking = signal<Mark | null>(null);
  protected readonly busy = signal(false);
  protected readonly list = new PagedList<LearningPendingEnrolmentDto>((cursor) => this.api.listLmsPendingEnrolments({ kind: this.kind(), cursor }, quiet()).pipe(tap((p) => this.total.set(Number(p.total)))), this.ls);

  ngOnInit(): void { this.list.load(); }

  protected setKind(kind: string): void {
    void this.ls.set({ kind: kind === 'enrol' ? '' : kind });
    this.picked.set(new Set());
    this.exported.set(null);
    this.list.load();
  }

  protected toggle(id: string): void { this.picked.update((s) => { const n = new Set(s); if (!n.delete(id)) n.add(id); return n; }); }
  protected toggleAll(): void { this.picked.set(new Set(this.allPicked() ? [] : this.list.rows().map((r) => r.assignmentId))); }

  protected export(): void {
    if (this.busy()) return;
    this.busy.set(true);
    const kind = this.kind();
    this.api.exportLmsPendingEnrolments$Response({ kind }, quiet()).subscribe({
      next: (r) => {
        this.busy.set(false);
        saveFile(r, `lms-${kind}-${kyivToday()}.xlsx`);
        const id = r.headers.get('X-Lms-Exchange-Id');
        if (id && kind === this.kind()) this.exported.set({ id, n: this.total() });
        this.changed.emit();
      },
      error: () => { this.busy.set(false); this.toast.error(this.i18n.translate('devAdmin.exportFailed')); },
    });
  }

  protected mark(m: Mark): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.markLmsEnrolmentsDone({ body: { exchangeId: m.exchangeId, ids: m.ids, kind: this.kind() } }, quiet()).subscribe({
      next: (r) => {
        this.toast.success(this.i18n.translate('devAdmin.lms.pending.marked', { n: r.marked }));
        if (m.exchangeId) this.exported.set(null);
        this.settle();
      },
      error: (e: unknown) => { this.toast.error(errorTitle(e) ?? this.i18n.translate('devAdmin.failed')); this.settle(); },
    });
  }

  private settle(): void {
    this.busy.set(false);
    this.marking.set(null);
    this.picked.set(new Set());
    this.list.load();
    this.changed.emit();
  }
}
