import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DevelopmentService, ReserveProposalDto, ReserveProposalListDto } from 'api';
import { UiButton, UiDialog, UiEmptyState, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { DEV_STYLES, DevErrors, LoadProblem, loadProblem, problemOf, quiet } from '../team/dev-common';

/**
 * «Пропозиції навчання»: кому правила радять призначити курс після внесення до резерву чи коли людина стала наставником. HRM сам нічого не призначає:
 * людина побачить назву курсу, тож рішення завжди за координатором.
 */
@Component({
  selector: 'app-reserve-proposals',
  imports: [TranslocoPipe, KyivDatePipe, UiButton, UiDialog, UiEmptyState],
  template: `
    <p class="hint gap">{{ 'devTeam.proposal.intro' | transloco }}</p>
    @if (problem(); as p) {
      <ui-empty-state icon="alert" [title]="'devTeam.load.' + p | transloco" [attr.data-test]="'proposals-' + p">
        @if (p !== 'off') { <button uiButton type="button" (click)="load()">{{ 'devTeam.retry' | transloco }}</button> }
      </ui-empty-state>
    } @else if (data(); as d) {
      @if (!d.items.length) {
        <ui-empty-state icon="check" [title]="'devTeam.proposal.empty' | transloco" [description]="'devTeam.proposal.emptyText' | transloco" data-test="proposals-empty" />
      } @else {
        @if (+d.total > d.items.length) { <p class="hint gap">{{ 'devTeam.proposal.more' | transloco: { shown: d.items.length, total: d.total } }}</p> }
        <ul class="list" data-test="proposals">
          @for (p of d.items; track p.ruleId + p.nominationId + p.person.personId) {
            <li>
              <span class="grow">
                <b>{{ p.person.fullName }}</b>
                <span class="ui-mute">{{ 'devTeam.proposal.why.' + p.trigger | transloco: { position: p.keyPositionName, department: p.keyPositionDepartmentName } }}, {{ p.since | kyivDate }}</span>
                <span>{{ training(p) }}</span>
              </span>
              <button uiButton type="button" [disabled]="busy()" (click)="asking.set(p)" data-test="proposal-accept">{{ 'devTeam.proposal.accept' | transloco }}</button>
              <button uiButton variant="ghost" type="button" [disabled]="busy()" (click)="decide(p, false)" data-test="proposal-dismiss">{{ 'devTeam.proposal.dismiss' | transloco }}</button>
            </li>
          }
        </ul>
      }
    } @else { <p class="hint" role="status">{{ 'app.loading' | transloco }}</p> }
    @if (asking(); as p) {
      <ui-dialog [title]="'devTeam.proposal.ask' | transloco" (closed)="asking.set(null)">
        <p>{{ p.person.fullName }}: {{ training(p) }}</p>
        <p>{{ 'devTeam.proposal.warning' | transloco }}</p>
        <button uiDialogActions uiButton variant="ghost" type="button" (click)="asking.set(null)">{{ 'app.cancel' | transloco }}</button>
        <button uiDialogActions uiButton variant="primary" type="button" [disabled]="busy()" (click)="decide(p, true)" data-test="proposal-yes">{{ 'devTeam.proposal.accept' | transloco }}</button>
      </ui-dialog>
    }
  `,
  styles: [DEV_STYLES, `.gap { margin-bottom: 12px; max-width: 820px; }`],
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ReserveProposals implements OnInit {
  private readonly api = inject(DevelopmentService);
  private readonly i18n = inject(TranslocoService);
  private readonly toast = inject(UiToastService);
  private readonly errors = inject(DevErrors);
  protected readonly data = signal<ReserveProposalListDto | null>(null);
  protected readonly problem = signal<LoadProblem | null>(null);
  protected readonly asking = signal<ReserveProposalDto | null>(null);
  protected readonly busy = signal(false);

  ngOnInit(): void { this.load(); }

  protected load(): void {
    this.problem.set(null);
    this.api.listReserveProposals({}, quiet()).subscribe({ next: (d) => this.data.set(d), error: (e: unknown) => this.problem.set(loadProblem(e)) });
  }

  protected training(p: ReserveProposalDto): string {
    const kind = p.target === 'program' ? 'program' : p.kind === 'recommended' ? 'recommended' : 'mandatory';
    return this.i18n.translate(`devTeam.proposal.what.${kind}`, { title: p.targetTitle });
  }

  protected decide(p: ReserveProposalDto, accept: boolean): void {
    if (this.busy()) return;
    this.busy.set(true);
    const body = { ruleId: p.ruleId, nominationId: p.nominationId, personId: p.person.personId };
    const done = () => { this.busy.set(false); this.asking.set(null); this.load(); };
    (accept ? this.api.acceptReserveProposal({ body }, quiet()) : this.api.dismissReserveProposal({ body }, quiet())).subscribe({
      next: () => { this.toast.success(this.i18n.translate(accept ? 'devTeam.proposal.accepted' : 'devTeam.proposal.dismissed')); done(); },
      error: (e: unknown) => {
        this.errors.show(e);
        // Хтось уже вирішив або доступу більше немає: показуємо свіжий список. За інших збоїв рішення можна повторити.
        if (['proposal_decided', 'nomination_not_found'].includes(problemOf(e).code ?? '')) done(); else this.busy.set(false);
      },
    });
  }
}
