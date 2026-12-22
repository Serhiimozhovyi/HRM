import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { OnboardingService, TemplateItemDto, TemplateProposalCardDto } from 'api';
import { Observable } from 'rxjs';
import { UiButton, UiPageHeader, UiStatusBadge, UiToastService } from 'ui';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { ONBOARDING_STYLES } from '../common';
import { ReasonDialog } from '../dialogs/reason-dialog';
import { PROPOSAL_TONE } from './proposal-list';

export interface DiffRow { item: TemplateItemDto; change: 'added' | 'changed' | 'removed' | 'same' }

const signature = (i: TemplateItemDto) => JSON.stringify([i.phase, i.category, i.description || null, i.assigneeKind, i.assigneeRole, i.offsetDays == null ? null : Number(i.offsetDays), i.requiresApproval, i.documentRequired, i.processStep == null ? null : Number(i.processStep)]);

/** Різниця за назвою пункту: перейменований пункт видно як прибраний і доданий. Однакові назви порівнюються по черзі. */
export function diffItems(proposed: readonly TemplateItemDto[], current: readonly TemplateItemDto[]): DiffRow[] {
  const left = [...current];
  const rows = proposed.map((item): DiffRow => {
    const at = left.findIndex((c) => c.title.trim() === item.title.trim());
    if (at < 0) return { item, change: 'added' };
    const [was] = left.splice(at, 1);
    return { item, change: signature(was) === signature(item) ? 'same' : 'changed' };
  });
  return [...rows, ...left.map((item): DiffRow => ({ item, change: 'removed' }))];
}

/** Картка пропозиції: що змінюється проти чинного плану, пояснення керівника й рішення кадровика. */
@Component({
  selector: 'app-proposal-page',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiStatusBadge, KyivDatePipe, ReasonDialog],
  template: `
    @if (card(); as c) {
      <ui-page-header [title]="(c.proposal.positionName ?? ('onboarding.proposals.anyPosition' | transloco)) + ' · ' + c.proposal.departmentName" [crumbs]="'onboarding.proposals.title' | transloco">
        <a uiButton variant="ghost" routerLink="/onboarding/template-proposals">{{ 'app.back' | transloco }}</a>
        @if (c.proposal.canWithdraw) { <button uiButton type="button" [disabled]="busy()" (click)="dialog.set('withdraw')" data-test="proposal-withdraw">{{ 'onboarding.proposals.withdraw' | transloco }}</button> }
        @if (c.proposal.canDecide) {
          <button uiButton type="button" [disabled]="busy()" (click)="dialog.set('reject')" data-test="proposal-reject">{{ 'onboarding.proposals.reject' | transloco }}</button>
          <button uiButton variant="primary" type="button" [disabled]="busy()" (click)="dialog.set('accept')" data-test="proposal-accept">{{ 'onboarding.proposals.accept' | transloco }}</button>
        }
      </ui-page-header>
      <section class="card">
        <dl>
          <dt>{{ 'onboarding.proposals.columns.status' | transloco }}</dt>
          <dd><ui-status-badge [tone]="tone[c.proposal.status]">{{ 'onboarding.proposals.status.' + c.proposal.status | transloco }}</ui-status-badge></dd>
          <dt>{{ 'onboarding.proposals.columns.author' | transloco }}</dt><dd>{{ c.proposal.proposedByName }}, <span class="ui-mono">{{ c.proposal.proposedAt | kyivDate }}</span></dd>
          <dt>{{ 'onboarding.proposals.comment' | transloco }}</dt><dd class="pre">{{ c.proposal.comment }}</dd>
          @if (c.proposal.decidedByName) { <dt>{{ 'onboarding.proposals.decidedBy' | transloco }}</dt><dd>{{ c.proposal.decidedByName }}, <span class="ui-mono">{{ c.proposal.decidedAt | kyivDate }}</span></dd> }
          @if (c.proposal.decisionComment) { <dt>{{ 'onboarding.proposals.decisionComment' | transloco }}</dt><dd class="pre">{{ c.proposal.decisionComment }}</dd> }
          @if (c.proposal.templateId) { <dt>{{ 'onboarding.templates.editTitle' | transloco }}</dt><dd><a [routerLink]="['/onboarding/templates', c.proposal.templateId]" data-test="proposal-template">{{ 'onboarding.proposals.openTemplate' | transloco }}</a></dd> }
        </dl>
      </section>
      <section class="card">
        <h2>{{ (pending() ? 'onboarding.proposals.changes' : 'onboarding.templates.items') | transloco }}</h2>
        @if (pending() && c.current) { <p class="ui-mute">{{ 'onboarding.proposals.comparedWith' | transloco: { name: c.current.name } }}</p> }
        <table data-test="diff">
          <thead><tr>
            <th scope="col">{{ 'onboarding.taskForm.title' | transloco }}</th><th scope="col">{{ 'onboarding.taskForm.phase' | transloco }}</th>
            <th scope="col">{{ 'onboarding.taskForm.assigneeKind' | transloco }}</th><th scope="col">{{ 'onboarding.templates.offset' | transloco }}</th><th scope="col"><span class="ui-sr-only">{{ 'onboarding.proposals.change' | transloco }}</span></th>
          </tr></thead>
          <tbody>
            @for (r of rows(); track $index) {
              <tr [class.removed]="r.change === 'removed'" [attr.data-change]="r.change">
                <td>{{ r.item.title }}@if (r.item.description) { <div class="ui-mute">{{ r.item.description }}</div> }
                  @if (r.item.requiresApproval) { <span class="chip">{{ 'onboarding.task.requiresApproval' | transloco }}</span> }
                  @if (r.item.documentRequired) { <span class="chip">{{ 'onboarding.document.required' | transloco }}</span> }</td>
                <td>{{ 'onboarding.phase.' + r.item.phase | transloco }}<div class="ui-mute">{{ 'onboarding.category.' + r.item.category | transloco }}</div></td>
                <td>{{ (r.item.assigneeKind === 'role' ? 'onboarding.role.' + r.item.assigneeRole : 'onboarding.assigneeKind.' + r.item.assigneeKind) | transloco }}</td>
                <td class="ui-mono">{{ r.item.offsetDays ?? '—' }}</td>
                <td>@if (r.change !== 'same') { <ui-status-badge [tone]="changeTone[r.change]">{{ 'onboarding.proposals.changeKind.' + r.change | transloco }}</ui-status-badge> }</td>
              </tr>
            }
          </tbody>
        </table>
      </section>
    }
    @switch (dialog()) {
      @case ('accept') {
        <app-reason-dialog [title]="'onboarding.proposals.acceptTitle' | transloco" [message]="'onboarding.proposals.acceptText' | transloco" [label]="'onboarding.proposals.decisionComment' | transloco"
                           [required]="false" [maxLength]="1000" [confirmLabel]="'onboarding.proposals.accept' | transloco" (confirmed)="accept($event)" (closed)="dialog.set(null)" />
      }
      @case ('reject') {
        <app-reason-dialog [title]="'onboarding.proposals.rejectTitle' | transloco" [label]="'onboarding.proposals.rejectWhy' | transloco" [maxLength]="1000"
                           [confirmLabel]="'onboarding.proposals.reject' | transloco" (confirmed)="reject($event)" (closed)="dialog.set(null)" />
      }
      @case ('withdraw') {
        <app-reason-dialog [title]="'onboarding.proposals.withdrawTitle' | transloco" [message]="'onboarding.proposals.withdrawText' | transloco" [withText]="false"
                           [confirmLabel]="'onboarding.proposals.withdraw' | transloco" (confirmed)="withdraw()" (closed)="dialog.set(null)" />
      }
    }
  `,
  styles: `${ONBOARDING_STYLES}
    .card { margin-bottom: 16px; }
    .pre { white-space: pre-wrap; }
    table { width: 100%; border-collapse: collapse; }
    th { text-align: left; font-size: 12px; font-weight: 500; color: var(--ui-mute); padding: 6px 8px; }
    td { padding: 8px; border-top: 1px solid var(--ui-line); vertical-align: top; }
    tr.removed td:first-child { text-decoration: line-through; color: var(--ui-mute); }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ProposalPage implements OnInit {
  readonly id = input.required<string>();
  private readonly api = inject(OnboardingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly tone = PROPOSAL_TONE;
  protected readonly changeTone = { added: 'ok', changed: 'warn', removed: 'bad', same: 'neutral' } as const;
  protected readonly card = signal<TemplateProposalCardDto | null>(null);
  protected readonly dialog = signal<'accept' | 'reject' | 'withdraw' | null>(null);
  protected readonly busy = signal(false);
  protected readonly pending = computed(() => this.card()?.proposal.status === 'pending');
  /** Після рішення чинний план уже інший, тож різницю з ним показуємо лише до рішення. */
  protected readonly rows = computed<DiffRow[]>(() => {
    const c = this.card();
    return !c ? [] : this.pending() ? diffItems(c.items, c.current?.items ?? []) : c.items.map((item) => ({ item, change: 'same' }));
  });

  ngOnInit(): void { this.api.getTemplateProposal({ id: this.id() }).subscribe((c) => this.card.set(c)); }

  protected accept(comment: string): void { this.run(this.api.acceptTemplateProposal({ id: this.id(), body: { comment: comment || null, currentStamp: this.card()?.currentStamp ?? null } }), 'accepted'); }
  protected reject(comment: string): void { this.run(this.api.rejectTemplateProposal({ id: this.id(), body: { comment } }), 'rejected'); }
  protected withdraw(): void { this.run(this.api.withdrawTemplateProposal({ id: this.id() }), 'withdrawn'); }

  private run(call: Observable<TemplateProposalCardDto>, done: string): void {
    this.dialog.set(null);
    this.busy.set(true);
    call.subscribe({
      next: (c) => { this.busy.set(false); this.card.set(c); this.toast.success(this.i18n.translate(`onboarding.proposals.done.${done}`)); },
      error: () => this.busy.set(false),
    });
  }
}
