import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { MaterialDto, PsychologyService, TopicDto } from 'api';
import { UiBadgeTone, UiButton, UiDialog, UiEmptyState, UiFormField, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { listState } from '../../core/list-state';
import { MATERIAL_KINDS, MaterialEditor } from './material-editor';
import { PSYCH_STYLES, fileProblem, isUnavailable, quiet, saveFile } from './psych-common';
import { PsychUnavailable } from './psych-unavailable';

const TONE: Record<string, UiBadgeTone> = { draft: 'warn', published: 'ok', archived: 'neutral' };

/** Кабінет психолога → «Матеріали» (БВ-16): чернетки, опубліковане, архів. Матеріали ведуть усі психологи служби разом. */
@Component({
  selector: 'app-psych-materials',
  imports: [TranslocoPipe, KyivDatePipe, UiPageHeader, UiButton, UiDialog, UiEmptyState, UiFormField, UiStatusBadge, MaterialEditor, PsychUnavailable],
  template: `
    <ui-page-header [title]="'psych.materials.title' | transloco" [subtitle]="'psych.materials.subtitle' | transloco">
      @if (!off() && !unavailable()) { <button uiButton variant="primary" type="button" (click)="editing.set('new')" data-test="add">{{ 'psych.materials.add' | transloco }}</button> }
    </ui-page-header>
    @if (unavailable()) {
      <app-psych-unavailable />
    } @else if (off()) {
      <ui-empty-state icon="info" [title]="'psych.materials.off' | transloco" [description]="'psych.materials.offHint' | transloco" data-test="materials-off" />
    } @else if (loading()) {
      <p class="ui-mute">{{ 'app.loading' | transloco }}</p>
    } @else if (failed()) {
      <p role="alert" data-test="materials-failed">{{ 'care.materials.failed' | transloco }}
        <button uiButton size="sm" type="button" (click)="load()">{{ 'care.materials.retry' | transloco }}</button></p>
    } @else if (items().length === 0) {
      <ui-empty-state icon="book-open" [title]="'psych.materials.empty' | transloco" [description]="'psych.materials.emptyHint' | transloco" />
    } @else {
      <div class="filters">
        <ui-form-field #s [label]="'psych.materials.field.status' | transloco">
          <select [id]="s.controlId" [value]="status()" (change)="set('status', $any($event.target).value)" data-test="f-status">
            <option value="">{{ 'care.materials.all' | transloco }}</option>
            @for (x of statuses; track x) { <option [value]="x">{{ 'psych.materials.status.' + x | transloco }}</option> }
          </select>
        </ui-form-field>
        <ui-form-field #k [label]="'psych.materials.field.kind' | transloco">
          <select [id]="k.controlId" [value]="kind()" (change)="set('kind', $any($event.target).value)" data-test="f-kind">
            <option value="">{{ 'care.materials.all' | transloco }}</option>
            @for (x of kinds; track x) { <option [value]="x">{{ 'psych.materials.kind.' + x | transloco }}</option> }
          </select>
        </ui-form-field>
      </div>
      <ul class="list">
        @for (m of shown(); track m.id) {
          <li data-test="material">
            <div class="grow">
              <strong>{{ m.title }}</strong>
              <div class="ui-mute small">{{ 'psych.materials.kind.' + m.kind | transloco }} · {{ m.topic }}@if (m.updatedAt) { · {{ 'psych.materials.updated' | transloco }} {{ m.updatedAt | kyivDate }} }</div>
              @if (m.fileName) { <button uiButton size="sm" variant="ghost" type="button" (click)="download(m)" data-test="download">{{ m.fileName }}</button> }
            </div>
            <ui-status-badge [tone]="tone(m.status)">{{ 'psych.materials.status.' + m.status | transloco }}</ui-status-badge>
            @if (m.status !== 'archived') { <button uiButton size="sm" type="button" (click)="editing.set(m)" data-test="edit">{{ 'psych.materials.change' | transloco }}</button> }
            @if (m.status !== 'published') {
              <button uiButton size="sm" type="button" [disabled]="busy()" (click)="publish(m)" data-test="publish">{{ 'psych.materials.publish' | transloco }}</button>
            }
            @if (m.status !== 'archived') { <button uiButton size="sm" variant="danger" type="button" (click)="archiving.set(m)" data-test="archive">{{ 'psych.materials.archive' | transloco }}</button> }
          </li>
        } @empty { <li>{{ 'care.materials.nothing' | transloco }}</li> }
      </ul>
    }
    @if (editing(); as e) {
      <app-material-editor [material]="e === 'new' ? null : e" [topics]="topics()" (closed)="editorClosed($event)" />
    }
    @if (archiving(); as m) {
      <ui-dialog [title]="'psych.materials.archiveTitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="archiving.set(null)">
        <p>{{ 'psych.materials.archiveText' | transloco: { title: m.title } }}</p>
        <ng-container uiDialogActions>
          <button uiButton type="button" (click)="archiving.set(null)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="danger" type="button" [disabled]="busy()" (click)="archive(m)" data-test="archive-confirm">{{ 'psych.materials.archive' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
  `,
  styles: PSYCH_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PsychMaterials implements OnInit {
  private readonly api = inject(PsychologyService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly ls = listState('psych-materials');

  protected readonly kinds = MATERIAL_KINDS;
  protected readonly statuses = ['draft', 'published', 'archived'] as const;
  protected readonly items = signal<MaterialDto[]>([]);
  protected readonly topics = signal<TopicDto[]>([]);
  protected readonly loading = signal(true);
  protected readonly failed = signal(false);
  protected readonly off = signal(false);
  protected readonly unavailable = signal(false);
  protected readonly busy = signal(false);
  protected readonly editing = signal<MaterialDto | 'new' | null>(null);
  protected readonly archiving = signal<MaterialDto | null>(null);
  protected readonly status = computed(() => this.ls.v('status'));
  protected readonly kind = computed(() => this.ls.v('kind'));
  protected readonly shown = computed(() => this.items().filter((m) => (!this.status() || m.status === this.status()) && (!this.kind() || m.kind === this.kind())));

  ngOnInit(): void {
    this.api.listPsychTopics({}, quiet()).subscribe({ next: (t) => this.topics.set(t), error: () => undefined });
    this.load();
  }

  protected load(): void {
    this.failed.set(false);
    this.api.listPsychMaterials({}, quiet()).subscribe({
      next: (m) => { this.items.set(m); this.loading.set(false); },
      error: (e: unknown) => {
        this.loading.set(false);
        if (isUnavailable(e)) this.unavailable.set(true);
        else if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true);
        else this.failed.set(true);
      },
    });
  }

  protected tone(status: string): UiBadgeTone { return TONE[status] ?? 'neutral'; }

  protected set(name: 'status' | 'kind', value: string): void {
    void this.ls.set({ [name]: value });
  }

  protected editorClosed(changed: boolean): void {
    this.editing.set(null);
    if (changed) this.load();
  }

  protected publish(m: MaterialDto): void { this.act(this.api.publishPsychMaterial({ id: m.id }), 'psych.materials.published'); }
  protected archive(m: MaterialDto): void { this.archiving.set(null); this.act(this.api.archivePsychMaterial({ id: m.id }), 'psych.materials.archived'); }

  protected download(m: MaterialDto): void {
    this.api.downloadPsychMaterialFile({ body: { materialId: m.id } }, quiet()).subscribe({
      next: (f) => saveFile(f, m.fileName ?? ''),
      error: async (e: HttpErrorResponse) => this.toast.error((await fileProblem(e)) ?? this.i18n.translate('care.materials.downloadFailed')),
    });
  }

  private act(call: ReturnType<PsychologyService['publishPsychMaterial']>, done: string): void {
    if (this.busy()) return;
    this.busy.set(true);
    call.subscribe({
      next: () => { this.busy.set(false); this.toast.success(this.i18n.translate(done)); this.load(); },
      // Причину показує перехоплювач (зокрема 409: інший психолог уже змінив стан); список перечитуємо.
      error: () => { this.busy.set(false); this.load(); },
    });
  }
}
