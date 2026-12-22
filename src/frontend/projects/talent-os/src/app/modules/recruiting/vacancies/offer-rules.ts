import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { OfferRulesDto, RecruitingService } from 'api';
import { UiToastService } from 'ui';
import { quiet } from '../../psych/psych-common';

/** Хто погоджує офери підрозділу вакансії (Q-300): керівник і C&B завжди, HRBP — за правилом підрозділу; чи потрібен прийнятий офер для «Прийнятий» (Q-303). Тогл вимкнено (404) — рядка немає. */
@Component({
  selector: 'app-offer-rules',
  imports: [TranslocoPipe],
  template: `
    @if (rules(); as r) {
      <p class="rules" data-test="offer-rules">
        <span>{{ 'hiring.offer.rules.base' | transloco }}</span>
        @if (r.canEdit) {
          <label><input type="checkbox" [checked]="r.hrbpApproval" [disabled]="busy()" (change)="set($any($event.target), 'hrbpApproval')" data-test="offer-rules-hrbp" />
            {{ 'hiring.offer.rules.hrbp' | transloco }}</label>
          <span class="ui-mute">{{ (r.inherited && r.hrbpApproval ? 'hiring.offer.rules.inherited' : 'hiring.offer.rules.scope') | transloco: { name: r.departmentName } }}</span>
          <label><input type="checkbox" [checked]="r.offerRequired" [disabled]="busy()" (change)="set($any($event.target), 'offerRequired')" data-test="offer-rules-required" />
            {{ 'hiring.offer.rules.required' | transloco }}</label>
        } @else {
          @if (r.hrbpApproval) { <span data-test="offer-rules-hrbp-on">{{ 'hiring.offer.rules.hrbp' | transloco }}</span> }
          <span class="ui-mute">{{ (r.offerRequired ? 'hiring.offer.rules.requiredOn' : 'hiring.offer.rules.requiredOff') | transloco }}</span>
        }
      </p>
    }
  `,
  styles: `
    .rules { display: flex; gap: 6px 14px; flex-wrap: wrap; align-items: center; font-size: 12px; margin: 0 0 12px; }
    label { display: inline-flex; gap: 6px; align-items: center; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class OfferRules implements OnInit {
  readonly vacancyId = input.required<string>();
  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  protected readonly rules = signal<OfferRulesDto | null>(null);
  protected readonly busy = signal(false);

  ngOnInit(): void {
    this.api.getOfferRules({ id: this.vacancyId() }, quiet()).subscribe({ next: (r) => this.rules.set(r), error: () => this.rules.set(null) });
  }

  /** Лише змінене поле: правило HRBP діє на весь підрозділ, і застаріла сторінка не має його перезаписати. */
  protected set(box: HTMLInputElement, rule: 'hrbpApproval' | 'offerRequired'): void {
    this.busy.set(true);
    this.api.setOfferRules({ id: this.vacancyId(), body: { [rule]: box.checked } }).subscribe({
      next: (r) => { this.busy.set(false); this.rules.set(r); this.toast.success(this.i18n.translate('hiring.offer.rules.saved')); },
      error: () => { this.busy.set(false); box.checked = !box.checked; },
    });
  }
}
