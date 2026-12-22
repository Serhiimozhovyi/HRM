import { ChangeDetectionStrategy, Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { HttpContext, HttpErrorResponse } from '@angular/common/http';
import { RouterLink } from '@angular/router';
import { TranslocoPipe } from '@jsverse/transloco';
import { CandidateApplicationDto, CandidateDto, RecruitingService } from 'api';
import { UiButton, UiDrawer, UiIcon } from 'ui';
import { SILENT_ERRORS } from '../../../core/http/error.interceptor';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { ApplicationPeek } from '../applications/application-peek';
import { SlaBadge } from '../sla';

const silent = () => new HttpContext().set(SILENT_ERRORS, true);

/**
 * Швидка картка з реєстру кандидатів (F-004).
 * Один доступний активний найм — одразу панель цього найму; кілька — спершу вибір вакансії й етапу (ціль дії не обирається мовчки);
 * жодного — дозволена інформація кандидата без кнопок зміни етапу; 403/404 — «Запис недоступний».
 */
@Component({
  selector: 'app-candidate-peek',
  imports: [RouterLink, TranslocoPipe, UiDrawer, UiButton, UiIcon, SlaBadge, ApplicationPeek, KyivDatePipe],
  template: `
    @if (target(); as appId) {
      <app-application-peek [applicationId]="appId" [fallbackName]="candidate()?.fullName ?? fallbackName()"
                            (closed)="closed.emit()" (changed)="onChanged()" />
    } @else {
      <ui-drawer [title]="candidate()?.fullName ?? fallbackName() ?? ('peek.loading' | transloco)"
                 [closeLabel]="'peek.close' | transloco" (closed)="closed.emit()">
        <a uiDrawerHead uiButton size="sm" variant="ghost" [routerLink]="['/recruiting/candidates', candidateId()]" data-test="cand-peek-full">
          <ui-icon name="maximize" [size]="14" /> {{ 'peek.candidateCard' | transloco }}
        </a>

        @if (failed() === 'unavailable') {
          <p class="ui-mute" data-test="peek-unavailable">{{ 'peek.unavailable' | transloco }}</p>
        } @else if (failed() === 'error') {
          <p class="ui-mute" data-test="peek-error">{{ 'peek.error' | transloco }}</p>
          <button uiButton size="sm" type="button" (click)="load()" data-test="peek-retry">{{ 'peek.retry' | transloco }}</button>
        } @else if (candidate(); as c) {
          @if (active().length > 1) {
            <section data-test="cand-chooser">
              <h3>{{ 'peek.choose' | transloco }}</h3>
              <p class="ui-mute hint">{{ 'peek.chooseHint' | transloco }}</p>
              <ul class="choices">
                @for (a of active(); track a.id) {
                  <li>
                    <button type="button" class="choice" (click)="choose(a)" [attr.data-app]="a.id" data-test="cand-choice">
                      <span class="v"><strong>{{ a.vacancyTitle }}</strong><span class="ui-mute">{{ a.departmentName }}</span></span>
                      <span class="s">{{ a.stageName }}</span>
                      <app-sla-badge [slaDueAt]="a.slaDueAt" [isOverdue]="a.isOverdue" />
                    </button>
                  </li>
                }
              </ul>
            </section>
          } @else {
            <p class="none" data-test="cand-no-active">{{ 'peek.noActive' | transloco }}</p>
          }
          <section class="info" data-test="cand-info">
            <h3>{{ 'peek.contacts' | transloco }}</h3>
            <dl>
              @if (c.email) { <dt>{{ 'candidates.columns.email' | transloco }}</dt><dd>{{ c.email }}</dd> }
              @if (c.phones.length) { <dt>{{ 'candidates.columns.phones' | transloco }}</dt><dd>{{ c.phones.join(', ') }}</dd> }
              @if (c.city) { <dt>{{ 'peek.city' | transloco }}</dt><dd>{{ c.city }}</dd> }
              <dt>{{ 'candidates.columns.sourceCode' | transloco }}</dt><dd>{{ c.sourceName }}</dd>
              @if (c.reserveSince) { <dt>{{ 'candidates.reserve.title' | transloco }}</dt><dd data-test="cand-peek-reserve">{{ 'candidates.reserve.since' | transloco: { date: (c.reserveSince | kyivDate), n: +(c.reserveDays ?? 0) } }}</dd> }
            </dl>
          </section>
        } @else {
          <div class="skel" aria-hidden="true"><span></span><span></span></div>
        }
      </ui-drawer>
    }
  `,
  styles: `
    h3 { font-size: 13px; font-weight: 600; margin: 0 0 6px; }
    .hint { font-size: 12px; margin: 0 0 8px; }
    .choices { list-style: none; margin: 0 0 16px; padding: 0; display: flex; flex-direction: column; gap: 6px; }
    .choice { width: 100%; display: grid; grid-template-columns: minmax(0, 1fr) 140px auto; gap: 10px; align-items: center; text-align: left;
      border: 1px solid var(--ui-line); border-radius: var(--ui-r); background: var(--ui-bg); padding: 8px 10px; cursor: pointer; font: 13px var(--ui-sans); color: var(--ui-ink); min-height: 48px; }
    .choice:hover { border-color: var(--ui-line-2); background: var(--ui-bg-2); }
    .v { display: flex; flex-direction: column; min-width: 0; } .v > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
    .s { font-size: 12px; color: var(--ui-ink-2); }
    .none { margin: 0 0 16px; padding: 10px 12px; background: var(--ui-bg-2); border-radius: var(--ui-r); font-size: 13px; }
    dl { display: grid; grid-template-columns: 120px 1fr; gap: 4px 12px; margin: 0; font-size: 13px; }
    dt { color: var(--ui-mute); } dd { margin: 0; overflow-wrap: anywhere; }
    .skel { display: flex; flex-direction: column; gap: 10px; } .skel span { height: 64px; background: var(--ui-bg-2); border-radius: var(--ui-r); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CandidatePeek {
  readonly candidateId = input.required<string>();
  readonly fallbackName = input<string | null>(null);
  readonly closed = output<void>();
  /** Етап змінено в панелі найму — реєстр перечитується. */
  readonly changed = output<void>();

  private readonly api = inject(RecruitingService);
  protected readonly candidate = signal<CandidateDto | null>(null);
  protected readonly failed = signal<'unavailable' | 'error' | null>(null);
  /** Найм, обраний у списку вибору (лише коли активних наймів кілька). */
  private readonly chosen = signal<string | null>(null);
  private seq = 0;

  protected readonly active = computed(() => (this.candidate()?.applications ?? []).filter((a) => a.status === 'active'));
  /** Ціль панелі найму: єдиний активний найм або явно обраний. Основний найм автоматично не обирається. */
  protected readonly target = computed(() => {
    const act = this.active();
    if (act.length === 1) return act[0].id;
    const ch = this.chosen();
    return ch && act.some((a) => a.id === ch) ? ch : null;
  });

  constructor() {
    effect(() => { this.candidateId(); untracked(() => this.load()); });
  }

  load(): void {
    const mine = ++this.seq;
    this.candidate.set(null);
    this.failed.set(null);
    this.chosen.set(null);
    this.api.getCandidate({ id: this.candidateId() }, silent()).subscribe({
      next: (c) => { if (mine === this.seq) this.candidate.set(c); },
      error: (e: HttpErrorResponse) => { if (mine === this.seq) this.failed.set(e.status === 403 || e.status === 404 ? 'unavailable' : 'error'); },
    });
  }

  protected choose(a: CandidateApplicationDto): void { this.chosen.set(a.id); }

  protected onChanged(): void { this.changed.emit(); }
}
