import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, ElementRef, inject, input, output, signal, viewChildren } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PsychConclusionDto, PsychConclusionItemDto, RecruitingService } from 'api';
import { UiBadgeTone, UiButton, UiDialog, UiStatusBadge, UiToastService } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { quiet } from '../../psych/psych-common';

const TONE: Record<string, UiBadgeTone> = { recommended: 'ok', conditional: 'warn', not_recommended: 'bad' };

/**
 * Блок «Висновок психолога» в карті найму (F-608, F-702): по кожній переданій картці, дія «Прийняти відповідальність»
 * по кожній умовній редакції (хто — припущення Q-196, рішення — сервер). Без коментаря й ПІБ психолога.
 * Показується лише коли сервер віддав `psychConclusion` (HRBP, СБ, кадровик отримують null — блоку немає).
 */
@Component({
  selector: 'app-psych-conclusion-block',
  imports: [TranslocoPipe, UiButton, UiDialog, UiStatusBadge, KyivDatePipe, HasPermissionDirective],
  template: `
    <section class="card wide" aria-labelledby="psych-concl-h" data-test="psych-block">
      <h2 id="psych-concl-h" #heading tabindex="-1">{{ 'hiring.psych.title' | transloco }}</h2>
      @if (acceptError(); as ae) { <p class="notice" role="alert" data-test="psych-accept-error">{{ 'hiring.psych.' + ae | transloco }}</p> }
      @if (changed()) { <p class="notice" role="status" data-test="psych-changed">{{ 'hiring.psych.changed' | transloco }}</p> }
      @switch (conclusion().state) {
        @case ('unavailable') { <p class="ui-mute" data-test="psych-unavailable">{{ 'hiring.psych.unavailable' | transloco }}</p> }
        @case ('none') { <p class="ui-mute" data-test="psych-none">{{ 'hiring.psych.none' | transloco }}</p> }
        @default {
          @for (it of conclusion().items; track it.assessmentId) {
            <article class="item" data-test="psych-item" #item tabindex="-1" [attr.data-id]="it.assessmentId">
              <header class="row">
                <ui-status-badge [tone]="tone(it.conclusion)" data-test="psych-conclusion">{{ 'hiring.psych.conclusion.' + it.conclusion | transloco }}</ui-status-badge>
                <span>{{ 'hiring.psych.activity.' + it.activityType | transloco }}, {{ it.heldOn | kyivDate }}</span>
                <span class="chip">{{ 'hiring.psych.revision' | transloco: { n: +it.revision } }}</span>
                @if (it.amendedAt) { <span class="chip" data-test="psych-amended">{{ 'hiring.psych.amended' | transloco: { at: (it.amendedAt | kyivDate) } }}</span> }
              </header>
              @if (it.responsibilityRequired) {
                @if (it.conclusion !== 'conditional') { <p class="warn" data-test="psych-other-conditional">{{ 'hiring.psych.otherConditional' | transloco }}</p> }
                @if (it.responsibilityCurrent) {
                  <p data-test="psych-responsibility">{{ 'hiring.psych.responsibility' | transloco: { name: it.responsibilityByName ?? '—', at: (it.responsibilityAt | kyivDate: true) } }}</p>
                } @else {
                  <p class="warn" data-test="psych-needs">{{ (it.responsibilityAt ? 'hiring.psych.responsibilityStale' : 'hiring.psych.responsibilityNeeded') | transloco }}</p>
                  <div *hasPermission="perms.decisionWrite">
                    <button uiButton size="sm" variant="primary" type="button" (click)="confirming.set(it)" data-test="psych-accept">{{ 'hiring.psych.accept' | transloco }}</button>
                  </div>
                }
              }
              @if (it.adaptationNotes) {
                <p data-test="psych-notes"><span class="ui-mute">{{ 'hiring.psych.adaptationNotes' | transloco }}:</span> {{ it.adaptationNotes }}</p>
              }
            </article>
          }
        }
      }
    </section>
    @if (confirming(); as it) {
      <ui-dialog [title]="'hiring.psych.acceptTitle' | transloco" [closeLabel]="'app.close' | transloco" (closed)="confirming.set(null)">
        <p id="psych-accept-text">{{ (it.conclusion === 'conditional' ? 'hiring.psych.acceptText' : 'hiring.psych.acceptTextOther') | transloco: { n: +it.revision, activity: ('hiring.psych.activity.' + it.activityType | transloco), date: (it.heldOn | kyivDate) } }}</p>
        <ng-container uiDialogActions>
          <button uiButton variant="ghost" type="button" (click)="confirming.set(null)">{{ 'app.cancel' | transloco }}</button>
          <button uiButton variant="primary" type="button" aria-describedby="psych-accept-text" [disabled]="busy()" (click)="accept(it)" data-test="psych-accept-confirm">{{ 'hiring.psych.accept' | transloco }}</button>
        </ng-container>
      </ui-dialog>
    }
  `,
  styles: `
    .card { background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; font-size: 13px; }
    h2 { font-size: 14px; font-weight: 600; }
    .item { border: 1px solid var(--ui-line); border-radius: var(--ui-r); padding: 8px 12px; display: flex; flex-direction: column; gap: 6px; }
    .row { display: flex; gap: 8px; align-items: center; flex-wrap: wrap; }
    .chip { font-size: 11px; background: var(--ui-bg-3); border-radius: 999px; padding: 1px 8px; }
    .notice { border: 1px solid var(--ui-warn); background: var(--ui-bg-2); border-radius: var(--ui-r); padding: 8px 12px; }
    .warn { color: var(--ui-warn); margin: 0; }
    p { margin: 0; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PsychConclusionBlock {
  readonly applicationId = input.required<string>();
  readonly conclusion = input.required<PsychConclusionDto>();
  /** Новий стан блоку після прийняття відповідальності. */
  readonly updated = output<PsychConclusionDto>();
  /** Редакція змінилась — батько перечитує карту найму. */
  readonly stale = output<void>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly items = viewChildren<ElementRef<HTMLElement>>('item');
  private readonly headingRef = viewChildren<ElementRef<HTMLElement>>('heading');

  protected readonly perms = PERMISSIONS;
  protected readonly confirming = signal<PsychConclusionItemDto | null>(null);
  protected readonly busy = signal(false);
  protected readonly changed = signal(false);
  protected readonly acceptError = signal<string | null>(null);
  protected tone(c: string): UiBadgeTone { return TONE[c] ?? 'neutral'; }

  /** Показати «Є нова редакція» (409 тут або 422 при переході). */
  markChanged(): void { this.changed.set(true); this.focusHeading(); }

  /** Фокус на блок без позначки «нова редакція»: напр. після 422 psych_responsibility_required, коли редакція не мінялась. */
  focus(): void { this.focusHeading(); }

  protected accept(it: PsychConclusionItemDto): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.api.acceptPsychConclusionResponsibility({ id: this.applicationId(), body: { assessmentId: it.assessmentId, revision: it.revision } }, quiet()).subscribe({
      next: (c) => {
        this.busy.set(false);
        this.confirming.set(null);
        this.changed.set(false);
        this.acceptError.set(null);
        this.toast.success(this.i18n.translate('hiring.psych.accepted'));
        this.updated.emit(c);
        setTimeout(() => (this.items().find((e) => e.nativeElement.dataset['id'] === it.assessmentId) ?? this.headingRef()[0])?.nativeElement.focus());
      },
      error: (e: HttpErrorResponse) => {
        this.busy.set(false);
        this.confirming.set(null);
        const code = (e.error as { code?: string } | null)?.code;
        this.acceptError.set(null);
        if (e.status === 422 && code === 'psych_conclusion_not_conditional') { this.acceptError.set('acceptNotConditional'); this.stale.emit(); }
        else if (e.status === 409 || e.status === 422) { this.changed.set(true); this.stale.emit(); }
        else if (e.status === 503) this.acceptError.set('acceptUnavailable');
        else if (e.status === 404) this.acceptError.set('acceptNotFound');
        else this.toast.error((e.error as { title?: string } | null)?.title ?? e.message);
        this.focusHeading();
      },
    });
  }

  private focusHeading(): void { setTimeout(() => this.headingRef()[0]?.nativeElement.focus()); }
}
