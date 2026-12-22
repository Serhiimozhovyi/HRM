import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { RecruitingService, StageSettingsDto } from 'api';
import { Observable } from 'rxjs';
import { UiButton, UiDialog, UiDrawer, UiEmptyState, UiFormField, UiIcon, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';

/** Етапи воронки (БВ-10): назва, строк, лист, сповіщення, порядок, власні етапи. Межі порядку перевіряє сервер і пояснює словами. */
@Component({
  selector: 'app-stage-settings',
  imports: [ReactiveFormsModule, RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiDrawer, UiDialog, UiFormField, UiIcon, UiEmptyState, UiStatusBadge],
  template: `
    <ui-page-header [title]="'stages.title' | transloco" [subtitle]="'stages.subtitle' | transloco">
      <a uiButton variant="ghost" routerLink="/recruiting/vacancies">{{ 'stages.toVacancies' | transloco }}</a>
      @if (state() === 'ready') { <button uiButton variant="primary" type="button" (click)="open(null)" data-test="add">{{ 'stages.add' | transloco }}</button> }
    </ui-page-header>
    @switch (state()) {
      @case ('loading') { <p class="ui-mute" role="status">{{ 'app.loading' | transloco }}</p> }
      @case ('off') { <ui-empty-state [title]="'stages.offTitle' | transloco" [description]="'stages.offText' | transloco" /> }
      @case ('failed') {
        <ui-empty-state [title]="'stages.failedTitle' | transloco" [description]="failure() || ('stages.failedText' | transloco)" />
        <button uiButton type="button" (click)="load()">{{ 'stages.retry' | transloco }}</button>
      }
      @default {
        <table>
          <caption class="ui-sr-only">{{ 'stages.title' | transloco }}</caption>
          <thead><tr>
            @for (c of columns; track c) { <th scope="col">{{ 'stages.col.' + c | transloco }}</th> }
            <th scope="col"><span class="ui-sr-only">{{ 'stages.col.actions' | transloco }}</span></th>
          </tr></thead>
          <tbody>
            @for (s of stages(); track s.code) {
              <tr [class.off]="!s.isActive" [attr.data-test]="'stage-' + s.code">
                <th scope="row">{{ s.name }}
                  @if (!s.isActive) { <ui-status-badge>{{ 'stages.switchedOff' | transloco }}</ui-status-badge> }
                  @if (s.isTerminal) { <span class="ui-mute">{{ 'stages.final' | transloco }}</span> }
                </th>
                <td>{{ s.slaDays ? ('stages.days' | transloco: { n: s.slaDays }) : ('stages.noDeadline' | transloco) }}</td>
                <td>{{ (s.hasLetter ? 'stages.yes' : 'stages.no') | transloco }}</td>
                <td>{{ (s.notifyManager ? 'stages.yes' : 'stages.no') | transloco }}</td>
                <td class="ui-mono">{{ s.isTerminal ? '' : s.activeCount }}</td>
                <td class="actions">
                  @if (!s.isTerminal) {
                    <button uiButton size="sm" variant="ghost" type="button" [disabled]="busy() || !canMove(s, -1)" (click)="move(s, -1)"
                      [attr.aria-label]="'stages.up' | transloco: { name: s.name }" [title]="'stages.up' | transloco: { name: s.name }" data-test="up"><ui-icon name="chevron-up" /></button>
                    <button uiButton size="sm" variant="ghost" type="button" [disabled]="busy() || !canMove(s, 1)" (click)="move(s, 1)"
                      [attr.aria-label]="'stages.down' | transloco: { name: s.name }" [title]="'stages.down' | transloco: { name: s.name }" data-test="down"><ui-icon name="chevron-down" /></button>
                  }
                  <button uiButton size="sm" variant="ghost" type="button" (click)="open(s)" data-test="edit">{{ 'stages.edit' | transloco }}</button>
                  @if (!s.isActive) {
                    <button uiButton size="sm" variant="ghost" type="button" [disabled]="busy()" (click)="toggle(s, true)" data-test="on">{{ 'stages.switchOn' | transloco }}</button>
                  } @else if (s.canSwitchOff) {
                    <button uiButton size="sm" variant="ghost" type="button" [disabled]="busy()" (click)="switching.set(s)" data-test="off">{{ 'stages.switchOff' | transloco }}</button>
                  }
                </td>
              </tr>
            }
          </tbody>
        </table>
        <p class="ui-mute note">{{ 'stages.note' | transloco }}</p>
      }
    }

    @if (editing(); as e) {
      <ui-drawer [title]="(e.stage ? 'stages.editTitle' : 'stages.add') | transloco" [subtitle]="e.stage?.name ?? null" [width]="480" (closed)="editing.set(null)">
        <form class="form" id="stage-form" [formGroup]="form" (ngSubmit)="save()" novalidate>
          <ui-form-field #n [label]="'stages.col.name' | transloco" [required]="true"
            [error]="form.controls.name.touched && form.controls.name.invalid ? ('stages.nameRequired' | transloco) : ''">
            <input [id]="n.controlId" type="text" maxlength="60" formControlName="name" data-test="name" />
          </ui-form-field>
          @if (!e.stage?.isTerminal) {
            <ui-form-field #d [label]="'stages.deadline' | transloco" [hint]="'stages.deadlineHint' | transloco"
              [error]="form.controls.slaDays.invalid ? ('stages.deadlineInvalid' | transloco) : ''">
              <input [id]="d.controlId" type="number" min="1" max="90" formControlName="slaDays" data-test="days" />
            </ui-form-field>
          }
          @if (e.stage?.letterAvailable !== false) {
            <label class="check"><input type="checkbox" formControlName="hasLetter" data-test="letter" />{{ 'stages.letter' | transloco }}</label>
            <p class="ui-mute note">{{ (e.stage?.code === 'offer' ? 'stages.letterOffer' : 'stages.letterHint') | transloco }}</p>
          }
          <label class="check"><input type="checkbox" formControlName="notifyManager" data-test="notify" />{{ 'stages.notify' | transloco }}</label>
          @if (!e.stage?.isTerminal) { <p class="ui-mute note">{{ 'stages.notifyHint' | transloco }}</p> }
        </form>
        <div uiDrawerActions class="row">
          <button uiButton variant="primary" type="submit" form="stage-form" [disabled]="busy()" data-test="save">{{ 'app.save' | transloco }}</button>
          <button uiButton variant="ghost" type="button" (click)="editing.set(null)">{{ 'app.cancel' | transloco }}</button>
        </div>
      </ui-drawer>
    }
    @if (switching(); as s) {
      <ui-dialog [title]="'stages.offConfirm' | transloco: { name: s.name }" (closed)="switching.set(null)">
        <p>{{ (s.activeCount ? 'stages.offBusy' : 'stages.offConfirmText') | transloco: { n: s.activeCount } }}</p>
        <div uiDialogActions class="row">
          <button uiButton variant="ghost" type="button" (click)="switching.set(null)">{{ 'app.cancel' | transloco }}</button>
          @if (!s.activeCount) { <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="toggle(s, false)" data-test="off-confirm">{{ 'stages.switchOff' | transloco }}</button> }
        </div>
      </ui-dialog>
    }
  `,
  styles: `
    table { width: 100%; border-collapse: collapse; font-size: 13px; }
    th, td { text-align: left; padding: 8px 12px; border-bottom: 1px solid var(--ui-line); }
    thead th { color: var(--ui-mute); font-weight: 500; }
    tbody th { font-weight: 600; }
    .off th, .off td { color: var(--ui-mute); }
    .actions { text-align: right; white-space: nowrap; }
    .form { display: flex; flex-direction: column; gap: 14px; }
    .check, .row { display: flex; gap: 8px; align-items: center; font-size: 13px; }
    .note { font-size: 12px; margin: 0; }
    table + .note { margin-top: 12px; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class StageSettings implements OnInit {
  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly columns = ['name', 'deadline', 'letter', 'notify', 'candidates'];
  protected readonly state = signal<'loading' | 'ready' | 'off' | 'failed'>('loading');
  protected readonly failure = signal('');
  protected readonly stages = signal<StageSettingsDto[]>([]);
  protected readonly busy = signal(false);
  protected readonly editing = signal<{ stage: StageSettingsDto | null } | null>(null);
  protected readonly switching = signal<StageSettingsDto | null>(null);
  private readonly working = computed(() => this.stages().filter((s) => !s.isTerminal).map((s) => s.code));

  protected readonly form = new FormGroup({
    name: new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.pattern(/\S/)] }),
    slaDays: new FormControl<number | null>(null, [Validators.min(1), Validators.max(90), Validators.pattern(/^\d+$/)]),
    hasLetter: new FormControl(false, { nonNullable: true }),
    notifyManager: new FormControl(false, { nonNullable: true }),
  });

  ngOnInit(): void { this.load(); }

  protected load(): void {
    this.state.set('loading');
    this.api.getStageSettings(undefined, this.quiet()).subscribe({
      next: (s) => this.show(s),
      error: (e: HttpErrorResponse) => { this.failure.set(e.status === 403 ? this.titleOf(e) : ''); this.state.set(e.status === 404 ? 'off' : 'failed'); },
    });
  }

  protected open(stage: StageSettingsDto | null): void {
    this.form.reset({ name: stage?.name ?? '', slaDays: stage?.slaDays == null ? null : Number(stage.slaDays), hasLetter: stage?.hasLetter ?? false, notifyManager: stage?.notifyManager ?? false });
    this.editing.set({ stage });
  }

  protected save(): void {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.busy()) return;
    const stage = this.editing()?.stage;
    const v = this.form.getRawValue();
    const body = { ...v, name: v.name.trim(), version: stage?.version ?? null };
    this.run(stage ? this.api.updateStage({ code: stage.code, body }, this.quiet()) : this.api.createStage({ body }, this.quiet()),
      stage ? 'stages.saved' : 'stages.added');
  }

  /** Перший етап і офер стоять на місці, решту меж пояснює сервер. */
  protected canMove(s: StageSettingsDto, step: number): boolean {
    const list = this.working();
    const from = list.indexOf(s.code);
    const to = from + step;
    return from > 0 && from < list.length - 1 && to > 0 && to < list.length - 1;
  }

  protected move(s: StageSettingsDto, step: number): void {
    if (this.busy() || !this.canMove(s, step)) return;
    const codes = [...this.working()];
    const from = codes.indexOf(s.code);
    [codes[from], codes[from + step]] = [codes[from + step], codes[from]];
    this.run(this.api.orderStages({ body: { codes } }, this.quiet()), 'stages.moved');
  }

  protected toggle(s: StageSettingsDto, isActive: boolean): void {
    if (this.busy()) return;
    this.run(this.api.switchStage({ code: s.code, body: { isActive, version: s.version } }, this.quiet()), isActive ? 'stages.turnedOn' : 'stages.turnedOff');
  }

  private run(call: Observable<StageSettingsDto[]>, done: string): void {
    this.busy.set(true);
    call.subscribe({
      next: (s) => {
        this.busy.set(false);
        this.show(s);
        this.editing.set(null);
        this.switching.set(null);
        this.toast.success(this.i18n.translate(done));
      },
      error: (e: HttpErrorResponse) => {
        this.busy.set(false);
        const code = (e.error as { code?: string } | null)?.code ?? '';
        const own = code.startsWith('stage_');
        this.toast.error(e.status === 409 && !own ? this.i18n.translate('stages.conflict') : this.titleOf(e) || this.i18n.translate('stages.failedText'));
        // Хтось змінив етапи раніше: показуємо чинний стан, форму закриваємо, щоб не перезаписати його старими значеннями.
        if (e.status === 409 && (!own || code === 'stage_list_changed' || code === 'stage_in_use')) { this.editing.set(null); this.switching.set(null); this.load(); }
      },
    });
  }

  private show(s: StageSettingsDto[]): void { this.stages.set(s); this.state.set('ready'); }
  private titleOf(e: HttpErrorResponse): string { return (e.error as { title?: string } | null)?.title ?? ''; }
  private quiet(): HttpContext { return new HttpContext().set(SILENT_ERRORS, true); }
}
